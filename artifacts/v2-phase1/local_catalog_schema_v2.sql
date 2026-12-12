-- OUMIJIA EDZ Library v2 — WINDOWS LOCAL SQLite, review prototype for Phase 1.7.
-- Client-local only. NOT a D1 schema. D1/R2 v0.3 is owned by the Backend agent.
-- No API endpoint, response shape or final DTO is defined here.
-- Every column that mirrors a D1 concept is marked in the Phase 1.7 review.

PRAGMA journal_mode = WAL;
PRAGMA synchronous = NORMAL;
PRAGMA temp_store = MEMORY;
PRAGMA cache_size = -65536;
PRAGMA busy_timeout = 5000;
PRAGMA foreign_keys = ON;

-- ---------------------------------------------------------------------------
-- Schema / sync control
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS schema_meta (key TEXT PRIMARY KEY, val TEXT NOT NULL);
INSERT OR IGNORE INTO schema_meta VALUES ('schema_version', '2');

CREATE TABLE IF NOT EXISTS catalog_state (
    id                    INTEGER PRIMARY KEY CHECK (id = 1),
    catalog_schema_version TEXT NOT NULL DEFAULT '',
    contract_version      TEXT NOT NULL DEFAULT '',
    snapshot_id           TEXT NOT NULL DEFAULT '',
    previous_snapshot_id  TEXT,
    data_watermark        TEXT NOT NULL DEFAULT '',   -- OPAQUE; never a raw D1 seq
    min_client_version    TEXT NOT NULL DEFAULT '',
    manifest_sha256       TEXT NOT NULL DEFAULT '',
    record_count          INTEGER NOT NULL DEFAULT 0,
    is_stale              INTEGER NOT NULL DEFAULT 1,
    last_success_utc      TEXT,
    last_attempt_utc      TEXT
);
INSERT OR IGNORE INTO catalog_state (id) VALUES (1);

CREATE TABLE IF NOT EXISTS catalog_meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);

-- ---------------------------------------------------------------------------
-- Reference data
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS manufacturers (
    manufacturer_id TEXT PRIMARY KEY,
    canonical_name  TEXT NOT NULL,
    normalized_name TEXT
);

