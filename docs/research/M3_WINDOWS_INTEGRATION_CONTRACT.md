# M3 Windows Integration Contract (AGENT-01)

- **Status:** PROPOSED technical contract for cross-agent review. It does not freeze Backend API DTOs, commercial policy, deployment or production actions.
- **Branch:** `agent/m3-windows-catalog-client`
- **Shared inputs reviewed:** `M3_INTEGRATION_ALIGNMENT.md` and `M3_EDGE_INTEGRATION_CONTRACT_DRAFT.md` from Backend `agent/m3-cloudflare-d1-workers-r2` @ `f22e1c07ce0490cc584bb08b5f7667f0bb249821`.
- **Scope:** IA-09 (snapshot DTO/projection/sort/manifest/container), IA-10 (`filename_key_v1`), IA-11 (download DTO/host/TTL). No Tool runtime, production csproj, MSI, installer, EPLAN settings, release or main change.

## 1. SQLite snapshot projection

The exported shard is a SQLite database containing exactly one customer-visible table, `catalog_records`. It must not contain the operational M1 schema, Telegram/source IDs, R2 object keys, license references, device IDs, tokens or operator notes.

```sql
CREATE TABLE catalog_records (
    rowid                 INTEGER PRIMARY KEY,          -- local only, not an API identity
    record_id             TEXT    NOT NULL UNIQUE,      -- stable customer record identity
    version_id            TEXT    NOT NULL,              -- opaque
    product_id            TEXT    NOT NULL,              -- opaque
    artifact_id           TEXT    NOT NULL,              -- opaque
    publication_id        TEXT,                         -- opaque, nullable
    sha256                TEXT    NOT NULL CHECK(length(sha256)=64),
    size_bytes            INTEGER NOT NULL CHECK(size_bytes>0),
    part_key              TEXT    NOT NULL,              -- exact EPLAN key, never rewritten
    part_key_norm         TEXT    NOT NULL,              -- search-only normalization
    filename              TEXT    NOT NULL,
    filename_key_v1       TEXT    NOT NULL,              -- pinned Unicode 15.1 candidate; application-computed
    manufacturer_id       TEXT,
    manufacturer_name     TEXT,
    manufacturer_norm     TEXT,
    product_group_id      TEXT,
    product_group_name    TEXT,
    description           TEXT,                         -- NULL when missing
    description_norm      TEXT,                         -- search-only
    ean                   TEXT,                         -- NULL when missing
    metadata_state        TEXT    NOT NULL DEFAULT 'MISSING',
    validation_level      TEXT    NOT NULL DEFAULT 'Unknown',
    validation_result     TEXT,
    eplan_version_build   TEXT,
    availability          TEXT    NOT NULL DEFAULT 'Unknown',
    download_capable      INTEGER NOT NULL DEFAULT 0,
    is_current_selected   INTEGER NOT NULL DEFAULT 0,
    selection_state       TEXT,
    relation_type         TEXT    NOT NULL DEFAULT 'Related',  -- Primary|Related
    is_conflict_hidden    INTEGER NOT NULL DEFAULT 0,
    is_withdrawn          INTEGER NOT NULL DEFAULT 0,
    withdrawn_reason      TEXT,
    updated_at            TEXT    NOT NULL DEFAULT ''
);
```

Required indexes:

```sql
CREATE INDEX idx_records_part_norm    ON catalog_records(part_key_norm);
CREATE INDEX idx_records_filename_key ON catalog_records(filename_key_v1);
CREATE INDEX idx_records_mfr_norm     ON catalog_records(manufacturer_norm);
CREATE INDEX idx_records_flags        ON catalog_records(validation_level, availability, is_withdrawn, is_conflict_hidden);
CREATE INDEX idx_records_keyset       ON catalog_records(part_key_norm, record_id);
CREATE INDEX idx_records_sha          ON catalog_records(sha256);
```

Required FTS5 tables (external content, `content_rowid='rowid'`):

- `fts_unicode`: `part_key_norm, filename_key_v1, manufacturer_norm, description_norm`, tokenizer `unicode61 remove_diacritics 2`.
- `fts_trigram`: `part_key_norm, filename_key_v1`, tokenizer `trigram case_sensitive 0`.

Unique keys: `record_id` only. `sha256` is **not** unique (one blob may serve many records).

Implementation status: **implemented** in `SqliteCatalogProvider.BaseSchema`; the test shard DDL mirrors it.

## 2. Stable sort order and shard boundary

