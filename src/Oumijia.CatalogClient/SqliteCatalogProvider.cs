using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Data.Sqlite;

namespace Oumijia.CatalogClient
{
    public sealed class CatalogProviderOptions
    {
        public bool EnableTrigram { get; set; } = true;
        public int BusyTimeoutMs { get; set; } = 5000;
        public int CacheSizeKib { get; set; } = 65536;
        /// <summary>Allows 1-2 char queries to fall back to unicode61 tokens (not substring). Default false.</summary>
        public bool AllowShortQueryTokenFallback { get; set; }
        public bool EnableDelta { get; set; }
    }

    /// <summary>
    /// Windows-local catalogue provider over SQLite + FTS5. All queries are bounded and parameterized;
    /// pagination is keyset-based (no deep OFFSET). It does not contact the network.
    /// </summary>
    public sealed class SqliteCatalogProvider : IDisposable
    {
        public const string SchemaVersion = "3";
        private readonly SqliteConnection _connection;
        private readonly CatalogProviderOptions _options;
        private bool _disposed;

        public SqliteCatalogProvider(string databasePath, CatalogProviderOptions options = null)
        {
            if (!File.Exists(databasePath)) throw new CatalogException("DB_NOT_FOUND", "Catalog database not found.");
            _options = options ?? new CatalogProviderOptions();
            _connection = Open(databasePath);
            string version = Convert.ToString(Scalar("SELECT value FROM catalog_meta WHERE key='schema_version'"));
            if (version != SchemaVersion)
                throw new CatalogException("SCHEMA_MISMATCH", "Unsupported local catalog schema: " + version);
        }

        public static void CreateDatabase(string path, CatalogProviderOptions options, bool createFts)
        {
            foreach (string suffix in new[] { "", "-wal", "-shm", "-journal" })
                if (File.Exists(path + suffix)) File.Delete(path + suffix);
            using (SqliteConnection c = Open(path))
            {
                foreach (string sql in BaseSchema) Exec(c, sql);
                Exec(c, "INSERT OR REPLACE INTO catalog_meta(key,value) VALUES('schema_version','" + SchemaVersion + "')");
                Exec(c, "INSERT OR REPLACE INTO catalog_meta(key,value) VALUES('contract_version','draft-m3')");
                if (createFts) CreateFts(c);
            }
            SqliteConnection.ClearAllPools();
        }

        public static void FinalizeIndexes(string path)
        {
            using (SqliteConnection c = Open(path))
            {
                foreach (string sql in Indexes) Exec(c, sql);
                bool hasUnicode = Count(c, "SELECT count(*) FROM sqlite_master WHERE name='fts_unicode'") > 0;
                bool hasTrigram = Count(c, "SELECT count(*) FROM sqlite_master WHERE name='fts_trigram'") > 0;
                if (!hasUnicode || !hasTrigram)
                {
                    if (hasUnicode) DropFts(c, "fts_unicode");
                    if (hasTrigram) DropFts(c, "fts_trigram");
                    CreateFts(c);
                }
                if (Count(c, "SELECT count(*) FROM fts_unicode_docsize") == 0)
                    Exec(c, "INSERT INTO fts_unicode(rowid,part_key_norm,filename_key_v1,manufacturer_norm,description_norm) SELECT rowid,part_key_norm,filename_key_v1,manufacturer_norm,description_norm FROM catalog_records");
                if (Count(c, "SELECT count(*) FROM fts_trigram_docsize") == 0)
                    Exec(c, "INSERT INTO fts_trigram(rowid,part_key_norm,filename_key_v1) SELECT rowid,part_key_norm,filename_key_v1 FROM catalog_records");
                Exec(c, "INSERT INTO fts_unicode(fts_unicode) VALUES('optimize')");
                Exec(c, "INSERT INTO fts_trigram(fts_trigram) VALUES('optimize')");
                Exec(c, "ANALYZE");
                Exec(c, "PRAGMA optimize");
            }
            SqliteConnection.ClearAllPools();
        }

