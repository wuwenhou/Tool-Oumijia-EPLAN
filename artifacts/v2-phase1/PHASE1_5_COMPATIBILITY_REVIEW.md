# PHASE 1.5 — Windows Tool × D1/R2 Compatibility Review

**Task:** `[PHASE 1.5][AGENT-01][VMWARE] Windows Tool × D1/R2 compatibility review` (Tool-Oumijia-EPLAN Issue #7)
**Agent / machine:** AGENT 01 — VMware VM `DESKTOP-SF4TGUV`, Windows 10 x64, user `oumijia`
**Date:** 2026-12-12
**Mode:** read-only documentation review. No application source, schema, tests, installer, MSI, runtime, EPLAN registration or settings were changed in the Tool repository.

## 0. Inputs, exact HEADs and hashes

| Input | Exact revision | SHA-256 |
|---|---|---|
| Tool source repository (`wuwenhou/Tool-Oumijia-EPLAN`) | HEAD `18af5be25e0724ddab45f3cdb48e9d80ee4e179f` (`origin/feature/edz-library-v1`; worktree `edzlib089`) | — |
| Backend D1/R2 baseline (`wuwenhou/oumijia-edz-python`, branch `coord/phase-1-5-d1-r2-v0.2`) | HEAD `36ddc980794fb837998c4c0378d3b713294e77d5` | — |
| `artifacts/v2-phase1/DESIGN.md` | local design artifact (not committed to Tool repo) | `ea3a4773f85f25f3b9a6ba6741dfe95394f158349935d1586035e34e65f42896` |
| `artifacts/v2-phase1/local_catalog_schema.sql` | local design artifact | `334bcc8e0ab28267a881e6b29483427e10661c36e81bfd930778ca34000f12f6` |
| `artifacts/v2-phase1/REPORT.md` | local design artifact | `c54b172775ab9cdc98cd4b5e4b21a2c3b6b5d0cd769aca1535b804849585d2dd` |
| `artifacts/v2-phase1/validation.log` (13/13 PASS) | local validation log, SQLite 3.45.3 | `4cf823f0ad1807627a974e58518902517a69e5b4301b8a9a5296ca4d657e72c4` |
| `artifacts/v2-phase1/validation-result.json` | local validation result | `15c71a2c4990cbd3b047b14ea7eb6675a30c897ce3b61b235b3695a388a6b45a` |

Additional backend baseline documents read (extracted read-only via `git show`, no worktree change):
`docs/proposals/d1-r2-v0.2/README.md`, `d1/0001_catalog_schema.sql`, `r2/R2_OBJECT_CONTRACT_v0.2.md`, `decisions/OPEN_DECISIONS.md`, `validation/SQL_VALIDATION.md`, and `docs/OUMIJIA_EDZ_Library_v2_Data_Contract_v1.md`.

**Availability finding:** the full `OUMIJIA_EDZ_Library_v2_Data_Contract_v1.1.md` referenced by the task is **not present in any ref** of the backend repository at review time (only `Data_Contract_v1.md` exists on the baseline branch). Exact Section 15 owner decisions therefore cannot be reproduced and are marked BLOCKED rather than guessed.

## 1. Verdict summary

| # | Review item | Verdict |
|---|---|---|
| 1 | D1 field → Windows field mapping | **GAP** |
| 2 | Identity mapping / non-collision | **GAP** |
| 3 | Publication provenance is not validation | **PASS** |
| 4 | Validation level/evidence mapping | **GAP** |
| 5 | Fail-closed `is_searchable` / `is_downloadable` | **GAP** (design intent PASS, projection rule unresolved) |
| 6 | Snapshot manifest / shard / swap / rollback / cursor binding | **GAP** (swap/rollback/backup PASS, manifest + binding missing) |
| 7 | Delta cursor / revision / tombstone / replay | **GAP** |
| 8 | Download flow by `version_id` → R2 direct | **GAP** |
| 9 | Local dual FTS5 stays a Windows concern | **PASS** |
| 10 | Provider/runtime: FTS5, triggers, WAL, swap, crash recovery | **GAP** (FTS5/triggers/WAL validated; swap/crash not tested) |
| 11 | Missing backend data represented as missing | **GAP** |
| 12 | Unmappable DTO fields / lifecycle states | **BLOCKED** (full v1.1 + Section 15 not available) |

Totals: **2 PASS, 9 GAP, 1 BLOCKED.**

## 2. Item-by-item review with evidence

### Item 1 — D1 entity/field → Windows `edz_catalog`: **GAP**

Full mapping in §3. Material gaps:
- `artifact_product_links` allows one artifact/version to contain **many** products, but the Windows prototype keys `catalog_items` by `sha256 UNIQUE` (one row per artifact). This cannot represent multiple part keys sharing one blob.
- `artifact_metadata` fields (`description`, `ean`, `manufacturer_id`, `product_group_id`, `metadata_state`) are artifact-scoped and nullable, while the Windows prototype uses `NOT NULL DEFAULT ''`.
- `artifact_versions.is_searchable/is_downloadable` and `catalog_artifacts.is_searchable` are two different flags; the effective projection rule is not defined.
- `validation_evidence.validation_level` (4 levels) is not representable by the prototype's v1-style `validation_state` tri-state.

### Item 2 — Identity mapping and non-collision: **GAP**

| Server identity | D1 constraint | Windows consequence |
|---|---|---|
| `product_id` | `products.product_id` PK | Must be kept as opaque column; never used as display key. |
| `catalog_artifact_id` | `catalog_artifacts.catalog_artifact_id` PK | Opaque grouping only; not a row key by itself. |
| `version_id` | `artifact_versions.version_id` PK, `UNIQUE(version_id, sha256)` | **Correct primary local identity** together with `product_id`. |
| `publication_id` | `catalog_publications.publication_id` PK (immutable) | Opaque provenance/history only; never reuse Telegram `publish.part_key`. |
| `blob_id` | `blob_objects.blob_id` PK, `UNIQUE(blob_id, sha256)` | Local file/blob identity is `sha256`; `blob_id` is opaque. |
| `sha256` | unique in `blob_objects`, **not** unique in `artifact_versions` | **Must NOT be UNIQUE in the local catalog row table**; two part keys/versions may share one blob. Only the local blob/file-cache table is keyed by `sha256`. |

Contract §4.1/§8 explicitly forbids using SHA-256 as the sole catalog-record key. The current Windows prototype violates that. Proposed fix: `catalog_record_id = version_id + ':' + product_id`, `sha256` non-unique indexed, `local_file_cache.sha256` unique.

### Item 3 — `LEGACY_UPLOAD_PROOF` and `ACK_V24` are publication provenance only: **PASS**

The D1 schema separates `publication_evidence` (`LEGACY_UPLOAD_PROOF`, `ACK_V24`, `SOURCE_INVENTORY`, `MANUAL_IMPORT`) from `validation_evidence` (`SOURCE_ORIGINAL`, `GENERATED_UNVERIFIED`, `STRUCTURAL_ONLY`, `EPLAN_APPROVED`). No Windows design artifact derives a validation level from ACK, and this review preserves that rule:

> **`ACK_V24` and `LEGACY_UPLOAD_PROOF` are publication provenance only. `STRUCTURAL_ONLY` and `EPLAN_APPROVED` are never derived from ACK.** If provenance is shown in the UI it must be a separate, clearly-labelled badge, never a validation level.

### Item 4 — Validation levels/evidence mapping: **GAP**

D1 `validation_evidence` carries `validation_level`, `result`, `evidence_type`, `tool_name`, `tool_version`, `evidence_uri`, `operator_or_system`, `details_json`, `validated_at`, bound to `(version_id, sha256)`, with a CHECK requiring full evidence for `EPLAN_APPROVED`.

The prototype only stores a v1 integer `validation_state`. Required change: a 5-value enum (`UNKNOWN`, `SOURCE_ORIGINAL`, `GENERATED_UNVERIFIED`, `STRUCTURAL_ONLY`, `EPLAN_APPROVED`) plus `validation_result`, `validation_tool`, `validation_tool_version`, `validation_at`, `validation_evidence_type`. What can be displayed/retained: level, result, tool name/version, evidence type, timestamp. What must **not** be synced/stored locally: `evidence_uri` (may contain internal paths), `operator_or_system`, `details_json`, and any source/destination refs. Multiple evidence rows per version require a local `artifact_validation` table keyed by `evidence_id` plus a latest-per-version view.

Also note: whether `SOURCE_ORIGINAL`/`STRUCTURAL_ONLY`/`EPLAN_APPROVED` are customer-visible at all is owner decision Section 15 (1–3) — not decided here.

### Item 5 — Fail-closed projection: **GAP**

What is already correct: all D1 flags default to `0`; the Windows design sets local `is_searchable`/`is_downloadable` to `0` by default and states that local flags never replace server authorization; download must re-authorize server-side.

Unresolved: `catalog_artifacts.is_searchable` is artifact-level while `artifact_versions.is_searchable/is_downloadable` are version-level, and there is no defined precedence. Windows must apply a fail-closed conjunction (`artifact.is_searchable AND version.is_searchable AND version.is_downloadable AND version_state='ACTIVE' AND lifecycle_state='ACTIVE'`) until Backend defines the effective rule. The projection must remain advisory only: the R2 download is issued only after a server authorization for `version_id`.

### Item 6 — Snapshot manifest, shard validation, atomic swap, rollback, retention, cursor binding: **GAP**

| Sub-item | Status | Evidence |
|---|---|---|
| Shard hash/size/row-count in D1 | PASS | `catalog_snapshot_shards.sha256/size_bytes/row_count` |
| Manifest hash and totals in D1 | PASS | `catalog_snapshots.manifest_sha256/total_rows/total_bytes` |
| Manifest fields required by Windows | GAP | Missing `previous_snapshot_id`, `min_client_version`, shard `encoding`/`compression`, contract version; `object_key` must never reach the client |
| Atomic DB swap | PASS (design) | staged DB file + `File.Move` swap, 2 backups retained |
| Rollback / backup retention | PASS (design) | `catalog-backups/`, keep 2 |
| Cursor-to-snapshot binding | GAP | D1 has no explicit snapshot↔`catalog_sync_events.seq` binding field; `previous_snapshot_id` absent. Need a manifest field such as `sync_seq_at_snapshot` (TBD) |
| Accepted snapshot state | PASS | `snapshot_state='READY'` required; Windows must reject other states |

The Windows swap must still be proven on Windows with no open DB handles (see item 10).

### Item 7 — Delta cursor, idempotent upsert, entity revision, tombstones, replay/rollback: **GAP**

D1 `catalog_sync_events` has `seq` (internal monotonic), `event_id UNIQUE`, `entity_type`, `entity_id`, `entity_revision`, `operation IN ('UPSERT','WITHDRAW')`, `created_at`. The API cursor is opaque to clients.

Windows gaps:
- prototype has no `entity_revision` and no `event_id` bookkeeping → must ignore stale revisions and be idempotent by `event_id`;
- `WITHDRAW` must be an explicit soft withdrawal (mark `availability_state='WITHDRAWN'`, `is_current=0`, keep history), **not** a hard `DELETE`;
- no replay test yet (re-applying the same delta must not duplicate rows);
- rollback = per-batch transaction; last committed cursor remains valid.

### Item 8 — Download flow: **GAP**

Target flow (from R2 contract): Windows requests an authorized `version_id` (never an arbitrary object key) → Workers checks `is_downloadable`, license/quota and blob state → Workers resolves `version_id → blob_id → object_key` → short-lived presigned GET URL (2–5 min target) → Windows downloads to `.part` → verify size + SHA-256 → atomic rename → existing `ImportEdzForm`.

Gaps in the Windows design: it currently expresses the request as `sha256` (`DownloadAuthorization` keyed by artifact id/sha), not `version_id`; the authorization request/response DTO is not frozen; the design does not yet require URL redaction (no signed URL in logs or history), host allow-list, or redirect policy. Presigned URL is a bearer credential and must live in memory only.

### Item 9 — Local dual FTS5 remains a Windows concern: **PASS**

D1 uses relational/B-tree indexes only; no D1 FTS is required by the product. Windows keeps `fts_catalog_unicode` (`unicode61 remove_diacritics 2`) for token/prefix/phrase and `fts_catalog_trigram` (`trigram case_sensitive 0`) for substring ≥3 chars (CJK/Vietnamese included), external-content on `edz_catalog` with AFTER INSERT/DELETE/UPDATE triggers. The 13/13 PASS prototype validated both tokenizers, trigger sync and FTS integrity on SQLite 3.45.3.

### Item 10 — Provider gate and runtime: **GAP**

Validated by the Phase 1 prototype (SQLite 3.45.3, 13/13 PASS): FTS5 available, `unicode61` + `trigram`, external-content triggers, WAL, `integrity_check=ok`, FTS5 `integrity-check` OK, 50k synthetic rows in 2.84 s.

Not yet validated / required before implementation: provider gate on the actual .NET provider (`System.Data.SQLite.Core` x64 must report `ENABLE_FTS5` and SQLite ≥ 3.34; fallback `Microsoft.Data.Sqlite` + `SQLitePCLRaw.bundle_e_sqlite3`); no-open-handle atomic DB swap on Windows (file locking); crash recovery (kill during delta apply, during snapshot staging, during swap); WAL checkpoint behaviour; disk budget 3–5 GB. These remain Windows test obligations.

### Item 11 — Data unavailable in Backend v2 must be missing, not fabricated: **GAP**

`artifact_metadata.metadata_state` is one of `MISSING/LEGACY_ONLY/AVAILABLE/PARSE_FAILED/REVIEW_REQUIRED`, and `description`/`ean` are nullable. The Windows prototype uses `NOT NULL DEFAULT ''` for `description`, `ean`, `brand`, `product_group`. Required change: nullable columns (or NULL-preserving sentinel) plus `metadata_state`, so "not extracted" is distinct from "empty". No manufacturer/description/EAN may be invented from filename or part number.

### Item 12 — DTO fields / lifecycle states not mappable without Backend decisions: **BLOCKED**

The full Data Contract v1.1 and Section 15's exact 10 owner decisions are not available in any repository ref at review time. The known v1 open decisions (7) and the D1/R2 proposal open register are listed in §7. Until v1.1 is supplied, exact DTO names, enum values and lifecycle mappings cannot be frozen.

## 3. Full mapping: D1 → API DTO (TBD) → Windows SQLite

Legend: `TBD` = not frozen by Backend v1.1. `NULL` = must preserve SQL NULL. Local v2 schema names are proposals from this review; the v1 prototype schema must be revised accordingly.

### 3.1 `manufacturers`

| D1 field | D1 type/null | API DTO (TBD) | Windows column | Windows type/null | Key/index | Transformation |
|---|---|---|---|---|---|---|
| `manufacturer_id` | TEXT PK | TBD | `manufacturer_id` | TEXT NULL | idx | opaque, copied |
| `canonical_name` | TEXT NOT NULL | TBD | `brand` | TEXT NULL | idx NOCASE | display only |
| `normalized_name` | TEXT NOT NULL UNIQUE | not exposed | `brand_norm` | TEXT NULL | idx | local normalize (lower, collapse) |
| `created_at` | TEXT NOT NULL | not exposed | — | — | — | not needed on client |

### 3.2 `product_groups`

| D1 field | D1 type/null | API DTO (TBD) | Windows column | Windows type/null | Key/index | Transformation |
|---|---|---|---|---|---|---|
| `product_group_id` | TEXT PK | TBD | `product_group_id` (mirror table + catalog) | TEXT NULL | PK/idx | opaque |
| `parent_group_id` | TEXT NULL FK | TBD | `parent_group_id` | TEXT NULL | idx | mirror table for tree |
| `group_code` | TEXT NULL | TBD | `group_code` | TEXT NULL | — | copied |
| `canonical_name` | TEXT NOT NULL | TBD | `product_group_name` | TEXT NULL | idx | display; path computed client-side |

### 3.3 `products`

| D1 field | D1 type/null | API DTO (TBD) | Windows column | Windows type/null | Key/index | Transformation |
|---|---|---|---|---|---|---|
| `product_id` | TEXT PK | TBD | `product_id` | TEXT NOT NULL | part of PK | opaque |
| `manufacturer_id` | TEXT NULL FK | TBD | `manufacturer_id` | TEXT NULL | idx | join manufacturers |
| `manufacturer_part_number` | TEXT NULL | TBD | `part_number` | TEXT NULL | idx | exact, preserve case |
| `mpn_normalized` | TEXT NULL | TBD | `part_number_norm` | TEXT NULL | idx | exact/prefix search only; canonical key preserved |
| `product_group_id` | TEXT NULL FK | TBD | `product_group_id` | TEXT NULL | idx | join groups |
| `canonical_name` | TEXT NULL | TBD | `canonical_name` | TEXT NULL | — | display |
| `description` | TEXT NULL | TBD | `description` | TEXT NULL | FTS | never fabricated |
| `ean` | TEXT NULL | TBD | `ean` | TEXT NULL | idx | never fabricated |
| `identity_status` | TEXT NOT NULL CHECK | TBD | `identity_status` | TEXT NULL | — | display/warning only (TBD) |
| `created_at`, `updated_at` | TEXT NOT NULL | TBD | `updated_at_utc` | TEXT NOT NULL DEFAULT '' | idx | copied |

### 3.4 `catalog_artifacts`

| D1 field | D1 type/null | API DTO (TBD) | Windows column | Windows type/null | Key/index | Transformation |
|---|---|---|---|---|---|---|
| `catalog_artifact_id` | TEXT PK | TBD | `artifact_id` | TEXT NOT NULL | idx | opaque |
| `artifact_type` | TEXT NOT NULL CHECK 'EDZ' | TBD | `artifact_type` | TEXT NOT NULL DEFAULT 'EDZ' | — | constant |
| `lifecycle_state` | TEXT NOT NULL CHECK | TBD | `artifact_lifecycle` | TEXT NOT NULL DEFAULT 'ACTIVE' | idx | filter/searchable only ACTIVE |
| `source_system` | TEXT NOT NULL | **never** | — | — | — | private |
| `filename_original` | TEXT NOT NULL | TBD | `file_name` | TEXT NOT NULL | FTS | display |
| `filename_key_v1` | TEXT NOT NULL | TBD | `filename_key` | TEXT NOT NULL | idx | copied (NFC+lower) |
| `is_searchable` | INTEGER NOT NULL DEFAULT 0 | TBD | `artifact_searchable` | INTEGER NOT NULL DEFAULT 0 | idx | AND with version flag |
| `created_at`, `updated_at` | TEXT NOT NULL | TBD | `updated_at_utc` | TEXT NOT NULL DEFAULT '' | idx | copied |

### 3.5 `artifact_product_links`

| D1 field | D1 type/null | API DTO (TBD) | Windows column | Windows type/null | Key/index | Transformation |
|---|---|---|---|---|---|---|
| `catalog_artifact_id` | TEXT NOT NULL FK | TBD | `artifact_id` | TEXT NOT NULL | idx | join |
| `product_id` | TEXT NOT NULL FK | TBD | `product_id` | TEXT NOT NULL | part of PK | expands one artifact into N catalog rows |
| `relation_type` | TEXT NOT NULL CHECK | TBD | `relation_type` | TEXT NOT NULL DEFAULT 'CONTAINS' | idx | display/priority policy TBD |
| `confidence` | REAL NULL CHECK 0..1 | TBD | `link_confidence` | REAL NULL | — | keep NULL if absent; do not invent |

### 3.6 `blob_objects`

| D1 field | D1 type/null | API DTO (TBD) | Windows column | Windows type/null | Key/index | Transformation |
|---|---|---|---|---|---|---|
| `blob_id` | TEXT PK | TBD | `blob_id` | TEXT NULL | idx | opaque |
| `sha256` | TEXT NOT NULL UNIQUE CHECK 64 | TBD | `sha256` | TEXT NOT NULL CHECK 64 | idx (NOT unique in catalog; unique in `local_file_cache`) | lowercase hex |
| `size_bytes` | INTEGER NOT NULL CHECK >=0 | TBD | `size_bytes` | INTEGER NOT NULL CHECK >0 | — | reject 0 for download (fail closed) |
| `storage_provider` | TEXT NOT NULL CHECK 'R2' | not exposed | — | — | — | server-side |
| `bucket_name` | TEXT NOT NULL | **never** | — | — | — | private |
| `object_key` | TEXT NOT NULL UNIQUE | **never** | — | — | — | private; resolve server-side only |
| `object_state` | TEXT NOT NULL CHECK | TBD | `availability` | TEXT NOT NULL DEFAULT 'UNKNOWN' | idx | map AVAILABLE→AVAILABLE, DELETE_PENDING/ABSENT→UNAVAILABLE, others→UNKNOWN |
| `verified_at` | TEXT NULL | TBD | `blob_verified_at` | TEXT NULL | — | copied |
| `created_at`, `updated_at` | TEXT NOT NULL | TBD | `updated_at_utc` | TEXT NOT NULL DEFAULT '' | idx | copied |

### 3.7 `artifact_versions`

| D1 field | D1 type/null | API DTO (TBD) | Windows column | Windows type/null | Key/index | Transformation |
|---|---|---|---|---|---|---|
| `version_id` | TEXT PK | TBD | `version_id` | TEXT NOT NULL | part of PK | opaque |
| `catalog_artifact_id` | TEXT NOT NULL FK | TBD | `artifact_id` | TEXT NOT NULL | idx | join |
| `version_label` | TEXT NULL | TBD | `version_label` | TEXT NULL | — | display |
| `blob_id` | TEXT NOT NULL | TBD | `blob_id` | TEXT NULL | idx | opaque |
| `sha256` | TEXT NOT NULL CHECK 64 | TBD | `sha256` | TEXT NOT NULL CHECK 64 | idx | content identity |
| `version_state` | TEXT NOT NULL CHECK | TBD | `version_state` | TEXT NOT NULL DEFAULT 'ACTIVE' | idx | searchable only ACTIVE |
| `is_current` | INTEGER NOT NULL DEFAULT 1 | TBD | `is_current` | INTEGER NOT NULL DEFAULT 0 | idx | display/default only; policy TBD |
| `is_searchable` | INTEGER NOT NULL DEFAULT 0 | TBD | `version_searchable` | INTEGER NOT NULL DEFAULT 0 | idx | AND with artifact flag |
| `is_downloadable` | INTEGER NOT NULL DEFAULT 0 | TBD | `version_downloadable` | INTEGER NOT NULL DEFAULT 0 | idx | projection only; re-authorize |
| `created_at` | TEXT NOT NULL | TBD | `version_created_at` | TEXT NOT NULL DEFAULT '' | — | copied |
| `UNIQUE(catalog_artifact_id, blob_id)` | constraint | — | — | — | — | server invariant |
| `UNIQUE(version_id, sha256)` | constraint | — | — | — | — | local check |
| FK `(blob_id, sha256)` | constraint | — | — | — | — | local FK optional |

### 3.8 `publication_evidence`

| D1 field | D1 type/null | API DTO (TBD) | Windows column | Windows type/null | Key/index | Transformation |
|---|---|---|---|---|---|---|
| `publication_evidence_id` | TEXT PK | TBD | `provenance_id` | TEXT NULL | idx | opaque |
| `version_id` | TEXT NOT NULL FK | TBD | `version_id` | TEXT NOT NULL | idx | join |
| `evidence_kind` | TEXT NOT NULL CHECK | TBD | `provenance_kind` | TEXT NULL | idx | display as provenance badge only |
| `source_ref` | TEXT NULL | **never** | — | — | — | private |
| `verified_sha256` | TEXT NULL CHECK 64 | TBD | `provenance_sha256` | TEXT NULL CHECK 64 | — | display only |
| `verified_size_bytes` | INTEGER NULL | TBD | `provenance_size_bytes` | INTEGER NULL | — | display only |
| `destination_ref` | TEXT NULL | **never** | — | — | — | private |
| `evidence_state` | TEXT NOT NULL CHECK | TBD | `provenance_state` | TEXT NULL | idx | display only |
| `verified_at` | TEXT NULL | TBD | `provenance_verified_at` | TEXT NULL | — | copied |
| `details_json` | TEXT NULL | **never** raw | — | — | — | may contain private data |
| `created_at` | TEXT NOT NULL | TBD | `provenance_created_at` | TEXT NULL | — | copied |

### 3.9 `catalog_publications`

| D1 field | D1 type/null | API DTO (TBD) | Windows column | Windows type/null | Key/index | Transformation |
|---|---|---|---|---|---|---|
| `publication_id` | TEXT PK | TBD | `publication_id` | TEXT NULL | idx | opaque immutable identity |
| `version_id` | TEXT NOT NULL FK | TBD | `version_id` | TEXT NOT NULL | idx | join |
| `publication_evidence_id` | TEXT NULL FK | TBD | `provenance_id` | TEXT NULL | idx | opaque |
| `destination_ref` | TEXT NULL | **never** | — | — | — | private |
| `publication_state` | TEXT NOT NULL CHECK | TBD | `publication_state` | TEXT NULL | idx | display; not validation |
| `published_at` | TEXT NULL | TBD | `published_at` | TEXT NULL | idx | copied |
| `created_at` | TEXT NOT NULL | TBD | `publication_created_at` | TEXT NULL | — | copied |

### 3.10 `artifact_metadata`

| D1 field | D1 type/null | API DTO (TBD) | Windows column | Windows type/null | Key/index | Transformation |
|---|---|---|---|---|---|---|
| `catalog_artifact_id` | TEXT PK FK | TBD | `artifact_id` | TEXT NOT NULL | idx | join |
| `manufacturer_id` | TEXT NULL FK | TBD | `manufacturer_id` | TEXT NULL | idx | duplicated from products if different |
| `product_group_id` | TEXT NULL FK | TBD | `product_group_id` | TEXT NULL | idx | join groups |
| `description` | TEXT NULL | TBD | `description` | TEXT NULL | FTS | never fabricated |
| `ean` | TEXT NULL | TBD | `ean` | TEXT NULL | idx | never fabricated |
| `metadata_state` | TEXT NOT NULL CHECK | TBD | `metadata_state` | TEXT NOT NULL DEFAULT 'MISSING' | idx | fail-closed display |
| `metadata_source` | TEXT NOT NULL | TBD | `metadata_source` | TEXT NULL | — | sanitized label only |
| `parser_name` | TEXT NULL | TBD | `parser_name` | TEXT NULL | — | provenance display |
| `parser_version` | TEXT NULL | TBD | `parser_version` | TEXT NULL | — | provenance display |
| `parsed_at` | TEXT NULL | TBD | `parsed_at` | TEXT NULL | — | copied |
| `raw_metadata_json` | TEXT NULL | **never** raw | — | — | — | may contain internal data |
| `updated_at` | TEXT NOT NULL | TBD | `updated_at_utc` | TEXT NOT NULL DEFAULT '' | idx | copied |

### 3.11 `validation_evidence`

| D1 field | D1 type/null | API DTO (TBD) | Windows column | Windows type/null | Key/index | Transformation |
|---|---|---|---|---|---|---|
| `evidence_id` | TEXT PK | TBD | `evidence_id` | TEXT NOT NULL PK | PK | opaque |
| `version_id` | TEXT NOT NULL | TBD | `version_id` | TEXT NOT NULL | idx | join |
| `sha256` | TEXT NOT NULL CHECK 64 | TBD | `sha256` | TEXT NOT NULL CHECK 64 | idx | must equal version sha |
| `validation_level` | TEXT NOT NULL CHECK 4 | TBD | `validation_level` | TEXT NOT NULL DEFAULT 'UNKNOWN' | idx | 4 levels + UNKNOWN |
| `result` | TEXT NOT NULL CHECK | TBD | `validation_result` | TEXT NULL | idx | PASS/FAIL/INCONCLUSIVE |
| `evidence_type` | TEXT NOT NULL | TBD | `validation_evidence_type` | TEXT NULL | — | copied |
| `tool_name` | TEXT NULL | TBD | `validation_tool` | TEXT NULL | — | copied |
| `tool_version` | TEXT NULL | TBD | `validation_tool_version` | TEXT NULL | — | copied |
| `evidence_uri` | TEXT NULL | **never** raw | — | — | — | internal path/URL |
| `operator_or_system` | TEXT NULL | **never** | — | — | — | private identity |
| `details_json` | TEXT NULL | **never** raw | — | — | — | private |
| `validated_at` | TEXT NOT NULL | TBD | `validated_at` | TEXT NOT NULL | idx | copied; latest per version |

### 3.12 `source_locations`

| D1 field | D1 type/null | API DTO (TBD) | Windows column | Windows type/null | Key/index | Transformation |
|---|---|---|---|---|---|---|
| all fields (`source_chat_ref`, `source_message_ref`, `source_file_ref`, `availability_state`, …) | TEXT/NULL | **never** | — | — | — | private operator-only. Contract §14. Windows requests `version_id`, not chat/message IDs. |

### 3.13 `catalog_quarantine`

| D1 field | D1 type/null | API DTO (TBD) | Windows column | Windows type/null | Key/index | Transformation |
|---|---|---|---|---|---|---|
| `quarantine_id` | TEXT PK | not exposed | — | — | — | internal |
| `entity_type`, `entity_id` | TEXT NOT NULL | not exposed | — | — | — | internal |
| `reason_code` | TEXT NOT NULL | TBD generic state | `availability_reason` | TEXT NULL | idx | only a generic reason if Backend exposes one |
| `reason_detail`, `evidence_ref` | TEXT NULL | **never** | — | — | — | private |
| `created_at`, `resolved_at` | TEXT NOT NULL/NULL | not exposed | — | — | — | internal |

### 3.14 `catalog_sync_events`

| D1 field | D1 type/null | API DTO (TBD) | Windows column | Windows type/null | Key/index | Transformation |
|---|---|---|---|---|---|---|
| `seq` | INTEGER PK AUTOINCREMENT | **not exposed** (cursor opaque) | `cursor_seq` (local audit only) | INTEGER NULL | idx | never interpreted as version |
| `event_id` | TEXT NOT NULL UNIQUE | TBD | `event_id` | TEXT NOT NULL | UNIQUE | idempotency |
| `entity_type` | TEXT NOT NULL | TBD | `entity_type` | TEXT NOT NULL | idx | dispatch |
| `entity_id` | TEXT NOT NULL | TBD | `entity_id` | TEXT NOT NULL | idx | dispatch |
| `entity_revision` | INTEGER NOT NULL | TBD | `entity_revision` | INTEGER NOT NULL DEFAULT 0 | idx | ignore stale revisions |
| `operation` | TEXT NOT NULL CHECK UPSERT/WITHDRAW | TBD | `operation` | TEXT NOT NULL CHECK | idx | WITHDRAW = soft withdraw |
| `created_at` | TEXT NOT NULL | TBD | `event_created_at` | TEXT NOT NULL | idx | copied |

### 3.15 `catalog_snapshots` / `catalog_snapshot_shards`

| D1 field | D1 type/null | API DTO (TBD) | Windows column/usage | Windows type/null | Transformation |
|---|---|---|---|---|---|
| `snapshot_id` | TEXT PK | TBD | `snapshot_id` | TEXT NOT NULL | opaque |
| `schema_version` | TEXT NOT NULL | TBD | `manifest_schema_version` | TEXT NOT NULL | compatibility gate |
| `generated_at` | TEXT NOT NULL | TBD | `generated_at_utc` | TEXT NOT NULL | display/staleness |
| `total_rows` | INTEGER NOT NULL CHECK >=0 | TBD | `record_count` | INTEGER NOT NULL | verify vs applied rows |
| `total_bytes` | INTEGER NOT NULL CHECK >=0 | TBD | `total_bytes` | INTEGER NOT NULL | disk budget |
| `manifest_sha256` | TEXT NOT NULL CHECK 64 | TBD | `manifest_sha256` | TEXT NOT NULL | verify manifest |
| `snapshot_state` | TEXT NOT NULL CHECK | TBD | `snapshot_state` | TEXT NOT NULL | accept READY only |
| `catalog_snapshot_shards.snapshot_id` | TEXT FK | TBD | `shard_snapshot_id` | TEXT NOT NULL | join |
| `shard_number` | INTEGER NOT NULL CHECK >=0 | TBD | `shard_number` | INTEGER NOT NULL | order |
| `object_key` | TEXT NOT NULL | **never** | — | — | private; client gets authorized payload URL only |
| `sha256` | TEXT NOT NULL CHECK 64 | TBD | `shard_sha256` | TEXT NOT NULL | verify shard |
| `size_bytes` | INTEGER NOT NULL CHECK >=0 | TBD | `shard_size` | INTEGER NOT NULL | verify shard |
| `row_count` | INTEGER NOT NULL CHECK >=0 | TBD | `shard_rows` | INTEGER NOT NULL | verify shard |

## 4. Field provenance and nullability

| Source | Provenance rule | Nullability rule |
|---|---|---|
| `products`, `manufacturers`, `product_groups` | authoritative descriptive metadata | NULL preserved; never replaced by filename/part guesses |
| `artifact_metadata` | parser-derived, may be MISSING/LEGACY_ONLY/PARSE_FAILED | NULL + `metadata_state`; empty string is not "missing" |
| `artifact_versions`, `blob_objects` | technical identity and availability | `sha256` and `size_bytes` required; blob state may be ABSENT |
| `publication_evidence`, `catalog_publications` | **provenance only** | never feeds `validation_level` |
| `validation_evidence` | technical validation, hash-bound to `(version_id, sha256)` | level required; result/tool fields may be NULL except the EPLAN_APPROVED CHECK |
| `source_locations`, `catalog_quarantine`, `details_json`, `raw_metadata_json` | private operator data | never synced to client |
| client-only | derived projections | `is_searchable_projection`/`is_downloadable_projection` default 0; never authoritative |

## 5. Proposed JSON shapes (illustrative; all unapproved fields TBD)

These are logical shapes for review. They are **not** a final API contract and must be replaced by Data Contract v1.1 definitions.

### 5.1 Snapshot manifest (proposed)

```json
{
  "catalog_schema_version": "TBD",
  "contract_version": "TBD",
  "snapshot_id": "TBD-opaque",
  "generation": "TBD-opaque",
  "generated_at_utc": "2026-12-12T00:00:00Z",
  "record_count": 0,
  "total_bytes": 0,
  "previous_snapshot_id": null,
  "min_client_version": "TBD",
  "sync_seq_at_snapshot": "TBD-opaque",
  "manifest_sha256": "<64-hex>",
  "shards": [
    {
      "shard_number": 0,
      "payload_ref": "TBD-authorized-reference",
      "sha256": "<64-hex>",
      "size_bytes": 0,
      "row_count": 0,
      "encoding": "TBD",
      "compression": "TBD"
    }
  ]
}
```

`payload_ref` must never be an R2 `object_key`; it is an authorized reference resolved by Workers. `previous_snapshot_id` and `sync_seq_at_snapshot` are **new requirements** from this review (D1 currently lacks them).

### 5.2 Delta event (proposed)

```json
{
  "event_id": "TBD-opaque",
  "entity_type": "TBD (version|product|artifact|blob|validation|publication|metadata)",
  "entity_id": "TBD-opaque",
  "entity_revision": 0,
  "operation": "UPSERT",
  "withdraw_reason": null,
  "payload": { "TBD": "entity fields, per v1.1" },
  "created_at_utc": "2026-12-12T00:00:00Z",
  "next_cursor": "TBD-opaque"
}
```

Rules: `WITHDRAW` is explicit and never a silent delete; the client ignores `entity_revision` lower than the locally applied revision; replay of the same `event_id` is a no-op.

### 5.3 Download request / response (proposed)

Request:

```json
{
  "version_id": "TBD-opaque",
  "intent": "SAVE_ONLY",
  "client_version": "0.8.0.8",
  "license_context": "TBD"
}
```

Response:

```json
{
  "authorization_id": "TBD",
  "expires_at_utc": "2026-12-12T00:05:00Z",
  "download_url": "https://TBD-signed-url",
  "expected_sha256": "<64-hex>",
  "expected_size_bytes": 0,
  "required_headers": {},
  "confirm_required": true
}
```

`download_url` is a bearer credential: keep it in memory, never log it, never store it in download history or SQLite. The request is by `version_id`, never by object key or Telegram message reference.

## 6. Exact list of required Windows design changes

1. Replace `edz_catalog.sha256 UNIQUE` as the record identity with `catalog_record_id = version_id + ':' + product_id`; keep `sha256` non-unique and indexed. Blob/file identity stays `sha256` in `local_file_cache` only.
2. Add opaque columns `version_id`, `product_id`, `artifact_id`, `publication_id`, `blob_id`; never reuse Telegram `part_key` as a publication ID.
3. Add `event_id UNIQUE` and `entity_revision` bookkeeping to delta apply; idempotent by event, ignore stale revision.
4. Change tombstones from hard delete to explicit soft withdrawal (`availability_state='WITHDRAWN'`, `is_current=0`, reason retained).
5. Redesign validation to a 5-value level enum plus result/tool/tool_version/validated_at/evidence_type, with a local `artifact_validation` table keyed by `evidence_id`; never store `evidence_uri`, `operator_or_system`, `details_json`.
6. Separate publication provenance (`provenance_kind`, `provenance_state`, `publication_state`) from validation; no ACK-derived validation.
7. Make `description`, `ean`, `brand`, `product_group` nullable and add `metadata_state`; never fabricate.
8. Support N products per artifact (`artifact_product_links`); define relation-type priority (TBD).
9. Compute the searchable/downloadable projection as a fail-closed conjunction of artifact, version and blob states; keep it advisory and always re-authorize by `version_id`.
10. Download by `version_id`; keep the signed URL in memory, apply host allow-list and redirect policy, redact URL/token from all logs and history.
11. Extend the manifest with `previous_snapshot_id`, `min_client_version`, `contract_version`, shard `encoding`/`compression` and `sync_seq_at_snapshot`; accept only READY snapshots.
12. Prove the no-open-handle atomic DB swap and crash recovery on Windows (kill during delta, during snapshot staging, during swap); retain two backups.
13. Mirror `product_groups` locally for hierarchy display; keep `product_group_id` opaque on catalog rows.
14. Keep a local `sync_delta` / `sync_attempt` / `sync_dead_letter` audit and quarantine path; payload hash/size/row-count verified before any DB mutation.

## 7. Unresolved Backend dependencies

| # | Dependency | Blocking |
|---|---|---|
| B1 | Full `OUMIJIA_EDZ_Library_v2_Data_Contract_v1.1.md` and exact Section 15 owner decisions (10) | **BLOCKED** — file absent from all repo refs |
| B2 | `catalog_version` type, monotonicity, generation reset semantics | DTO/enums |
| B3 | Payload hash scope (transport / uncompressed / canonical) and shard format/compression/encoding | snapshot verify |
| B4 | Frozen API DTO names/types and error envelope | all adapters |
| B5 | Effective `is_searchable`/`is_downloadable` precedence (artifact vs version) | projection |
| B6 | `relation_type`/`confidence` display and default-part policy | multi-product UI |
| B7 | Which metadata fields are client-visible; parser provenance sanitization | mapping |
| B8 | Which validation evidence fields may be exposed to clients | validation UI/privacy |
| B9 | Cursor lifetime/expiry and the exact `reset_required` signal | resume |
| B10 | Signed URL response shape, TTL, host allow-list, redirect policy | R2 transfer |
| B11 | Download confirmation idempotency and quota accounting | history/outbox |
| B12 | `availability` enum mapping (`AVAILABLE` / `PENDING_CACHE` / `UNAVAILABLE`) | UI state |
| B13 | Default/latest version selection and filename-conflict policy (Section 15 items 4–5) | UI default |
| B14 | Download completion charging policy (client SHA assertion vs server-verifiable) (Section 15 item 7) | quota |
| B15 | Minimum client version / schema-version negotiation | manifest |
| B16 | Whether the gateway pre-filters the 3M catalog to a publishable subset | disk budget |
| B17 | R2 cache budget unit (GB vs GiB) | cache quota |

## 8. Explicit statements required by the task

- `upload_proofs` (and `LEGACY_UPLOAD_PROOF` / `ACK_V24` evidence) proves upload/hash/size provenance only. It does **not** prove EPLAN import success.
- `ACK_V24` and `LEGACY_UPLOAD_PROOF` are publication provenance only. `STRUCTURAL_ONLY` and `EPLAN_APPROVED` are never derived from ACK.
- With the current source model, `SOURCE_ORIGINAL` can only be assigned from `generated=0` plus hash-bound validation evidence; `STRUCTURAL_ONLY` requires explicit structural evidence bound to the exact SHA-256; `EPLAN_APPROVED` requires the full EPLAN evidence CHECK set. A non-null free-text `output_validation.approval` must not be equated with `EPLAN_APPROVED`.
- Local `is_searchable` / `is_downloadable` flags are projections only and never replace server authorization.
- Missing Backend data (description, EAN, manufacturer, product group, parser provenance) is represented as NULL/missing with a state; never fabricated.
- No production database, EPLAN customer project, Telegram session, secret or license data was read. No Cloudflare/D1/R2 resource was accessed or changed.

## 9. Reproducibility

- Backend baseline read with:
  `git -C edz-api show FETCH_HEAD:<path>` after
  `git -C edz-api fetch origin coord/phase-1-5-d1-r2-v0.2`
  (baseline HEAD `36ddc980794fb837998c4c0378d3b713294e77d5`).
- Tool source HEAD: `git -C edzlib089 rev-parse HEAD` → `18af5be25e0724ddab45f3cdb48e9d80ee4e179f`.
- Artifact hashes: `Get-FileHash <file> -Algorithm SHA256` on the paths in §0.
- Local prototype validation: `tools\python312\python.exe artifacts\v2-phase1\validate_schema.py` → 13/13 PASS on SQLite 3.45.3 (log hash in §0).

## 10. Tóm tắt tiếng Việt

Đánh giá tương thích Windows Tool × D1/R2 v0.2: **2 PASS, 9 GAP, 1 BLOCKED**. Hai điểm đã đạt: provenance xuất bản tách khỏi validation (không suy `STRUCTURAL_ONLY`/`EPLAN_APPROVED` từ ACK) và dual FTS5 tiếp tục là việc của Windows. Các khoảng trống chính: Windows đang dùng `sha256 UNIQUE` làm identity thay vì `version_id + product_id`; chưa hỗ trợ một artifact nhiều part; validation 4 mức chưa được biểu diễn; metadata thiếu đang bị ép thành `''` thay vì NULL + `metadata_state`; tombstone đang xoá cứng thay vì withdraw có lịch sử; manifest thiếu `previous_snapshot_id`/`min_client_version`/binding cursor-snapshot; download chưa theo `version_id`; chưa chứng minh swap không mở handle và crash recovery trên Windows. Mục 12 BLOCKED vì chưa có file Data Contract v1.1 và 10 quyết định Section 15 trong repo Backend.
