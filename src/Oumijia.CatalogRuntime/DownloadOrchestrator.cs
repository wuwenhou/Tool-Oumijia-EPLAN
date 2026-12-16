using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Oumijia.CatalogClient;

namespace Oumijia.CatalogRuntime
{
    /// <summary>
    /// Owner lifecycle contract (Backend Issue #5, comment 7770508507):
    /// 1 quota 429 LIMIT_REACHED; 2 commit replay 200 COMMITTED; 3 changed hash 409 COMMIT_CONFLICT;
    /// 4 RELEASED commit 409 RESERVATION_NOT_ACTIVE, EXPIRED commit 410 RESERVATION_EXPIRED;
    /// 5 release after COMMITTED 200 COMMITTED no-op; 6 repeated release 200 terminal DTO;
    /// 7 commit-vs-release race exactly one terminal winner; 8 202 RESERVED + url:null -> poll GET
    /// on the same download_id. A verified file is never deleted on any terminal outcome.
    /// </summary>
    public sealed class DownloadOrchestrator
    {
        private readonly CatalogCompositionRoot _root;
        private readonly CatalogRuntimeOptions _options;
        private readonly ICatalogRuntimeLog _log;

        internal DownloadOrchestrator(CatalogCompositionRoot root, CatalogRuntimeOptions options,
            ICatalogRuntimeLog log)
        {
            _root = root;
            _options = options;
            _log = log ?? new NullCatalogLog();
        }

        internal CatalogDownloadOutcome DownloadAsync(CatalogDownloadRequest request,
            IProgress<DownloadProgressInfo> progress, CancellationToken ct)
        {
            if (request == null || String.IsNullOrWhiteSpace(request.VersionId))
                throw new CatalogException("VERSION_ID_REQUIRED", "version_id is required.");
            ct.ThrowIfCancellationRequested();

            return _options.Mode == CatalogRuntimeMode.Local
                ? DownloadLocal(request)
                : DownloadRemote(request, progress, ct);
        }

