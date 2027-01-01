#!/usr/bin/env python3
"""OpenAI-compatible loopback HTTP/SSE server for local Alien-Candle CUDA libraries.

Serves a custom model profile (default: muse-ember-1.1) backed by local
Alien-Candle CUDA shared libraries and safetensors weights. Supports full OpenAI
Chat Completions function/tool calling (Qwen3 <tools>/<tool_call>/<tool_response>
protocol) in both streaming SSE and non-streaming modes, with tool-first steering
and concise tool-call descriptions. Zero hardcoded machine paths.
"""
from __future__ import annotations

import argparse
import ctypes as C
import hmac
import json
import os
import re
import sys
import threading
import time
import uuid
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from typing import Any

TOOL_OPEN = "<tool_call>"
TOOL_CLOSE = "</tool_call>"
TOOL_RE = re.compile(r"<tool_call>\s*(.*?)\s*</tool_call>", re.DOTALL)


def format_tools_system_block(tools: list[dict[str, Any]], prefer_tools: bool) -> str:
    """Format OpenAI tools array into Qwen3/Hermes native <tools> instruction block."""
    if not tools:
        return ""
    lines: list[str] = []
    for t in tools:
        if not isinstance(t, dict):
            continue
        fn = t.get("function") if t.get("type") == "function" else t
        if not isinstance(fn, dict) or not fn.get("name"):
            continue
        spec = {
            "type": "function",
            "function": {
                "name": str(fn.get("name")),
                "description": str(fn.get("description") or ""),
                "parameters": fn.get("parameters") or {"type": "object", "properties": {}},
            },
        }
        lines.append(json.dumps(spec, ensure_ascii=False))
    if not lines:
        return ""
    guidance = (
        "Prefer calling the available tools (read, grep, find, bash, edit, write, recall_memory) "
        "to verify real workspace files, symbols, git state, and command outputs instead of guessing or only chatting. "
        "IMPORTANT: For read, find, grep, edit, and write, ALWAYS pass workspace-RELATIVE paths using forward slashes "
        "(e.g. '.', 'AGENTS.md', 'README.md', 'src/plugins'). NEVER pass an absolute Windows drive path like 'D:\\\\...'. "
        "Before emitting a tool call, write one brief sentence describing what the tool call will inspect or do and why. "
        "When the user asks for an interactive UI, dashboard, configurator form, or filterable table, emit a valid ```agul-ui``` JSON block or call write on '.alien-harness/ui/<id>.json' following docs/LLM_UI_AUTHORING.md. "
        "Only call tools directly needed for the user's request (never call edit, write, or spawn_subagent unless asked). "
        "As soon as <tool_response> gives you the needed facts, STOP calling tools and write your concise final answer.\n"
        if prefer_tools
        else ""
    )
    return (
        "\n\n# Tools\n\n"
        "You may call one or more functions to assist with the user query.\n"
        + guidance
        + "\nYou are provided with function signatures within <tools></tools> XML tags:\n"
        "<tools>\n"
        + "\n".join(lines)
        + "\n</tools>\n\n"
        "For each function call, return a json object with function name and arguments within "
        "<tool_call></tool_call> XML tags:\n"
        "<tool_call>\n"
        '{"name": "<function-name>", "arguments": <args-json-object>}\n'
        "</tool_call>"
    )


def allowed_tool_names(tools: Any) -> set[str]:
    names: set[str] = set()
    if not isinstance(tools, list):
        return names
    for t in tools:
        if not isinstance(t, dict):
            continue
        fn = t.get("function") if t.get("type") == "function" else t
        if isinstance(fn, dict) and isinstance(fn.get("name"), str) and fn["name"].strip():
            names.add(fn["name"].strip())
    return names


FILE_PATH_TOOLS = {"read", "find", "grep", "edit", "write"}
DOC_PATH_RE = re.compile(r'<doc\s+path="([^"]+)"')
WS_LINE_RE = re.compile(r"(?:^|\n)\s*Workspace:\s*([^\r\n]+)", re.IGNORECASE)


def extract_workspace_root(messages: list[dict[str, Any]], fallback: str = "") -> str:
    """Detect active workspace root from harness system prompt (<doc path=...> or Workspace:)."""
    for m in messages:
        if m.get("role") != "system":
            continue
        txt = str(m.get("content") or "")
        dm = DOC_PATH_RE.search(txt)
        if dm:
            raw = dm.group(1).strip().replace("\\", "/")
            if "/" in raw:
                return raw.rsplit("/", 1)[0].rstrip("/")
        wm = WS_LINE_RE.search(txt)
        if wm:
            return wm.group(1).strip().strip('"').strip("'").replace("\\", "/").rstrip("/")
    return fallback.strip().replace("\\", "/").rstrip("/") if fallback else ""