- **Stable local order:** `ORDER BY part_key_norm ASC, record_id ASC` using SQLite BINARY collation. Keyset pagination is `(part_key_norm, record_id) > (@afterKey, @afterId)`; no deep OFFSET.
- **Shard boundary contract:** shards are disjoint sets of `record_id`. Each shard is validated with `min(record_id)`/`max(record_id)`; sorted ranges must not overlap (`previous.max < next.min`). Duplicate `record_id` across shards is rejected.
- **Implementation status:** keyset ordering and boundary overlap detection are implemented (`SHARD_BOUNDARY_OVERLAP`, `SHARD_DUPLICATE_RECORD`). The shard-to-shard ordering itself does not affect the final DB because each row is keyed by `record_id`.

## 3. Canonical manifest

- **Byte serialization:** UTF-8 without BOM, no trailing whitespace, no trailing newline. Any LF is literal content.
- **Property order (fixed template):** `schema_version`, `contract_version`, `snapshot_id`, `generation`, `generated_at_utc`, `record_count`, `total_bytes`, `previous_snapshot_id`, `min_client_version`, `data_watermark`, `shards`; each shard: `number`, `sha256`, `size_bytes`, `row_count`, `codec`, `payload_ref`.
- **Self-hash exclusion:** the manifest contains **no self-hash property**. `manifest_sha256` is supplied out-of-band by the trusted transport and is the SHA-256 of the exact manifest bytes.
- **Timestamp encoding:** RFC 3339 UTC, `yyyy-MM-ddTHH:mm:ssZ`, no fractional seconds.
- **Numbers:** JSON integers only (no floats/exponents). `total_bytes` = sum of shard `size_bytes`; `record_count` = sum of shard `row_count`.
- **Shard `sha256`:** lowercase 64-hex SHA-256 of the exact served shard payload bytes.
- **Shard `size_bytes`:** exact served payload byte length.
- **Shard `row_count`:** rows in `catalog_records` inside the decoded SQLite shard.
- **`payload_ref`:** opaque API path/id; never an R2 key, signed URL or numeric-only sequence token. Windows and Cloudflare parser candidates reject numeric-only values.
- **Strings:** opaque IDs are not normalized; no HTML escaping; duplicate keys and unknown properties are rejected by the final parser.

Implementation status: `SnapshotManifest.Parse(bytes, trustedSha256)` verifies the trusted SHA-256 over exact bytes before strict UTF-8 decoding or parsing. It rejects duplicate (including Unicode-escaped equivalent), unknown and missing properties; enforces exact field types, integer-only canonical numbers, fixed property order, compact JSON, UTC-second timestamps, total sums, schema version 3, and provisional 2 MiB / 2,048-shard limits. The parser implementation and tests remain isolated from Tool runtime and installer. Twenty-five parser regression cases (S-P01..S-P25) now cover duplicate/escaped duplicate keys, unknown/missing properties, wrong types, fractional/exponent/unsafe numbers and unsafe aggregate totals, empty manifest, raw-deflate codec rejection, bad timestamps, trailing JSON, property order, nesting, invalid UTF-8, exact-byte digest, size/schema/shard limits and numeric-only payload_ref. Snapshot bootstrap also includes S-20 for ZIP entry-name mismatch. The Windows/net48 build/test run remains pending; no new PASS is claimed.

## 4. Container: ZIP/deflate

- **Canonical first-integration container: ZIP archive**, exactly one entry named `shard-{number:D5}.sqlite`.
- **Compression method: Deflate (8)**; no encryption; no directory entries; UTF-8/ASCII names; ZIP64 allowed.
- The manifest `sha256`/`size_bytes` are over the ZIP bytes; `row_count` is over the SQLite DB inside.
- Raw deflate remains only a direct internal codec regression helper; it is not accepted by the strict snapshot wire parser. The only wire codec candidate is `zip-deflate`.
- **Zstandard remains disabled** (`ZSTD_CODEC_NOT_VERIFIED`). `.sqlite.zst` is not assumed usable. Deflate is available through the .NET Framework built-in `System.IO.Compression`.
- Implementation: `ZipShardCodec` validates the local header (signature, no encryption flag, method 8), exactly one entry, plain `.sqlite` name, then extracts.

## 5. `filename_key_v1`

**Status: shared implementation candidate / NOT FROZEN.** The shared algorithm and 21 golden vectors are in `contracts/filename_key_v1_unicode_15_1.json` (copied into this project as `src/Oumijia.CatalogClient/filename_key_v1_unicode_15_1.json`).

Candidate algorithm:
1. Extract basename after the last `/` or `\\`, independent of host OS.
2. Normalize to NFC.
3. Map each Unicode scalar through the frozen Unicode 15.1.0 per-scalar lowercase offset table. A mapping that expands to more than one scalar is not applied; preserve the original scalar. Mapping is context-free (for example, capital Greek sigma maps to ordinary small sigma, not contextual final sigma).
4. Do not trim, casefold, remove diacritics or apply compatibility normalization.
5. Wire key = `@edz-file:` + mapped basename. Prefixless storage candidate = mapped basename without the sentinel.

