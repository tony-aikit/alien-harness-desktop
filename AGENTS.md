# AGENTS.md -- alien-harness-desktop

Pure-Alien Native Desktop ADE, clean-room plugin suite (14 leaf plugins), and
built-in default Repo Maintainer built with AGUL Desktop IR (`alien-touch-macos`
+ `alien-touch-windows`), AlienTouch (`AM_PROFILE_UI_V1`), native macOS Swift 6 /
SwiftUI, native Windows x64 WPF, local Alien-Candle inference (`muse-ember-1.1`
custom profile), and live `alien-harness --mode rpc`.

## Canonical Standards and Doctrines

Read these upstream and repository doctrine documents before making changes:

- Alien Upstream AGENTS: `https://github.com/alienlang/alien/blob/main/AGENTS.md`
- Alien Performance Playbook: `https://github.com/alienlang/alien/blob/main/docs/agent-roles/perf.md`
- Alien Reviewer Playbook: `https://github.com/alienlang/alien/blob/main/docs/agent-roles/reviewer.md`
- Alien Docs and CI Playbook: `https://github.com/alienlang/alien/blob/main/docs/agent-roles/docs-ci.md`
- Repository Doctrine (AI Kit Studio D-00..D-07 / BP-M1..BP-M14 + Redteam Doctrine + Maintainer Contract): [docs/DOCTRINE.md](docs/DOCTRINE.md)

## Rules

- Clean-room only: Re-implement behavior from audited capability/UX contracts
  only. Zero verbatim copy of JS/CSS/SVG/icons/brand assets from external apps.
- Public scope and privacy: Never commit private org/repo names, internal issue
  IDs, credentials, or hardcoded local filesystem paths. Discover binaries via
  env vars, `$HOME`, or `PATH`.
- Zero-C rule: Write zero new C/C++ files (`.c/.cc/.cpp/.cxx/.h/.hpp`).
- Pure-Alien discipline:
  - All `.aln` files must be strict 7-bit ASCII with LF line endings.
  - At most 3000 lines per file, at most 150 lines per function (target
    80-100) with a `;;` docblock directly above each function, and at most 50
    tracked files per directory.
  - Every handwritten `.aln` file must pass `alien-fmt --check`.
  - All 14 pure leaf plugins (`src/plugins/*.aln`, including `repo_maintainer.aln`
    and `dev_gate.aln`), 5 pure AGUL modules
    (`src/agul/*.aln`, including `win_touch_emit.aln`), and emitted IR
    (`src/ade/ade_surface_ir.aln`, `src/ade/ade_surface_ir_windows.aln`) must pass
    `alien --check-only --strict-types --caps none`.
  - Every pure leaf plugin must pass mutation testing (`alien-pit`) at
    `>= 9000 bps` with `0` unviable mutants.
  - Companion tests must pass under both `-O2` and `--gc-size 65536`.
- Built-in Repo Maintainer safety:
  - Upstream (`tuannx/alien-harness-desktop`) is strictly read-only.
  - Dry-run is enabled by default; fork-only writes use `auto/*`, `fix/*`,
    `feat/*`, or `maint/*` branches and never open Draft PRs (`BP-M11`).
  - Every commit carries an independent review trailer:
    `Reviewed-By: <model>[, ...] (0C/0H/0M[/NL])`.
  - Pin exact upstream compiler SHA in `ALIEN_REV` and govern non-`.aln` paths
    in `.alien-repo.sexp`.

## Commands

- `make agul-emit` -- Regenerate `src/ade/ade_surface_ir.aln`, `src/ade/ade_surface_ir_windows.aln`, and `windows/AlienHarnessADE/Generated/AlienHarnessADETouchGenerated.cs` via Pure-Alien CLI.
- `make windows-ui` -- Build `build/AlienHarnessADE.exe` (native Windows x64 WPF ADE + Pure-Alien AGUL kernel) and run all Windows smokes (`scripts/build_windows_ui.ps1`).
- `make sync-models` -- Sync `config/models_registry.json` from `models.dev` (preserving `meta` and `alien-candle`).
- `make fmt-check` -- Run `alien-fmt --check` on all handwritten `.aln` files.
- `make check` -- Strict `--caps none` typecheck on all 14 leaf plugins, 5 AGUL modules, and emitted IR.
- `make test` -- Compile and run all AGUL and `tests/pit_*_test.aln` suites under `-O2` and `--gc-size 65536`.
- `make pit` -- Run cross-platform mutation testing (`scripts/run_pit.py`, `>= 9000 bps`, `0` unviable) across all 14 pure leaf plugins.
- `make maintain-self` -- Run built-in Repo Maintainer dry-run self-audit with `config/muse_ember_alien_candle.json`.
- `make vitals` -- Evaluate 7-axis `vitals/current_vitals.json` and deterministic `vitals/verdict.json`.
- `make doctrine-kpis` -- Measure live AI Kit Studio + Redteam + Alien upstream doctrine KPIs.
- `make e2e` -- Build `build/alien-harness-desktop` and run `--check-spec`, `--kernel-smoke`, `--maintain-self`, `--rpc-smoke`, and `--acp-smoke`.
- `make verify` -- Run cross-platform `scripts/verify_parity.py` gate (reports `[SKIP]` for unavailable host tools, never fake PASS).
