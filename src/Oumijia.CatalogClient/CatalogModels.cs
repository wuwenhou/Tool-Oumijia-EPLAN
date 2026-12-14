using System;
using System.Collections.Generic;
using System.Text;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Globalization;
using System.Web.Script.Serialization;

namespace Oumijia.CatalogClient
{
    public enum CatalogValidationLevel
    {
        Unknown = 0,
        SourceOriginal = 1,
        GeneratedUnverified = 2,
        StructuralOnly = 3,
        EplanApproved = 4
    }

    public enum CatalogAvailability
    {
        Unknown = 0,
        Available = 1,
        PendingCache = 2,
        Unavailable = 3
    }

    public enum CatalogRelationType
    {
        Primary = 1,
        Related = 2
    }

    /// <summary>One locally searchable catalog record: one artifact version for one linked product.</summary>
    public sealed class CatalogRecord
    {
        public string CatalogRecordId { get; set; }
        public string VersionId { get; set; }
        public string ProductId { get; set; }
        public string ArtifactId { get; set; }
        public string PublicationId { get; set; }
        public string PartKey { get; set; }
        public string PartKeyNorm { get; set; }
        public string FileName { get; set; }
        public string FilenameKeyV1 { get; set; }
        public string ManufacturerId { get; set; }
        public string ManufacturerName { get; set; }
        public string ManufacturerNorm { get; set; }
        public string ProductGroupId { get; set; }
        public string ProductGroupName { get; set; }
        public string Description { get; set; }
        public string Ean { get; set; }
        public string MetadataState { get; set; }
        public CatalogValidationLevel ValidationLevel { get; set; }
        public string ValidationResult { get; set; }
        public string EplanVersionBuild { get; set; }
        public CatalogAvailability Availability { get; set; }
        public bool DownloadCapable { get; set; }
        public bool IsCurrentSelected { get; set; }
        public string SelectionState { get; set; }
        public string Sha256 { get; set; }
        public long SizeBytes { get; set; }
        public CatalogRelationType RelationType { get; set; }
        public bool IsConflictHidden { get; set; }
        public bool IsWithdrawn { get; set; }
    }

    /// <summary>Bounded, parameterized search request. No raw SQL and no deep OFFSET pagination.</summary>
    public sealed class CatalogQuery
    {
        public const int MaxLimit = 200;
        public const int DefaultLimit = 50;

        public string Text { get; set; }
        /// <summary>Exact, binary part-key lookup (case and punctuation preserved).</summary>
        public string ExactPartKey { get; set; }
        /// <summary>Filename prefix range on the frozen filename_key_v1.</summary>
        public string FilenamePrefix { get; set; }
        public string Manufacturer { get; set; }
        public CatalogAvailability? Availability { get; set; }
        public IReadOnlyList<CatalogValidationLevel> AllowedValidationLevels { get; set; }
        public int Limit { get; set; } = DefaultLimit;
        public string AfterPartKey { get; set; }
        public string AfterRecordId { get; set; }
    }

    public sealed class CatalogQueryResult
    {
        public IReadOnlyList<CatalogRecord> Items { get; set; }
        public bool HasMore { get; set; }
        public string NextPartKey { get; set; }
        public string NextRecordId { get; set; }
        /// <summary>Machine-readable notice, e.g. SHORT_QUERY_UNSUPPORTED or EMPTY_QUERY.</summary>
        public string Notice { get; set; }
    }

    /// <summary>
    /// Candidate filename identity based on the shared Unicode 15.1 scalar map.
    /// It deliberately does not call runtime lowercase APIs or SQL lower().
    /// </summary>
    public static class FilenameIdentity
    {
        private sealed class LowerRange
        {
            public int Start;
            public int End;
            public int Offset;
        }

        private static readonly LowerRange[] Ranges;
        public const string Prefix = "@edz-file:";
        public const string UnicodeVersion = "15.1.0";
        public const string MappingSha256 = "6b5d676001ecf42bc03fb53af7335fe29c076be2bdee6b000f646f2efdf12d6e";

