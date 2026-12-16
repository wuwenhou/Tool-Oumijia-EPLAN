using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Oumijia.CatalogClient;

namespace Oumijia.CatalogRuntime
{
    /// <summary>
    /// Builds the real CatalogClient services for the Add-in. One root per EPLAN session.
    /// Lifecycle: OnInit -> Create -> Activate -> Bootstrap -> Search/Detail/Download -> Shutdown.
    /// No service performs network I/O until the caller explicitly switches mode to Remote.
    /// </summary>
    public sealed class CatalogCompositionRoot : IDisposable
    {
        private readonly CatalogRuntimeOptions _options;
        private readonly ICatalogRuntimeLog _log;
        private readonly CancellationTokenSource _shutdown = new CancellationTokenSource();
        private readonly SessionTokenVault _vault;
        private readonly object _gate = new object();

        private readonly List<IDisposable> _disposables = new List<IDisposable>();
        private SqliteCatalogProvider _provider;
        private bool _verifiedCatalog;
        private bool _disposed;

        private CatalogCompositionRoot(CatalogRuntimeOptions options, ICatalogRuntimeLog log)
        {
            _options = options;
            _log = log ?? new NullCatalogLog();
            Directory.CreateDirectory(options.DataDirectory);
            Directory.CreateDirectory(options.DownloadsDirectory);
            _vault = new SessionTokenVault(options.SessionDirectory);
            Facade = new CatalogFacade(this, _options, _log, _shutdown.Token);
        }

        public static CatalogCompositionRoot Create(CatalogRuntimeOptions options, ICatalogRuntimeLog log)
        {
            CatalogRuntimeConfig.Validate(options);
            return new CatalogCompositionRoot(options, log);
        }

        public CatalogRuntimeOptions Options { get { return _options; } }
        public ICatalogRuntimeLog Log { get { return _log; } }
        public CancellationToken ShutdownToken { get { return _shutdown.Token; } }
        public SessionTokenVault Vault { get { return _vault; } }
        public ICatalogFacade Facade { get; private set; }

        public bool IsVerifiedCatalog
        {
            get { lock (_gate) return _verifiedCatalog; }
        }

        public WorkerClient CreateWorkerClient(string sessionToken)
        {
            if (_options.Mode != CatalogRuntimeMode.Remote)
                throw new CatalogException("MODE_NOT_REMOTE", "Worker client is only available in Remote mode.");
            var worker = new WorkerClient(new WorkerClientOptions
            {
                BaseUrl = _options.WorkerBaseUrl,
                AllowedHosts = _options.ApiAllowedHosts,
                AllowLoopbackHttp = _options.AllowLoopbackHttp,
                TimeoutMs = _options.WorkerTimeoutMs,
                // UNASSIGNED stays off the wire; never send a fabricated version.
                CatalogClientVersion = IsAssigned() ? _options.EffectiveClientVersion : null
            });
            Track(worker);
            return worker;
        }

        public HttpSnapshotTransport CreateSnapshotTransport(string sessionToken)
        {
            if (_options.Mode != CatalogRuntimeMode.Remote)
                throw new CatalogException("MODE_NOT_REMOTE", "Snapshot transport is only available in Remote mode.");
            if (!IsAssigned())
                throw new CatalogException("CLIENT_VERSION_UNASSIGNED",
                    "Tool catalog client version is UNASSIGNED; snapshot bootstrap fails closed.");
            var transport = new HttpSnapshotTransport(new HttpSnapshotTransportOptions
            {
                BaseUrl = _options.WorkerBaseUrl,
                ApiAllowedHosts = _options.ApiAllowedHosts,
                StorageAllowedHosts = _options.StorageAllowedHosts,
                SessionToken = sessionToken,
                ClientVersion = _options.EffectiveClientVersion,
                AllowLoopbackHttp = _options.AllowLoopbackHttp,
                TimeoutMs = _options.SnapshotTimeoutMs
            });
            Track(transport);
            return transport;
        }

        public R2Downloader CreateDownloader()
        {
            var downloader = new R2Downloader(new R2DownloadOptions
            {
                AllowedHosts = _options.StorageAllowedHosts,
                AllowLoopbackHttp = _options.AllowLoopbackHttp,
                TimeoutMs = _options.DownloadTimeoutMs,
                ReadWriteTimeoutMs = _options.DownloadReadWriteTimeoutMs,
                MaxAttempts = 3
            });
            // R2Downloader has no unmanaged handle; it is safe not to track.
            return downloader;
        }

        public SnapshotBootstrapper CreateBootstrapper()
        {
            return new SnapshotBootstrapper();
        }

        public SnapshotApplyOptions CreateSnapshotApplyOptions()
        {
            return new SnapshotApplyOptions
            {
                ActiveDatabasePath = _options.DatabasePath,
                StagingDirectory = _options.DataDirectory,
                ClientVersion = IsAssigned() ? _options.EffectiveClientVersion : null,
                Codecs = SnapshotBootstrapper.DefaultCodecs(),
                EnableDelta = false
            };
        }

        public SqliteCatalogProvider OpenProvider()
        {
            lock (_gate)
            {
                if (_disposed) throw new ObjectDisposedException("CatalogCompositionRoot");
                if (_provider != null) return _provider;
                string path = _options.Mode == CatalogRuntimeMode.Local
                    ? _options.LocalCatalogDatabasePath
                    : _options.DatabasePath;
                if (String.IsNullOrEmpty(path) || !System.IO.File.Exists(path))
                    return null;
                _provider = new SqliteCatalogProvider(path, new CatalogProviderOptions());
                return _provider;
            }
        }

        /// <summary>Only a fully verified local database may become searchable.</summary>
        public void MarkVerified(bool verified)
        {
            lock (_gate) _verifiedCatalog = verified;
        }

        public void EnsureNotDisposed()
        {
            if (_disposed) throw new ObjectDisposedException("CatalogCompositionRoot");
        }

        public bool IsAssigned()
        {
            string version = _options.EffectiveClientVersion;
            Oumijia.EdzReader.Catalog.CatalogClientVersion parsed;
            return !String.IsNullOrEmpty(version) && version != "UNASSIGNED" &&
                   Oumijia.EdzReader.Catalog.CatalogClientVersion.TryParse(version, out parsed);
        }

        private void Track(IDisposable disposable)
        {
            lock (_gate) _disposables.Add(disposable);
        }

        /// <summary>Cancels in-flight work and releases HTTP/SQLite handles. EPLAN OnExit calls this.</summary>
        public void Shutdown()
        {
            if (_disposed) return;
            try { if (!_shutdown.IsCancellationRequested) _shutdown.Cancel(); } catch { }
            lock (_gate)
            {
                _disposed = true;
                _verifiedCatalog = false;
                if (_provider != null) { try { _provider.Dispose(); } catch { } _provider = null; }
                foreach (IDisposable d in _disposables) { try { d.Dispose(); } catch { } }
                _disposables.Clear();
            }
            _log.Info("catalog runtime shutdown complete");
        }

        public void Dispose()
        {
            Shutdown();
        }
    }
}
