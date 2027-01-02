using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;

namespace Oumijia.EplanUi
{
    [DataContract]
    public sealed class EdzLibraryItem
    {
        [DataMember(Name="part_name")] public string PartName { get; set; }
        [DataMember(Name="file_name")] public string FileName { get; set; }
        [DataMember(Name="size_bytes")] public long SizeBytes { get; set; }
        [DataMember(Name="sha256")] public string Sha256 { get; set; }
    }

    [DataContract]
    public sealed class EdzLibraryLookupResponse
    {
        [DataMember(Name="query")] public string Query { get; set; }
        [DataMember(Name="found")] public bool Found { get; set; }
        [DataMember(Name="status")] public string Status { get; set; }
        [DataMember(Name="item")] public EdzLibraryItem Item { get; set; }
    }

    [DataContract]
    public sealed class EdzLibraryCatalogItem
    {
        [DataMember(Name="part_key")] public string PartKey { get; set; }
        [DataMember(Name="filename")] public string FileName { get; set; }
        [DataMember(Name="manufacturer")] public string Manufacturer { get; set; }
        [DataMember(Name="brand")] public string Brand { get; set; }
        [DataMember(Name="size_bytes")] public long SizeBytes { get; set; }
        [DataMember(Name="sha256")] public string Sha256 { get; set; }
        [DataMember(Name="availability")] public string Availability { get; set; }
    }

    [DataContract]
    public sealed class EdzLibraryCatalogData
    {
        [DataMember(Name="items")] public List<EdzLibraryCatalogItem> Items { get; set; }
        [DataMember(Name="next_cursor")] public string NextCursor { get; set; }
        [DataMember(Name="total_estimate")] public long TotalEstimate { get; set; }
        [DataMember(Name="snapshot_generated_at")] public long SnapshotGeneratedAt { get; set; }
        [DataMember(Name="catalog_etag")] public string CatalogEtag { get; set; }
    }

    [DataContract]
    public sealed class EdzLibraryCatalogResponse
    {
        [DataMember(Name="api_version")] public int ApiVersion { get; set; }
        [DataMember(Name="request_id")] public string RequestId { get; set; }
        [DataMember(Name="data")] public EdzLibraryCatalogData Data { get; set; }
        [DataMember(Name="error")] public string Error { get; set; }
    }

    [DataContract]
    public sealed class EdzLibraryDownloadInfo
    {
        [DataMember(Name="name_norm")] public string NameNorm { get; set; }
        [DataMember(Name="part_name")] public string PartName { get; set; }
        [DataMember(Name="file_name")] public string FileName { get; set; }
        [DataMember(Name="size_bytes")] public long SizeBytes { get; set; }
        [DataMember(Name="sha256")] public string Sha256 { get; set; }
        [DataMember(Name="download_url")] public string DownloadUrl { get; set; }
        [DataMember(Name="expires_in")] public int ExpiresIn { get; set; }
        [DataMember(Name="expires_at")] public long ExpiresAt { get; set; }
    }

    [DataContract]
    public sealed class EdzLibraryKeyInfo
    {
        [DataMember(Name="key_id")] public string KeyId { get; set; }
        [DataMember(Name="label")] public string Label { get; set; }
    }

    [DataContract]
    public sealed class EdzLibraryActivation
    {
        [DataMember(Name="session_token")] public string SessionToken { get; set; }
        [DataMember(Name="expires_at")] public long ExpiresAt { get; set; }
        [DataMember(Name="key")] public EdzLibraryKeyInfo Key { get; set; }
    }

    [DataContract]
    internal sealed class EdzLibraryActivateRequest
    {
        [DataMember(Name="key")] public string Key { get; set; }
    }

    [DataContract]
    internal sealed class EdzLibraryDownloadRequest
    {
        [DataMember(Name="name")] public string Name { get; set; }
    }

    [DataContract]
    internal sealed class EdzLibraryErrorResponse
    {
        [DataMember(Name="error")] public string Error { get; set; }
        [DataMember(Name="message")] public string Message { get; set; }
    }

    public sealed class EdzLibraryConnectionSettings
    {
        public string BaseUrl { get; set; }
        public string Token { get; set; }
    }

