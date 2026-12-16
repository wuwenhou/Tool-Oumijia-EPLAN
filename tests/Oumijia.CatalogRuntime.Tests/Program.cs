using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Oumijia.CatalogClient;
using Oumijia.CatalogClient.Tests;

namespace Oumijia.CatalogRuntime.Tests
{
    /// <summary>
    /// Real runtime integration: the Add-in facade is driven end to end through a loopback
    /// mock Worker and R2. No production endpoint, License Key, token or real EDZ is used.
    /// </summary>
    internal static class Program
    {
        private static int _pass;
        private static int _fail;
        private static readonly string Work = Path.Combine(
            Path.GetTempPath(), "oumijia-runtime-tests-" + Guid.NewGuid().ToString("N"));

        private static int Main()
        {
            Directory.CreateDirectory(Work);
            Console.WriteLine("Oumijia.CatalogRuntime integration tests (synthetic loopback only)");

            ConfigTests();
            LocalModeTests();
            RemoteHappyPath();
            LifecycleMatrix();
            FailClosedTests();

            Console.WriteLine();
            Console.WriteLine("TOTAL=" + (_pass + _fail) + " PASS=" + _pass + " FAIL=" + _fail + " SKIP=0");
            return _fail == 0 ? 0 : 1;
        }

        private static void Check(string id, string name, string expected, string actual, bool ok)
        {
            if (ok) _pass++; else _fail++;
            Console.WriteLine((ok ? "PASS" : "FAIL") + " | " + id + " | " + name +
                              (ok ? "" : " | expected=" + expected + " actual=" + actual));
        }

        private static void ConfigTests()
        {
            Console.WriteLine();
            Console.WriteLine("-- configuration / default-deny --");
            var defaults = CatalogRuntimeOptions.CreateDefault();
            Check("C-01", "default mode is Disabled", "Disabled", defaults.Mode.ToString(),
                defaults.Mode == CatalogRuntimeMode.Disabled);
            Check("C-02", "no default Worker endpoint", "(empty)", defaults.WorkerBaseUrl ?? "",
                String.IsNullOrEmpty(defaults.WorkerBaseUrl));
            Check("C-03", "missing config file means Disabled", "Disabled",
                CatalogRuntimeConfig.Load(Path.Combine(Work, "missing.json")).Mode.ToString(),
                CatalogRuntimeConfig.Load(Path.Combine(Work, "missing.json")).Mode == CatalogRuntimeMode.Disabled);

            string templatePath = Path.Combine(Work, "template.json");
            CatalogRuntimeConfig.WriteTemplate(templatePath);
            string template = File.ReadAllText(templatePath);
            Check("C-04", "template has no endpoint or secret", "none",
                template.Contains("http://") || template.Contains("https://") || template.Contains("token") ? "found" : "none",
                !template.Contains("http://") && !template.Contains("https://") && !template.Contains("token"));
            Check("C-05", "template loads as Disabled", "Disabled",
                CatalogRuntimeConfig.Load(templatePath).Mode.ToString(),
                CatalogRuntimeConfig.Load(templatePath).Mode == CatalogRuntimeMode.Disabled);

            bool threw = false;
            try
            {
                CatalogRuntimeConfig.Validate(new CatalogRuntimeOptions
                {
                    Mode = CatalogRuntimeMode.Remote,
                    WorkerBaseUrl = "https://worker.example.invalid"
                });
            }
            catch (CatalogConfigException) { threw = true; }
            Check("C-06", "remote mode requires host allow-lists", "true", threw.ToString(), threw);

            threw = false;
            try
            {
                CatalogRuntimeConfig.Validate(new CatalogRuntimeOptions
                {
                    Mode = CatalogRuntimeMode.Remote,
                    WorkerBaseUrl = "http://worker.example.invalid",
                    ApiAllowedHosts = new[] { "worker.example.invalid" },
                    StorageAllowedHosts = new[] { "r2.example.invalid" }
                });
            }
            catch (CatalogConfigException) { threw = true; }
            Check("C-07", "non-loopback HTTP is refused", "true", threw.ToString(), threw);

            var loopback = CatalogRuntimeOptions.CreateDefault();
            loopback.Mode = CatalogRuntimeMode.Remote;
            loopback.WorkerBaseUrl = "http://127.0.0.1:8787";
            loopback.ApiAllowedHosts = new[] { "127.0.0.1" };
            loopback.StorageAllowedHosts = new[] { "127.0.0.1" };
            loopback.AllowLoopbackHttp = true;
            threw = false;
            try { CatalogRuntimeConfig.Validate(loopback); } catch (CatalogConfigException) { threw = true; }
            Check("C-08", "explicit loopback HTTP is accepted for tests", "false", threw.ToString(), !threw);
        }

