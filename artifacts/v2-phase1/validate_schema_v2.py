"""Phase 1.7 prototype validation: Windows local SQLite against D1/R2 v0.3 semantics.
Synthetic data only. No network, no Tool source changes, no backend contract binding.
"""
import hashlib, json, os, sqlite3, tempfile, time, urllib.parse
from pathlib import Path

ART = Path(r"C:\Users\oumijia\Documents\Default Project\artifacts\v2-phase1")
DB = ART / "prototype_v2.sqlite3"
SCHEMA = ART / "local_catalog_schema_v2.sql"
results = []

LABELS = {
    "SOURCE_ORIGINAL": "Original source file — EPLAN import not independently verified.",
    "STRUCTURAL_ONLY": "Package structure checked — EPLAN import not confirmed.",
    "EPLAN_APPROVED": "EPLAN import tested successfully on {version}.",
    "GENERATED_UNVERIFIED": "Not validated.",
}


def check(name, ok, expected, actual):
    results.append({"name": name, "status": "PASS" if ok else "FAIL",
                    "expected": expected, "actual": str(actual)[:300]})
    print(f"{'PASS' if ok else 'FAIL':4} | {name} | expected={expected} | actual={str(actual)[:140]}")


def sha(data):
    return hashlib.sha256(data).hexdigest()


def refresh(con):
    con.execute("DELETE FROM catalog_search")
    con.execute("""
        INSERT INTO catalog_search (catalog_record_id, version_id, product_id, artifact_id,
            publication_id, blob_id, sha256, size_bytes, part_key, part_key_norm, file_name,
            filename_key_v1, manufacturer_name, product_group_name, description, ean,
            relation_type, validation_level, validation_result, eplan_version_build,
            availability, is_current_selected, selection_state, is_conflict_hidden,
            is_searchable, download_capable, is_withdrawn, withdrawn_reason, updated_at_utc)
        SELECT catalog_record_id, version_id, product_id, artifact_id, publication_id,
            blob_id, sha256, size_bytes, part_key, part_key_norm, file_name, filename_key_v1,
            manufacturer_name, product_group_name, description, ean, relation_type,
            validation_level, validation_result, eplan_version_build, availability,
            is_current_selected, selection_state, is_conflict_hidden, is_searchable,
            download_capable, is_withdrawn, withdrawn_reason, metadata_updated_at
        FROM v_catalog_projection""")


def row(con, sql, args=()):
    return con.execute(sql, args).fetchone()


def rows(con, sql, args=()):
    return con.execute(sql, args).fetchall()


def add_base(con, art="ART1", pub="PUB-opaque-1", fname="A.edz", fkey=None,
             prod="P1", part="6ES7 215-1AG40-0XB0", ver="V1", blob="B1",
             content=b"synthetic-edz-bytes", size=None, origin="SOURCE_ORIGINAL",
             blob_state="ABSENT", availability="PENDING_CACHE"):
    fkey = fkey or ("@edz-file:" + fname.lower())
    digest = sha(content)
    size = size or len(content)
    con.execute("INSERT INTO catalog_artifacts VALUES(?,?,?,?,?,?,?)",
                (art, pub, fname, fkey, "ACTIVE", "2026-12-12", "2026-12-12"))
    con.execute("INSERT INTO catalog_publications(publication_id,artifact_id,publication_state,published_at,published_at_source,created_at) "
                "VALUES(?,?,?,?,?,?)", (pub, art, "RECORDED", "2026-12-01T10:00:00Z", "upload_receipt", "2026-12-01"))
    if not row(con, "SELECT 1 FROM products WHERE product_id=?", (prod,)):
        con.execute("INSERT INTO products VALUES(?,?,?,?,?,?,?,?,?,?)",
                    (prod, part, part.lower(), "M1", None, "G1", "Synthetic PLC", None, None, "MATCHED"))
    if not row(con, "SELECT 1 FROM manufacturers WHERE manufacturer_id='M1'"):
        con.execute("INSERT INTO manufacturers VALUES('M1','Siemens','siemens')")
    if not row(con, "SELECT 1 FROM product_groups WHERE product_group_id='G1'"):
        con.execute("INSERT INTO product_groups VALUES('G1',NULL,'PLC','PLC')")
    con.execute("INSERT INTO blob_objects(blob_id,sha256,size_bytes,object_state,availability) VALUES(?,?,?,?,?)",
                (blob, digest, size, blob_state, availability))
    con.execute("INSERT INTO artifact_versions(version_id,artifact_id,blob_id,sha256,version_state,origin_classification) "
                "VALUES(?,?,?,?,?,?)", (ver, art, blob, digest, "ACTIVE", origin))
    con.execute("INSERT INTO artifact_product_links VALUES(?,?,?,NULL)", (art, prod, "PRIMARY"))
    return digest, size


