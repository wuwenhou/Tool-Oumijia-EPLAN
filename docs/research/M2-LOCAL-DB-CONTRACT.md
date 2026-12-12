# M2 — Minimum Local Catalog DB Contract (Windows)

- **Status:** engineering proposal for M2. It does **not** freeze Backend DTO fields, endpoints or enums.
- **Scope:** what the Tool needs locally to consume a future catalog snapshot/delta feed safely.
- **Provider:** FTS5-capable .NET provider required (measured candidate: `Microsoft.Data.Sqlite 8.0.11` + `SQLitePCLRaw.bundle_e_sqlite3`). Final selection is in `M2-3M-BENCHMARK-REPORT.md`.

## 1. Required logical data

| Dimension | Required locally | Notes |
|---|---|---|
| Record identity | `catalog_record_id` (version + product), `version_id`, `product_id`, `artifact_id` | Opaque server IDs; never key rows by SHA-256 |
| Product identity | exact `part_key` preserved, plus a separate normalized search form | Normalization is additive only |
| Publication | opaque `publication_id`, publication state | Never reuse Telegram `part_key` |
| Filename | `filename` display value, frozen `filename_key_v1` | `@edz-file:` + NFC(basename).lower() |
| Content | `sha256` (64 lowercase hex), `size_bytes > 0`, local cache path | Blob identity only; shared by many records |
| Manufacturer / group | manufacturer name + id, product group id/name | Reference tables mirrored |
| Metadata | description, EAN, `metadata_state`, parser provenance | NULL when missing; never fabricated |
| Validation | level, result, validator name/version, EPLAN version/build, validated_at, evidence type | Append-only history; latest-per-type projection |
| Availability | `AVAILABLE`, `PENDING_CACHE`, `UNAVAILABLE` | Searchability does not depend on AVAILABLE |
| Current selection | product-level selected version or `REVIEW_REQUIRED` | Server-provided; Windows must not recompute a private tie-break |
| Relations | `PRIMARY` / `RELATED` per artifact-product link | Preserve every relation |
| Provenance | publication evidence kind/state | Provenance only; never a validation level |

Minimum derived projections:

- `is_searchable` (fail-closed conjunction of lifecycle, proof, identity, quarantine/conflict and validation-visibility gates);
- `download_capable` (searchable + verified AVAILABLE blob);
- `is_conflict_hidden` (same filename key, different SHA, until reviewed);
- `is_withdrawn` (explicit tombstone reason).

License/quota state is **runtime only** and must not be stored in the catalog.

## 2. Snapshot / delta consumption

The client only needs these semantics; field names remain TBD:

1. A manifest with schema/contract version, snapshot id, previous snapshot id, data watermark, record count, shard hashes/sizes/row counts, minimum client version.
2. Shards fetched through an authorized reference; never an R2 object key or private path.
3. Verify length + SHA-256 + row count **before** any local mutation.
4. Full snapshot applied to a separate staging DB, validated, then atomically swapped.
5. Delta bound to a base snapshot id and watermark range; opaque authenticated cursor.
6. Explicit UPSERT and TOMBSTONE (soft withdrawal with reason); event id and entity revision for idempotent replay.
7. Expired/unknown cursor → discard cursor and require a full snapshot.

## 3. Local DB lifecycle

| Stage | Requirement |
|---|---|
| Build | New staging file (`catalog-<token>.db`) with the baseline schema; bounded batches; progress table for resume. |
| Validate | `PRAGMA integrity_check`, FTS5 integrity-check, foreign-key check, record/shard counts, manifest SHA. |
| Swap | All connections closed, `SqliteConnection.ClearAllPools()`, then atomic replace; keep two backups. A file with an open handle cannot be replaced (measured on Windows). |
| Version | `PRAGMA user_version` + migration table with checksums; unknown newer version fails closed. |
| Update | Per-batch transaction: mutations + cursor + audit row; commit advances the cursor; failure rolls back. |
| Recover | Restart resumes from the last committed cursor/checkpoint; interrupted snapshot leaves the live DB untouched; corrupt/newer state falls back to the last validated backup. |
| Retention | Keep the active DB + two validated backups; delete only regenerable payloads. |
| Privacy | No token, signed URL, license key, Telegram chat/message id or private source path in the DB, history or logs. |

## 4. Provider/runtime prerequisites

- FTS5 with `unicode61 remove_diacritics 2` and `trigram case_sensitive 0`.
- x64 .NET Framework 4.8 (EPLAN host), offline-copyable native `e_sqlite3.dll`.
- WAL mode, busy timeout, parameterized SQL, FTS query escaping.
- Actual EPLAN add-in-process validation is a separate gate (the M2 harness is EPLAN-free).

## 5. Explicit non-contract

- No API endpoint, JSON field name, enum string or DTO type is frozen here.
- No D1 schema or Worker behavior is defined here.
- No production Tool integration is authorized by this document.
