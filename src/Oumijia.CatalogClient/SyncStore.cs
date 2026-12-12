using System;
using System.Collections.Generic;
using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Oumijia.CatalogClient
{
    public sealed class SyncCursor
    {
        public string StreamId { get; set; }
        public string CursorValue { get; set; }        // opaque; stored verbatim
        public string BaseSnapshotId { get; set; }
        public string FromWatermark { get; set; }
        public string ToWatermark { get; set; }
        public string ContractVersion { get; set; }
        public string SchemaVersion { get; set; }
        public DateTime? ExpiresAtUtc { get; set; }
    }

    public enum CursorValidationStatus { Ok, Missing, Expired, SchemaMismatch, ContractMismatch, SnapshotMismatch }

    public sealed class SyncCursorStore
    {
        private readonly string _dbPath;

        public SyncCursorStore(string databasePath)
        {
            if (!System.IO.File.Exists(databasePath)) throw new CatalogException("DB_NOT_FOUND", "Catalog database not found.");
            _dbPath = databasePath;
        }

        public void Save(SyncCursor cursor)
        {
            if (cursor == null) throw new ArgumentNullException("cursor");
            using (SqliteConnection c = Open())
            using (SqliteCommand cmd = c.CreateCommand())
            {
                cmd.CommandText = @"INSERT OR REPLACE INTO sync_cursor
                    (stream_id,cursor_value,base_snapshot_id,from_watermark,to_watermark,contract_version,schema_version,expires_at_utc)
                    VALUES($s,$c,$b,$f,$t,$cv,$sv,$e)";
                cmd.Parameters.AddWithValue("$s", cursor.StreamId);
                cmd.Parameters.AddWithValue("$c", cursor.CursorValue ?? "");
                cmd.Parameters.AddWithValue("$b", cursor.BaseSnapshotId ?? "");
                cmd.Parameters.AddWithValue("$f", cursor.FromWatermark ?? "");
                cmd.Parameters.AddWithValue("$t", cursor.ToWatermark ?? "");
                cmd.Parameters.AddWithValue("$cv", cursor.ContractVersion ?? "");
                cmd.Parameters.AddWithValue("$sv", cursor.SchemaVersion ?? "");
                cmd.Parameters.AddWithValue("$e", cursor.ExpiresAtUtc.HasValue ? (object)cursor.ExpiresAtUtc.Value.ToString("o") : DBNull.Value);
                cmd.ExecuteNonQuery();
            }
        }

        public SyncCursor Load(string streamId)
        {
            using (SqliteConnection c = Open())
            using (SqliteCommand cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT * FROM sync_cursor WHERE stream_id=$s";
                cmd.Parameters.AddWithValue("$s", streamId);
                using (SqliteDataReader r = cmd.ExecuteReader())
                {
                    if (!r.Read()) return null;
                    DateTime parsed;
                    string expires = r.IsDBNull(7) ? null : r.GetString(7);
                    return new SyncCursor
                    {
                        StreamId = r.GetString(0),
                        CursorValue = r.GetString(1),
                        BaseSnapshotId = r.GetString(2),
                        FromWatermark = r.GetString(3),
                        ToWatermark = r.GetString(4),
                        ContractVersion = r.GetString(5),
                        SchemaVersion = r.GetString(6),
                        ExpiresAtUtc = expires != null && DateTime.TryParse(expires, CultureInfo.InvariantCulture,
                            DateTimeStyles.RoundtripKind, out parsed) ? parsed : (DateTime?)null
                    };
                }
            }
        }

        public CursorValidationStatus Validate(SyncCursor cursor, string currentContract, string currentSchema,
            string currentSnapshotId, DateTime nowUtc)
        {
            if (cursor == null) return CursorValidationStatus.Missing;
            if (cursor.ExpiresAtUtc.HasValue && cursor.ExpiresAtUtc.Value <= nowUtc) return CursorValidationStatus.Expired;
            if (!String.Equals(cursor.SchemaVersion, currentSchema, StringComparison.Ordinal)) return CursorValidationStatus.SchemaMismatch;
            if (!String.Equals(cursor.ContractVersion, currentContract, StringComparison.Ordinal)) return CursorValidationStatus.ContractMismatch;
            if (!String.IsNullOrEmpty(currentSnapshotId) &&
                !String.Equals(cursor.BaseSnapshotId, currentSnapshotId, StringComparison.Ordinal))
                return CursorValidationStatus.SnapshotMismatch;
            return CursorValidationStatus.Ok;
        }

        private SqliteConnection Open()
        {
            var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _dbPath, Pooling = true }.ToString());
            c.Open();
            return c;
        }
    }

    public sealed class DeltaEvent
    {
        public string EventId { get; set; }
        public string EntityType { get; set; }
        public string EntityId { get; set; }
        public long EntityRevision { get; set; }
        public string Operation { get; set; }              // UPSERT | TOMBSTONE
        public string ReasonCode { get; set; }
        public Dictionary<string, string> Fields { get; set; } // allow-listed columns only
    }

    public sealed class DeltaBatch
    {
        public string BatchId { get; set; }
        public string BaseSnapshotId { get; set; }
        public string FromWatermark { get; set; }
        public string ToWatermark { get; set; }
        public string PayloadSha256 { get; set; }
        public string NextCursor { get; set; }
        public List<DeltaEvent> Events { get; set; }
    }

    public enum DeltaApplyStatus { Disabled, Applied, Replay, BaseMismatch }

    public sealed class DeltaApplyResult
    {
        public DeltaApplyStatus Status { get; set; }
        public int Applied { get; set; }
        public int Skipped { get; set; }
        public string Message { get; set; }
    }

    /// <summary>
    /// Delta application is disabled by default. When explicitly enabled in a test only,
    /// it enforces base snapshot/watermark binding, event id + revision idempotency and tombstones.
    /// </summary>
    public sealed class DeltaApplier
    {
        private static readonly HashSet<string> AllowedFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "description", "availability", "download_capable", "validation_level",
            "validation_result", "eplan_version_build"
        };

        private readonly string _dbPath;
        private readonly bool _enabled;

        public DeltaApplier(string databasePath, bool enabled)
        {
            _dbPath = databasePath;
            _enabled = enabled;
        }

        public DeltaApplyResult Apply(DeltaBatch batch, SyncCursor cursor)
        {
            if (!_enabled) return new DeltaApplyResult { Status = DeltaApplyStatus.Disabled, Message = "Delta disabled by default." };
            if (batch == null || cursor == null) throw new ArgumentNullException();
            if (!String.Equals(cursor.BaseSnapshotId, batch.BaseSnapshotId, StringComparison.Ordinal) ||
                !String.Equals(cursor.ToWatermark, batch.FromWatermark, StringComparison.Ordinal))
                return new DeltaApplyResult { Status = DeltaApplyStatus.BaseMismatch, Message = "Cursor/base snapshot or watermark mismatch." };

            int applied = 0, skipped = 0;
            using (SqliteConnection c = Open())
            {
                bool replay = Count(c, "SELECT count(*) FROM sync_delta WHERE stream_id=$s AND batch_id=$b",
                    ("$s", cursor.StreamId), ("$b", batch.BatchId)) > 0;
                if (replay) return new DeltaApplyResult { Status = DeltaApplyStatus.Replay, Message = "Batch already applied." };

                using (SqliteTransaction tx = c.BeginTransaction())
                {
                    foreach (DeltaEvent ev in batch.Events ?? new List<DeltaEvent>())
                    {
                        if (Count(c, "SELECT count(*) FROM sync_event_applied WHERE event_id=$e", ("$e", ev.EventId)) > 0)
                        { skipped++; continue; }
                        long maxRevision = Convert.ToInt64(Scalar(c,
                            "SELECT COALESCE(MAX(entity_revision),-1) FROM sync_event_applied WHERE entity_type=$t AND entity_id=$i",
                            ("$t", ev.EntityType), ("$i", ev.EntityId)), CultureInfo.InvariantCulture);
                        if (ev.EntityRevision <= maxRevision) { skipped++; continue; }

                        if (String.Equals(ev.Operation, "TOMBSTONE", StringComparison.OrdinalIgnoreCase))
                        {
                            using (SqliteCommand cmd = c.CreateCommand())
                            {
                                cmd.Transaction = tx;
                                cmd.CommandText = "UPDATE catalog_records SET is_withdrawn=1,withdrawn_reason=$r,availability='Unavailable',download_capable=0 WHERE record_id=$id";
                                cmd.Parameters.AddWithValue("$r", ev.ReasonCode ?? "TOMBSTONE");
                                cmd.Parameters.AddWithValue("$id", ev.EntityId);
                                cmd.ExecuteNonQuery();
                            }
                        }
                        else
                        {
                            var sets = new List<string>();
                            using (SqliteCommand cmd = c.CreateCommand())
                            {
                                cmd.Transaction = tx;
                                foreach (var kv in ev.Fields ?? new Dictionary<string, string>())
                                {
                                    if (!AllowedFields.Contains(kv.Key)) continue;
                                    string p = "$f" + sets.Count;
                                    sets.Add(kv.Key + "=" + p);
                                    cmd.Parameters.AddWithValue(p, kv.Value ?? "");
                                }
                                if (sets.Count == 0) { skipped++; continue; }
                                cmd.CommandText = "UPDATE catalog_records SET " + String.Join(",", sets.ToArray()) + " WHERE record_id=$id";
                                cmd.Parameters.AddWithValue("$id", ev.EntityId);
                                cmd.ExecuteNonQuery();
                            }
                        }
                        using (SqliteCommand cmd = c.CreateCommand())
                        {
                            cmd.Transaction = tx;
                            cmd.CommandText = "INSERT INTO sync_event_applied VALUES($e,$t,$i,$r,$at)";
                            cmd.Parameters.AddWithValue("$e", ev.EventId);
                            cmd.Parameters.AddWithValue("$t", ev.EntityType);
                            cmd.Parameters.AddWithValue("$i", ev.EntityId);
                            cmd.Parameters.AddWithValue("$r", ev.EntityRevision);
                            cmd.Parameters.AddWithValue("$at", DateTime.UtcNow.ToString("o"));
                            cmd.ExecuteNonQuery();
                        }
                        applied++;
                    }

                    using (SqliteCommand cmd = c.CreateCommand())
                    {
                        cmd.Transaction = tx;
                        cmd.CommandText = "UPDATE sync_cursor SET cursor_value=$c, from_watermark=$f, to_watermark=$t WHERE stream_id=$s";
                        cmd.Parameters.AddWithValue("$c", batch.NextCursor ?? cursor.CursorValue);
                        cmd.Parameters.AddWithValue("$f", batch.FromWatermark);
                        cmd.Parameters.AddWithValue("$t", batch.ToWatermark);
                        cmd.Parameters.AddWithValue("$s", cursor.StreamId);
                        cmd.ExecuteNonQuery();
                        cmd.CommandText = "INSERT INTO sync_delta VALUES($d,$s,$b,$bs,$f,$t,$h,$n,$at,'applied')";
                        cmd.Parameters.AddWithValue("$d", Guid.NewGuid().ToString("N"));
                        cmd.Parameters.AddWithValue("$b", batch.BatchId);
                        cmd.Parameters.AddWithValue("$bs", batch.BaseSnapshotId);
                        cmd.Parameters.AddWithValue("$h", batch.PayloadSha256 ?? "");
                        cmd.Parameters.AddWithValue("$n", (batch.Events ?? new List<DeltaEvent>()).Count);
                        cmd.Parameters.AddWithValue("$at", DateTime.UtcNow.ToString("o"));
                        cmd.ExecuteNonQuery();
                    }
                    tx.Commit();
                }
            }
            return new DeltaApplyResult { Status = DeltaApplyStatus.Applied, Applied = applied, Skipped = skipped };
        }

        private SqliteConnection Open()
        {
            var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _dbPath, Pooling = true }.ToString());
            c.Open();
            Exec(c, "PRAGMA foreign_keys=ON");
            return c;
        }

        private static void Exec(SqliteConnection c, string sql)
        {
            using (SqliteCommand cmd = c.CreateCommand()) { cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
        }

        private static object Scalar(SqliteConnection c, string sql, params (string, object)[] args)
        {
            using (SqliteCommand cmd = c.CreateCommand())
            {
                cmd.CommandText = sql;
                foreach (var a in args) cmd.Parameters.AddWithValue(a.Item1, a.Item2 ?? DBNull.Value);
                object v = cmd.ExecuteScalar();
                return v == null || v == DBNull.Value ? 0 : v;
            }
        }

        private static long Count(SqliteConnection c, string sql, params (string, object)[] args)
        {
            return Convert.ToInt64(Scalar(c, sql, args), CultureInfo.InvariantCulture);
        }
    }
}