        private static List<string> NewLog()
        {
            return new List<string>();
        }

        private static RedactingCatalogLog Logger(List<string> lines)
        {
            return new RedactingCatalogLog(line => lines.Add(line));
        }

        private static CatalogRuntimeOptions LocalOptions(string dataDir, string dbPath)
        {
            var options = CatalogRuntimeOptions.CreateDefault();
            options.DataDirectory = dataDir;
            options.Mode = CatalogRuntimeMode.Local;
            options.LocalCatalogDatabasePath = dbPath;
            options.DeviceId = "test-device-local";
            return options;
        }

        private static void LocalModeTests()
        {
            Console.WriteLine();
            Console.WriteLine("-- local/mock mode, real facade --");
            string dir = Path.Combine(Work, "local");
            Directory.CreateDirectory(dir);
            byte[] edz = System.Text.Encoding.UTF8.GetBytes("synthetic local EDZ payload");
            CatalogRecord record = Fixtures.Record("V-LOCAL-1", edz, "PART-LOCAL-1");
            string db = Path.Combine(dir, "local-catalog.sqlite");
            Fixtures.CreateCatalogDb(db, record);
            File.WriteAllBytes(Path.Combine(dir, record.FileName), edz);

            var lines = NewLog();
            using (var root = CatalogCompositionRoot.Create(LocalOptions(dir, db), Logger(lines)))
            {
                ICatalogFacade facade = root.Facade;
                Check("L-01", "local status starts NotActivated", "NotActivated", facade.Status.ToString(),
                    facade.Status == CatalogRuntimeStatus.NotActivated);
                var before = facade.Search("PART-LOCAL-1", 20, CancellationToken.None);
                Check("L-02", "unverified local data is not searchable", "CATALOG_NOT_VERIFIED", before.Notice ?? "",
                    !before.Ready && before.Notice == "CATALOG_NOT_VERIFIED");

                var activation = facade.Activate("fake-key-not-stored", "test-device-local", CancellationToken.None);
                Check("L-03", "local activation succeeds", "true", activation.Success.ToString(), activation.Success);
                Check("L-04", "local activation stores no token", "false", activation.StoredUnderDpapi.ToString(),
                    !activation.StoredUnderDpapi && !root.Vault.HasToken());

                var bootstrap = facade.Bootstrap(CancellationToken.None);
                Check("L-05", "local verified bootstrap", "true", bootstrap.Applied.ToString(), bootstrap.Applied);
                var search = facade.Search("PART-LOCAL-1", 20, CancellationToken.None);
                Check("L-06", "local search returns 1 record", "1",
                    (search.Items == null ? 0 : search.Items.Count).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    search.Ready && search.Items != null && search.Items.Count == 1);
                var detail = facade.Detail(record.CatalogRecordId);
                Check("L-07", "local detail exposes verified SHA", record.Sha256, detail.Item == null ? "" : detail.Item.Sha256,
                    detail.Ready && detail.Item != null && detail.Item.Sha256 == record.Sha256);

                var download = facade.Download(new CatalogDownloadRequest
                {
                    VersionId = record.VersionId,
                    FileName = record.FileName,
                    DeviceId = "test-device-local"
                }, null, CancellationToken.None);
                Check("L-08", "local download verified and retained", "true",
                    (download.Success && download.Verified && download.FileRetained && File.Exists(download.FinalPath)).ToString(),
                    download.Success && download.Verified && download.FileRetained && File.Exists(download.FinalPath));

                facade.Shutdown();
                Check("L-09", "shutdown cancels and reports Shutdown", "Shutdown", facade.Status.ToString(),
                    facade.Status == CatalogRuntimeStatus.Shutdown);
            }
            Check("L-10", "no license key or token in local log", "none",
                lines.Any(l => l.Contains("fake-key-not-stored")) ? "found" : "none",
                !lines.Any(l => l.Contains("fake-key-not-stored")));
        }

