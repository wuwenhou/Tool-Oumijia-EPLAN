using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using Oumijia.EdzReader;

namespace Oumijia.EplanUi
{
    // Preview only: no extraction to disk, no database writes, no network lookup.
    internal static class EdzPreviewImages
    {
        private const int MaxImageBytes = 12 * 1024 * 1024;
        private const int MaxImages = 8;
        private const int MaxPixels = 12000000;
        private const long MaxArchiveBytes = 512L * 1024 * 1024;

        internal static List<Image> FromLocalFile(string path, CancellationToken token)
        {
            var result = new List<Image>();
            if (String.IsNullOrWhiteSpace(path) || !IsRaster(path) || token.IsCancellationRequested) return result;
            try
            {
                // Limit to a normal local drive path; never open UNC/device paths.
                if (path.Length < 3 || !Char.IsLetter(path[0]) || path[1] != ':' ||
                    (path[2] != '\\' && path[2] != '/')) return result;
                string full = Path.GetFullPath(path);
                var drive = new DriveInfo(Path.GetPathRoot(full));
                if (drive.DriveType != DriveType.Fixed && drive.DriveType != DriveType.Removable) return result;
                for (string current = full; current != null; current = Path.GetDirectoryName(current))
                {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return result;
                }
                using (var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    if (stream.Length > MaxImageBytes) return result;
                    var image = Decode(ReadBounded(stream, MaxImageBytes, token));
                    if (image != null) result.Add(image);
                }
            }
            catch (Exception) { /* missing/corrupt preview never blocks export */ }
            return result;
        }

        internal static List<Image> FromArchive(string path, string packageKey, string sourceXmlEntry, CancellationToken token)
        {
            var result = new List<Image>();
            if (String.IsNullOrWhiteSpace(packageKey) || String.IsNullOrWhiteSpace(sourceXmlEntry)) return result;
            try
            {
                if (token.IsCancellationRequested || new FileInfo(path).Length > MaxArchiveBytes) return result;
                using (var archive = EdzArchive.Open(path))
                {
                    var entries = archive.GetEntries().Where(e => !e.IsDirectory).ToList();
                    var manifests = entries.Where(e => Normalize(e.Key) == "manifest.xml").ToList();
                    if (manifests.Count != 1) return result;
                    byte[] xml;
                    using (var stream = archive.OpenEntryStream(manifests[0].Key))
                        xml = ReadBounded(stream, 1024 * 1024, token);
                    if (xml == null) return result;
                    XDocument doc;
                    using (var ms = new MemoryStream(xml))
                    using (var reader = XmlReader.Create(ms, new XmlReaderSettings
                    {
                        DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                        MaxCharactersInDocument = 1024 * 1024
                    }))
                        doc = XDocument.Load(reader);
                    var packages = doc.Descendants("package").Where(p =>
                        String.Equals((string)p.Attribute("type"), "part", StringComparison.OrdinalIgnoreCase) &&
                        String.Equals((string)p.Attribute("key"), packageKey, StringComparison.OrdinalIgnoreCase) &&
                        p.Descendants("item").Any(i => String.Equals((string)i.Attribute("type"), "partxml", StringComparison.OrdinalIgnoreCase)
                            && String.Equals((string)i.Attribute("name"), "part", StringComparison.OrdinalIgnoreCase)
                            && Normalize("items/partxml/" + (string)i.Attribute("locator")) == Normalize(sourceXmlEntry))).ToList();
                    if (packages.Count != 1) return result;
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var item in packages[0].Descendants("item"))
                    {
                        if (token.IsCancellationRequested || result.Count >= MaxImages) break;
                        if (!String.Equals((string)item.Attribute("type"), "picture", StringComparison.OrdinalIgnoreCase)) continue;
                        var locator = ((string)item.Attribute("locator") ?? "").Replace('\\', '/').TrimStart('/');
                        if (String.IsNullOrWhiteSpace(locator) || locator.Contains(":") ||
                            locator.Split('/').Any(x => x == ".." || x == ".")) continue;
                        var key = Normalize("items/picture/" + locator);
                        if (!IsRaster(key) || !seen.Add(key)) continue;
                        var matches = entries.Where(e => Normalize(e.Key) == key).Take(2).ToList();
                        if (matches.Count != 1 || matches[0].Size > MaxImageBytes) continue;
                        try
                        {
                            using (var stream = archive.OpenEntryStream(matches[0].Key))
                            {
                                var image = Decode(ReadBounded(stream, MaxImageBytes, token));
                                if (image != null) result.Add(image);
                            }
                        }
                        catch (Exception) { /* skip a broken entry */ }
                    }
                }
            }
            catch (Exception) { /* malformed manifest or unavailable archive: empty/partial preview */ }
            return result;
        }