The table SHA-256 is `6b5d676001ecf42bc03fb53af7335fe29c076be2bdee6b000f646f2efdf12d6e` (the exact expected digest is also asserted in code). The application computes the normalized value; D1/SQLite stores and searches it using BINARY semantics. SQL `lower()` is not part of the algorithm.

The shared vector set now includes supplementary-plane case conversion (`U+10400 DESERET CAPITAL LETTER LONG I` → `U+10428`). Windows filename-prefix search normalizes bare/sentinel prefixes with the same table and computes the exclusive upper range bound by incrementing Unicode scalars, skipping UTF-16 surrogate values; it no longer uses `prefix + U+FFFF`. The net48 harness adds P-29/P-30 to verify the supplementary-plane prefix includes U+10400 entries but excludes U+10429. A prefix consisting entirely of U+10FFFF uses a literal prefix-equality fallback because no finite scalar successor exists.

Key conformance vectors include:
| Input | Expected wire key |
|---|---|
| `ĐỘNG CƠ.EDZ` | `@edz-file:động cơ.edz` |
| `Ma\\u0301y.edz` (NFD) | `@edz-file:máy.edz` |
| `İstanbul.edz` | `@edz-file:İstanbul.edz` (expanding lowercase preserved) |
| `Istanbul.edz` | `@edz-file:istanbul.edz` |
| `ıstanbul.edz` | `@edz-file:ıstanbul.edz` |
| `ẞtraße.edz` | `@edz-file:ßtraße.edz` |
| `ΟΣ.edz` | `@edz-file:οσ.edz` (per-scalar, not contextual final sigma) |
| `ÉPLAN.edz` | `@edz-file:éplan.edz` |
| `電動機.edz` | `@edz-file:電動機.edz` |

**Compatibility is separate and pending:** adding/removing `@edz-file:` between wire and prefixless physical storage does not itself authorize migration or rewrite. Backend, Cloudflare and Windows must explicitly accept the same storage/wire mapping and all shared vectors before the helper is connected to D1 catalogue SQL or any customer flow is enabled.

**Historical-key compatibility gate — unresolved:** The shared algorithm does not prove that existing M1/D1 values were generated with this exact rule. Historical rows may have been populated by Python full `str.lower()` or SQLite ASCII-only `lower()`, both of which can differ (for example U+0130 and contextual sigma). Before enabling any reader or export, recompute the candidate key from every authoritative `filename_original` and compare byte-for-byte with the stored `filename_key_v1`. If any mismatch exists, keep customer routes disabled and submit a separately approved versioned reindex/backfill plan. Never silently overwrite existing keys; the no-rewrite compatibility proposal remains unproven.

## 6. Download DTO consumption

Consumed fields from the Backend API DTO §6 candidate (NOT FROZEN): `version_id`, `Idempotency-Key` header, `download_id`, `state`, reservation `expires_at`, `url`, signed-URL `url_expires_at`, `expected_sha256`, `expected_size_bytes`, optional `content_disposition_filename`, bearer `session_token`; activation inputs `license_key`, `device_id`, `client_version`.
- **API response envelope:** all successful customer API responses must use `{ api_version: 1, request_id, data, error: null }`; error responses use `data: null` and an `error` object. Payload fields are read only from `data`; root-level legacy response fields are rejected as `WORKER_ENVELOPE_INVALID`. `request_id` must be a non-empty opaque string. The loopback mock uses the same envelope so the harness tests the actual DTO contract.