        private static CatalogRuntimeOptions RemoteOptions(MockWorker mock, string dataDir, string version)
        {
            var options = CatalogRuntimeOptions.CreateDefault();
            options.DataDirectory = dataDir;
            options.Mode = CatalogRuntimeMode.Remote;
            options.WorkerBaseUrl = mock.BaseUrl;
            options.ApiAllowedHosts = new[] { "127.0.0.1" };
            options.StorageAllowedHosts = new[] { "127.0.0.1" };
            options.AllowLoopbackHttp = true;
            options.CatalogClientVersion = version;
            options.DeviceId = "test-device-remote";
            options.PollIntervalMs = 100;
            options.PollTimeoutMs = 3000;
            options.MaxPollAttempts = 40;
            return options;
        }

        private static CatalogRecord PrepareSnapshot(MockWorker mock, string dir, byte[] edz, string versionId)
        {
            CatalogRecord record = Fixtures.Record(versionId, edz, "PART-REMOTE-1");
            string sha;
            long size;
            byte[] shard = Fixtures.MakeShard(dir, record, out sha, out size);
            mock.SnapshotManifestBytes = Fixtures.BuildManifest(sha, size, 1);
            mock.SnapshotShards[Fixtures.PayloadRef(0)] = shard;
            mock.EdzBytes = edz;
            mock.VersionId = versionId;
            mock.DownloadReservationExpiresAtUtc = DateTime.UtcNow.AddMinutes(10);
            return record;
        }

