# M3 — Windows Catalog Client Implementation Report (AGENT-01)

- **Agent:** AGENT-01 (Windows), VMware VM `DESKTOP-SF4TGUV`, Windows 10 IoT Enterprise LTSC 2021 build 19044, x64.
- **Repository:** `wuwenhou/Tool-Oumijia-EPLAN`
- **Base:** `e269c6fd278eaec80b0e57963129cd5d1994db62` (accepted Windows M2)
- **Branch:** `agent/m3-windows-catalog-client`
- **Shared contract reviewed:** `M3_EDGE_INTEGRATION_CONTRACT_DRAFT.md` from Backend `agent/m3-cloudflare-d1-workers-r2` @ `d34d9aa5def5213551d04f9ba174dc6395825dd7` (DRAFT / NOT FROZEN).
- **Boundaries:** no production runtime change, no production provider replacement, no MSI/installer, no EPLAN registration/settings change, no Cloudflare/D1/R2/Workers resource, no live Telegram, no real license key or EDZ download, no API DTO freeze, no main merge.

## 1. Deliverables

| # | Deliverable | Location |
|---|---|---|
| A | Provider abstraction + SQLite/FTS5 implementation | `src/Oumijia.CatalogClient/SqliteCatalogProvider.cs`, `CatalogModels.cs` |
| A | Production FTS escaping + search normalization | `src/Oumijia.CatalogClient/SearchText.cs` |
| B | Snapshot bootstrap, manifest, shard codecs, atomic swap | `src/Oumijia.CatalogClient/SnapshotClient.cs` |
| B | Opaque cursor store + guarded delta applier | `src/Oumijia.CatalogClient/SyncStore.cs` |
| C | License-key activation, version_id authorization, direct R2 `.part` download, URL policy, redaction, DPAPI session store | `src/Oumijia.CatalogClient/DownloadClient.cs` |
| D | EPLAN in-process provider probe | `artifacts/m3-eplan-probe/EplanSqliteProbe.cs`, `eplan-probe.log`; gate result in `M3-INTEGRATION-GATE.md` §7 |
| — | Unit/integration tests | `tests/Oumijia.CatalogClient.Tests/` |

No production Tool project references `Oumijia.CatalogClient`.

## 2. Work package A — local catalogue provider

Implemented in `SqliteCatalogProvider`:

- **Exact part key**: `CatalogQuery.ExactPartKey` → `r.part_key = $pk` (binary, case/punctuation preserved). Normalized form is a separate search field only.
- **Filename prefix**: `CatalogQuery.FilenamePrefix` → range on the frozen `filename_key_v1` (`@edz-file:` + NFC(basename).lower()). The helper is `FilenameIdentity.KeyV1`; no casefold switch.
- **Manufacturer**: `CatalogQuery.Manufacturer` → `manufacturer_norm` equality.
- **Text search**: dual FTS5 (`unicode61 remove_diacritics 2` + `trigram case_sensitive 0`). The query is a union of token/phrase matches across part key, filename, manufacturer and normalized description, OR trigram substring on part key/filename.
- **Parameterized and bounded**: every value is a provider parameter; `LIMIT` is clamped to `CatalogQuery.MaxLimit` (200); pagination is keyset `(part_key_norm, record_id) > (@afterKey, @afterId)`, never deep `OFFSET`.
- **FTS escaping in production code**: `FtsQueryEscaper.EscapeAndQuery` quotes every whitespace token (doubling `"`), drops punctuation-only tokens, caps 16 tokens / 512 chars; `EscapePhrase` for substring. Input can never become an FTS operator or column filter.
- **Short queries**: 1–2 Unicode characters return `SHORT_QUERY_UNSUPPORTED` (empty result) by default; `AllowShortQueryTokenFallback` uses unicode61 tokens and labels the result `SHORT_QUERY_TOKEN_FALLBACK`. Trigram is never implied for <3 characters.
- **Validation distinctions**: default visibility is `SOURCE_ORIGINAL` + `EPLAN_APPROVED`; `STRUCTURAL_ONLY` and `GENERATED_UNVERIFIED` are hidden until policy allows. Badge texts are exact owner strings (`CatalogVisibilityPolicy.BadgeText`). Withdrawn and filename-conflict records are excluded.

