# M2 — Windows 3M Catalog Benchmark and Provider Validation Report

- **Agent:** AGENT-01 (Windows), VMware VM `DESKTOP-SF4TGUV`
- **Repository:** `wuwenhou/Tool-Oumijia-EPLAN`
- **Base commit:** `d41233c04754c8a3d3952988f317a59bc435f7e9`
- **Branch:** `agent/m2-windows-3m-catalog-validation`
- **Date:** 2026-12-12
- **Type:** test/prototype milestone. No production csproj dependency, runtime Tool behaviour, installer/MSI, EPLAN registration/settings, release or API DTO was changed.

## 1. Environment

| Item | Value |
|---|---|
| Windows | Windows 10 IoT Enterprise LTSC 2021, build **19044**, x64 |
| Process | x64 (`Environment.Is64BitProcess=true`) |
| .NET | .NET Framework **4.8** (CLR `4.0.30319.42000`, registry `Release=528372`), target `net48` |
| Build SDK | dotnet SDK `8.0.428` (build only) |
| Candidate provider | **`Microsoft.Data.Sqlite 8.0.11` + `SQLitePCLRaw.bundle_e_sqlite3 2.1.6`** |
| Native SQLite | **3.41.2** (`e_sqlite3.dll`, 1 691 648 bytes) |
| EPLAN host provider (not the Tool) | `System.Data.SQLite 1.0.94.0` / SQLite **3.8.6**, no FTS5 |
| `System.Data.SQLite.Core 1.0.119` | SQLite **3.46.1**, no FTS5 |
| Tool SQLite provider | **none** (0 references in `src/`, `tools/`, `tests/`, `installer/`) |

Provider details and licensing: `docs/research/M2-PROVIDER-COMPATIBILITY.md`.

## 2. Workload profile and generator assumptions