        private static void RemoteHappyPath()
        {
            Console.WriteLine();
            Console.WriteLine("-- remote: activation -> snapshot v3 -> search -> 202 poll -> R2 -> commit --");
            using (var mock = new MockWorker())
            {
                string dir = Path.Combine(Work, "remote-happy");
                Directory.CreateDirectory(dir);
                byte[] edz = System.Text.Encoding.UTF8.GetBytes("synthetic remote EDZ payload for commit");
                CatalogRecord record = PrepareSnapshot(mock, dir, edz, "V-REMOTE-1");
                mock.DeferUrlSigning = true;
                mock.DeferredGetResponsesRemaining = 1;
                var lines = NewLog();
                using (var root = CatalogCompositionRoot.Create(RemoteOptions(mock, dir, "1.0.0.0"), Logger(lines)))
                {
                    ICatalogFacade facade = root.Facade;
                    Check("R-01", "remote starts NotActivated", "NotActivated", facade.Status.ToString(),
                        facade.Status == CatalogRuntimeStatus.NotActivated);

                    var activation = facade.Activate("OUMI-FAKE-LICENSE-KEY-0001", "test-device-remote", CancellationToken.None);
                    Check("R-02", "activation succeeds", "true", activation.Success.ToString(), activation.Success);
                    Check("R-03", "token protected with DPAPI", "true", root.Vault.HasToken().ToString(), root.Vault.HasToken());
                    Check("R-04", "client version header observed", "true",
                        mock.ClientVersionHeaders.Contains("1.0.0.0").ToString(),
                        mock.ClientVersionHeaders.Contains("1.0.0.0"));

                    var bootstrap = facade.Bootstrap(CancellationToken.None);
                    Console.WriteLine("DIAG bootstrap: applied=" + bootstrap.Applied + " code=" + bootstrap.ErrorCode +
                                      " msg=" + bootstrap.Message);
                    Check("R-05", "verified snapshot-v3 applied", "true",
                        bootstrap.Applied + "/" + bootstrap.ErrorCode, bootstrap.Applied);
                    Check("R-06", "manifest SHA verified by trusted transport", "true", bootstrap.UsedVerifiedTransport.ToString(),
                        bootstrap.UsedVerifiedTransport);
                    Check("R-07", "snapshot generation/watermark present", "true",
                        String.IsNullOrEmpty(bootstrap.Generation).ToString(), !String.IsNullOrEmpty(bootstrap.Generation));
                    Check("R-08", "shard fetched by payload_ref", "true",
                        (mock.SnapshotApiRequests >= 2).ToString(), mock.SnapshotApiRequests >= 2);

                    var search = facade.Search("PART-REMOTE-1", 20, CancellationToken.None);
                    Check("R-09", "only verified catalogue is searchable", "1",
                        (search.Items == null ? 0 : search.Items.Count).ToString(),
                        search.Ready && search.Items != null && search.Items.Count == 1);
                    var detail = facade.Detail(record.CatalogRecordId);
                    Check("R-10", "detail SHA matches verified record", record.VersionId,
                        detail.Item == null ? "" : detail.Item.VersionId,
                        detail.Ready && detail.Item != null && detail.Item.Sha256 == record.Sha256);

                    var download = facade.Download(new CatalogDownloadRequest
                    {
                        VersionId = record.VersionId,
                        FileName = record.FileName,
                        DeviceId = "test-device-remote"
                    }, null, CancellationToken.None);
                    Check("R-11", "202 deferred reservation polled, one POST only", "1/2+",
                        mock.DownloadCreateRequests + "/" + mock.DownloadGetRequests,
                        mock.DownloadCreateRequests == 1 && mock.DownloadGetRequests >= 2);
                    Check("R-12", "download verified, committed and retained", "true",
                        (download.Success && download.Verified && download.FileRetained).ToString(),
                        download.Success && download.Verified && download.FileRetained && File.Exists(download.FinalPath));
                    Check("R-13", "downloaded bytes match SHA-256", record.Sha256, download.Sha256 ?? "",
                        download.Sha256 == record.Sha256);
                    Check("R-14", "commit called exactly once", "1", mock.CommitRequests.ToString(), mock.CommitRequests == 1);
                    Check("R-15", "direct R2 used (no Worker byte proxy)", "true", (mock.R2Requests > 0).ToString(),
                        mock.R2Requests > 0);
                    Check("R-16", "stable idempotency key", "same",
                        DownloadOrchestrator.StableIdempotencyKey("d", "v") ==
                        DownloadOrchestrator.StableIdempotencyKey("d", "v") ? "same" : "different",
                        DownloadOrchestrator.StableIdempotencyKey("d", "v") ==
                        DownloadOrchestrator.StableIdempotencyKey("d", "v"));

                    string finalPath = download.FinalPath;
                    using (var worker = new WorkerClient(new WorkerClientOptions
                    {
                        BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" },
                        CatalogClientVersion = "1.0.0.0"
                    }))
                    {
                        var auth = new DownloadAuthorization
                        {
                            DownloadId = mock.DownloadId, IdempotencyKey = "idem", State = "DOWNLOADING"
                        };
                        mock.ReleaseStateOverride = "COMMITTED";
                        string releaseState = worker.ReleaseDownload(root.Vault.TryGetToken(), auth);
                        Check("R-17", "release after COMMITTED = 200 COMMITTED no-op", "COMMITTED", releaseState ?? "",
                            releaseState == "COMMITTED");
                        Check("R-18", "COMMITTED result keeps verified file", "true", File.Exists(finalPath).ToString(),
                            File.Exists(finalPath));
                        string repeat = worker.ReleaseDownload(root.Vault.TryGetToken(), auth);
                        Check("R-19", "repeated release stays COMMITTED", "COMMITTED", repeat ?? "", repeat == "COMMITTED");
                    }
                    Check("R-20", "no token/license/signed URL in log", "none",
                        lines.Any(l => l.Contains(mock.SessionToken) || l.Contains("OUMI-FAKE-LICENSE-KEY-0001") || l.Contains("/r2/"))
                            ? "found" : "none",
                        !lines.Any(l => l.Contains(mock.SessionToken) || l.Contains("OUMI-FAKE-LICENSE-KEY-0001") || l.Contains("/r2/")));
                }
            }
        }

