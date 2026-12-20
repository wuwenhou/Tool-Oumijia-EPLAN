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
    public sealed class EdzLibrarySearchResponse
    {
        [DataMember(Name="items")] public List<EdzLibraryItem> Items { get; set; }
        [DataMember(Name="total")] public int Total { get; set; }
    }

    [DataContract]
    public sealed class EdzLibraryItem
    {
        [DataMember(Name="artifact_id")] public string ArtifactId { get; set; }
        [DataMember(Name="sha256")] public string Sha256 { get; set; }
        [DataMember(Name="file_name")] public string FileName { get; set; }
        [DataMember(Name="size_bytes")] public long SizeBytes { get; set; }
        [DataMember(Name="brand")] public string Brand { get; set; }
        [DataMember(Name="part_number")] public string PartNumber { get; set; }
        [DataMember(Name="validation")] public string Validation { get; set; }
        [DataMember(Name="origin")] public string Origin { get; set; }
    }

    [DataContract]
    public sealed class EdzLibraryJob
    {
        [DataMember(Name="job_id")] public string JobId { get; set; }
        [DataMember(Name="sha256")] public string Sha256 { get; set; }
        [DataMember(Name="file_name")] public string FileName { get; set; }
        [DataMember(Name="size_bytes")] public long SizeBytes { get; set; }
        [DataMember(Name="status")] public string Status { get; set; }
        [DataMember(Name="bytes_done")] public long BytesDone { get; set; }
        [DataMember(Name="error")] public string Error { get; set; }
    }

    [DataContract]
    internal sealed class EdzLibraryDownloadRequest
    {
        [DataMember(Name="artifact_id", EmitDefaultValue=false)] public string ArtifactId { get; set; }
        [DataMember(Name="sha256", EmitDefaultValue=false)] public string Sha256 { get; set; }
    }

    public sealed class EdzLibraryConnectionSettings
    {
        public string BaseUrl { get; set; }
        public string Token { get; set; }
    }

    internal static class EdzLibrarySettingsStore
    {
        private static readonly string Root = Path.Combine(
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
            Uri uri;
            if (!Uri.TryCreate(value.BaseUrl, UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttps &&
                 !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
                throw new InvalidOperationException("API URL phải dùng HTTPS; HTTP chỉ được phép với loopback để kiểm thử.");
            if (String.IsNullOrWhiteSpace(value.Token) || value.Token.Length < 32)
                throw new InvalidOperationException("API token phải có ít nhất 32 ký tự.");

            Directory.CreateDirectory(Root);
            string urlTemp = UrlPath + ".tmp";
            string tokenTemp = TokenPath + ".tmp";
            byte[] clear = Encoding.UTF8.GetBytes(value.Token);
            byte[] encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
            try
            {
                File.WriteAllText(urlTemp, value.BaseUrl.Trim().TrimEnd('/'), Encoding.UTF8);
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

    public sealed class EdzLibraryApiClient
    {
        private readonly string _baseUrl;
        private readonly string _token;

        public EdzLibraryApiClient(EdzLibraryConnectionSettings settings)
        {
            if (settings == null) throw new ArgumentNullException("settings");
            Uri uri;
            if (!Uri.TryCreate(settings.BaseUrl, UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttps &&
                 !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
                throw new InvalidOperationException("API URL không hợp lệ hoặc không an toàn.");
            if (String.IsNullOrWhiteSpace(settings.Token) || settings.Token.Length < 32)
                throw new InvalidOperationException("API token chưa được cấu hình.");
            _baseUrl = settings.BaseUrl.Trim().TrimEnd('/');
            _token = settings.Token;
        }

        [DataContract]
        private sealed class HealthResponse
        {
            [DataMember(Name="ok")] public bool Ok { get; set; }
        }

        public async Task<bool> HealthAsync()
        {
            HealthResponse result = await GetJsonAsync<HealthResponse>("/api/v1/health").ConfigureAwait(false);
            return result != null && result.Ok;
        }

        public Task<EdzLibrarySearchResponse> SearchAsync(string query, string brand, int limit, int offset)
        {
            string path = "/api/v1/edz?q=" + Uri.EscapeDataString(query ?? String.Empty) +
                "&brand=" + Uri.EscapeDataString(brand ?? String.Empty) +
                "&limit=" + Math.Max(1, Math.Min(100, limit)) + "&offset=" + Math.Max(0, offset);
            return GetJsonAsync<EdzLibrarySearchResponse>(path);
        }

        public Task<EdzLibraryJob> CreateDownloadAsync(EdzLibraryItem item)
        {
            if (item == null) throw new ArgumentNullException("item");
            if (String.IsNullOrWhiteSpace(item.ArtifactId) &&
                (String.IsNullOrWhiteSpace(item.Sha256) || item.Sha256.Length != 64))
                throw new ArgumentException("Bản ghi EDZ không có mã định danh tải hợp lệ.", "item");
            var request = CreateRequest("/api/v1/downloads", "POST");
            request.ContentType = "application/json; charset=utf-8";
            byte[] body = SerializeJson(new EdzLibraryDownloadRequest
            {
                ArtifactId = item.ArtifactId,
                Sha256 = item.Sha256
            });
            request.ContentLength = body.Length;
            return SendPostAsync<EdzLibraryJob>(request, body);
        }

        public async Task<string> DownloadVerifiedAsync(
            EdzLibraryItem item, string destinationFolder, Action<long,long> progress)
        {
            if (item == null) throw new ArgumentNullException("item");
            if (String.IsNullOrWhiteSpace(item.ArtifactId) &&
                (String.IsNullOrWhiteSpace(item.Sha256) || item.Sha256.Length != 64))
                throw new InvalidOperationException("Bản ghi EDZ không có mã định danh tải hợp lệ.");
            if (item.SizeBytes <= 0)
                throw new InvalidOperationException("Dung lượng EDZ không hợp lệ.");
            Directory.CreateDirectory(destinationFolder);

            EdzLibraryJob job = await CreateDownloadAsync(item).ConfigureAwait(false);
            DateTime deadline = DateTime.UtcNow.AddHours(2);
            while (!String.Equals(job.Status, "ready", StringComparison.OrdinalIgnoreCase))
            {
                if (String.Equals(job.Status, "failed", StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(job.Status, "interrupted", StringComparison.OrdinalIgnoreCase) ||
                    String.Equals(job.Status, "cancelled", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Server không tải được EDZ: " + (job.Error ?? job.Status));
                if (DateTime.UtcNow >= deadline) throw new TimeoutException("Quá thời gian chờ tải EDZ.");
                if (progress != null) progress(job.BytesDone, job.SizeBytes);
                await Task.Delay(1000).ConfigureAwait(false);
                job = await GetJobAsync(job.JobId).ConfigureAwait(false);
            }
            // The server computes SHA-256 while downloading from Telegram; the
            // catalogue SHA is optional until the first verified download.
            if (String.IsNullOrWhiteSpace(job.Sha256) || job.Sha256.Length != 64)
                throw new InvalidDataException("Server không trả về SHA-256 đã xác minh cho EDZ.");
            if (job.SizeBytes != item.SizeBytes)
                throw new InvalidDataException("Dung lượng server không khớp bản ghi kho.");
            if (!String.IsNullOrWhiteSpace(item.Sha256) &&
                !String.Equals(item.Sha256, job.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("SHA-256 của kho không khớp SHA-256 server xác minh.");

            string expectedSha = job.Sha256.ToLowerInvariant();
            long expectedSize = job.SizeBytes;
            string safeName = SafeFileName(item.FileName);
            string stem = expectedSha.Substring(0, 12) + "-" + safeName;
            string partial = Path.Combine(destinationFolder, stem + ".partial");
            string final = Path.Combine(destinationFolder, stem);
            if (File.Exists(final))
            {
                if (String.Equals(await HashFileAsync(final).ConfigureAwait(false), expectedSha, StringComparison.OrdinalIgnoreCase))
                    return final;
                final = FindAvailablePath(destinationFolder, expectedSha.Substring(0, 12) + "-" +
                    Path.GetFileNameWithoutExtension(safeName), Path.GetExtension(safeName));
            }

            // A previous transfer may have received every byte before the connection
            // failed. Verify that complete partial locally instead of sending Range: bytes=<total>-.
            if (File.Exists(partial) && new FileInfo(partial).Length == expectedSize)
            {
                string partialHash = await HashFileAsync(partial).ConfigureAwait(false);
                if (String.Equals(partialHash, expectedSha, StringComparison.OrdinalIgnoreCase))
                {
                    File.Move(partial, final);
                    return final;
                }
                TryDelete(partial);
            }

            await TransferContentAsync(job.JobId, partial, expectedSize, progress).ConfigureAwait(false);
            var info = new FileInfo(partial);
            if (!info.Exists || info.Length != expectedSize)
            {
                TryDelete(partial);
                throw new InvalidDataException("Kích thước file tải về không khớp bản ghi kho.");
            }
            string digest = await HashFileAsync(partial).ConfigureAwait(false);
            if (!String.Equals(digest, expectedSha, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(partial);
                throw new InvalidDataException("SHA-256 trên Windows không khớp SHA-256 của kho OUMIJIA.");
            }
            // Never overwrite another local file, even when a prior partial/final is corrupt.
            if (File.Exists(final))
                final = FindAvailablePath(destinationFolder,
                    expectedSha.Substring(0, 12) + "-" + Path.GetFileNameWithoutExtension(safeName),
                    Path.GetExtension(safeName));
            File.Move(partial, final);
            return final;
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

        private async Task TransferContentAsync(string jobId, string partial, long total, Action<long,long> progress)
        {
            long offset = File.Exists(partial) ? new FileInfo(partial).Length : 0;
            if (offset > total) { TryDelete(partial); offset = 0; }
            var request = CreateRequest("/api/v1/downloads/" + Uri.EscapeDataString(jobId) + "/content", "GET");
            if (offset > 0) request.AddRange(offset);
            using (var response = (HttpWebResponse)await GetResponseAsync(request).ConfigureAwait(false))
            {
                bool append = offset > 0 && response.StatusCode == HttpStatusCode.PartialContent;
                if (!append) offset = 0;
                using (Stream input = response.GetResponseStream())
                using (var output = new FileStream(partial,
                    append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, true))
                {
                    byte[] buffer = new byte[1024 * 1024];
                    long received = offset;
                    while (true)
                    {
                        int read = await input.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                        if (read <= 0) break;
                        await output.WriteAsync(buffer, 0, read).ConfigureAwait(false);
                        received += read;
                        if (progress != null) progress(received, total);
                    }
                    await output.FlushAsync().ConfigureAwait(false);
                }
            }
        }

        private Task<EdzLibraryJob> GetJobAsync(string id)
        {
            return GetJsonAsync<EdzLibraryJob>("/api/v1/downloads/" + Uri.EscapeDataString(id));
        }

        private async Task<T> GetJsonAsync<T>(string path)
        {
            var request = CreateRequest(path, "GET");
            using (var response = (HttpWebResponse)await GetResponseAsync(request).ConfigureAwait(false))
                return DeserializeJson<T>(response.GetResponseStream());
        }

        private async Task<T> SendPostAsync<T>(HttpWebRequest request, byte[] body)
        {
            using (Stream stream = await request.GetRequestStreamAsync().ConfigureAwait(false))
                await stream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
            using (var response = (HttpWebResponse)await GetResponseAsync(request).ConfigureAwait(false))
                return DeserializeJson<T>(response.GetResponseStream());
        }

        private async Task<WebResponse> GetResponseAsync(HttpWebRequest request)
        {
            try
            {
                // HttpWebRequest.Timeout does not reliably bound GetResponseAsync().
                // Race the async request against an explicit timer and abort the request
                // when the deadline expires so the UI receives a deterministic timeout.
                Task<WebResponse> responseTask = request.GetResponseAsync();
                Task timeoutTask = Task.Delay(request.Timeout);
                Task completed = await Task.WhenAny(responseTask, timeoutTask).ConfigureAwait(false);
                if (completed != responseTask && !responseTask.IsCompleted)
                {
                    request.Abort();
                    try { await responseTask.ConfigureAwait(false); }
                    catch { /* Observe the abort exception; the timeout is the useful error. */ }
                    throw new TimeoutException("Kết nối EDZ Library API quá thời gian chờ (" +
                        request.Timeout + " ms). Vui lòng kiểm tra mạng hoặc máy chủ.");
                }

                return await responseTask.ConfigureAwait(false);
            }
            catch (WebException ex)
            {
                string detail = ex.Message;
                if (ex.Response != null)
                {
                    using (ex.Response)
                    using (Stream stream = ex.Response.GetResponseStream())
                    {
                        if (stream != null)
                        using (var reader = new StreamReader(stream, Encoding.UTF8))
                            detail = await reader.ReadToEndAsync().ConfigureAwait(false);
                    }
                }
                throw new InvalidOperationException("EDZ Library API: " + detail, ex);
            }
        }

        private HttpWebRequest CreateRequest(string path, string method)
        {
            var request = (HttpWebRequest)WebRequest.Create(_baseUrl + path);
            request.Method = method;
            request.Headers[HttpRequestHeader.Authorization] = "Bearer " + _token;
            request.Accept = "application/json";
            request.KeepAlive = false;
            request.Timeout = 15000;
            request.ReadWriteTimeout = 120000;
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
            return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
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
            return String.IsNullOrWhiteSpace(name) ? "download.edz" : name;
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }
}