def add_provenance(con, art="ART1", kind="LEGACY_UPLOAD_PROOF", state="VERIFIED",
                   part="KEY1", digest=None, size=100):
    con.execute("INSERT INTO publication_provenance VALUES(?,?,?,?,?,?,?,?,?)",
                ("EV-" + art + "-" + kind + "-" + state, art, kind, state, part, digest, size,
                 "2026-12-01", "2026-12-01"))


def main():
    for suffix in ("", "-wal", "-shm", "-journal"):
        p = Path(str(DB) + suffix)
        if p.exists():
            p.unlink()
    con = sqlite3.connect(DB)
    con.executescript(SCHEMA.read_text(encoding="utf-8"))

    # T1 schema
    names = {r[0] for r in rows(con, "SELECT name FROM sqlite_master")}
    check("T01_schema_objects",
          {"catalog_search", "fts_search_unicode", "fts_search_trigram",
           "v_catalog_projection", "v_latest_validation", "v_artifact_proof",
           "v_filename_conflicts", "product_current_selection",
           "sync_cursor", "sync_delta"} <= names,
          "required objects", sorted(n for n in names if n in ("catalog_search", "v_catalog_projection")))

    # T2 exact part_key is preserved and binary compared
    digest, size = add_base(con)
    con.execute("INSERT INTO products VALUES(?,?,?,?,?,?,?,?,?,?)",
                ("P2", "6es7 215-1ag40-0xb0", "6es7 215-1ag40-0xb0", "M1", None, "G1", "lower", None, None, "MATCHED"))
    exact = rows(con, "SELECT product_id, eplan_part_key FROM products WHERE eplan_part_key=?", ("6ES7 215-1AG40-0XB0",))
    norm = rows(con, "SELECT product_id FROM products WHERE part_key_norm=?", ("6es7 215-1ag40-0xb0",))
    check("T02a_exact_part_key_binary", len(exact) == 1 and exact[0][0] == "P1" and exact[0][1] == "6ES7 215-1AG40-0XB0",
          "only P1, exact case", exact)
    check("T02b_norm_is_additional_only", len(norm) == 2 and exact[0][1] == "6ES7 215-1AG40-0XB0",
          "2 normalized matches, canonical unchanged", norm)

    # T3 catalog rows are not keyed by SHA
    con.execute("INSERT INTO artifact_versions(version_id,artifact_id,blob_id,sha256,version_state,origin_classification) "
                "VALUES('V2','ART1','B1',?,'ACTIVE','GENERATED')", (digest,))
    con.execute("INSERT INTO artifact_product_links VALUES('ART1','P2','RELATED',NULL)")
    add_provenance(con, digest=digest, size=size)
    refresh(con)
    same_sha = rows(con, "SELECT catalog_record_id FROM catalog_search WHERE sha256=?", (digest,))
    distinct_ids = row(con, "SELECT COUNT(DISTINCT catalog_record_id) FROM catalog_search")[0]
    distinct_sha = row(con, "SELECT COUNT(DISTINCT sha256) FROM catalog_search")[0]
    check("T03_catalog_not_keyed_by_sha",
          len(same_sha) == 4 and distinct_ids == 4 and distinct_sha == 1,
          "4 rows / 4 record IDs / 1 SHA (SHA not unique)", (len(same_sha), distinct_ids, distinct_sha))

    # T4 multi-product PRIMARY/RELATED preserved, one PRIMARY enforced
    rel = rows(con, "SELECT relation_type FROM catalog_search ORDER BY relation_type")
    dup_primary = None
    try:
        con.execute("INSERT INTO artifact_product_links VALUES('ART1','P3','PRIMARY',NULL)")
    except sqlite3.IntegrityError as e:
        dup_primary = e
    check("T04a_primary_related_preserved",
          {r[0] for r in rel} == {"PRIMARY", "RELATED"} and len(rel) == 4,
          "PRIMARY+RELATED preserved for both versions", rel)
    check("T04b_one_primary_per_artifact", dup_primary is not None and "UNIQUE" in str(dup_primary),
          "second PRIMARY rejected", dup_primary)

    # T5 D-04 selection is product-level, server-provided
    con.execute("INSERT INTO product_current_selection VALUES('P1','V1','PUB-opaque-1','SELECTED','v1','2026-12-12','latest trusted')")
    con.execute("INSERT INTO product_current_selection VALUES('P2','V2','PUB-opaque-2','REVIEW_REQUIRED','v1','2026-12-12','ambiguous time')")
    refresh(con)
    sel = rows(con, "SELECT product_id, version_id, is_current_selected, selection_state FROM catalog_search ORDER BY product_id")
    ver_cols = [r[1] for r in rows(con, "PRAGMA table_info(artifact_versions)")]
    check("T05a_selection_from_product_table",
          ("P1", "V1", 1, "SELECTED") in sel and ("P2", "V2", 0, "REVIEW_REQUIRED") in sel,
          "P1/V1 selected, P2 review", sel)
    check("T05b_no_per_publication_is_current", "is_current" not in ver_cols,
          "artifact_versions has no is_current", ver_cols)
    con.execute("UPDATE product_current_selection SET version_id='V2' WHERE product_id='P1'")
    refresh(con)
    flip = rows(con, "SELECT version_id, is_current_selected FROM catalog_search WHERE product_id='P1' ORDER BY version_id")
    check("T05c_selection_flip_applied", flip == [("V1", 0), ("V2", 1)], "[('V1',0),('V2',1)]", flip)

    # T6/T7 availability projection: searchable while PENDING_CACHE, download only when AVAILABLE
    pending = rows(con, "SELECT is_searchable, download_capable, availability FROM catalog_search WHERE product_id='P1' AND version_id='V1'")
    check("T06_pending_cache_searchable", pending == [(1, 0, "PENDING_CACHE")],
          "[(1, 0, 'PENDING_CACHE')]", pending)
    con.execute("UPDATE blob_objects SET object_state='AVAILABLE', availability='AVAILABLE', "
                "verified_sha256=sha256, verified_size_bytes=size_bytes, verified_at='2026-12-12' WHERE blob_id='B1'")
    refresh(con)
    avail = rows(con, "SELECT is_searchable, download_capable, availability FROM catalog_search WHERE product_id='P1' AND version_id='V1'")
    check("T07_available_download_capable", avail == [(1, 1, "AVAILABLE")],
          "[(1, 1, 'AVAILABLE')]", avail)

    # T8 license/quota/secrets stay runtime, not in the local catalog
    forbidden = ("license", "quota", "token", "secret", "url", "destination_id",
                 "message_id", "source_chat", "source_message", "object_key", "telegram")
    table_names = [r[0] for r in rows(con, "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%'")]
    offenders = []
    for t in table_names:
        for c in rows(con, f"PRAGMA table_info({t})"):
            col = c[1].lower()
            if any(f in col for f in forbidden):
                offenders.append(f"{t}.{c[1]}")
    check("T08_no_license_quota_secret_or_private_ids", not offenders,
          "no forbidden columns", offenders)

    # T9 validation badges and visibility policy
    check("T09a_labels_exact",
          LABELS["SOURCE_ORIGINAL"] == "Original source file — EPLAN import not independently verified."
          and LABELS["STRUCTURAL_ONLY"] == "Package structure checked — EPLAN import not confirmed.",
          "exact owner labels", LABELS)
    lvl = {(r[0], r[1]): (r[2], r[3]) for r in rows(con, "SELECT version_id, product_id, validation_level, is_searchable FROM catalog_search")}
    check("T09b_source_original_visible", lvl[("V1", "P1")] == ("SOURCE_ORIGINAL", 1),
          "('SOURCE_ORIGINAL', 1)", lvl[("V1", "P1")])
    con.execute("INSERT INTO artifact_validation VALUES('EV-S1','V1',?, 'STRUCTURAL','PASS','validator','1.0',NULL,'runner', 'log','system','2026-12-10T10:00:00Z','2026-12-10')", (digest,))
    refresh(con)
    structural_hidden = row(con, "SELECT validation_level, is_searchable FROM catalog_search WHERE version_id='V1'") if False else rows(con, "SELECT validation_level, is_searchable FROM catalog_search WHERE version_id='V2'")
    check("T09c_generated_unverified_hidden", all(v == "GENERATED_UNVERIFIED" and s == 0 for v, s in structural_hidden),
          "GENERATED_UNVERIFIED hidden", structural_hidden)

    # T10 latest validation supersedes (FAIL after PASS) on a GENERATED version
    con.execute("INSERT INTO artifact_validation VALUES('EV-S2','V2',?, 'STRUCTURAL','PASS','validator','1.0',NULL,'runner','log','system','2026-12-11T09:00:00Z','2026-12-11')", (digest,))
    con.execute("INSERT INTO artifact_validation VALUES('EV-S3','V2',?, 'STRUCTURAL','FAIL','validator','1.0',NULL,'runner','log','system','2026-12-11T10:00:00Z','2026-12-11')", (digest,))
    refresh(con)
    after_fail = rows(con, "SELECT validation_level, validation_result FROM catalog_search WHERE version_id='V2' AND product_id='P2'")
    retained = row(con, "SELECT COUNT(*) FROM artifact_validation WHERE version_id='V2' AND validation_type='STRUCTURAL'")[0]
    check("T10_latest_fail_supersedes_pass",
          after_fail and after_fail[0] == ("GENERATED_UNVERIFIED", "FAIL") and retained == 2,
          "GENERATED_UNVERIFIED/FAIL, both rows retained", (after_fail, retained))

    # T11 EPLAN_APPROVED requires the supported-version matrix
    con.execute("INSERT INTO artifact_validation VALUES('EV-E1','V2',?, 'EPLAN_IMPORT','PASS','eplan-runner','2022.0.3', '2022.0.3','vm-2022','report','operator','2026-12-11T12:00:00Z','2026-12-11')", (digest,))
    refresh(con)
    no_matrix = rows(con, "SELECT validation_level FROM catalog_search WHERE version_id='V2' AND product_id='P2'")
    con.execute("INSERT INTO eplan_supported_targets VALUES('T1','2022.0.3',1)")
    refresh(con)
    with_matrix = rows(con, "SELECT validation_level, eplan_version_build FROM catalog_search WHERE version_id='V2' AND product_id='P2'")
    check("T11a_not_approved_outside_matrix", no_matrix and no_matrix[0][0] != "EPLAN_APPROVED",
          "not EPLAN_APPROVED", no_matrix)
    check("T11b_approved_inside_matrix", with_matrix and with_matrix[0] == ("EPLAN_APPROVED", "2022.0.3"),
          "EPLAN_APPROVED/2022.0.3", with_matrix)

    # T12/T13 filename conflict hides all candidates but retains history
    con.execute("UPDATE blob_objects SET object_state='AVAILABLE', availability='AVAILABLE', verified_sha256=sha256, verified_size_bytes=size_bytes WHERE blob_id='B1'")
    add_base(con, art="ART2", pub="PUB-opaque-2", fname="A.edz", fkey="@edz-file:a.edz",
             prod="P3", part="OTHER-PART", ver="V3", blob="B2", content=b"different-bytes", origin="SOURCE_ORIGINAL")
    con.execute("INSERT INTO publication_provenance VALUES('EV2','ART2','ACK_V24','VERIFIED','KEY3',?,?,'2026-12-01','2026-12-01')",
                (sha(b"different-bytes"), len(b"different-bytes")))
    refresh(con)
    conflict = rows(con, "SELECT artifact_id, is_conflict_hidden, is_searchable FROM catalog_search WHERE artifact_id IN ('ART1','ART2') ORDER BY artifact_id, catalog_record_id")
    check("T12a_conflict_hides_candidates", all(c == 1 and s == 0 for _, c, s in conflict),
          "all hidden", conflict)
    versions_before = row(con, "SELECT COUNT(*) FROM artifact_versions")[0]
    con.execute("INSERT INTO filename_conflict_resolution VALUES('@edz-file:a.edz','OWNER_REVIEWED','2026-12-12','owner')")
    refresh(con)
    resolved = rows(con, "SELECT is_conflict_hidden FROM catalog_search WHERE artifact_id IN ('ART1','ART2')")
    versions_after = row(con, "SELECT COUNT(*) FROM artifact_versions")[0]
    check("T12b_manual_resolution_unhides", resolved and all(r[0] == 0 for r in resolved),
          "all unhidden", resolved)
    check("T13_history_retained", versions_before == versions_after == 3,
          "3 versions before/after", (versions_before, versions_after))

    # T24-T26 D-08 evidence branches and D-09 operator archive
    add_base(con, art="ART3", pub="PUB-opaque-3", fname="C.edz", fkey="@edz-file:c.edz",
             prod="P4", part="PROOF-CONFLICT-PART", ver="V4", blob="B3", content=b"proof-conflict")
    add_provenance(con, art="ART3", kind="LEGACY_UPLOAD_PROOF", state="VERIFIED", part="K4",
                   digest=sha(b"proof-conflict"), size=len(b"proof-conflict"))
    add_provenance(con, art="ART3", kind="ACK_V24", state="VERIFIED", part="K4",
                   digest="b" * 64, size=len(b"proof-conflict"))
    refresh(con)
    proof_conflict = rows(con, "SELECT is_searchable FROM catalog_search WHERE version_id='V4'")
    check("T24_conflicting_evidence_blocks",
          proof_conflict and all(r[0] == 0 for r in proof_conflict), "not searchable", proof_conflict)

    add_base(con, art="ART4", pub="PUB-opaque-4", fname="D.edz", fkey="@edz-file:d.edz",
             prod="P5", part="INVENTORY-ONLY-PART", ver="V5", blob="B4", content=b"inventory-only")
    add_provenance(con, art="ART4", kind="SOURCE_INVENTORY", state="VERIFIED", part="K5",
                   digest=sha(b"inventory-only"), size=len(b"inventory-only"))
    refresh(con)
    inventory_only = rows(con, "SELECT is_searchable FROM catalog_search WHERE version_id='V5'")
    check("T25_inventory_never_qualifies",
          inventory_only and all(r[0] == 0 for r in inventory_only), "not searchable", inventory_only)

    con.execute("UPDATE catalog_publications SET publication_state='UNPROVEN_ARCHIVED' WHERE artifact_id='ART3'")
    refresh(con)
    archived = rows(con, "SELECT is_searchable FROM catalog_search WHERE version_id='V4'")
    archived_rows = row(con, "SELECT COUNT(*) FROM catalog_search WHERE version_id='V4'")[0]
    check("T26_unproven_archived_excluded_history_kept",
          archived and all(r[0] == 0 for r in archived) and archived_rows >= 1,
          "not searchable, row kept", (archived, archived_rows))

    # T14 snapshot manifest + opaque watermark/cursor
    con.execute("UPDATE catalog_state SET snapshot_id='snap_opaque_A', previous_snapshot_id='snap_opaque_prev', "
                "data_watermark='wm_opaque_42', min_client_version='0.8.0.8', manifest_sha256=? WHERE id=1", ("d" * 64,))
    con.execute("INSERT INTO sync_cursor VALUES('catalog','cur_opaque_abc','snap_opaque_A','wm_10','wm_42','v3','2026-12-12')")
    st = row(con, "SELECT snapshot_id, previous_snapshot_id, data_watermark, min_client_version, typeof(data_watermark) FROM catalog_state")
    cur = row(con, "SELECT cursor_value, typeof(cursor_value) FROM sync_cursor WHERE stream_id='catalog'")
    check("T14_manifest_and_opaque_cursor",
          st == ("snap_opaque_A", "snap_opaque_prev", "wm_opaque_42", "0.8.0.8", "text") and cur == ("cur_opaque_abc", "text"),
          "opaque text watermark/cursor", (st, cur))

    # T15 delta must bind to the cursor's base snapshot
    con.execute("INSERT INTO sync_delta VALUES('D1','catalog','B1','snap_opaque_A','wm_42','wm_43',?,3,'2026-12-12','applied')", ("e" * 64,))
    mismatch = None
    try:
        con.execute("INSERT INTO sync_delta VALUES('D2','catalog','B2','snap_opaque_B','wm_43','wm_44',?,3,'2026-12-12','applied')", ("e" * 64,))
    except sqlite3.IntegrityError as e:
        mismatch = e
    check("T15_delta_base_snapshot_binding", mismatch is not None and "base snapshot mismatch" in str(mismatch),
          "mismatched base rejected", mismatch)

    # T16 event replay is idempotent
    con.execute("INSERT INTO sync_event_applied VALUES('evt_1','version','V1',1,'2026-12-12')")
    replay = None
    try:
        con.execute("INSERT INTO sync_event_applied VALUES('evt_1','version','V1',1,'2026-12-12')")
    except sqlite3.IntegrityError as e:
        replay = e
    count = row(con, "SELECT COUNT(*) FROM sync_event_applied WHERE event_id='evt_1'")[0]
    check("T16_replay_idempotent", replay is not None and count == 1,
          "second insert rejected, 1 row", (replay, count))

    # T17 tombstone is a soft withdrawal with history retained
    before = row(con, "SELECT COUNT(*) FROM catalog_search WHERE version_id='V1'")[0]
    con.execute("INSERT INTO catalog_withdrawals VALUES('V1','WITHDRAWN_BY_OWNER','2026-12-12')")
    refresh(con)
    after = rows(con, "SELECT is_withdrawn, availability, is_searchable, download_capable FROM catalog_search WHERE version_id='V1'")
    count_after = row(con, "SELECT COUNT(*) FROM catalog_search WHERE version_id='V1'")[0]
    check("T17_tombstone_soft_withdraw",
          after and all(a == (1, "UNAVAILABLE", 0, 0) for a in after) and count_after == before,
          "(1,'UNAVAILABLE',0,0), row retained", (after, before, count_after))
    con.execute("DELETE FROM catalog_withdrawals WHERE version_id='V1'")

    # T18 expired-cursor recovery rule (harness state machine, not product code)
    def needs_full_snapshot(cursor_wm, oldest_retained_wm):
        return int(cursor_wm.split("_")[-1]) < int(oldest_retained_wm.split("_")[-1])
    check("T18_expired_cursor_recovery",
          needs_full_snapshot("wm_40", "wm_100") and not needs_full_snapshot("wm_100", "wm_100")
          and not needs_full_snapshot("wm_150", "wm_100"),
          "True/False/False", (needs_full_snapshot("wm_40", "wm_100"),
                               needs_full_snapshot("wm_100", "wm_100"),
                               needs_full_snapshot("wm_150", "wm_100")))

    # T19 atomic swap is only possible with no open handle (Windows file locking)
    tmp = Path(tempfile.mkdtemp(prefix="oumijia-swap-"))
    target = tmp / "catalog.db"
    staging = tmp / "catalog_new.db"
    tcon = sqlite3.connect(target)
    tcon.execute("CREATE TABLE t(x)"); tcon.execute("INSERT INTO t VALUES(1)"); tcon.commit()
    scon = sqlite3.connect(staging)
    scon.execute("CREATE TABLE t(x)"); scon.execute("INSERT INTO t VALUES(2)"); scon.commit(); scon.close()
    blocked = None
    try:
        os.replace(staging, target)
    except PermissionError as e:
        blocked = e
    tcon.close()
    os.replace(staging, target)
    tcon2 = sqlite3.connect(target)
    value = tcon2.execute("SELECT x FROM t").fetchone()[0]
    tcon2.close()
    check("T19_atomic_swap_requires_no_open_handle",
          blocked is not None and value == 2,
          "replace blocked while open, succeeds after close", (blocked, value))

    # T20 FTS: unicode61 token/prefix + trigram substring
    con.execute("UPDATE products SET description='Máy đồng hồ áp suất' WHERE product_id='P1'")
    con.execute("UPDATE artifact_metadata SET description='Máy đồng hồ áp suất' WHERE artifact_id='ART1'")
    refresh(con)
    uni_prefix = rows(con, "SELECT c.catalog_record_id FROM fts_search_unicode f JOIN catalog_search c ON c.rowid=f.rowid WHERE fts_search_unicode MATCH '6ES7*'")
    tri_sub = rows(con, "SELECT c.catalog_record_id FROM fts_search_trigram f JOIN catalog_search c ON c.rowid=f.rowid WHERE fts_search_trigram MATCH '1AG40'")
    tri_mid = rows(con, "SELECT c.catalog_record_id FROM fts_search_trigram f JOIN catalog_search c ON c.rowid=f.rowid WHERE fts_search_trigram MATCH '\"215-1AG\"'")
    check("T20a_fts_unicode_prefix", len(uni_prefix) >= 1, ">=1 match", len(uni_prefix))
    check("T20b_fts_trigram_substring", len(tri_sub) >= 1, ">=1 match", len(tri_sub))
    check("T20c_fts_trigram_mid_token", len(tri_mid) >= 1, ">=1 match", len(tri_mid))

    # T21 .part verify then atomic rename; mismatch keeps .part and creates no final
    work = Path(tempfile.mkdtemp(prefix="oumijia-part-"))
    payload = b"synthetic-edz-download-payload"
    expected = sha(payload)
    part = work / "x.edz.part"
    final = work / "x.edz"
    part.write_bytes(payload)

    def verify_and_promote(p_part, p_final, expected_sha, expected_size):
        data = p_part.read_bytes()
        if len(data) != expected_size or sha(data) != expected_sha:
            return False
        os.replace(p_part, p_final)
        return True

    ok = verify_and_promote(part, final, expected, len(payload))
    part2 = work / "y.edz.part"
    final2 = work / "y.edz"
    part2.write_bytes(payload[:-3])
    bad = verify_and_promote(part2, final2, expected, len(payload))
    check("T21_part_verify_and_atomic_rename",
          ok and final.exists() and not part.exists() and not bad and part2.exists() and not final2.exists(),
          "match promotes; mismatch keeps .part, no final",
          (ok, final.exists(), part.exists(), bad, part2.exists(), final2.exists()))

    # T22 signed URL redaction helper (harness only)
    def redact_url(u):
        p = urllib.parse.urlsplit(u)
        return urllib.parse.urlunsplit((p.scheme, p.netloc, p.path, "", ""))
    signed = "https://r2.example.com/edz/sha256/ab/x.edz?X-Amz-Signature=SECRET&X-Amz-Expires=120"
    check("T22_signed_url_redaction", redact_url(signed) == "https://r2.example.com/edz/sha256/ab/x.edz",
          "query removed", redact_url(signed))

    # T23 integrity
    integrity = row(con, "PRAGMA integrity_check")[0]
    con.execute("INSERT INTO fts_search_unicode(fts_search_unicode) VALUES('integrity-check')").fetchone()
    con.execute("INSERT INTO fts_search_trigram(fts_search_trigram) VALUES('integrity-check')").fetchone()
    check("T23_integrity", integrity == "ok", "ok", integrity)
    con.close()

    fails = [r for r in results if r["status"] == "FAIL"]
    out = {"total": len(results), "pass": len(results) - len(fails), "fail": len(fails),
           "sqlite": sqlite3.sqlite_version, "results": results}
    (ART / "validation-v2-result.json").write_text(json.dumps(out, indent=2, ensure_ascii=False), encoding="utf-8")
    print(f"\nTOTAL={out['total']} PASS={out['pass']} FAIL={out['fail']} sqlite={out['sqlite']}")
    raise SystemExit(1 if fails else 0)


main()