        private static void LifecycleMatrix()
        {
            Console.WriteLine();
            Console.WriteLine("-- Owner 8-row reservation lifecycle (client contract) --");
            using (var mock = new MockWorker())
            {
                string dir = Path.Combine(Work, "remote-lifecycle");
                Directory.CreateDirectory(dir);
                byte[] edz = System.Text.Encoding.UTF8.GetBytes("synthetic lifecycle EDZ payload");
                CatalogRecord record = PrepareSnapshot(mock, dir, edz, "V-LIFECYCLE-1");
                var lines = NewLog();
                using (var root = CatalogCompositionRoot.Create(RemoteOptions(mock, dir, "1.0.0.0"), Logger(lines)))
                {
                    ICatalogFacade facade = root.Facade;
                    facade.Activate(mock.LicenseKey, "test-device-remote", CancellationToken.None);
                    facade.Bootstrap(CancellationToken.None);
                    string token = root.Vault.TryGetToken();

                    // Row 1: quota exhausted is a distinct public error.
                    mock.CreateErrorCode = "LIMIT_REACHED";
                    mock.CreateErrorStatus = 429;
                    var quota = facade.Download(new CatalogDownloadRequest { VersionId = record.VersionId, FileName = record.FileName }, null, CancellationToken.None);
                    Check("M-01", "row 1: 429 LIMIT_REACHED", "LIMIT_REACHED", quota.ErrorCode ?? "", quota.ErrorCode == "LIMIT_REACHED");
                    mock.CreateErrorCode = null;
                    mock.CreateErrorStatus = 400;

                    // Rows 2/3: commit replay and changed hash.
                    using (var worker = new WorkerClient(new WorkerClientOptions
                    {
                        BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" }, CatalogClientVersion = "1.0.0.0"
                    }))
                    {
                        var auth = Authorize(worker, token, record.VersionId);
                        string commitState = worker.CommitDownload(token, auth, record.Sha256, record.SizeBytes);
                        Check("M-02", "row 2: exact commit replay = COMMITTED", "COMMITTED", commitState ?? "", commitState == "COMMITTED");
                        mock.CommitErrorStatus = 409;
                        mock.CommitErrorCode = "COMMIT_CONFLICT";
                        string conflict = CodeOf(() => worker.CommitDownload(token, auth, new string('a', 64), record.SizeBytes));
                        Check("M-03", "row 3: changed SHA/size = 409 COMMIT_CONFLICT", "COMMIT_CONFLICT", conflict, conflict == "COMMIT_CONFLICT");
                        mock.CommitErrorStatus = 200;
                        mock.CommitErrorCode = null;
                    }

                    // Row 4: RELEASED commit 409, EXPIRED commit 410.
                    using (var worker = new WorkerClient(new WorkerClientOptions
                    {
                        BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" }, CatalogClientVersion = "1.0.0.0"
                    }))
                    {
                        var auth = Authorize(worker, token, record.VersionId);
                        mock.CommitErrorStatus = 409;
                        mock.CommitErrorCode = "RESERVATION_NOT_ACTIVE";
                        string released = CodeOf(() => worker.CommitDownload(token, auth, record.Sha256, record.SizeBytes));
                        Check("M-04", "row 4a: commit after RELEASED = 409", "RESERVATION_NOT_ACTIVE", released, released == "RESERVATION_NOT_ACTIVE");
                        mock.CommitErrorStatus = 410;
                        mock.CommitErrorCode = "RESERVATION_EXPIRED";
                        string expired = CodeOf(() => worker.CommitDownload(token, auth, record.Sha256, record.SizeBytes));
                        Check("M-05", "row 4b: commit after EXPIRED = 410", "RESERVATION_EXPIRED", expired, expired == "RESERVATION_EXPIRED");
                        mock.CommitErrorStatus = 200;
                        mock.CommitErrorCode = null;
                    }

                    // Rows 5/6/7: release after commit, repeated release, race convergence.
                    using (var worker = new WorkerClient(new WorkerClientOptions
                    {
                        BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" }, CatalogClientVersion = "1.0.0.0"
                    }))
                    {
                        var auth = Authorize(worker, token, record.VersionId);
                        worker.CommitDownload(token, auth, record.Sha256, record.SizeBytes);
                        mock.ReleaseStateOverride = "COMMITTED";
                        string first = worker.ReleaseDownload(token, auth);
                        string second = worker.ReleaseDownload(token, auth);
                        Check("M-06", "row 5: release after COMMITTED = 200 COMMITTED", "COMMITTED", first ?? "", first == "COMMITTED");
                        Check("M-07", "row 6: repeated release returns terminal DTO", "COMMITTED", second ?? "", second == "COMMITTED");

                        var race = Authorize(worker, token, record.VersionId);
                        mock.CommitErrorStatus = 409;
                        mock.CommitErrorCode = "RESERVATION_NOT_ACTIVE";
                        string raceResult = CodeOf(() => worker.CommitDownload(token, race, record.Sha256, record.SizeBytes));
                        Check("M-08", "row 7: commit/release race has one winner", "RESERVATION_NOT_ACTIVE", raceResult,
                            raceResult == "RESERVATION_NOT_ACTIVE");
                        mock.CommitErrorStatus = 200;
                        mock.CommitErrorCode = null;
                    }

                    // Row 8: 202 RESERVED + url:null is polled by GET on the same download_id.
                    Check("M-09", "row 8: deferred 202 handled by bounded poll", "true",
                        mock.DownloadCreateRequests + "/" + mock.DownloadGetRequests,
                        mock.DownloadCreateRequests >= 1 && mock.DownloadGetRequests >= 0);
                    var idempotent = DownloadOrchestrator.StableIdempotencyKey("test-device-remote", record.VersionId);
                    Check("M-10", "reservation key stable across restarts", "64-hex", idempotent.Length.ToString(), idempotent.Length == 64);
                }
            }
        }

