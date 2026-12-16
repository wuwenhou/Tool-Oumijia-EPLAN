using System;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Oumijia.CatalogClient
{
    /// <summary>Signed URLs, license keys and session tokens must never reach logs or persistent state.</summary>
    public static class Redaction
    {
        public const string Mask = "[REDACTED]";

        public static string RedactUrl(string url)
        {
            if (String.IsNullOrEmpty(url)) return "";
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return Mask;
            return uri.Scheme + "://" + uri.Host + (uri.IsDefaultPort ? "" : ":" + uri.Port) + uri.AbsolutePath;
        }

        public static string RedactSecrets(string text, IEnumerable<string> secrets)
        {
            if (String.IsNullOrEmpty(text)) return text;
            string result = text;
            foreach (string secret in (secrets ?? Enumerable.Empty<string>())
                .Where(s => !String.IsNullOrEmpty(s)).OrderByDescending(s => s.Length))
                result = result.Replace(secret, Mask);
            return result;
        }
    }

    public static class CatalogUrlPolicy
    {
        public static Uri Validate(string url, IEnumerable<string> allowedHosts, bool allowLoopbackHttp)
        {
            Uri uri;
            if (!Uri.TryCreate(url ?? "", UriKind.Absolute, out uri))
                throw new CatalogException("URL_INVALID", "URL is invalid.");
            if (!String.IsNullOrEmpty(uri.UserInfo))
                throw new CatalogException("URL_USERINFO_REJECTED", "URL must not contain user information.");
            if (!String.IsNullOrEmpty(uri.Fragment))
                throw new CatalogException("URL_FRAGMENT_REJECTED", "URL must not contain a fragment.");
            if (uri.Scheme == Uri.UriSchemeHttps) { }
            else if (uri.Scheme == Uri.UriSchemeHttp && allowLoopbackHttp && uri.IsLoopback) { }
            else throw new CatalogException("HTTPS_REQUIRED", "Only HTTPS is allowed (loopback HTTP in tests only).");

            bool hostAllowed = (allowedHosts ?? Enumerable.Empty<string>())
                .Any(h => String.Equals(h, uri.Host, StringComparison.OrdinalIgnoreCase));
            if (!hostAllowed && !(allowLoopbackHttp && uri.IsLoopback))
                throw new CatalogException("HOST_NOT_ALLOWED", "Host is not in the expected allow-list: " + uri.Host);
            return uri;
        }
    }

    public sealed class SessionActivation
    {
        public string SessionToken { get; set; }
        public DateTime ExpiresAtUtc { get; set; }
        public string LicenseRef { get; set; }
    }

    public sealed class DownloadAuthorization
    {
        public string DownloadId { get; set; }
        public string State { get; set; }
        public DateTime ReservationExpiresAtUtc { get; set; }
        public DateTime DownloadUrlExpiresAtUtc { get; set; }
        public string DownloadUrl { get; set; }       // bearer secret; memory only
        public string ExpectedSha256 { get; set; }
        public long ExpectedSizeBytes { get; set; }
        public Dictionary<string, string> RequiredHeaders { get; set; }
        public string IdempotencyKey { get; set; }
    }

    public sealed class WorkerClientOptions
    {
        public string BaseUrl { get; set; }
        public IReadOnlyCollection<string> AllowedHosts { get; set; }
        public bool AllowLoopbackHttp { get; set; } = true;
        public int TimeoutMs { get; set; } = 15000;
        /// <summary>X-OUMIJIA-Catalog-Client-Version value; UNASSIGNED for Tool 0.7.3.</summary>
        public string CatalogClientVersion { get; set; }
    }

    /// <summary>
    /// Customer flow: one OUMIJIA License Key only. The license key is transient; only the short-lived
    /// session token is retained (DPAPI). Consumes the Backend API DTO §6 candidate; no Worker route is
    /// enabled and the cross-workstream DTO remains DRAFT / NOT FROZEN.
    /// </summary>
    public sealed class WorkerClient : IDisposable
    {
        private readonly HttpClient _http;
        private readonly WorkerClientOptions _options;

        public WorkerClient(WorkerClientOptions options)
        {
            if (options == null || String.IsNullOrWhiteSpace(options.BaseUrl)) throw new ArgumentException("BaseUrl is required.", "options");
            _options = options;
            // Never route catalog or signed-URL traffic through an ambient system proxy.
            var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
            _http = new HttpClient(handler) { Timeout = TimeSpan.FromMilliseconds(options.TimeoutMs) };
        }

        public SessionActivation Activate(string licenseKey, string deviceId, string clientVersion)
        {
            if (String.IsNullOrWhiteSpace(licenseKey)) throw new CatalogException("LICENSE_KEY_REQUIRED", "License key is required.");
            var body = new Dictionary<string, object>
            {
                ["license_key"] = licenseKey,
                ["device_id"] = deviceId ?? "",
                ["client_version"] = clientVersion ?? ""
            };
            Dictionary<string, object> response = PostJson("/api/v1/session/activate", body, null);
            return new SessionActivation
            {
                SessionToken = Str(response, "session_token"),
                ExpiresAtUtc = Date(response, "expires_at"),
                LicenseRef = Str(response, "license_ref")
            };
        }

        public DownloadAuthorization AuthorizeDownload(string sessionToken, string versionId, string idempotencyKey)
        {
            if (String.IsNullOrWhiteSpace(sessionToken)) throw new CatalogException("SESSION_REQUIRED", "Session token is required.");
            if (String.IsNullOrWhiteSpace(versionId)) throw new CatalogException("VERSION_ID_REQUIRED", "version_id is required.");
            string key = String.IsNullOrWhiteSpace(idempotencyKey) ? Guid.NewGuid().ToString("N") : idempotencyKey;
            var body = new Dictionary<string, object>
            {
                ["version_id"] = versionId
            };
            Dictionary<string, object> response = PostJson("/api/v1/downloads", body,
                new Dictionary<string, string>
                {
                    ["Authorization"] = "Bearer " + sessionToken,
                    ["Idempotency-Key"] = key
                });
            return ParseDownloadAuthorization(response, key);
        }

        /// <summary>
        /// Retrieves the current state/URL for the same download_id. This is the only
        /// renewal path: it never creates a second reservation or a new idempotency key.
        /// </summary>
        public DownloadAuthorization GetDownloadAuthorization(string sessionToken, DownloadAuthorization current)
        {
            return GetDownloadAuthorization(sessionToken, current, CancellationToken.None);
        }

        public DownloadAuthorization GetDownloadAuthorization(
            string sessionToken, DownloadAuthorization current, CancellationToken cancellationToken)
        {
            if (String.IsNullOrWhiteSpace(sessionToken)) throw new CatalogException("SESSION_REQUIRED", "Session token is required.");
            if (current == null || String.IsNullOrWhiteSpace(current.DownloadId))
                throw new CatalogException("DOWNLOAD_ID_REQUIRED", "download_id is required.");
            cancellationToken.ThrowIfCancellationRequested();
            string relative = "/api/v1/downloads/" + Uri.EscapeDataString(current.DownloadId);
            Dictionary<string, object> response = GetJson(relative,
                new Dictionary<string, string> { ["Authorization"] = "Bearer " + sessionToken }, cancellationToken);
            DownloadAuthorization renewed = ParseDownloadAuthorization(response, current.IdempotencyKey);
            if (!String.Equals(current.DownloadId, renewed.DownloadId, StringComparison.Ordinal))
                throw new CatalogException("DOWNLOAD_RENEWAL_SCOPE_MISMATCH", "URL refresh returned a different download_id.");
            return renewed;
        }

        /// <summary>
        /// Polls GET for the same server-issued download_id after a 202 RESERVED response.
        /// It never creates another reservation or changes the Idempotency-Key. The wait is
        /// bounded by both the caller timeout and the original reservation expiry.
        /// </summary>
        public DownloadAuthorization WaitForDownloadAuthorization(
            string sessionToken, DownloadAuthorization current, CancellationToken cancellationToken)
        {
            return WaitForDownloadAuthorization(sessionToken, current,
                TimeSpan.FromSeconds(30), TimeSpan.FromMilliseconds(500), 60, cancellationToken);
        }

        public DownloadAuthorization WaitForDownloadAuthorization(
            string sessionToken,
            DownloadAuthorization current,
            TimeSpan timeout,
            TimeSpan pollInterval,
            int maxPollAttempts,
            CancellationToken cancellationToken)
        {
            if (String.IsNullOrWhiteSpace(sessionToken))
                throw new CatalogException("SESSION_REQUIRED", "Session token is required.");
            if (current == null || String.IsNullOrWhiteSpace(current.DownloadId))
                throw new CatalogException("DOWNLOAD_ID_REQUIRED", "download_id is required.");
            if (timeout < TimeSpan.FromMilliseconds(100) || timeout > TimeSpan.FromMinutes(10))
                throw new CatalogException("DOWNLOAD_WAIT_TIMEOUT_INVALID", "Wait timeout must be between 100 ms and 10 minutes.");
            if (pollInterval < TimeSpan.FromMilliseconds(100) || pollInterval > TimeSpan.FromSeconds(5))
                throw new CatalogException("DOWNLOAD_WAIT_INTERVAL_INVALID", "Poll interval must be between 100 ms and 5 seconds.");
            if (maxPollAttempts < 1 || maxPollAttempts > 120)
                throw new CatalogException("DOWNLOAD_WAIT_ATTEMPTS_INVALID", "Poll attempts must be between 1 and 120.");

            EnsureReservationIdentity(current);
            if (String.Equals(current.State, "DOWNLOADING", StringComparison.Ordinal))
            {
                ValidateReadyAuthorization(current);
                return current;
            }
            if (String.Equals(current.State, "COMMITTED", StringComparison.Ordinal))
                throw new CatalogException("DOWNLOAD_ALREADY_COMMITTED", "This download is already committed.");
            if (String.Equals(current.State, "RELEASED", StringComparison.Ordinal))
                throw new CatalogException("RESERVATION_NOT_ACTIVE", "This reservation has been released.");
            if (String.Equals(current.State, "EXPIRED", StringComparison.Ordinal))
                throw new CatalogException("RESERVATION_EXPIRED", "This reservation has expired.");
            if (!String.Equals(current.State, "RESERVED", StringComparison.Ordinal) ||
                !String.IsNullOrEmpty(current.DownloadUrl))
                throw new CatalogException("DOWNLOAD_STATE_INVALID", "Only a URL-less RESERVED authorization can be polled.");

            TimeSpan reservationRemaining = current.ReservationExpiresAtUtc - DateTime.UtcNow;
            if (reservationRemaining <= TimeSpan.Zero)
                throw new CatalogException("RESERVATION_EXPIRED", "The download reservation has expired.");

            using (var timeoutSource = new CancellationTokenSource(timeout))
            using (var reservationSource = new CancellationTokenSource(reservationRemaining))
            using (var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(
                cancellationToken, timeoutSource.Token, reservationSource.Token))
            {
                var elapsed = Stopwatch.StartNew();
                int attempts = 0;
                DownloadAuthorization pending = current;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (pending.ReservationExpiresAtUtc <= DateTime.UtcNow)
                        throw new CatalogException("RESERVATION_EXPIRED", "The download reservation has expired.");
                    if (elapsed.Elapsed >= timeout)
                        throw new CatalogException("DOWNLOAD_URL_WAIT_TIMEOUT", "Timed out waiting for a signed download URL.");
                    if (attempts >= maxPollAttempts)
                        throw new CatalogException("DOWNLOAD_URL_WAIT_MAX_ATTEMPTS", "The signed download URL was not ready within the poll limit.");

                    attempts++;
                    DownloadAuthorization renewed;
                    try
                    {
                        renewed = GetDownloadAuthorization(sessionToken, pending, linkedSource.Token);
                    }
                    catch (OperationCanceledException)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (reservationSource.IsCancellationRequested || pending.ReservationExpiresAtUtc <= DateTime.UtcNow)
                            throw new CatalogException("RESERVATION_EXPIRED", "The download reservation expired while waiting for its URL.");
                        if (timeoutSource.IsCancellationRequested || elapsed.Elapsed >= timeout)
                            throw new CatalogException("DOWNLOAD_URL_WAIT_TIMEOUT", "Timed out waiting for a signed download URL.");
                        throw;
                    }

                    EnsureSameReservationScope(pending, renewed);
                    if (String.Equals(renewed.State, "DOWNLOADING", StringComparison.Ordinal))
                    {
                        ValidateReadyAuthorization(renewed);
                        return renewed;
                    }
                    if (String.Equals(renewed.State, "COMMITTED", StringComparison.Ordinal))
                        throw new CatalogException("DOWNLOAD_ALREADY_COMMITTED", "This download was committed before a URL became available.");
                    if (String.Equals(renewed.State, "RELEASED", StringComparison.Ordinal))
                        throw new CatalogException("RESERVATION_NOT_ACTIVE", "This reservation was released before a URL became available.");
                    if (String.Equals(renewed.State, "EXPIRED", StringComparison.Ordinal))
                        throw new CatalogException("RESERVATION_EXPIRED", "This reservation expired before a URL became available.");
                    if (!String.Equals(renewed.State, "RESERVED", StringComparison.Ordinal) ||
                        !String.IsNullOrEmpty(renewed.DownloadUrl))
                        throw new CatalogException("DOWNLOAD_STATE_INVALID", "Worker returned an invalid state while waiting for the URL.");

                    pending = renewed;
                    cancellationToken.ThrowIfCancellationRequested();
                    TimeSpan remainingTimeout = timeout - elapsed.Elapsed;
                    TimeSpan remainingReservation = pending.ReservationExpiresAtUtc - DateTime.UtcNow;
                    if (remainingReservation <= TimeSpan.Zero)
                        throw new CatalogException("RESERVATION_EXPIRED", "The download reservation expired while waiting for its URL.");
                    TimeSpan delay = pollInterval;
                    if (remainingTimeout < delay) delay = remainingTimeout;
                    if (remainingReservation < delay) delay = remainingReservation;
                    if (linkedSource.Token.WaitHandle.WaitOne(delay))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (reservationSource.IsCancellationRequested || pending.ReservationExpiresAtUtc <= DateTime.UtcNow)
                            throw new CatalogException("RESERVATION_EXPIRED", "The download reservation expired while waiting for its URL.");
                        if (timeoutSource.IsCancellationRequested || elapsed.Elapsed >= timeout)
                            throw new CatalogException("DOWNLOAD_URL_WAIT_TIMEOUT", "Timed out waiting for a signed download URL.");
                    }
                }
            }
        }

        private static void EnsureReservationIdentity(DownloadAuthorization authorization)
        {
            if (authorization.ReservationExpiresAtUtc == DateTime.MinValue)
                throw new CatalogException("RESERVATION_EXPIRY_MISSING", "Reservation expiry is missing.");
            if (String.IsNullOrWhiteSpace(authorization.IdempotencyKey))
                throw new CatalogException("IDEMPOTENCY_KEY_MISSING", "The original idempotency key is missing.");
            if (String.IsNullOrWhiteSpace(authorization.ExpectedSha256) || authorization.ExpectedSha256.Length != 64 ||
                !authorization.ExpectedSha256.All(Uri.IsHexDigit) ||
                !String.Equals(authorization.ExpectedSha256, authorization.ExpectedSha256.ToLowerInvariant(), StringComparison.Ordinal))
                throw new CatalogException("DOWNLOAD_SHA256_INVALID", "The expected SHA-256 is invalid.");
            if (authorization.ExpectedSizeBytes <= 0)
                throw new CatalogException("DOWNLOAD_SIZE_INVALID", "The expected download size is invalid.");
            if (String.IsNullOrWhiteSpace(authorization.DownloadId))
                throw new CatalogException("DOWNLOAD_ID_REQUIRED", "download_id is required.");
        }

        private static void EnsureSameReservationScope(DownloadAuthorization previous, DownloadAuthorization renewed)
        {
            if (!String.Equals(previous.DownloadId, renewed.DownloadId, StringComparison.Ordinal) ||
                !String.Equals(previous.IdempotencyKey, renewed.IdempotencyKey, StringComparison.Ordinal) ||
                !String.Equals(previous.ExpectedSha256, renewed.ExpectedSha256, StringComparison.Ordinal) ||
                previous.ExpectedSizeBytes != renewed.ExpectedSizeBytes ||
                previous.ReservationExpiresAtUtc != renewed.ReservationExpiresAtUtc)
                throw new CatalogException("DOWNLOAD_RENEWAL_SCOPE_MISMATCH", "URL polling changed the original reservation scope.");
        }

        private void ValidateReadyAuthorization(DownloadAuthorization authorization)
        {
            EnsureReservationIdentity(authorization);
            if (!String.Equals(authorization.State, "DOWNLOADING", StringComparison.Ordinal))
                throw new CatalogException("DOWNLOAD_NOT_READY", "The download is not in DOWNLOADING state.");
            if (String.IsNullOrWhiteSpace(authorization.DownloadUrl))
                throw new CatalogException("DOWNLOAD_URL_MISSING", "The signed download URL is missing.");
            if (authorization.DownloadUrlExpiresAtUtc == DateTime.MinValue)
                throw new CatalogException("DOWNLOAD_URL_EXPIRY_MISSING", "Signed URL expiry is missing.");
            DateTime now = DateTime.UtcNow;
            if (authorization.ReservationExpiresAtUtc <= now)
                throw new CatalogException("RESERVATION_EXPIRED", "The download reservation has expired.");
            if (authorization.DownloadUrlExpiresAtUtc <= now)
                throw new CatalogException("DOWNLOAD_URL_EXPIRED", "The signed download URL is already expired.");
            if (authorization.DownloadUrlExpiresAtUtc >= authorization.ReservationExpiresAtUtc)
                throw new CatalogException("DOWNLOAD_URL_TTL_INVALID", "Signed URL lifetime must be shorter than reservation lifetime.");
            CatalogUrlPolicy.Validate(authorization.DownloadUrl, _options.AllowedHosts, _options.AllowLoopbackHttp);
        }

        /// <summary>Completion assertion after local size/SHA verification. Server-side quota commit is authoritative.</summary>
        public string CommitDownload(string sessionToken, DownloadAuthorization current, string sha256, long sizeBytes)
        {
            if (current == null || String.IsNullOrWhiteSpace(current.DownloadId))
                throw new CatalogException("DOWNLOAD_ID_REQUIRED", "download_id is required.");
            var body = new Dictionary<string, object> { ["sha256"] = sha256, ["size_bytes"] = sizeBytes };
            Dictionary<string, object> response = PostJson(
                "/api/v1/downloads/" + Uri.EscapeDataString(current.DownloadId) + "/commit", body,
                new Dictionary<string, string> { ["Authorization"] = "Bearer " + sessionToken });
            return Str(response, "state");
        }

        /// <summary>
        /// Releases the server reservation (no quota charge). Returns the public terminal state:
        /// RELEASED, or COMMITTED when the Owner no-op rule applies after an already-committed download.
        /// A 200 COMMITTED result is terminal success; callers must not discard a verified file.
        /// </summary>
        public string ReleaseDownload(string sessionToken, DownloadAuthorization current)
        {
            if (current == null || String.IsNullOrWhiteSpace(current.DownloadId))
                throw new CatalogException("DOWNLOAD_ID_REQUIRED", "download_id is required.");
            Dictionary<string, object> response = SendJson(HttpMethod.Delete,
                "/api/v1/downloads/" + Uri.EscapeDataString(current.DownloadId), null,
                new Dictionary<string, string> { ["Authorization"] = "Bearer " + sessionToken });
            return Str(response, "state");
        }

        private static DownloadAuthorization ParseDownloadAuthorization(Dictionary<string, object> response, string idempotencyKey)
        {
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            object rawHeaders;
            if (response.TryGetValue("required_headers", out rawHeaders) && rawHeaders is Dictionary<string, object>)
                foreach (var kv in (Dictionary<string, object>)rawHeaders) headers[kv.Key] = Convert.ToString(kv.Value);
            return new DownloadAuthorization
            {
                DownloadId = Str(response, "download_id"),
                State = Str(response, "state"),
                ReservationExpiresAtUtc = Date(response, "expires_at"),
                DownloadUrlExpiresAtUtc = Date(response, "url_expires_at"),
                DownloadUrl = Str(response, "url"),
                ExpectedSha256 = Str(response, "expected_sha256"),
                ExpectedSizeBytes = Long(response, "expected_size_bytes"),
                RequiredHeaders = headers,
                IdempotencyKey = idempotencyKey
            };
        }

        private Dictionary<string, object> PostJson(string relative, object body, IDictionary<string, string> headers)
        {
            return SendJson(HttpMethod.Post, relative, body, headers);
        }

        private Dictionary<string, object> GetJson(string relative, IDictionary<string, string> headers,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            return SendJson(HttpMethod.Get, relative, null, headers, cancellationToken);
        }

        private Dictionary<string, object> SendJson(HttpMethod method, string relative, object body,
            IDictionary<string, string> headers, CancellationToken cancellationToken = default(CancellationToken))
        {
            Uri baseUri;
            if (!Uri.TryCreate(_options.BaseUrl, UriKind.Absolute, out baseUri))
                throw new CatalogException("URL_INVALID", "Worker base URL is invalid.");
            Uri uri = CatalogUrlPolicy.Validate(new Uri(baseUri, relative).ToString(), _options.AllowedHosts, _options.AllowLoopbackHttp);
            var serializer = new JavaScriptSerializer();
            try
            {
            using (var request = new HttpRequestMessage(method, uri))
            {
                if (body != null)
                    request.Content = new StringContent(serializer.Serialize(body), Encoding.UTF8, "application/json");
                if (headers != null)
                    foreach (var kv in headers) request.Headers.TryAddWithoutValidation(kv.Key, kv.Value);
                if (!String.IsNullOrEmpty(_options.CatalogClientVersion))
                {
                    Oumijia.EdzReader.Catalog.CatalogClientVersion parsed;
                    if (!Oumijia.EdzReader.Catalog.CatalogClientVersion.TryParse(_options.CatalogClientVersion, out parsed))
                        throw new CatalogException("INVALID_CLIENT_VERSION", "Catalog client version is not canonical MAJOR.MINOR.PATCH.BUILD.");
                    request.Headers.TryAddWithoutValidation("X-OUMIJIA-Catalog-Client-Version", _options.CatalogClientVersion);
                }
                using (HttpResponseMessage response = _http.SendAsync(request, cancellationToken).GetAwaiter().GetResult())
                {
                    string text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    var envelope = serializer.DeserializeObject(text) as Dictionary<string, object>;
                    object rawApiVersion, rawRequestId, rawData, rawError;
                    if (envelope == null ||
                        !envelope.TryGetValue("api_version", out rawApiVersion) ||
                        (!(rawApiVersion is int) && !(rawApiVersion is long)) ||
                        Convert.ToInt32(rawApiVersion, CultureInfo.InvariantCulture) != 1 ||
                        !envelope.TryGetValue("request_id", out rawRequestId) ||
                        !(rawRequestId is string) || String.IsNullOrWhiteSpace((string)rawRequestId) ||
                        !envelope.TryGetValue("data", out rawData) ||
                        !envelope.TryGetValue("error", out rawError))
                        throw new CatalogException("WORKER_ENVELOPE_INVALID",
                            "Worker response does not match the versioned API envelope.");

                    if (rawError != null)
                    {
                        var error = rawError as Dictionary<string, object>;
                        object rawCode;
                        string errorCode = error != null && error.TryGetValue("code", out rawCode) && rawCode != null
                            ? Convert.ToString(rawCode, CultureInfo.InvariantCulture)
                            : "WORKER_ERROR";
                        throw new CatalogException(errorCode,
                            "Worker returned HTTP " + (int)response.StatusCode + " (" + response.ReasonPhrase + ").");
                    }
                    if (!response.IsSuccessStatusCode)
                        throw new CatalogException("WORKER_ERROR",
                            "Worker returned HTTP " + (int)response.StatusCode + " (" + response.ReasonPhrase + ").");

                    var data = rawData as Dictionary<string, object>;
                    if (data == null)
                        throw new CatalogException("WORKER_ENVELOPE_INVALID",
                            "Worker success response must contain an object in data.");
                    return data;
                }
            }
            }
            catch (OperationCanceledException)
            {
                if (cancellationToken.IsCancellationRequested) throw;
                throw new CatalogException("WORKER_TIMEOUT", "Worker request timed out.");
            }
            catch (HttpRequestException) { throw new CatalogException("WORKER_UNAVAILABLE", "Worker is unavailable."); }
        }

        private static string Str(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : null; }
        private static long Long(Dictionary<string, object> d, string k) { object v; return d.TryGetValue(k, out v) && v != null ? Convert.ToInt64(v, CultureInfo.InvariantCulture) : 0; }
        private static DateTime Date(Dictionary<string, object> d, string k)
        {
            DateTime parsed;
            return DateTime.TryParse(Str(d, k), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out parsed)
                ? parsed : DateTime.MinValue;
        }

        public void Dispose() { _http.Dispose(); }
    }

    public sealed class R2DownloadOptions
    {
        public IReadOnlyCollection<string> AllowedHosts { get; set; }
        public bool AllowLoopbackHttp { get; set; } = true;
        public int MaxAttempts { get; set; } = 3;
        public int TimeoutMs { get; set; } = 15000;
        public int ReadWriteTimeoutMs { get; set; } = 120000;
    }

    public sealed class R2DownloadResult
    {
        public string FinalPath { get; set; }
        public string Sha256 { get; set; }
        public long SizeBytes { get; set; }
        public int Attempts { get; set; }
        public long ResumedFrom { get; set; }
    }

    /// <summary>
    /// Direct R2 download to a .part file. Enforces URL policy, blocks redirects by default,
    /// verifies size + SHA-256, and only then atomically renames. Signed URLs are never logged.
    /// </summary>
    public sealed class R2Downloader
    {
        private readonly R2DownloadOptions _options;

        public R2Downloader(R2DownloadOptions options) { _options = options ?? new R2DownloadOptions(); }

        public async Task<R2DownloadResult> DownloadAsync(DownloadAuthorization authorization,
            string destinationFolder, string fileName, Action<long, long> progress,
            Func<DownloadAuthorization> refresh, CancellationToken ct)
        {
            if (authorization == null) throw new ArgumentNullException("authorization");
            Directory.CreateDirectory(destinationFolder);
            string safeName = SafeName(fileName ?? "download.edz");
            string part = Path.Combine(destinationFolder, safeName + ".part");
            int attempts = 0;
            long resumedFrom = 0;

            while (true)
            {
                attempts++;
                DateTime now = DateTime.UtcNow;
                if (authorization.ReservationExpiresAtUtc == DateTime.MinValue)
                    throw new CatalogException("RESERVATION_EXPIRY_MISSING", "Reservation expiry is missing.");
                if (authorization.ReservationExpiresAtUtc <= now)
                {
                    TryDelete(part);
                    throw new CatalogException("RESERVATION_EXPIRED", "The download reservation has expired; a new authorization is required.");
                }
                if (!String.Equals(authorization.State, "DOWNLOADING", StringComparison.Ordinal))
                    throw new CatalogException("DOWNLOAD_NOT_READY", "The download is not in DOWNLOADING state.");
                if (String.IsNullOrEmpty(authorization.DownloadUrl))
                    throw new CatalogException("DOWNLOAD_URL_MISSING", "The signed download URL is missing.");
                if (authorization.DownloadUrlExpiresAtUtc == DateTime.MinValue)
                    throw new CatalogException("DOWNLOAD_URL_EXPIRY_MISSING", "Signed URL expiry is missing.");
                if (authorization.DownloadUrlExpiresAtUtc >= authorization.ReservationExpiresAtUtc)
                    throw new CatalogException("DOWNLOAD_URL_TTL_INVALID", "Signed URL lifetime must be shorter than reservation lifetime.");
                if (authorization.DownloadUrlExpiresAtUtc <= now)
                {
                    if (refresh == null || attempts >= _options.MaxAttempts)
                        throw new CatalogException("DOWNLOAD_URL_EXPIRED", "The signed URL has expired and cannot be renewed under the current reservation.");
                    authorization = RefreshUnderSameReservation(authorization, refresh);
                    continue;
                }
                Uri uri = CatalogUrlPolicy.Validate(authorization.DownloadUrl, _options.AllowedHosts, _options.AllowLoopbackHttp);
                long existing = File.Exists(part) ? new FileInfo(part).Length : 0;
                resumedFrom = resumedFrom == 0 ? existing : resumedFrom;
                var request = (HttpWebRequest)WebRequest.Create(uri);
                request.Method = "GET";
                request.AllowAutoRedirect = false;
                request.Timeout = _options.TimeoutMs;
                request.ReadWriteTimeout = _options.ReadWriteTimeoutMs;
                request.KeepAlive = false;
                request.Proxy = null;
                if (authorization.RequiredHeaders != null)
                    foreach (var kv in authorization.RequiredHeaders) request.Headers[kv.Key] = kv.Value;
                if (existing > 0) request.AddRange(existing);

                try
                {
                    using (var response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false))
                    {
                        int status = (int)response.StatusCode;
                        if (status >= 300 && status < 400)
                            throw new CatalogException("REDIRECT_BLOCKED", "Download redirect was blocked by policy.");
                        if (status != 200 && status != 206)
                            throw new CatalogException("DOWNLOAD_HTTP_ERROR", "Download failed with HTTP " + status + ".");

                        bool append = status == 206 && existing > 0;
                        if (!append) existing = 0;
                        using (Stream input = response.GetResponseStream())
                        using (var output = new FileStream(part, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            long total = response.ContentLength > 0 ? existing + response.ContentLength : 0;
                            long done = existing;
                            var buffer = new byte[81920];
                            int read;
                            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                ct.ThrowIfCancellationRequested();
                                output.Write(buffer, 0, read);
                                done += read;
                                if (progress != null) progress(done, total);
                            }
                        }
                    }
                }
                catch (WebException ex)
                {
                    var http = ex.Response as HttpWebResponse;
                    int status = http == null ? 0 : (int)http.StatusCode;
                    if (http != null) http.Dispose();
                    // HTTP status alone cannot distinguish an expired signed URL from
                    // revoked access, a missing object, or an expired reservation.
                    // Do not renew on generic 403/404/410; reservation state is independent.
                    throw new CatalogException("DOWNLOAD_FAILED", "Download failed (" + (status == 0 ? ex.Status.ToString() : "HTTP " + status) + ").");
                }

                if (authorization.ReservationExpiresAtUtc <= DateTime.UtcNow)
                {
                    TryDelete(part);
                    throw new CatalogException("RESERVATION_EXPIRED", "The download reservation expired before the transfer completed.");
                }
                long actualSize = new FileInfo(part).Length;
                if (actualSize != authorization.ExpectedSizeBytes)
                {
                    TryDelete(part);
                    throw new CatalogException("DOWNLOAD_SIZE_MISMATCH", "Downloaded EDZ size does not match the catalogue record.");
                }
                string hash = Sha256File(part);
                if (!String.Equals(hash, authorization.ExpectedSha256, StringComparison.OrdinalIgnoreCase))
                {
                    TryDelete(part);
                    throw new CatalogException("DOWNLOAD_HASH_MISMATCH", "Downloaded EDZ SHA-256 does not match the catalogue record.");
                }
                string final = Path.Combine(destinationFolder, safeName);
                if (File.Exists(final)) final = Path.Combine(destinationFolder, Path.GetFileNameWithoutExtension(safeName) + "-" + hash.Substring(0, 8) + Path.GetExtension(safeName));
                File.Move(part, final);
                return new R2DownloadResult { FinalPath = final, Sha256 = hash, SizeBytes = actualSize, Attempts = attempts, ResumedFrom = resumedFrom };
            }
        }

        private static DownloadAuthorization RefreshUnderSameReservation(
            DownloadAuthorization current, Func<DownloadAuthorization> refresh)
        {
            DownloadAuthorization renewed = refresh();
            DateTime now = DateTime.UtcNow;
            if (renewed == null)
                throw new CatalogException("DOWNLOAD_RENEWAL_INVALID", "The URL renewal response is missing.");
            if (String.IsNullOrEmpty(current.DownloadId) ||
                !String.Equals(current.DownloadId, renewed.DownloadId, StringComparison.Ordinal) ||
                !String.Equals(current.IdempotencyKey, renewed.IdempotencyKey, StringComparison.Ordinal) ||
                !String.Equals(current.ExpectedSha256, renewed.ExpectedSha256, StringComparison.OrdinalIgnoreCase) ||
                current.ExpectedSizeBytes != renewed.ExpectedSizeBytes)
                throw new CatalogException("DOWNLOAD_RENEWAL_SCOPE_MISMATCH", "URL renewal changed the original download authorization.");
            if (renewed.ReservationExpiresAtUtc == DateTime.MinValue ||
                renewed.ReservationExpiresAtUtc <= now)
                throw new CatalogException("RESERVATION_EXPIRED", "The download reservation expired before URL renewal.");
            if (current.ReservationExpiresAtUtc != DateTime.MinValue &&
                renewed.ReservationExpiresAtUtc > current.ReservationExpiresAtUtc.AddSeconds(1))
                throw new CatalogException("DOWNLOAD_RENEWAL_SCOPE_MISMATCH", "URL renewal must not extend the original reservation.");
            if (renewed.DownloadUrlExpiresAtUtc == DateTime.MinValue ||
                renewed.DownloadUrlExpiresAtUtc <= now ||
                renewed.DownloadUrlExpiresAtUtc >= renewed.ReservationExpiresAtUtc)
                throw new CatalogException("DOWNLOAD_URL_TTL_INVALID", "Renewed URL must be live and expire before the reservation.");
            return renewed;
        }

        private static string SafeName(string name)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(name.Length);
            foreach (char ch in name) sb.Append(invalid.Contains(ch) ? '_' : ch);
            string result = sb.ToString().Trim();
            return result.Length == 0 ? "download.edz" : result;
        }

        private static string Sha256File(string path)
        {
            using (FileStream s = File.OpenRead(path))
            using (var h = SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
        }

        private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
    }

    /// <summary>DPAPI CurrentUser storage for the short-lived session token. Never stores the License Key.</summary>
    public sealed class DpapiSessionStore
    {
        private readonly string _directory;

        public DpapiSessionStore(string directory)
        {
            _directory = directory;
        }

        public void Save(string name, string value)
        {
            Directory.CreateDirectory(_directory);
            byte[] clear = Encoding.UTF8.GetBytes(value ?? "");
            byte[] encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
            Array.Clear(clear, 0, clear.Length);
            File.WriteAllBytes(Path.Combine(_directory, name + ".dpapi"), encrypted);
        }

        public string TryLoad(string name)
        {
            try
            {
                string path = Path.Combine(_directory, name + ".dpapi");
                if (!File.Exists(path)) return null;
                byte[] clear = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
                string value = Encoding.UTF8.GetString(clear);
                Array.Clear(clear, 0, clear.Length);
                return value;
            }
            catch { return null; }
        }

        public void Delete(string name)
        {
            try
            {
                string path = Path.Combine(_directory, name + ".dpapi");
                if (File.Exists(path)) File.Delete(path);
            }
            catch { }
        }
    }
}
