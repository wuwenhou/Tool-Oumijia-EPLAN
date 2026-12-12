# Windows .NET SQLite and Download Security Test Plan

**Phase:** 1.8 — Windows Prototype Handoff  
**Status:** Proposed test plan; execution is pending prototype-artifact handoff and frozen Backend API/DTO contract.  
**Branch:** agent/phase1-7-windows-compat-review  
**Scope:** Actual Windows Tool runtime, not only the Python SQLite prototype.  
**Safety:** Synthetic data and disposable local databases only. No production catalog, customer EPLAN project, Telegram session, license secret, live R2 object or production endpoint.

## 1. Objectives and exit criteria

Verify that the Windows client can safely maintain its local catalog and securely download a selected EDZ version after the Backend API contract is frozen.

Required release gates:
1. Identify and test the actual SQLite .NET provider and native SQLite library used by the Tool. Do not infer the provider from the Python prototype.
2. Prove FTS5 unicode61 and trigram tokenizer support in the packaged Windows runtime.
3. Prove WAL/checkpoint behavior under concurrent readers/writers and after abnormal process termination.
4. Prove database replacement occurs only after provider connections/handles are closed and the staged DB passes integrity checks.
5. Prove process-kill recovery leaves either the previous valid DB or the fully validated new DB usable.
6. Prove .part download, byte-count/SHA-256 verification, atomic finalization and retry behavior.
7. Prove HTTPS host allow-list, redirect handling and signed-URL redaction.

Every result must be PASS, FAIL or SKIP. A SKIP requires a reason and is never counted as PASS. Record source HEAD, package versions, OS/runtime, SQLite version, test data generator version, command, timestamps and SHA-256 for all evidence.

## 2. Identify the actual provider/runtime

Before provider-specific test code is written, record:
- Tool source commit and branch.
- Windows edition/build, OS and process architecture.
- .NET target framework and runtime version.
- Provider NuGet package ID/version from project and lock/restore files.
- Native SQLite library actually loaded at runtime, including version, architecture and module path.
- Provider connection-string settings, pooling defaults, busy timeout and transaction behavior.
- Whether the application packages a private native SQLite library or uses a runtime-provided one.
- FTS5 and tokenizer availability.

Do not assume Microsoft.Data.Sqlite, System.Data.SQLite or another provider until repository/runtime evidence identifies it.

Suggested disposable-runtime probes:
- SELECT sqlite_version();
- PRAGMA compile_options;
- PRAGMA journal_mode;
- PRAGMA foreign_keys;
- Create and drop a harmless FTS5 virtual table.

**PASS:** exact provider and native SQLite runtime are identified and reproducibly loaded by the Tool process.  
**FAIL:** provider/runtime is unknown, inconsistent between build and runtime, or required FTS5 functionality is unavailable.

## 3. FTS5 unicode61 and trigram

Test the actual provider/native binary packaged with the Tool.

Create disposable FTS5 tables with:
- unicode61 remove_diacritics 2
- trigram case_sensitive 0

Use synthetic records covering:
- Vietnamese with and without diacritics: động cơ / dong co; biến tần / bien tan.
- Exact EPLAN part keys with punctuation and mixed case.
- Manufacturer/product names with Latin accents.
- Filenames with underscore, hyphen, dot and digits.
- NFC and NFD equivalents.
- CJK strings where relevant.
- Substring queries of 1, 2 and 3+ characters.
- Empty, whitespace-only, quoted and FTS-operator-looking input.
- SQL punctuation and duplicate terms.

Assertions:
- Both FTS5 virtual tables create successfully on the packaged provider.
- unicode61 results are deterministic and do not rewrite canonical exact part_key.
- trigram behavior is defined and tested for 1-, 2- and 3+-character queries; do not assume trigram supports short queries.
- User input is parameterized/escaped; malformed FTS input cannot become SQL injection or crash the application.
- External-content insert/update/delete triggers remain synchronized.
- FTS rebuild after snapshot replacement matches the source projection.
- Query plan and latency are recorded on representative synthetic data.

**PASS:** exact part_key remains binary/case-sensitive; normalized search is additive; both tokenizers return expected results.  
**FAIL:** missing tokenizer, index drift, wrong results, injection risk or canonical-key mutation.

## 4. WAL, concurrency and checkpoint

