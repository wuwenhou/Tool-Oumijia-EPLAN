using System;
using System.Collections.Generic;
using Oumijia.CatalogClient;

namespace Oumijia.CatalogRuntime
{
    /// <summary>Logger seam. The Add-in supplies an adapter to AddinLog; it must redact secrets.</summary>
    public interface ICatalogRuntimeLog
    {
        void Info(string message);
        void Warn(string message);
        void Error(string context, Exception exception);
    }

    /// <summary>Log sink that never emits a License Key, token, signed URL or idempotency secret.</summary>
    public sealed class RedactingCatalogLog : ICatalogRuntimeLog
    {
        private readonly Action<string> _sink;
        private readonly HashSet<string> _secrets = new HashSet<string>(StringComparer.Ordinal);

        public RedactingCatalogLog(Action<string> sink)
        {
            _sink = sink ?? delegate { };
        }

        public void AddSecret(string value)
        {
            if (!String.IsNullOrEmpty(value)) _secrets.Add(value);
        }

        public void Info(string message) { Write(message); }
        public void Warn(string message) { Write("WARN " + message); }
        public void Error(string context, Exception exception)
        {
            Write("ERROR " + context + ": " + (exception == null ? "(none)" : exception.Message));
        }

        private void Write(string message)
        {
            string safe = DownloadClientRedaction.Redact(message, _secrets);
            try { _sink(safe); } catch { /* logging must never break EPLAN */ }
        }
    }

    /// <summary>No-op logger used when the host provides no log sink.</summary>
    public sealed class NullCatalogLog : ICatalogRuntimeLog
    {
        public void Info(string message) { }
        public void Warn(string message) { }
        public void Error(string context, Exception exception) { }
    }

    /// <summary>Redaction helpers local to the runtime so no secret reaches a log sink.</summary>
    public static class DownloadClientRedaction
    {
        public static string Redact(string text, IEnumerable<string> secrets)
        {
            string result = text ?? "";
            if (secrets != null)
                foreach (string secret in secrets)
                    if (!String.IsNullOrEmpty(secret))
                        result = result.Replace(secret, "[REDACTED]");
            return Oumijia.CatalogClient.Redaction.RedactSecrets(result, secrets);
        }
    }

    public enum CatalogRuntimeStatus
    {
        Disabled = 0,
        NotActivated = 1,
        NotBootstrapped = 2,
        Ready = 3,
        Error = 4,
        Shutdown = 5
    }

    /// <summary>Never contains the session token, License Key or signed URL.</summary>
    public sealed class CatalogActivationResult
    {
        public bool Success { get; set; }
        public string ErrorCode { get; set; }
        public DateTime ExpiresAtUtc { get; set; }
        public string LicenseRef { get; set; }
        public bool StoredUnderDpapi { get; set; }
    }

    public sealed class CatalogSnapshotResult
    {
        public bool Applied { get; set; }
        public string ErrorCode { get; set; }
        public string Message { get; set; }
        public string SnapshotId { get; set; }
        public string Generation { get; set; }
        public long RecordCount { get; set; }
        public string BackupPath { get; set; }
        public bool UsedVerifiedTransport { get; set; }
    }

    public sealed class CatalogItem
    {
        public string RecordId { get; set; }
        public string VersionId { get; set; }
        public string PartKey { get; set; }
        public string FileName { get; set; }
        public string ManufacturerName { get; set; }
        public string Description { get; set; }
        public string Sha256 { get; set; }
        public long SizeBytes { get; set; }
        public CatalogAvailability Availability { get; set; }
        public CatalogValidationLevel ValidationLevel { get; set; }
        public bool DownloadCapable { get; set; }
    }

    public sealed class CatalogSearchResponse
    {
        public bool Ready { get; set; }
        public string Notice { get; set; }
        public IReadOnlyList<CatalogItem> Items { get; set; } = new List<CatalogItem>();
        public bool HasMore { get; set; }
    }

    public sealed class CatalogDetailResponse
    {
        public bool Ready { get; set; }
        public string Notice { get; set; }
        public CatalogItem Item { get; set; }
    }

    public sealed class CatalogDownloadRequest
    {
        public string VersionId { get; set; }
        public string FileName { get; set; }
        public string DeviceId { get; set; }
    }

    public sealed class DownloadProgressInfo
    {
        public long BytesRead { get; set; }
        public long TotalBytes { get; set; }
    }

    /// <summary>
    /// Final state is one of the Owner lifecycle states. COMMITTED is terminal success; a
    /// release that returns 200 COMMITTED is a no-op and must never remove the verified file.
    /// </summary>
    public sealed class CatalogDownloadOutcome
    {
        public bool Success { get; set; }
        public string ErrorCode { get; set; }
        public string State { get; set; }
        public string FinalPath { get; set; }
        public string Sha256 { get; set; }
        public long SizeBytes { get; set; }
        public string DownloadId { get; set; }
        public string Message { get; set; }
        public bool Verified { get; set; }
        public bool FileRetained { get; set; }
    }

    /// <summary>Adapter used by the Add-in action and the catalog browser form.</summary>
    public interface ICatalogFacade
    {
        CatalogRuntimeStatus Status { get; }
        CatalogRuntimeMode Mode { get; }
        string ClientVersionDisplay { get; }
        CatalogActivationResult Activate(string licenseKey, string deviceId, System.Threading.CancellationToken ct);
        CatalogSnapshotResult Bootstrap(System.Threading.CancellationToken ct);
        CatalogSearchResponse Search(string text, int limit, System.Threading.CancellationToken ct);
        CatalogDetailResponse Detail(string recordId);
        CatalogDownloadOutcome Download(CatalogDownloadRequest request,
            IProgress<DownloadProgressInfo> progress, System.Threading.CancellationToken ct);
        void Shutdown();
    }
}