def normalize_tool_path(raw_path: str, workspace_root: str) -> str:
    """Convert absolute Windows/POSIX workspace paths to clean workspace-relative POSIX paths."""
    p = (raw_path or "").strip()
    if not p:
        return "."
    norm = p.replace("\\", "/")
    while "//" in norm:
        norm = norm.replace("//", "/")
    if workspace_root:
        ws = workspace_root.replace("\\", "/").rstrip("/")
        ws_lo = ws.lower()
        norm_lo = norm.rstrip("/").lower()
        if norm_lo == ws_lo:
            return "."
        if norm_lo.startswith(ws_lo + "/"):
            rel = norm[len(ws) + 1 :].lstrip("/")
            return rel if rel else "."
        # Also recover if model hallucinated a different drive/prefix containing the repo folder name.
        repo_name = ws.rsplit("/", 1)[-1].lower()
        if repo_name and (norm.startswith("/") or (len(norm) >= 2 and norm[1] == ":")):
            marker = "/" + repo_name + "/"
            idx = norm_lo.find(marker)
            if idx >= 0:
                rel = norm[idx + len(marker) :].lstrip("/")
                return rel if rel else "."
            if norm_lo.endswith("/" + repo_name):
                return "."
    # Strip leading "./" for cleaner harness path lookup, keeping "." intact.
    if norm.startswith("./") and len(norm) > 2:
        norm = norm[2:]
    return norm


def normalize_tool_arguments(name: str, args: dict[str, Any], workspace_root: str) -> dict[str, Any]:
    """Normalize file tool arguments so harness-rpc resolves workspace paths reliably on Windows."""
    if name not in FILE_PATH_TOOLS or not isinstance(args, dict):
        return args
    out = dict(args)
    if "path" not in out and isinstance(out.get("file_path"), str):
        out["path"] = out.pop("file_path")
    if isinstance(out.get("path"), str):
        out["path"] = normalize_tool_path(out["path"], workspace_root)
    return out


def parse_single_tool_call(
    raw_body: str, allowed: set[str], workspace_root: str = ""
) -> dict[str, Any] | None:
    """Parse one <tool_call> JSON body into an OpenAI tool_call function object."""
    text = raw_body.strip()
    if text.startswith("```"):
        text = re.sub(r"^```[a-zA-Z0-9_-]*\s*", "", text)
        text = re.sub(r"\s*```$", "", text).strip()
    obj = None
    try:
        obj = json.loads(text)
    except Exception:
        # Attempt balanced-object recovery (handles extra trailing '}' emitted by small local models).
        lo = text.find("{")
        if lo >= 0:
            try:
                obj, _ = json.JSONDecoder().raw_decode(text, lo)
            except Exception:
                return None
    if not isinstance(obj, dict):
        return None
    name = obj.get("name")
    if not isinstance(name, str) or not name.strip():
        return None
    name = name.strip()
    if allowed and name not in allowed:
        return None
    args = obj.get("arguments", {})
    if isinstance(args, str):
        try:
            parsed_args = json.loads(args)
            if isinstance(parsed_args, dict):
                parsed_args = normalize_tool_arguments(name, parsed_args, workspace_root)
            args_str = json.dumps(parsed_args, ensure_ascii=False)
        except Exception:
            args_str = args
    elif isinstance(args, dict):
        norm_args = normalize_tool_arguments(name, args, workspace_root)
        args_str = json.dumps(norm_args, ensure_ascii=False)
    else:
        args_str = "{}"
    return {
        "id": f"call_ac_{uuid.uuid4().hex[:12]}",
        "type": "function",
        "function": {"name": name, "arguments": args_str},
    }


def extract_tool_calls(
    full_text: str, allowed: set[str], workspace_root: str = ""
) -> tuple[str, list[dict[str, Any]]]:
    """Split generated text into clean prose content and parsed OpenAI tool_calls."""
    calls: list[dict[str, Any]] = []
    parts: list[str] = []
    last = 0
    for m in TOOL_RE.finditer(full_text):
        parts.append(full_text[last : m.start()])
        parsed = parse_single_tool_call(m.group(1), allowed, workspace_root=workspace_root)
        if parsed is not None:
            calls.append(parsed)
        else:
            parts.append(m.group(0))
        last = m.end()
    parts.append(full_text[last:])
    clean = "".join(parts).strip()
    return clean, calls


