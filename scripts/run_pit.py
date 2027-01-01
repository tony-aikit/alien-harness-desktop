#!/usr/bin/env python3
"""run_pit.py -- Cross-platform Pure-Alien mutation testing driver using alien-pit v0.2.0.

Uses the official Pure-Alien `alien-pit` binary for mutant discovery (`scan --json`)
and runs isolated parallel N-compile mutation execution on Windows (or delegates to
`alien-pit run` on POSIX when native `alien` is installed). Writes deterministic
JSON status receipts to `build/pit/<plugin>.status`.
"""
from __future__ import annotations

import argparse
from concurrent.futures import ThreadPoolExecutor, as_completed
import json
import os
import shutil
import subprocess
import sys
import tempfile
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


def find_tool(env_var: str, names: list[str], extra: list[Path]) -> Path | None:
    v = os.environ.get(env_var, "").strip()
    if v and Path(v).is_file():
        return Path(v)
    for n in names:
        w = shutil.which(n)
        if w:
            return Path(w)
    for p in extra:
        if p.is_file():
            return p
    return None


def resolve_alien_lib() -> Path:
    env_dir = os.environ.get("ALIEN_DIR", "").strip()
    cands = [Path(env_dir) / "lib"] if env_dir else []
    cands += [
        Path.home() / ".alien" / "lib",
        ROOT.parent / "alien" / "lib",
        ROOT.parent / "_tools" / "alien-main" / "lib",
    ]
    for c in cands:
        if c.is_dir():
            return c
    raise FileNotFoundError("Cannot locate ALIEN_DIR/lib; set ALIEN_DIR")


def eval_one_mutant(
    plugin: str,
    orig_bytes: bytes,
    mutant: dict,
    compile_py: Path | None,
    alien_bin: Path | None,
    alien_lib: Path,
    timeout_s: int,
) -> tuple[int, str]:
    mid = int(mutant["id"])
    start = int(mutant["start"])
    end = int(mutant["end"])
    repl = str(mutant["repl"]).encode("ascii")
    patched = orig_bytes[:start] + repl + orig_bytes[end:]

    with tempfile.TemporaryDirectory(prefix=f"pit_{plugin}_{mid}_") as td_str:
        td = Path(td_str)
        plug_dir = td / "plugins"
        agul_dir = td / "agul"
        shutil.copytree(ROOT / "src" / "plugins", plug_dir)
        shutil.copytree(ROOT / "src" / "agul", agul_dir)
        (plug_dir / f"{plugin}.aln").write_bytes(patched)
        if plugin == "desktop_ir":
            (agul_dir / "desktop_ir.aln").write_bytes(patched)

        test_src = ROOT / "tests" / f"pit_{plugin}_test.aln"
        exe = td / ("test.exe" if sys.platform == "win32" else "test")

        if alien_bin:
            bcmd = [
                str(alien_bin), "--no-cache", "--strict-types",
                "--lib-dir", str(plug_dir), "--lib-dir", str(agul_dir), "--lib-dir", str(alien_lib),
                "--file", str(test_src), "--link-exe", str(exe),
            ]
        else:
            bcmd = [
                sys.executable, str(compile_py),
                "--file", str(test_src), "--out", str(exe),
                "--lib-dir", str(plug_dir), "--lib-dir", str(agul_dir), "--lib-dir", str(alien_lib),
                "--extra-flag=--strict-types", "-O1",
            ]
        try:
            br = subprocess.run(bcmd, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=max(20, timeout_s * 6))
        except subprocess.TimeoutExpired:
            return mid, "unviable"
        if br.returncode != 0 or not exe.exists():
            return mid, "unviable"

        try:
            tr = subprocess.run([str(exe)], stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=timeout_s)
        except subprocess.TimeoutExpired:
            return mid, "timeout"
        if tr.returncode == 0:
            return mid, "survived"
        return mid, "killed"