        public CatalogQueryResult Search(CatalogQuery query)
        {
            if (query == null) throw new ArgumentNullException("query");
            ThrowIfDisposed();
            int limit = Math.Min(CatalogQuery.MaxLimit, Math.Max(1, query.Limit));
            var where = new List<string> { "r.is_withdrawn=0", "r.is_conflict_hidden=0" };
            var args = new List<KeyValuePair<string, object>>();
            string notice = null;

            IReadOnlyList<CatalogValidationLevel> allowed =
                query.AllowedValidationLevels ?? CatalogVisibilityPolicy.DefaultVisible;
            if (allowed.Count == 0) return Empty("NO_VALIDATION_LEVEL_ALLOWED");
            var levelNames = allowed.Select(x => x.ToString()).ToArray();
            where.Add("r.validation_level IN (" + String.Join(",", levelNames.Select((_, i) => "$vl" + i).ToArray()) + ")");
            for (int i = 0; i < levelNames.Length; i++) args.Add(new KeyValuePair<string, object>("$vl" + i, levelNames[i]));

            if (query.Availability.HasValue)
            {
                where.Add("r.availability=$av");
                args.Add(new KeyValuePair<string, object>("$av", query.Availability.Value.ToString()));
            }
            if (!String.IsNullOrWhiteSpace(query.Manufacturer))
            {
                where.Add("r.manufacturer_norm=$m");
                args.Add(new KeyValuePair<string, object>("$m", SearchTextNormalizer.Normalize(query.Manufacturer)));
            }
            if (!String.IsNullOrEmpty(query.ExactPartKey))
            {
                where.Add("r.part_key=$pk");
                args.Add(new KeyValuePair<string, object>("$pk", query.ExactPartKey));
            }
            if (!String.IsNullOrEmpty(query.FilenamePrefix))
            {
                string filenamePrefix = FilenameIdentity.SearchPrefixV1(query.FilenamePrefix);
                string filenameUpper = FilenameIdentity.PrefixSuccessor(filenamePrefix);
                if (filenameUpper == null)
                    where.Add("r.filename_key_v1 >= $fp AND substr(r.filename_key_v1,1,length($fp))=$fp");
                else
                    where.Add("r.filename_key_v1 >= $fp AND r.filename_key_v1 < $fq");
                args.Add(new KeyValuePair<string, object>("$fp", filenamePrefix));
                if (filenameUpper != null)
                    args.Add(new KeyValuePair<string, object>("$fq", filenameUpper));
            }

            if (!String.IsNullOrWhiteSpace(query.Text))
            {
                string normalized = SearchTextNormalizer.Normalize(query.Text);
                if (!FtsQueryEscaper.HasSearchableTerm(normalized)) return Empty("EMPTY_QUERY");
                bool shortQuery = FtsQueryEscaper.IsShortForTrigram(normalized);
                bool useTrigram = _options.EnableTrigram;
                if (shortQuery)
                {
                    if (!_options.AllowShortQueryTokenFallback) return Empty("SHORT_QUERY_UNSUPPORTED");
                    useTrigram = false;
                    notice = "SHORT_QUERY_TOKEN_FALLBACK";
                }
                else if (useTrigram)
                {
                    // Any token shorter than 3 code points cannot be accelerated by trigram.
                    bool anyShort = normalized.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                        .Any(t => SearchTextNormalizer.UnicodeLength(t) < 3);
                    if (anyShort) { useTrigram = false; notice = "TRIGRAM_SHORT_TOKEN_UNICODE_FALLBACK"; }
                }
                string escaped = FtsQueryEscaper.EscapeAndQuery(normalized);
                if (useTrigram)
                {
                    // Token/phrase search across all fields OR substring search on part/filename.
                    where.Add("(r.rowid IN (SELECT rowid FROM fts_unicode WHERE fts_unicode MATCH $qu) " +
                              "OR r.rowid IN (SELECT rowid FROM fts_trigram WHERE fts_trigram MATCH $qt))");
                    args.Add(new KeyValuePair<string, object>("$qu", escaped));
                    args.Add(new KeyValuePair<string, object>("$qt", escaped));
                }
                else
                {
                    where.Add("r.rowid IN (SELECT rowid FROM fts_unicode WHERE fts_unicode MATCH $q)");
                    args.Add(new KeyValuePair<string, object>("$q", escaped));
                }
            }

            if (!String.IsNullOrEmpty(query.AfterPartKey) || !String.IsNullOrEmpty(query.AfterRecordId))
            {
                where.Add("(r.part_key_norm > $ak OR (r.part_key_norm = $ak AND r.record_id > $ai))");
                args.Add(new KeyValuePair<string, object>("$ak", query.AfterPartKey ?? String.Empty));
                args.Add(new KeyValuePair<string, object>("$ai", query.AfterRecordId ?? String.Empty));
            }

            string sql = "SELECT " + RecordColumns + " FROM catalog_records r WHERE " + String.Join(" AND ", where.ToArray()) +
                         " ORDER BY r.part_key_norm, r.record_id LIMIT $lim";
            args.Add(new KeyValuePair<string, object>("$lim", limit + 1));

            var records = new List<CatalogRecord>();
            using (SqliteCommand cmd = _connection.CreateCommand())
            {
                cmd.CommandText = sql;
                Bind(cmd, args);
                using (SqliteDataReader reader = cmd.ExecuteReader())
                    while (reader.Read()) records.Add(ReadRecord(reader));
            }
            bool hasMore = records.Count > limit;
            if (hasMore) records.RemoveAt(records.Count - 1);
            CatalogRecord last = records.LastOrDefault();
            return new CatalogQueryResult
            {
                Items = records,
                HasMore = hasMore,
                NextPartKey = last == null ? null : last.PartKeyNorm,
                NextRecordId = last == null ? null : last.CatalogRecordId,
                Notice = notice
            };
        }

