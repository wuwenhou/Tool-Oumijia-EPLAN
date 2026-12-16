# M3 Windows runtime adapter harness — AGENT-01 handoff

## 0. Identity and provenance

| Item | Value |
|---|---|
| Repository | `wuwenhou/Tool-Oumijia-EPLAN` |
| Base branch / SHA | `feature/edz-ui-v0.8.0` @ `fa72a0620cc745f4b321ba551cc9a5a722c71119` |
| Donor branch / SHA | `agent/m3-windows-catalog-client` @ `d3875efc60a3c944f071a4b396721225d34e3565` |
| New branch | `agent/m3-windows-runtime-adapter-harness` |
| Previous (created-at) HEAD | `fa72a0620cc745f4b321ba551cc9a5a722c71119` |
| Implementation commit | `7cfa4a9715d947112cbe725bc610489159020c67` |
| Remote HEAD | verified with `git ls-remote origin refs/heads/agent/m3-windows-runtime-adapter-harness` |
| Account | `@kimlongxz3132003-wq` |

No branch merge was performed. The donor's 87-commit history was **not** merged into the UI branch. `git diff --stat fa72a06..d3875ef` was reviewed and only the needed projects/files were ported:

- `src/Oumijia.CatalogClient/**` (provider, snapshot, download, strict version header, filename identity)
- `src/Oumijia.OfflineLease/**` (isolated; still not used for customer downloads)
- `src/Oumijia.EdzReader/Catalog/{CatalogClientVersion,CatalogClientVersionConfiguration}.cs` + root `CatalogClientVersion.props`
- `tests/Oumijia.CatalogClient.Tests/**`, `tests/Oumijia.OfflineLease.Tests/**`, `tests/Oumijia.EdzReader.Tests/**`, `tests/fixtures/**`
- New: `src/Oumijia.CatalogRuntime/**`, `tests/Oumijia.CatalogRuntime.Tests/**`, Add-in/UI wiring, installer and CI updates.

The donor's benchmark projects and its older `EplanAddIn`/`EplanUi`/`EdzReader` copies were **not** imported: the UI v0.8.x base is authoritative.

## 1. Wiring map (real runtime, not standalone harness)

```
EPLAN ribbon tab "Tool Oumijia"
  |- group "Quan ly EDZ"  [UNCHANGED: exactly 3 commands]
  |    OumijiaImportEdz -> ImportEdzForm (EDZ input/preview/part ticks/batch import)
  |    OumijiaExportEdz -> ExportEdzForm (7 EDZ branches and export modes)
  |    Menu bar
  |- group "Eplan Cloud" [UNCHANGED: native Data Portal via EPLAN session/permissions]
  `- group "Catalog (M3)" [NEW, separate group]
       OumijiaCatalog -> CatalogAction.Execute
            -> CatalogAddInServices.Facade      (composition root, created in AddIn.OnInit)
                 |
                 +-> CatalogBrowserForm         (EplanUi; EdzTheme, search/detail/download)
                 |      `- verified download -> ImportEdzForm(new[]{ finalPath })
                 |
                 `- ICatalogFacade (Oumijia.CatalogRuntime)
                      |
                      +-> SessionTokenVault      (DPAPI CurrentUser; no key/token log)
                      +-> WorkerClient           (activate, client-version header,
                      |                           reserve/get/commit/release)
                      +-> HttpSnapshotTransport  (manifest v3 + opaque payload_ref)
                      +-> SnapshotBootstrapper   (manifest SHA, schema, generation, min client,
                      |                           shard SHA/size/rows, SQLite integrity, atomic swap)
                      +-> SqliteCatalogProvider  (Search/GetByRecordId; ONLY after verification)
                      `- DownloadOrchestrator
                           -> R2Downloader (.part, Range resume, SHA-256/size, atomic rename)
                           -> WorkerClient.CommitDownload / ReleaseDownload
```

### Points of contact
- `src/Oumijia.EplanAddIn/AddIn.cs`: `OnInit()` creates the root; `OnExit()` cancels/disposes it; `EnsureCatalogGroup()` adds the new ribbon group in both the 2022 one-shot path and the pre-2022 path; `ResolveBundledAssembly` now resolves CatalogClient/CatalogRuntime/OfflineLease/SQLite/BouncyCastle DLLs from the add-in directory. EDZ group shape is untouched (still 3 commands), so v0.8.x ribbon migration logic remains valid.
- `src/Oumijia.EplanAddIn/Actions/CatalogAction.cs`: registered action `OumijiaCatalog` (ordinal 26).
- `src/Oumijia.EplanUi/Ui/CatalogBrowserForm.cs`: uses `ICatalogFacade`; keeps theme and delegates verified downloads to `ImportEdzForm`.
- `src/Oumijia.EplanAddIn/CatalogAddInServices.cs`: static holder for the single per-session root.