CREATE TABLE IF NOT EXISTS product_groups (
    product_group_id TEXT PRIMARY KEY,
    parent_group_id  TEXT,
    group_code       TEXT,
    canonical_name   TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS products (
    product_id        TEXT PRIMARY KEY,
    eplan_part_key    TEXT NOT NULL,               -- EXACT, case/punctuation preserved
    part_key_norm     TEXT,                        -- additional search only
    manufacturer_id   TEXT,
    mpn               TEXT,                        -- manufacturer MPN, separate identity
    product_group_id  TEXT,
    canonical_name    TEXT,
    description       TEXT,                        -- NULL when missing; never fabricated
    ean               TEXT,
    identity_status   TEXT NOT NULL DEFAULT 'UNRESOLVED'
);
-- Exact part key is the canonical product identity; binary comparison.
CREATE UNIQUE INDEX IF NOT EXISTS ux_products_part_key ON products(eplan_part_key);
CREATE INDEX IF NOT EXISTS idx_products_part_key_norm ON products(part_key_norm);

-- ---------------------------------------------------------------------------
-- Catalog artifact / publication identity
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS catalog_artifacts (
    artifact_id         TEXT PRIMARY KEY,
    publication_id      TEXT,                      -- opaque server ID; readable tuple never stored locally
    filename_original   TEXT NOT NULL,
    filename_key_v1     TEXT NOT NULL,              -- frozen: "@edz-file:" + NFC(basename).lower()
    lifecycle_state     TEXT NOT NULL DEFAULT 'ACTIVE'
        CHECK (lifecycle_state IN ('ACTIVE','QUARANTINED','WITHDRAWN','SUPERSEDED')),
    created_at          TEXT NOT NULL DEFAULT '',
    updated_at          TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IF NOT EXISTS idx_artifacts_filename_key ON catalog_artifacts(filename_key_v1);
CREATE INDEX IF NOT EXISTS idx_artifacts_publication ON catalog_artifacts(publication_id);

CREATE TABLE IF NOT EXISTS catalog_publications (
    publication_id       TEXT PRIMARY KEY,
    artifact_id          TEXT NOT NULL,
    publication_state    TEXT NOT NULL
        CHECK (publication_state IN ('RECORDED','RECONCILE_REQUIRED','WITHDRAWN','UNPROVEN_ARCHIVED')),
    published_at         TEXT,
    published_at_source  TEXT,
    archive_reason       TEXT,
    archived_by          TEXT,
    archived_at          TEXT,
    created_at           TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IF NOT EXISTS idx_publications_artifact ON catalog_publications(artifact_id, published_at);

CREATE TABLE IF NOT EXISTS artifact_product_links (
    artifact_id   TEXT NOT NULL,
    product_id    TEXT NOT NULL,
    relation_type TEXT NOT NULL CHECK (relation_type IN ('PRIMARY','RELATED')),
    confidence    REAL CHECK (confidence IS NULL OR (confidence >= 0 AND confidence <= 1)),
    PRIMARY KEY (artifact_id, product_id, relation_type)
);
-- At most one PRIMARY per artifact; RELATED rows are all preserved.
CREATE UNIQUE INDEX IF NOT EXISTS ux_artifact_one_primary
    ON artifact_product_links(artifact_id) WHERE relation_type = 'PRIMARY';
CREATE INDEX IF NOT EXISTS idx_links_product ON artifact_product_links(product_id);

CREATE TABLE IF NOT EXISTS blob_objects (
    blob_id            TEXT PRIMARY KEY,
    sha256             TEXT NOT NULL UNIQUE CHECK (length(sha256) = 64),
    size_bytes         INTEGER NOT NULL CHECK (size_bytes > 0),
    object_state       TEXT NOT NULL DEFAULT 'ABSENT'
        CHECK (object_state IN ('ABSENT','UPLOAD_PENDING','UPLOADING','VERIFYING','AVAILABLE','VERIFY_FAILED','DELETE_PENDING')),
    availability       TEXT NOT NULL DEFAULT 'UNAVAILABLE'
        CHECK (availability IN ('AVAILABLE','PENDING_CACHE','UNAVAILABLE')),
    verified_sha256    TEXT,
    verified_size_bytes INTEGER,
    verified_at        TEXT,
    last_access_at     TEXT,
    access_count       INTEGER NOT NULL DEFAULT 0,
    UNIQUE (blob_id, sha256)
);
CREATE INDEX IF NOT EXISTS idx_blob_state ON blob_objects(object_state, availability);

CREATE TABLE IF NOT EXISTS artifact_versions (
    version_id      TEXT PRIMARY KEY,
    artifact_id     TEXT NOT NULL,
    blob_id         TEXT NOT NULL,
    sha256          TEXT NOT NULL CHECK (length(sha256) = 64),
    version_label   TEXT,
    version_state   TEXT NOT NULL DEFAULT 'ACTIVE'
        CHECK (version_state IN ('ACTIVE','SUPERSEDED','WITHDRAWN','QUARANTINED')),
    origin_classification TEXT NOT NULL DEFAULT 'UNKNOWN'
        CHECK (origin_classification IN ('SOURCE_ORIGINAL','GENERATED','UNKNOWN')),
    created_at      TEXT NOT NULL DEFAULT '',
    UNIQUE (version_id, sha256),
    FOREIGN KEY (blob_id, sha256) REFERENCES blob_objects(blob_id, sha256)
);
CREATE INDEX IF NOT EXISTS idx_versions_artifact ON artifact_versions(artifact_id);
CREATE INDEX IF NOT EXISTS idx_versions_sha ON artifact_versions(sha256);
CREATE INDEX IF NOT EXISTS idx_versions_state ON artifact_versions(version_state);

-- D-04: selection is at product level, never a per-publication is_current truth.
CREATE TABLE IF NOT EXISTS product_current_selection (
    product_id      TEXT PRIMARY KEY,
    version_id      TEXT,
    publication_id  TEXT,
    selection_state TEXT NOT NULL CHECK (selection_state IN ('SELECTED','REVIEW_REQUIRED')),
    policy_version  TEXT NOT NULL,
    selected_at_utc TEXT NOT NULL,
    reason          TEXT
);

-- ---------------------------------------------------------------------------
-- Evidence
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS publication_provenance (
    provenance_id      TEXT PRIMARY KEY,
    artifact_id        TEXT NOT NULL,
    evidence_kind      TEXT NOT NULL
        CHECK (evidence_kind IN ('LEGACY_UPLOAD_PROOF','ACK_V24','SOURCE_INVENTORY','MANUAL_IMPORT')),
    evidence_state     TEXT NOT NULL CHECK (evidence_state IN ('UNVERIFIED','VERIFIED','INCOMPLETE','CONFLICT')),
    verified_part_key  TEXT,
    verified_sha256    TEXT CHECK (verified_sha256 IS NULL OR length(verified_sha256) = 64),
    verified_size_bytes INTEGER CHECK (verified_size_bytes IS NULL OR verified_size_bytes > 0),
    verified_at        TEXT,
    created_at         TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IF NOT EXISTS idx_provenance_artifact ON publication_provenance(artifact_id, evidence_kind, evidence_state);

CREATE TABLE IF NOT EXISTS artifact_metadata (
    artifact_id      TEXT PRIMARY KEY,
    manufacturer_id  TEXT,
    product_group_id TEXT,
    description      TEXT,                        -- NULL when missing; never ''
    ean              TEXT,
    metadata_state   TEXT NOT NULL DEFAULT 'MISSING'
        CHECK (metadata_state IN ('MISSING','LEGACY_ONLY','AVAILABLE','PARSE_FAILED','REVIEW_REQUIRED')),
    metadata_source  TEXT NOT NULL DEFAULT 'UNKNOWN',
    parser_name      TEXT,
    parser_version   TEXT,
    parsed_at        TEXT
);

CREATE TABLE IF NOT EXISTS artifact_validation (
    evidence_id       TEXT PRIMARY KEY,
    version_id        TEXT NOT NULL,
    sha256            TEXT NOT NULL CHECK (length(sha256) = 64),
    validation_type   TEXT NOT NULL CHECK (validation_type IN ('STRUCTURAL','EPLAN_IMPORT')),
    result            TEXT NOT NULL CHECK (result IN ('PASS','FAIL','INCONCLUSIVE')),
    validator_name    TEXT,
    validator_version TEXT,
    eplan_version_build TEXT,
    environment_id    TEXT,
    evidence_kind     TEXT,
    performed_by_kind TEXT,
    validated_at      TEXT NOT NULL,
    created_at        TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IF NOT EXISTS idx_validation_version ON artifact_validation(version_id, validation_type, validated_at);

CREATE TABLE IF NOT EXISTS eplan_supported_targets (
    target_id           TEXT PRIMARY KEY,
    eplan_version_build TEXT NOT NULL UNIQUE,
    active              INTEGER NOT NULL DEFAULT 1 CHECK (active IN (0,1))
);

CREATE TABLE IF NOT EXISTS validation_policy (
    validation_level TEXT PRIMARY KEY,
    search_visible   INTEGER NOT NULL DEFAULT 0 CHECK (search_visible IN (0,1))
);
INSERT OR IGNORE INTO validation_policy VALUES
    ('SOURCE_ORIGINAL', 1),          -- D-01: visible after other gates
    ('STRUCTURAL_ONLY', 0),          -- D-02: hidden until label approved
    ('EPLAN_APPROVED', 1),           -- D-03: visible with tested version
    ('GENERATED_UNVERIFIED', 0);

CREATE TABLE IF NOT EXISTS filename_conflict_resolution (
    filename_key_v1 TEXT PRIMARY KEY,
    resolution_code TEXT NOT NULL,
    resolved_at     TEXT NOT NULL,
    resolved_by     TEXT
);

-- ---------------------------------------------------------------------------
-- Download history / file cache
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS download_history (
    id             INTEGER PRIMARY KEY AUTOINCREMENT,
    version_id     TEXT NOT NULL,
    sha256         TEXT NOT NULL,
    part_key       TEXT,
    file_name      TEXT,
    size_expected  INTEGER NOT NULL DEFAULT 0,
    size_actual    INTEGER NOT NULL DEFAULT 0,
    status         TEXT NOT NULL
        CHECK (status IN ('requested','authorized','downloading','verifying','verified','failed','cancelled','imported')),
    local_path     TEXT NOT NULL DEFAULT '',
    bytes_done     INTEGER NOT NULL DEFAULT 0,
    authorization_id TEXT NOT NULL DEFAULT '',
    error_code     TEXT NOT NULL DEFAULT '',
    requested_at_utc TEXT NOT NULL,
    completed_at_utc TEXT,
    confirm_state  TEXT NOT NULL DEFAULT 'not_required',
    import_state   TEXT NOT NULL DEFAULT 'none'
);
CREATE INDEX IF NOT EXISTS idx_history_version ON download_history(version_id, requested_at_utc DESC);

CREATE TABLE IF NOT EXISTS local_file_cache (
    sha256          TEXT PRIMARY KEY CHECK (length(sha256) = 64),
    file_path       TEXT NOT NULL,
    size_bytes      INTEGER NOT NULL CHECK (size_bytes > 0),
    verified_at_utc TEXT NOT NULL,
    last_access_utc TEXT NOT NULL,
    pinned          INTEGER NOT NULL DEFAULT 0,
    lease_until_utc TEXT
);

-- ---------------------------------------------------------------------------
-- Sync: opaque cursor bound to snapshot + watermark
-- ---------------------------------------------------------------------------
CREATE TABLE IF NOT EXISTS sync_cursor (
    stream_id       TEXT PRIMARY KEY,
    cursor_value    TEXT NOT NULL DEFAULT '',     -- opaque authenticated token
    base_snapshot_id TEXT NOT NULL DEFAULT '',
    from_watermark  TEXT NOT NULL DEFAULT '',
    to_watermark    TEXT NOT NULL DEFAULT '',
    contract_version TEXT NOT NULL DEFAULT '',
    updated_at_utc  TEXT NOT NULL DEFAULT ''
);

CREATE TABLE IF NOT EXISTS sync_delta (
    delta_id        TEXT PRIMARY KEY,
    stream_id       TEXT NOT NULL,
    batch_id        TEXT NOT NULL,
    base_snapshot_id TEXT NOT NULL,
    from_watermark  TEXT NOT NULL,
    to_watermark    TEXT NOT NULL,
    payload_sha256  TEXT NOT NULL,
    event_count     INTEGER NOT NULL,
    applied_at_utc  TEXT NOT NULL,
    status          TEXT NOT NULL CHECK (status IN ('applied','rolled_back','rejected')),
    UNIQUE (stream_id, batch_id)
);

CREATE TRIGGER IF NOT EXISTS trg_sync_delta_base
BEFORE INSERT ON sync_delta
BEGIN
    SELECT CASE
        WHEN NEW.base_snapshot_id <> (SELECT base_snapshot_id FROM sync_cursor WHERE stream_id = NEW.stream_id)
        THEN RAISE(ABORT, 'delta base snapshot mismatch')
    END;
END;

CREATE TABLE IF NOT EXISTS sync_event_applied (
    event_id        TEXT PRIMARY KEY,
    entity_type     TEXT NOT NULL,
    entity_id       TEXT NOT NULL,
    entity_revision INTEGER NOT NULL,
    applied_at_utc  TEXT NOT NULL
);

-- TOMBSTONE is an explicit soft withdrawal with a reason; history is never deleted.
CREATE TABLE IF NOT EXISTS catalog_withdrawals (
    version_id   TEXT PRIMARY KEY,
    reason_code  TEXT NOT NULL,
    withdrawn_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS sync_attempt (
    attempt_id      TEXT PRIMARY KEY,
    stream_id       TEXT NOT NULL,
    mode            TEXT NOT NULL CHECK (mode IN ('snapshot','delta')),
    phase           TEXT NOT NULL,
    last_cursor     TEXT NOT NULL DEFAULT '',
    bytes_done      INTEGER NOT NULL DEFAULT 0,
    status          TEXT NOT NULL CHECK (status IN ('running','succeeded','failed','cancelled')),
    error_code      TEXT NOT NULL DEFAULT '',
    started_at_utc  TEXT NOT NULL,
    finished_at_utc TEXT
);

CREATE TABLE IF NOT EXISTS sync_dead_letter (
    id              INTEGER PRIMARY KEY AUTOINCREMENT,
    payload_id      TEXT NOT NULL,
    reason_code     TEXT NOT NULL,
    captured_at_utc TEXT NOT NULL
);

-- ---------------------------------------------------------------------------
-- Projections
-- ---------------------------------------------------------------------------
CREATE VIEW IF NOT EXISTS v_latest_validation AS
SELECT e.* FROM artifact_validation e
WHERE e.evidence_id = (
    SELECT e2.evidence_id FROM artifact_validation e2
    WHERE e2.version_id = e.version_id AND e2.validation_type = e.validation_type
    ORDER BY e2.validated_at DESC, e2.evidence_id DESC LIMIT 1
);

-- D-08: either complete branch may qualify; any incomplete/conflicting branch blocks.
CREATE VIEW IF NOT EXISTS v_artifact_proof AS
SELECT artifact_id,
  CASE WHEN COUNT(*) FILTER (WHERE evidence_state = 'VERIFIED'
                             AND evidence_kind IN ('LEGACY_UPLOAD_PROOF','ACK_V24')) >= 1
        AND COUNT(*) FILTER (WHERE evidence_state <> 'VERIFIED') = 0
        AND COUNT(DISTINCT CASE WHEN evidence_state='VERIFIED' THEN verified_sha256 END) <= 1
        AND COUNT(DISTINCT CASE WHEN evidence_state='VERIFIED' THEN verified_size_bytes END) <= 1
        AND COUNT(DISTINCT CASE WHEN evidence_state='VERIFIED' THEN verified_part_key END) <= 1
       THEN 1 ELSE 0 END AS proof_ok,
  COUNT(*) AS evidence_rows
FROM publication_provenance
GROUP BY artifact_id;

CREATE VIEW IF NOT EXISTS v_filename_conflicts AS
SELECT a.filename_key_v1, COUNT(DISTINCT v.sha256) AS candidates
FROM catalog_artifacts a
JOIN artifact_versions v ON v.artifact_id = a.artifact_id
GROUP BY a.filename_key_v1
HAVING COUNT(DISTINCT v.sha256) > 1;

CREATE VIEW IF NOT EXISTS v_catalog_projection AS
SELECT
  v.version_id || ':' || p.product_id AS catalog_record_id,
  v.version_id, v.artifact_id, a.publication_id, p.product_id, v.blob_id, v.sha256,
  b.size_bytes,
  p.eplan_part_key AS part_key,
  p.part_key_norm,
  a.filename_original AS file_name,
  a.filename_key_v1,
  mf.canonical_name AS manufacturer_name,
  pg.canonical_name AS product_group_name,
  am.description, am.ean,
  l.relation_type,
  CASE
    WHEN v.origin_classification = 'SOURCE_ORIGINAL' THEN 'SOURCE_ORIGINAL'
    WHEN lv_e.result = 'PASS' AND et.active = 1 THEN 'EPLAN_APPROVED'
    WHEN lv_s.result = 'PASS' THEN 'STRUCTURAL_ONLY'
    ELSE 'GENERATED_UNVERIFIED'
  END AS validation_level,
  CASE WHEN lv_e.result IS NOT NULL THEN lv_e.result ELSE lv_s.result END AS validation_result,
  CASE WHEN lv_e.result = 'PASS' THEN lv_e.eplan_version_build ELSE NULL END AS eplan_version_build,
  CASE WHEN wd.version_id IS NOT NULL THEN 'UNAVAILABLE' ELSE b.availability END AS availability,
  CASE WHEN pcs.selection_state = 'SELECTED' AND pcs.version_id = v.version_id THEN 1 ELSE 0 END AS is_current_selected,
  pcs.selection_state,
  CASE WHEN fc.filename_key_v1 IS NOT NULL AND fr.resolution_code IS NULL THEN 1 ELSE 0 END AS is_conflict_hidden,
  vp.search_visible,
  CASE WHEN wd.version_id IS NOT NULL THEN 1 ELSE 0 END AS is_withdrawn,
  wd.reason_code AS withdrawn_reason,
  CASE
    WHEN a.lifecycle_state = 'ACTIVE'
     AND pr.proof_ok = 1
     AND v.version_state = 'ACTIVE'
     AND p.eplan_part_key IS NOT NULL AND p.eplan_part_key <> ''
     AND l.relation_type IN ('PRIMARY','RELATED')
     AND vp.search_visible = 1
     AND (fc.filename_key_v1 IS NULL OR fr.resolution_code IS NOT NULL)
     AND NOT EXISTS (SELECT 1 FROM catalog_publications cp
                     WHERE cp.artifact_id = a.artifact_id
                       AND cp.publication_state IN ('WITHDRAWN','UNPROVEN_ARCHIVED'))
     AND wd.version_id IS NULL
    THEN 1 ELSE 0 END AS is_searchable,
  CASE
    WHEN a.lifecycle_state = 'ACTIVE'
     AND pr.proof_ok = 1
     AND v.version_state = 'ACTIVE'
     AND p.eplan_part_key IS NOT NULL AND p.eplan_part_key <> ''
     AND l.relation_type IN ('PRIMARY','RELATED')
     AND vp.search_visible = 1
     AND (fc.filename_key_v1 IS NULL OR fr.resolution_code IS NOT NULL)
     AND NOT EXISTS (SELECT 1 FROM catalog_publications cp
                     WHERE cp.artifact_id = a.artifact_id
                       AND cp.publication_state IN ('WITHDRAWN','UNPROVEN_ARCHIVED'))
     AND wd.version_id IS NULL
     AND b.object_state = 'AVAILABLE'
     AND b.verified_sha256 = v.sha256
     AND b.verified_size_bytes = b.size_bytes
    THEN 1 ELSE 0 END AS download_capable,
  COALESCE(am.parsed_at, '') AS metadata_updated_at
FROM artifact_versions v
JOIN catalog_artifacts a ON a.artifact_id = v.artifact_id
JOIN artifact_product_links l ON l.artifact_id = a.artifact_id
JOIN products p ON p.product_id = l.product_id
LEFT JOIN blob_objects b ON b.blob_id = v.blob_id AND b.sha256 = v.sha256
LEFT JOIN manufacturers mf ON mf.manufacturer_id = p.manufacturer_id
LEFT JOIN product_groups pg ON pg.product_group_id = p.product_group_id
LEFT JOIN artifact_metadata am ON am.artifact_id = a.artifact_id
LEFT JOIN v_artifact_proof pr ON pr.artifact_id = a.artifact_id
LEFT JOIN v_latest_validation lv_s ON lv_s.version_id = v.version_id AND lv_s.validation_type = 'STRUCTURAL'
LEFT JOIN v_latest_validation lv_e ON lv_e.version_id = v.version_id AND lv_e.validation_type = 'EPLAN_IMPORT'
LEFT JOIN eplan_supported_targets et ON et.eplan_version_build = lv_e.eplan_version_build AND et.active = 1
LEFT JOIN product_current_selection pcs ON pcs.product_id = p.product_id
LEFT JOIN catalog_withdrawals wd ON wd.version_id = v.version_id
LEFT JOIN v_filename_conflicts fc ON fc.filename_key_v1 = a.filename_key_v1
LEFT JOIN filename_conflict_resolution fr ON fr.filename_key_v1 = fc.filename_key_v1
LEFT JOIN (
  SELECT 'SOURCE_ORIGINAL' AS validation_level, search_visible FROM validation_policy WHERE validation_level='SOURCE_ORIGINAL'
  UNION ALL SELECT 'STRUCTURAL_ONLY', search_visible FROM validation_policy WHERE validation_level='STRUCTURAL_ONLY'
  UNION ALL SELECT 'EPLAN_APPROVED', search_visible FROM validation_policy WHERE validation_level='EPLAN_APPROVED'
  UNION ALL SELECT 'GENERATED_UNVERIFIED', search_visible FROM validation_policy WHERE validation_level='GENERATED_UNVERIFIED'
) vp ON vp.validation_level = CASE
    WHEN v.origin_classification = 'SOURCE_ORIGINAL' THEN 'SOURCE_ORIGINAL'
    WHEN lv_e.result = 'PASS' AND et.active = 1 THEN 'EPLAN_APPROVED'
    WHEN lv_s.result = 'PASS' THEN 'STRUCTURAL_ONLY'
    ELSE 'GENERATED_UNVERIFIED'
  END;

-- Materialized searchable table: FTS5 external content needs a real table.
CREATE TABLE IF NOT EXISTS catalog_search (
    rowid INTEGER PRIMARY KEY,
    catalog_record_id TEXT NOT NULL UNIQUE,
    version_id TEXT NOT NULL,
    product_id TEXT NOT NULL,
    artifact_id TEXT NOT NULL,
    publication_id TEXT,
    blob_id TEXT,
    sha256 TEXT NOT NULL,
    size_bytes INTEGER NOT NULL DEFAULT 0,
    part_key TEXT,
    part_key_norm TEXT,
    file_name TEXT NOT NULL,
    filename_key_v1 TEXT NOT NULL,
    manufacturer_name TEXT,
    product_group_name TEXT,
    description TEXT,
    ean TEXT,
    relation_type TEXT NOT NULL,
    validation_level TEXT NOT NULL,
    validation_result TEXT,
    eplan_version_build TEXT,
    availability TEXT NOT NULL,
    is_current_selected INTEGER NOT NULL DEFAULT 0,
    selection_state TEXT,
    is_conflict_hidden INTEGER NOT NULL DEFAULT 0,
    is_searchable INTEGER NOT NULL DEFAULT 0,
    download_capable INTEGER NOT NULL DEFAULT 0,
    is_withdrawn INTEGER NOT NULL DEFAULT 0,
    withdrawn_reason TEXT,
    updated_at_utc TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IF NOT EXISTS idx_search_part_key ON catalog_search(part_key);
CREATE INDEX IF NOT EXISTS idx_search_sha ON catalog_search(sha256);
CREATE INDEX IF NOT EXISTS idx_search_filename_key ON catalog_search(filename_key_v1);
CREATE INDEX IF NOT EXISTS idx_search_flags ON catalog_search(is_searchable, validation_level, availability);

CREATE VIRTUAL TABLE IF NOT EXISTS fts_search_unicode USING fts5(
    part_key, file_name, manufacturer_name, product_group_name, description, ean,
    content='catalog_search', content_rowid='rowid',
    tokenize='unicode61 remove_diacritics 2'
);
CREATE VIRTUAL TABLE IF NOT EXISTS fts_search_trigram USING fts5(
    part_key, part_key_norm, file_name,
    content='catalog_search', content_rowid='rowid',
    tokenize='trigram case_sensitive 0'
);

CREATE TRIGGER IF NOT EXISTS trg_search_ai AFTER INSERT ON catalog_search BEGIN
  INSERT INTO fts_search_unicode(rowid, part_key, file_name, manufacturer_name, product_group_name, description, ean)
  VALUES (new.rowid, new.part_key, new.file_name, new.manufacturer_name, new.product_group_name, new.description, new.ean);
  INSERT INTO fts_search_trigram(rowid, part_key, part_key_norm, file_name)
  VALUES (new.rowid, new.part_key, new.part_key_norm, new.file_name);
END;
CREATE TRIGGER IF NOT EXISTS trg_search_ad AFTER DELETE ON catalog_search BEGIN
  INSERT INTO fts_search_unicode(fts_search_unicode, rowid, part_key, file_name, manufacturer_name, product_group_name, description, ean)
  VALUES ('delete', old.rowid, old.part_key, old.file_name, old.manufacturer_name, old.product_group_name, old.description, old.ean);
  INSERT INTO fts_search_trigram(fts_search_trigram, rowid, part_key, part_key_norm, file_name)
  VALUES ('delete', old.rowid, old.part_key, old.part_key_norm, old.file_name);
END;
CREATE TRIGGER IF NOT EXISTS trg_search_au AFTER UPDATE ON catalog_search BEGIN
  INSERT INTO fts_search_unicode(fts_search_unicode, rowid, part_key, file_name, manufacturer_name, product_group_name, description, ean)
  VALUES ('delete', old.rowid, old.part_key, old.file_name, old.manufacturer_name, old.product_group_name, old.description, old.ean);
  INSERT INTO fts_search_unicode(rowid, part_key, file_name, manufacturer_name, product_group_name, description, ean)
  VALUES (new.rowid, new.part_key, new.file_name, new.manufacturer_name, new.product_group_name, new.description, new.ean);
  INSERT INTO fts_search_trigram(fts_search_trigram, rowid, part_key, part_key_norm, file_name)
  VALUES ('delete', old.rowid, old.part_key, old.part_key_norm, old.file_name);
  INSERT INTO fts_search_trigram(rowid, part_key, part_key_norm, file_name)
  VALUES (new.rowid, new.part_key, new.part_key_norm, new.file_name);
END;