        static FilenameIdentity()
        {
            const string resourceName = "Oumijia.CatalogClient.filename_key_v1_unicode_15_1.json";
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName))
            {
                if (stream == null) throw new InvalidOperationException("FILENAME_KEY_CONTRACT_RESOURCE_MISSING");
                using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                {
                    var serializer = new JavaScriptSerializer();
                    var contract = serializer.Deserialize<Dictionary<string, object>>(reader.ReadToEnd());
                    if (contract == null ||
                        !String.Equals(Convert.ToString(contract["unicode_version"], CultureInfo.InvariantCulture), UnicodeVersion, StringComparison.Ordinal))
                        throw new InvalidOperationException("UNSUPPORTED_FILENAME_KEY_UNICODE_VERSION");

                    string encoded = Convert.ToString(contract["lowercase_ranges"], CultureInfo.InvariantCulture);
                    string expectedHash = Convert.ToString(contract["lowercase_ranges_sha256"], CultureInfo.InvariantCulture);
                    using (SHA256 sha = SHA256.Create())
                    {
                        string actualHash = BitConverter.ToString(sha.ComputeHash(Encoding.ASCII.GetBytes(encoded))).Replace("-", "").ToLowerInvariant();
                        if (!String.Equals(actualHash, expectedHash, StringComparison.Ordinal) ||
                            !String.Equals(actualHash, MappingSha256, StringComparison.Ordinal))
                            throw new InvalidOperationException("FILENAME_KEY_MAPPING_CHECKSUM_MISMATCH");
                    }

                    var ranges = new List<LowerRange>();
                    foreach (string entry in encoded.Split(','))
                    {
                        string[] pair = entry.Split(':');
                        string[] span = pair[0].Split('-');
                        string deltaText = pair[1];
                        int sign = deltaText[0] == '-' ? -1 : 1;
                        int offset = sign * Int32.Parse(deltaText.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                        var range = new LowerRange
                        {
                            Start = Int32.Parse(span[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                            End = Int32.Parse(span[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                            Offset = offset
                        };
                        if (range.Start > range.End || (ranges.Count > 0 && range.Start <= ranges[ranges.Count - 1].End))
                            throw new InvalidOperationException("FILENAME_KEY_MAPPING_RANGE_INVALID");
                        ranges.Add(range);
                    }
                    Ranges = ranges.ToArray();
                }
            }
        }

        public static string KeyV1(string basenameOrPath)
        {
            return Prefix + StoredKeyV1(basenameOrPath);
        }

        public static string StoredKeyV1(string basenameOrPath)
        {
            if (String.IsNullOrEmpty(basenameOrPath))
                throw new ArgumentException("Filename input must not be empty.", nameof(basenameOrPath));

            int separator = basenameOrPath.LastIndexOfAny(new[] { '/', '\\' });
            string basename = separator >= 0 ? basenameOrPath.Substring(separator + 1) : basenameOrPath;
            if (basename.Length == 0)
                throw new ArgumentException("Filename input must end with a basename.", nameof(basenameOrPath));
            return NormalizeNfcAndMap(basename);
        }

        /// <summary>Normalize a raw or sentinel-bearing filename prefix into the canonical wire prefix.</summary>
        public static string SearchPrefixV1(string input)
        {
            if (input == null)
                throw new ArgumentNullException(nameof(input));
            string value = input.StartsWith(Prefix, StringComparison.Ordinal)
                ? input.Substring(Prefix.Length)
                : input;
            if (value.Length == 0 || value.IndexOf('/') >= 0 || value.IndexOf('\\') >= 0)
                throw new ArgumentException("Filename prefix must be a non-empty basename prefix, not a path.", nameof(input));
            return Prefix + NormalizeNfcAndMap(value);
        }

        private static string NormalizeNfcAndMap(string value)
        {
            string normalized = value.Normalize(NormalizationForm.FormC);
            var output = new StringBuilder(normalized.Length);
            for (int i = 0; i < normalized.Length;)
            {
                int codePoint;
                char current = normalized[i];
                if (Char.IsHighSurrogate(current))
                {
                    if (i + 1 >= normalized.Length || !Char.IsLowSurrogate(normalized[i + 1]))
                        throw new ArgumentException("Filename contains an invalid Unicode scalar.", nameof(value));
                    codePoint = Char.ConvertToUtf32(current, normalized[i + 1]);
                    i += 2;
                }
                else if (Char.IsLowSurrogate(current))
                {
                    throw new ArgumentException("Filename contains an invalid Unicode scalar.", nameof(value));
                }
                else
                {
                    codePoint = current;
                    i++;
                }

                int low = 0;
                int high = Ranges.Length - 1;
                while (low <= high)
                {
                    int middle = low + ((high - low) / 2);
                    LowerRange range = Ranges[middle];
                    if (codePoint < range.Start) high = middle - 1;
                    else if (codePoint > range.End) low = middle + 1;
                    else { codePoint += range.Offset; break; }
                }
                output.Append(Char.ConvertFromUtf32(codePoint));
            }
            return output.ToString();
        }

        /// <summary>
        /// Return the exclusive upper bound for all strings beginning with a valid Unicode prefix,
        /// using Unicode scalar order (which matches SQLite BINARY ordering for valid UTF-8).
        /// </summary>
        public static string PrefixSuccessor(string prefix)
        {
            if (String.IsNullOrEmpty(prefix))
                throw new ArgumentException("Prefix must not be empty.", nameof(prefix));

            var scalars = new List<int>();
            for (int i = 0; i < prefix.Length;)
            {
                char current = prefix[i];
                if (Char.IsHighSurrogate(current))
                {
                    if (i + 1 >= prefix.Length || !Char.IsLowSurrogate(prefix[i + 1]))
                        throw new ArgumentException("Prefix contains an invalid Unicode scalar.", nameof(prefix));
                    scalars.Add(Char.ConvertToUtf32(current, prefix[i + 1]));
                    i += 2;
                }
                else if (Char.IsLowSurrogate(current))
                {
                    throw new ArgumentException("Prefix contains an invalid Unicode scalar.", nameof(prefix));
                }
                else
                {
                    scalars.Add(current);
                    i++;
                }
            }

            for (int i = scalars.Count - 1; i >= 0; i--)
            {
                int codePoint = scalars[i];
                if (codePoint >= 0x10FFFF) continue;
                int next = codePoint + 1;
                if (next >= 0xD800 && next <= 0xDFFF) next = 0xE000;
                var result = new StringBuilder(prefix.Length);
                for (int j = 0; j < i; j++)
                    result.Append(Char.ConvertFromUtf32(scalars[j]));
                result.Append(Char.ConvertFromUtf32(next));
                return result.ToString();
            }
            return null;
        }
    }

    /// <summary>Owner-approved visibility defaults from D-01..D-03. STRUCTURAL_ONLY stays hidden until approved.</summary>
    public static class CatalogVisibilityPolicy
    {
        public static readonly IReadOnlyList<CatalogValidationLevel> DefaultVisible =
            new[] { CatalogValidationLevel.SourceOriginal, CatalogValidationLevel.EplanApproved };

        public static string BadgeText(CatalogValidationLevel level, string eplanVersion)
        {
            switch (level)
            {
                case CatalogValidationLevel.SourceOriginal:
                    return "Original source file — EPLAN import not independently verified.";
                case CatalogValidationLevel.StructuralOnly:
                    return "Package structure checked — EPLAN import not confirmed.";
                case CatalogValidationLevel.EplanApproved:
                    return String.IsNullOrWhiteSpace(eplanVersion)
                        ? "EPLAN import tested successfully."
                        : "EPLAN import tested successfully on " + eplanVersion + ".";
                case CatalogValidationLevel.GeneratedUnverified:
                    return "Not validated.";
                default:
                    return "Validation unknown.";
            }
        }
    }

    public sealed class CatalogException : Exception
    {
        public CatalogException(string errorCode, string message) : base(message) { ErrorCode = errorCode; }
        public CatalogException(string errorCode, string message, Exception inner) : base(message, inner) { ErrorCode = errorCode; }
        public string ErrorCode { get; private set; }
    }
}
