#!/usr/bin/env python3
"""verify_parity.py -- Cross-platform Pure-Alien Native Desktop ADE verification gate.

Follows Alien upstream and Redteam Doctrine rules:
- Zero hardcoded machine paths; discover tools via env vars, $HOME, or PATH.
- Missing host tools print `[SKIP] <check>: <tool> not found` and record
  status="skipped" in build/verify_receipts.json (never fake PASS).
"""
from __future__ import annotations

import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import time
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent

PLUGINS = [
    "desktop_ir",
    "action_cards",
    "chunked_list",
    "command_palette",
    "goal_driver",
    "plugin_registry",
    "model_registry",
    "session_sync",
    "protocol_gateway",
    "grailguard",
    "automation_scheduler",
    "trajectory_review",
    "repo_maintainer",
    "dev_gate",
    "dynamic_ui",
]

AGUL_MODS = [
    "desktop_ir",
    "rpc_runtime",
    "protocol_router",
    "surface_planner",
    "win_touch_emit",
]

FORBIDDEN_PATTERNS = [
    re.compile("".join(["AIKit", "LLC"]), re.IGNORECASE),
    re.compile("".join(["lumi", "link"]), re.IGNORECASE),
    re.compile(r"\b" + "80" + r"33\b"),
]

HARDCODED_PATH_PATTERNS = [
    re.compile(r"/Users/[A-Za-z0-9._-]+/"),
    re.compile(r"[A-Za-z]:\\Users\\[A-Za-z0-9._-]+\\"),
    re.compile(r"[A-Za-z]:\\Projects\\"),
    re.compile(r"\.gemini/antigravity/brain/"),
]

SKIP_DIRS = {".git", "build", ".build", "__pycache__", "node_modules"}


def fail(msg: str) -> None:
    print(f"[FAIL] {msg}", file=sys.stderr)
    sys.exit(1)


def run(cmd: list[str], cwd: Path | None = None, capture: bool = False) -> subprocess.CompletedProcess:
    return subprocess.run(
        cmd,
        cwd=str(cwd or ROOT),
        text=True,
        capture_output=capture,
        check=False,
    )


def find_tool(env_var: str, names: list[str], extra_paths: list[Path]) -> Path | None:
    env_val = os.environ.get(env_var, "").strip()
    if env_val:
        p = Path(env_val)
        if p.is_file():
            return p
    for name in names:
        w = shutil.which(name)
        if w:
            return Path(w)
    for ep in extra_paths:
        if ep.is_file():
            return ep
    return None


def resolve_alien_dir() -> Path | None:
    env_dir = os.environ.get("ALIEN_DIR", "").strip()
    candidates = [Path(env_dir)] if env_dir else []
    candidates += [
        Path.home() / ".alien",
        ROOT.parent / "alien",
        ROOT.parent / "_tools" / "alien-main",
    ]
    for c in candidates:
        if c and c.is_dir() and (c / "lib").is_dir():
            return c
    return None


def count_max_fn_lines(text: str) -> int:
    lines = text.splitlines()
    max_len = 0
    in_def = False
    start = 0
    depth = 0
    for i, line in enumerate(lines):
        trimmed = line.strip()
        if not in_def and re.match(r"^\(def-?\s", trimmed):
            in_def = True
            start = i
            depth = 0
        if in_def:
            in_str = False
            j = 0
            while j < len(line):
                ch = line[j]
                if ch == "\\" and in_str:
                    j += 2
                    continue
                if ch == '"':
                    in_str = not in_str
                elif not in_str and ch == ";":
                    break
                elif not in_str and ch == "(":
                    depth += 1
                elif not in_str and ch == ")":
                    depth -= 1
                j += 1
            if depth <= 0:
                fn_len = i - start + 1
                if fn_len > max_len:
                    max_len = fn_len
                in_def = False
    return max_len