        public CatalogRecord GetByRecordId(string recordId)
        {
            ThrowIfDisposed();
            using (SqliteCommand cmd = _connection.CreateCommand())
            {
                cmd.CommandText = "SELECT " + RecordColumns + " FROM catalog_records r WHERE r.record_id=$id";
                cmd.Parameters.AddWithValue("$id", recordId ?? "");
                using (SqliteDataReader reader = cmd.ExecuteReader())
                    return reader.Read() ? ReadRecord(reader) : null;
            }
        }

        public long Count()
        {
            ThrowIfDisposed();
            return Convert.ToInt64(Scalar("SELECT count(*) FROM catalog_records"), CultureInfo.InvariantCulture);
        }

        public void UpsertRecord(CatalogRecord record, string updatedAtUtc = null)
        {
            if (record == null) throw new ArgumentNullException("record");
            ThrowIfDisposed();
            string expectedFilenameKey = FilenameIdentity.KeyV1(record.FileName);
            if (!String.Equals(record.FilenameKeyV1, expectedFilenameKey, StringComparison.Ordinal))
                throw new CatalogException("INVALID_FILENAME_KEY_V1",
                    "filename_key_v1 does not match the pinned Unicode 15.1 filename identity.");
            using (SqliteTransaction tx = _connection.BeginTransaction())
            using (SqliteCommand cmd = _connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = @"INSERT OR REPLACE INTO catalog_records
                    (record_id,version_id,product_id,artifact_id,publication_id,sha256,size_bytes,part_key,part_key_norm,
                     filename,filename_key_v1,manufacturer_id,manufacturer_name,manufacturer_norm,product_group_id,
                     product_group_name,description,description_norm,ean,metadata_state,validation_level,validation_result,
                     eplan_version_build,availability,download_capable,is_current_selected,selection_state,
                     relation_type,is_conflict_hidden,is_withdrawn,withdrawn_reason,updated_at)
                    VALUES($id,$v,$p,$a,$pub,$sha,$size,$pk,$pkn,$fn,$fk,$mid,$mn,$mnn,$gid,$gn,$desc,$descn,$ean,$ms,
                           $vl,$vr,$ev,$av,$dc,$cur,$sel,$rel,$ch,$w,$wr,$up)";
                cmd.Parameters.AddWithValue("$id", record.CatalogRecordId);
                cmd.Parameters.AddWithValue("$v", record.VersionId);
                cmd.Parameters.AddWithValue("$p", record.ProductId);
                cmd.Parameters.AddWithValue("$a", record.ArtifactId);
                cmd.Parameters.AddWithValue("$pub", (object)record.PublicationId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$sha", record.Sha256);
                cmd.Parameters.AddWithValue("$size", record.SizeBytes);
                cmd.Parameters.AddWithValue("$pk", record.PartKey);
                cmd.Parameters.AddWithValue("$pkn", record.PartKeyNorm ?? SearchTextNormalizer.Normalize(record.PartKey));
                cmd.Parameters.AddWithValue("$fn", record.FileName);
                cmd.Parameters.AddWithValue("$fk", record.FilenameKeyV1);
                cmd.Parameters.AddWithValue("$mid", (object)record.ManufacturerId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$mn", (object)record.ManufacturerName ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$mnn", record.ManufacturerNorm ?? SearchTextNormalizer.Normalize(record.ManufacturerName));
                cmd.Parameters.AddWithValue("$gid", (object)record.ProductGroupId ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$gn", (object)record.ProductGroupName ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$desc", (object)record.Description ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$descn", SearchTextNormalizer.Normalize(record.Description));
                cmd.Parameters.AddWithValue("$ean", (object)record.Ean ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$ms", record.MetadataState ?? "MISSING");
                cmd.Parameters.AddWithValue("$vl", record.ValidationLevel.ToString());
                cmd.Parameters.AddWithValue("$vr", (object)record.ValidationResult ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$ev", (object)record.EplanVersionBuild ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$av", record.Availability.ToString());
                cmd.Parameters.AddWithValue("$dc", record.DownloadCapable ? 1 : 0);
                cmd.Parameters.AddWithValue("$cur", record.IsCurrentSelected ? 1 : 0);
                cmd.Parameters.AddWithValue("$sel", (object)record.SelectionState ?? DBNull.Value);
                cmd.Parameters.AddWithValue("$rel", record.RelationType.ToString());
                cmd.Parameters.AddWithValue("$ch", record.IsConflictHidden ? 1 : 0);
                cmd.Parameters.AddWithValue("$w", record.IsWithdrawn ? 1 : 0);
                cmd.Parameters.AddWithValue("$wr", DBNull.Value);
                cmd.Parameters.AddWithValue("$up", updatedAtUtc ?? DateTime.UtcNow.ToString("o"));
                cmd.ExecuteNonQuery();
                tx.Commit();
            }
        }

        public void Withdraw(string recordId, string reasonCode)
        {
            ThrowIfDisposed();
            using (SqliteCommand cmd = _connection.CreateCommand())
            {
                cmd.CommandText = "UPDATE catalog_records SET is_withdrawn=1, withdrawn_reason=$r, availability='Unavailable', download_capable=0 WHERE record_id=$id";
                cmd.Parameters.AddWithValue("$r", reasonCode ?? "WITHDRAWN");
                cmd.Parameters.AddWithValue("$id", recordId);
                cmd.ExecuteNonQuery();
            }
        }

        public IReadOnlyList<string> Explain(string sql, params KeyValuePair<string, object>[] args)
        {
            ThrowIfDisposed();
            var lines = new List<string>();
            using (SqliteCommand cmd = _connection.CreateCommand())
            {
                cmd.CommandText = "EXPLAIN QUERY PLAN " + sql;
                Bind(cmd, args);
                using (SqliteDataReader r = cmd.ExecuteReader())
                    while (r.Read()) lines.Add(Convert.ToString(r.GetValue(3), CultureInfo.InvariantCulture));
            }
            return lines;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _connection.Close();
            _connection.Dispose();
            SqliteConnection.ClearAllPools();
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException("SqliteCatalogProvider");
        }

        private static CatalogQueryResult Empty(string notice)
        {
            return new CatalogQueryResult
            {
                Items = new List<CatalogRecord>(),
                HasMore = false,
                Notice = notice
            };
        }

        private const string RecordColumns =
            "r.record_id,r.version_id,r.product_id,r.artifact_id,r.publication_id,r.sha256,r.size_bytes," +
            "r.part_key,r.part_key_norm,r.filename,r.filename_key_v1,r.manufacturer_id,r.manufacturer_name," +
            "r.manufacturer_norm,r.product_group_id,r.product_group_name,r.description,r.ean,r.metadata_state," +
            "r.validation_level,r.validation_result,r.eplan_version_build,r.availability,r.download_capable," +
            "r.is_current_selected,r.selection_state,r.relation_type,r.is_conflict_hidden,r.is_withdrawn";

        private static CatalogRecord ReadRecord(SqliteDataReader r)
        {
            return new CatalogRecord
            {
                CatalogRecordId = Str(r, 0), VersionId = Str(r, 1), ProductId = Str(r, 2), ArtifactId = Str(r, 3),
                PublicationId = Str(r, 4), Sha256 = Str(r, 5), SizeBytes = r.IsDBNull(6) ? 0 : r.GetInt64(6),
                PartKey = Str(r, 7), PartKeyNorm = Str(r, 8), FileName = Str(r, 9), FilenameKeyV1 = Str(r, 10),
                ManufacturerId = Str(r, 11), ManufacturerName = Str(r, 12), ManufacturerNorm = Str(r, 13),
                ProductGroupId = Str(r, 14), ProductGroupName = Str(r, 15), Description = Str(r, 16),
                Ean = Str(r, 17), MetadataState = Str(r, 18),
                ValidationLevel = ParseLevel(Str(r, 19)), ValidationResult = Str(r, 20),
                EplanVersionBuild = Str(r, 21), Availability = ParseAvailability(Str(r, 22)),
                DownloadCapable = !r.IsDBNull(23) && r.GetInt64(23) != 0,
                IsCurrentSelected = !r.IsDBNull(24) && r.GetInt64(24) != 0,
                SelectionState = Str(r, 25), RelationType = ParseRelation(Str(r, 26)),
                IsConflictHidden = !r.IsDBNull(27) && r.GetInt64(27) != 0,
                IsWithdrawn = !r.IsDBNull(28) && r.GetInt64(28) != 0
            };
        }

        private static string Str(SqliteDataReader r, int i) { return r.IsDBNull(i) ? null : r.GetString(i); }

        private static CatalogValidationLevel ParseLevel(string value)
        {
            CatalogValidationLevel parsed;
            return Enum.TryParse(value, true, out parsed) ? parsed : CatalogValidationLevel.Unknown;
        }
        private static CatalogAvailability ParseAvailability(string value)
        {
            CatalogAvailability parsed;
            return Enum.TryParse(value, true, out parsed) ? parsed : CatalogAvailability.Unknown;
        }
        private static CatalogRelationType ParseRelation(string value)
        {
            CatalogRelationType parsed;
            return Enum.TryParse(value, true, out parsed) ? parsed : CatalogRelationType.Related;
        }

        private static void Bind(SqliteCommand cmd, IEnumerable<KeyValuePair<string, object>> args)
        {
            foreach (var a in args) cmd.Parameters.AddWithValue(a.Key, a.Value ?? DBNull.Value);
        }

        private object Scalar(string sql)
        {
            using (SqliteCommand cmd = _connection.CreateCommand())
            {
                cmd.CommandText = sql;
                object v = cmd.ExecuteScalar();
                return v == null || v == DBNull.Value ? null : v;
            }
        }

        private static SqliteConnection Open(string path)
        {
            var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = true }.ToString());
            c.Open();
            Exec(c, "PRAGMA journal_mode=WAL");
            Exec(c, "PRAGMA synchronous=NORMAL");
            Exec(c, "PRAGMA temp_store=MEMORY");
            Exec(c, "PRAGMA cache_size=-65536");
            Exec(c, "PRAGMA busy_timeout=5000");
            Exec(c, "PRAGMA foreign_keys=ON");
            return c;
        }

        private static void Exec(SqliteConnection c, string sql)
        {
            using (SqliteCommand cmd = c.CreateCommand()) { cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
        }

        private static long Count(SqliteConnection c, string sql)
        {
            using (SqliteCommand cmd = c.CreateCommand()) { cmd.CommandText = sql; return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture); }
        }

        private static void DropFts(SqliteConnection c, string table)
        {
            foreach (string suffix in new[] { "_ai", "_ad", "_au" }) Exec(c, "DROP TRIGGER IF EXISTS " + table + suffix);
            Exec(c, "DROP TABLE IF EXISTS " + table);
        }

        private static void CreateFts(SqliteConnection c)
        {
            Exec(c, "CREATE VIRTUAL TABLE IF NOT EXISTS fts_unicode USING fts5(part_key_norm,filename_key_v1,manufacturer_norm,description_norm,content='catalog_records',content_rowid='rowid',tokenize='unicode61 remove_diacritics 2')");
            Exec(c, "CREATE VIRTUAL TABLE IF NOT EXISTS fts_trigram USING fts5(part_key_norm,filename_key_v1,content='catalog_records',content_rowid='rowid',tokenize='trigram case_sensitive 0')");
            Exec(c, @"CREATE TRIGGER IF NOT EXISTS fts_unicode_ai AFTER INSERT ON catalog_records BEGIN
                INSERT INTO fts_unicode(rowid,part_key_norm,filename_key_v1,manufacturer_norm,description_norm)
                VALUES(new.rowid,new.part_key_norm,new.filename_key_v1,new.manufacturer_norm,new.description_norm); END");
            Exec(c, @"CREATE TRIGGER IF NOT EXISTS fts_unicode_ad AFTER DELETE ON catalog_records BEGIN
                INSERT INTO fts_unicode(fts_unicode,rowid,part_key_norm,filename_key_v1,manufacturer_norm,description_norm)
                VALUES('delete',old.rowid,old.part_key_norm,old.filename_key_v1,old.manufacturer_norm,old.description_norm); END");
            Exec(c, @"CREATE TRIGGER IF NOT EXISTS fts_unicode_au AFTER UPDATE ON catalog_records BEGIN
                INSERT INTO fts_unicode(fts_unicode,rowid,part_key_norm,filename_key_v1,manufacturer_norm,description_norm)
                VALUES('delete',old.rowid,old.part_key_norm,old.filename_key_v1,old.manufacturer_norm,old.description_norm);
                INSERT INTO fts_unicode(rowid,part_key_norm,filename_key_v1,manufacturer_norm,description_norm)
                VALUES(new.rowid,new.part_key_norm,new.filename_key_v1,new.manufacturer_norm,new.description_norm); END");
            Exec(c, @"CREATE TRIGGER IF NOT EXISTS fts_trigram_ai AFTER INSERT ON catalog_records BEGIN
                INSERT INTO fts_trigram(rowid,part_key_norm,filename_key_v1) VALUES(new.rowid,new.part_key_norm,new.filename_key_v1); END");
            Exec(c, @"CREATE TRIGGER IF NOT EXISTS fts_trigram_ad AFTER DELETE ON catalog_records BEGIN
                INSERT INTO fts_trigram(fts_trigram,rowid,part_key_norm,filename_key_v1)
                VALUES('delete',old.rowid,old.part_key_norm,old.filename_key_v1); END");
            Exec(c, @"CREATE TRIGGER IF NOT EXISTS fts_trigram_au AFTER UPDATE ON catalog_records BEGIN
                INSERT INTO fts_trigram(fts_trigram,rowid,part_key_norm,filename_key_v1)
                VALUES('delete',old.rowid,old.part_key_norm,old.filename_key_v1);
                INSERT INTO fts_trigram(rowid,part_key_norm,filename_key_v1) VALUES(new.rowid,new.part_key_norm,new.filename_key_v1); END");
        }

        private static readonly string[] BaseSchema =
        {
            "CREATE TABLE IF NOT EXISTS catalog_meta(key TEXT PRIMARY KEY, value TEXT NOT NULL)",
            "CREATE TABLE IF NOT EXISTS catalog_state(id INTEGER PRIMARY KEY CHECK(id=1), snapshot_id TEXT NOT NULL DEFAULT '', previous_snapshot_id TEXT, data_watermark TEXT NOT NULL DEFAULT '', min_client_version TEXT NOT NULL DEFAULT '', is_stale INTEGER NOT NULL DEFAULT 1, last_success_utc TEXT)",
            "INSERT OR IGNORE INTO catalog_state(id) VALUES(1)",
            @"CREATE TABLE IF NOT EXISTS catalog_records(
                rowid INTEGER PRIMARY KEY,
                record_id TEXT NOT NULL UNIQUE,
                version_id TEXT NOT NULL,
                product_id TEXT NOT NULL,
                artifact_id TEXT NOT NULL,
                publication_id TEXT,
                sha256 TEXT NOT NULL CHECK(length(sha256)=64),
                size_bytes INTEGER NOT NULL CHECK(size_bytes>0),
                part_key TEXT NOT NULL,
                part_key_norm TEXT NOT NULL,
                filename TEXT NOT NULL,
                filename_key_v1 TEXT NOT NULL,
                manufacturer_id TEXT,
                manufacturer_name TEXT,
                manufacturer_norm TEXT,
                product_group_id TEXT,
                product_group_name TEXT,
                description TEXT,
                description_norm TEXT,
                ean TEXT,
                metadata_state TEXT NOT NULL DEFAULT 'MISSING',
                validation_level TEXT NOT NULL DEFAULT 'Unknown',
                validation_result TEXT,
                eplan_version_build TEXT,
                availability TEXT NOT NULL DEFAULT 'Unknown',
                download_capable INTEGER NOT NULL DEFAULT 0,
                is_current_selected INTEGER NOT NULL DEFAULT 0,
                selection_state TEXT,
                relation_type TEXT NOT NULL DEFAULT 'Related',
                is_conflict_hidden INTEGER NOT NULL DEFAULT 0,
                is_withdrawn INTEGER NOT NULL DEFAULT 0,
                withdrawn_reason TEXT,
                updated_at TEXT NOT NULL DEFAULT '')",
            "CREATE TABLE IF NOT EXISTS sync_cursor(stream_id TEXT PRIMARY KEY, cursor_value TEXT NOT NULL DEFAULT '', base_snapshot_id TEXT NOT NULL DEFAULT '', from_watermark TEXT NOT NULL DEFAULT '', to_watermark TEXT NOT NULL DEFAULT '', contract_version TEXT NOT NULL DEFAULT '', schema_version TEXT NOT NULL DEFAULT '', expires_at_utc TEXT)",
            "CREATE TABLE IF NOT EXISTS sync_delta(delta_id TEXT PRIMARY KEY, stream_id TEXT NOT NULL, batch_id TEXT NOT NULL, base_snapshot_id TEXT NOT NULL, from_watermark TEXT NOT NULL, to_watermark TEXT NOT NULL, payload_sha256 TEXT NOT NULL, event_count INTEGER NOT NULL, applied_at_utc TEXT NOT NULL, status TEXT NOT NULL, UNIQUE(stream_id,batch_id))",
            "CREATE TABLE IF NOT EXISTS sync_event_applied(event_id TEXT PRIMARY KEY, entity_type TEXT NOT NULL, entity_id TEXT NOT NULL, entity_revision INTEGER NOT NULL, applied_at_utc TEXT NOT NULL)",
            "CREATE TABLE IF NOT EXISTS download_history(id INTEGER PRIMARY KEY AUTOINCREMENT, version_id TEXT NOT NULL, sha256 TEXT NOT NULL, status TEXT NOT NULL, authorization_id TEXT NOT NULL DEFAULT '', requested_at_utc TEXT NOT NULL, completed_at_utc TEXT, error_code TEXT NOT NULL DEFAULT '')",
            "CREATE TABLE IF NOT EXISTS local_file_cache(sha256 TEXT PRIMARY KEY, file_path TEXT NOT NULL, size_bytes INTEGER NOT NULL, verified_at_utc TEXT NOT NULL, last_access_utc TEXT NOT NULL)"
        };

        private static readonly string[] Indexes =
        {
            "CREATE INDEX IF NOT EXISTS idx_records_part_norm ON catalog_records(part_key_norm)",
            "CREATE INDEX IF NOT EXISTS idx_records_filename_key ON catalog_records(filename_key_v1)",
            "CREATE INDEX IF NOT EXISTS idx_records_mfr_norm ON catalog_records(manufacturer_norm)",
            "CREATE INDEX IF NOT EXISTS idx_records_flags ON catalog_records(validation_level, availability, is_withdrawn, is_conflict_hidden)",
            "CREATE INDEX IF NOT EXISTS idx_records_keyset ON catalog_records(part_key_norm, record_id)",
            "CREATE INDEX IF NOT EXISTS idx_records_sha ON catalog_records(sha256)"
        };
    }
}