### Lifecycle / configuration / logging / cancellation / shutdown
- **Lifecycle**: `OnRegister` → `OnInit` (config load + root creation, mode Disabled by default) → `OnInitGui` (ribbon) → action opens browser → `OnExit` calls `CatalogAddInServices.Shutdown()`.
- **Configuration**: `%APPDATA%\Tool Oumijia\catalog-runtime.json`; missing file = Disabled. `CatalogRuntimeConfig.WriteTemplate()` emits a Disabled template with **no** endpoint, License Key, token or client version. Remote mode requires explicit `worker_base_url` + non-empty `api_allowed_hosts`/`storage_allowed_hosts`; non-loopback HTTP is refused; `allow_loopback_http` is test-only. Client version falls back to assembly metadata (`UNASSIGNED`) and is never faked as `0.0.0.0`.
- **Logging**: `RedactingCatalogLog` masks secrets and signed URLs before the sink (`AddinLog`). Verified in tests: no session token, License Key or `/r2/` URL in log lines.
- **Cancellation**: facade links caller token with root shutdown token; `WaitForDownloadAuthorization` is bounded by timeout, interval, `maxPollAttempts`, and reservation expiry. Cancelling an in-flight transfer best-effort releases the reservation and removes only `.part`, never a verified/committed file.
- **Shutdown**: cancels the CTS, disposes HTTP clients and SQLite provider, clears the verified flag. In-flight operations observe `OperationCanceledException`.

## 2. Owner 8-row reservation lifecycle — ACK / mismatch

Source: Owner decision on Backend Issue #5 comment `7770508507`; AGENT-02 ACK `7770338527`.

| # | Case | Public contract | Windows client behavior | Verdict |
|---|---|---|---|---|
| 1 | Quota exhausted | 429 `LIMIT_REACHED` (+ optional `retry_after`) | `CatalogException("LIMIT_REACHED")`; facade outcome error code is distinct from license errors | **ACK** (M-01) |
| 2 | Exact commit replay | 200 `COMMITTED`, stored result, no second charge | `CommitDownload` returns `COMMITTED`; idempotency key is stable per device+version; commit called once | **ACK** (M-02, R-14, R-16) |
| 3 | Changed SHA/size after commit | 409 `COMMIT_CONFLICT`, never charged | `CatalogException("COMMIT_CONFLICT")`; verified file is retained | **ACK** (M-03) |
| 4 | Commit after RELEASED / EXPIRED | 409 `RESERVATION_NOT_ACTIVE` / 410 `RESERVATION_EXPIRED` | Both mapped explicitly; EXPIRED terminal, no new URL | **ACK** (M-04, M-05) |
| 5 | Release after COMMITTED | **200 `COMMITTED` no-op**, no refund/downgrade | `ReleaseDownload` now returns the terminal state; a `COMMITTED` answer keeps the verified file and repeated release stays `COMMITTED` | **ACK** (R-17, R-18, R-19, M-06) |
| 6 | Repeated release | 200 with same terminal DTO | Same state returned; no second charge | **ACK** (M-07) |
| 7 | Commit vs release race | One terminal winner, charge iff COMMITTED wins | Orchestrator treats terminal error as authoritative, does not start a new reservation, retains verified file | **ACK** (M-08) |
| 8 | 202 `RESERVED`, `url:null` → GET | Same `download_id`, bounded poll | `WaitForDownloadAuthorization` polls GET only; `DownloadCreateRequests == 1`, `DownloadGetRequests >= 2`; no second POST | **ACK** (R-11, F-05, F-06) |

Mismatch notes: none against the Owner decision. Two client-side clarifications recorded: (a) quota **numeric tier/window** remains an Owner decision — no tier value is implemented here; (b) on a race where RELEASED wins, the verified file is retained but reported as not charged, so no user data is lost.

## 3. Verification evidence

Commands run locally (net48/x64, Windows, EPLAN 2022.0.3 API at `C:\Program Files\EPLAN\Platform\2022.0.3\Bin`):