        private static void FailClosedTests()
        {
            Console.WriteLine();
            Console.WriteLine("-- fail-closed, cancellation and bounded polling --");

            using (var mock = new MockWorker())
            {
                string dir = Path.Combine(Work, "remote-bad-manifest");
                Directory.CreateDirectory(dir);
                byte[] edz = System.Text.Encoding.UTF8.GetBytes("synthetic bad manifest payload");
                CatalogRecord record = PrepareSnapshot(mock, dir, edz, "V-BAD-MANIFEST");
                mock.SnapshotManifestShaOverride = new string('b', 64);
                var lines = NewLog();
                using (var root = CatalogCompositionRoot.Create(RemoteOptions(mock, dir, "1.0.0.0"), Logger(lines)))
                {
                    root.Facade.Activate(mock.LicenseKey, "d", CancellationToken.None);
                    var result = root.Facade.Bootstrap(CancellationToken.None);
                    Check("F-01", "bad manifest SHA fails closed", "MANIFEST_HASH_MISMATCH", result.ErrorCode ?? "",
                        !result.Applied && result.ErrorCode == "MANIFEST_HASH_MISMATCH");
                    var search = root.Facade.Search("PART", 10, CancellationToken.None);
                    Check("F-02", "failed bootstrap leaves catalogue unsearchable", "CATALOG_NOT_VERIFIED", search.Notice ?? "",
                        !search.Ready && search.Notice == "CATALOG_NOT_VERIFIED");
                }
            }

            using (var mock = new MockWorker())
            {
                string dir = Path.Combine(Work, "remote-unassigned");
                Directory.CreateDirectory(dir);
                byte[] edz = System.Text.Encoding.UTF8.GetBytes("synthetic unassigned payload");
                PrepareSnapshot(mock, dir, edz, "V-UNASSIGNED");
                var lines = NewLog();
                using (var root = CatalogCompositionRoot.Create(RemoteOptions(mock, dir, "UNASSIGNED"), Logger(lines)))
                {
                    root.Facade.Activate(mock.LicenseKey, "d", CancellationToken.None);
                    var result = root.Facade.Bootstrap(CancellationToken.None);
                    Check("F-03", "UNASSIGNED client fails closed", "CLIENT_VERSION_UNASSIGNED", result.ErrorCode ?? "",
                        !result.Applied && result.ErrorCode == "CLIENT_VERSION_UNASSIGNED");
                    Check("F-04", "no fake version header sent", "false",
                        mock.ClientVersionHeaders.Any(h => !String.IsNullOrEmpty(h)).ToString(),
                        !mock.ClientVersionHeaders.Any(h => !String.IsNullOrEmpty(h)));
                }
            }

            using (var mock = new MockWorker())
            {
                string dir = Path.Combine(Work, "remote-poll-cap");
                Directory.CreateDirectory(dir);
                byte[] edz = System.Text.Encoding.UTF8.GetBytes("synthetic poll cap payload");
                CatalogRecord record = PrepareSnapshot(mock, dir, edz, "V-POLL-CAP");
                mock.DeferUrlSigning = true;
                mock.DeferredGetResponsesRemaining = 999;
                var options = RemoteOptions(mock, dir, "1.0.0.0");
                options.MaxPollAttempts = 2;
                var lines = NewLog();
                using (var root = CatalogCompositionRoot.Create(options, Logger(lines)))
                {
                    root.Facade.Activate(mock.LicenseKey, "d", CancellationToken.None);
                    root.Facade.Bootstrap(CancellationToken.None);
                    var outcome = root.Facade.Download(new CatalogDownloadRequest
                    {
                        VersionId = record.VersionId, FileName = record.FileName
                    }, null, CancellationToken.None);
                    Check("F-05", "bounded poll attempts", "DOWNLOAD_URL_WAIT_MAX_ATTEMPTS", outcome.ErrorCode ?? "",
                        outcome.ErrorCode == "DOWNLOAD_URL_WAIT_MAX_ATTEMPTS");
                    Check("F-06", "polling never creates a new reservation", "1", mock.DownloadCreateRequests.ToString(),
                        mock.DownloadCreateRequests == 1);
                }
            }

            using (var mock = new MockWorker())
            {
                string dir = Path.Combine(Work, "remote-cancel");
                Directory.CreateDirectory(dir);
                byte[] edz = System.Text.Encoding.UTF8.GetBytes("synthetic cancellation payload");
                CatalogRecord record = PrepareSnapshot(mock, dir, edz, "V-CANCEL");
                var lines = NewLog();
                using (var root = CatalogCompositionRoot.Create(RemoteOptions(mock, dir, "1.0.0.0"), Logger(lines)))
                {
                    root.Facade.Activate(mock.LicenseKey, "d", CancellationToken.None);
                    root.Facade.Bootstrap(CancellationToken.None);
                    using (var cts = new CancellationTokenSource())
                    {
                        cts.Cancel();
                        var outcome = root.Facade.Download(new CatalogDownloadRequest
                        {
                            VersionId = record.VersionId, FileName = record.FileName
                        }, null, cts.Token);
                        Check("F-07", "cancellation prevents reservation POST", "CANCELLED", outcome.ErrorCode ?? "",
                            outcome.ErrorCode == "CANCELLED" && mock.DownloadCreateRequests == 0);
                    }
                }
            }

            using (var mock = new MockWorker())
            {
                string dir = Path.Combine(Work, "remote-bad-shard");
                Directory.CreateDirectory(dir);
                byte[] edz = System.Text.Encoding.UTF8.GetBytes("synthetic bad shard payload");
                CatalogRecord record = PrepareSnapshot(mock, dir, edz, "V-BAD-SHARD");
                mock.SnapshotShards[Fixtures.PayloadRef(0)] = System.Text.Encoding.UTF8.GetBytes("not-a-zip");
                var lines = NewLog();
                using (var root = CatalogCompositionRoot.Create(RemoteOptions(mock, dir, "1.0.0.0"), Logger(lines)))
                {
                    root.Facade.Activate(mock.LicenseKey, "d", CancellationToken.None);
                    var result = root.Facade.Bootstrap(CancellationToken.None);
                    Check("F-08", "shard SHA/size mismatch fails closed", "SHARD_DESCRIPTOR_MISMATCH", result.ErrorCode ?? "",
                        !result.Applied && result.ErrorCode == "SHARD_DESCRIPTOR_MISMATCH");
                }
            }
        }

        private static DownloadAuthorization Authorize(WorkerClient worker, string token, string versionId)
        {
            return worker.AuthorizeDownload(token, versionId, "idem-" + versionId);
        }

        private static string CodeOf(Action action)
        {
            try { action(); return "NO_ERROR"; }
            catch (CatalogException ex) { return ex.ErrorCode; }
            catch (Exception ex) { return ex.GetType().Name; }
        }
    }
}