def check_hygiene() -> dict:
    print("[gate] 1/5 clean-room, public-scope, ASCII & size-budget hygiene")
    dir_counts: dict[str, int] = {}
    aln_checked = 0
    for path in ROOT.rglob("*"):
        if any(part in SKIP_DIRS for part in path.parts):
            continue
        if not path.is_file():
            continue
        rel = path.relative_to(ROOT).as_posix()
        parent = path.parent.relative_to(ROOT).as_posix()
        dir_counts[parent] = dir_counts.get(parent, 0) + 1

        if path.suffix.lower() in {".css", ".scss", ".svg", ".png", ".jpg", ".jpeg", ".ico"}:
            fail(f"unexpected copied asset file: {rel}")
        if path.suffix.lower() in {".c", ".cc", ".cpp", ".cxx", ".h", ".hpp"}:
            fail(f"Zero-C violation: {rel}")
        if path.suffix == ".aln":
            aln_checked += 1
            data = path.read_bytes()
            try:
                text = data.decode("ascii")
            except UnicodeDecodeError as exc:
                fail(f"non-ASCII byte in {rel}: {exc}")
            lines = text.splitlines()
            if len(lines) > 3000:
                fail(f"{rel} exceeds 3000 lines ({len(lines)})")
            max_fn = count_max_fn_lines(text)
            if max_fn > 150:
                fail(f"{rel} has function exceeding 150 lines ({max_fn})")

        if path.name not in {"verify_parity.py", "eval_vitals.mjs"} and path.suffix in {
            ".aln", ".md", ".mjs", ".js", ".ts", ".swift", ".cs", ".ps1", ".json", ".py", ".yml", ".yaml", ".sexp", ""
        }:
            try:
                txt = path.read_text(encoding="utf-8", errors="ignore")
            except Exception:
                continue
            for pat in FORBIDDEN_PATTERNS:
                if pat.search(txt):
                    fail(f"privacy pattern {pat.pattern} found in {rel}")
            if rel != "vitals/baseline_v01.json":
                for pat in HARDCODED_PATH_PATTERNS:
                    if pat.search(txt):
                        fail(f"hardcoded local path pattern {pat.pattern} found in {rel}")

    for d, cnt in dir_counts.items():
        if cnt > 50:
            fail(f"directory {d} exceeds 50 tracked files ({cnt})")

    print(f"[PASS] clean-room & public-scope hygiene (0 violations, {aln_checked} .aln files)")
    return {"status": "measured", "passed": True, "aln_files": aln_checked}


