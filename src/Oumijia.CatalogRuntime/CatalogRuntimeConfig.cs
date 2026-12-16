using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace Oumijia.CatalogRuntime
{
    /// <summary>Configuration problem (bad mode, missing allow-list, unsafe loopback flag).</summary>
    public sealed class CatalogConfigException : Exception
    {
        public CatalogConfigException(string message) : base(message) { }
    }

    /// <summary>
    /// Reads only the supported configuration keys. Unknown keys are ignored. The file never
    /// holds a License Key, session token, signed URL or secret; a template with Disabled mode
    /// is written when asked. A missing file means Disabled.
    /// </summary>
    public static class CatalogRuntimeConfig
    {
        public const string FileName = "catalog-runtime.json";

        public static string DefaultPath
        {
            get
            {
                return Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Tool Oumijia", FileName);
            }
        }

        public static CatalogRuntimeOptions Load(string path = null)
        {
            string file = String.IsNullOrEmpty(path) ? DefaultPath : path;
            CatalogRuntimeOptions options = CatalogRuntimeOptions.CreateDefault();
            if (!File.Exists(file)) return options;

            string text;
            try { text = File.ReadAllText(file); }
            catch (Exception ex) { throw new CatalogConfigException("Cannot read catalog runtime config: " + ex.Message); }

            Dictionary<string, object> root;
            try
            {
                root = new JavaScriptSerializer { MaxJsonLength = 256 * 1024 }
                    .DeserializeObject(text) as Dictionary<string, object>;
            }
            catch (Exception ex)
            {
                throw new CatalogConfigException("Catalog runtime config is not valid JSON: " + ex.Message);
            }
            if (root == null) throw new CatalogConfigException("Catalog runtime config root must be an object.");

            string mode = Str(root, "mode");
            CatalogRuntimeMode parsedMode;
            if (String.IsNullOrEmpty(mode) ||
                !Enum.TryParse(mode, true, out parsedMode) ||
                parsedMode < CatalogRuntimeMode.Disabled || parsedMode > CatalogRuntimeMode.Remote)
                throw new CatalogConfigException("Unknown catalog runtime mode: " + (mode ?? "(empty)"));
            options.Mode = parsedMode;

            options.WorkerBaseUrl = Str(root, "worker_base_url");
            options.ApiAllowedHosts = Strings(root, "api_allowed_hosts");
            options.StorageAllowedHosts = Strings(root, "storage_allowed_hosts");
            options.AllowLoopbackHttp = Bool(root, "allow_loopback_http", false);
            options.CatalogClientVersion = Str(root, "catalog_client_version");
            options.DeviceId = Str(root, "device_id");
            options.LocalCatalogDatabasePath = Str(root, "local_catalog_database_path");

            options.WorkerTimeoutMs = Int(root, "worker_timeout_ms", options.WorkerTimeoutMs, 1000, 300000);
            options.SnapshotTimeoutMs = Int(root, "snapshot_timeout_ms", options.SnapshotTimeoutMs, 1000, 300000);
            options.DownloadTimeoutMs = Int(root, "download_timeout_ms", options.DownloadTimeoutMs, 1000, 300000);
            options.DownloadReadWriteTimeoutMs = Int(root, "download_read_write_timeout_ms", options.DownloadReadWriteTimeoutMs, 1000, 600000);
            options.PollIntervalMs = Int(root, "poll_interval_ms", options.PollIntervalMs, 100, 5000);
            options.PollTimeoutMs = Int(root, "poll_timeout_ms", options.PollTimeoutMs, 100, 600000);
            options.MaxPollAttempts = Int(root, "max_poll_attempts", options.MaxPollAttempts, 1, 120);

            string dataDirectory = Str(root, "data_directory");
            if (!String.IsNullOrWhiteSpace(dataDirectory)) options.DataDirectory = dataDirectory;

            Validate(options);
            return options;
        }

        /// <summary>Fail closed: a remote mode without an explicit host allow-list is refused.</summary>
        public static void Validate(CatalogRuntimeOptions options)
        {
            if (options == null) throw new CatalogConfigException("Options are required.");
            if (String.IsNullOrWhiteSpace(options.DataDirectory))
                throw new CatalogConfigException("data_directory is required.");
            if (options.Mode != CatalogRuntimeMode.Remote) return;
            if (String.IsNullOrWhiteSpace(options.WorkerBaseUrl))
                throw new CatalogConfigException("worker_base_url is required in remote mode.");
            Uri uri;
            if (!Uri.TryCreate(options.WorkerBaseUrl, UriKind.Absolute, out uri) || String.IsNullOrEmpty(uri.Host))
                throw new CatalogConfigException("worker_base_url must be an absolute URL.");
            if (uri.Scheme != Uri.UriSchemeHttps &&
                !(options.AllowLoopbackHttp && uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
                throw new CatalogConfigException("remote worker_base_url must be HTTPS unless loopback HTTP is explicitly enabled for tests.");
            if (options.ApiAllowedHosts == null || options.ApiAllowedHosts.Length == 0)
                throw new CatalogConfigException("api_allowed_hosts must not be empty in remote mode.");
            if (options.StorageAllowedHosts == null || options.StorageAllowedHosts.Length == 0)
                throw new CatalogConfigException("storage_allowed_hosts must not be empty in remote mode.");
        }

        /// <summary>Writes a template with no endpoint, token, License Key or client version.</summary>
        public static void WriteTemplate(string path)
        {
            const string json =
                "{\n" +
                "  \"mode\": \"Disabled\",\n" +
                "  \"worker_base_url\": null,\n" +
                "  \"api_allowed_hosts\": [],\n" +
                "  \"storage_allowed_hosts\": [],\n" +
                "  \"allow_loopback_http\": false,\n" +
                "  \"catalog_client_version\": null,\n" +
                "  \"device_id\": null,\n" +
                "  \"local_catalog_database_path\": null\n" +
                "}\n";
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!String.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, json);
        }

        private static string Str(Dictionary<string, object> d, string key)
        {
            object value;
            return d.TryGetValue(key, out value) && value != null ? Convert.ToString(value) : null;
        }

        private static bool Bool(Dictionary<string, object> d, string key, bool fallback)
        {
            object value;
            if (!d.TryGetValue(key, out value) || value == null) return fallback;
            bool result;
            return Boolean.TryParse(Convert.ToString(value), out result) ? result : fallback;
        }

        private static int Int(Dictionary<string, object> d, string key, int fallback, int min, int max)
        {
            object value;
            if (!d.TryGetValue(key, out value) || value == null) return fallback;
            int result;
            if (!Int32.TryParse(Convert.ToString(value), out result) || result < min || result > max)
                throw new CatalogConfigException(key + " must be between " + min + " and " + max + ".");
            return result;
        }

        private static string[] Strings(Dictionary<string, object> d, string key)
        {
            object value;
            if (!d.TryGetValue(key, out value) || value == null) return new string[0];
            var list = value as object[];
            if (list == null) throw new CatalogConfigException(key + " must be an array of host names.");
            var result = new List<string>();
            foreach (object item in list)
            {
                string host = Convert.ToString(item);
                if (!String.IsNullOrWhiteSpace(host)) result.Add(host);
            }
            return result.ToArray();
        }
    }
}
