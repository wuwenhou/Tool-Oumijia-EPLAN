using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Oumijia.CatalogClient;

namespace Oumijia.CatalogRuntime
{
    /// <summary>The single service the Add-in action and catalog UI call.</summary>
    internal sealed class CatalogFacade : ICatalogFacade
    {
        private readonly CatalogCompositionRoot _root;
        private readonly CatalogRuntimeOptions _options;
        private readonly ICatalogRuntimeLog _log;
        private readonly RedactingCatalogLog _redactingLog;
        private readonly CancellationToken _shutdownToken;
        private bool _localActivated;
        private string _lastError;

        internal CatalogFacade(CatalogCompositionRoot root, CatalogRuntimeOptions options,
            ICatalogRuntimeLog log, CancellationToken shutdownToken)
        {
            _root = root;
            _options = options;
            _log = log;
            _redactingLog = log as RedactingCatalogLog;
            _shutdownToken = shutdownToken;
        }

        public CatalogRuntimeStatus Status
        {
            get
            {
                if (_shutdownToken.IsCancellationRequested) return CatalogRuntimeStatus.Shutdown;
                if (_options.Mode == CatalogRuntimeMode.Disabled) return CatalogRuntimeStatus.Disabled;
                if (_lastError != null) return CatalogRuntimeStatus.Error;
                if (!HasSession()) return CatalogRuntimeStatus.NotActivated;
                return _root.IsVerifiedCatalog ? CatalogRuntimeStatus.Ready : CatalogRuntimeStatus.NotBootstrapped;
            }
        }

        public CatalogRuntimeMode Mode { get { return _options.Mode; } }

        public string ClientVersionDisplay
        {
            get { return _root.IsAssigned() ? _options.EffectiveClientVersion : "UNASSIGNED (not enabled)"; }
        }

        public CatalogActivationResult Activate(string licenseKey, string deviceId, CancellationToken ct)
        {
            EnsureUsable();
            using (CancellationTokenSource linked = Link(ct))
            {
                linked.Token.ThrowIfCancellationRequested();
                string device = String.IsNullOrWhiteSpace(deviceId) ? _options.DeviceId : deviceId;

                if (_options.Mode == CatalogRuntimeMode.Local)
                {
                    // Local/QA mode never calls a customer endpoint and never invents a token.
                    _localActivated = true;
                    _lastError = null;
                    _log.Info("catalog activation: LOCAL mode (no network, no token stored)");
                    return new CatalogActivationResult { Success = true, LicenseRef = "LOCAL", StoredUnderDpapi = false };
                }

                try
                {
                    WorkerClient worker = _root.CreateWorkerClient(null);
                    SessionActivation session = worker.Activate(
                        licenseKey, device ?? "",
                        _root.IsAssigned() ? _options.EffectiveClientVersion : "");
                    if (String.IsNullOrEmpty(session.SessionToken))
                        throw new CatalogException("SESSION_MISSING", "Activation returned no session token.");
                    _root.Vault.Save(session.SessionToken, session.ExpiresAtUtc, session.LicenseRef);
                    if (_redactingLog != null) _redactingLog.AddSecret(session.SessionToken);
                    _lastError = null;
                    _log.Info("catalog activation: OK, token protected with DPAPI; expiry=" +
                              session.ExpiresAtUtc.ToString("o"));
                    return new CatalogActivationResult
                    {
                        Success = true,
                        ExpiresAtUtc = session.ExpiresAtUtc,
                        LicenseRef = session.LicenseRef,
                        StoredUnderDpapi = true
                    };
                }
                catch (Exception ex)
                {
                    _lastError = ErrorCode(ex);
                    _log.Error("catalog activation", ex);
                    return new CatalogActivationResult { Success = false, ErrorCode = ErrorCode(ex) };
                }
            }
        }

        public CatalogSnapshotResult Bootstrap(CancellationToken ct)
        {
            EnsureUsable();
            using (CancellationTokenSource linked = Link(ct))
            {
                try
                {
                    linked.Token.ThrowIfCancellationRequested();
                    if (_options.Mode == CatalogRuntimeMode.Local)
                    {
                        if (!_localActivated)
                            return Failed("LOCAL_NOT_ACTIVATED", "Local mode must be activated first.");
                        if (String.IsNullOrEmpty(_options.LocalCatalogDatabasePath) ||
                            !System.IO.File.Exists(_options.LocalCatalogDatabasePath))
                            return Failed("LOCAL_CATALOG_MISSING", "Local catalog database is missing.");
                        SqliteCatalogProvider provider = _root.OpenProvider();
                        if (provider == null) return Failed("LOCAL_CATALOG_OPEN_FAILED", "Cannot open local catalog.");
                        _root.MarkVerified(true);
                        CatalogStateIdentity state = LocalCatalogStateReader.Read(_options.LocalCatalogDatabasePath);
                        _lastError = null;
                        _log.Info("catalog bootstrap: LOCAL verified fixture, records=" + provider.Count());
                        return new CatalogSnapshotResult
                        {
                            Applied = true,
                            SnapshotId = state == null ? null : state.SnapshotId,
                            Generation = state == null ? null : state.DataWatermark,
                            RecordCount = provider.Count(),
                            UsedVerifiedTransport = false
                        };
                    }

                    string token = _root.Vault.TryGetToken();
                    if (String.IsNullOrEmpty(token))
                        return Failed("SESSION_REQUIRED", "Activate before bootstrapping the catalogue.");

                    HttpSnapshotTransport transport = _root.CreateSnapshotTransport(token);
                    SnapshotApplyResult applied = _root.CreateBootstrapper().ApplyLatest(
                        transport, _root.CreateSnapshotApplyOptions(), linked.Token);
                    if (!applied.Applied)
                    {
                        _lastError = applied.ErrorCode;
                        _log.Warn("catalog bootstrap rejected: " + applied.ErrorCode + " - " + applied.Message);
                        return new CatalogSnapshotResult
                        {
                            Applied = false, ErrorCode = applied.ErrorCode, Message = applied.Message
                        };
                    }

                    SqliteCatalogProvider live = _root.OpenProvider();
                    if (live == null) return Failed("CATALOG_OPEN_FAILED", "Verified catalogue could not be opened.");
                    _root.MarkVerified(true);
                    CatalogStateIdentity identity = LocalCatalogStateReader.Read(_options.DatabasePath);
                    _lastError = null;
                    _log.Info("catalog bootstrap: VERIFIED snapshot=" + applied.SnapshotId +
                              " records=" + applied.RecordCount);
                    return new CatalogSnapshotResult
                    {
                        Applied = true,
                        SnapshotId = applied.SnapshotId,
                        Generation = identity == null ? null : identity.DataWatermark,
                        RecordCount = applied.RecordCount,
                        BackupPath = applied.BackupPath,
                        UsedVerifiedTransport = true
                    };
                }
                catch (Exception ex)
                {
                    _lastError = ErrorCode(ex);
                    _log.Error("catalog bootstrap", ex);
                    return new CatalogSnapshotResult
                    {
                        Applied = false, ErrorCode = ErrorCode(ex), Message = ex.Message
                    };
                }
            }
        }