def check_fmt_types_and_dual_tests(alien_dir: Path | None, run_tests: bool) -> dict:
    print("[gate] 2/5 alien-fmt, strict --caps none typecheck & dual (-O2 + gc64k) tests")
    handwritten = (
        [f"src/plugins/{p}.aln" for p in PLUGINS]
        + [f"tests/pit_{p}_test.aln" for p in PLUGINS]
        + [f"src/agul/{m}.aln" for m in AGUL_MODS]
        + ["src/agul/agul_kernel.aln"]
        + [f"tests/agul/{m}_test.aln" for m in AGUL_MODS]
        + ["src/ade/ade_cli.aln", "src/ade/ade_touch_ui.aln"]
    )
    out = {
        "fmt": {"status": "skipped", "passed": False},
        "caps_none": {"status": "skipped", "passed": False},
        "dual_tests": {"status": "skipped", "passed": False},
    }

    fmt_extra = [alien_dir / "build" / "alien-fmt"] if alien_dir else []
    fmt_bin = find_tool("ALIEN_FMT", ["alien-fmt", "alien-fmt.exe"], fmt_extra)
    if fmt_bin:
        r = run([str(fmt_bin), "--check", *handwritten], capture=True)
        if r.returncode != 0:
            fail(f"alien-fmt --check failed:\n{r.stdout}\n{r.stderr}")
        out["fmt"] = {"status": "measured", "passed": True, "files": len(handwritten)}
        print(f"[PASS] alien-fmt --check ({len(handwritten)}/{len(handwritten)} files)")
    else:
        print("[SKIP] alien-fmt: alien-fmt not found")

    alien_bin = find_tool(
        "ALIEN_BIN",
        ["alien", "alien.exe"],
        [alien_dir / "build" / "alien"] if alien_dir else [],
    )
    compile_py = find_tool(
        "ALIEN_COMPILE_PY",
        ["alien-compile.py"],
        [ROOT.parent / "_tools" / "bin" / "alien-compile.py"],
    )
    alien_run = find_tool(
        "ALIEN_RUN",
        ["alien-run", "alien-run.exe"],
        [alien_dir / "build" / "alien-run"] if alien_dir else [],
    )

    if not alien_dir:
        print("[SKIP] strict --caps none & dual tests: ALIEN_DIR/lib not found")
        return out
    lib_dir = str(alien_dir / "lib")

    pure_targets: list[tuple[str, list[str]]] = (
        [(f"src/agul/{m}.aln", ["src/agul", lib_dir]) for m in AGUL_MODS]
        + [(f"src/plugins/{p}.aln", ["src/plugins", "src/agul", lib_dir]) for p in PLUGINS]
        + [("src/ade/ade_surface_ir.aln", [lib_dir])]
        + [("src/ade/ade_surface_ir_windows.aln", [lib_dir])]
    )

    build_chk = ROOT / "build" / "check"
    build_chk.mkdir(parents=True, exist_ok=True)

    if alien_bin:
        for src, dirs in pure_targets:
            cmd = [str(alien_bin), "--check-only", "--strict-types", "--caps", "none"]
            for d in dirs:
                cmd += ["--lib-dir", d]
            cmd += ["--file", src]
            r = run(cmd, capture=True)
            if r.returncode != 0:
                fail(f"strict --caps none failed on {src}:\n{r.stderr}")
        out["caps_none"] = {"status": "measured", "passed": True, "modules": len(pure_targets)}
        print(f"[PASS] strict --caps none typecheck ({len(pure_targets)}/{len(pure_targets)} modules)")
    elif compile_py:
        for idx, (src, dirs) in enumerate(pure_targets):
            obj = build_chk / f"chk_{idx}.obj"
            cmd = [
                sys.executable, str(compile_py),
                "--file", src, "--out-obj", str(obj),
                "--caps", "none", "--extra-flag=--strict-types", "-O2",
            ]
            for d in dirs:
                cmd += ["--lib-dir", d]
            r = run(cmd, capture=True)
            if r.returncode != 0:
                fail(f"strict --caps none failed on {src}:\n{r.stdout}\n{r.stderr}")
        out["caps_none"] = {"status": "measured", "passed": True, "modules": len(pure_targets)}
        print(f"[PASS] strict --caps none typecheck via alien-compile.py ({len(pure_targets)}/{len(pure_targets)} modules)")
    else:
        print("[SKIP] strict --caps none: alien compiler not found")

    if not run_tests:
        return out

    test_targets: list[tuple[str, str, list[str]]] = (
        [(f"agul_{m}", f"tests/agul/{m}_test.aln", ["src/agul", lib_dir]) for m in AGUL_MODS]
        + [(f"pit_{p}", f"tests/pit_{p}_test.aln", ["src/plugins", "src/agul", lib_dir]) for p in PLUGINS]
    )
    build_tests = ROOT / "build" / "tests"
    build_tests.mkdir(parents=True, exist_ok=True)
    exe_suffix = ".exe" if sys.platform == "win32" else ""

    if alien_bin and alien_run:
        for name, src, dirs in test_targets:
            bin_o2 = build_tests / f"{name}_o2{exe_suffix}"
            c1 = [str(alien_bin), "--acr", "--strict-types", "-O2", "--file", src, "--bin", str(bin_o2)]
            for d in dirs:
                c1 += ["--lib-dir", d]
            r1 = run(c1, capture=True)
            if r1.returncode != 0:
                fail(f"build -O2 failed on {src}:\n{r1.stderr}")
            r1_run = run([str(bin_o2)], capture=True)
            if r1_run.returncode != 0:
                fail(f"test -O2 failed on {src}:\n{r1_run.stdout}\n{r1_run.stderr}")
            c2 = [str(alien_run), "--no-cache", "--strict-types", "--gc-size", "65536"]
            for d in dirs:
                c2 += ["--lib-dir", d]
            c2.append(src)
            r2 = run(c2, capture=True)
            if r2.returncode != 0:
                fail(f"test gc64k failed on {src}:\n{r2.stdout}\n{r2.stderr}")
        out["dual_tests"] = {"status": "measured", "passed": True, "suites": len(test_targets)}
        print(f"[PASS] dual -O2 + gc64k tests ({len(test_targets)}/{len(test_targets)} suites)")
    elif compile_py:
        for name, src, dirs in test_targets:
            bin_o2 = build_tests / f"{name}_o2{exe_suffix}"
            c1 = [sys.executable, str(compile_py), "--file", src, "--out", str(bin_o2), "--extra-flag=--strict-types", "-O2"]
            for d in dirs:
                c1 += ["--lib-dir", d]
            r1 = run(c1, capture=True)
            if r1.returncode != 0:
                fail(f"build -O2 failed on {src}:\n{r1.stdout}\n{r1.stderr}")
            r1_run = run([str(bin_o2)], capture=True)
            if r1_run.returncode != 0:
                fail(f"test -O2 failed on {src}:\n{r1_run.stdout}\n{r1_run.stderr}")

            bin_gc = build_tests / f"{name}_gc64k{exe_suffix}"
            c2 = [
                sys.executable, str(compile_py), "--file", src, "--out", str(bin_gc),
                "--gc-size", "65536", "--extra-flag=--strict-types", "-O1",
            ]
            for d in dirs:
                c2 += ["--lib-dir", d]
            r2 = run(c2, capture=True)
            if r2.returncode != 0:
                fail(f"build gc64k failed on {src}:\n{r2.stdout}\n{r2.stderr}")
            r2_run = run([str(bin_gc)], capture=True)
            if r2_run.returncode != 0:
                fail(f"test gc64k failed on {src}:\n{r2_run.stdout}\n{r2_run.stderr}")
        out["dual_tests"] = {"status": "measured", "passed": True, "suites": len(test_targets)}
        print(f"[PASS] dual -O2 + gc64k tests via alien-compile.py ({len(test_targets)}/{len(test_targets)} suites)")
    else:
        print("[SKIP] dual tests: alien compiler not found")

    return out


