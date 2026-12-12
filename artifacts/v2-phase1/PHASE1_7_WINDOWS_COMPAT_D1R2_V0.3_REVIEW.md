# PHASE 1.7 — Windows Tool × D1/R2 v0.3 Compatibility Review

**Task:** `[PHASE 1.7 REVIEW REQUEST — Windows compatibility with D1/R2 v0.3]` (Tool-Oumijia-EPLAN Issue #7, comment 7642167278)
**Agent / machine:** AGENT 01 — VMware VM `DESKTOP-SF4TGUV`, Windows 10 x64, user `oumijia`
**Date:** 2026-12-12
**Mode:** read-only documentation review plus an isolated local-SQLite prototype under `artifacts/v2-phase1/`. **No Tool source, installer or MSI was modified.**

## 0. Inputs, exact HEADs and hashes

| Input | Exact revision | SHA-256 |
|---|---|---|
| Tool source repository | HEAD `18af5be25e0724ddab45f3cdb48e9d80ee4e179f` (`origin/feature/edz-library-v1`) | — |
| Backend baseline branch `coord/phase-1-6-reconciliation` | HEAD `9cd43bf0faeea95197e2a272a166f3c051ff26e1` | — |
| `docs/proposals/d1-r2-v0.3/README.md` | v0.3 | `88c441da2223f0f88316c10f03f6deea79a83350e89869162ec0be8d6a9136a5` |
| `docs/proposals/d1-r2-v0.3/D1_TECHNICAL_DESIGN_v0.3.md` | v0.3 | `52992825999e7817144879dec64546dd410daa6da0dbeabfa67c80e55dd924dc` |
| `docs/proposals/d1-r2-v0.3/r2/R2_OBJECT_CONTRACT_v0.3.md` | v0.3 | `6571bc018d9ff446f414e7dae245a144ea4235860fe758ad04bfb2a8afb62d76` |
| `docs/proposals/d1-r2-v0.3/OWNER_DECISIONS_APPROVED.md` | D-01..D-10 approved | `fc2af50e8970ec632ee8aa765cf8f5b0b2fbce21ff3599d93677f2e8c5763338` |
| `docs/proposals/d1-r2-v0.3/OWNER_DECISIONS_PROPOSAL.md` | supporting | `bdf4c0c3ca0c0c3d5403f63ac4793fe156ca091e7c16a5d241e273a40145a91e` |
| `docs/proposals/d1-r2-v0.3/PHASE1_6_RECONCILIATION.md` | supporting | `5630f39e7a75a1e1bb5e97dd62f6c737fa2dfbb12aa62132b8ed9063a09d7a28` |
| Local prototype schema `local_catalog_schema_v2.sql` | this review | `ec38ca4145b0b9d4a08825de1907e02772969a8fff720b48bd72d80e227eae2d` |
| Local prototype harness `validate_schema_v2.py` | this review | `bbca0bbf1d1f7c2dbe69ea5c3ea564c67b7ae938352892233193ae9d16047e26` |
| Validation log `validation-v2.log` (36/36 PASS) | SQLite 3.45.3 | `b4b275a1800c66722dd930b9dbd8bbcaccdd94b71a322a62ca1f4d3795c3faa6` |
| Validation result `validation-v2-result.json` | 36/36 PASS | `32abc1b9881a94ec157e7b1644667c8c48fff9e6f824afbe0dc612c05c51c214` |

Data Contract v1.1 and the final physical D1 v0.3 SQL/API are still not frozen (v0.3 README: "No physical D1 v0.3 SQL migration has been declared final"). Wire-level DTO names are therefore marked **BLOCKED / TBD**, not invented.

## 1. Verdict definitions and summary

- **PASS** — the v0.3 requirement is compatible with the Windows client architecture, and the proposed local schema in this review demonstrates it (prototype evidence). Adoption of the proposal is still an implementation step.
- **GAP** — a mismatch exists that the proposal does not fully close, or a required Windows behaviour is missing and not yet implemented/tested.
- **BLOCKED** — depends on a Backend/API decision or artifact that is not available.

| # | Review item | Verdict | Prototype evidence |
|---|---|---|---|
| 1 | Local catalog identity (exact part_key, publication ID, version/SHA/blob) | **PASS** | T02, T03 |
| 2 | Multi-product relations, PRIMARY/RELATED preservation | **PASS** | T04 |
| 3 | D-04 current/default selection at product level | **PASS** | T05 |
| 4 | Searchable at PENDING_CACHE; download at AVAILABLE; license runtime | **PASS** | T06, T07, T08 |
| 5 | Validation badges/labels (4 levels + matrix) | **PASS** | T09, T10, T11 |
| 6 | Same filename / different SHA conflict + history | **PASS** | T12, T13 |
| 7 | Snapshot manifest, opaque cursor, watermark/delta, tombstones, expired cursor, atomic swap | **PASS** | T14–T19 |
| 8 | Direct R2 transfer (version_id, URL security, .part verify, atomic rename) | **GAP** | T21, T22 partial |
| — | Wire DTO field names/enums (cross-cutting) | **BLOCKED** | no frozen API in v0.3 |

## 2. Item-by-item review

### Item 1 — Local catalog identity: **PASS**

**v0.3 evidence** (`D1_TECHNICAL_DESIGN_v0.3.md` §1, §3.2, §3.3): five separate identities; exact `eplan_part_key` unique with binary/case-sensitive comparison; publication tuple `(destination_id, destination_message_id, exact part_key)` unique; readable form `publication:{destination}:{message}:{part-key}` percent-encoded with literal colons; `filename_key_v1 = "@edz-file:" + NFC(basename).lower()`; SHA-256 identifies a blob, not a catalog row; destination/message IDs must not leak into customer DTOs or Windows snapshots.

**Windows state / proposed local schema** (`local_catalog_schema_v2.sql`): `products.eplan_part_key` preserves exact case and is UNIQUE (binary); `part_key_norm` is an additional search-only column. `catalog_search.catalog_record_id = version_id + ':' + product_id` is UNIQUE; `sha256` is indexed but **not** unique; `local_file_cache.sha256` is the only SHA-keyed table. `publication_id` is opaque and no destination/message/source columns exist locally (T08 asserts no `destination_id`, `message_id`, `source_chat`, `source_message`, `object_key`, `telegram` columns).

**Prototype evidence**: T02a exact binary lookup returns only the exact-case product; T02b normalized lookup returns both while the canonical key is unchanged; T03 produces 4 catalog rows across 4 record IDs sharing 1 SHA, proving the catalog is not keyed by SHA.

**Sub-item BLOCKED**: the exact API DTO field names for the opaque IDs are not frozen.

### Item 2 — Multi-product artifact relations: **PASS**

**v0.3 evidence** (§3.4): retain `artifact_product_links`; exact part-key mapping is PRIMARY, other products RELATED; at most one PRIMARY per artifact; preserve every relationship; do not flatten to a single-product row.

**Windows proposal**: local `artifact_product_links(artifact_id, product_id, relation_type, confidence)` with `PRIMARY KEY(artifact_id, product_id, relation_type)` and a partial unique index `WHERE relation_type='PRIMARY'`. The search projection emits one row per link so both PRIMARY and RELATED records remain visible.

**Prototype evidence**: T04a preserves both relation types for both versions (4 rows); T04b rejects a second PRIMARY with a UNIQUE violation.

**Implementation note**: the UI must display the relation type and must not hide RELATED rows; a relation-priority policy for the default row is still an owner/Backend detail.

### Item 3 — D-04 current/default selection: **PASS**

**v0.3 evidence** (§3.5, `OWNER_DECISIONS_APPROVED.md` D-04): selection is at exact product/part-key level across all qualifying publications; `product_current_selection` with `SELECTED` or `REVIEW_REQUIRED`, policy version, timestamp and reason; latest trusted `published_at`; deterministic tie-break by canonical destination ID then destination message ID; never delete prior versions; if ordering is unsafe, require review.

**Windows proposal**: local `product_current_selection(product_id PK, version_id, publication_id, selection_state, policy_version, selected_at_utc, reason)`. The projection exposes `is_current_selected` and `selection_state`; `artifact_versions` has **no** `is_current` column (T05b). Because the tie-break uses private destination/message IDs that must not reach Windows, the client must **consume the server selection** and must never recompute it locally.

**Prototype evidence**: T05a shows P1/V1 `SELECTED` and P2/V2 `REVIEW_REQUIRED`; T05c shows a server-side selection change flips the local projection after refresh.

**Implementation note**: `EdzLibraryForm` currently has no selection indicator; it must show `REVIEW_REQUIRED` and never auto-pick.

### Item 4 — Searchable vs download-capable vs license: **PASS**

**v0.3 evidence** (§3.9, §3.10, D-07): searchable does not require an AVAILABLE R2 object and may return `PENDING_CACHE`; download-capable requires searchable eligibility plus an AVAILABLE hash-verified blob; final authorization additionally requires License Server approval and an idempotent quota reservation; the catalog view must not imply that license authorization already occurred.

**Windows proposal**: `blob_objects.availability IN ('AVAILABLE','PENDING_CACHE','UNAVAILABLE')`; separate projection columns `is_searchable` and `download_capable`; no license/quota/token columns in any local catalog table (T08); `download_history.authorization_id` is an opaque reference only.

**Prototype evidence**: T06 `PENDING_CACHE` → `(is_searchable=1, download_capable=0)`; T07 after verified AVAILABLE → `(1,1)`; T08 finds zero forbidden columns.

### Item 5 — Validation badges and labels: **PASS**

**v0.3 evidence** (§3.7, D-01, D-02, D-03, D-10): append-only SHA-bound validation; `SOURCE_ORIGINAL` visible with label "Original source file — EPLAN import not independently verified."; `STRUCTURAL_ONLY` hidden until a persisted STRUCTURAL PASS and approved label, then "Package structure checked — EPLAN import not confirmed."; `EPLAN_APPROVED` requires an EPLAN_IMPORT PASS bound to an exact version/build present in the supported-target matrix and displays that version; unverified generated output is not advertised; latest record by `validated_at` then evidence ID wins, a later FAIL supersedes an earlier PASS, all rows retained.

**Windows proposal**: append-only `artifact_validation` keyed by `evidence_id`; `v_latest_validation` per `(version_id, validation_type)`; `eplan_supported_targets`; `validation_policy` with `STRUCTURAL_ONLY` hidden by default. The UI labels are exact owner strings; only level, result, tool/version, evidence kind and timestamp are retained locally (never `evidence_uri`, operator identity or raw details).

**Prototype evidence**: T09a exact labels; T09b SOURCE_ORIGINAL visible; T09c generated output hidden; T10 later FAIL supersedes PASS with both rows retained; T11a not EPLAN_APPROVED outside the matrix; T11b EPLAN_APPROVED with the tested version inside the matrix.

### Item 6 — Same filename / different SHA conflict: **PASS**

**v0.3 evidence** (§3.8, D-05): preserve every candidate and blob association; never overwrite; quarantine/hide conflicting candidates from normal customer search/download pending review; record manual resolution; never silently merge.

**Windows proposal**: `filename_key_v1` stored on each artifact; `v_filename_conflicts` groups by filename key with more than one distinct SHA; `filename_conflict_resolution` records the manual decision; the projection hides all conflicting candidates while unresolved. Download final names already include the SHA prefix, so no local file is overwritten.

**Prototype evidence**: T12a hides all candidates on conflict; T12b unhides after a recorded resolution; T13 version count remains 3 before/after (history retained).

### Item 7 — Snapshot manifest, cursor, watermark, delta, tombstones, expired cursor, atomic swap: **PASS**

**v0.3 evidence** (`D1_TECHNICAL_DESIGN_v0.3.md` §3.11; `R2_OBJECT_CONTRACT_v0.3.md` §2.2–§2.3): manifest includes `catalog_schema_version`, `snapshot_id`, `generated_at`, `record_count`, `previous_snapshot_id`, byte size, SHA-256, `minimum_client_version`, `data_watermark_seq`; delta manifest binds base snapshot ID, from/to watermarks, schema/min client version, event count, byte size, SHA-256 and explicit UPSERT/TOMBSTONE semantics; public cursors are opaque authenticated tokens bound to snapshot ID + watermark + schema version; never expose raw D1 sequence values; Windows applies deltas transactionally, rejects a mismatched base, atomically swaps a validated snapshot, and keeps the old catalog on interruption.

**Windows proposal**: `catalog_state` stores the manifest fields; `sync_cursor` stores the opaque cursor plus base snapshot and from/to watermarks; `sync_delta` has a BEFORE INSERT trigger rejecting a base snapshot that differs from the cursor; `sync_event_applied(event_id PK, entity_revision)` gives idempotent replay; `catalog_withdrawals` implements TOMBSTONE as a soft withdrawal with reason; expired-cursor rule falls back to a full snapshot.

**Prototype evidence**: T14 manifest and opaque text watermark/cursor; T15 mismatched delta base rejected; T16 replay rejected by event ID with one row retained; T17 tombstone keeps the row, marks it UNAVAILABLE/not searchable/not download-capable; T18 expired-cursor rule True for an old watermark, False otherwise; T19 `os.replace` is denied while a SQLite handle is open and succeeds after close (Windows file locking, `Access is denied`).

**Remaining runtime gate (not a GAP in the semantics)**: process-kill crash recovery during delta apply, snapshot staging and swap must still be tested against the real Windows/.NET provider.

### Item 8 — Direct R2 transfer: **GAP**

**v0.3 evidence** (`R2_OBJECT_CONTRACT_v0.3.md` §5, §9, D-07): Windows requests a catalog `version_id`, never a SHA or arbitrary key; the Worker checks the projection, reserves quota server-to-server, and only then mints a short-lived presigned GET URL (2–5 min); Windows downloads to a `.part` file, verifies byte count and SHA-256, atomically renames and sends a completion assertion; the URL is a bearer secret that must never be stored in D1, snapshots, history, telemetry, crash dumps or logs; redact query strings; HTTPS only; enforce an expected R2 host/allow-list and never forward the signed URL across an arbitrary cross-origin redirect; obtain a fresh URL per retry under the same reservation.

**Windows state**: the current client requests by artifact/SHA (`EdzLibraryApiClient.CreateDownloadAsync(sha256)`), and the product has no host allow-list, redirect policy or URL-redaction code yet. The prototype validates only two client-side mechanics: T21 `.part` size/SHA verification with atomic rename (mismatch keeps `.part`, creates no final file) and T22 the redaction helper (query string removed).

**Why GAP**: the request key must change to `version_id`; URL host/redirect enforcement and guaranteed redaction must be implemented and tested; the authorization DTO is not frozen. These are concrete Windows changes, not blocked design choices for the `.part` mechanics.

## 3. Owner decisions D-01..D-10 → Windows impact

| Decision | Windows artifact | Prototype | Status |
|---|---|---|---|
| D-01 SOURCE_ORIGINAL visible + exact label | `validation_policy`, badge text | T09a, T09b | PASS |
| D-02 STRUCTURAL_ONLY hidden until evidence/label | policy default 0 | T09c | PASS |
| D-03 EPLAN supported-version matrix | `eplan_supported_targets`, tested version shown | T11a, T11b | PASS |
| D-04 product-level current selection | `product_current_selection`, no per-version truth | T05a–c | PASS |
| D-05 filename conflict preservation | `v_filename_conflicts`, resolution table | T12a, T12b, T13 | PASS |
| D-06 full snapshot + deltas bound to watermark | `sync_cursor`, `sync_delta`, `sync_attempt` | T14–T18 | PASS |
| D-07 quota at runtime only | no license/quota columns; opaque authorization ID | T08 | PASS |
| D-08 evidence branches agree; no winner-takes-all | `v_artifact_proof` conservative conjunction | T24, T25 | PASS |
| D-09 operator-only UNPROVEN_ARCHIVED | `catalog_publications.publication_state` excluded from projection, history kept | T26 | PASS |
| D-10 structured append-only validation writers | `artifact_validation` append-only + latest view | T10 | PASS |

## 4. Proposed local schema changes (relative to Phase 1.5 prototype)

The complete validated DDL is `local_catalog_schema_v2.sql` (hash in §0). Key changes:

1. Replace the SHA-keyed `catalog_items` with a projection keyed by `catalog_record_id = version_id + ':' + product_id`; `sha256` non-unique; `local_file_cache` remains the only SHA-unique table.
2. Add `products(eplan_part_key UNIQUE binary, part_key_norm, mpn, …)`, `manufacturers`, `product_groups`.
3. Add `artifact_product_links` with one-PRIMARY partial unique index.
4. Add `product_current_selection` and consume the server selection.
5. Add append-only `artifact_validation`, `v_latest_validation`, `eplan_supported_targets`, `validation_policy`.
6. Separate `publication_provenance` (never validation) and `catalog_publications` (never `part_key` as history key).
7. Add `filename_conflict_resolution` and `v_filename_conflicts`.
8. Add `catalog_withdrawals` for explicit TOMBSTONE semantics.
9. Add `sync_cursor` (opaque cursor + base snapshot + watermarks), `sync_delta` (base-binding trigger), `sync_event_applied` (event/revision idempotency), `sync_attempt`, `sync_dead_letter`.
10. `download_history` stores no URL, no token, no signed URL; only an opaque `authorization_id`.
11. Materialized `catalog_search` + dual FTS5 (`unicode61 remove_diacritics 2`, `trigram case_sensitive 0`) over the projection, with external-content triggers.
12. Availability enum includes `PENDING_CACHE`; `download_capable` requires verified AVAILABLE blob; license/quota never stored locally.

## 5. Proposed DTO changes

Client-owned logical DTOs only; **wire names, JSON keys and enum strings are TBD (BLOCKED)**:

```csharp
public sealed class CatalogRecordDto {
    public string CatalogRecordId { get; set; }   // opaque: version + product
    public string VersionId { get; set; }
    public string ProductId { get; set; }
    public string ArtifactId { get; set; }
    public string PublicationId { get; set; }     // opaque; never destination/message tuple
    public string PartKey { get; set; }           // exact, preserved
    public string PartKeyNorm { get; set; }       // search only
    public string FileName { get; set; }
    public string FilenameKeyV1 { get; set; }
    public string ManufacturerName { get; set; }
    public string ProductGroupName { get; set; }
    public string Description { get; set; }       // null when missing
    public string Ean { get; set; }               // null when missing
    public string MetadataState { get; set; }
    public string ValidationLevel { get; set; }   // UNKNOWN|SOURCE_ORIGINAL|GENERATED_UNVERIFIED|STRUCTURAL_ONLY|EPLAN_APPROVED
    public string ValidationResult { get; set; }
    public string EplanVersionBuild { get; set; }
    public string Availability { get; set; }      // AVAILABLE|PENDING_CACHE|UNAVAILABLE
    public string PublicationProvenanceState { get; set; } // provenance only
    public bool IsCurrentSelected { get; set; }
    public string SelectionState { get; set; }    // SELECTED|REVIEW_REQUIRED
    public string Sha256 { get; set; }
    public long SizeBytes { get; set; }
    public string UpdatedAtUtc { get; set; }
}
// SnapshotManifestDto, DeltaEventDto, DownloadRequestDto(version_id only),
// DownloadAuthorizationDto(download_url kept in memory only), LicenseDecisionDto
// are specified as fields in the Phase 1.7 review; all wire bindings are TBD.
```

## 6. BLOCKED / unresolved Backend dependencies

| # | Dependency | Status |
|---|---|---|
| 1 | Final API DTO field names, JSON keys and enum strings | BLOCKED — v0.3 has no frozen API |
| 2 | Final physical D1 v0.3 SQL/migration | BLOCKED — not declared final |
| 3 | Presigned URL response shape, TTL, host allow-list, redirect policy | BLOCKED |
| 4 | License/quota request/response DTO and idempotency key semantics | BLOCKED |
| 5 | Snapshot shard encoding/compression identifiers and payload hash scope | BLOCKED |
| 6 | Delta payload format (JSONL fields), cursor lifetime and reset signal | BLOCKED |
| 7 | Minimum client version negotiation scheme | BLOCKED |
| 8 | Whether the readable publication tuple is ever exposed (it must not be) | BLOCKED / privacy requirement |
| 9 | Product-group hierarchy DTO and metadata parser provenance exposure | BLOCKED |
| 10 | Download completion confirm semantics and quota commit policy | BLOCKED |

## 7. Explicit statements

- Catalog rows are **not** keyed by SHA-256. `version_id + product_id` is the local record identity; SHA-256 is blob content identity only.
- Exact EPLAN `part_key` is preserved; normalization is an additional search behaviour, never a rewrite of the canonical key.
- `ACK_V24` and `LEGACY_UPLOAD_PROOF` (and `SOURCE_INVENTORY`) are publication provenance only. `STRUCTURAL_ONLY` and `EPLAN_APPROVED` are never derived from ACK/receipts/upload proofs.
- Local `is_searchable` / `download_capable` flags are projections; they never replace server authorization, and license/quota remain runtime.
- A record may be searchable while its blob is `PENDING_CACHE`; it is download-capable only when the R2 object is AVAILABLE and hash/size verified.
- Missing metadata (description, EAN, manufacturer, product group, parser provenance) is stored as NULL with a state; never fabricated.
- Private Telegram IDs, source paths, tokens, license data and signed URLs never enter the Windows catalog, history or logs.
- No production database, EPLAN customer project, Telegram session, secret or license data was read; no Cloudflare/D1/R2 resource was accessed or changed; no Tool source, installer or MSI was modified.

## 8. Reproducibility

```powershell
# Backend baseline
git -C edz-api fetch origin coord/phase-1-6-reconciliation
git -C edz-api rev-parse origin/coord/phase-1-6-reconciliation   # 9cd43bf0faeea95197e2a272a166f3c051ff26e1
git -C edz-api show FETCH_HEAD:docs/proposals/d1-r2-v0.3/OWNER_DECISIONS_APPROVED.md

# Tool source (unchanged)
git -C edzlib089 rev-parse HEAD                                   # 18af5be25e0724ddab45f3cdb48e9d80ee4e179f

# Prototype validation (synthetic only, no network)
tools\python312\python.exe artifacts\v2-phase1\validate_schema_v2.py
# -> TOTAL=36 PASS=36 FAIL=0 sqlite=3.45.3

# Input hashes
Get-FileHash <file> -Algorithm SHA256
```

## 9. Tóm tắt tiếng Việt

Review Phase 1.7 đối chiếu Windows Tool/local SQLite với D1/R2 v0.3 (10 quyết định D-01..D-10 đã được chủ sở hữu duyệt). Kết quả prototype: **36/36 PASS** trên SQLite 3.45.3. Bảy nhóm tương thích và đã được kiểm chứng bằng prototype: identity tách biệt (`version_id + product_id`, SHA không phải catalog key, `part_key` chính xác), quan hệ nhiều product với PRIMARY/RELATED, chọn current/default theo product do server cung cấp, tách searchable (`PENDING_CACHE`) khỏi download-capable (`AVAILABLE`) và license chỉ runtime, nhãn validation 4 mức + matrix, xung đột filename giữ lịch sử, và snapshot/cursor opaque/watermark/tombstone/expired-cursor/atomic swap. Còn **một GAP**: luồng tải trực tiếp R2 phải đổi sang `version_id`, bổ sung host allow-list/redirect policy/redaction (phần `.part` verify + atomic rename đã PASS). Các tên DTO/JSON/enum cuối cùng vẫn **BLOCKED** vì v0.3 chưa chốt API và physical D1 SQL.