Shared profile (matches Backend M2 Issue #4):

| Item | Value |
|---|---:|
| EDZ/catalog artifacts | 3 000 000 |
| Current-version records | 3 000 000 |
| Product rows | 2 500 000 |
| Artifact-product link rows | 4 500 000 (1.5 average) |
| Manufacturer rows | 2 000 |
| Seed | 20261212 |
| Historical +20% stress variant | NOT RUN (optional; see §10) |

Generator assumptions:

- Deterministic `SplitMix64` PRNG seeded with `20261212 ^ (row_id * golden)`; each row is generated from its id, so a resumed load is identical.
- Part numbers mix Siemens/ABB/Schneider-like patterns, generic hyphen/underscore forms, Vietnamese names, mixed case and duplicate-like suffixes.
- Filenames mix ASCII and Vietnamese forms, mixed case, punctuation, and duplicate-like values.
- Titles/descriptions include Vietnamese with diacritics; the search-normalized form is `NFD → strip marks → đ/Đ→d → lowercase → NFC`, used for both indexed text and queries. No-diacritic aliases are therefore searchable.
- One `catalog_search` row per **version** (3M), with the PRIMARY product denormalized; the 4.5M PRIMARY/RELATED links remain in `artifact_product_links`. This is a documented benchmark simplification, not a final D1 mapping.
- EAN values are synthetic 13-digit strings; some are NULL to exercise nullability.
- No EDZ binary, Telegram, customer or production data is used.

## 3. Harness and commands

Harness: `tests/Oumijia.CatalogBenchmark` (net48/x64 console; see `README.md`). Provider probe: `tests/Oumijia.CatalogBenchmark.SystemData` and `host-provider-probe.ps1`.

```powershell
dotnet build tests/Oumijia.CatalogBenchmark/Oumijia.CatalogBenchmark.csproj -c Release
$exe = "tests\Oumijia.CatalogBenchmark\bin\Release\net48\Oumijia.CatalogBenchmark.exe"
& $exe all --run-dir artifacts\m2-full-S1 --strategy S1 --fresh --iterations 100
& $exe all --run-dir artifacts\m2-full-S2 --strategy S2 --fresh --iterations 100
& $exe all --run-dir artifacts\m2-full-S3 --strategy S3 --fresh --iterations 100
& $exe resume-test --run-dir artifacts\m2-resume
```

Index strategies: **S1** = unicode61 + trigram; **S2** = unicode61 only; **S3** = trigram only.

## 4. Provider results

| Candidate | FTS5 | unicode61 | trigram | Verdict |
|---|---|---|---|---|
| EPLAN host runtime 1.0.94 / SQLite 3.8.6 | No | No | No | **Not viable** |
| `System.Data.SQLite.Core 1.0.119` / SQLite 3.46.1 | No | No | No | **Not viable** |
| `Microsoft.Data.Sqlite 8.0.11` / SQLite 3.41.2 | **Yes** | **Yes** | **Yes** | **Only viable candidate** |

## 5. 3M benchmark results

### 5.1 Load, index build, disk and RAM

| Metric | S1 dual FTS | S2 unicode only | S3 trigram only |
|---|---:|---:|---:|
| Base load (all tables) | 136.98 s | 138.8 s | 139.2 s |
| Secondary indexes | 19.44 s | 19.82 s | 20.08 s |
| FTS unicode61 build | 19.52 s | 19.31 s | — |
| FTS trigram build | 58.88 s | — | 58.54 s |
| Total `all` | 430.41 s | 321.46 s | 288.41 s |
| DB size after base load | 2 246 991 872 B (2.25 GB) | 2.25 GB | 2.25 GB |
| DB size after indexes+FTS | **3 941 146 624 B (3.94 GB)** | **3 004 755 968 B (3.00 GB)** | **3 661 938 688 B (3.66 GB)** |
| FTS added over base | +1.69 GB | +0.76 GB | +1.41 GB |
| Peak working set | 320.98 MB | 320.84 MB | 320.94 MB |
| Cold connection + first query | 5.17 ms | 3.03 ms | 5.38 ms |

All runs: 3 000 000 catalog rows, 3 000 000 indexed FTS rows per enabled FTS table, 2 500 000 products, 3 000 000 artifacts, 4 500 000 links, 2 000 manufacturers.

### 5.2 Search latency (ms, p50 / p95 / p99; 100 iterations, 50 rows max unless noted)

| Query | S1 | S2 | S3 |
|---|---|---|---|
| Exact part number (B-tree) | 0.009 / 0.012 / 0.034 | 0.009 / 0.020 / 0.036 | 0.010 / 0.012 / 0.015 |
| Part-number prefix range | 0.017 / 0.023 / 0.044 | 0.017 / 0.019 / 0.041 | 0.018 / 0.020 / 0.023 |
| Filename exact | 0.011 / 0.017 / 0.034 | 0.011 / 0.016 / 0.040 | 0.013 / 0.019 / 0.027 |
| Manufacturer filter | 0.025 / 0.040 / 0.054 | 0.027 / 0.037 / 0.041 | 0.027 / 0.035 / 0.114 |
| Vietnamese, diacritics | 3.210 / 4.386 / 4.682 | 3.281 / 4.711 / 5.444 | 3.708 / 5.082 / 5.804 |
| Vietnamese, no diacritics | 3.344 / 4.397 / 4.634 | 3.273 / 4.567 / 5.279 | 3.504 / 4.578 / 5.013 |
| Vietnamese, mixed case | 3.295 / 4.080 / 4.945 | 3.269 / 4.795 / 4.919 | 3.682 / 5.973 / 8.288 |
| FTS token, `ORDER BY rank` | 246.10 / 253.10 / 255.24 | 245.21 / 259.13 / 265.13 | NOT SUPPORTED |
| FTS token, no rank | **0.032 / 0.044 / 0.075** | **0.020 / 0.042 / 0.052** | NOT SUPPORTED |
| FTS prefix, `ORDER BY rank` | 285.23 / 332.77 / 343.39 | 292.28 / 301.04 / 306.22 | NOT SUPPORTED |
| FTS prefix, no rank | **11.17 / 13.47 / 19.76** | **10.43 / 11.93 / 13.35** | NOT SUPPORTED |
| FTS multi-field, rank | 243.72 / 281.50 / 306.56 | 249.78 / 261.40 / 267.65 | NOT SUPPORTED |
| FTS pagination OFFSET 10000 | 250.93 / 259.05 / 261.76 | 247.87 / 255.37 / 258.96 | NOT SUPPORTED |
| FTS substring (trigram) | 6.912 / 7.922 / 8.478 | NOT SUPPORTED | 6.744 / 7.790 / 8.713 |
| FTS prefix substring | 10.17 / 11.19 / 11.84 | NOT SUPPORTED | 10.12 / 10.96 / 11.60 |
| B-tree pagination OFFSET 1000 | 0.022 / 0.029 / 0.117 | 0.022 / 0.023 / 0.025 | 0.023 / 0.025 / 0.027 |

Key finding: for broad FTS matches, `ORDER BY rank` costs ~250–300 ms because FTS5 scores every match; returning the first page by row order costs 0.02–11 ms. The UI should not rank broad queries, or should restrict candidates first (for example exact/prefix B-tree, then rank the small subset).

### 5.3 Incremental update (30 000 rows: 10k insert + 10k update + 10k tombstone, FTS triggers active)

| Phase | S1 | S2 | S3 |
|---|---:|---:|---:|
| Insert new rows | 3.02 s | 2.77 s | 2.87 s |
| Metadata update | 0.98 s | 0.33 s | 0.68 s |
| Tombstone | 0.84 s | 0.33 s | 0.62 s |
| DB growth ratio | 0.292 % | 0.027 % | 0.243 % |

Growth ratio = final file growth / previous file size after checkpoint; WAL churn is not included.

### 5.4 Concurrent read/write (4 reader threads + 1 writer, 10 s bound)

| Metric | S1 | S2 | S3 |
|---|---:|---:|---:|
| Writes completed (of 20k attempted) | 20 000 | 20 000 | 20 000 |
| Errors | **0** | **0** | **0** |
| Reads | 548 109 | 162 674 | 399 001 |
| Read p50 / p95 / p99 | 0.010 / 0.026 / 0.169 ms | 0.009 / 0.021 / 0.153 ms | 0.009 / 0.021 / 0.153 ms |

An earlier unbatched autocommit writer produced thousands of `database is locked` errors; batching the writer in 1 000-row transactions eliminated them. This is a real design requirement for the local DB.

### 5.5 Interrupted-run recovery / resume

`resume-test`: a child process loaded products in 20k batches and was killed after the second checkpoint marker (40 000 rows). Reopen: `PRAGMA integrity_check=ok`; resume completed to 333 333 products (the 400k-artifact scale target), no duplicates. **PASS.**

### 5.6 Integrity

- `PRAGMA integrity_check = ok` after load, update and resume for all strategies.
- FTS5 `integrity-check` OK for every enabled FTS table (S1 both, S2 unicode, S3 trigram).

## 6. Index strategy comparison and recommendation

| Criterion | S1 | S2 | S3 |
|---|---|---|---|
| Token / prefix / phrase search | Yes | Yes | No |
| Substring search | Yes | No | Yes |
| DB size | 3.94 GB | **3.00 GB** | 3.66 GB |
| Build time | 430 s | 321 s | **288 s** |
| Incremental growth | 0.292 % | **0.027 %** | 0.243 % |
| Vietnamese normalized search | Yes | Yes | Yes |
| Ranked-search latency | ~250 ms | ~250 ms | n/a |

**Recommendation: S1 (dual FTS5) for the first implementation**, because it supports both token/prefix and substring search without a strategy switch, at a measured cost of +0.94 GB and +109 s over S2. If substring search is dropped as a product requirement, **S2 is the cheaper choice** (3.00 GB). S3 alone is not recommended because it loses token/prefix semantics. Independent of the strategy, avoid `ORDER BY rank` for broad matches.

## 7. Provider recommendation

**Provider candidate:** `Microsoft.Data.Sqlite 8.0.11` + `SQLitePCLRaw.bundle_e_sqlite3 2.1.6` (SQLite 3.41.2), MIT/Apache-2.0/public-domain, xcopy deployment with x64 `e_sqlite3.dll`, FTS5 unicode61 + trigram verified.

**Production readiness: NOT READY.** Open gates:
1. The Tool has no SQLite provider; a separate owner-approved integration task is required.
2. Native DLL resolution must be tested inside the actual EPLAN add-in process.
3. .NET no-open-handle swap and process-kill recovery must be executed with the real provider (the M2 resume test is a harness prototype).
4. `net481` and the EPLAN 2026 host are not installed on this VM.

## 8. Minimum local DB contract and lifecycle

See `docs/research/M2-LOCAL-DB-CONTRACT.md`. Summary: record identity is `version_id + product_id` (never SHA), exact `part_key` is preserved with an additive normalized search form, only verified `AVAILABLE` blobs are download-capable, `PENDING_CACHE` records remain searchable, license/quota stay runtime, snapshots are validated and atomically swapped with two backups, deltas are transactional with opaque cursors and explicit tombstones, and every payload is hash/size/row-count verified before mutation.

## 9. Cross-check with AGENT-02 (Backend M2, Issue #4)

The workload profile used here matches Issue #4 exactly: 3M artifacts, 3M current versions, 2.5M products, 4.5M links (1.5 average), 2k manufacturers, seed 20261212, Vietnamese/accented/mixed-case/duplicate-like/no-diacritic data. Result JSON keys shared with the Backend review: `load_seconds`, `sizes[].db_file_bytes/page_count`, `bench.<query>.p50_ms/p95_ms/p99_ms/rows_sampled`, `update.phases.*`, `concurrent.*`, `integrity.*`. The optional +20% historical variant was not run on Windows (see §10).

## 10. Limitations and not-run items

- **+20% historical-version stress variant: NOT RUN.** Reason: time and disk budget on this VM (peak 3.94 GB for the main run; free space 10.5 GB). Proposed method: add 600 000 extra version rows for existing artifacts with a `historical` flag, re-run the same S1 pipeline, and compare DB size, update time and query latency.
- Cold start does **not** flush the OS file cache; it measures a cold .NET connection/pool, not cold disk I/O.
- Only one machine/disk was tested; no cross-machine variance.
- Concurrent test is bounded (4 readers, 10 s); not an overload test.
- The Tool provider does not exist; EPLAN add-in integration was not tested.
- `net481`/EPLAN 2026 was not available on this VM.
- Update write amplification excludes WAL churn.

## 11. Delivery record

- Base SHA: `d41233c04754c8a3d3952988f317a59bc435f7e9`.
- Implementation commit and remote HEAD: recorded in `artifacts/M2-DELIVERY.json` and the Issue #8 comment after `git ls-remote`.
- SHA-256 manifest of changed files: `artifacts/M2-SHA256-MANIFEST.txt`.

## 12. Post-review evidence follow-up (corrective commit)

This section answers the Coordinator follow-up. All previous 3M numbers (§5) are preserved as historical evidence from implementation commit `58a3d89`; the 3M profiles were **not** re-run because the benchmark path did not change. The new checks run on a **300 000-row** synthetic S1 database (`artifacts/m2-evidence-followup/`, SQLite 3.41.2, Microsoft.Data.Sqlite 8.0.11).

### 12.1 EXPLAIN QUERY PLAN (actual output, sample scale)

| Query | Plan detail (verbatim) |
|---|---|
| Exact part lookup | `SEARCH catalog_search USING COVERING INDEX idx_search_part_norm (part_key_norm=?)` |
| Filename prefix | `SEARCH catalog_search USING COVERING INDEX idx_search_filename_key (filename_key>? AND filename_key<?)` |
| unicode61 FTS token | `SCAN fts_u VIRTUAL TABLE INDEX 32:M4` |
| Trigram substring | `SCAN fts_t VIRTUAL TABLE INDEX 0:M3` |
| Manufacturer filter | `SEARCH catalog_search USING COVERING INDEX idx_search_mfr_norm (manufacturer_norm=?)` |

All five plans were captured; none is inferred. Raw output: `evidence-console.log` + `evidence-results.json` (`query_plans`). The plans are sample-scale evidence; 3M plan shape was not re-captured.

### 12.2 1- and 2-Unicode-character substrings

| Input | Normalized | Unicode chars | Trigram hits | Supported |
|---|---|---:|---:|---|
| `đ` | `d` | 1 | 0 | **No** |
| `Độ` | `do` | 2 | 0 | **No** |
| `Độn` | `don` | 3 | 47 102 | Yes |
| `電` | `電` | 1 | 0 | **No** |
| `電動` | `電動` | 2 | 0 | **No** |
| `電動機` | `電動機` | 3 | 1 | Yes |

Trigram does **not** accelerate terms shorter than 3 consecutive Unicode characters. Measured fallback for a 2-character term: `title_norm LIKE '%do%'` → 29 997 hits in **93.8 ms** at 300k rows (full scan, not trigram-accelerated; 3M not measured). Short-term search therefore needs an explicit product decision (prefix/token search or a separate n-gram index), not a trigram claim.

### 12.3 Punctuation, quotes and FTS operator/injection

Valid punctuation/quoted input through parameter binding + phrase escaping:

| Input | Escaped | Hits | Result |
|---|---|---|---:|
| `ABC-123/XY_9.8 "quoted" (test)` | `"ABC-123/XY_9.8 ""quoted"" (test)"` | 1 | **PASS** |

Adversarial inputs (raw vs escaped, canary table intact after every case):

| Input | Raw outcome | Escaped outcome | Canary |
|---|---|---|---|
| `AND` | rejected: `fts5: syntax error near "AND"` | accepted | alive |
| `"` | rejected: `unterminated string` | accepted | alive |
| `NEAR(` | rejected: `fts5: syntax error` | accepted | alive |
| `part_key_norm:secret` | **accepted** (valid FTS column filter — changes query semantics) | accepted as literal phrase | alive |
| `'; DROP TABLE canary; --` | rejected: `fts5: syntax error` | accepted | alive |

Interpretation: SQL parameter binding prevents SQL structure changes (canary survives), but FTS5 has its own query language. `part_key_norm:secret` demonstrates that accepting adversarial input without error is not proof of safety. Every user term must be escaped as a quoted FTS phrase.

**Escaping status: verified only in the harness. The production Windows client does not implement or verify FTS escaping → NOT READY for M3.** Do not claim safety based only on rejected adversarial inputs.

### 12.4 M3 integration gate

Native-DLL resolution, x86/x64 loading, initialization/disposal and runtime lifecycle inside the actual EPLAN add-in remain **NOT RUN**. The explicit gate and exit criteria are in `docs/research/M3-INTEGRATION-GATE.md`.

### 12.5 Not READY list

- Production FTS escaping and query-building not implemented/verified.
- 1–2 character substring search not solved (full-scan fallback only).
- EPLAN add-in provider/native DLL lifecycle not tested (M3 gate).
- No SQLite provider exists in the Tool; production integration is not authorized.
- 3M query plans not re-captured (sample-scale plans only).

## 13. Tóm tắt tiếng Việt

Đã chạy benchmark thật trên VMware cho đủ 3 triệu bản ghi EDZ tổng hợp với cả ba chiến lược index. Provider duy nhất có FTS5 (unicode61 + trigram) là `Microsoft.Data.Sqlite 8.0.11` + `SQLitePCLRaw.bundle_e_sqlite3 2.1.6` (SQLite 3.41.2); provider của host EPLAN (SQLite 3.8.6) và `System.Data.SQLite.Core 1.0.119` (SQLite 3.46.1) đều không có FTS5. S1 (dual FTS) cho DB 3.94 GB, load 137 s + index/FTS 78 s; exact/prefix/filename/manufacturer dưới 0.06 ms p99; substring 8.5 ms p99; token/prefix có `ORDER BY rank` ~255–343 ms p99 nhưng bỏ rank chỉ 0.075–19.8 ms. S2 (unicode only) 3.00 GB, không substring. S3 (trigram only) 3.66 GB, mất token search. Đề xuất S1 cho lần triển khai đầu, hoặc S2 nếu bỏ substring; provider candidate là Microsoft.Data.Sqlite nhưng **NOT READY** cho production integration cho đến khi test trong tiến trình EPLAN thật.
