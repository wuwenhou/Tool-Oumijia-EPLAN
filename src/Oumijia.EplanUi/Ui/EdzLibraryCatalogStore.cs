using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace Oumijia.EplanUi
{
    internal sealed class EdzLibraryCatalogEntry
    {
        public string PartKey { get; set; }
        public string FileName { get; set; }
        public string Manufacturer { get; set; }
        public long SizeBytes { get; set; }
        public string Sha256 { get; set; }
        public string Availability { get; set; }
    }

    [DataContract]
    internal sealed class EdzLibraryCatalogMeta
    {
        [DataMember(Name = "etag")] public string Etag { get; set; }
        [DataMember(Name = "generated_at")] public long GeneratedAt { get; set; }
        [DataMember(Name = "count")] public long Count { get; set; }
        [DataMember(Name = "synced_at")] public long SyncedAt { get; set; }
    }

    /// <summary>
    /// Local mirror of the Worker catalogue metadata, stored under
    /// %APPDATA%\Tool Oumijia\library-api as streamed TSV rows (no file bytes).
    /// Searches stream the file so the whole catalogue is never held in memory.
    /// </summary>
    internal static class EdzLibraryCatalogStore
    {
        private static readonly string CatalogPath = Path.Combine(EdzLibrarySettingsStore.Root, "catalog-cache.tsv");
        private static readonly string MetaPath = Path.Combine(EdzLibrarySettingsStore.Root, "catalog-meta.json");
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        public static bool Exists
        {
            get { return File.Exists(CatalogPath) && File.Exists(MetaPath); }
        }

        public static EdzLibraryCatalogMeta LoadMeta()
        {
            try
            {
                if (!File.Exists(MetaPath)) return null;
                using (var stream = new FileStream(MetaPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var serializer = new DataContractJsonSerializer(typeof(EdzLibraryCatalogMeta));
                    return serializer.ReadObject(stream) as EdzLibraryCatalogMeta;
                }
            }
            catch { return null; }
        }

        public static List<EdzLibraryCatalogEntry> Search(string query, int maxResults)
        {
            var results = new List<EdzLibraryCatalogEntry>();
            if (!File.Exists(CatalogPath)) return results;
            string needle = NormalizeSearch(query);
            using (var reader = new StreamReader(CatalogPath, Utf8NoBom))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    EdzLibraryCatalogEntry entry = ParseLine(line);
                    if (entry == null) continue;
                    if (needle.Length > 0 && !Matches(entry, needle)) continue;
                    results.Add(entry);
                    if (maxResults > 0 && results.Count >= maxResults) break;
                }
            }
            return results;
        }

        private static bool Matches(EdzLibraryCatalogEntry entry, string needle)
        {
            return NormalizeSearch(entry.PartKey).IndexOf(needle, StringComparison.Ordinal) >= 0 ||
                   NormalizeSearch(entry.FileName).IndexOf(needle, StringComparison.Ordinal) >= 0 ||
                   NormalizeSearch(entry.Manufacturer).IndexOf(needle, StringComparison.Ordinal) >= 0;
        }

        public static void AppendEntry(EdzLibraryCatalogEntry entry)
        {
            try
            {
                Directory.CreateDirectory(EdzLibrarySettingsStore.Root);
                using (var writer = new StreamWriter(CatalogPath, true, Utf8NoBom))
                    writer.WriteLine(FormatLine(entry));
            }
            catch { }
        }

        public static string NormalizeSearch(string value)
        {
            if (String.IsNullOrEmpty(value)) return String.Empty;
            string decomposed = value.Normalize(NormalizationForm.FormD)
                .Replace('đ', 'd').Replace('Đ', 'D');
            var builder = new StringBuilder(decomposed.Length);
            foreach (char c in decomposed)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
                builder.Append(Char.ToLowerInvariant(c));
            }
            string lowered = builder.ToString();
            var collapsed = new StringBuilder(lowered.Length);
            bool lastWasSpace = true;
            foreach (char c in lowered)
            {
                if (Char.IsWhiteSpace(c))
                {
                    if (!lastWasSpace) collapsed.Append(' ');
                    lastWasSpace = true;
                }
                else
                {
                    collapsed.Append(c);
                    lastWasSpace = false;
                }
            }
            return collapsed.ToString().Trim();
        }

        private static string Sanitize(string value)
        {
            if (value == null) return String.Empty;
            return value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        private static string FormatLine(EdzLibraryCatalogEntry entry)
        {
            return String.Join("\t", new[]
            {
                Sanitize(entry.PartKey),
                Sanitize(entry.FileName),
                Sanitize(entry.Manufacturer),
                entry.SizeBytes.ToString(CultureInfo.InvariantCulture),
                Sanitize(entry.Sha256),
                Sanitize(entry.Availability)
            });
        }

        private static EdzLibraryCatalogEntry ParseLine(string line)
        {
            if (String.IsNullOrEmpty(line)) return null;
            string[] parts = line.Split('\t');
            if (parts.Length < 6) return null;
            long size;
            if (!Int64.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out size)) return null;
            return new EdzLibraryCatalogEntry
            {
                PartKey = parts[0],
                FileName = parts[1],
                Manufacturer = parts[2],
                SizeBytes = size,
                Sha256 = parts[4],
                Availability = parts[5]
            };
        }

        internal sealed class SyncWriter : IDisposable
        {
            private readonly string _tempPath;
            private readonly StreamWriter _writer;
            private bool _committed;

            public long Count { get; private set; }

            public SyncWriter()
            {
                Directory.CreateDirectory(EdzLibrarySettingsStore.Root);
                _tempPath = CatalogPath + ".tmp";
                _writer = new StreamWriter(_tempPath, false, Utf8NoBom);
            }

            public void AppendPage(IEnumerable<EdzLibraryCatalogItem> items)
            {
                foreach (EdzLibraryCatalogItem item in items)
                {
                    if (item == null || String.IsNullOrWhiteSpace(item.PartKey)) continue;
                    _writer.WriteLine(FormatLine(new EdzLibraryCatalogEntry
                    {
                        PartKey = item.PartKey,
                        FileName = item.FileName,
                        Manufacturer = item.Manufacturer ?? item.Brand,
                        SizeBytes = item.SizeBytes,
                        Sha256 = item.Sha256,
                        Availability = item.Availability
                    }));
                    Count++;
                }
            }

            public void Commit(EdzLibraryCatalogMeta meta)
            {
                _writer.Flush();
                _writer.Dispose();
                ReplaceFile(_tempPath, CatalogPath);
                string metaTemp = MetaPath + ".tmp";
                using (var stream = new FileStream(metaTemp, FileMode.Create, FileAccess.Write, FileShare.None))
                {
                    var serializer = new DataContractJsonSerializer(typeof(EdzLibraryCatalogMeta));
                    serializer.WriteObject(stream, meta);
                }
                ReplaceFile(metaTemp, MetaPath);
                _committed = true;
            }

            private static void ReplaceFile(string source, string destination)
            {
                if (File.Exists(destination)) File.Replace(source, destination, null);
                else File.Move(source, destination);
            }

            public void Dispose()
            {
                try { _writer.Dispose(); } catch { }
                if (!_committed)
                {
                    try { if (File.Exists(_tempPath)) File.Delete(_tempPath); } catch { }
                }
            }
        }
    }
}