Use a disposable local database with multiple independent provider connections.

Test:
1. One writer with concurrent readers.
2. Two competing writers and bounded busy-timeout/retry behavior.
3. Long-running reader while a writer commits.
4. WAL growth under repeated catalog updates.
5. PRAGMA wal_checkpoint(PASSIVE), FULL and TRUNCATE where supported; capture busy/log/checkpointed counts.
6. Close readers/writers and verify checkpoint and reopen.
7. Terminate a test process during an active write transaction, then reopen and run integrity checks.
8. Check whether pooling retains native handles after logical connection disposal; use the provider's documented pool-clear mechanism where applicable.
9. Verify foreign-key enforcement on every relevant connection.

Assertions:
- No acknowledged transaction is lost and no partial transaction becomes visible.
- Busy/locked errors use bounded retries and do not hang the UI.
- WAL/SHM sidecars are never manually deleted while connections/checkpoints may be active.
- Database is not copied or swapped in an unsafe WAL state.

**PASS:** consistent reopen, integrity checks pass, and WAL checkpoints after all connections are closed.  
**FAIL:** corruption, lost committed data, duplicate retry effects or unsafe sidecar deletion.

## 5. Snapshot staging and database swap

Use synthetic database A (previous known-good) and database B (incoming snapshot staged separately).

Validate B before activation:
- Manifest schema and minimum client version.
- Snapshot ID/base relationship.
- Byte size and SHA-256.
- PRAGMA integrity_check returns ok.
- PRAGMA foreign_key_check returns no rows.
- Required schema version and FTS checks pass.
- Deterministic query checks match expected fixture results.

Swap tests:
1. Attempt activation while a provider connection to A is open.
2. Attempt activation while a transaction or reader exists.
3. Close/dispose all connections and activate B using the application's real replacement method.
4. Repeat with pooling enabled and with documented pool-clear/dispose sequence.
5. Retain A as recoverable backup until B is confirmed active.
6. Handle A/B -wal, -shm and journal sidecars using provider-safe rules; never delete live sidecars to force replacement.
7. Failed activation leaves A usable and B staged for diagnosis.
8. Startup selects only a database with a complete activation state and passing integrity checks.

A Python os.replace test alone is not proof of .NET/provider behavior. Windows file sharing, native handle lifetime and pooling must be exercised inside the actual .NET test process.

**PASS:** activation is atomic at application level; failure leaves one valid catalog and a recoverable backup.  
**FAIL:** partial activation, both A and B unusable, stale FTS state or unexplained WAL/SHM loss.

## 6. Process-kill and crash recovery

Run the Tool/test harness as a separate process and terminate it at controlled fault-injection points. Never kill a production process.

| ID | Kill point | Expected restart behavior |
|---|---|---|
| CR-01 | During snapshot download | A remains active; incomplete staging is detected |
| CR-02 | Download complete, before hash verification | B is not activated; verification safely resumes/restarts |
| CR-03 | Hash verified, before SQLite validation | B remains staged |
| CR-04 | During integrity/foreign-key checks | A remains active |
| CR-05 | B validated, before activation marker | Startup selects A |
| CR-06 | During activation/rename | Recovery selects exactly one valid DB or rolls back to A |
| CR-07 | After activation, before old backup cleanup | B active; A retained for safe cleanup |
| CR-08 | Delta transaction before COMMIT | Transaction rolls back; cursor does not advance |
| CR-09 | After delta COMMIT, before acknowledgement | Replay is idempotent by event ID/entity revision |
| CR-10 | During FTS rebuild | Base catalog remains valid; rebuild resumes/recreates |
| CR-11 | During WAL checkpoint | DB reopens; checkpoint retries safely |
| CR-12 | During download final rename | Verified final file or recoverable .part exists; never unverified final content |

For each case capture integrity, active snapshot ID, committed cursor/watermark, file list/sizes and SHA-256. Repeat critical crash points at least three times.

**PASS:** restart converges to known-good state without data loss, duplicate event application or unverified artifact exposure.  
**FAIL:** startup activates partial/unverified data or loses both valid states.

## 7. .part download and SHA-256

This is a client test gate only; it does not define the final wire DTO. Backend API fields must be frozen first.

Required request identity: selected version_id, not SHA-256, arbitrary object key or filename.