def normalize_messages(raw_messages: Any) -> list[dict[str, Any]]:
    """Normalize OpenAI chat messages preserving assistant tool_calls and tool responses."""
    out: list[dict[str, Any]] = []
    if not isinstance(raw_messages, list):
        return out
    for m in raw_messages:
        if not isinstance(m, dict):
            continue
        role = str(m.get("role", "user"))
        content = m.get("content", "")
        if content is None:
            content = ""
        elif isinstance(content, list):
            chunks = []
            for part in content:
                if isinstance(part, str):
                    chunks.append(part)
                elif isinstance(part, dict) and isinstance(part.get("text"), str):
                    chunks.append(part["text"])
            content = "\n".join(chunks)
        elif not isinstance(content, str):
            content = str(content)
        entry: dict[str, Any] = {"role": role, "content": content}
        if role == "assistant" and isinstance(m.get("tool_calls"), list):
            entry["tool_calls"] = m["tool_calls"]
        if role == "tool":
            if m.get("name"):
                entry["name"] = str(m["name"])
            if m.get("tool_call_id"):
                entry["tool_call_id"] = str(m["tool_call_id"])
        out.append(entry)
    return out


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
        self,
        messages: list[dict[str, Any]],
        tools: list[dict[str, Any]] | None = None,
        prefer_tools: bool = True,
        enable_thinking: bool = False,
    ) -> list[int]:
        tool_block = format_tools_system_block(tools or [], prefer_tools)
        parts: list[str] = []
        has_system = bool(messages and messages[0].get("role") == "system")
        if not has_system and tool_block:
            parts.append(f"<|im_start|>system\nYou are a helpful coding agent.{tool_block}<|im_end|>\n")

        i = 0
        n = len(messages)
        while i < n:
            m = messages[i]
            role = m.get("role", "user")
            content = m.get("content", "")
            if role == "system":
                sys_body = content + (tool_block if i == 0 else "")
                parts.append(f"<|im_start|>system\n{sys_body}<|im_end|>\n")
                i += 1
            elif role == "assistant":
                tcs = m.get("tool_calls") or []
                body = content
                for tc in tcs:
                    if not isinstance(tc, dict):
                        continue
                    fn = tc.get("function") or {}
                    nm = str(fn.get("name") or "")
                    raw_args = fn.get("arguments", "{}")
                    try:
                        parsed_a = json.loads(raw_args) if isinstance(raw_args, str) else raw_args
                    except Exception:
                        parsed_a = {}
                    call_json = json.dumps({"name": nm, "arguments": parsed_a}, ensure_ascii=False)
                    if body and not body.endswith("\n"):
                        body += "\n"
                    body += f"<tool_call>\n{call_json}\n</tool_call>"
                parts.append(f"<|im_start|>assistant\n{body}<|im_end|>\n")
                i += 1
            elif role == "tool":
                # Qwen3 wraps consecutive tool responses inside a single user turn.
                resps: list[str] = []
                while i < n and messages[i].get("role") == "tool":
                    tm = messages[i]
                    tcontent = str(tm.get("content", ""))
                    if len(tcontent) > 6000:
                        tcontent = tcontent[:6000] + "\n...[truncated]"
                    resps.append(f"<tool_response>\n{tcontent}\n</tool_response>")
                    i += 1
                parts.append("<|im_start|>user\n" + "\n".join(resps) + "<|im_end|>\n")
            else:
                parts.append(f"<|im_start|>user\n{content}<|im_end|>\n")
                i += 1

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


def _safe_prefix_hold(buf: str, tag: str) -> int:
    """Return index up to which buf can be emitted without splitting a potential tag prefix."""
    max_k = min(len(buf), len(tag) - 1)
    for k in range(max_k, 0, -1):
        if buf.endswith(tag[:k]):
            return len(buf) - k
    return len(buf)


