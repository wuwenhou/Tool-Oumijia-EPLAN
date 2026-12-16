using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace Oumijia.CatalogClient
{
    /// <summary>
    /// Snapshot transport that obtains the exact manifest bytes and then resolves
    /// each opaque payload_ref through the authenticated Worker API. The route
    /// shape is a candidate contract and is not enabled in the Worker yet.
    /// </summary>
    public sealed class HttpSnapshotTransportOptions
    {
        public string BaseUrl { get; set; }
        public IReadOnlyCollection<string> ApiAllowedHosts { get; set; }
        public IReadOnlyCollection<string> StorageAllowedHosts { get; set; }
        public string SessionToken { get; set; }
        public string ClientVersion { get; set; }
        public bool AllowLoopbackHttp { get; set; } = true;
        public int TimeoutMs { get; set; } = 30000;
    }

    public interface ITrustedSnapshotTransport : ISnapshotTransport
    {
        string ManifestSha256 { get; }
    }

    public sealed class HttpSnapshotTransport : ITrustedSnapshotTransport, IDisposable
    {
        private readonly HttpClient _http;
        private readonly HttpSnapshotTransportOptions _options;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer
        {
            MaxJsonLength = SnapshotManifest.MaxManifestBytes * 2
        };

        public string ManifestSha256 { get; private set; }

        public HttpSnapshotTransport(HttpSnapshotTransportOptions options)
        {
            if (options == null) throw new ArgumentNullException("options");
            if (String.IsNullOrWhiteSpace(options.BaseUrl))
                throw new ArgumentException("BaseUrl is required.", "options");
            if (String.IsNullOrWhiteSpace(options.SessionToken))
                throw new CatalogException("SESSION_REQUIRED", "A catalogue session token is required.");
            if (String.IsNullOrWhiteSpace(options.ClientVersion))
                throw new CatalogException("CLIENT_VERSION_REQUIRED", "A catalogue client version is required.");

            Uri baseUri;
            if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out baseUri))
                throw new CatalogException("URL_INVALID", "Worker base URL is invalid.");
            CatalogUrlPolicy.Validate(options.BaseUrl, options.ApiAllowedHosts, options.AllowLoopbackHttp);
            _options = options;
            _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            {
                Timeout = TimeSpan.FromMilliseconds(Math.Max(1000, options.TimeoutMs))
            };
        }

        public async Task<byte[]> GetManifestAsync(CancellationToken ct)
        {
            Dictionary<string, object> data = await GetEnvelopeDataAsync(
                "/api/v1/catalog/snapshot/latest", ct).ConfigureAwait(false);

            string encoded = RequiredString(data, "manifest_bytes_base64");
            string expectedSha = RequiredString(data, "manifest_sha256");
            if (!IsSha256(expectedSha))
                throw new CatalogException("MANIFEST_HASH_INVALID", "Worker did not return a canonical manifest SHA-256.");

            byte[] bytes;
            try { bytes = Convert.FromBase64String(encoded); }
            catch (FormatException)
            {
                throw new CatalogException("MANIFEST_BYTES_INVALID", "Worker manifest bytes are not valid base64.");
            }

            if (bytes.Length > SnapshotManifest.MaxManifestBytes)
                throw new CatalogException("MANIFEST_TOO_LARGE", "Manifest exceeds the supported byte limit.");
            string actualSha = Sha256Hex(bytes);
            if (!String.Equals(actualSha, expectedSha, StringComparison.Ordinal))
                throw new CatalogException("MANIFEST_HASH_MISMATCH", "The exact manifest bytes do not match the trusted Worker digest.");

            ManifestSha256 = expectedSha;
            return bytes;
        }

        public async Task<Stream> OpenShardAsync(SnapshotShard shard, CancellationToken ct)
        {
            if (shard == null) throw new ArgumentNullException("shard");
            if (String.IsNullOrWhiteSpace(ManifestSha256))
                throw new CatalogException("MANIFEST_NOT_VERIFIED", "Fetch and verify the snapshot manifest before requesting shards.");
            if (String.IsNullOrWhiteSpace(shard.PayloadRef))
                throw new CatalogException("PAYLOAD_REF_INVALID", "Snapshot shard payload_ref is missing.");
            if (!IsSha256(shard.Sha256) || shard.SizeBytes <= 0)
                throw new CatalogException("SHARD_DESCRIPTOR_INVALID", "Snapshot shard SHA-256 or size is invalid.");

            string relative = "/api/v1/catalog/snapshot/shards/" + Uri.EscapeDataString(shard.PayloadRef);
            Dictionary<string, object> data = await GetEnvelopeDataAsync(relative, ct).ConfigureAwait(false);

            string url = RequiredString(data, "url");
            string returnedSha = RequiredString(data, "sha256");
            long returnedSize = RequiredLong(data, "size_bytes");
            DateTime urlExpires = RequiredDate(data, "url_expires_at");
            if (!String.Equals(returnedSha, shard.Sha256, StringComparison.Ordinal) ||
                returnedSize != shard.SizeBytes)
                throw new CatalogException("SHARD_DESCRIPTOR_MISMATCH", "Resolved shard metadata does not match the trusted manifest.");
            if (urlExpires <= DateTime.UtcNow)
                throw new CatalogException("SHARD_URL_EXPIRED", "Resolved shard URL is already expired.");

            Uri storageUri = CatalogUrlPolicy.Validate(
                url, _options.StorageAllowedHosts, _options.AllowLoopbackHttp);
            var request = new HttpRequestMessage(HttpMethod.Get, storageUri);
            AddRequiredHeaders(request, data);
            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            }
            catch
            {
                request.Dispose();
                throw;
            }

            if (!response.IsSuccessStatusCode)
            {
                response.Dispose();
                request.Dispose();
                throw new CatalogException("SNAPSHOT_SHARD_HTTP_ERROR",
                    "Shard storage returned HTTP " + (int)response.StatusCode + ".");
            }
            if (response.Content.Headers.ContentLength.HasValue &&
                response.Content.Headers.ContentLength.Value != shard.SizeBytes)
            {
                response.Dispose();
                request.Dispose();
                throw new CatalogException("SHARD_SIZE_HEADER_MISMATCH",
                    "Shard Content-Length does not match the trusted manifest.");
            }

            Stream body;
            try
            {
                body = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            }
            catch
            {
                response.Dispose();
                request.Dispose();
                throw;
            }
            return new ResponseOwnedStream(body, response, request);
        }

        private async Task<Dictionary<string, object>> GetEnvelopeDataAsync(string relative, CancellationToken ct)
        {
            Uri baseUri = new Uri(_options.BaseUrl.EndsWith("/", StringComparison.Ordinal)
                ? _options.BaseUrl : _options.BaseUrl + "/", UriKind.Absolute);
            Uri uri = CatalogUrlPolicy.Validate(
                new Uri(baseUri, relative.TrimStart('/')).ToString(),
                _options.ApiAllowedHosts,
                _options.AllowLoopbackHttp);

            using (var request = new HttpRequestMessage(HttpMethod.Get, uri))
            {
                request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _options.SessionToken);
                request.Headers.TryAddWithoutValidation(
                    "X-OUMIJIA-Catalog-Client-Version", _options.ClientVersion);
                using (HttpResponseMessage response = await _http.SendAsync(request, ct).ConfigureAwait(false))
                {
                    string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    Dictionary<string, object> envelope;
                    try { envelope = _json.DeserializeObject(text) as Dictionary<string, object>; }
                    catch { envelope = null; }

                    object version, requestId, rawData, rawError;
                    if (envelope == null ||
                        !envelope.TryGetValue("api_version", out version) ||
                        (!(version is int) && !(version is long)) ||
                        Convert.ToInt32(version, CultureInfo.InvariantCulture) != 1 ||
                        !envelope.TryGetValue("request_id", out requestId) ||
                        !(requestId is string) || String.IsNullOrWhiteSpace((string)requestId) ||
                        !envelope.TryGetValue("data", out rawData) ||
                        !envelope.TryGetValue("error", out rawError))
                        throw new CatalogException("WORKER_ENVELOPE_INVALID",
                            "Snapshot response does not match the versioned API envelope.");

                    if (rawError != null)
                    {
                        var error = rawError as Dictionary<string, object>;
                        object rawCode;
                        string code = error != null && error.TryGetValue("code", out rawCode) && rawCode != null
                            ? Convert.ToString(rawCode, CultureInfo.InvariantCulture)
                            : "WORKER_ERROR";
                        throw new CatalogException(code,
                            "Snapshot endpoint returned HTTP " + (int)response.StatusCode + ".");
                    }
                    if (!response.IsSuccessStatusCode)
                        throw new CatalogException("WORKER_ERROR",
                            "Snapshot endpoint returned HTTP " + (int)response.StatusCode + ".");

                    var data = rawData as Dictionary<string, object>;
                    if (data == null)
                        throw new CatalogException("WORKER_ENVELOPE_INVALID",
                            "Snapshot success envelope must contain an object in data.");
                    return data;
                }
            }
        }

        private static void AddRequiredHeaders(HttpRequestMessage request, Dictionary<string, object> data)
        {
            object raw;
            if (!data.TryGetValue("required_headers", out raw) || raw == null) return;
            var headers = raw as Dictionary<string, object>;
            if (headers == null)
                throw new CatalogException("SHARD_HEADERS_INVALID", "required_headers must be an object.");
            foreach (KeyValuePair<string, object> header in headers)
            {
                string name = header.Key;
                string value = Convert.ToString(header.Value, CultureInfo.InvariantCulture);
                if (String.IsNullOrWhiteSpace(name) || value == null ||
                    name.Equals("Authorization", StringComparison.OrdinalIgnoreCase))
                    throw new CatalogException("SHARD_HEADERS_INVALID", "Shard required_headers contains an invalid or reserved header.");
                if (!request.Headers.TryAddWithoutValidation(name, value))
                    throw new CatalogException("SHARD_HEADERS_INVALID", "A required shard header could not be applied.");
            }
        }

        private static string RequiredString(Dictionary<string, object> data, string name)
        {
            object value;
            if (!data.TryGetValue(name, out value) || !(value is string) ||
                String.IsNullOrWhiteSpace((string)value))
                throw new CatalogException("SNAPSHOT_DTO_INVALID", "Snapshot DTO field '" + name + "' is missing or invalid.");
            return (string)value;
        }

        private static long RequiredLong(Dictionary<string, object> data, string name)
        {
            object value;
            if (!data.TryGetValue(name, out value) ||
                (!(value is int) && !(value is long)) ||
                Convert.ToInt64(value, CultureInfo.InvariantCulture) < 0)
                throw new CatalogException("SNAPSHOT_DTO_INVALID", "Snapshot DTO field '" + name + "' is missing or invalid.");
            return Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        private static DateTime RequiredDate(Dictionary<string, object> data, string name)
        {
            DateTime value;
            if (!DateTime.TryParse(RequiredString(data, name), CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out value))
                throw new CatalogException("SNAPSHOT_DTO_INVALID", "Snapshot DTO field '" + name + "' is not a valid UTC timestamp.");
            return value;
        }

        private static bool IsSha256(string value)
        {
            return !String.IsNullOrEmpty(value) && value.Length == 64 &&
                value.All(ch => (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f'));
        }

        private static string Sha256Hex(byte[] bytes)
        {
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        public void Dispose() { _http.Dispose(); }

        private sealed class ResponseOwnedStream : Stream
        {
            private readonly Stream _inner;
            private readonly HttpResponseMessage _response;
            private readonly HttpRequestMessage _request;

            public ResponseOwnedStream(Stream inner, HttpResponseMessage response, HttpRequestMessage request)
            {
                _inner = inner;
                _response = response;
                _request = request;
            }

            public override bool CanRead { get { return _inner.CanRead; } }
            public override bool CanSeek { get { return _inner.CanSeek; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { return _inner.Length; } }
            public override long Position { get { return _inner.Position; } set { _inner.Position = value; } }
            public override void Flush() { _inner.Flush(); }
            public override int Read(byte[] buffer, int offset, int count) { return _inner.Read(buffer, offset, count); }
            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
            {
                return _inner.ReadAsync(buffer, offset, count, cancellationToken);
            }
            public override long Seek(long offset, SeekOrigin origin) { return _inner.Seek(offset, origin); }
            public override void SetLength(long value) { throw new NotSupportedException(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    _inner.Dispose();
                    _response.Dispose();
                    _request.Dispose();
                }
                base.Dispose(disposing);
            }
        }
    }
}
