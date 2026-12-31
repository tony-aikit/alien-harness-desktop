#!/usr/bin/env python3
"""OpenAI-compatible loopback HTTP/SSE server for local Alien-Candle CUDA libraries.

Serves a custom model profile (default: muse-ember-1.1) backed by local
Alien-Candle CUDA shared libraries and safetensors weights. Zero hardcoded
machine paths; all paths are supplied via CLI flags or environment variables.
"""
from __future__ import annotations

import argparse
import ctypes as C
import hmac
import json
import os
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any


class AlienCandleCudaEngine:
    """Thread-safe wrapper around alien-candle CUDA C-ABI library."""

    def __init__(
        self,
        cuda_lib: Path,
        model_dir: Path,
        cuda_bin_dir: Path | None = None,
        max_ctx: int = 8192,
    ) -> None:
        try:
            from tokenizers import Tokenizer
        except ImportError as exc:
            raise RuntimeError(
                "Python package 'tokenizers' is required for alien_candle_bridge.py"
            ) from exc

        self._dll_dir = None
        if cuda_bin_dir and cuda_bin_dir.is_dir() and hasattr(os, "add_dll_directory"):
            self._dll_dir = os.add_dll_directory(str(cuda_bin_dir))

        self.lib = C.CDLL(str(cuda_lib))
        self.lock = threading.Lock()
        self.model_dir = model_dir
        self.tok = Tokenizer.from_file(str(model_dir / "tokenizer.json"))

        self._check(self.lib.ac_cuda_init())
        self.lib.ac_cuda_llama_load_safetensors.restype = C.c_int64
        t0 = time.perf_counter()
        raw_h = self._check(
            self.lib.ac_cuda_llama_load_safetensors(os.fsencode(model_dir), 0)
        )
        self.load_ms = round((time.perf_counter() - t0) * 1000.0, 1)
        self.handle = C.c_int64(raw_h)
        native_max = self._check(self.lib.ac_cuda_llama_max_seq_len(self.handle))
        self.limit = min(int(native_max), int(max_ctx))
        self.stop_ids = {151643, 151645}

    def _check(self, rc: int) -> int:
        if rc < 0:
            buf = C.create_string_buffer(1024)
            self.lib.ac_cuda_last_error(buf, 1024)
            raise RuntimeError(
                f"alien-candle CUDA error {rc}: {buf.value.decode('utf-8', 'replace')}"
            )
        return rc

    def encode_chat(
        self, messages: list[dict[str, str]], enable_thinking: bool = False
    ) -> list[int]:
        parts: list[str] = []
        for m in messages:
            role = m.get("role", "user")
            content = m.get("content", "")
            if role not in ("system", "user", "assistant", "tool"):
                role = "user"
            parts.append(f"<|im_start|>{role}\n{content}<|im_end|>\n")
        if enable_thinking:
            parts.append("<|im_start|>assistant\n")
        else:
            parts.append("<|im_start|>assistant\n<think>\n\n</think>\n\n")
        return list(self.tok.encode("".join(parts), add_special_tokens=False).ids)

    def generate(self, token_ids: list[int], max_tokens: int):
        with self.lock:
            lib = self.lib
            h = self.handle
            self._check(lib.ac_cuda_llama_reset_kv(h))

            def prefill_chunk(seq: list[int]) -> int:
                arr = (C.c_uint32 * len(seq))(*seq)
                return self._check(
                    lib.ac_cuda_llama_prefill(h, arr, C.c_int64(len(seq)))
                )

            nxt = -1
            for off in range(0, len(token_ids), 512):
                nxt = prefill_chunk(token_ids[off : off + 512])

            out_ids: list[int] = []
            emitted = ""
            for _ in range(max_tokens):
                if nxt in self.stop_ids or nxt < 0:
                    break
                out_ids.append(nxt)
                decoded = self.tok.decode(out_ids)
                if not decoded.endswith("\ufffd") and decoded.startswith(emitted):
                    delta = decoded[len(emitted) :]
                    emitted = decoded
                    yield delta, len(out_ids)
                nxt = prefill_chunk([nxt])

            if out_ids:
                decoded = self.tok.decode(out_ids)
                if len(decoded) > len(emitted) and decoded.startswith(emitted):
                    yield decoded[len(emitted) :], len(out_ids)

    def close(self) -> None:
        with self.lock:
            self.lib.ac_cuda_llama_free(self.handle)


def normalize_messages(raw_messages: Any) -> list[dict[str, str]]:
    out: list[dict[str, str]] = []
    if not isinstance(raw_messages, list):
        return out
    for m in raw_messages:
        if not isinstance(m, dict):
            continue
        role = str(m.get("role", "user"))
        content = m.get("content", "")
        if isinstance(content, list):
            chunks = []
            for part in content:
                if isinstance(part, str):
                    chunks.append(part)
                elif isinstance(part, dict) and isinstance(part.get("text"), str):
                    chunks.append(part["text"])
            content = "\n".join(chunks)
        elif not isinstance(content, str):
            content = str(content)
        out.append({"role": role, "content": content})
    return out


