# AGENTS.md -- alien-harness-desktop

Pure-Alien Native Desktop ADE and clean-room plugins built with AGUL Desktop IR,
AlienTouch (`AM_PROFILE_UI_V1`), native macOS Swift 6 / SwiftUI, and live
`alien-harness --mode rpc`.

## Rules

1. **Clean-room only**: Re-implement behavior from audited capability/UX contracts
   only. Zero verbatim copy of JS/CSS/SVG/icons/brand assets from external apps.
2. **Privacy**: Never commit internal/private repository names, issue IDs, or
   credentials.
3. **Pure-Alien discipline**:
   - All `.aln` files must be strict 7-bit ASCII.
   - `<= 3000` lines per file, `<= 150` lines per function.
   - Every handwritten `.aln` file must pass `alien-fmt --check`.
   - Every pure leaf plugin (`src/plugins/*.aln`) and emitted IR
     (`src/ade/ade_surface_ir.aln`) must pass
     `alien --check-only --strict-types --caps none`.
   - Every pure leaf plugin must pass mutation testing (`alien-pit`) at
     `>= 9000 bps` with `0` unviable mutants.
   - Companion tests must pass under both `-O2` and `--gc-size 65536`.

## Commands

- `make agul-emit` -- Regenerate `agul/ade_spec.json`, `src/ade/ade_surface_ir.aln`, and `docs/dsh_parity_matrix.json`.
- `make fmt-check` -- Run `alien-fmt --check` on handwritten `.aln` files.
- `make check` -- Strict typecheck (`--caps none`) on all leaf plugins and emitted IR.
- `make test` -- Compile and run all `tests/pit_*_test.aln` suites under `-O2` and `--gc-size 65536`.
- `make pit` -- Run mutation testing (`alien-pit`) across all 6 pure leaf plugins (`>= 9000 bps`, `0` unviable).
- `make touch-emit` -- Emit `build/ade_touch_ui.ambc`, headless Swift package, and macOS SwiftUI codegen.
- `make swift-build` -- Build `macos/AlienHarnessADE` in release mode and run `--smoke-rpc`.
- `make e2e` -- Build `build/alien-harness-desktop` and run `--check-spec`, `--rpc-smoke`, and `--bench`.
- `make verify` -- Run the full `scripts/verify_parity.py` gate.