def run_plugin_pit(
    plugin: str,
    pit_bin: Path,
    compile_py: Path | None,
    alien_bin: Path | None,
    alien_lib: Path,
    jobs: int,
    min_score: int,
    timeout_s: int,
    kinds: str,
) -> dict:
    target = ROOT / "src" / "plugins" / f"{plugin}.aln"
    scan_cmd = [str(pit_bin), "scan", str(target), "--json"]
    if kinds:
        scan_cmd += ["--kinds", kinds]
    scan_r = subprocess.run(
        scan_cmd,
        text=True,
        capture_output=True,
        check=False,
    )
    if scan_r.returncode != 0:
        raise RuntimeError(f"alien-pit scan failed for {plugin}: {scan_r.stderr}")
    scan_data = json.loads(scan_r.stdout)
    mutants = scan_data.get("mutants", [])
    orig_bytes = target.read_bytes()

    t0 = time.perf_counter()
    killed = 0
    timeout_cnt = 0
    survived = 0
    unviable = 0
    survived_details: list[dict] = []

    with ThreadPoolExecutor(max_workers=max(1, jobs)) as ex:
        futs = {
            ex.submit(eval_one_mutant, plugin, orig_bytes, m, compile_py, alien_bin, alien_lib, timeout_s): m
            for m in mutants
        }
        for fut in as_completed(futs):
            m = futs[fut]
            _, st = fut.result()
            if st == "killed":
                killed += 1
            elif st == "timeout":
                timeout_cnt += 1
            elif st == "survived":
                survived += 1
                survived_details.append({"id": m["id"], "line": m["line"], "fn": m["fn"], "orig": m["orig"], "repl": m["repl"]})
            else:
                unviable += 1

    total = len(mutants)
    viable = total - unviable
    score_bps = ((killed + timeout_cnt) * 10000 // viable) if viable > 0 else 10000
    elapsed_s = round(time.perf_counter() - t0, 2)
    passed = score_bps >= min_score and unviable == 0

    receipt = {
        "plugin": plugin,
        "target": f"src/plugins/{plugin}.aln",
        "total": total,
        "killed": killed,
        "timeout": timeout_cnt,
        "survived": survived,
        "unviable": unviable,
        "score_bps": score_bps,
        "min_score_bps": min_score,
        "passed": passed,
        "elapsed_s": elapsed_s,
        "survived_samples": sorted(survived_details, key=lambda x: x["id"])[:10],
    }

    pit_dir = ROOT / "build" / "pit"
    pit_dir.mkdir(parents=True, exist_ok=True)
    (pit_dir / f"{plugin}.status").write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")

    mark = "PASS" if passed else "FAIL"
    print(
        f"[{mark}] pit {plugin}: {score_bps/100:.2f}% ({score_bps} bps) | "
        f"total={total} killed={killed} timeout={timeout_cnt} survived={survived} unviable={unviable} ({elapsed_s}s)",
        flush=True,
    )
    return receipt


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--plugins", default="", help="Comma-separated subset of plugins (default: all 13)")
    ap.add_argument("--jobs", type=int, default=8, help="Parallel worker count")
    ap.add_argument("--min-score", type=int, default=9000, help="Minimum mutation score in bps")
    ap.add_argument("--timeout", type=int, default=5, help="Per-mutant test timeout in seconds")
    ap.add_argument("--kinds", default="standard", help="Mutator preset or CSV (default: standard)")
    args = ap.parse_args()

    pit_bin = find_tool(
        "ALIEN_PIT",
        ["alien-pit", "alien-pit.exe"],
        [Path.home() / ".local" / "bin" / "alien-pit", ROOT.parent / "_tools" / "bin" / "alien-pit.exe"],
    )
    if not pit_bin:
        print("[SKIP] alien-pit: alien-pit binary not found", file=sys.stderr)
        sys.exit(1)

    alien_bin = find_tool("ALIEN_BIN", ["alien", "alien.exe"], [])
    compile_py = find_tool(
        "ALIEN_COMPILE_PY",
        ["alien-compile.py"],
        [ROOT.parent / "_tools" / "bin" / "alien-compile.py"],
    )
    if not alien_bin and not compile_py:
        print("[FAIL] neither alien binary nor alien-compile.py found", file=sys.stderr)
        sys.exit(1)

    alien_lib = resolve_alien_lib()
    selected = [p.strip() for p in args.plugins.split(",") if p.strip()] if args.plugins else list(PLUGINS)

    results = []
    all_ok = True
    for p in selected:
        r = run_plugin_pit(p, pit_bin, compile_py, alien_bin, alien_lib, args.jobs, args.min_score, args.timeout, args.kinds)
        results.append(r)
        if not r["passed"]:
            all_ok = False

    tot_m = sum(r["total"] for r in results)
    tot_k = sum(r["killed"] + r["timeout"] for r in results)
    tot_u = sum(r["unviable"] for r in results)
    weighted_bps = (tot_k * 10000 // (tot_m - tot_u)) if (tot_m - tot_u) > 0 else 10000
    summary = {
        "plugins": len(results),
        "weighted_score_bps": weighted_bps,
        "total": tot_m,
        "killed_or_timeout": tot_k,
        "unviable": tot_u,
        "all_passed": all_ok,
        "results": results,
    }
    (ROOT / "build" / "pit" / "summary.json").write_text(json.dumps(summary, indent=2) + "\n", encoding="utf-8")
    print(f"[SUMMARY] alien-pit: {len(results)} plugins | weighted={weighted_bps/100:.2f}% ({tot_k}/{tot_m}, unviable={tot_u})")
    sys.exit(0 if all_ok else 1)


if __name__ == "__main__":
    main()
