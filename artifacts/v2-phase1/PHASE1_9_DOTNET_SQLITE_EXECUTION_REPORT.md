# PHASE 1.9B — Windows .NET SQLite Execution Report

**Task:** PHASE 1.9B Windows .NET SQLite execution (Tool-Oumijia-EPLAN Issue #7)
**Agent:** AGENT 01 — VMware VM `DESKTOP-SF4TGUV`, user `oumijia`
**Branch:** `agent/phase1-9-dotnet-sqlite-execution`, created from baseline `e1a7b7aa1bdc9fef58f43ca3e09ba5b9095df2ac`
**Date:** 2026-12-12
**Scope:** execute `artifacts/v2-phase1/WINDOWS_DOTNET_SQLITE_TEST_PLAN.md` §2–§6. Documentation and isolated test harness only: **no Tool source, installer, MSI, EPLAN registration or settings were changed**, and no R2 production download, live Cloudflare, Telegram or customer data was used.

## 1. Executive summary

| Section | Verdict | Evidence |
|---|---|---|
| §2 Actual Tool provider/native runtime | **BLOCKED** | The Tool source has **0 SQLite references**. No provider is used by the Tool, so none can be claimed. Host EPLAN ships System.Data.SQLite 1.0.94 / SQLite 3.8.6 without FTS5. |
| §3 FTS5 unicode61 + trigram | **BLOCKED for Tool; FAIL on host and candidate A; PASS (with one documented limitation) on candidate B** | Host/A: `no such module: fts5`. B: 12/13 PASS; `đ` is not folded by `unicode61 remove_diacritics 2` (mitigation demonstrated). |
| §4 WAL/checkpoint/concurrency | **PASS on candidate A** | 7/7 tests. |
| §5 Snapshot staging/open-handle/swap | **PASS on candidate A** | 5/5 tests; `.NET` pooling kept the file locked after `Close()` until `ClearAllPools()`. |
| §6 Process-kill recovery | **PARTIAL: 4 PASS, 1 SKIP (FTS5 unavailable in A), 8 SKIP/BLOCKED** | CR-08, CR-11, CR-12a, CR-12b PASS; CR-10 SKIP; CR-01..07 and CR-09 need a catalog sync implementation that does not exist. |

Main harness totals (`test-run.json`): **26 cases → 16 PASS, 1 FAIL, 9 SKIP**. The single FAIL is the FTS5 suite on candidate A, which does not compile FTS5.

**Critical statement:** no result in this report is evidence that the Tool has a working SQLite provider. The Tool has none. Candidate results are engineering evidence for a future provider decision only.

## 2. Environment

| Item | Value |
|---|---|
| Source HEAD (Tool) | `18af5be25e0724ddab45f3cdb48e9d80ee4e179f` |
| Baseline branch commit | `e1a7b7aa1bdc9fef58f43ca3e09ba5b9095df2ac` |
| Windows | Windows 10 IoT Enterprise LTSC 2021, build **19044**, x64 |
| Process architecture | x64 (`is_64bit_process=true`) |
| .NET | CLR `4.0.30319.42000`; target `net48`; registry `Release=528372` |
| Tool SQLite provider | **NONE** (0 references in `src/`, `tools/`, `tests/`, `installer/`) |
| Host EPLAN provider | `System.Data.SQLite, Version=1.0.94.0` + `SQLiteu.dll`; native SQLite **3.8.6**; compile options include `ENABLE_FTS3` but **no `ENABLE_FTS5`** |
| Candidate A | `System.Data.SQLite.Core 1.0.119`; native SQLite **3.46.1**; **no `ENABLE_FTS5`** |
| Candidate B | `Microsoft.Data.Sqlite 8.0.11` + `SQLitePCLRaw.bundle_e_sqlite3`; native SQLite **3.41.2**; `ENABLE_FTS5` present |

The provider of the Tool cannot be determined because no provider exists in the Tool. Per the task rule, §2 is reported **BLOCKED** rather than inferred from a candidate.

## 3. §2 — Provider and native runtime identification

**Tool source inventory:** recursive search of `*.cs, *.csproj, *.config, *.ps1` under `src/`, `tools/`, `tests/`, `installer/` for `SQLite|sqlite` → **0 matches**.

**Host runtime probe** (`host-provider-probe.ps1`, evidence `host-provider-probe.log`):

```
assembly=System.Data.SQLite, Version=1.0.94.0, Culture=neutral, PublicKeyToken=db937bc2d44ff139
sqlite_version=3.8.6
compile_options=ENABLE_COLUMN_METADATA;ENABLE_FTS3;ENABLE_LOAD_EXTENSION;ENABLE_MEMORY_MANAGEMENT;ENABLE_RTREE;ENABLE_STAT4;HAS_CODEC;SOUNDEX;THREADSAFE=1;WIN32_MALLOC
has_fts5=False
fts5_create=EXCEPTION ... no such module: fts5
trigram_create=EXCEPTION ... no such module: fts5
```

**Verdict: BLOCKED.** The host provider predates FTS5 (introduced in SQLite 3.9.0) and the trigram tokenizer (3.34.0). It cannot host the v2 local catalog. The Tool itself references no SQLite provider at all.

## 4. §3 — FTS5 unicode61 and trigram

### 4.1 Candidate A (`System.Data.SQLite.Core 1.0.119`, SQLite 3.46.1): **FAIL**

Command: `DotnetSqliteHarness.exe <evidence-dir>` → `FAIL | fts | F-00 | suite error | ... no such module: fts5`.

The native library reports no `ENABLE_FTS5` in `PRAGMA compile_options` (`provider-runtime.json`). FTS5 virtual tables cannot be created. No workaround was applied; switching the native interop build is a provider decision, not a test.

### 4.2 Candidate B (`Microsoft.Data.Sqlite 8.0.11`, SQLite 3.41.2): **PASS with one documented limitation**

Command: `FallbackFtsProbe.exe` → `FALLBACK_TOTAL_FAIL=1` (evidence `fallback-fts-probe.log`).

| Test | Result |
|---|---|
| F-01 unicode61 diacritics (`may` matches `Máy`) | PASS |
| F-02 unicode61 prefix (`6ES7*`) | PASS |
| **F-03 unicode61 token `dong` vs `Động`** | **FAIL — `unicode61 remove_diacritics 2` does not fold `đ/Đ` to `d`** |
| F-04 trigram substring `1AG40` | PASS |
| F-05 trigram punctuation `215-1AG` | PASS |
| F-06 trigram < 3 chars | PASS (no match, documented) |
| F-07 trigram CJK 3 chars | PASS |
| F-08 trigram CJK 2 chars | PASS (no match) |
| F-09 update trigger reindex | PASS |
| F-10 delete trigger reindex | PASS |
| F-13 `đ→d` normalization mitigation | PASS |
| F-11 operator-like input quoted | PASS |
| F-12 FTS5 integrity-check | PASS |

**Required Windows design change:** index and query an additional normalized text that maps `đ/Đ → d` (and lowercases) before FTS. `remove_diacritics 2` already handles `á/à/ả/ã/ạ` but not the Vietnamese `đ` stroke. The canonical `part_key` remains untouched.

### 4.3 Tool verdict: **BLOCKED**

There is no Tool provider to test. The host runtime fails FTS5. Candidate B demonstrates FTS5+trigram is achievable, but it is not the Tool provider.

## 5. §4 — WAL, checkpoint, concurrency (candidate A)

Command: `DotnetSqliteHarness.exe <evidence-dir>` → suite `wal` (evidence `test-run.json`, `wal-checkpoints` in `test-run.json`).

| Test | Result |
|---|---|
| W-01 `journal_mode=WAL` returns `wal` | PASS |
| W-02 `-wal` created after write | PASS |
| W-03 reader sees pre-commit snapshot then new data | PASS (`1 then 2`) |
| W-04 busy handling: busy at 300 ms, success at 5 s | PASS |
| W-05 `wal_checkpoint(TRUNCATE)` | PASS (`0` busy, WAL 0 bytes) |
| W-06 integrity after checkpoint | PASS (`ok`) |
| W-07 `ClearAllPools` supported | PASS |

## 6. §5 — Snapshot staging, open-handle and database swap (candidate A)

| Test | Result |
|---|---|
| S-01 `File.Replace` while a .NET `SQLiteConnection` is open | **PASS (expected failure observed)**: `System.IO.IOException: The process cannot access the file because it is being used by another process.` |
| S-02 old DB readable after failed replace | PASS (`A`) |
| S-03 swap after close | **PASS with finding**: still locked after `Close()` (pooled handle) → `SQLiteConnection.ClearAllPools()` → swap succeeds |
| S-04 new active / old backup | PASS (`B / A`) |
| S-05 no stale `-wal`/`-shm` for active DB | PASS |

**Required Windows design change:** the swap procedure must call `SqliteConnection.ClearAllPools()` (or the provider equivalent) after closing connections and before replacement. `Close()` alone is insufficient.

## 7. §6 — Process-kill recovery

Child process is the same harness executable; parent kills it with `Process.Kill()` after a marker file and a controlled delay.

| ID | Fault point | Result | Post-kill evidence |
|---|---|---|---|
| CR-08 | Delta transaction before COMMIT | **PASS** | uncommitted rows 0, committed rows 1, `integrity_check=ok` |
| CR-11 | During WAL checkpoint (100 000 rows) | **PASS** | 100 000 rows, `integrity_check=ok`, `journal_mode=wal` |
| CR-12a | Download rename, verified `.part` before rename | **PASS** | `.part` SHA matched, final absent after kill, parent rename verified |
| CR-12b | Download `.part` corrupt before verification | **PASS** | SHA mismatch, no final file, `.part` quarantined |
| CR-10 | During FTS rebuild | **SKIP** | FTS5 unavailable in candidate A |
| CR-01..CR-07, CR-09 | Snapshot/activation/delta-ack points | **SKIP/BLOCKED** | No catalog sync or snapshot activation implementation exists in the Tool or this harness; injecting the fault would require inventing an implementation |

No production process was killed. No Tool process was involved.

## 8. Errors and unverifiable conditions

1. **Tool provider is not identified** because the Tool has no SQLite dependency. This is the primary BLOCKED condition.
2. **Host EPLAN provider cannot do FTS5** (SQLite 3.8.6).
3. **Candidate A cannot do FTS5** despite being a current System.Data.SQLite release.
4. **`đ/Đ` is not folded** by `unicode61 remove_diacritics 2`; an additional normalization is required.
5. **Pooling keeps a file handle** after `Close()`; swap needs `ClearAllPools()`.
6. **CR-01..CR-07, CR-09, CR-10** are not verifiable without a sync/activation implementation or an FTS5-capable candidate.
7. The Python 36/36 prototype and the Python `os.replace` result were **not** used as proof of .NET provider behavior.

## 9. Evidence and SHA-256

Evidence root: `artifacts/v2-phase1/dotnet-test-evidence/20261212-phase1-9b-run3/`

| File | SHA-256 |
|---|---|
| `environment.json` | `a99ddf375654a68f2954920b1bcdc3c73d682b5f7993e62b1373643b3e934da3` |
| `fallback-fts-probe.log` | `dc6f22c44370742b038af8fa5dc4df57516719cbd163ae6cd0ca1d5da8eb2737` |
| `host-provider-probe.log` | `4abe274a7fe0557fdf371cae1dd55dd96dfbad79f4ffca046331ac72211c4f03` |
| `provider-runtime.json` | `a482e3b8acb7ce17bc47ed3fde4af5c8e5c27c22ebf4a6c416853e0d95cbc69f` |
| `sha256-manifest.txt` (harness-generated) | `101df97b45a4d3dc167a44570f96fbadfc4d027b92c14182731910c02ab37c95` |
| `stderr.log` (empty) | `e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855` |
| `stdout.log` | `dd7f0d44eca329ed8b6239d6087c9a95e82252452aa64d4d1cc471f61228d5ff` |
| `test-run.json` | `5c69444bd501a7b16c00ead0ed500c27f07cf34b070394f50e0664db68fe606a` |
| `sha256-manifest-final.txt` | `49097df4b6a137e589592fd50e338add76d8eb14abf93cd16bbc633be37a7e6b` |

Harness sources:

| File | SHA-256 |
|---|---|
| `dotnet-harness/DotnetSqliteHarness/Program.cs` | `b814cdfb389e5b7a9c8711a66697a5a5955b8be7f33b3c26f5f0ee2ced150f55` |
| `dotnet-harness/DotnetSqliteHarness/DotnetSqliteHarness.csproj` | `502f065b0a349f095472acbe23298ae03330c9eeb02dfe1bbbfae9120198bf35` |
| `dotnet-harness/FallbackFtsProbe/Program.cs` | `b5cfc8705f06d2bdb92e8e0e2e8d85e3357b41c64f829ba06ef45c837da12362` |
| `dotnet-harness/FallbackFtsProbe/FallbackFtsProbe.csproj` | `cad7fe598eadff69df61dede7be71e80268ba4a88d06ae28ef474dca5de9e1f6` |
| `dotnet-harness/host-provider-probe.ps1` | `328dca14c5f02a664e667bd74c308e43092f906ccf7f34bb94a36de1be7dc30f` |

Synthetic SQLite DB files are not committed (binary, regenerable). The text manifest is authoritative for the committed evidence.

## 10. Commands

```powershell
# Candidate A
dotnet build artifacts/v2-phase1/dotnet-harness/DotnetSqliteHarness/DotnetSqliteHarness.csproj -c Release
artifacts/v2-phase1/dotnet-harness/DotnetSqliteHarness/bin/Release/net48/DotnetSqliteHarness.exe <evidence-dir>

# Candidate B
dotnet build artifacts/v2-phase1/dotnet-harness/FallbackFtsProbe/FallbackFtsProbe.csproj -c Release
artifacts/v2-phase1/dotnet-harness/FallbackFtsProbe/bin/Release/net48/FallbackFtsProbe.exe

# Host EPLAN provider probe (read-only)
powershell -ExecutionPolicy Bypass -File artifacts/v2-phase1/dotnet-harness/host-provider-probe.ps1
```

## 11. Tóm tắt tiếng Việt

Tool hiện **không có** SQLite provider nào trong source (0 tham chiếu), nên §2 báo **BLOCKED** theo đúng quy định, không suy từ provider khác. Host EPLAN chỉ có System.Data.SQLite 1.0.94 / SQLite 3.8.6 **không có FTS5**. Candidate A (System.Data.SQLite.Core 1.0.119 / SQLite 3.46.1) cũng **không có FTS5** → §3 FAIL; nhưng §4 WAL 7/7 PASS, §5 swap 5/5 PASS (phát hiện: sau `Close()` file vẫn bị pool giữ, phải `ClearAllPools()`), §6 CR-08/CR-11/CR-12a/CR-12b PASS. Candidate B (Microsoft.Data.Sqlite 8.0.11 / SQLite 3.41.2) có FTS5 + trigram: 12/13 PASS; hạn chế duy nhất là `unicode61 remove_diacritics 2` **không** chuyển `đ/Đ` thành `d` → Windows phải chuẩn hóa thêm `đ→d` trước khi index/query (đã minh hoạ khắc phục F-13). CR-01..07, CR-09, CR-10 không thể kiểm chứng vì chưa có implementation sync/activation hoặc provider A thiếu FTS5. Không sửa Tool source/installer/MSI; không R2 production; không merge main.
