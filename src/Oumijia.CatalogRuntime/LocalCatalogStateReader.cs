using System;
using Microsoft.Data.Sqlite;

namespace Oumijia.CatalogRuntime
{
    /// <summary>
    /// Reads the pinned snapshot identity from a verified local catalogue. Used only after the
    /// SnapshotBootstrapper has verified schema, generation, manifest SHA and every shard.
    /// </summary>
    public sealed class CatalogStateIdentity
    {
        public string SnapshotId { get; set; }
        public string DataWatermark { get; set; }
        public bool IsStale { get; set; }
    }

    public static class LocalCatalogStateReader
    {
        public static CatalogStateIdentity Read(string databasePath)
        {
            if (String.IsNullOrEmpty(databasePath) || !System.IO.File.Exists(databasePath)) return null;
            var builder = new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadOnly
            };
            using (var connection = new SqliteConnection(builder.ToString()))
            {
                connection.Open();
                using (var command = connection.CreateCommand())
                {
                    command.CommandText =
                        "SELECT snapshot_id, data_watermark, is_stale FROM catalog_state WHERE id=1";
                    using (var reader = command.ExecuteReader())
                    {
                        if (!reader.Read()) return null;
                        return new CatalogStateIdentity
                        {
                            SnapshotId = Convert.ToString(reader.GetValue(0)),
                            DataWatermark = Convert.ToString(reader.GetValue(1)),
                            IsStale = reader.GetInt64(2) != 0
                        };
                    }
                }
            }
        }
    }
}