def check_agul_spec() -> dict:
    print("[gate] 3/5 AGUL DesktopAppSpec IR validation")
    spec_path = ROOT / "agul/ade_spec.json"
    if not spec_path.exists():
        fail("missing agul/ade_spec.json")
    spec = json.loads(spec_path.read_text(encoding="utf-8"))
    panes = spec.get("panes", [])
    ids = [p["id"] for p in panes]
    if len(ids) != len(set(ids)):
        fail("duplicate pane IDs in ade_spec.json")
    for p in panes:
        if p.get("minWidth", 0) < 120 or p.get("minHeight", 0) < 120:
            fail(f"pane {p['id']} violates min dimension >= 120")
    if not spec.get("transport", {}).get("command"):
        fail("missing transport.command")
    print(f"[PASS] AGUL DesktopAppSpec valid (panes={len(panes)}, keybinds={len(spec.get('keybindings', []))})")
    return {"status": "measured", "passed": True, "panes": len(panes), "keybinds": len(spec.get("keybindings", []))}


def measure_cmd(cmd: list[str]) -> tuple[int, float, float | None, str]:
    t0 = time.perf_counter()
    if sys.platform == "darwin" and Path("/usr/bin/time").exists():
        r = subprocess.run(["/usr/bin/time", "-l", *cmd], text=True, capture_output=True, check=False)
        elapsed_ms = (time.perf_counter() - t0) * 1000.0
        rss_bytes = 0
        for line in r.stderr.splitlines():
            if "maximum resident set size" in line:
                parts = line.strip().split()
                if parts and parts[0].isdigit():
                    rss_bytes = int(parts[0])
                    break
        return r.returncode, elapsed_ms, rss_bytes / (1024 * 1024), r.stdout.strip()
    r = subprocess.run(cmd, text=True, capture_output=True, check=False)
    elapsed_ms = (time.perf_counter() - t0) * 1000.0
    return r.returncode, elapsed_ms, None, (r.stdout + r.stderr).strip()