## 3. Work package B — snapshot and delta client

`SnapshotBootstrapper.Apply`:

1. Verify `SHA-256(manifest bytes)` against the trusted descriptor hash.
2. Enforce supported schema version (3) and minimum client version via the strict M1 `CatalogClientVersion` parser. With the current Tool the catalog client version is **UNASSIGNED**, so any non-empty minimum fails closed (`CLIENT_VERSION_UNSUPPORTED`).
3. Require unique shards, 64-hex SHA, positive size, row count and a supported codec.
4. Download each shard to a temp payload while hashing; verify size + SHA-256.
5. Decode with `deflate` (verified) or `zstd` (`ZSTD_CODEC_NOT_VERIFIED`; never assumed), validate the shard as a real SQLite database (`integrity_check`), `catalog_records` presence and row count.
6. Copy into a staging DB on the same volume; verify total row count.
7. Build indexes/FTS in staging, run `integrity_check`, write snapshot state.
8. `SqliteConnection.ClearAllPools()` then `File.Replace(staging, active, backup)`; on failure the active DB is unchanged (`SWAP_FAILED`).
9. On any failure staging/temp files are removed after pool clear; the active catalogue stays usable.

Delta (`DeltaApplier`) is **disabled by default**. When explicitly enabled in tests it enforces cursor base-snapshot/watermark binding, event-id and entity-revision idempotency, explicit tombstones and replay detection.

Opaque cursor (`SyncCursorStore`) stores the cursor verbatim plus base snapshot, watermarks, contract/schema versions and expiry; `Validate` returns `Ok`/`Expired`/`SchemaMismatch`/`ContractMismatch`/`SnapshotMismatch`.

**Compression assessment:** `.sqlite.zst` is not assumed usable. Deflate is implemented and tested with the .NET Framework built-in codec. Zstandard requires a pinned managed/native implementation whose behaviour is verified in the EPLAN runtime; until that gate, a zstd manifest is rejected with an explicit error. The Backend contract is not silently changed.

## 4. Work package C — download client

- **One customer credential:** `WorkerClient.Activate(licenseKey, deviceId, clientVersion)` posts only to the mock/Worker activation endpoint. The license key is transient; the short-lived session token is stored with DPAPI CurrentUser (`DpapiSessionStore`). No second API key, no Telegram login.
- **Authorization by opaque `version_id`** (`AuthorizeDownload`), bearer session token, idempotency key. No SHA, filename, Telegram ID or object key is submitted.
- **Direct R2 transfer** (`R2Downloader`): URL validated before every request (`https` only, loopback HTTP only in tests, exact host allow-list, no userinfo/fragment); redirects blocked by default; `.part` file; Range resume only on `206`; full-byte SHA-256 + size verification; atomic rename only after match; mismatch deletes the partial and never reaches EPLAN import.
- **URL expiry:** HTTP 403/404/410 (or a passed `expires_at`) triggers `refresh()` under the same authorization/idempotency key; a fresh URL is used, the old one is never reused or stored.
- **No secret logging:** `Redaction.RedactUrl` keeps scheme/host/path only; `RedactSecrets` masks license keys/tokens. Exceptions never include the signed URL.

### 4.1 DTO mapping to the shared draft (names DRAFT, not frozen)

| Draft field | Windows usage |
|---|---|
| `license_key` | transient `Activate` input; never persisted/logged |
| `device_id` | `Activate` input (stable installation id; generation/rotation **open**) |
| `client_version` | `Activate` input; strict 4-part catalog client version |
| `session_token` | `SessionActivation.SessionToken`; DPAPI stored; bearer only |
| `version_id` | `AuthorizeDownload` input; opaque |
| `idempotency_key` | `AuthorizeDownload` input and retry identity |
| `authorization_id` | `DownloadAuthorization.AuthorizationId` |
| `download_url` | memory-only bearer secret |
| `expected_sha256` / `expected_size_bytes` | verified against downloaded bytes |
| `required_headers` | applied to the R2 request |
| `expires_at` | refresh trigger |

