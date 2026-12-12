# Oumijia.CatalogBenchmark (M2 test harness)

Standalone Windows/.NET Framework 4.8 x64 benchmark for a **synthetic** 3,000,000-record EDZ
local catalog. It is a test project only: it is not referenced by the Tool, and it adds no SQLite
provider to any production `csproj`.

## Workload profile (shared with Backend M2)

| Item | Value |
|---|---:|
| EDZ/catalog artifacts | 3,000,000 |
| Current-version records | 3,000,000 |
| Product rows | 2,500,000 |
| Artifact-product links | 4,500,000 (1.5 average) |
| Manufacturers | 2,000 |
| Seed | 20261212 |
| Historical +20% stress variant | optional, documented separately |

Data is generated deterministically from the seed (`SplitMix64` keyed by row id), so a resumed load
produces the same rows. Strings include Vietnamese with/without diacritics, accented Latin, mixed
case, punctuation, duplicate-like names and no-diacritic aliases. **No EDZ binary, Telegram,
customer or production data is used.**

## Build and run

```powershell
dotnet build tests/Oumijia.CatalogBenchmark/Oumijia.CatalogBenchmark.csproj -c Release

$exe = "tests\Oumijia.CatalogBenchmark\bin\Release\net48\Oumijia.CatalogBenchmark.exe"

# Provider/runtime probe (FTS5, unicode61, trigram, x64)
& $exe provider-probe --run-dir artifacts\m2-full-S1

# Full run for one index strategy (S1 = unicode61 + trigram)
& $exe all --run-dir artifacts\m2-full-S1 --strategy S1 --fresh --iterations 100

# Individual stages
& $exe load     --run-dir <dir> --strategy S1 --fresh
& $exe bench    --run-dir <dir> --strategy S1 --iterations 100
& $exe update   --run-dir <dir> --strategy S1 --rows 30000
& $exe concurrent --run-dir <dir> --strategy S1
& $exe resume-test --run-dir <dir>
```

`load` is resumable: progress is stored in the `load_progress` table and rows are generated from
their id, so re-running after interruption continues without duplicates.

## Index strategies

| Strategy | FTS tables | Purpose |
|---|---|---|
| `S1` | `fts_u` unicode61 + `fts_t` trigram | full dual-FTS design |
| `S2` | `fts_u` unicode61 only | token/prefix; substring marked NOT SUPPORTED |
| `S3` | `fts_t` trigram only | substring; unicode token search marked NOT SUPPORTED |

## Outputs

Each run writes JSON into the run directory: `provider-results.json`, `load-*.json`, `bench-*.json`,
`update-*.json`, `concurrent-*.json`, `resume-*.json`, `m2-*-results.json`. Synthetic `.db` files are
regenerable and are not committed.

## Notes

- Cold-open measurement does **not** flush the OS file cache; it measures a cold .NET connection/pool.
- `PRAGMA integrity_check` and FTS5 `integrity-check` run after load and after updates.
- The SQLite provider is a **candidate** (`Microsoft.Data.Sqlite 8.0.11` + `SQLitePCLRaw.bundle_e_sqlite3`),
  not a Tool provider. See `docs/research/M2-PROVIDER-COMPATIBILITY.md`.
