# AGENTS.md -- alien-harness-desktop

Pure-Alien Native Desktop ADE, clean-room plugin suite (15 leaf plugins), and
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
- LLM Interactive UI Authoring Playbook (AGUL Dynamic Canvas + Native Panes): [docs/LLM_UI_AUTHORING.md](docs/LLM_UI_AUTHORING.md)

## Dynamic Interactive UI Authoring (Zero-Rebuild AGUL Canvas)

When the user asks for an interactive dashboard, configurator form, filterable table, triage
checklist, or custom visual workflow, you can render deep native WPF/AGUL interactive UIs
immediately without rebuilding the desktop app:

1. **Inline chat surface:** emit a fenced ```` ```agul-ui ```` JSON block directly in your reply.
2. **Persistent hot-reload panel:** call `write` with workspace-relative path
   `.alien-harness/ui/<surface-id>.json` (auto-loaded in the Right Dock **Canvas** tab).
3. **Validated schema (`src/plugins/dynamic_ui.aln`):**
   - `id` (`[a-z0-9][a-z0-9_-]*`, 1..48 chars), `title` (1..120 chars), `slot` (`inline` | `right-dock` | `both`), `components` (1..64 nodes, depth `<= 6`).
   - Supported native widget `kind`s: `kpi_row`, `markdown`, `progress`, `tabs`, `card`, `table` (searchable/sortable/selectable), `checklist`, `form`, `field` (`text`, `textarea`, `number`, `select`, `checkbox`, `slider`), `code`, `action_bar`.
   - Supported button `actionKind`s: `emit_event` (returns `[UI_EVENT surface="..." action="..." kind="emit_event"] <json-state>`), `send_prompt` (interpolates `{{fieldId}}`), `slash_cmd`, and `exec_command` (always confirmation-gated).
   - Minimal canonical example:
     `{"version":1,"id":"audit-ui","title":"Repo Audit","slot":"both","components":[{"kind":"kpi_row","items":[{"label":"Vitals","value":"10/10","tone":"success"}]},{"kind":"form","id":"f1","fields":[{"kind":"field","id":"mod","label":"Module","fieldType":"select","options":["all","dynamic_ui"],"default":"all"},{"kind":"field","id":"min_bps","label":"Min PIT","fieldType":"slider","min":9000,"max":10000,"step":100,"default":9500}]},{"kind":"action_bar","actions":[{"id":"apply","label":"Apply","actionKind":"emit_event","style":"primary"}]}]}`
   - Read [docs/LLM_UI_AUTHORING.md](docs/LLM_UI_AUTHORING.md) for complete examples and native compile-time UI extension steps.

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
  - All 15 pure leaf plugins (`src/plugins/*.aln`, including `repo_maintainer.aln`,
    `dev_gate.aln`, and `dynamic_ui.aln`), 5 pure AGUL modules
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
