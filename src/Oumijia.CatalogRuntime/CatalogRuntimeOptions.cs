using System;
using System.IO;
using Oumijia.EdzReader.Catalog;

namespace Oumijia.CatalogRuntime
{
    /// <summary>
    /// Disabled is the default: no customer route, no Worker call, no production endpoint.
    /// Local uses a pre-verified local SQLite catalogue and local files (UI/QA only).
    /// Remote uses the authenticated Worker API and direct R2 download.
    /// </summary>
    public enum CatalogRuntimeMode
    {
        Disabled = 0,
        Local = 1,
        Remote = 2
    }

    /// <summary>
    /// All values are supplied by configuration or by the caller. No License Key, session token,
    /// signed URL, production host or fake client version is ever stored in this class as a default.
    /// </summary>
    public sealed class CatalogRuntimeOptions
    {
        public CatalogRuntimeMode Mode { get; set; } = CatalogRuntimeMode.Disabled;

        public string WorkerBaseUrl { get; set; }
        public string[] ApiAllowedHosts { get; set; }
        public string[] StorageAllowedHosts { get; set; }

        /// <summary>Only tests that own a loopback server may set this true.</summary>
        public bool AllowLoopbackHttp { get; set; }

        /// <summary>Null means: read the assembly metadata. UNASSIGNED means NOT_ENABLED.</summary>
        public string CatalogClientVersion { get; set; }

        public string DataDirectory { get; set; }
        public string LocalCatalogDatabasePath { get; set; }
        public string DeviceId { get; set; }

        public int WorkerTimeoutMs { get; set; } = 15000;
        public int SnapshotTimeoutMs { get; set; } = 30000;
        public int DownloadTimeoutMs { get; set; } = 15000;
        public int DownloadReadWriteTimeoutMs { get; set; } = 120000;
        public int PollIntervalMs { get; set; } = 500;
        public int PollTimeoutMs { get; set; } = 30000;
        public int MaxPollAttempts { get; set; } = 60;

        public const string SessionStoreName = "catalog-session";

        public static CatalogRuntimeOptions CreateDefault()
        {
            string root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Tool Oumijia", "catalog");
            return new CatalogRuntimeOptions { DataDirectory = root };
        }

        public string DatabasePath
        {
            get { return Path.Combine(DataDirectory, "catalog.sqlite"); }
        }

        public string DownloadsDirectory
        {
            get { return Path.Combine(DataDirectory, "downloads"); }
        }

        public string SessionDirectory
        {
            get { return Path.Combine(DataDirectory, "session"); }
        }

        /// <summary>
        /// Effective wire value. Never fabricates 0.0.0.0; UNASSIGNED stays UNASSIGNED so callers
        /// can fail closed before making a request.
        /// </summary>
        public string EffectiveClientVersion
        {
            get
            {
                return String.IsNullOrWhiteSpace(CatalogClientVersion)
                    ? CatalogClientVersionConfiguration.CatalogClientVersion
                    : CatalogClientVersion;
            }
        }
    }
}
