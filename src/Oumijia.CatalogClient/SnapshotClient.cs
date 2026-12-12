using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Data.Sqlite;
using Oumijia.EdzReader.Catalog;

namespace Oumijia.CatalogClient
{
    public sealed class SnapshotShard
    {
        public int Number { get; set; }
        public string Sha256 { get; set; }
        public long SizeBytes { get; set; }
        public long RowCount { get; set; }
        public string Codec { get; set; }
        public string PayloadRef { get; set; }
    }

    public sealed class SnapshotManifest
    {
        public string SchemaVersion { get; set; }
        public string ContractVersion { get; set; }
        public string SnapshotId { get; set; }
        public string Generation { get; set; }
        public string GeneratedAtUtc { get; set; }
        public long RecordCount { get; set; }
        public long TotalBytes { get; set; }
        public string PreviousSnapshotId { get; set; }
        public string MinClientVersion { get; set; }
        public string DataWatermark { get; set; }
        public List<SnapshotShard> Shards { get; set; }

        public static SnapshotManifest Parse(byte[] jsonBytes)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            var root = (Dictionary<string, object>)serializer.DeserializeObject(Encoding.UTF8.GetString(jsonBytes));
            var manifest = new SnapshotManifest
            {
                SchemaVersion = Str(root, "schema_version"),
                ContractVersion = Str(root, "contract_version"),
                SnapshotId = Str(root, "snapshot_id"),
                Generation = Str(root, "generation"),
                GeneratedAtUtc = Str(root, "generated_at_utc"),
                RecordCount = Long(root, "record_count"),
                TotalBytes = Long(root, "total_bytes"),
                PreviousSnapshotId = Str(root, "previous_snapshot_id"),
                MinClientVersion = Str(root, "min_client_version"),
                DataWatermark = Str(root, "data_watermark"),
                Shards = new List<SnapshotShard>()
            };
            object rawShards;
            if (root.TryGetValue("shards", out rawShards) && rawShards is object[])
            {
                foreach (object raw in (object[])rawShards)
                {
                    var s = (Dictionary<string, object>)raw;
                    manifest.Shards.Add(new SnapshotShard
                    {
                        Number = Int(s, "number"),
                        Sha256 = Str(s, "sha256"),
                        SizeBytes = Long(s, "size_bytes"),
                        RowCount = Long(s, "row_count"),
                        Codec = Str(s, "codec"),
                        PayloadRef = Str(s, "payload_ref")
                    });
                }
            }
            return manifest;
        }