- **URL is memory-only.** It is never written to SQLite, history, logs, telemetry, crash reports or UI. `Redaction.RedactUrl` keeps scheme/host/path; exceptions never include it.
- **Persistent opaque IDs:** `version_id` and `download_id` may be stored as opaque strings; the signed URL may not. Session token is DPAPI-stored; License Key is transient and never stored.
- **Expiry:** The client models two independent timestamps: reservation `expires_at` and signed-URL `url_expires_at`. It creates a download with `POST /api/v1/downloads` and an `Idempotency-Key` header, then renews only by `GET /api/v1/downloads/{download_id}` while the reservation remains `RESERVED`; renewal retains the same `download_id` and does not extend reservation expiry. Generic R2 HTTP `403`/`404`/`410` do not by themselves trigger renewal. `410 RESERVATION_EXPIRED` is terminal: do not reuse the old download or idempotency key.
- **URL policy:** HTTPS only (loopback HTTP in tests), exact host allow-list, no userinfo/fragment, redirects blocked by default, no cross-origin credential forwarding.
- **Integrity:** size + SHA-256 verified before atomic rename; completion assertion only after local verification.
- **Not ready:** A `202 RESERVED` response with `url: null` is not downloadable; the client returns `DOWNLOAD_NOT_READY` without contacting R2 and may query `GET /api/v1/downloads/{download_id}` again. The exact R2 URL representation (SigV4 URL vs opaque Worker-resolved reference), URL host allow-list, and optional required-header policy still need Backend/Cloudflare approval (IA-11). The client does not infer URL expiry from generic HTTP status.
- **Verification:** Latest standalone net48 x64 Actions run [49184205072](https://github.com/wuwenhou/Tool-Oumijia-EPLAN/actions/runs/49184205072) passed **TOTAL=112 PASS=112 FAIL=0 SKIP=0** on code/test HEAD `5619696`; it includes D-01..D-22, including strict versioned API-envelope parsing and rejection of legacy root-level success bodies. Previous DTO-only run [49146250038](https://github.com/wuwenhou/Tool-Oumijia-EPLAN/actions/runs/49146250038) passed 111/111 on `3d0e206`. EPLAN 2022.0.3 integration remains untested on this runner.
- **Standalone test evidence:** the Windows net48 x64 harness includes 25 strict manifest parser cases (plus S-20 ZIP entry binding) and D-01..D-22 download cases; latest run `49184205072` passed 112/112. EPLAN 2022.0.3 integration remains a separate unrun probe.

### Parser conformance limits

- Manifest schema version: 3 only.
- Maximum manifest bytes: 2 MiB; maximum shard descriptors: 2,048 (provisional defensive limits, not frozen capacity commitments).
- JSON nesting depth: 32 maximum; UTF-8 is decoded strictly and a BOM is rejected. Numeric fields also use the cross-language IEEE-754 safe-integer ceiling `9007199254740991` to match TypeScript `Number.isSafeInteger`. Aggregate `record_count` and `total_bytes` sums are checked against the same ceiling after each shard is accumulated.
- The external manifest digest is verified before parsing; the parser never hashes a reserialized representation.
- Wire codec candidate is `zip-deflate` (ZIP method 8, one `shard-NNNNN.sqlite` entry). Raw `deflate` remains available only to the legacy/test path and is not the first-integration wire value.

## 7. EPLAN checks (EPLAN 2022.0.3 x64, script probe)

| Check | Result | Evidence |
|---|---|---|
| Add-in process x64 / native resolution | **PASS** | `eplan-probe-alignment-run1.log` / `run2.log` |
| FTS5 unicode61 + trigram in EPLAN | **PASS** | same |
| Wrong-architecture (x86) native DLL rejection | **PASS** | `x86_load_error=193 (ERROR_BAD_EXE_FORMAT)` |
| Atomic swap while connection open | **PASS (mechanism)** | `swap_while_open=BLOCKED IOException`, `swap_after_clear=OK` |
| EPLAN restart repeatability | **PASS** | two independent W3u runs, identical results |
| Add-in unload/reload | **NOT RUN** | no supported mechanism without registration/settings change |
| MSI upgrade/rollback | **NOT RUN** | requires MSI change (not authorized) |
| Integrated catalog end-to-end in EPLAN | **NOT RUN** | requires frozen API DTO and Tool integration |

No PASS is claimed for NOT RUN items.

## 8. Open items for Cloudflare/Backend approval

1. Backend/Cloudflare must confirm the fixed-template canonical bytes (the Windows parser now rejects duplicate/unknown/missing properties, wrong types, non-integer numbers, bad timestamps, non-canonical order/whitespace and trailing content).
2. Confirm the exact shard entry name `shard-NNNNN.sqlite`, `payload_ref` type and transport digest binding.
3. Confirm the wire codec literal `zip-deflate` (ZIP method 8) and R2 key naming; raw `deflate` remains only a legacy/test path, and zstd stays disabled.
4. Confirm snapshot authentication, paging endpoint and watermark token format.
5. Confirm download URL type, host allow-list, required headers and TTL.
6. Confirm session token format/claims and device ID semantics (IA-01/02/04/05/11 remain owner decisions).
7. Confirm the error envelope and the exact JSON field names for activation/authorization.
8. Confirm that only opaque IDs and no private source identifiers are exported.

## 9. Implementation GAPs

- `ZipShardCodec` now validates ZIP structure, one entry, Deflate method 8 and exact `shard-NNNNN.sqlite` name against the manifest shard number. Regression case S-20 covers a mismatched entry name.
- Snapshot parser accepts candidate schema v3, `zip-deflate`, external exact-byte SHA-256 and provisional 2 MiB / 2,048-shard ceilings; these limits and the exact DTO remain subject to Backend/Cloudflare approval.
- Shard boundary is validated by `record_id` range; the full `(part_key_norm, record_id)` tuple ordering is a local query order, not a shard boundary claim.
- Download DTO names are provisional; no real Worker/License Server exists.
- Add-in lifecycle, MSI upgrade/rollback and end-to-end integration remain NOT RUN.
- Tool product version `0.7.3` and catalog client version `UNASSIGNED` are unchanged; the current Tool is not a supported catalog client.