        public CatalogSearchResponse Search(string text, int limit, CancellationToken ct)
        {
            EnsureUsable();
            var response = new CatalogSearchResponse { Ready = _root.IsVerifiedCatalog };
            if (!response.Ready)
            {
                response.Notice = "CATALOG_NOT_VERIFIED";
                return response;
            }
            try
            {
                ct.ThrowIfCancellationRequested();
                SqliteCatalogProvider provider = _root.OpenProvider();
                if (provider == null) { response.Notice = "CATALOG_NOT_VERIFIED"; response.Ready = false; return response; }
                var query = new CatalogQuery
                {
                    Text = text ?? "",
                    Limit = Math.Max(1, Math.Min(limit <= 0 ? CatalogQuery.DefaultLimit : limit, CatalogQuery.MaxLimit))
                };
                CatalogQueryResult found = provider.Search(query);
                response.Items = (found.Items ?? new List<CatalogRecord>()).Select(Map).ToList();
                response.HasMore = found.HasMore;
                response.Notice = found.Notice;
                return response;
            }
            catch (Exception ex)
            {
                _log.Error("catalog search", ex);
                response.Notice = ErrorCode(ex);
                return response;
            }
        }

        public CatalogDetailResponse Detail(string recordId)
        {
            EnsureUsable();
            var response = new CatalogDetailResponse { Ready = _root.IsVerifiedCatalog };
            if (!response.Ready) { response.Notice = "CATALOG_NOT_VERIFIED"; return response; }
            try
            {
                CatalogRecord record = _root.OpenProvider().GetByRecordId(recordId);
                response.Item = record == null ? null : Map(record);
                response.Notice = response.Item == null ? "NOT_FOUND" : null;
                return response;
            }
            catch (Exception ex)
            {
                _log.Error("catalog detail", ex);
                response.Notice = ErrorCode(ex);
                return response;
            }
        }

        public CatalogDownloadOutcome Download(CatalogDownloadRequest request,
            IProgress<DownloadProgressInfo> progress, CancellationToken ct)
        {
            EnsureUsable();
            try
            {
                using (CancellationTokenSource linked = Link(ct))
                    return new DownloadOrchestrator(_root, _options, _log).DownloadAsync(request, progress, linked.Token);
            }
            catch (Exception ex)
            {
                _lastError = ErrorCode(ex);
                _log.Error("catalog download", ex);
                return new CatalogDownloadOutcome { Success = false, ErrorCode = ErrorCode(ex), Message = ex.Message };
            }
        }

        public void Shutdown()
        {
            _root.Shutdown();
        }

        private bool HasSession()
        {
            return _localActivated || _root.Vault.HasToken();
        }

        private void EnsureUsable()
        {
            _root.EnsureNotDisposed();
            if (_options.Mode == CatalogRuntimeMode.Disabled)
                throw new CatalogException("CATALOG_RUNTIME_DISABLED",
                    "Catalog runtime is disabled. Enable an explicit mode in configuration.");
        }

        private CancellationTokenSource Link(CancellationToken ct)
        {
            return CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdownToken);
        }

        private static CatalogItem Map(CatalogRecord r)
        {
            return new CatalogItem
            {
                RecordId = r.CatalogRecordId,
                VersionId = r.VersionId,
                PartKey = r.PartKey,
                FileName = r.FileName,
                ManufacturerName = r.ManufacturerName,
                Description = r.Description,
                Sha256 = r.Sha256,
                SizeBytes = r.SizeBytes,
                Availability = r.Availability,
                ValidationLevel = r.ValidationLevel,
                DownloadCapable = r.DownloadCapable
            };
        }

        private static CatalogSnapshotResult Failed(string code, string message)
        {
            return new CatalogSnapshotResult { Applied = false, ErrorCode = code, Message = message };
        }

        private static string ErrorCode(Exception ex)
        {
            var catalog = ex as CatalogException;
            if (catalog != null) return catalog.ErrorCode;
            if (ex is OperationCanceledException) return "CANCELLED";
            return ex.GetType().Name;
        }
    }
}