        // Resolve only a schematic macro explicitly linked by the selected part.
        // Never use a macro from another package or fall back by basename.
        internal static byte[] ReadSchematicMacro(string path, string packageKey, string sourceXmlEntry,
            string macroReference, CancellationToken token)
        {
            const int maxBytes = 16 * 1024 * 1024;
            string relative = MacroRelativePath(macroReference);
            if (relative == null || String.IsNullOrWhiteSpace(packageKey) ||
                String.IsNullOrWhiteSpace(sourceXmlEntry)) return null;
            try
            {
                if (token.IsCancellationRequested || new FileInfo(path).Length > MaxArchiveBytes) return null;
                using (var archive = EdzArchive.Open(path))
                {
                    var entries = archive.GetEntries().Where(e => !e.IsDirectory).ToList();
                    var manifests = entries.Where(e => Normalize(e.Key) == "manifest.xml").ToList();
                    if (manifests.Count != 1) return null;
                    byte[] xml;
                    using (var stream = archive.OpenEntryStream(manifests[0].Key))
                        xml = ReadBounded(stream, 1024 * 1024, token);
                    if (xml == null) return null;
                    XDocument doc;
                    using (var ms = new MemoryStream(xml))
                    using (var reader = XmlReader.Create(ms, new XmlReaderSettings {
                        DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
                        MaxCharactersInDocument = 1024 * 1024 }))
                        doc = XDocument.Load(reader);
                    var packages = doc.Descendants("package").Where(p =>
                        String.Equals((string)p.Attribute("type"), "part", StringComparison.OrdinalIgnoreCase) &&
                        String.Equals((string)p.Attribute("key"), packageKey, StringComparison.OrdinalIgnoreCase) &&
                        p.Descendants("item").Any(i => String.Equals((string)i.Attribute("type"), "partxml", StringComparison.OrdinalIgnoreCase) &&
                            String.Equals((string)i.Attribute("name"), "part", StringComparison.OrdinalIgnoreCase) &&
                            Normalize("items/partxml/" + (string)i.Attribute("locator")) == Normalize(sourceXmlEntry))).ToList();
                    if (packages.Count != 1) return null;
                    var matchingItems = packages[0].Descendants("item").Where(i =>
                        String.Equals((string)i.Attribute("type"), "macro", StringComparison.OrdinalIgnoreCase) &&
                        String.Equals(MacroRelativePath((string)i.Attribute("locator")), relative, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (matchingItems.Count != 1) return null;
                    string locator = MacroRelativePath((string)matchingItems[0].Attribute("locator"));
                    var candidates = entries.Where(e => Normalize(e.Key) == Normalize("items/macro/" + locator)).ToList();
                    if (candidates.Count != 1 || candidates[0].Size > maxBytes) return null;
                    using (var stream = archive.OpenEntryStream(candidates[0].Key))
                        return ReadBounded(stream, maxBytes, token);
                }
            }
            catch (Exception) { return null; }
        }

        internal static string MacroRelativePath(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return null;
            string s = value.Trim().Replace('\\', '/');
            const string prefix = "$(MD_MACROS)/";
            if (s.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) s = s.Substring(prefix.Length);
            if (s.StartsWith("/") || s.Contains(":") || s.Contains("$") ||
                s.Split('/').Any(x => x == "." || x == ".." || x.Length == 0 ||
                    x.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)) return null;
            return IsSchematicMacro(s) ? s : null;
        }

        internal static bool IsSchematicMacro(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return false;
            try {
                string ext = Path.GetExtension(path);
                return String.Equals(ext, ".ema", StringComparison.OrdinalIgnoreCase) ||
                       String.Equals(ext, ".ems", StringComparison.OrdinalIgnoreCase);
            } catch (ArgumentException) { return false; }
        }

        private static string Normalize(string value)
        {
            return (value ?? "").Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        }

        private static bool IsRaster(string path)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            return ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp";
        }

        private static byte[] ReadBounded(Stream stream, int max, CancellationToken token)
        {
            if (stream == null) return null;
            using (var ms = new MemoryStream())
            {
                var buffer = new byte[65536];
                while (!token.IsCancellationRequested)
                {
                    int n = stream.Read(buffer, 0, buffer.Length);
                    if (n == 0) return ms.ToArray();
                    if (ms.Length + n > max) return null;
                    ms.Write(buffer, 0, n);
                }
                return null;
            }
        }

        // Check raster header dimensions before GDI+ decoding to bound pixel allocation.
        private static bool SafeSize(long w, long h)
        {
            return w > 0 && h > 0 && w <= 8192 && h <= 8192 && w * h <= MaxPixels;
        }

        private static long Big32(byte[] b, int i)
        {
            return ((long)b[i] << 24) | ((long)b[i+1] << 16) | ((long)b[i+2] << 8) | b[i+3];
        }

        private static bool ValidHeader(byte[] b)
        {
            if (b == null || b.Length < 26) return false;
            if (b[0] == 137 && b[1] == 80 && b[2] == 78 && b[3] == 71 &&
                b[4] == 13 && b[5] == 10 && b[6] == 26 && b[7] == 10 &&
                Big32(b, 8) == 13 && b[12] == 73 && b[13] == 72 && b[14] == 68 && b[15] == 82)
                return SafeSize(Big32(b, 16), Big32(b, 20));
            if (b[0] == 66 && b[1] == 77 && BitConverter.ToUInt32(b, 14) >= 40)
                return SafeSize(BitConverter.ToInt32(b, 18), Math.Abs((long)BitConverter.ToInt32(b, 22)));
            if (b[0] != 255 || b[1] != 216) return false;
            int p = 2;
            while (p + 4 < b.Length)
            {
                if (b[p++] != 255) return false;
                while (p < b.Length && b[p] == 255) p++;
                if (p >= b.Length) return false;
                int marker = b[p++];
                if (marker == 218 || marker == 217 || p + 2 > b.Length) return false;
                int len = (b[p] << 8) | b[p+1];
                if (len < 2 || p + len > b.Length) return false;
                if (marker == 192 || marker == 193 || marker == 194)
                    return len >= 8 && SafeSize((b[p+5] << 8) | b[p+6], (b[p+3] << 8) | b[p+4]);
                p += len;
            }
            return false;
        }

        private static Image Decode(byte[] data)
        {
            if (!ValidHeader(data)) return null;
            try
            {
                using (var ms = new MemoryStream(data))
                using (var source = Image.FromStream(ms, false, true))
                {
                    if (!SafeSize(source.Width, source.Height)) return null;
                    double ratio = Math.Min(1.0, 1800.0 / Math.Max(source.Width, source.Height));
                    return new Bitmap(source, Math.Max(1, (int)(source.Width * ratio)), Math.Max(1, (int)(source.Height * ratio)));
                }
            }
            catch (Exception) { return null; }
        }
    }
}