### 4.2 Open questions sent to Backend Issue #5

1. Exact activation route, body field names, success/error envelope.
2. `device_id` semantics: hardware fingerprint vs installation GUID; generation, rotation, reinstall behavior.
3. Session token format (JWT?), issuer/audience, lifetime, refresh, revocation, offline grace; can it be cached?
4. Is `license_ref` returned and stable across devices?
5. Exact authorize response fields; is `download_url` a SigV4 presigned S3 URL or an opaque one-time URL? TTL?
6. Are `required_headers` required? Which headers?
7. Expiry signal: HTTP status (`403`/`410`) vs `expires_at`; does the same idempotency key return the same reservation?
8. Reservation commit/release routes; does commit require client-reported SHA/size, and what is the timeout/release policy?
9. Exact R2 host(s) for the Windows allow-list; expected redirect policy (none?)
10. Snapshot manifest canonical bytes and self-hash; shard format (SQLite DB?), `payload_ref` type (URL vs API path), compression (`zstd` vs `deflate`/zip) and encoding.
11. Snapshot authentication: same session bearer token?
12. Delta payload format and the release gate to enable it.
13. Minimum-client-version semantics and current supported-client matrix values (currently DRAFT/empty).
14. Confirm that only opaque publication/version IDs reach Windows (no destination/message IDs or source paths).
15. Which validation-evidence fields may be exposed to customers.
16. Shared error envelope shape.

## 5. Work package D — EPLAN runtime gate

Executed inside the real EPLAN Electric P8 2022.0.3 x64 process via EPLAN Scripting (no registration/settings change). Full table in `docs/research/M3-INTEGRATION-GATE.md` §7.

**PASS:** x64 process; Microsoft.Data.Sqlite 8.0.11 loads; `SQLitePCL.Batteries_V2.Init()` OK; native SQLite 3.41.2; `ENABLE_FTS5`; unicode61 (`may`=1); trigram (`1AG40`=1, 2-char=0, CJK 3-char=1); native `e_sqlite3.dll` loaded from the probe folder; close → `ClearAllPools` → reopen works.

**NOT RUN:** wrong-architecture DLL, DB swap while EPLAN is open, add-in unload/reload, EPLAN restart, MSI upgrade/rollback, end-to-end catalog/download in EPLAN, process-kill in the integrated app, UI-thread behavior. Therefore the add-in integration is **NOT READY** for release even though the provider/native/FTS5 path is proven.

## 6. Test results

Command:

```powershell
dotnet build tests/Oumijia.CatalogClient.Tests/Oumijia.CatalogClient.Tests.csproj -c Release
tests/Oumijia.CatalogClient.Tests/bin/Release/net48/Oumijia.CatalogClient.Tests.exe
```

**Result: `TOTAL=59 PASS=59 FAIL=0 SKIP=0`** (exit 0). Log: `artifacts/m3-evidence/tests.log`.

| Group | Checks | Result |
|---|---:|---|
| A. Provider (exact, prefix, manufacturer, FTS token/substring, Vietnamese, case, escaping, injection, pagination, visibility, badges) | 24 | PASS |
| B. Snapshot/sync (manifest hash, shards, integrity, row counts, client/schema gates, zstd, interrupted, swap failure, cursor, delta disabled/base/replay/revision) | 20 | PASS |
| C. Download (activation, DPAPI, version_id-only, .part verify, hash/size mismatch, expiry refresh, redirect/host/HTTPS policy, redaction, Range resume, idempotency) | 15 | PASS |

Regression builds: `Oumijia.EdzReader`, `Oumijia.EplanUi`, `Oumijia.EplanAddIn` net48 build with 0 warning/0 error; the M1 fixture harness remains available. `net481` add-in build is not run on this VM (EPLAN 2026 API absent).