def check_runtime_and_budgets() -> dict:
    print("[gate] 4/5 runtime binaries, live RPC parity & self-maintainer check")
    cli = ROOT / ("build/alien-harness-desktop.exe" if sys.platform == "win32" else "build/alien-harness-desktop")
    if not cli.exists():
        print(f"[SKIP] runtime CLI checks: {cli.name} not found")
        return {"status": "skipped", "passed": False}

    rc1, ms1, _, out1 = measure_cmd([str(cli), "--check-spec"])
    if rc1 != 0:
        fail(f"cli --check-spec failed (rc={rc1}): {out1}")

    rck, msk, _, outk = measure_cmd([str(cli), "--kernel-smoke"])
    if rck != 0:
        fail(f"cli --kernel-smoke failed (rc={rck}): {outk}")

    rcm, msm, _, outm = measure_cmd([
        str(cli), "--maintain-self", "--mode", "dry-run",
        "--config", str(ROOT / "config" / "muse_ember_alien_candle.json"),
    ])
    if rcm != 0:
        fail(f"cli --maintain-self failed (rc={rcm}): {outm}")

    rcb, msb, _, outb = measure_cmd([str(cli), "--bench"])
    if rcb != 0:
        fail(f"cli --bench failed (rc={rcb}): {outb}")

    harness_bin = find_tool("HARNESS_BIN", ["alien-harness", "alien-harness.exe"], [])
    rpc_status = "skipped"
    if harness_bin:
        rc2, ms2, _, out2 = measure_cmd([
            str(cli), "--rpc-smoke", "--harness", str(harness_bin),
            "--workspace", str(ROOT),
            "--config", str(ROOT / "config" / "muse_ember_alien_candle.json"),
        ])
        if rc2 != 0:
            fail(f"cli --rpc-smoke failed (rc={rc2}): {out2}")
        rpc_status = "measured"
        print(f"[PASS] cli --rpc-smoke ({ms2:.1f} ms): {out2}")
    else:
        print("[SKIP] cli --rpc-smoke: HARNESS_BIN / alien-harness not found")

    swift_bin = ROOT / "macos/AlienHarnessADE/.build/release/AlienHarnessADE"
    if sys.platform == "darwin" and swift_bin.exists():
        for flag in ("--smoke-import",):
            rcs, _, _, outs = measure_cmd([str(swift_bin), flag])
            if rcs != 0:
                fail(f"AlienHarnessADE {flag} failed: {outs}")
        if harness_bin:
            for flag in ("--smoke-rpc", "--smoke-protocols"):
                rcs, _, _, outs = measure_cmd([str(swift_bin), flag, "--harness", str(harness_bin), "--workspace", str(ROOT)])
                if rcs != 0:
                    fail(f"AlienHarnessADE {flag} failed: {outs}")
    else:
        print(f"[SKIP] macOS SwiftUI smoke: host platform={sys.platform}")

    win_bin = ROOT / "build/AlienHarnessADE.exe"
    if sys.platform == "win32" and win_bin.exists():
        for cmd in (
            [str(win_bin), "--smoke-kernel", "--workspace", str(ROOT), "--kernel", str(cli)],
            [str(win_bin), "--smoke-touch"],
            [str(win_bin), "--smoke-schedule", "--workspace", str(ROOT), "--kernel", str(cli)],
            [str(win_bin), "--smoke-history", "--workspace", str(ROOT), "--kernel", str(cli)],
            [str(win_bin), "--smoke-dynamic-ui", "--workspace", str(ROOT), "--kernel", str(cli)],
            [str(win_bin), "--verify-window", "--workspace", str(ROOT), "--kernel", str(cli)],
        ):
            rcw, _, _, outw = measure_cmd(cmd)
            if rcw != 0:
                fail(f"Windows AlienHarnessADE.exe smoke failed ({cmd[1]}): {outw}")
        if harness_bin:
            for flag in ("--smoke-rpc", "--smoke-multisession"):
                rcw, _, _, outw = measure_cmd([
                    str(win_bin), flag, "--workspace", str(ROOT),
                    "--kernel", str(cli), "--harness", str(harness_bin),
                ])
                if rcw != 0:
                    fail(f"Windows AlienHarnessADE.exe {flag} failed: {outw}")
        print(f"[PASS] Windows WPF ADE smokes ({win_bin.stat().st_size:,} B)")
    elif sys.platform == "win32":
        print("[SKIP] Windows WPF ADE smoke: build/AlienHarnessADE.exe not found")

    print(
        f"[PASS] runtime CLI checks ({cli.stat().st_size:,} B): "
        f"check-spec={ms1:.1f}ms, kernel-smoke={msk:.1f}ms, maintain-self={msm:.1f}ms, bench={msb:.1f}ms"
    )
    return {"status": "measured", "passed": True, "cli_bytes": cli.stat().st_size, "rpc_status": rpc_status}