def make_handler(
    engine: AlienCandleCudaEngine,
    model_id: str,
    backing_model: str,
    api_key: str,
    prefer_tools_default: bool,
    default_workspace: str,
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
                        "tool_calling": True,
                        "prefer_tools": prefer_tools_default,
                        "max_context": engine.limit,
                        "load_ms": engine.load_ms,
                        "requests_total": metrics["requests"],
                        "tokens_generated_total": metrics["tokens"],
                        "tool_calls_total": metrics["tool_calls"],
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
                                    "tool_calling": True,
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
            raw_tools = req.get("tools")
            tools = raw_tools if isinstance(raw_tools, list) else []
            tool_choice = req.get("tool_choice")
            if tool_choice == "none":
                tools = []
            allowed = allowed_tool_names(tools)
            prefer_tools = prefer_tools_default and bool(tools)

            max_tokens = max(
                1,
                min(int(req.get("max_tokens") or req.get("max_completion_tokens") or 1536), 2560),
            )
            msgs = normalize_messages(req.get("messages", []))
            if not msgs:
                msgs = [{"role": "user", "content": "Hello"}]
            workspace_root = extract_workspace_root(msgs, default_workspace)

            ids = engine.encode_chat(msgs, tools=tools, prefer_tools=prefer_tools, enable_thinking=False)
            while len(ids) + max_tokens > engine.limit and len(msgs) > 1:
                if msgs[0]["role"] == "system" and len(msgs) > 2:
                    msgs = [msgs[0]] + msgs[2:]
                else:
                    msgs = msgs[1:]
                ids = engine.encode_chat(msgs, tools=tools, prefer_tools=prefer_tools, enable_thinking=False)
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
                tool_count = 0
                buf = ""
                in_tool = False
                try:
                    send_chunk({"role": "assistant"})
                    for piece, n in engine.generate(ids, max_tokens):
                        out_toks = n
                        if not piece:
                            continue
                        if not tools:
                            send_chunk({"content": piece})
                            continue
                        buf += piece
                        while buf:
                            if not in_tool:
                                idx = buf.find(TOOL_OPEN)
                                if idx >= 0:
                                    if idx > 0:
                                        send_chunk({"content": buf[:idx]})
                                    buf = buf[idx + len(TOOL_OPEN) :]
                                    in_tool = True
                                else:
                                    cut = _safe_prefix_hold(buf, TOOL_OPEN)
                                    if cut > 0:
                                        send_chunk({"content": buf[:cut]})
                                        buf = buf[cut:]
                                    break
                            else:
                                end_idx = buf.find(TOOL_CLOSE)
                                if end_idx >= 0:
                                    raw_call = buf[:end_idx]
                                    buf = buf[end_idx + len(TOOL_CLOSE) :]
                                    in_tool = False
                                    tc = parse_single_tool_call(raw_call, allowed, workspace_root=workspace_root)
                                    if tc is not None:
                                        tc_delta = {
                                            "index": tool_count,
                                            "id": tc["id"],
                                            "type": "function",
                                            "function": tc["function"],
                                        }
                                        tool_count += 1
                                        metrics["tool_calls"] += 1
                                        send_chunk({"tool_calls": [tc_delta]})
                                    else:
                                        send_chunk({"content": TOOL_OPEN + raw_call + TOOL_CLOSE})
                                else:
                                    break

                    if buf:
                        if in_tool:
                            tc = parse_single_tool_call(buf, allowed, workspace_root=workspace_root)
                            if tc is not None:
                                tc_delta = {
                                    "index": tool_count,
                                    "id": tc["id"],
                                    "type": "function",
                                    "function": tc["function"],
                                }
                                tool_count += 1
                                metrics["tool_calls"] += 1
                                send_chunk({"tool_calls": [tc_delta]})
                            else:
                                send_chunk({"content": TOOL_OPEN + buf})
                        else:
                            send_chunk({"content": buf})

                    metrics["tokens"] += out_toks
                    if tool_count > 0:
                        finish_reason = "tool_calls"
                    elif out_toks >= max_tokens:
                        finish_reason = "length"
                    else:
                        finish_reason = "stop"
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
            raw_text = "".join(chunks)
            if tools:
                clean_text, parsed_calls = extract_tool_calls(raw_text, allowed, workspace_root=workspace_root)
            else:
                clean_text, parsed_calls = raw_text.strip(), []
            metrics["tool_calls"] += len(parsed_calls)
            msg_obj: dict[str, Any] = {"role": "assistant", "content": clean_text}
            if parsed_calls:
                msg_obj["tool_calls"] = parsed_calls
                finish_reason = "tool_calls"
            else:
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
                            "message": msg_obj,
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
                        "tool_calling": True,
                        "elapsed_ms": dt_ms,
                        "tok_per_s": round(out_toks / max(dt_ms / 1000.0, 1e-6), 1),
                    },
                },
            )

    return OpenAiHandler


def main() -> None:
    ap = argparse.ArgumentParser(
        description="Local Alien-Candle OpenAI-compatible HTTP/SSE server with tool calling"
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
    ap.add_argument(
        "--no-prefer-tools",
        action="store_true",
        help="Disable default tool-first system steering",
    )
    ap.add_argument(
        "--workspace",
        default=os.environ.get("ALIEN_WORKSPACE", ""),
        help="Optional fallback workspace root for normalizing absolute file tool paths",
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
    metrics: dict[str, Any] = {
        "started_at": time.time(),
        "requests": 0,
        "tokens": 0,
        "tool_calls": 0,
    }
    prefer_tools_default = not args.no_prefer_tools
    handler_cls = make_handler(
        engine,
        args.model_id,
        args.backing_model,
        args.api_key,
        prefer_tools_default,
        args.workspace,
        metrics,
    )
    server = ThreadingHTTPServer((args.host, args.port), handler_cls)
    print(
        f"[READY] alien-candle bridge listening on http://{args.host}:{args.port} "
        f"model={args.model_id} backing={args.backing_model} tool_calling=true "
        f"prefer_tools={prefer_tools_default} load_ms={engine.load_ms} max_ctx={engine.limit}",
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