Test:
- Download writes to a unique temporary .part file.
- Resume/retry semantics are explicit; never append to an unrelated partial file.
- HTTP 200/206, content length and range handling match the frozen API.
- Zero-byte, truncated, oversized, wrong-size and wrong-SHA bodies are rejected.
- SHA-256 is computed from the complete bytes; response metadata alone is not proof.
- Expected hash/size are bound to the selected version.
- Final rename occurs only after exact size and SHA match.
- Failed verification never creates/overwrites final EDZ or reaches EPLAN import.
- Process-kill during transfer/rename is covered by CR-01 and CR-12.
- Retry obtains a fresh URL under the same idempotency reservation where API policy requires.
- Download history stores opaque authorization references only, never signed URLs.

**PASS:** only byte-verified content is promoted to the final cache path.  
**FAIL:** partial/mismatched content becomes a final EDZ or is handed to EPLAN.

## 8. HTTPS host allow-list and redirect security

The final R2 URL shape is BLOCKED until Backend freezes the API contract. Do not guess provider hosts or credentials.

Required policy:
- HTTPS only; reject HTTP, file, ftp, custom schemes and malformed URLs.
- Compare exact normalized hostname against an allow-list; never use substring or unsafe suffix matching.
- Reject user-info, unexpected ports, IP literals unless explicitly approved, malformed IDN/punycode and host-confusion values.
- Normalize hostname with a documented IDNA rule before exact comparison.
- Disable automatic redirects by default.
- Validate every 3xx Location independently. Reject cross-origin redirects by default; permit only explicitly approved redirect behavior after Backend/security review.
- Never forward signed query parameters, Authorization headers, cookies or other bearer material to an unapproved origin.
- Enforce redirect-count and loop limits.
- Reject TLS validation bypass, invalid certificate chains and HTTPS-to-HTTP downgrade.
- Do not log signed URLs or redirect Location values.

Adversarial cases:
- https://approved.example.evil.test/
- https://evil-approved.example/
- https://approved.example@evil.test/
- HTTP downgrade redirect.
- Redirect to IP literal, localhost, private address or unapproved host.
- Redirect loop/excessive redirects.
- URL with username/password.
- IDN lookalike and trailing-dot host variants.
- 3xx Location containing a different signature/query.

**PASS:** every request/redirect target is HTTPS and explicitly allowed; no signed material reaches an unapproved origin.  
**FAIL:** redirect bypass, host-confusion acceptance or cross-origin credential/query leakage.

## 9. Signed URL redaction

Presigned URLs are bearer secrets. Never persist them in SQLite, download history, telemetry, crash report, user-visible error, clipboard/debug export or normal logs.

Redact:
- Entire URL strings.
- X-Amz-Signature, X-Amz-Credential, X-Amz-Security-Token, X-Amz-Date, X-Amz-Expires, X-Amz-SignedHeaders and provider-specific token/signature fields.
- Authorization/cookie headers.
- Redirect Location headers.
- Exceptions embedding request URI.
- HTTP tracing listeners and retry logs.

Test by injecting synthetic signed URLs with unique canary values, then trigger success, timeout, DNS/TLS error, 403, 404, 5xx, redirect rejection, cancellation and retry. Inspect every captured log, telemetry payload, error and persistent state. Search for canary values; expected count is zero. Safe diagnostics may retain status, correlation ID, host class and version_id.

**PASS:** no canary appears in captured output or persistent state.  
**FAIL:** any raw signed URL/signature value is captured.

## 10. Evidence layout and execution record

Use a dedicated test workspace with synthetic fixtures only. Suggested evidence layout:

- artifacts/v2-phase1/dotnet-test-evidence/<run-id>/environment.json
- provider-runtime.json
- test-run.json
- stdout.log and stderr.log (redacted)
- sqlite-pragmas.txt
- fts-results.json
- wal-checkpoints.json
- crash-recovery-results.json
- download-security-results.json
- sha256-manifest.txt

Record Test ID, PASS/FAIL/SKIP, timestamp, source/test commits, Tool build/runtime, exact provider/native SQLite versions, synthetic fixture IDs, reproducible commands and SHA-256 for each evidence file.

Never commit license keys, Telegram identifiers, customer EPLAN data, live presigned URLs, credentials or production telemetry.