def make_handler(
    engine: AlienCandleCudaEngine,
    model_id: str,
    backing_model: str,
    api_key: str,
    metrics: dict[str, Any],
):
    class OpenAiHandler(BaseHTTPRequestHandler):
        def log_message(self, fmt: str, *args: Any) -> None:
            return

        def _send_json(self, code: int, payload: dict[str, Any]) -> None:
            body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
            self.send_response(code)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(body)))
            self.send_header("Cache-Control", "no-store")
            self.end_headers()
            self.wfile.write(body)

        def _auth_ok(self) -> bool:
            if not api_key:
                return True
            auth = self.headers.get("Authorization", "")
            xkey = self.headers.get("x-api-key", "")
            return hmac.compare_digest(auth, f"Bearer {api_key}") or hmac.compare_digest(
                xkey, api_key
            )

        def do_GET(self) -> None:
            if self.path == "/health":
                self._send_json(
                    200,
                    {
                        "status": "ok",
                        "engine": "alien-candle-cuda",
                        "model": model_id,
                        "backing_weights": backing_model,
                        "max_context": engine.limit,
                        "load_ms": engine.load_ms,
                        "requests_total": metrics["requests"],
                        "tokens_generated_total": metrics["tokens"],
                    },
                )
                return
            if self.path in ("/v1/models", "/models", "/v1/v1/models"):
                self._send_json(
                    200,
                    {
                        "object": "list",
                        "data": [
                            {
                                "id": model_id,
                                "object": "model",
                                "created": int(metrics["started_at"]),
                                "owned_by": "alien-candle-local",
                                "meta": {
                                    "backing_weights": backing_model,
                                    "engine": "alien-candle-cuda",
                                    "context_window": engine.limit,
                                },
                            }
                        ],
                    },
                )
                return
            self._send_json(
                404,
                {"error": {"message": f"Not found: {self.path}", "type": "not_found_error"}},
            )

        def do_POST(self) -> None:
            if self.path not in (
                "/v1/chat/completions",
                "/chat/completions",
                "/v1/v1/chat/completions",
            ):
                self._send_json(
                    404,
                    {"error": {"message": f"Not found: {self.path}", "type": "not_found_error"}},
                )
                return
            if not self._auth_ok():
                self._send_json(
                    401, {"error": {"message": "Unauthorized", "type": "auth_error"}}
                )
                return
            try:
                clen = int(self.headers.get("Content-Length", "0"))
            except ValueError:
                clen = 0
            if clen < 1 or clen > 4 * 1024 * 1024:
                self._send_json(
                    400,
                    {
                        "error": {
                            "message": "Invalid Content-Length",
                            "type": "invalid_request_error",
                        }
                    },
                )
                return

            try:
                req = json.loads(self.rfile.read(clen).decode("utf-8"))
            except Exception as exc:
                self._send_json(
                    400,
                    {"error": {"message": f"Invalid JSON: {exc}", "type": "invalid_request_error"}},
                )
                return

            req_model = str(req.get("model") or model_id)
            stream = bool(req.get("stream", False))
            max_tokens = max(
                1,
                min(int(req.get("max_tokens") or req.get("max_completion_tokens") or 512), 1024),
            )
            msgs = normalize_messages(req.get("messages", []))
            if not msgs:
                msgs = [{"role": "user", "content": "Hello"}]

            ids = engine.encode_chat(msgs, enable_thinking=False)
            while len(ids) + max_tokens > engine.limit and len(msgs) > 1:
                if msgs[0]["role"] == "system" and len(msgs) > 2:
                    msgs = [msgs[0]] + msgs[2:]
                else:
                    msgs = msgs[1:]
                ids = engine.encode_chat(msgs, enable_thinking=False)
            if len(ids) + max_tokens > engine.limit:
                ids = ids[-(engine.limit - max_tokens) :]

            metrics["requests"] += 1
            cid = f"chatcmpl-ac-{int(time.time() * 1000)}"
            created = int(time.time())
            t0 = time.perf_counter()

            if stream:
                self.send_response(200)
                self.send_header("Content-Type", "text/event-stream; charset=utf-8")
                self.send_header("Cache-Control", "no-store")
                self.send_header("Connection", "close")
                self.end_headers()

                def send_chunk(
                    delta: dict[str, Any],
                    finish: str | None = None,
                    usage: dict[str, int] | None = None,
                ) -> None:
                    obj: dict[str, Any] = {
                        "id": cid,
                        "object": "chat.completion.chunk",
                        "created": created,
                        "model": req_model,
                        "choices": [{"index": 0, "delta": delta, "finish_reason": finish}],
                    }
                    if usage is not None:
                        obj["usage"] = usage
                    self.wfile.write(
                        ("data: " + json.dumps(obj, ensure_ascii=False) + "\n\n").encode("utf-8")
                    )
                    self.wfile.flush()

                out_toks = 0
                try:
                    send_chunk({"role": "assistant"})
                    for piece, n in engine.generate(ids, max_tokens):
                        out_toks = n
                        if piece:
                            send_chunk({"content": piece})
                    metrics["tokens"] += out_toks
                    finish_reason = "length" if out_toks >= max_tokens else "stop"
                    send_chunk(
                        {},
                        finish=finish_reason,
                        usage={
                            "prompt_tokens": len(ids),
                            "completion_tokens": out_toks,
                            "total_tokens": len(ids) + out_toks,
                        },
                    )
                    self.wfile.write(b"data: [DONE]\n\n")
                    self.wfile.flush()
                except (BrokenPipeError, ConnectionResetError):
                    return
                return

            chunks: list[str] = []
            out_toks = 0
            for piece, n in engine.generate(ids, max_tokens):
                out_toks = n
                if piece:
                    chunks.append(piece)
            metrics["tokens"] += out_toks
            dt_ms = round((time.perf_counter() - t0) * 1000.0, 1)
            full_text = "".join(chunks).strip()
            finish_reason = "length" if out_toks >= max_tokens else "stop"
            self._send_json(
                200,
                {
                    "id": cid,
                    "object": "chat.completion",
                    "created": created,
                    "model": req_model,
                    "choices": [
                        {
                            "index": 0,
                            "message": {"role": "assistant", "content": full_text},
                            "finish_reason": finish_reason,
                        }
                    ],
                    "usage": {
                        "prompt_tokens": len(ids),
                        "completion_tokens": out_toks,
                        "total_tokens": len(ids) + out_toks,
                    },
                    "alien_candle": {
                        "backing_weights": backing_model,
                        "elapsed_ms": dt_ms,
                        "tok_per_s": round(out_toks / max(dt_ms / 1000.0, 1e-6), 1),
                    },
                },
            )

    return OpenAiHandler