        /// <summary>Stable across restarts and retries for the same device and artifact version.</summary>
        public static string StableIdempotencyKey(string deviceId, string versionId)
        {
            string input = "oumijia-download-v1\n" + (deviceId ?? "") + "\n" + versionId;
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(input)))
                    .Replace("-", "").ToLowerInvariant();
        }

        private CatalogDownloadOutcome DownloadRemote(CatalogDownloadRequest request,
            IProgress<DownloadProgressInfo> progress, CancellationToken ct)
        {
            string token = _root.Vault.TryGetToken();
            if (String.IsNullOrEmpty(token))
                return Fail("SESSION_REQUIRED", "Activate before downloading.");
            if (!_root.IsVerifiedCatalog)
                return Fail("CATALOG_NOT_VERIFIED", "Only a verified catalogue may authorize a download.");

            string device = String.IsNullOrWhiteSpace(request.DeviceId) ? _options.DeviceId : request.DeviceId;
            string key = StableIdempotencyKey(device, request.VersionId);
            WorkerClient worker = _root.CreateWorkerClient(token);
            DownloadAuthorization authorization = worker.AuthorizeDownload(token, request.VersionId, key);

            // 202 RESERVED with url:null: poll GET with the SAME download_id. Never POST again here.
            if (String.Equals(authorization.State, "RESERVED", StringComparison.Ordinal) &&
                String.IsNullOrEmpty(authorization.DownloadUrl))
            {
                _log.Info("catalog download: reservation deferred; polling same download_id");
                authorization = worker.WaitForDownloadAuthorization(
                    token, authorization,
                    TimeSpan.FromMilliseconds(_options.PollTimeoutMs),
                    TimeSpan.FromMilliseconds(_options.PollIntervalMs),
                    _options.MaxPollAttempts, ct);
            }

            string fileName = String.IsNullOrWhiteSpace(request.FileName) ? "download.edz" : request.FileName;
            string partPath = Path.Combine(_options.DownloadsDirectory, SafeName(fileName) + ".part");
            R2DownloadResult result;
            try
            {
                result = _root.CreateDownloader().DownloadAsync(
                    authorization,
                    _options.DownloadsDirectory,
                    fileName,
                    (done, total) =>
                    {
                        if (progress != null) progress.Report(new DownloadProgressInfo { BytesRead = done, TotalBytes = total });
                    },
                    delegate { return worker.GetDownloadAuthorization(token, authorization); },
                    ct).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                SafeDeletePart(partPath);
                if (ex is OperationCanceledException) ReleaseOnCancellation(authorization);
                _log.Error("catalog R2 transfer", ex);
                return Fail(ErrorCode(ex), ex.Message,
                    authorization == null ? null : authorization.DownloadId);
            }

            // Bytes are verified by R2Downloader (size + SHA-256) before we reach this point.
            try
            {
                string state = worker.CommitDownload(token, authorization, result.Sha256, result.SizeBytes);
                bool committed = String.Equals(state, "COMMITTED", StringComparison.Ordinal);
                _log.Info("catalog download: commit state=" + state + " id=" + authorization.DownloadId);
                return new CatalogDownloadOutcome
                {
                    Success = committed,
                    State = state,
                    ErrorCode = committed ? null : "NOT_COMMITTED",
                    FinalPath = result.FinalPath,
                    Sha256 = result.Sha256,
                    SizeBytes = result.SizeBytes,
                    DownloadId = authorization.DownloadId,
                    Verified = true,
                    FileRetained = true,
                    Message = committed ? "Verified and committed." : "Verified but the server did not commit."
                };
            }
            catch (Exception ex)
            {
                string code = ErrorCode(ex);
                // COMMITTED is authoritative when the caller attempted a release but commit won.
                bool committed = String.Equals(code, "DOWNLOAD_ALREADY_COMMITTED", StringComparison.Ordinal) ||
                                 String.Equals(code, "COMMITTED", StringComparison.Ordinal);
                // A verified file is retained on COMMIT_CONFLICT, NOT_ACTIVE and EXPIRED too.
                _log.Warn("catalog commit outcome=" + code + " id=" + authorization.DownloadId);
                return new CatalogDownloadOutcome
                {
                    Success = committed,
                    State = committed ? "COMMITTED" : code,
                    ErrorCode = committed ? null : code,
                    FinalPath = result.FinalPath,
                    Sha256 = result.Sha256,
                    SizeBytes = result.SizeBytes,
                    DownloadId = authorization.DownloadId,
                    Verified = true,
                    FileRetained = true,
                    Message = committed ? "Already committed (idempotent replay)." : ex.Message
                };
            }
        }

        /// <summary>
        /// Best-effort cancellation cleanup. Release follows the Owner contract: a 200 COMMITTED
        /// answer is a no-op and never causes removal of a verified/committed file.
        /// </summary>
        internal void ReleaseOnCancellation(DownloadAuthorization authorization)
        {
            if (authorization == null) return;
            string token = _root.Vault.TryGetToken();
            if (String.IsNullOrEmpty(token)) return;
            try
            {
                string state = _root.CreateWorkerClient(token).ReleaseDownload(token, authorization);
                _log.Info("catalog reservation release state=" +
                          (String.IsNullOrEmpty(state) ? "(none)" : state));
            }
            catch (Exception ex)
            {
                _log.Warn("catalog reservation release failed: " + ErrorCode(ex));
            }
        }

        private CatalogDownloadOutcome DownloadLocal(CatalogDownloadRequest request)
        {
            string sourceDirectory = String.IsNullOrEmpty(_options.LocalCatalogDatabasePath)
                ? _options.DataDirectory
                : Path.GetDirectoryName(Path.GetFullPath(_options.LocalCatalogDatabasePath));
            SqliteCatalogProvider provider = _root.OpenProvider();
            CatalogRecord record = null;
            if (provider != null)
            {
                CatalogQueryResult hits = provider.Search(new CatalogQuery { Text = request.VersionId, Limit = CatalogQuery.MaxLimit });
                record = (hits.Items ?? new List<CatalogRecord>())
                    .FirstOrDefault(r => String.Equals(r.VersionId, request.VersionId, StringComparison.Ordinal));
            }
            string fileName = String.IsNullOrWhiteSpace(request.FileName)
                ? (record == null ? "download.edz" : record.FileName)
                : request.FileName;
            string source = Path.Combine(sourceDirectory ?? "", fileName ?? "download.edz");
            if (!File.Exists(source))
                return Fail("LOCAL_FILE_MISSING",
                    "Local mode needs the EDZ fixture next to the local catalog: " + Path.GetFileName(source));

            Directory.CreateDirectory(_options.DownloadsDirectory);
            string target = Path.Combine(_options.DownloadsDirectory, SafeName(fileName));
            File.Copy(source, target, true);
            string sha = Sha256File(target);
            long size = new FileInfo(target).Length;
            bool verified = record == null ||
                (String.Equals(record.Sha256, sha, StringComparison.OrdinalIgnoreCase) &&
                 record.SizeBytes == size);
            if (!verified)
            {
                // Never hand an unverified file to the EDZ import flow.
                TryDelete(target);
                return Fail("LOCAL_HASH_MISMATCH", "Local fixture does not match the catalogue record.");
            }
            return new CatalogDownloadOutcome
            {
                Success = true,
                State = "LOCAL",
                FinalPath = target,
                Sha256 = sha,
                SizeBytes = size,
                Verified = true,
                FileRetained = true,
                Message = "Local verified fixture (no Worker, no R2)."
            };
        }

        private static CatalogDownloadOutcome Fail(string code, string message, string downloadId = null)
        {
            return new CatalogDownloadOutcome
            {
                Success = false, ErrorCode = code, State = code, Message = message,
                DownloadId = downloadId, FileRetained = true
            };
        }

        private static string ErrorCode(Exception ex)
        {
            var catalog = ex as CatalogException;
            if (catalog != null) return catalog.ErrorCode;
            if (ex is OperationCanceledException) return "CANCELLED";
            return ex.GetType().Name;
        }

        private static void SafeDeletePart(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static string SafeName(string name)
        {
            char[] invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder();
            foreach (char ch in (name ?? "download.edz"))
                sb.Append(invalid.Contains(ch) ? '_' : ch);
            string result = sb.ToString().Trim();
            return result.Length == 0 ? "download.edz" : result;
        }

        private static string Sha256File(string path)
        {
            using (FileStream stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }
    }
}