## 11. Acceptance matrix

| Gate | Required evidence | Current state |
|---|---|---|
| Actual .NET provider identified | Package/runtime inventory | NOT RUN |
| FTS5 unicode61 + trigram | Provider-native tests | NOT RUN |
| WAL/checkpoint | Concurrent .NET provider tests | NOT RUN |
| Open-handle swap | Actual Tool/provider integration | NOT RUN |
| Process-kill recovery | CR-01 through CR-12 | NOT RUN |
| .part + SHA finalization | Actual .NET download path | Prototype only; re-test |
| HTTPS host allow-list | Adversarial URL/redirect tests | NOT RUN |
| Redirect security | Redirect matrix | NOT RUN |
| Signed URL redaction | Canary leakage scan | Prototype helper only; full-path re-test |
| DTO/API compatibility | Frozen Backend API contract | BLOCKED |
| R2 live integration | Separate owner authorization + test environment | NOT AUTHORIZED |

## 12. Hold points

- Do not implement/ship R2 download until Backend publishes a frozen API DTO and Coordinator accepts it.
- Do not guess presigned URL fields, hosts, TTL, license/quota fields or enums.
- Do not modify Tool source, installer or MSI in this handoff.
- Do not create/use Cloudflare resources, live R2 objects or production endpoints.
- Do not merge this review branch into main.
- The 36/36 Python SQLite 3.45.3 prototype result is not a substitute for the actual Windows/.NET provider tests.

## 13. AGENT-01 handoff addendum (Phase 1.8)

**Added:** 2026-12-12 by AGENT 01 (VMware VM `DESKTOP-SF4TGUV`) during the Windows prototype handoff. Sections 1–12 above are unchanged.

### 13.1 Prototype artifacts present on this branch

| File | SHA-256 | Bytes |
|---|---|---|
| `local_catalog_schema_v2.sql` | `ec38ca4145b0b9d4a08825de1907e02772969a8fff720b48bd72d80e227eae2d` | 24 568 |
| `validate_schema_v2.py` | `bbca0bbf1d1f7c2dbe69ea5c3ea564c67b7ae938352892233193ae9d16047e26` | 25 177 |
| `validation-v2.log` | `b4b275a1800c66722dd930b9dbd8bbcaccdd94b71a322a62ca1f4d3795c3faa6` | 8 888 |
| `validation-v2-result.json` | `32abc1b9881a94ec157e7b1644667c8c48fff9e6f824afbe0dc612c05c51c214` | 7 188 |

Hashes were recomputed before upload and match `PHASE1_7_WINDOWS_COMPAT_D1R2_V0.3_REVIEW.md` §0. Harness result: `TOTAL=36 PASS=36 FAIL=0 sqlite=3.45.3`.

### 13.2 Evidence classification (explicit)

| Evidence | Proves | Does not prove |
|---|---|---|
| 36/36 prototype | Proposed schema/projection logic in **Python `sqlite3` 3.45.3 on Windows** | The **.NET SQLite provider** (native build, x64 interop, pooling) |
| File-lock test T19 (`os.replace` with a Python handle open) | Windows OS share-mode locking for a Python-held file handle | The .NET provider's handle lifetime or pooling behavior; **not** process-kill recovery |
| `.part` verify/rename and URL redaction helpers | Expected algorithm behavior in a harness | That the shipped .NET client implements them |

Sections 5 and 6 of this plan remain the required gates for the .NET provider and process-kill recovery.

### 13.3 Reproduction note

`validate_schema_v2.py` currently contains an absolute workspace path (`ART = C:\Users\oumijia\Documents\Default Project\artifacts\v2-phase1`). On another machine, adjust that constant or place the files in the same layout. Changing the committed file will change its SHA-256, so keep the hash comparison separate from a modified copy.

### 13.4 Tóm tắt tiếng Việt

Bốn artifact prototype Phase 1.7 đã được upload kèm hash khớp báo cáo; test plan .NET SQLite đã có sẵn trên branch và được giữ nguyên, bổ sung phân loại bằng chứng: kết quả 36/36 và file-lock hiện chỉ là **Python/Windows prototype evidence**, chưa chứng minh .NET provider hay process-kill recovery. Luồng R2 production vẫn chờ DTO contract.