    /// <summary>HTTP error returned by the OUMIJIA Worker, keeping the status and error code for the UI.</summary>
    public sealed class EdzLibraryApiException : InvalidOperationException
    {
        public int StatusCode { get; private set; }
        public string ErrorCode { get; private set; }
        public bool IsAuthenticationError { get { return StatusCode == 401; } }

        public EdzLibraryApiException(string message, int statusCode, string errorCode, Exception innerException)
            : base(message, innerException)
        {
            StatusCode = statusCode;
            ErrorCode = errorCode ?? String.Empty;
        }
    }

    internal static class EdzLibrarySettingsStore
    {
        internal static readonly string Root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "Tool Oumijia", "library-api");
        private static readonly string UrlPath = Path.Combine(Root, "base-url.txt");
        private static readonly string TokenPath = Path.Combine(Root, "token.dpapi");

        public static EdzLibraryConnectionSettings Load()
        {
            try
            {
                if (!File.Exists(UrlPath) || !File.Exists(TokenPath)) return null;
                byte[] encrypted = File.ReadAllBytes(TokenPath);
                byte[] clear = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
                string token = Encoding.UTF8.GetString(clear);
                Array.Clear(clear, 0, clear.Length);
                string url = File.ReadAllText(UrlPath, Encoding.UTF8).Trim();
                return String.IsNullOrWhiteSpace(url) || String.IsNullOrWhiteSpace(token)
                    ? null : new EdzLibraryConnectionSettings { BaseUrl = url, Token = token };
            }
            catch { return null; }
        }

        public static void Save(EdzLibraryConnectionSettings value)
        {
            if (value == null) throw new ArgumentNullException("value");
            string baseUrl = EdzLibraryApiClient.NormalizeBaseUrl(value.BaseUrl);
            if (String.IsNullOrWhiteSpace(value.Token) || value.Token.Length < 32)
                throw new InvalidOperationException("Session token chưa được cấu hình.");

            Directory.CreateDirectory(Root);
            string urlTemp = UrlPath + ".tmp";
            string tokenTemp = TokenPath + ".tmp";
            byte[] clear = Encoding.UTF8.GetBytes(value.Token);
            byte[] encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
            try
            {
                File.WriteAllText(urlTemp, baseUrl, Encoding.UTF8);
                File.WriteAllBytes(tokenTemp, encrypted);
                ReplaceAtomic(urlTemp, UrlPath);
                ReplaceAtomic(tokenTemp, TokenPath);
            }
            finally
            {
                Array.Clear(clear, 0, clear.Length);
                Array.Clear(encrypted, 0, encrypted.Length);
                TryDelete(urlTemp);
                TryDelete(tokenTemp);
            }
        }

