using System;
using System.Collections.Generic;
using System.Text;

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

    /// <summary>Frozen M1 filename identity: "@edz-file:" + NFC(basename).lower().</summary>
    public static class FilenameIdentity
    {
        public static string KeyV1(string basenameOrPath)
        {
            string name = basenameOrPath ?? String.Empty;
            // OS-independent basename: both separators are honoured on every platform.
            int separator = name.LastIndexOfAny(new[] { '/', '\\' });
            if (separator >= 0) name = name.Substring(separator + 1);
            // Frozen M1 rule: NFC then lower(). Not casefold, no trimming, no diacritic removal.
            return "@edz-file:" + name.Normalize(NormalizationForm.FormC).ToLowerInvariant();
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
