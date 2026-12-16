using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Oumijia.CatalogClient;

namespace Oumijia.CatalogRuntime.Tests
{
    /// <summary>Synthetic fixtures only: no real Worker, R2, License Key or customer data.</summary>
    internal static class Fixtures
    {
        internal static string Sha256Hex(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        internal static CatalogRecord Record(string versionId, byte[] edzBytes, string partKey)
        {
            string fileName = versionId + ".edz";
            return new CatalogRecord
            {
                CatalogRecordId = "REC-" + versionId,
                VersionId = versionId,
                ProductId = "P-" + versionId,
                ArtifactId = "A-" + versionId,
                PartKey = partKey,
                FileName = fileName,
                FilenameKeyV1 = FilenameIdentity.KeyV1(fileName),
                ManufacturerName = "Synthetic",
                Description = "Synthetic fixture for runtime integration",
                Sha256 = Sha256Hex(edzBytes),
                SizeBytes = edzBytes.Length,
                ValidationLevel = CatalogValidationLevel.SourceOriginal,
                Availability = CatalogAvailability.Available,
                DownloadCapable = true
            };
        }

        internal static string CreateCatalogDb(string path, CatalogRecord record)
        {
            var options = new CatalogProviderOptions { EnableTrigram = true };
            SqliteCatalogProvider.CreateDatabase(path, options, createFts: true);
            using (var provider = new SqliteCatalogProvider(path, options))
                provider.UpsertRecord(record);
            SqliteCatalogProvider.FinalizeIndexes(path);
            return path;
        }

        internal static string PayloadRef(int shardNumber)
        {
            return "pr1_" + shardNumber.ToString("D22", CultureInfo.InvariantCulture);
        }

        /// <summary>Creates a canonical ZIP shard containing one SQLite database.</summary>
        internal static byte[] MakeShard(string workDirectory, CatalogRecord record,
            out string sha256, out long sizeBytes)
        {
            string db = Path.Combine(workDirectory, "shard-" + Guid.NewGuid().ToString("N") + ".db");
            CreateCatalogDb(db, record);
            byte[] raw = File.ReadAllBytes(db);
            using (var stream = new MemoryStream())
            {
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
                {
                    ZipArchiveEntry entry = archive.CreateEntry("shard-00000.sqlite", CompressionLevel.Optimal);
                    using (var output = entry.Open()) output.Write(raw, 0, raw.Length);
                }
                byte[] result = stream.ToArray();
                sha256 = Sha256Hex(result);
                sizeBytes = result.Length;
                return result;
            }
        }

        internal static byte[] BuildManifest(string shardSha256, long shardSizeBytes, long rows,
            string minClientVersion = "1.0.0.0")
        {
            var b = new StringBuilder();
            b.Append("{\"schema_version\":3");
            b.Append(",\"contract_version\":\"m3-snapshot-v1\"");
            b.Append(",\"snapshot_id\":\"snapshot_runtime_integration\"");
            b.Append(",\"generation\":7");
            b.Append(",\"generated_at_utc\":\"2026-12-16T00:00:00Z\"");
            b.Append(",\"record_count\":").Append(rows.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"total_bytes\":").Append(shardSizeBytes.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"previous_snapshot_id\":null");
            b.Append(",\"min_client_version\":\"").Append(minClientVersion).Append('"');
            b.Append(",\"data_watermark\":\"w1_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\"");
            b.Append(",\"shards\":[{");
            b.Append("\"number\":0");
            b.Append(",\"sha256\":\"").Append(shardSha256).Append('"');
            b.Append(",\"size_bytes\":").Append(shardSizeBytes.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"row_count\":").Append(rows.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"codec\":\"zip-deflate\"");
            b.Append(",\"payload_ref\":\"").Append(PayloadRef(0)).Append("\"}");
            b.Append("]}");
            return Encoding.UTF8.GetBytes(b.ToString());
        }
    }
}
