using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace Oumijia.CatalogClient.Tests
{
    /// <summary>Loopback-only mock Worker + License Server + R2 for M3 tests. No real network.</summary>
    internal sealed class MockWorker : IDisposable
    {
        private readonly HttpListener _listener = new HttpListener();
        private readonly Thread _thread;
        private readonly JavaScriptSerializer _json = new JavaScriptSerializer();

        public int Port { get; private set; }
        public string BaseUrl { get { return "http://127.0.0.1:" + Port; } }

        public string LicenseKey = "OUMI-FAKE-LICENSE-KEY-0001";
        public string SessionToken = "sess-fake-" + Guid.NewGuid().ToString("N");
        public string VersionId = "ver-opaque-0001";
        public byte[] EdzBytes = Encoding.UTF8.GetBytes("synthetic-edz-bytes-for-m3-tests");
        public string EdzSha { get { return Sha256Hex(EdzBytes); } }
        public string RedirectTarget = "http://evil.example/r2/steal";

        // One-shot download behaviors consumed in order: ok | expire | redirect | corrupt | wrongsize
        public Queue<string> DownloadScript = new Queue<string>();
        public List<string> Requests = new List<string>();
        public List<string> Bodies = new List<string>();
        public List<string> AuthHeaders = new List<string>();
        public List<string> ClientVersionHeaders = new List<string>();
        public int R2Requests;
        public string LastDownloadUrl;
        public string LastIdempotencyKey;
        public string DownloadId = "download-opaque-1";
        public DateTime DownloadReservationExpiresAtUtc;
        public string LastActivationBody;
        public string LastAuthorizationBody;
        public bool RejectAuthorizeAsReservationExpired;
        public bool DeferUrlSigning;
        public int DownloadCreateRequests;
        public int DownloadGetRequests;
        public int DeferredGetResponsesRemaining;
        public string DeferredGetErrorCode;
        public int DeferredGetErrorStatus = 409;
        public string DeferredGetState;
        public bool DeferredGetReturnsMissingUrl;
        public bool DeferredGetReturnsMissingUrlExpiry;
        public bool UseApiEnvelope = true;
        public string CreateErrorCode;
        public int CreateErrorStatus = 400;
        public bool DelayResponses;
        public int DelayMs = 2000;
        public string LastCommitBody;
        public bool Released;
        // Owner lifecycle matrix hooks. Defaults preserve the original donor behavior.
        public string CommitErrorCode;
        public int CommitErrorStatus = 200;
        public string CommitStateOverride = "COMMITTED";
        public string ReleaseStateOverride = "RELEASED";
        public string ReleaseErrorCode;
        public int ReleaseErrorStatus = 200;
        public int CommitRequests;
        public int ReleaseRequests;

        public byte[] SnapshotManifestBytes;
        public string SnapshotManifestShaOverride;
        public string SnapshotStorageUrlOverride;
        public int SnapshotApiRequests;
        public int SnapshotR2Requests;
        public int SnapshotRedirectFollowedRequests;
        public List<string> SnapshotAuthHeaders = new List<string>();
        public List<string> SnapshotClientVersionHeaders = new List<string>();
        public List<string> SnapshotStorageAuthHeaders = new List<string>();
        public List<string> SnapshotStorageProbeHeaders = new List<string>();
        public string SnapshotStorageRedirectTarget;
        public Dictionary<string, byte[]> SnapshotShards = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        public MockWorker()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            Port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();

            _listener.Prefixes.Add("http://127.0.0.1:" + Port + "/");
            _listener.Start();
            _thread = new Thread(Loop) { IsBackground = true };
            _thread.Start();
        }

        private void Loop()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try { context = _listener.GetContext(); }
                catch { break; }
                try { Handle(context); }
                catch (Exception ex) { TryWrite(context, 500, "{\"error\":\"" + ex.Message.Replace("\"", "'") + "\"}"); }
            }
        }

        private void Handle(HttpListenerContext context)
        {
            if (DelayResponses) Thread.Sleep(DelayMs);
            string path = context.Request.Url.AbsolutePath;
            lock (Requests) Requests.Add(context.Request.HttpMethod + " " + path);
            if (path == "/api/v1/session/activate" && context.Request.HttpMethod == "POST")
            {
                string body = ReadBody(context);
                ClientVersionHeaders.Add(context.Request.Headers["X-OUMIJIA-Catalog-Client-Version"] ?? "");
                LastActivationBody = body;
                Bodies.Add(body);
                var parsed = (Dictionary<string, object>)_json.DeserializeObject(body);
                if (!String.Equals(Convert.ToString(parsed["license_key"]), LicenseKey, StringComparison.Ordinal))
                {
                    WriteJson(context, 401, new Dictionary<string, object> { ["error"] = "invalid_license" });
                    return;
                }
                WriteJson(context, 200, new Dictionary<string, object>
                {
                    ["session_token"] = SessionToken,
                    ["expires_at"] = DateTime.UtcNow.AddMinutes(10).ToString("o"),
                    ["license_ref"] = "lic-ref-opaque-1"
                });
                return;
            }
            if (path == "/api/v1/downloads" && context.Request.HttpMethod == "POST")
            {
                DownloadCreateRequests++;
                string body = ReadBody(context);
                LastAuthorizationBody = body;
                ClientVersionHeaders.Add(context.Request.Headers["X-OUMIJIA-Catalog-Client-Version"] ?? "");
                Bodies.Add(body);
                AuthHeaders.Add(context.Request.Headers["Authorization"] ?? "");
                if (!String.Equals(context.Request.Headers["Authorization"], "Bearer " + SessionToken, StringComparison.Ordinal))
                {
                    WriteJson(context, 401, new Dictionary<string, object> { ["error"] = new Dictionary<string, object> { ["code"] = "UNAUTHORIZED" } });
                    return;
                }
                if (!String.IsNullOrEmpty(CreateErrorCode))
                {
                    WriteJson(context, CreateErrorStatus, new Dictionary<string, object>
                    {
                        ["error"] = new Dictionary<string, object>
                        {
                            ["code"] = CreateErrorCode,
                            ["message"] = "mock error " + CreateErrorCode,
                            ["retryable"] = CreateErrorStatus == 503 || CreateErrorStatus == 429
                        }
                    });
                    return;
                }
                if (RejectAuthorizeAsReservationExpired)
                {
                    WriteJson(context, 410, new Dictionary<string, object>
                    {
                        ["error"] = new Dictionary<string, object>
                        {
                            ["code"] = "RESERVATION_EXPIRED",
                            ["message"] = "reservation expired"
                        }
                    });
                    return;
                }
                var parsed = (Dictionary<string, object>)_json.DeserializeObject(body);
                LastIdempotencyKey = context.Request.Headers["Idempotency-Key"];
                if (String.IsNullOrWhiteSpace(LastIdempotencyKey) || !parsed.ContainsKey("version_id") || parsed.ContainsKey("idempotency_key"))
                {
                    WriteJson(context, 400, new Dictionary<string, object> { ["error"] = new Dictionary<string, object> { ["code"] = "INVALID_REQUEST" } });
                    return;
                }
                DownloadReservationExpiresAtUtc = DateTime.UtcNow.AddMinutes(15);
                LastDownloadUrl = BaseUrl + "/r2/" + Guid.NewGuid().ToString("N");
                if (DeferUrlSigning)
                {
                    WriteJson(context, 202, new Dictionary<string, object>
                    {
                        ["download_id"] = DownloadId,
                        ["state"] = "RESERVED",
                        ["expires_at"] = DownloadReservationExpiresAtUtc.ToString("o"),
                        ["url"] = null,
                        ["expected_sha256"] = EdzSha,
                        ["expected_size_bytes"] = EdzBytes.Length,
                        ["content_disposition_filename"] = "example.edz"
                    });
                    return;
                }
                WriteJson(context, 201, DownloadResponse("DOWNLOADING"));
                return;
            }
            if (path.StartsWith("/api/v1/downloads/", StringComparison.Ordinal) &&
                context.Request.HttpMethod == "POST" && path.EndsWith("/commit", StringComparison.Ordinal))
            {
                LastCommitBody = ReadBody(context);
                CommitRequests++;
                if (CommitErrorStatus != 200)
                {
                    WriteJson(context, CommitErrorStatus, new Dictionary<string, object>
                    {
                        ["error"] = new Dictionary<string, object> { ["code"] = CommitErrorCode ?? "COMMIT_ERROR" }
                    });
                    return;
                }
                WriteJson(context, 200, new Dictionary<string, object> { ["state"] = CommitStateOverride ?? "COMMITTED" });
                return;
            }
            if (path.StartsWith("/api/v1/downloads/", StringComparison.Ordinal) && context.Request.HttpMethod == "DELETE")
            {
                Released = true;
                ReleaseRequests++;
                if (ReleaseErrorStatus != 200)
                {
                    WriteJson(context, ReleaseErrorStatus, new Dictionary<string, object>
                    {
                        ["error"] = new Dictionary<string, object> { ["code"] = ReleaseErrorCode ?? "RELEASE_ERROR" }
                    });
                    return;
                }
                WriteJson(context, 200, new Dictionary<string, object> { ["state"] = ReleaseStateOverride ?? "RELEASED" });
                return;
            }
            if (path.StartsWith("/api/v1/downloads/", StringComparison.Ordinal) && context.Request.HttpMethod == "GET")
            {
                DownloadGetRequests++;
                AuthHeaders.Add(context.Request.Headers["Authorization"] ?? "");
                if (!String.Equals(context.Request.Headers["Authorization"], "Bearer " + SessionToken, StringComparison.Ordinal))
                {
                    WriteJson(context, 401, new Dictionary<string, object> { ["error"] = new Dictionary<string, object> { ["code"] = "UNAUTHORIZED" } });
                    return;
                }
                string downloadId = path.Substring("/api/v1/downloads/".Length);
                if (!String.Equals(downloadId, DownloadId, StringComparison.Ordinal))
                {
                    WriteJson(context, 404, new Dictionary<string, object> { ["error"] = new Dictionary<string, object> { ["code"] = "NOT_FOUND" } });
                    return;
                }
                if (DownloadReservationExpiresAtUtc <= DateTime.UtcNow)
                {
                    WriteJson(context, 410, new Dictionary<string, object> { ["error"] = new Dictionary<string, object> { ["code"] = "RESERVATION_EXPIRED" } });
                    return;
                }
                if (!String.IsNullOrEmpty(DeferredGetErrorCode))
                {
                    WriteJson(context, DeferredGetErrorStatus, new Dictionary<string, object>
                    {
                        ["error"] = new Dictionary<string, object>
                        {
                            ["code"] = DeferredGetErrorCode,
                            ["message"] = "mock terminal download error"
                        }
                    });
                    return;
                }
                if (DeferredGetResponsesRemaining > 0)
                {
                    DeferredGetResponsesRemaining--;
                    WriteJson(context, 202, new Dictionary<string, object>
                    {
                        ["download_id"] = DownloadId,
                        ["state"] = "RESERVED",
                        ["expires_at"] = DownloadReservationExpiresAtUtc.ToString("o"),
                        ["url"] = null,
                        ["expected_sha256"] = EdzSha,
                        ["expected_size_bytes"] = EdzBytes.Length,
                        ["content_disposition_filename"] = "example.edz"
                    });
                    return;
                }
                LastDownloadUrl = BaseUrl + "/r2/" + Guid.NewGuid().ToString("N");
                Dictionary<string, object> ready = DownloadResponse(DeferredGetState ?? "DOWNLOADING");
                if (DeferredGetReturnsMissingUrl) ready["url"] = null;
                if (DeferredGetReturnsMissingUrlExpiry) ready.Remove("url_expires_at");
                WriteJson(context, 200, ready);
                return;
            }
            if (path.StartsWith("/r2/", StringComparison.Ordinal) && context.Request.HttpMethod == "GET")
            {
                R2Requests++;
                string behavior = DownloadScript.Count > 0 ? DownloadScript.Dequeue() : "ok";
                if (behavior == "redirect")
                {
                    context.Response.StatusCode = 302;
                    context.Response.Headers["Location"] = RedirectTarget;
                    context.Response.Close();
                    return;
                }
                if (behavior == "expire" || behavior == "gone")
                {
                    context.Response.StatusCode = 410;
                    context.Response.Close();
                    return;
                }
                if (behavior == "forbidden")
                {
                    context.Response.StatusCode = 403;
                    context.Response.Close();
                    return;
                }
                if (behavior == "notfound")
                {
                    context.Response.StatusCode = 404;
                    context.Response.Close();
                    return;
                }
                byte[] payload = EdzBytes;
                if (behavior == "corrupt") { payload = (byte[])EdzBytes.Clone(); payload[0] ^= 0xFF; }
                if (behavior == "wrongsize") payload = new byte[Math.Max(1, EdzBytes.Length - 3)];

                long start = 0;
                string range = context.Request.Headers["Range"];
                if (!String.IsNullOrEmpty(range) && range.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase))
                {
                    string spec = range.Substring("bytes=".Length).Split('-')[0];
                    long.TryParse(spec, out start);
                    if (start > payload.Length) start = payload.Length;
                }
                context.Response.StatusCode = start > 0 ? 206 : 200;
                if (start > 0)
                    context.Response.Headers["Content-Range"] = "bytes " + start + "-" + (payload.Length - 1) + "/" + payload.Length;
                context.Response.ContentType = "application/octet-stream";
                context.Response.ContentLength64 = payload.Length - start;
                context.Response.OutputStream.Write(payload, (int)start, (int)(payload.Length - start));
                context.Response.Close();
                return;
            }
            if (path == "/api/v1/catalog/snapshot/latest" && context.Request.HttpMethod == "GET")
            {
                SnapshotApiRequests++;
                string authorization = context.Request.Headers["Authorization"] ?? "";
                SnapshotAuthHeaders.Add(authorization);
                SnapshotClientVersionHeaders.Add(context.Request.Headers["X-OUMIJIA-Catalog-Client-Version"] ?? "");
                if (!String.Equals(authorization, "Bearer " + SessionToken, StringComparison.Ordinal))
                {
                    WriteJson(context, 401, new Dictionary<string, object>
                    {
                        ["error"] = new Dictionary<string, object> { ["code"] = "UNAUTHORIZED" }
                    });
                    return;
                }
                if (SnapshotManifestBytes == null || SnapshotManifestBytes.Length == 0)
                {
                    WriteJson(context, 404, new Dictionary<string, object>
                    {
                        ["error"] = new Dictionary<string, object> { ["code"] = "SNAPSHOT_NOT_FOUND" }
                    });
                    return;
                }
                WriteJson(context, 200, new Dictionary<string, object>
                {
                    ["manifest_bytes_base64"] = Convert.ToBase64String(SnapshotManifestBytes),
                    ["manifest_sha256"] = SnapshotManifestShaOverride ?? Sha256Hex(SnapshotManifestBytes)
                });
                return;
            }
            if (path.StartsWith("/api/v1/catalog/snapshot/shards/", StringComparison.Ordinal) && context.Request.HttpMethod == "GET")
            {
                SnapshotApiRequests++;
                string authorization = context.Request.Headers["Authorization"] ?? "";
                SnapshotAuthHeaders.Add(authorization);
                SnapshotClientVersionHeaders.Add(context.Request.Headers["X-OUMIJIA-Catalog-Client-Version"] ?? "");
                if (!String.Equals(authorization, "Bearer " + SessionToken, StringComparison.Ordinal))
                {
                    WriteJson(context, 401, new Dictionary<string, object>
                    {
                        ["error"] = new Dictionary<string, object> { ["code"] = "UNAUTHORIZED" }
                    });
                    return;
                }

                string key = Uri.UnescapeDataString(path.Substring("/api/v1/catalog/snapshot/shards/".Length));
                byte[] shard;
                if (!SnapshotShards.TryGetValue(key, out shard))
                {
                    WriteJson(context, 404, new Dictionary<string, object>
                    {
                        ["error"] = new Dictionary<string, object> { ["code"] = "SHARD_NOT_FOUND" }
                    });
                    return;
                }
                string storageUrl = String.IsNullOrWhiteSpace(SnapshotStorageUrlOverride)
                    ? BaseUrl + "/snapshot-r2/" + Uri.EscapeDataString(key)
                    : SnapshotStorageUrlOverride;
                WriteJson(context, 200, new Dictionary<string, object>
                {
                    ["url"] = storageUrl,
                    ["url_expires_at"] = DateTime.UtcNow.AddMinutes(2).ToString("o"),
                    ["sha256"] = Sha256Hex(shard),
                    ["size_bytes"] = shard.Length,
                    ["required_headers"] = new Dictionary<string, object>
                    {
                        ["x-oumijia-snapshot-probe"] = "snapshot-probe-v1"
                    }
                });
                return;
            }
            if (path.StartsWith("/snapshot-r2-redirected/", StringComparison.Ordinal) && context.Request.HttpMethod == "GET")
            {
                SnapshotRedirectFollowedRequests++;
                context.Response.StatusCode = 200;
                context.Response.ContentType = "application/octet-stream";
                byte[] redirectedPayload = new byte[0];
                foreach (byte[] candidate in SnapshotShards.Values) { redirectedPayload = candidate; break; }
                context.Response.ContentLength64 = redirectedPayload.Length;
                context.Response.OutputStream.Write(redirectedPayload, 0, redirectedPayload.Length);
                context.Response.Close();
                return;
            }
            if (path.StartsWith("/snapshot-r2/", StringComparison.Ordinal) && context.Request.HttpMethod == "GET")
            {
                SnapshotR2Requests++;
                SnapshotStorageAuthHeaders.Add(context.Request.Headers["Authorization"] ?? "");
                SnapshotStorageProbeHeaders.Add(context.Request.Headers["x-oumijia-snapshot-probe"] ?? "");
                if (!String.IsNullOrWhiteSpace(SnapshotStorageRedirectTarget))
                {
                    context.Response.StatusCode = 302;
                    context.Response.Headers["Location"] = SnapshotStorageRedirectTarget;
                    context.Response.Close();
                    return;
                }
                string key = Uri.UnescapeDataString(path.Substring("/snapshot-r2/".Length));
                byte[] shard;
                if (!SnapshotShards.TryGetValue(key, out shard))
                {
                    context.Response.StatusCode = 404;
                    context.Response.Close();
                    return;
                }
                context.Response.StatusCode = 200;
                context.Response.ContentType = "application/octet-stream";
                context.Response.ContentLength64 = shard.Length;
                context.Response.OutputStream.Write(shard, 0, shard.Length);
                context.Response.Close();
                return;
            }
            context.Response.StatusCode = 404;
            context.Response.Close();
        }

        private Dictionary<string, object> DownloadResponse(string state)
        {
            return new Dictionary<string, object>
            {
                ["download_id"] = DownloadId,
                ["state"] = state,
                ["expires_at"] = DownloadReservationExpiresAtUtc.ToString("o"),
                ["url"] = LastDownloadUrl,
                ["url_expires_at"] = DateTime.UtcNow.AddMinutes(2).ToString("o"),
                ["expected_sha256"] = EdzSha,
                ["expected_size_bytes"] = EdzBytes.Length,
                ["content_disposition_filename"] = "example.edz"
            };
        }

        private static string ReadBody(HttpListenerContext context)
        {
            using (var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8))
                return reader.ReadToEnd();
        }

        private void WriteJson(HttpListenerContext context, int status, object body)
        {
            object responseBody = body;
            if (UseApiEnvelope)
            {
                object data = body;
                object error = null;
                var raw = body as Dictionary<string, object>;
                object rawError;
                if (raw != null && raw.TryGetValue("error", out rawError))
                {
                    data = null;
                    error = rawError is string
                        ? (object)new Dictionary<string, object> { ["code"] = rawError }
                        : rawError;
                }
                responseBody = new Dictionary<string, object>
                {
                    ["api_version"] = 1,
                    ["request_id"] = "mock-" + Guid.NewGuid().ToString("N"),
                    ["data"] = data,
                    ["error"] = error
                };
            }
            byte[] bytes = Encoding.UTF8.GetBytes(_json.Serialize(responseBody));
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json";
            context.Response.ContentLength64 = bytes.Length;
            context.Response.OutputStream.Write(bytes, 0, bytes.Length);
            context.Response.Close();
        }

        private static void TryWrite(HttpListenerContext context, int status, string body)
        {
            try
            {
                byte[] bytes = Encoding.UTF8.GetBytes(body);
                context.Response.StatusCode = status;
                context.Response.ContentType = "application/json";
                context.Response.ContentLength64 = bytes.Length;
                context.Response.OutputStream.Write(bytes, 0, bytes.Length);
                context.Response.Close();
            }
            catch { }
        }

        public static string Sha256Hex(byte[] bytes)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        public void Dispose()
        {
            try { _listener.Stop(); } catch { }
            try { _listener.Close(); } catch { }
            try { _thread.Join(3000); } catch { }
        }
    }
}