        private static string Str(Dictionary<string, object> d, string k)
        {
            object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : null;
        }
        private static int Int(Dictionary<string, object> d, string k)
        {
            object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToInt32(v, CultureInfo.InvariantCulture) : 0;
        }
        private static long Long(Dictionary<string, object> d, string k)
        {
            object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToInt64(v, CultureInfo.InvariantCulture) : 0L;
        }
    }

    public sealed class SnapshotDescriptor
    {
        public SnapshotManifest Manifest { get; set; }
        public byte[] ManifestBytes { get; set; }
        public string ManifestSha256 { get; set; }
    }

    public interface ISnapshotTransport
    {
        Task<byte[]> GetManifestAsync(CancellationToken ct);
        Task<Stream> OpenShardAsync(SnapshotShard shard, CancellationToken ct);
    }

    public interface IShardCodec
    {
        string Name { get; }
        Stream Decode(Stream input);
    }

    public sealed class DeflateShardCodec : IShardCodec
    {
        public string Name { get { return "deflate"; } }
        public Stream Decode(Stream input) { return new DeflateStream(input, CompressionMode.Decompress); }
    }

    /// <summary>Zstandard is NOT assumed to work in the EPLAN runtime. It stays unverified until M3 gate.</summary>
    public sealed class ZstdShardCodec : IShardCodec
    {
        public string Name { get { return "zstd"; } }
        public Stream Decode(Stream input)
        {
            throw new CatalogException("ZSTD_CODEC_NOT_VERIFIED",
                "Zstandard shard codec is not verified in the EPLAN runtime; use a supported fallback or complete the M3 codec gate.");
        }
    }

    public sealed class SnapshotApplyOptions
    {
        public string ActiveDatabasePath { get; set; }
        public string StagingDirectory { get; set; }
        /// <summary>Catalog client version (MAJOR.MINOR.PATCH.BUILD). Null means UNASSIGNED, which fails closed against a manifest minimum.</summary>
        public string ClientVersion { get; set; }
        public IReadOnlyDictionary<string, IShardCodec> Codecs { get; set; }
        public bool EnableDelta { get; set; }
    }

    public sealed class SnapshotApplyResult
    {
        public bool Applied { get; set; }
        public string ErrorCode { get; set; }
        public string Message { get; set; }
        public string SnapshotId { get; set; }
        public string StagingPath { get; set; }
        public string BackupPath { get; set; }
        public long RecordCount { get; set; }
    }

    /// <summary>
    /// Full snapshot bootstrap: manifest hash, client/schema compatibility, per-shard size/SHA/row-count,
    /// SQLite integrity, then atomic replacement of the active catalog. Interruption leaves the active DB usable.
    /// </summary>
    public sealed class SnapshotBootstrapper
    {
        public const string SupportedSchemaVersion = "3";

        public SnapshotApplyResult Apply(SnapshotDescriptor descriptor, ISnapshotTransport transport,
            SnapshotApplyOptions options, CancellationToken ct)
        {
            if (descriptor == null || descriptor.Manifest == null) throw new ArgumentNullException("descriptor");
            if (options == null || String.IsNullOrEmpty(options.ActiveDatabasePath))
                throw new ArgumentException("ActiveDatabasePath is required.", "options");

            SnapshotManifest manifest = descriptor.Manifest;
            string staging = null;
            bool applied = false;
            var tempFiles = new List<string>();
            try
            {
                // 1. Manifest hash and compatibility.
                string actualManifestHash = Sha256Hex(descriptor.ManifestBytes ?? Encoding.UTF8.GetBytes(""));
                if (!String.Equals(actualManifestHash, descriptor.ManifestSha256, StringComparison.OrdinalIgnoreCase))
                    return Result("MANIFEST_HASH_MISMATCH", "Manifest SHA-256 does not match the trusted descriptor.");
                if (!String.Equals(manifest.SchemaVersion, SupportedSchemaVersion, StringComparison.Ordinal))
                    return Result("SCHEMA_UNSUPPORTED", "Snapshot schema " + manifest.SchemaVersion + " is not supported.");
                if (!String.IsNullOrWhiteSpace(manifest.MinClientVersion))
                {
                    CatalogClientVersion minimum, client;
                    if (!CatalogClientVersion.TryParse(manifest.MinClientVersion, out minimum))
                        return Result("CLIENT_VERSION_INVALID", "Manifest minimum client version is invalid.");
                    if (String.IsNullOrWhiteSpace(options.ClientVersion) ||
                        !CatalogClientVersion.TryParse(options.ClientVersion, out client))
                        return Result("CLIENT_VERSION_UNSUPPORTED", "No assigned catalog client version; manifest requires " + manifest.MinClientVersion + ".");
                    if (client.CompareTo(minimum) < 0)
                        return Result("CLIENT_VERSION_UNSUPPORTED", "Client " + client + " is older than required " + minimum + ".");
                }
                if (String.IsNullOrWhiteSpace(manifest.SnapshotId) || String.IsNullOrWhiteSpace(manifest.DataWatermark))
                    return Result("MANIFEST_INVALID", "Snapshot id and data watermark are required.");
                if (manifest.Shards == null || manifest.Shards.Count == 0)
                    return Result("MANIFEST_INVALID", "Manifest has no shards.");
                if (manifest.Shards.Select(s => s.Number).Distinct().Count() != manifest.Shards.Count)
                    return Result("MANIFEST_INVALID", "Duplicate shard numbers.");
                foreach (SnapshotShard shard in manifest.Shards)
                {
                    if (shard.Sha256 == null || shard.Sha256.Length != 64 || shard.SizeBytes <= 0 || shard.RowCount < 0)
                        return Result("MANIFEST_INVALID", "Shard " + shard.Number + " has invalid size/hash/row count.");
                    if (Codec(options, shard.Codec) == null)
                        return Result("CODEC_UNSUPPORTED", "Shard codec is not supported: " + shard.Codec);
                }

                // 2. Stage a new database next to the active one (same volume).
                string activeDir = Path.GetDirectoryName(Path.GetFullPath(options.ActiveDatabasePath));
                string stagingDir = options.StagingDirectory ?? activeDir;
                Directory.CreateDirectory(stagingDir);
                if (!String.Equals(Path.GetPathRoot(Path.GetFullPath(stagingDir)),
                                   Path.GetPathRoot(Path.GetFullPath(options.ActiveDatabasePath)),
                                   StringComparison.OrdinalIgnoreCase))
                    return Result("STAGING_DIFFERENT_VOLUME", "Staging and active database must be on the same volume.");

                staging = Path.Combine(stagingDir, "catalog-staging-" + Guid.NewGuid().ToString("N") + ".db");
                SqliteCatalogProvider.CreateDatabase(staging, new CatalogProviderOptions(), createFts: false);

                long totalRows = 0;
                foreach (SnapshotShard shard in manifest.Shards.OrderBy(s => s.Number))
                {
                    ct.ThrowIfCancellationRequested();
                    string payload = staging + ".shard" + shard.Number + ".payload";
                    string shardDb = staging + ".shard" + shard.Number + ".db";
                    tempFiles.Add(payload);
                    tempFiles.Add(shardDb);

                    using (Stream input = transport.OpenShardAsync(shard, ct).GetAwaiter().GetResult())
                    using (FileStream output = File.Create(payload))
                        input.CopyTo(output);

                    var info = new FileInfo(payload);
                    string hash = Sha256File(payload);
                    if (info.Length != shard.SizeBytes || !String.Equals(hash, shard.Sha256, StringComparison.OrdinalIgnoreCase))
                        return Result("SHARD_HASH_MISMATCH", "Shard " + shard.Number + " size/SHA-256 mismatch.");

                    IShardCodec codec = Codec(options, shard.Codec);
                    using (FileStream compressed = File.OpenRead(payload))
                    using (Stream decoded = codec.Decode(compressed))
                    using (FileStream shardOut = File.Create(shardDb))
                        decoded.CopyTo(shardOut);

                    long shardRows;
                    try
                    {
                        using (var sc = new SqliteConnection(new SqliteConnectionStringBuilder
                        { DataSource = shardDb, Mode = SqliteOpenMode.ReadOnly }.ToString()))
                        {
                            sc.Open();
                            string integrity = Convert.ToString(Scalar(sc, "PRAGMA integrity_check"));
                            if (integrity != "ok")
                                return Result("SHARD_INTEGRITY_FAILED", "Shard " + shard.Number + " is not a valid SQLite database: " + integrity);
                            if (Count(sc, "SELECT count(*) FROM sqlite_master WHERE name='catalog_records'") == 0)
                                return Result("SHARD_SCHEMA_INVALID", "Shard " + shard.Number + " has no catalog_records table.");
                            shardRows = Convert.ToInt64(Scalar(sc, "SELECT count(*) FROM catalog_records"), CultureInfo.InvariantCulture);
                        }
                    }
                    catch (Exception ex)
                    {
                        return Result("SHARD_INTEGRITY_FAILED", "Shard " + shard.Number + " is not a valid SQLite database: " + ex.Message);
                    }
                    if (shardRows != shard.RowCount)
                        return Result("SHARD_ROW_COUNT_MISMATCH", "Shard " + shard.Number + " rows " + shardRows + " != manifest " + shard.RowCount);

                    using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = staging, Pooling = true }.ToString()))
                    {
                        c.Open();
                        Exec(c, "PRAGMA foreign_keys=OFF");
                        using (var cmd = c.CreateCommand())
                        {
                            cmd.CommandText = "ATTACH DATABASE $p AS shard";
                            cmd.Parameters.AddWithValue("$p", shardDb);
                            cmd.ExecuteNonQuery();
                            cmd.CommandText = "INSERT INTO catalog_records (" + SnapshotColumns + ") SELECT " + SnapshotColumns + " FROM shard.catalog_records";
                            cmd.ExecuteNonQuery();
                            cmd.CommandText = "DETACH DATABASE shard";
                            cmd.ExecuteNonQuery();
                        }
                    }
                    totalRows += shardRows;
                }

                if (totalRows != manifest.RecordCount)
                    return Result("TOTAL_ROW_COUNT_MISMATCH", "Total rows " + totalRows + " != manifest " + manifest.RecordCount);

                // 3. Finalize indexes/FTS and validate integrity before activation.
                SqliteCatalogProvider.FinalizeIndexes(staging);
                using (var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = staging, Pooling = true }.ToString()))
                {
                    c.Open();
                    string integrity = Convert.ToString(Scalar(c, "PRAGMA integrity_check"));
                    if (integrity != "ok") return Result("SQLITE_INTEGRITY_FAILED", "Staged database integrity: " + integrity);
                    long rows = Convert.ToInt64(Scalar(c, "SELECT count(*) FROM catalog_records"), CultureInfo.InvariantCulture);
                    if (rows != manifest.RecordCount) return Result("TOTAL_ROW_COUNT_MISMATCH", "Staged rows " + rows + " != manifest " + manifest.RecordCount);
                    using (var cmd = c.CreateCommand())
                    {
                        cmd.CommandText = "UPDATE catalog_state SET snapshot_id=$s,previous_snapshot_id=$p,data_watermark=$w,min_client_version=$m,is_stale=0,last_success_utc=$t WHERE id=1";
                        cmd.Parameters.AddWithValue("$s", manifest.SnapshotId);
                        cmd.Parameters.AddWithValue("$p", (object)manifest.PreviousSnapshotId ?? DBNull.Value);
                        cmd.Parameters.AddWithValue("$w", manifest.DataWatermark);
                        cmd.Parameters.AddWithValue("$m", manifest.MinClientVersion ?? "");
                        cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("o"));
                        cmd.ExecuteNonQuery();
                    }
                }
                SqliteConnection.ClearAllPools();

                // 4. Atomic replacement; the old DB is kept as backup.
                string backup = null;
                SqliteConnection.ClearAllPools();
                try
                {
                    if (File.Exists(options.ActiveDatabasePath))
                    {
                        backup = options.ActiveDatabasePath + ".backup-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss");
                        File.Replace(staging, options.ActiveDatabasePath, backup, true);
                    }
                    else File.Move(staging, options.ActiveDatabasePath);
                }
                catch (Exception ex)
                {
                    return new SnapshotApplyResult
                    {
                        Applied = false, ErrorCode = "SWAP_FAILED",
                        Message = "Atomic replacement failed; the active catalog is unchanged. " + ex.GetType().Name + ": " + ex.Message,
                        SnapshotId = manifest.SnapshotId, StagingPath = staging
                    };
                }

                applied = true;
                return new SnapshotApplyResult
                {
                    Applied = true, SnapshotId = manifest.SnapshotId, RecordCount = manifest.RecordCount,
                    BackupPath = backup, StagingPath = staging
                };
            }
            catch (Exception ex)
            {
                return new SnapshotApplyResult
                {
                    Applied = false, ErrorCode = ex is CatalogException ? ((CatalogException)ex).ErrorCode : "SNAPSHOT_FAILED",
                    Message = ex.GetType().Name + ": " + ex.Message, StagingPath = staging
                };
            }
            finally
            {
                // Release pooled native handles before deleting temp/staging files.
                SqliteConnection.ClearAllPools();
                foreach (string f in tempFiles)
                    try { if (File.Exists(f)) File.Delete(f); } catch { }
                // A failed staging DB is removed; the active DB was never touched.
                if (!applied && staging != null)
                    try { if (File.Exists(staging)) File.Delete(staging); } catch { }
            }
        }

        private SnapshotApplyResult Result(string code, string message)
        {
            return new SnapshotApplyResult { Applied = false, ErrorCode = code, Message = message };
        }

        private static IShardCodec Codec(SnapshotApplyOptions options, string name)
        {
            var codecs = options.Codecs ?? DefaultCodecs();
            IShardCodec codec;
            return codecs.TryGetValue(name ?? "", out codec) ? codec : null;
        }

        public static IReadOnlyDictionary<string, IShardCodec> DefaultCodecs()
        {
            return new Dictionary<string, IShardCodec>(StringComparer.OrdinalIgnoreCase)
            {
                ["deflate"] = new DeflateShardCodec(),
                ["zstd"] = new ZstdShardCodec()
            };
        }

        private const string SnapshotColumns =
            "record_id,version_id,product_id,artifact_id,publication_id,sha256,size_bytes,part_key,part_key_norm," +
            "filename,filename_key_v1,manufacturer_id,manufacturer_name,manufacturer_norm,product_group_id," +
            "product_group_name,description,description_norm,ean,metadata_state,validation_level,validation_result," +
            "eplan_version_build,availability,download_capable,is_current_selected,selection_state," +
            "relation_type,is_conflict_hidden,is_withdrawn,withdrawn_reason,updated_at";

        public static string Sha256File(string path)
        {
            using (FileStream s = File.OpenRead(path))
            using (var h = SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
        }

        public static string Sha256Hex(byte[] bytes)
        {
            using (var h = SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        private static void Exec(SqliteConnection c, string sql)
        {
            using (SqliteCommand cmd = c.CreateCommand()) { cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
        }

        private static object Scalar(SqliteConnection c, string sql)
        {
            using (SqliteCommand cmd = c.CreateCommand())
            {
                cmd.CommandText = sql;
                object v = cmd.ExecuteScalar();
                return v ?? DBNull.Value;
            }
        }

        private static long Count(SqliteConnection c, string sql)
        {
            return Convert.ToInt64(Scalar(c, sql), CultureInfo.InvariantCulture);
        }
    }
}
