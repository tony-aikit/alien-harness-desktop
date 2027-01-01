# LLM Interactive UI Authoring Guide (AGUL Dynamic Canvas + Native Surfaces)

This playbook gives coding agents (`muse-ember-1.1` and any connected model) the exact schema,
2-way event protocol, safety constraints, and verification commands to create **deep,
interactive native desktop interfaces** in **Alien Harness ADE** without WebViews, HTML, or CSS.

---

## 1. Zero-Rebuild Runtime Dynamic UI (Recommended for Interactive Tools & Dashboards)

You can create or update rich native WPF interactive surfaces **live at runtime** using EITHER
of two delivery channels:

1. **Inline chat block (1-turn, zero file writes):** emit a fenced block tagged ```` ```agul-ui ````
   containing a single JSON object. Alien Harness ADE extracts, validates via the Pure-Alien
   AGUL kernel (`ui_validate_surface`, `ui_validate_kind`), and renders the native interactive
   widgets inline inside your message bubble (and also pins them to the Right Dock **Canvas** tab
   when `"slot"` is `"right-dock"` or `"both"`).
2. **Workspace hot-reload file (persistent panel):** call the `write` tool to write a JSON
   surface spec to a relative workspace path:
   - `.alien-harness/ui/<surface-id>.json`
   - Alien Harness ADE hot-reloads `.alien-harness/ui/*.json` immediately into the Right Dock
     **Canvas** tab while preserving live user form/table state across updates!

### 1.1 Top-Level Surface JSON Schema (Pure-Alien Validated)

```json
{
  "version": 1,
  "id": "repo-audit-panel",
  "title": "Repository Audit Panel",
  "subtitle": "Interactive controls backed by Pure-Alien AGUL validation",
  "slot": "both",
  "components": [ ]
}
```

Strict fail-closed rules enforced by `src/plugins/dynamic_ui.aln` (`--strict-types --caps none`):
- `id`: 1..48 lowercase ASCII characters matching `[a-z0-9][a-z0-9_-]*` (no uppercase, spaces,
  slashes, dots, or `..`).
- `title`: 1..120 characters.
- `slot`: one of `"inline"`, `"right-dock"`, or `"both"`.
- `components`: 1..64 total components, maximum nesting depth `<= 6`.
- Unknown component kinds (such as `webview`, `html`, `script`) are **rejected fail-closed**.

### 1.2 Supported Native Interactive Components (11 Kinds)

| `kind` | Purpose | Key Properties |
|---|---|---|
| `kpi_row` | Row of metric/KPI cards | `items: [{ label, value, delta?, tone? }]` (`tone`: `info`, `success`, `warn`, `danger`) |
| `markdown` | Selectable prose or tone callout box | `text`, `tone?` |
| `progress` | Labeled 0..100% progress bar | `label`, `value` (`0..100`), `tone?` |
| `tabs` | Multi-tab interactive container | `id`, `tabs: [{ id, label, components: [...] }]` |
| `card` | Grouped visual section | `title?`, `components: [...]` |
| `table` | Searchable, sortable, row-selectable table + CSV copy | `id`, `title?`, `filterable?`, `columns: [...]`, `rows: [[...]]` |
| `checklist` | Checkable task list with live `done/total` counter | `id`, `title?`, `items: [{ id, label, checked? }]` |
| `form` | Grouped form container binding inputs to live state | `id`, `title?`, `fields: [...]`, `components?` |
| `field` | Interactive input bound to `state[id]` | `id`, `label`, `fieldType` (`text`, `textarea`, `number`, `select`, `checkbox`, `slider`), `default?`, `options?`, `min?`, `max?`, `step?` |
| `code` | Monospace selectable code/diff viewer with `Copy` | `title?`, `language?`, `code` |
| `action_bar` | Interactive buttons triggering 2-way callbacks | `actions: [{ id, label, actionKind, style?, confirm?, promptTemplate?, slashCmd?, command? }]` |

### 1.3 Two-Way Action & Feedback Protocol (`[UI_EVENT ...]`)

Every button in an `action_bar` has an `actionKind` validated by Pure-Alien `ui_format_event`
(with automatic secret redaction via `mask_secrets`):

1. **`"emit_event"` (low risk, default):** captures all live form fields, sliders, checkboxes,
   checklist states, and selected table rows (`<tableId>_selected`, `selected_row`), and sends a
   structured message back to you in the active session:
   ```text
   [UI_EVENT surface="repo-audit-panel" action="apply_cfg" kind="emit_event"] {"target":"dev_gate","threshold":9500}
   ```
   When you receive a `[UI_EVENT ...]`, read the JSON payload, perform the requested tool calls
   (`read`, `grep`, `find`, `bash`, `edit`, `write`), and reply with updated results or an updated
   `agul-ui` surface (reusing the same `"id"` updates the panel in-place!).
2. **`"send_prompt"` (low risk):** expands `{{fieldId}}` placeholders inside `"promptTemplate"`
   from live surface state and sends the resulting prompt to the active session.
3. **`"slash_cmd"` (medium risk):** invokes a built-in harness slash command such as `"/verify"`,
   `"/cost"`, `"/graph"`, `"/diff"`, or `"/branches"`.
4. **`"exec_command"` (high risk — ALWAYS confirmation-gated):** expands `{{fieldId}}` inside
   `"command"`. The ADE refuses to dispatch until the human explicitly clicks **Confirm & Dispatch**
   in the inline amber confirmation guard.

### 1.4 Copy-Ready Interactive Surface Example

````markdown
```agul-ui
{
  "version": 1,
  "id": "plugin-triage",
  "title": "Plugin Mutation Triage",
  "subtitle": "Filter plugins, tune threshold, and trigger targeted actions",
  "slot": "both",
  "components": [
    {
      "kind": "kpi_row",
      "items": [
        { "label": "Plugins", "value": "15", "delta": "all pure", "tone": "success" },
        { "label": "AGUL Ops", "value": "31", "delta": "live", "tone": "info" }
      ]
    },
    {
      "kind": "table",
      "id": "plug_tbl",
      "title": "Leaf Plugins",
      "filterable": true,
      "columns": ["Plugin", "Focus", "Status"],
      "rows": [
        ["dynamic_ui.aln", "Interactive UI validation", "PASS"],
        ["repo_maintainer.aln", "Self-dogfood safety", "PASS"],
        ["dev_gate.aln", "Memory and complexity gates", "PASS"]
      ]
    },
    {
      "kind": "form",
      "id": "triage_form",
      "title": "Run Parameters",
      "fields": [
        { "kind": "field", "id": "focus", "label": "Target Plugin", "fieldType": "select", "options": ["dynamic_ui", "repo_maintainer", "dev_gate"], "default": "dynamic_ui" },
        { "kind": "field", "id": "min_bps", "label": "Minimum PIT (bps)", "fieldType": "slider", "min": 9000, "max": 10000, "step": 100, "default": 9500 },
        { "kind": "field", "id": "include_diff", "label": "Include git diff summary", "fieldType": "checkbox", "default": true }
      ]
    },
    {
      "kind": "action_bar",
      "actions": [
        { "id": "analyze_selection", "label": "Analyze Selected", "actionKind": "emit_event", "style": "primary" },
        { "id": "run_verify", "label": "Run /verify", "actionKind": "slash_cmd", "slashCmd": "/verify", "style": "success" }
      ]
    }
  ]
}
```
````

---

## 2. Permanent Compile-Time Native UI Extension (When Adding Core ADE Panes)

When a UI change should become a permanent built-in pane across releases rather than a dynamic
session surface:

1. **Declare pane/keybind in AGUL IR:** update `agul/ade_spec.json` and `src/agul/surface_planner.aln`
   (every pane must satisfy `minWidth >= 120`, `minHeight >= 120`, unique `id`).
2. **Add Pure-Alien state logic:** put pure deterministic state machines under `src/plugins/<name>.aln`
   (`--strict-types --caps none`, `<= 150` LOC/fn with `;;` docblocks, strict 7-bit ASCII) with
   companion `tests/pit_<name>_test.aln` achieving `alien-pit >= 9000 bps` and `0` unviable.
3. **Expose via AGUL kernel:** wire JSONL ops into `src/agul/agul_kernel.aln` and add self-check
   assertions in `run-kernel-self-check`.
4. **Update AlienTouch / Native Shells:**
   - Pure-Alien Touch tree: `src/ade/ade_touch_ui.aln` and Windows emitter `src/agul/win_touch_emit.aln`.
   - Windows x64 WPF shell (C# 5 ONLY — no `$"..."`, `?.`, `=>`, `out var`): `windows/AlienHarnessADE/`.
   - macOS SwiftUI shell: `macos/AlienHarnessADE/Sources/AlienHarnessADE/`.
5. **Regenerate & Verify Visually:**
   - `make agul-emit` (or `build/alien-harness-desktop.exe --emit-ir ... --emit-win-ui ...`)
   - `scripts/build_windows_ui.ps1 -SnapshotOut <temp-png>` -> visually inspect the snapshot!
   - `python scripts/verify_parity.py` + `node scripts/eval_vitals.mjs` (must maintain `10.00/10 PASS`).

---

## 3. Safety & Hygiene Checklist for LLM-Authored UI

- Always use **workspace-relative POSIX paths** (e.g. `.alien-harness/ui/my-panel.json`,
  `src/plugins/dynamic_ui.aln`), never absolute Windows drive paths.
- Never emit WebView, HTML, CSS, SVG, or external asset files.
- Never embed secrets or API keys in UI specs; all outgoing `[UI_EVENT]` payloads pass through
  Pure-Alien `mask_secrets`.
- Always mark shell-executing buttons as `"actionKind": "exec_command"` with `"confirm": true`
  so the human confirms before execution.
