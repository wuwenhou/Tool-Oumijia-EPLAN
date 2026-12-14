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


    internal sealed class SnapshotManifestJsonScanner
    {
        private const int MaxDepth = 32;
        private readonly string _source;
        private readonly JavaScriptSerializer _serializer = new JavaScriptSerializer { MaxJsonLength = 2 * 1024 * 1024, RecursionLimit = 32 };
        private int _position;
        public List<string> RootProperties { get; private set; }
        public List<List<string>> ShardPropertySets { get; private set; }

        public SnapshotManifestJsonScanner(string source)
        {
            _source = source ?? throw new ArgumentNullException("source");
            ShardPropertySets = new List<List<string>>();
        }

        public void Validate()
        {
            ParseValue(0);
            if (_position != _source.Length) Fail("Manifest contains trailing JSON content.");
        }

        private void ParseValue(int depth)
        {
            if (depth > MaxDepth) Fail("Manifest JSON exceeds the maximum nesting depth.");
            char c = Peek();
            if (c == '"') { ParseStringToken(); return; }
            if (c == '{') { ParseObject(depth); return; }
            if (c == '[') { ParseArray(depth); return; }
            if (c == '-' || (c >= '0' && c <= '9')) { ParseInteger(); return; }
            if (MatchLiteral("true") || MatchLiteral("false") || MatchLiteral("null")) return;
            Fail("Manifest contains invalid JSON value syntax.");
        }

        private void ParseObject(int depth)
        {
            Expect('{');
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var ordered = new List<string>();
            if (Peek() == '}') { Expect('}'); CaptureObjectOrder(depth, ordered); return; }
            while (true)
            {
                if (Peek() != '"') Fail("Manifest object property name must be a JSON string.");
                string key = DecodeString(ParseStringToken());
                if (!seen.Add(key)) Fail("Manifest contains duplicate property: " + key + ".");
                ordered.Add(key);
                Expect(':');
                ParseValue(depth + 1);
                if (Peek() == '}') { Expect('}'); CaptureObjectOrder(depth, ordered); return; }
                Expect(',');
            }
        }

        private void CaptureObjectOrder(int depth, List<string> ordered)
        {
            if (depth == 0) RootProperties = ordered;
            else if (depth == 2) ShardPropertySets.Add(ordered);
        }

        private void ParseArray(int depth)
        {
            Expect('[');
            if (Peek() == ']') { Expect(']'); return; }
            while (true)
            {
                ParseValue(depth + 1);
                if (Peek() == ']') { Expect(']'); return; }
                Expect(',');
            }
        }

        private void ParseInteger()
        {
            int start = _position;
            if (Peek() == '-') _position++;
            if (_position >= _source.Length) Fail("Manifest contains an invalid JSON number.");
            if (_source[_position] == '0')
            {
                _position++;
                if (_position < _source.Length && _source[_position] >= '0' && _source[_position] <= '9')
                    Fail("Manifest contains a non-canonical JSON integer.");
            }
            else
            {
                if (_source[_position] < '1' || _source[_position] > '9') Fail("Manifest contains an invalid JSON number.");
                while (_position < _source.Length && _source[_position] >= '0' && _source[_position] <= '9') _position++;
            }
            if (_position < _source.Length && (_source[_position] == '.' || _source[_position] == 'e' || _source[_position] == 'E'))
                Fail("Manifest numeric fields must use integer notation (no fractions or exponents).");
            if (_position == start) Fail("Manifest contains an invalid JSON number.");
        }

        private string ParseStringToken()
        {
            int start = _position;
            Expect('"');
            while (_position < _source.Length)
            {
                char c = _source[_position++];
                if (c == '"') return _source.Substring(start, _position - start);
                if (c < 0x20) Fail("Manifest contains an unescaped control character in a JSON string.");
                if (c == '\\')
                {
                    if (_position >= _source.Length) Fail("Manifest contains an incomplete JSON escape.");
                    char escape = _source[_position++];
                    if (escape == 'u')
                    {
                        for (int i = 0; i < 4; i++)
                        {
                            if (_position >= _source.Length || !IsHex(_source[_position])) Fail("Manifest contains an invalid Unicode escape.");
                            _position++;
                        }
                    }
                    else if (escape != '"' && escape != '\\' && escape != '/' &&
                             escape != 'b' && escape != 'f' && escape != 'n' && escape != 'r' && escape != 't')
                        Fail("Manifest contains an invalid JSON escape.");
                }
            }
            Fail("Manifest contains an unterminated JSON string.");
            return null;
        }

        private string DecodeString(string token)
        {
            try { return _serializer.Deserialize<string>(token); }
            catch { Fail("Manifest contains an invalid JSON property name."); return null; }
        }

        private bool MatchLiteral(string literal)
        {
            if (_position + literal.Length > _source.Length) return false;
            if (String.CompareOrdinal(_source, _position, literal, 0, literal.Length) != 0) return false;
            _position += literal.Length;
            return true;
        }

        private char Peek()
        {
            if (_position >= _source.Length) Fail("Manifest contains incomplete JSON.");
            char c = _source[_position];
            if (Char.IsWhiteSpace(c)) Fail("Manifest must be compact JSON without insignificant whitespace.");
            return c;
        }

        private void Expect(char expected)
        {
            if (Peek() != expected) Fail("Manifest contains invalid JSON syntax; expected '" + expected + "'.");
            _position++;
        }

        private static bool IsHex(char c)
        {
            return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
        }

        private static void Fail(string message) { throw new CatalogException("MANIFEST_INVALID", message); }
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

        public const int MaxManifestBytes = 2 * 1024 * 1024;
        public const int MaxShardCount = 2048;
        public const int MaxJsonNestingDepth = 32;
        public const long MaxSafeJsonInteger = 9007199254740991L;

        public static SnapshotManifest Parse(byte[] jsonBytes, string expectedManifestSha256)
        {
            if (jsonBytes == null) throw new ArgumentNullException("jsonBytes");
            if (jsonBytes.Length > MaxManifestBytes)
                throw new CatalogException("MANIFEST_TOO_LARGE", "Manifest exceeds the 2 MiB candidate limit.");
            if (!IsLowerSha256(expectedManifestSha256))
                throw new CatalogException("MANIFEST_HASH_INVALID", "Trusted manifest SHA-256 must be 64 lowercase hexadecimal characters.");

            string actualSha;
            using (var sha = SHA256.Create())
                actualSha = BitConverter.ToString(sha.ComputeHash(jsonBytes)).Replace("-", "").ToLowerInvariant();
            if (!String.Equals(actualSha, expectedManifestSha256, StringComparison.Ordinal))
                throw new CatalogException("MANIFEST_HASH_MISMATCH", "Manifest SHA-256 does not match the exact received bytes.");

            string source;
            try { source = new UTF8Encoding(false, true).GetString(jsonBytes); }
            catch (DecoderFallbackException) { throw new CatalogException("MANIFEST_INVALID", "Manifest is not valid UTF-8."); }
            if (source.Length > 0 && source[0] == '\uFEFF')
                throw new CatalogException("MANIFEST_INVALID", "Manifest must not contain a UTF-8 BOM.");

            var scanner = new SnapshotManifestJsonScanner(source);
            scanner.Validate();

            var serializer = new JavaScriptSerializer { MaxJsonLength = MaxManifestBytes, RecursionLimit = MaxJsonNestingDepth };
            Dictionary<string, object> root;
            try { root = serializer.DeserializeObject(source) as Dictionary<string, object>; }
            catch (Exception ex) { throw new CatalogException("MANIFEST_INVALID", "Manifest JSON could not be parsed: " + ex.GetType().Name); }
            if (root == null) throw new CatalogException("MANIFEST_INVALID", "Manifest root must be an object.");

            string[] rootKeys = {
                "schema_version", "contract_version", "snapshot_id", "generation",
                "generated_at_utc", "record_count", "total_bytes", "previous_snapshot_id",
                "min_client_version", "data_watermark", "shards"
            };
            RequireExactKeys(root, rootKeys, "manifest");
            RequirePropertyOrder(scanner.RootProperties, rootKeys, "manifest");

            long schema = Integer(root, "schema_version", 1, Int32.MaxValue);
            if (schema != 3) throw new CatalogException("SCHEMA_UNSUPPORTED", "Only snapshot schema version 3 is supported.");
            long generation = Integer(root, "generation", 1, MaxSafeJsonInteger);
            long recordCount = Integer(root, "record_count", 0, MaxSafeJsonInteger);
            long totalBytes = Integer(root, "total_bytes", 0, MaxSafeJsonInteger);

            string contractVersion = RequiredString(root, "contract_version", 48);
            if (!System.Text.RegularExpressions.Regex.IsMatch(contractVersion, "^[A-Za-z0-9._-]{1,48}$"))
                throw new CatalogException("MANIFEST_INVALID", "contract_version contains invalid characters.");
            string snapshotId = RequiredString(root, "snapshot_id", 80);
            if (!System.Text.RegularExpressions.Regex.IsMatch(snapshotId, "^[A-Za-z0-9_-]{8,80}$"))
                throw new CatalogException("MANIFEST_INVALID", "snapshot_id has invalid format.");
            string generatedAt = RequiredString(root, "generated_at_utc", 20);
            DateTime timestamp;
            const string timestampFormat = "yyyy-MM-dd'T'HH:mm:ss'Z'";
            if (!DateTime.TryParseExact(generatedAt, timestampFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out timestamp) ||
                !String.Equals(timestamp.ToString(timestampFormat, CultureInfo.InvariantCulture), generatedAt, StringComparison.Ordinal))
                throw new CatalogException("MANIFEST_INVALID", "generated_at_utc must be a valid RFC3339 UTC second timestamp ending in Z.");

            string previousSnapshotId = NullableString(root, "previous_snapshot_id", 80);
            if (previousSnapshotId != null && !System.Text.RegularExpressions.Regex.IsMatch(previousSnapshotId, "^[A-Za-z0-9_-]{8,80}$"))
                throw new CatalogException("MANIFEST_INVALID", "previous_snapshot_id has invalid format.");
            string minClientVersion = RequiredString(root, "min_client_version", 64);
            CatalogClientVersion parsedMin;
            if (!CatalogClientVersion.TryParse(minClientVersion, out parsedMin))
                throw new CatalogException("MANIFEST_INVALID", "min_client_version is not canonical MAJOR.MINOR.PATCH.BUILD.");
            string dataWatermark = RequiredString(root, "data_watermark", 2048);
            if (!System.Text.RegularExpressions.Regex.IsMatch(dataWatermark, "^[A-Za-z0-9._~-]{16,2048}$") ||
                System.Text.RegularExpressions.Regex.IsMatch(dataWatermark, "^[0-9]+$"))
                throw new CatalogException("MANIFEST_INVALID", "data_watermark must be an opaque non-numeric token.");

            object rawShards;
            if (!root.TryGetValue("shards", out rawShards) || !(rawShards is object[]))
                throw new CatalogException("MANIFEST_INVALID", "shards must be an array.");
            object[] shardValues = (object[])rawShards;
            if (shardValues.Length == 0)
                throw new CatalogException("MANIFEST_INVALID", "Snapshot manifest must contain at least one shard.");
            if (shardValues.Length > MaxShardCount)
                throw new CatalogException("MANIFEST_INVALID", "shards exceeds the 2,048 descriptor candidate limit.");
            if (scanner.ShardPropertySets.Count != shardValues.Length)
                throw new CatalogException("MANIFEST_INVALID", "Shard object structure does not match the shards array.");

            string[] shardKeys = { "number", "sha256", "size_bytes", "row_count", "codec", "payload_ref" };
            var shards = new List<SnapshotShard>();
            long sumRows = 0, sumBytes = 0;
            for (int i = 0; i < shardValues.Length; i++)
            {
                Dictionary<string, object> shard = shardValues[i] as Dictionary<string, object>;
                if (shard == null) throw new CatalogException("MANIFEST_INVALID", "Each shard descriptor must be an object.");
                RequireExactKeys(shard, shardKeys, "shards[" + i + "]");
                RequirePropertyOrder(scanner.ShardPropertySets[i], shardKeys, "shards[" + i + "]");

                long number = Integer(shard, "number", 0, Int32.MaxValue);
                if (number != i) throw new CatalogException("MANIFEST_INVALID", "Shard numbers must be unique and contiguous from zero.");
                string sha = RequiredString(shard, "sha256", 64);
                if (!IsLowerSha256(sha)) throw new CatalogException("MANIFEST_INVALID", "Shard SHA-256 must be 64 lowercase hexadecimal characters.");
                long size = Integer(shard, "size_bytes", 0, MaxSafeJsonInteger);
                long rows = Integer(shard, "row_count", 0, MaxSafeJsonInteger);
                string codec = RequiredString(shard, "codec", 32);
                if (codec != "zip-deflate")
                    throw new CatalogException("CODEC_UNSUPPORTED", "Only zip-deflate is accepted by the snapshot wire manifest.");
                string payloadRef = RequiredString(shard, "payload_ref", 512);
                if (!System.Text.RegularExpressions.Regex.IsMatch(payloadRef, "^[A-Za-z0-9._~:/-]{1,512}$") ||
                    System.Text.RegularExpressions.Regex.IsMatch(payloadRef, "^[0-9]+$") ||
                    payloadRef.Contains("://") || payloadRef.IndexOfAny(new[] { '?', '#' }) >= 0)
                    throw new CatalogException("MANIFEST_INVALID", "payload_ref must be an opaque API reference, not a numeric sequence or URL/query/fragment.");

                try { sumRows = checked(sumRows + rows); sumBytes = checked(sumBytes + size); }
                catch (OverflowException) { throw new CatalogException("MANIFEST_INVALID", "Shard totals exceed Int64 bounds."); }
                if (sumRows > MaxSafeJsonInteger || sumBytes > MaxSafeJsonInteger)
                    throw new CatalogException("MANIFEST_INVALID", "Shard totals exceed the cross-language safe-integer range.");
                shards.Add(new SnapshotShard { Number = (int)number, Sha256 = sha, SizeBytes = size, RowCount = rows, Codec = codec, PayloadRef = payloadRef });
            }

            if (sumRows != recordCount) throw new CatalogException("ROW_COUNT_MISMATCH", "record_count must equal the sum of shard row_count values.");
            if (sumBytes != totalBytes) throw new CatalogException("SIZE_MISMATCH", "total_bytes must equal the sum of shard size_bytes values.");

            var manifest = new SnapshotManifest
            {
                SchemaVersion = schema.ToString(CultureInfo.InvariantCulture),
                ContractVersion = contractVersion, SnapshotId = snapshotId,
                Generation = generation.ToString(CultureInfo.InvariantCulture),
                GeneratedAtUtc = generatedAt, RecordCount = recordCount, TotalBytes = totalBytes,
                PreviousSnapshotId = previousSnapshotId, MinClientVersion = minClientVersion,
                DataWatermark = dataWatermark, Shards = shards
            };
            if (!String.Equals(SerializeCanonical(manifest), source, StringComparison.Ordinal))
                throw new CatalogException("MANIFEST_INVALID", "Manifest bytes do not match the fixed compact JSON property template.");
            return manifest;
        }

        private static void RequireExactKeys(Dictionary<string, object> values, string[] required, string field)
        {
            foreach (string key in values.Keys)
                if (!required.Contains(key, StringComparer.Ordinal))
                    throw new CatalogException("MANIFEST_INVALID", field + " contains unknown property: " + key + ".");
            foreach (string key in required)
                if (!values.ContainsKey(key))
                    throw new CatalogException("MANIFEST_INVALID", field + " is missing required property: " + key + ".");
        }

        private static void RequirePropertyOrder(List<string> actual, string[] expected, string field)
        {
            if (actual == null || actual.Count != expected.Length)
                throw new CatalogException("MANIFEST_INVALID", field + " has missing or extra properties.");
            for (int i = 0; i < expected.Length; i++)
                if (!String.Equals(actual[i], expected[i], StringComparison.Ordinal))
                    throw new CatalogException("MANIFEST_INVALID", field + " does not use the fixed canonical property order.");
        }

        private static long Integer(Dictionary<string, object> values, string key, long minimum, long maximum)
        {
            object value;
            if (!values.TryGetValue(key, out value) || (!(value is Int32) && !(value is Int64)))
                throw new CatalogException("MANIFEST_INVALID", key + " must be a JSON integer.");
            long number = Convert.ToInt64(value, CultureInfo.InvariantCulture);
            if (number < minimum || number > maximum)
                throw new CatalogException("MANIFEST_INVALID", key + " is outside the permitted integer range.");
            return number;
        }

        private static string RequiredString(Dictionary<string, object> values, string key, int maximumLength)
        {
            object value;
            if (!values.TryGetValue(key, out value) || !(value is string))
                throw new CatalogException("MANIFEST_INVALID", key + " must be a non-null JSON string.");
            string text = (string)value;
            if (text.Length == 0 || text.Length > maximumLength)
                throw new CatalogException("MANIFEST_INVALID", key + " must be a non-empty string of at most " + maximumLength + " characters.");
            return text;
        }

        private static string NullableString(Dictionary<string, object> values, string key, int maximumLength)
        {
            object value;
            if (!values.TryGetValue(key, out value))
                throw new CatalogException("MANIFEST_INVALID", key + " is missing.");
            if (value == null) return null;
            if (!(value is string) || ((string)value).Length == 0 || ((string)value).Length > maximumLength)
                throw new CatalogException("MANIFEST_INVALID", key + " must be null or a non-empty JSON string of at most " + maximumLength + " characters.");
            return (string)value;
        }

        private static bool IsLowerSha256(string value)
        {
            if (value == null || value.Length != 64) return false;
            foreach (char c in value)
                if (!((c >= '0' && c <= '9') || (c >= 'a' && c <= 'f'))) return false;
            return true;
        }

        private static string SerializeCanonical(SnapshotManifest manifest)
        {
            var b = new StringBuilder();
            b.Append("{\"schema_version\":").Append(manifest.SchemaVersion);
            b.Append(",\"contract_version\":").Append(Quote(manifest.ContractVersion));
            b.Append(",\"snapshot_id\":").Append(Quote(manifest.SnapshotId));
            b.Append(",\"generation\":").Append(manifest.Generation);
            b.Append(",\"generated_at_utc\":").Append(Quote(manifest.GeneratedAtUtc));
            b.Append(",\"record_count\":").Append(manifest.RecordCount.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"total_bytes\":").Append(manifest.TotalBytes.ToString(CultureInfo.InvariantCulture));
            b.Append(",\"previous_snapshot_id\":").Append(manifest.PreviousSnapshotId == null ? "null" : Quote(manifest.PreviousSnapshotId));
            b.Append(",\"min_client_version\":").Append(Quote(manifest.MinClientVersion));
            b.Append(",\"data_watermark\":").Append(Quote(manifest.DataWatermark));
            b.Append(",\"shards\":[");
            for (int i = 0; i < manifest.Shards.Count; i++)
            {
                if (i > 0) b.Append(',');
                SnapshotShard shard = manifest.Shards[i];
                b.Append("{\"number\":").Append(shard.Number.ToString(CultureInfo.InvariantCulture));
                b.Append(",\"sha256\":").Append(Quote(shard.Sha256));
                b.Append(",\"size_bytes\":").Append(shard.SizeBytes.ToString(CultureInfo.InvariantCulture));
                b.Append(",\"row_count\":").Append(shard.RowCount.ToString(CultureInfo.InvariantCulture));
                b.Append(",\"codec\":").Append(Quote(shard.Codec));
                b.Append(",\"payload_ref\":").Append(Quote(shard.PayloadRef)).Append('}');
            }
            b.Append("]}");
            return b.ToString();
        }

        private static string Quote(string value)
        {
            var b = new StringBuilder("\"");
            foreach (char c in value)
            {
                switch (c)
                {
                    case '"': b.Append("\\\""); break;
                    case '\\': b.Append("\\\\"); break;
                    case '\b': b.Append("\\b"); break;
                    case '\f': b.Append("\\f"); break;
                    case '\n': b.Append("\\n"); break;
                    case '\r': b.Append("\\r"); break;
                    case '\t': b.Append("\\t"); break;
                    default:
                        if (c < 0x20) b.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else b.Append(c);
                        break;
                }
            }
            return b.Append('"').ToString();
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
        /// <summary>Extracts the verified payload file into a SQLite database file.</summary>
        void Extract(string payloadPath, string destinationPath);
    }

    /// <summary>Legacy raw-deflate payload (single stream, no container metadata).</summary>
    public sealed class DeflateShardCodec : IShardCodec
    {
        public string Name { get { return "deflate"; } }
        public void Extract(string payloadPath, string destinationPath)
        {
            using (FileStream input = File.OpenRead(payloadPath))
            using (var deflate = new DeflateStream(input, CompressionMode.Decompress))
            using (FileStream output = File.Create(destinationPath))
                deflate.CopyTo(output);
        }
    }

    /// <summary>
    /// Canonical first-integration container: a ZIP archive with exactly one entry named
    /// <c>shard-NNNNN.sqlite</c>, compression method Deflate (8), no encryption.
    /// </summary>
    public sealed class ZipShardCodec : IShardCodec
    {
        public string Name { get { return "zip-deflate"; } }

        public void Extract(string payloadPath, string destinationPath)
        {
            Extract(payloadPath, destinationPath, null);
        }

        public void Extract(string payloadPath, string destinationPath, string expectedEntryName)
        {
            ValidateLocalHeader(payloadPath);
            using (FileStream input = File.OpenRead(payloadPath))
            using (var archive = new ZipArchive(input, ZipArchiveMode.Read, true))
            {
                if (archive.Entries.Count != 1)
                    throw new CatalogException("ZIP_ENTRY_COUNT", "Snapshot shard ZIP must contain exactly one entry.");
                ZipArchiveEntry entry = archive.Entries[0];
                string name = entry.FullName ?? "";
                if (name.Length == 0 || name.IndexOfAny(new[] { '/', '\\' }) >= 0 || name == "." || name == "..")
                    throw new CatalogException("ZIP_ENTRY_UNSAFE", "Snapshot shard ZIP entry name must be a plain file name.");
                if (!name.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase))
                    throw new CatalogException("ZIP_ENTRY_UNSAFE", "Snapshot shard ZIP entry must end with .sqlite.");
                if (!String.IsNullOrEmpty(expectedEntryName) && !String.Equals(name, expectedEntryName, StringComparison.Ordinal))
                    throw new CatalogException("ZIP_ENTRY_NAME_MISMATCH", "Snapshot shard ZIP entry name does not match the manifest shard number.");
                using (Stream entryStream = entry.Open())
                using (FileStream output = File.Create(destinationPath))
                    entryStream.CopyTo(output);
            }
        }

        private static void ValidateLocalHeader(string payloadPath)
        {
            byte[] header = new byte[30];
            using (FileStream input = File.OpenRead(payloadPath))
            {
                int read = input.Read(header, 0, header.Length);
                if (read != header.Length)
                    throw new CatalogException("ZIP_INVALID", "Snapshot shard is too short to be a ZIP archive.");
            }
            if (header[0] != 0x50 || header[1] != 0x4b || header[2] != 0x03 || header[3] != 0x04)
                throw new CatalogException("ZIP_INVALID", "Snapshot shard is not a ZIP archive.");
            int flags = header[6] | (header[7] << 8);
            int method = header[8] | (header[9] << 8);
            if ((flags & 1) != 0) throw new CatalogException("ZIP_ENCRYPTED", "Encrypted ZIP entries are not accepted.");
            if (method != 8) throw new CatalogException("ZIP_COMPRESSION_UNSUPPORTED", "Only Deflate (method 8) is accepted.");
        }
    }

    /// <summary>Zstandard is NOT assumed to work in the EPLAN runtime. It stays unverified until M3 gate.</summary>
    public sealed class ZstdShardCodec : IShardCodec
    {
        public string Name { get { return "zstd"; } }
        public void Extract(string payloadPath, string destinationPath)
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

        /// <summary>
        /// Fetches the manifest through a transport that supplies its trusted digest,
        /// validates the exact bytes, then installs the referenced shards.
        /// </summary>
        public SnapshotApplyResult ApplyLatest(ITrustedSnapshotTransport transport,
            SnapshotApplyOptions options, CancellationToken ct)
        {
            if (transport == null) throw new ArgumentNullException("transport");
            try
            {
                byte[] bytes = transport.GetManifestAsync(ct).GetAwaiter().GetResult();
                string expectedSha = transport.ManifestSha256;
                if (bytes == null || bytes.Length == 0)
                    return Result("MANIFEST_EMPTY", "The snapshot transport returned an empty manifest.");
                if (String.IsNullOrWhiteSpace(expectedSha))
                    return Result("MANIFEST_DIGEST_MISSING", "The snapshot transport did not provide a trusted manifest digest.");

                SnapshotManifest manifest = SnapshotManifest.Parse(bytes, expectedSha);
                var descriptor = new SnapshotDescriptor
                {
                    Manifest = manifest,
                    ManifestBytes = bytes,
                    ManifestSha256 = expectedSha
                };
                return Apply(descriptor, transport, options, ct);
            }
            catch (Exception ex)
            {
                return Result(ex is CatalogException ? ((CatalogException)ex).ErrorCode : "SNAPSHOT_FETCH_FAILED",
                    ex.GetType().Name + ": " + ex.Message);
            }
        }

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
                var idRanges = new List<string[]>();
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
                    var zipCodec = codec as ZipShardCodec;
                    if (zipCodec != null)
                    {
                        string expectedEntryName = "shard-" + shard.Number.ToString("D5", CultureInfo.InvariantCulture) + ".sqlite";
                        zipCodec.Extract(payload, shardDb, expectedEntryName);
                    }
                    else
                    {
                        codec.Extract(payload, shardDb);
                    }

                    long shardRows;
                    string shardMinId, shardMaxId;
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
                            shardMinId = Convert.ToString(Scalar(sc, "SELECT min(record_id) FROM catalog_records"));
                            shardMaxId = Convert.ToString(Scalar(sc, "SELECT max(record_id) FROM catalog_records"));
                        }
                    }
                    catch (Exception ex)
                    {
                        return Result("SHARD_INTEGRITY_FAILED", "Shard " + shard.Number + " is not a valid SQLite database: " + ex.Message);
                    }
                    if (shardRows != shard.RowCount)
                        return Result("SHARD_ROW_COUNT_MISMATCH", "Shard " + shard.Number + " rows " + shardRows + " != manifest " + shard.RowCount);
                    if (shardRows > 0) idRanges.Add(new[] { shardMinId, shardMaxId });

                    try
                    {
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
                    }
                    catch (SqliteException ex)
                    {
                        if (ex.Message.IndexOf("UNIQUE constraint failed: catalog_records.record_id", StringComparison.OrdinalIgnoreCase) >= 0)
                            return Result("SHARD_DUPLICATE_RECORD", "Shard " + shard.Number + " duplicates a record_id from another shard.");
                        return Result("SHARD_COPY_FAILED", "Shard " + shard.Number + " could not be copied: " + ex.Message);
                    }
                    totalRows += shardRows;
                }

                // Shard boundary contract: shards are disjoint ranges of record_id.
                var orderedRanges = idRanges.Where(r => !String.IsNullOrEmpty(r[0]))
                    .OrderBy(r => r[0], StringComparer.Ordinal).ToList();
                for (int i = 1; i < orderedRanges.Count; i++)
                {
                    if (String.CompareOrdinal(orderedRanges[i - 1][1], orderedRanges[i][0]) >= 0)
                        return Result("SHARD_BOUNDARY_OVERLAP", "Shard record_id ranges overlap: " +
                            orderedRanges[i - 1][0] + ".." + orderedRanges[i - 1][1] + " vs " +
                            orderedRanges[i][0] + ".." + orderedRanges[i][1]);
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
                ["zip-deflate"] = new ZipShardCodec(),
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