def main() -> None:
    ap = argparse.ArgumentParser(
        description="Local Alien-Candle OpenAI-compatible HTTP/SSE server"
    )
    ap.add_argument(
        "--cuda-lib",
        default=os.environ.get("ALIEN_CANDLE_CUDA_LIB", ""),
        help="Path to alien-candle CUDA shared library",
    )
    ap.add_argument(
        "--cuda-bin-dir",
        default=os.environ.get("ALIEN_CANDLE_CUDA_BIN_DIR", ""),
        help="Optional CUDA runtime DLL directory",
    )
    ap.add_argument(
        "--model-dir",
        default=os.environ.get("ALIEN_CANDLE_MODEL_DIR", ""),
        help="Directory containing safetensors + tokenizer.json",
    )
    ap.add_argument(
        "--model-id",
        default=os.environ.get("ALIEN_CANDLE_MODEL_ID", "muse-ember-1.1"),
        help="Served OpenAI model identifier",
    )
    ap.add_argument(
        "--backing-model",
        default=os.environ.get("ALIEN_CANDLE_BACKING_MODEL", "Qwen3-4B"),
        help="Honest disclosure of loaded local weights",
    )
    ap.add_argument(
        "--host",
        default="127.0.0.1",
        help="Loopback host (must be 127.0.0.1 or localhost)",
    )
    ap.add_argument(
        "--port",
        type=int,
        default=int(os.environ.get("ALIEN_CANDLE_PORT", "18461")),
        help="TCP port",
    )
    ap.add_argument("--max-context", type=int, default=8192, help="Context window cap")
    ap.add_argument(
        "--api-key",
        default=os.environ.get("ALIEN_CANDLE_API_KEY", ""),
        help="Optional Bearer / x-api-key secret",
    )
    args = ap.parse_args()

    if args.host not in ("127.0.0.1", "localhost"):
        print(
            "[FAIL] alien-candle bridge enforces loopback-only host (127.0.0.1 or localhost)",
            file=sys.stderr,
        )
        sys.exit(2)
    if not args.cuda_lib or not args.model_dir:
        print(
            "[FAIL] --cuda-lib and --model-dir are required (or set ALIEN_CANDLE_CUDA_LIB / ALIEN_CANDLE_MODEL_DIR)",
            file=sys.stderr,
        )
        sys.exit(2)

    engine = AlienCandleCudaEngine(
        cuda_lib=Path(args.cuda_lib),
        model_dir=Path(args.model_dir),
        cuda_bin_dir=Path(args.cuda_bin_dir) if args.cuda_bin_dir else None,
        max_ctx=args.max_context,
    )
    metrics: dict[str, Any] = {"started_at": time.time(), "requests": 0, "tokens": 0}
    handler_cls = make_handler(
        engine, args.model_id, args.backing_model, args.api_key, metrics
    )
    server = ThreadingHTTPServer((args.host, args.port), handler_cls)
    print(
        f"[READY] alien-candle bridge listening on http://{args.host}:{args.port} "
        f"model={args.model_id} backing={args.backing_model} load_ms={engine.load_ms} max_ctx={engine.limit}",
        flush=True,
    )
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        pass
    finally:
        server.server_close()
        engine.close()


if __name__ == "__main__":
    main()