## 7. Limitations and NOT READY list

- **Tool provider still not integrated:** `Oumijia.CatalogClient` is a new standalone library; no production csproj references it.
- **EPLAN add-in lifecycle not fully verified:** unload/reload, swap, MSI upgrade/rollback and end-to-end integration are NOT RUN.
- **API DTO not frozen:** mock field names follow the shared draft; they may change.
- **Zstandard not verified:** only deflate is supported in this milestone.
- **Delta disabled by default:** enabled only in tests.
- **Short substring:** 1–2 characters unsupported by trigram; only a labelled unicode token fallback or a full-scan fallback exists.
- **License key/device binding:** mock only; no real License Server.
- **No real EDZ download or R2 object:** the download tests use synthetic bytes over loopback.
- Tool product version remains `0.7.3`; catalog client version remains `UNASSIGNED`/`NOT_ENABLED`.

## 8. Changed-file SHA-256 and delivery

See `artifacts/M3-SHA256-MANIFEST.txt` and `artifacts/M3-DELIVERY.json`. The remote branch HEAD is verified with `git ls-remote` and reported on Issue #9.

## 9. M3 integration alignment follow-up (same branch, consolidated)

Inputs: `M3_INTEGRATION_ALIGNMENT.md` + updated `M3_EDGE_INTEGRATION_CONTRACT_DRAFT.md` (Backend `agent/m3-cloudflare-d1-workers-r2` @ `f22e1c07ce0490cc584bb08b5f7667f0bb249821`). Full decisions: `docs/research/M3_WINDOWS_INTEGRATION_CONTRACT.md`.

- **Projection (IA-09):** exact `catalog_records` DDL (columns/types/nullability), `record_id` UNIQUE as the only unique key, `sha256` deliberately non-unique, six required B-tree indexes and the two FTS5 tables are recorded in the contract note §1.
- **Stable order / shard boundary:** `ORDER BY part_key_norm, record_id` (keyset, no deep OFFSET). Shards must be disjoint `record_id` ranges; the client now rejects overlap (`SHARD_BOUNDARY_OVERLAP`) and duplicate records (`SHARD_DUPLICATE_RECORD`). New test S-17 PASS.
- **Container:** canonical first-integration container is now **ZIP archive** with exactly one entry `shard-{NNNNN}.sqlite`, Deflate method 8, no encryption. `ZipShardCodec` validates the local header, entry count, entry name and method. Raw `deflate` remains an explicit legacy/test codec (S-18 PASS). `zstd` remains `ZSTD_CODEC_NOT_VERIFIED`.
- **Manifest:** canonical byte rules, fixed property template, no self-hash field (out-of-band `manifest_sha256` over exact bytes), RFC3339 `Z` timestamps, integer numbers, `total_bytes`/`record_count` sums, lowercase shard SHA-256. Exact-byte verification is implemented; duplicate/unknown property rejection is a documented GAP.
- **`filename_key_v1` (IA-10):** `@edz-file:` is confirmed as the cross-system canonical prefix; NFC → lower (not casefold), OS-independent basename, no trim, no diacritic removal. Fifteen shared vectors and the prefix boundary are tested (P-25.*, P-26 PASS).
- **Download (IA-11):** URL memory-only, redaction, opaque persistent IDs, expiry refresh under the same idempotency key, HTTPS/host allow-list/redirect blocking, `.part` + size/SHA + atomic rename are implemented and tested; field names and URL type remain open.
- **EPLAN checks (EPLAN 2022.0.3 x64, script probe, two independent runs):** x64 native resolution, FTS5 unicode61+trigram, **wrong-architecture x86 DLL rejected with error 193**, **swap blocked while connection open and successful after `ClearAllPools`**, restart repeatability. Add-in unload/reload, MSI upgrade/rollback and integrated end-to-end remain **NOT RUN**.

**Test suite after alignment: `TOTAL=77 PASS=77 FAIL=0 SKIP=0`** (the earlier 59/59 result is preserved as historical evidence). Log: `artifacts/m3-evidence/tests.log`.