```
dotnet build src/Oumijia.EplanAddIn/Oumijia.EplanAddIn.csproj -c Release -p:EplanApiDir=... -p:EplanApi2022=true
dotnet build tests/<suite>/<suite>.csproj -c Release && tests/<suite>/bin/Release/net48/<suite>.exe
```

| Suite | Result |
|---|---|
| `Oumijia.CatalogClient.Tests` | 155 / 155 PASS |
| `Oumijia.OfflineLease.Tests` | 70 / 70 PASS |
| `Oumijia.EdzReader.Tests` | 124 / 124 PASS |
| `Oumijia.CatalogRuntime.Tests` | 56 / 56 PASS (real facade over loopback Worker/R2) |
| **Total** | **405 PASS / 0 FAIL / 0 SKIP** |
| Add-in build | Build succeeded, 0 errors (with real EPLAN 2022 API) |

Runtime suite covers: config default-deny, local mode end-to-end, activation→snapshot v3→search→detail→202 poll→direct R2→SHA/size→commit, all 8 lifecycle rows, manifest/shard tamper fail-closed, UNASSIGNED fail-closed, poll cap, cancellation, and secret redaction. Logs: `artifacts/runtime-evidence/*.log`.

**Exact-head Actions**: workflow `m3-runtime-adapter.yml` triggers on this branch; final run URL is recorded in the Issue #9 handoff comment. On hosted runners without EPLAN API the add-in/MSI step is reported as SKIP (not PASS); local exact-source evidence above stands.

## 4. Candidate MSI (not published)

- Script: `installer/Build-Release-Msi.ps1` (now includes M3 DLLs and `runtimes/win-x64/native/e_sqlite3.dll`; distinct candidate filename).
- Artifact: `msi-output/Tool-Oumijia-2022.0.3-M3-Runtime-Candidate.msi`
- **SHA-256: `4E3578BCB30AB73D7037EF6F9C167A4406A94B3F3FF323251027A2D37CB838AE`**
- Payload manifest: `msi-output/build-manifest.json`; per-file SHA CSV in payload.
- Verification performed: WiX build succeeded; `msiexec /a <msi> /qn TARGETDIR=...` administrative extract exit 0, 31 files extracted including `runtimes\win-x64\native\e_sqlite3.dll`; installer PowerShell scripts parse clean.
- **Not performed**: install / repair / uninstall / upgrade / rollback on a real EPLAN machine. No MSI was published and no EPLAN/D1/R2 resource or user database was touched.

## 5. Preserved v0.8.x features (regression scope)

Unchanged by this branch: EDZ import form (preview, part selection ticks, batch import), EDZ export form (7 branches and all export modes), native EPLAN Data Portal (copied native ribbon commands using EPLAN session/permissions), UI v0.8.x theme, schematic preview. `EdzUiSmoke` is part of CI. The new Catalog group is separate so the EDZ group still has exactly three commands and the migration logic remains valid.

## 6. Gaps / NOT DONE

1. No real EPLAN GUI run (ribbon click, `CatalogBrowserForm`, native Data Portal) on 2022.0.3.
2. No real Worker/D1/R2 or License Server; no customer route enabled; all network tests are loopback synthetic.
3. No install/repair/uninstall/upgrade/rollback on an EPLAN machine; no customer activation with a real License Key.
4. Snapshot generation/watermark are validated by the client parser and recorded from `catalog_state`; the additive schema-v3 backend migration is still an Owner decision and a separate workstream.
5. Supported-client matrix remains DRAFT/default-deny/empty: Tool stays `UNASSIGNED`, not a registered supported client.
6. Offline Lease remains isolated and is not used to bypass License Server reservation. §14.5 revocation `kid` and the "fail closed" wording conflict remain owner decisions.

## 7. Backup / rollback

- Last-known-good UI base: `fa72a0620cc745f4b321ba551cc9a5a722c71119` on `feature/edz-ui-v0.8.0` (untouched).
- Last-known-good M3 donor: `d3875efc60a3c944f071a4b396721225d34e3565` on `agent/m3-windows-catalog-client` (untouched).
- Previously installed VM MSI candidate (`356283F69AB527C9930D1297FF112CFDD54842CC8AAD78525179057AA5D75543`) was **not** replaced or re-installed.
- Rollback for this branch: `git checkout fa72a0620cc745f4b321ba551cc9a5a722c71119` in a fresh worktree; delete the new branch only after review. No force-push was used. If the candidate MSI were ever installed, uninstall through `Msi-2022.ps1 -Action Uninstall` inside the EPLAN target and restore the previous candidate manually; do not automate that on a user machine.