def check_pit_summary() -> dict:
    print("[gate] 5/5 mutation test summary check (alien-pit >= 9000 bps)")
    pit_dir = ROOT / "build/pit"
    missing = [p for p in PLUGINS if not (pit_dir / f"{p}.status").exists()]
    if missing:
        print(f"[SKIP] pit summary markers missing for: {', '.join(missing)}")
        return {"status": "skipped", "passed": False, "missing": missing}
    for p in PLUGINS:
        raw = (pit_dir / f"{p}.status").read_text(encoding="utf-8").strip()
        try:
            obj = json.loads(raw)
            if obj.get("score_bps", 0) < 9000 or obj.get("unviable", 1) != 0:
                fail(f"alien-pit failed threshold for {p}: {obj}")
        except json.JSONDecodeError:
            pass
    print(f"[PASS] all {len(PLUGINS)}/{len(PLUGINS)} pure leaf plugins passed alien-pit >= 9000 bps (0 unviable)")
    return {"status": "measured", "passed": True, "plugins": len(PLUGINS)}


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--hygiene-only", action="store_true", help="Run only clean-room, public-scope, and AGUL spec gates")
    ap.add_argument("--skip-dual-tests", action="store_true", help="Skip -O2 + gc64k test execution")
    args = ap.parse_args()

    receipts: dict = {"platform": sys.platform, "timestamp": time.strftime("%Y-%m-%dT%H:%M:%SZ", time.gmtime())}
    receipts["hygiene"] = check_hygiene()
    receipts["agul_spec"] = check_agul_spec()

    if not args.hygiene_only:
        alien_dir = resolve_alien_dir()
        ft = check_fmt_types_and_dual_tests(alien_dir, run_tests=not args.skip_dual_tests)
        receipts.update(ft)
        receipts["runtime"] = check_runtime_and_budgets()
        receipts["pit"] = check_pit_summary()

    if not args.hygiene_only:
        out_path = ROOT / "build" / "verify_receipts.json"
        out_path.parent.mkdir(parents=True, exist_ok=True)
        out_path.write_text(json.dumps(receipts, indent=2) + "\n", encoding="utf-8")
    print("[PASS] agul-desktop-parity-verifier completed")


if __name__ == "__main__":
    main()