**Still NOT READY:** Tool provider integration, add-in lifecycle, MSI upgrade/rollback, frozen API DTO, real Worker/License Server, zstd, 1–2 character substring, delta enablement.

## 10. Offline Lease v2 and download DTO alignment (2026-12-15)

Inputs: Backend `32ac1b37` (§14/§14.1, lease/revocation goldens) and the updated `M3_LICENSE_SERVER_PROTOCOL.md` @ `2000735` (§14.2–§14.5); shared `API_DTO_CONTRACT_v0.3.md` from the Cloudflare branch.

- **Contract ACK:** 6 ACCEPT, 3 CHANGE REQUIRED (device-proof header set, device identity/Ed25519 platform feasibility/revocation kid, outage states). The 2026-12-15 backend update resolved the header set and outage semantics (§14.2/§14.4); device-hash binding is clarified as an identifier not derived from the public key (§14.3); revocation `kid` remains an explicit open decision (§14.5). One wording inconsistency (License Server outage: "downloads fail closed" vs §14.4 continuing valid grants) needs owner reconciliation. Full review: `M3_OFFLINE_LEASE_CONTRACT_REVIEW.md`.
- **Isolated Offline Lease module** `Oumijia.OfflineLease` (not referenced by the Tool runtime): public-key-only lease verification, strict JSON, 72 h/period bounds, DPAPI-protected Ed25519 device key (CNG/TPM probe: no Ed25519), authenticated enrolment seam, exact device-proof bytes and canonical four-header set, stable nonce per download, DPAPI lease/quota/nonce state with no raw License Key, stable idempotency key, local quota that can only deny, explicit outage details, ordered revocation cache. **70/70 tests PASS**.
- **Download client aligned to the shared DTO** (`API_DTO_CONTRACT_v0.3` §6): `POST /api/v1/downloads` with `Idempotency-Key` + `{version_id}` → server `download_id`; `GET /api/v1/downloads/{id}` for the short-lived URL under the same reservation; added `CommitDownload` and `ReleaseDownload`; ambient system proxy disabled for catalog and signed-URL traffic. Windows consumes the server `download_id`; it never generates the ID itself. **143/143 tests PASS**, including commit/release, connection refused (`WORKER_UNAVAILABLE`), bounded timeout (`WORKER_TIMEOUT`), HTTP 500, `LICENSE_REQUIRED`, `CACHE_PENDING`, expired reservation, redirect/host/HTTPS policy, hash/size mismatch and Range resume.
- **NOT READY:** real Worker/License Server, API DTO freeze, quota tiers/window, device ID/rebind, License Key re-entry/vaulting, session revocation/offline grace, URL type/host/TTL, EPLAN add-in integration. No production csproj, runtime, MSI, EPLAN settings, release or main change.

## 11. Tóm tắt tiếng Việt

Đã triển khai M3 phía Windows thành một thư viện độc lập `Oumijia.CatalogClient` (không tham chiếu bởi Tool runtime): provider SQLite/FTS5 với exact part-key, filename prefix, manufacturer, tìm kiếm text có chuẩn hoá tiếng Việt và **FTS escaping trong production code**; snapshot bootstrap có kiểm SHA-256 từng shard, integrity check và atomic swap (giữ DB cũ nếu lỗi); cursor opaque và delta mặc định tắt; download client chỉ dùng một License Key + session token, request theo `version_id`, tải trực tiếp R2 vào `.part`, bắt buộc HTTPS/host allow-list/chặn redirect, verify size+SHA rồi mới rename, refresh URL khi hết hạn. Test harness **59/59 PASS**. Quan trọng nhất: probe chạy trong tiến trình EPLAN thật đã **PASS** cho x64/native DLL resolution/FTS5 unicode61+trigram/init+pool clear; các gate add-in unload/reload, swap khi EPLAN mở, MSI upgrade và end-to-end vẫn **NOT RUN** → tích hợp Tool vẫn **NOT READY**. Không đổi production csproj/runtime, MSI, EPLAN settings, release hay main.
