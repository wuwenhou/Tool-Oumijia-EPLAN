# v0.8.0 — EDZ UI redesign (approved layout)

Baseline: 8e7eb8f6d8c60470cd84eb5f25f55cc853f120ef. Branch feature/edz-ui-v0.8.0.
Do not change released v0.7.3 or merge main. Version bump only after build/UAT planning.

## Approved UX
Two separate existing dialogs, same two-column layout, no sidebar, no extra navigation.
Light/Dark switch top right; same layout and remembered per-user theme. Flat EPLAN-inspired
neutral gray/blue; no imitation EPLAN logos, neon or unrelated features.
Left tree retains all selection/search actions. Right: Chi tiết tab contains only large
aspect-preserving image and vertical scrolling thumbnails on the right; zoom. No duplicate
property summary. Thuộc tính (Tất cả) retains every existing row/value, order, copy and scroll.
Import has no export options. Export reorganize scope/record type/packaging/paths as separate
sections; all six original record checkboxes retained, including combined addresses. Record
mode exports full types and disables per-part mode as before. Keep path fields, target preview,
selection status and logs. No change to import/export semantics, API or Data Portal actions.

## First commit
Shared theme toggle/persistence, shared tab/gallery controls, integrations into both forms,
split proportion, first export layout labels/order. The gallery deliberately has no image source
yet and defaults to the property tab: never show fabricated or unrelated product images.
Not compiled/UAT here. Native WinForms dark styling (headers, disabled, checkbox states, DPI)
needs testing and polish on Windows. Do not claim full implementation.

## Executor tasks
1. Read AGENTS.md and current MSI scripts. Check diff against released baseline and compile net48
   with installed 2022.0.3 API. Fix initial UI issues without changing handlers.
2. Implement image resolution: import use exact manifest part-package relation and picture entries
   with local bounded read-only decoding; export use documented EPLAN part picture properties
   and resolved EPLAN paths on UI thread. Never scan unrelated files or network. No speculative
   matching; empty state if absent/ambiguous. Macro schematic preview only from real supported
   embedded image or official API; no reconstruction of EMA geometry. No vendor sample assets
   committed. Use safe async disk/archive reads, cancel stale selection, dispose images/streams,
   enforce byte/dimension/count limits and test corrupt/oversize cases.
3. Polish UI to approved mockup; use native controls and preserve all property data and copy.
   Keep the light/dark theme preference shared across dialogs; no EPLAN settings mutation.
   Verify all export modes, disabled states, minimum size, 100/125/150% DPI, keyboard focus,
   selection persists through switching theme, no clipping, no UI freezes on large database.
4. Regression: compile both supported editions when APIs available; use test DB only, compare
   properties and EDZ output against baseline. No license changes, no production writes.
5. Build one MSI candidate for 2022.0.3 on VM, run install/repair/uninstall/upgrade/rollback
   regression; version metadata consistent; do not publish or merge until owner review.
   CI hosted runner lacks EPLAN API; do not upload vendor DLLs. Record SHA256 and logs,
   screenshots sanitized (no private project/parts data). Report PASS/FAIL/NOT RUN.