        private static void ReplaceAtomic(string source, string destination)
        {
            if (File.Exists(destination))
            {
                string backup = destination + ".previous";
                TryDelete(backup);
                File.Replace(source, destination, backup, true);
                TryDelete(backup);
            }
            else File.Move(source, destination);
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    /// <summary>
    /// Client for the Cloudflare Worker that checks licence keys and catalogues EDZ files.
    /// The Tool never holds a licence key after activation: it stores only the DPAPI-protected
    /// short-lived session token and asks the Worker for a signed R2 URL when downloading.
    /// </summary>
    public sealed class EdzLibraryApiClient
    {
        private readonly string _baseUrl;
        private readonly string _token;

        public EdzLibraryApiClient(EdzLibraryConnectionSettings settings)
        {
            if (settings == null) throw new ArgumentNullException("settings");
            _baseUrl = NormalizeBaseUrl(settings.BaseUrl);
            if (String.IsNullOrWhiteSpace(settings.Token) || settings.Token.Length < 32)
                throw new InvalidOperationException("Chưa có session token. Vui lòng kết nối lại bằng License key.");
            _token = settings.Token;
        }

        public static string NormalizeBaseUrl(string raw)
        {
            string trimmed = (raw ?? String.Empty).Trim().TrimEnd('/');
            Uri uri;
            if (trimmed.Length == 0 ||
                !Uri.TryCreate(trimmed, UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttps &&
                 !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) ||
                !String.IsNullOrEmpty(uri.UserInfo) ||
                !String.IsNullOrEmpty(uri.Query) ||
                !String.IsNullOrEmpty(uri.Fragment) ||
                uri.AbsolutePath != "/")
                throw new InvalidOperationException(
                    "Địa chỉ Worker OUMIJIA phải là URL gốc dạng https://... (HTTP chỉ được phép với loopback để kiểm thử).");
            return trimmed;
        }

        [DataContract]
        private sealed class HealthResponse
        {
            [DataMember(Name="ok")] public bool Ok { get; set; }
            [DataMember(Name="service")] public string Service { get; set; }
        }

        /// <summary>Activates a licence key and returns a session token. Nothing is saved here.</summary>
        public static async Task<EdzLibraryActivation> ActivateAsync(string baseUrl, string licenseKey)
        {
            string normalizedUrl = NormalizeBaseUrl(baseUrl);
            string key = (licenseKey ?? String.Empty).Trim();
            if (key.Length == 0)
                throw new ArgumentException("Vui lòng nhập License key.", "licenseKey");

            var request = CreateRequest(normalizedUrl, null, "/api/v1/activate", "POST");
            byte[] body = SerializeJson(new EdzLibraryActivateRequest { Key = key });
            EdzLibraryActivation activation = await SendJsonAsync<EdzLibraryActivation>(request, body).ConfigureAwait(false);
            if (activation == null ||
                String.IsNullOrWhiteSpace(activation.SessionToken) ||
                activation.SessionToken.Length < 32)
                throw new InvalidDataException("Worker OUMIJIA trả về session token không hợp lệ.");
            return activation;
        }

        public async Task<bool> HealthAsync()
        {
            HealthResponse result = await GetJsonAsync<HealthResponse>("/api/v1/health").ConfigureAwait(false);
            return result != null && result.Ok &&
                String.Equals(result.Service, "oumijia-edz-catalog", StringComparison.Ordinal);
        }

        /// <summary>
        /// Verifies that the saved session is still accepted by the Worker without registering demand.
        /// The Worker checks the bearer session before validating the part name, so an authenticated
        /// 400 invalid_name means the session is valid while 401 exposes session_invalid / key_inactive.
        /// </summary>
        public async Task<bool> ValidateSessionAsync()
        {
            try
            {
                await GetJsonAsync<EdzLibraryLookupResponse>("/api/v1/edz/lookup?name=").ConfigureAwait(false);
                return true;
            }
            catch (EdzLibraryApiException ex)
            {
                if (ex.IsAuthenticationError) throw;
                if (ex.StatusCode == 400) return true;
                throw;
            }
        }

        public async Task<EdzLibraryLookupResponse> LookupAsync(string partName)
        {
            string name = (partName ?? String.Empty).Trim();
            if (name.Length == 0)
                throw new ArgumentException("Vui lòng nhập tên part cần kiểm tra.", "partName");

            string path = "/api/v1/edz/lookup?name=" + Uri.EscapeDataString(name);
            EdzLibraryLookupResponse result = await GetJsonAsync<EdzLibraryLookupResponse>(path).ConfigureAwait(false);
            if (result == null)
                throw new InvalidDataException("Worker OUMIJIA trả về dữ liệu không hợp lệ.");
            if (!result.Found)
            {
                result.Status = "missing";
                result.Item = null;
                return result;
            }
            if (result.Item == null)
                throw new InvalidDataException("Worker báo có part nhưng thiếu thông tin chi tiết.");
            string status = (result.Status ?? String.Empty).Trim().ToLowerInvariant();
            if (status != "pending" && status != "available")
                throw new InvalidDataException("Worker trả về trạng thái part không hợp lệ.");
            result.Status = status;
            return result;
        }

        /// <summary>
        /// Lists catalogue metadata page by page (no file bytes and no demand is
        /// recorded on the Worker). Used to mirror the whole catalogue into the
        /// local store so searches run offline on the customer machine.
        /// </summary>
        public async Task<EdzLibraryCatalogResponse> CatalogAsync(
            string q, string partKey, string filename, string brand, int limit, string cursor)
        {
            if (limit <= 0) limit = 100;
            if (limit > 500) limit = 500;
            var builder = new StringBuilder("/api/v1/catalog?");
            bool first = true;
            Action<string, string> addParam = delegate(string name, string value)
            {
                if (String.IsNullOrWhiteSpace(value)) return;
                builder.Append(first ? String.Empty : "&");
                first = false;
                builder.Append(name).Append("=").Append(Uri.EscapeDataString(value.Trim()));
            };
            addParam("q", q);
            addParam("part_key", partKey);
            addParam("filename", filename);
            addParam("brand", brand);
            builder.Append(first ? String.Empty : "&");
            builder.Append("limit=").Append(limit);
            first = false;
            addParam("cursor", cursor);
            EdzLibraryCatalogResponse result = await GetJsonAsync<EdzLibraryCatalogResponse>(builder.ToString()).ConfigureAwait(false);
            if (result == null || result.Data == null || result.Data.Items == null)
                throw new InvalidDataException("Worker OUMIJIA trả về danh mục không hợp lệ.");
            return result;
        }

        /// <summary>
        /// Asks the Worker for a signed R2 URL, downloads directly from R2, verifies size and
        /// SHA-256, then renames the verified .partial file to &lt;sha12&gt;-&lt;file_name&gt;.
        /// </summary>
        public async Task<string> DownloadVerifiedAsync(
            EdzLibraryItem item, string partName, string destinationFolder, Action<long,long> progress)
        {
            if (item == null) throw new ArgumentNullException("item");
            string name = (partName ?? String.Empty).Trim();
            if (name.Length == 0) throw new ArgumentException("Thiếu tên part cần tải.", "partName");
            if (String.IsNullOrWhiteSpace(destinationFolder))
                throw new ArgumentException("Thiếu thư mục lưu file.", "destinationFolder");

            string catalogueSha = (item.Sha256 ?? String.Empty).Trim().ToLowerInvariant();
            if (item.SizeBytes <= 0 || !IsSha256Hex(catalogueSha))
                throw new InvalidOperationException("Part chưa có thông tin xác minh hợp lệ. Vui lòng bấm Tìm kiếm lại.");

            EdzLibraryDownloadInfo info = await RequestDownloadAsync(name).ConfigureAwait(false);
            if (info == null)
                throw new InvalidDataException("Worker OUMIJIA trả về thông tin tải không hợp lệ.");
            string expectedSha = (info.Sha256 ?? String.Empty).Trim().ToLowerInvariant();
            if (info.SizeBytes <= 0 || !IsSha256Hex(expectedSha) ||
                !IsValidEdzFileName(info.FileName))
                throw new InvalidDataException("Worker OUMIJIA trả về thông tin file EDZ không hợp lệ.");
            if (item.SizeBytes != info.SizeBytes ||
                !String.Equals(catalogueSha, expectedSha, StringComparison.OrdinalIgnoreCase) ||
                !String.Equals((item.FileName ?? String.Empty).Trim(), info.FileName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Thông tin kho EDZ đã thay đổi. Vui lòng bấm Tìm kiếm lại trước khi tải.");
            ValidateDownloadUrl(info.DownloadUrl);

            Directory.CreateDirectory(destinationFolder);
            string safeName = SafeFileName(info.FileName);
            string expectedStem = expectedSha.Substring(0, 12) + "-" + safeName;
            string partial = Path.Combine(destinationFolder, expectedStem + ".partial");
            string final = Path.Combine(destinationFolder, expectedStem);

            if (File.Exists(final))
            {
                if (String.Equals(await HashFileAsync(final).ConfigureAwait(false), expectedSha, StringComparison.OrdinalIgnoreCase))
                    return final;
                final = FindAvailablePath(destinationFolder, expectedSha.Substring(0, 12) + "-" +
                    Path.GetFileNameWithoutExtension(safeName), Path.GetExtension(safeName));
            }

            // A previous transfer may have received every byte before the connection failed.
            // Verify that complete partial locally before downloading it again.
            if (File.Exists(partial))
            {
                long partialLength = new FileInfo(partial).Length;
                if (partialLength == info.SizeBytes)
                {
                    string partialHash = await HashFileAsync(partial).ConfigureAwait(false);
                    if (String.Equals(partialHash, expectedSha, StringComparison.OrdinalIgnoreCase))
                    {
                        if (File.Exists(final))
                            final = FindAvailablePath(destinationFolder,
                                expectedSha.Substring(0, 12) + "-" + Path.GetFileNameWithoutExtension(safeName),
                                Path.GetExtension(safeName));
                        File.Move(partial, final);
                        return final;
                    }
                    TryDelete(partial);
                }
                else if (partialLength > info.SizeBytes)
                {
                    TryDelete(partial);
                }
            }

            await TransferContentAsync(info.DownloadUrl, partial, info.SizeBytes, progress).ConfigureAwait(false);
            var fileInfo = new FileInfo(partial);
            if (!fileInfo.Exists || fileInfo.Length != info.SizeBytes)
            {
                TryDelete(partial);
                throw new InvalidDataException("Kích thước file tải về không khớp thông tin kho EDZ.");
            }
            string digest = await HashFileAsync(partial).ConfigureAwait(false);
            if (!String.Equals(digest, expectedSha, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(partial);
                throw new InvalidDataException("SHA-256 file tải về không khớp kho OUMIJIA. File tải về đã bị xoá.");
            }
            // Never overwrite another local file, even when a prior partial/final is corrupt.
            if (File.Exists(final))
                final = FindAvailablePath(destinationFolder, expectedSha.Substring(0, 12) + "-" +
                    Path.GetFileNameWithoutExtension(safeName), Path.GetExtension(safeName));
            File.Move(partial, final);
            return final;
        }

        private Task<EdzLibraryDownloadInfo> RequestDownloadAsync(string partName)
        {
            var request = CreateRequest(_baseUrl, _token, "/api/v1/edz/download", "POST");
            byte[] body = SerializeJson(new EdzLibraryDownloadRequest { Name = partName });
            return SendJsonAsync<EdzLibraryDownloadInfo>(request, body);
        }

        private static string FindAvailablePath(string folder, string stem, string extension)
        {
            int index = 1;
            string path;
            do
            {
                path = Path.Combine(folder, stem + "-copy" + index + extension);
                index++;
            }
            while (File.Exists(path));
            return path;
        }

        private async Task TransferContentAsync(string downloadUrl, string partial, long total, Action<long,long> progress)
        {
            long offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
            if (offset > total) { TryDelete(partial); offset = 0; }

            var request = (HttpWebRequest)WebRequest.Create(downloadUrl);
            request.Method = "GET";
            request.Accept = "*/*";
            request.KeepAlive = false;
            request.Timeout = 30000;
            request.ReadWriteTimeout = 120000;
            request.UserAgent = "Tool-Oumijia-EDZ";
            if (offset > 0) request.AddRange(offset);

            using (HttpWebResponse response = await GetDownloadResponseAsync(request).ConfigureAwait(false))
            {
                bool append = offset > 0 && response.StatusCode == HttpStatusCode.PartialContent;
                if (!append) offset = 0;
                bool exceeded = false;
                using (Stream input = response.GetResponseStream())
                using (var output = new FileStream(partial,
                    append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, true))
                {
                    byte[] buffer = new byte[1024 * 1024];
                    long received = offset;
                    if (progress != null) progress(received, total);
                    while (true)
                    {
                        int read;
                        try
                        {
                            read = await input.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                        }
                        catch (IOException ex)
                        {
                            throw new IOException("Mất kết nối khi tải EDZ từ kho R2: " + ex.Message, ex);
                        }
                        if (read <= 0) break;
                        if (received + read > total)
                        {
                            exceeded = true;
                            break;
                        }
                        await output.WriteAsync(buffer, 0, read).ConfigureAwait(false);
                        received += read;
                        if (progress != null) progress(received, total);
                    }
                    await output.FlushAsync().ConfigureAwait(false);
                }
                if (exceeded)
                {
                    TryDelete(partial);
                    throw new InvalidDataException("Kho R2 trả về nhiều dữ liệu hơn dung lượng công bố.");
                }
            }
        }

        private Task<T> GetJsonAsync<T>(string path)
        {
            var request = CreateRequest(_baseUrl, _token, path, "GET");
            return ReadJsonResponseAsync<T>(request);
        }

        private static async Task<T> ReadJsonResponseAsync<T>(HttpWebRequest request)
        {
            using (HttpWebResponse response = await GetWorkerResponseAsync(request).ConfigureAwait(false))
            {
                T result = DeserializeJson<T>(response.GetResponseStream());
                if (result == null) throw new InvalidDataException("Worker OUMIJIA trả về dữ liệu rỗng.");
                return result;
            }
        }

        private static async Task<T> SendJsonAsync<T>(HttpWebRequest request, byte[] body)
        {
            request.ContentType = "application/json; charset=utf-8";
            request.ContentLength = body.Length;
            using (Stream stream = await request.GetRequestStreamAsync().ConfigureAwait(false))
                await stream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
            using (HttpWebResponse response = await GetWorkerResponseAsync(request).ConfigureAwait(false))
            {
                T result = DeserializeJson<T>(response.GetResponseStream());
                if (result == null) throw new InvalidDataException("Worker OUMIJIA trả về dữ liệu rỗng.");
                return result;
            }
        }

        private static async Task<HttpWebResponse> GetWorkerResponseAsync(HttpWebRequest request)
        {
            Task<WebResponse> responseTask = request.GetResponseAsync();
            Task timeoutTask = Task.Delay(request.Timeout);
            Task completed = await Task.WhenAny(responseTask, timeoutTask).ConfigureAwait(false);
            if (completed != responseTask && !responseTask.IsCompleted)
            {
                try { request.Abort(); } catch { }
                try { await responseTask.ConfigureAwait(false); } catch { /* observe abort */ }
                throw new TimeoutException("Kết nối Worker OUMIJIA quá thời gian chờ (" +
                    request.Timeout + " ms). Vui lòng kiểm tra mạng rồi thử lại.");
            }

            try
            {
                return (HttpWebResponse)await responseTask.ConfigureAwait(false);
            }
            catch (WebException ex)
            {
                HttpStatusCode? status = null;
                string body = null;
                var errorResponse = ex.Response as HttpWebResponse;
                if (errorResponse != null)
                {
                    using (errorResponse)
                    {
                        status = errorResponse.StatusCode;
                        try
                        {
                            using (Stream stream = errorResponse.GetResponseStream())
                            if (stream != null)
                            using (var reader = new StreamReader(stream, Encoding.UTF8))
                                body = await reader.ReadToEndAsync().ConfigureAwait(false);
                        }
                        catch { }
                    }
                }
                EdzLibraryErrorResponse workerError = ParseWorkerError(body);
                string message = workerError == null ? null : workerError.Message;
                if (String.IsNullOrWhiteSpace(message) && workerError != null) message = workerError.Error;
                if (String.IsNullOrWhiteSpace(message))
                {
                    if (status.HasValue)
                        message = "Worker OUMIJIA trả lỗi HTTP " + (int)status.Value + ".";
                    else if (ex.Status == WebExceptionStatus.Timeout)
                        message = "Kết nối Worker OUMIJIA quá thời gian chờ. Vui lòng kiểm tra mạng rồi thử lại.";
                    else if (ex.Status == WebExceptionStatus.ConnectFailure)
                        message = "Không kết nối được Worker OUMIJIA. Vui lòng kiểm tra địa chỉ Worker và mạng.";
                    else
                        message = "Không kết nối được Worker OUMIJIA: " + ex.Message;
                }
                if (status.HasValue)
                    throw new EdzLibraryApiException(message, (int)status.Value,
                        workerError == null ? null : workerError.Error, ex);
                throw new InvalidOperationException(message, ex);
            }
        }

        private static async Task<HttpWebResponse> GetDownloadResponseAsync(HttpWebRequest request)
        {
            Task<WebResponse> responseTask = request.GetResponseAsync();
            Task timeoutTask = Task.Delay(request.Timeout);
            Task completed = await Task.WhenAny(responseTask, timeoutTask).ConfigureAwait(false);
            if (completed != responseTask && !responseTask.IsCompleted)
            {
                try { request.Abort(); } catch { }
                try { await responseTask.ConfigureAwait(false); } catch { /* observe abort */ }
                throw new TimeoutException("Kết nối kho R2 quá thời gian chờ. Vui lòng thử lại.");
            }

            try
            {
                return (HttpWebResponse)await responseTask.ConfigureAwait(false);
            }
            catch (WebException ex)
            {
                int? code = null;
                var errorResponse = ex.Response as HttpWebResponse;
                if (errorResponse != null)
                {
                    code = (int)errorResponse.StatusCode;
                    try { errorResponse.Close(); } catch { }
                }
                if (ex.Status == WebExceptionStatus.Timeout)
                    throw new TimeoutException("Kết nối kho R2 quá thời gian chờ. Vui lòng thử lại.", ex);
                if (code == 401 || code == 403)
                    throw new InvalidOperationException("Liên kết tải R2 đã hết hạn hoặc không còn hợp lệ (HTTP " +
                        code.Value + "). Vui lòng bấm Tải & nhập EDZ để tải lại.", ex);
                if (code.HasValue)
                    throw new InvalidOperationException("Không tải được file EDZ từ kho R2 (HTTP " +
                        code.Value + "). Vui lòng thử lại.", ex);
                throw new InvalidOperationException("Không kết nối được kho R2: " + ex.Message, ex);
            }
        }

        private static EdzLibraryErrorResponse ParseWorkerError(string body)
        {
            if (String.IsNullOrWhiteSpace(body)) return null;
            try
            {
                using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(body)))
                {
                    var error = (EdzLibraryErrorResponse)new DataContractJsonSerializer(
                        typeof(EdzLibraryErrorResponse)).ReadObject(stream);
                    if (error != null && (!String.IsNullOrWhiteSpace(error.Message) || !String.IsNullOrWhiteSpace(error.Error)))
                        return error;
                }
            }
            catch { }
            return null;
        }

        private static void ValidateDownloadUrl(string downloadUrl)
        {
            Uri uri;
            if (String.IsNullOrWhiteSpace(downloadUrl) ||
                !Uri.TryCreate(downloadUrl, UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttps &&
                 !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) ||
                !String.IsNullOrEmpty(uri.UserInfo))
                throw new InvalidDataException("Worker OUMIJIA trả về liên kết tải không an toàn hoặc không hợp lệ.");
        }

        private static HttpWebRequest CreateRequest(string baseUrl, string token, string path, string method)
        {
            var request = (HttpWebRequest)WebRequest.Create(baseUrl + path);
            request.Method = method;
            request.Accept = "application/json";
            request.KeepAlive = false;
            request.Timeout = 15000;
            request.ReadWriteTimeout = 60000;
            request.UserAgent = "Tool-Oumijia-EDZ";
            if (!String.IsNullOrEmpty(token))
                request.Headers[HttpRequestHeader.Authorization] = "Bearer " + token;
            return request;
        }

        private static byte[] SerializeJson<T>(T value)
        {
            var serializer = new DataContractJsonSerializer(typeof(T));
            using (var stream = new MemoryStream())
            {
                serializer.WriteObject(stream, value);
                return stream.ToArray();
            }
        }

        private static T DeserializeJson<T>(Stream stream)
        {
            try
            {
                return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
            }
            catch (SerializationException ex)
            {
                throw new InvalidDataException("Worker OUMIJIA trả về dữ liệu không hợp lệ.", ex);
            }
            catch (System.Xml.XmlException ex)
            {
                throw new InvalidDataException("Worker OUMIJIA trả về dữ liệu không hợp lệ.", ex);
            }
        }

        private static bool IsSha256Hex(string value)
        {
            if (String.IsNullOrEmpty(value) || value.Length != 64) return false;
            foreach (char ch in value)
            {
                bool hex = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f');
                if (!hex) return false;
            }
            return true;
        }

        private static bool IsValidEdzFileName(string name)
        {
            if (String.IsNullOrWhiteSpace(name)) return false;
            string trimmed = name.Trim();
            if (trimmed.Length <= 4 || trimmed.Length > 255) return false;
            if (!trimmed.EndsWith(".edz", StringComparison.OrdinalIgnoreCase)) return false;
            foreach (char ch in trimmed)
                if (ch == '/' || ch == '\\' || Char.IsControl(ch)) return false;
            return true;
        }

        private static Task<string> HashFileAsync(string path)
        {
            return Task.Run(delegate
            {
                using (var sha = SHA256.Create())
                using (var input = File.OpenRead(path))
                    return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
            });
        }

        private static string SafeFileName(string name)
        {
            name = Path.GetFileName(name ?? "download.edz");
            foreach (char invalid in Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '_');
            name = name.Trim().Trim('.');
            if (String.IsNullOrWhiteSpace(name)) name = "download.edz";
            if (!name.EndsWith(".edz", StringComparison.OrdinalIgnoreCase)) name += ".edz";
            return name;
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
