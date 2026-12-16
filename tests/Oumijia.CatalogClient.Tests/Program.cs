using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Data.Sqlite;
using Oumijia.CatalogClient;

namespace Oumijia.CatalogClient.Tests
{
    internal static class Program
    {
        private static int _pass, _fail, _skip;
        private static readonly StringBuilder Failures = new StringBuilder();
        private static string _work;
        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };

        private static int Main()
        {
            _work = Path.Combine(Path.GetTempPath(), "oumijia-m3-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_work);
            try
            {
                Section("A. Local catalogue provider");
                RunProviderTests();
                Section("B. Snapshot bootstrap");
                using (var mock = new MockWorker()) RunSnapshotTests(mock);
                Section("C. Download client");
                using (var mock = new MockWorker()) RunDownloadTests(mock);
                Section("D. End-to-end local mock workflow");
                using (var mock = new MockWorker()) RunEndToEndWorkflow(mock);
            }
            finally { try { Directory.Delete(_work, true); } catch { } }

            Console.WriteLine();
            Console.WriteLine("TOTAL=" + (_pass + _fail + _skip) + " PASS=" + _pass + " FAIL=" + _fail + " SKIP=" + _skip);
            if (_fail > 0) { Console.WriteLine(Failures.ToString()); return 1; }
            return 0;
        }

        // ================================================================ provider
        private static void RunProviderTests()
        {
            string path = Path.Combine(_work, "provider.db");
            SqliteCatalogProvider.CreateDatabase(path, new CatalogProviderOptions(), true);
            using (var p = new SqliteCatalogProvider(path))
            {
                p.UpsertRecord(Rec("R1", "V1", "P1", "A1", "6ES7 215-1AG40-0XB0", "Động cơ A.edz", "Siemens", "Động cơ xoay chiều", CatalogValidationLevel.SourceOriginal, CatalogAvailability.PendingCache, false));
                p.UpsertRecord(Rec("R2", "V2", "P2", "A2", "6ES7 215-1AG40-0XB1", "Máy biến áp.edz", "ABB", "Máy biến áp 220V", CatalogValidationLevel.EplanApproved, CatalogAvailability.Available, true, "2022.0.3"));
                p.UpsertRecord(Rec("R3", "V3", "P3", "A3", "ABC-123/XY_9.8 \"quoted\"", "Đồng hồ.edz", "Điện Hà Nội", "Đồng hồ áp suất", CatalogValidationLevel.StructuralOnly, CatalogAvailability.Available, true));
                p.UpsertRecord(Rec("R4", "V4", "P4", "A4", "GEN-UNVERIFIED-1", "Gen.edz", "Synthetic", "Generated", CatalogValidationLevel.GeneratedUnverified, CatalogAvailability.Available, false));
                p.UpsertRecord(Rec("R5", "V5", "P5", "A5", "WITHDRAWN-1", "W.edz", "Synthetic", "Withdrawn", CatalogValidationLevel.SourceOriginal, CatalogAvailability.Available, true, null, true));
                p.UpsertRecord(Rec("R6", "V6", "P6", "A6", "CONFLICT-1", "C.edz", "Synthetic", "Conflict", CatalogValidationLevel.SourceOriginal, CatalogAvailability.Available, true, null, false, true));
                p.UpsertRecord(Rec("R8", "V8", "P8", "A8", "AB-123", "Ab.edz", "Synthetic", "Short token record", CatalogValidationLevel.SourceOriginal, CatalogAvailability.Available, true));
                p.UpsertRecord(Rec("R9", "V9", "P9", "A9", "PREFIX-A", "a.edz", "Synthetic", "Prefix a", CatalogValidationLevel.SourceOriginal, CatalogAvailability.Available, true));
                p.UpsertRecord(Rec("R10", "V10", "P10", "A10", "PREFIX-AB", "ab.edz", "Synthetic", "Prefix ab", CatalogValidationLevel.SourceOriginal, CatalogAvailability.Available, true));
                p.UpsertRecord(Rec("R11", "V11", "P11", "A11", "PREFIX-B", "b.edz", "Synthetic", "Prefix b", CatalogValidationLevel.SourceOriginal, CatalogAvailability.Available, true));
                p.UpsertRecord(Rec("R12", "V12", "P12", "A12", "SUPPLEMENTARY-A", "\U00010400.edz", "Synthetic", "Supplementary lower range", CatalogValidationLevel.SourceOriginal, CatalogAvailability.Available, true));
                p.UpsertRecord(Rec("R13", "V13", "P13", "A13", "SUPPLEMENTARY-B", "\U00010429.edz", "Synthetic", "Supplementary next scalar", CatalogValidationLevel.SourceOriginal, CatalogAvailability.Available, true));

                var badFilenameKey = Rec("BAD-FILENAME", "VBAD", "PBAD", "ABAD", "BAD-KEY", "real-name.edz", "Synthetic", "bad identity", CatalogValidationLevel.SourceOriginal, CatalogAvailability.Available, true);
                badFilenameKey.FilenameKeyV1 = "@edz-file:wrong-name.edz";
                bool badKeyRejected = false;
                try { p.UpsertRecord(badFilenameKey); }
                catch (CatalogException ex) { badKeyRejected = ex.ErrorCode == "INVALID_FILENAME_KEY_V1"; }
                Check("P-28", "provider rejects a filename key inconsistent with filename",
                    "INVALID_FILENAME_KEY_V1", badKeyRejected ? "INVALID_FILENAME_KEY_V1" : "NOT_REJECTED", badKeyRejected);

                var supplementaryPrefix = p.Search(new CatalogQuery { FilenamePrefix = "\U00010400" });
                Check("P-29", "filename prefix range includes supplementary scalar and excludes its successor",
                    "R12", String.Join(",", supplementaryPrefix.Items.Select(x => x.CatalogRecordId)),
                    supplementaryPrefix.Items.Count == 1 && supplementaryPrefix.Items[0].CatalogRecordId == "R12");

                string normalizedSupplementaryPrefix = FilenameIdentity.SearchPrefixV1("\U00010400");
                string supplementaryUpperBound = FilenameIdentity.PrefixSuccessor(normalizedSupplementaryPrefix);
                Check("P-30", "supplementary-plane prefix successor advances by Unicode scalar",
                    "@edz-file:\U00010429", supplementaryUpperBound, supplementaryUpperBound == "@edz-file:\U00010429");

                Check("P-01", "exact part key preserves canonical value",
                    "1 result, 6ES7 215-1AG40-0XB0",
                    Describe(p.Search(new CatalogQuery { ExactPartKey = "6ES7 215-1AG40-0XB0" })),
                    p.Search(new CatalogQuery { ExactPartKey = "6ES7 215-1AG40-0XB0" }).Items.Count == 1 &&
                    p.Search(new CatalogQuery { ExactPartKey = "6ES7 215-1AG40-0XB0" }).Items[0].PartKey == "6ES7 215-1AG40-0XB0");
                Check("P-02", "exact part key is binary (case sensitive)",
                    "0 results for lowercase", p.Search(new CatalogQuery { ExactPartKey = "6es7 215-1ag40-0xb0" }).Items.Count,
                    p.Search(new CatalogQuery { ExactPartKey = "6es7 215-1ag40-0xb0" }).Items.Count == 0);

                var byFilename = p.Search(new CatalogQuery { FilenamePrefix = FilenameIdentity.KeyV1("Động cơ A.edz").Substring(0, 16) });
                Check("P-03", "filename prefix range on frozen key",
                    "contains R1", String.Join(",", byFilename.Items.Select(x => x.CatalogRecordId)),
                    byFilename.Items.Any(x => x.CatalogRecordId == "R1"));
                var byFilenameNoDia = p.Search(new CatalogQuery { FilenamePrefix = "@edz-file:dong" });
                Check("P-04", "filename_key_v1 is NFC+lower only (diacritics significant)",
                    "0 for 'dong' vs 'động'", byFilenameNoDia.Items.Count, byFilenameNoDia.Items.Count == 0);

                var byMfr = p.Search(new CatalogQuery { Manufacturer = "Siemens" });
                Check("P-05", "manufacturer filter", "R1", String.Join(",", byMfr.Items.Select(x => x.CatalogRecordId)),
                    byMfr.Items.Count == 1 && byMfr.Items[0].CatalogRecordId == "R1");
                var byMfrVi = p.Search(new CatalogQuery { Manufacturer = "Điện Hà Nội", AllowedValidationLevels = (CatalogValidationLevel[])Enum.GetValues(typeof(CatalogValidationLevel)) });
                Check("P-06", "Vietnamese manufacturer filter", "R3", String.Join(",", byMfrVi.Items.Select(x => x.CatalogRecordId)),
                    byMfrVi.Items.Count == 1 && byMfrVi.Items[0].CatalogRecordId == "R3");

                var fts = p.Search(new CatalogQuery { Text = "dong" });
                Check("P-07", "unicode61 text search (Vietnamese diacritics folded)", "contains R1",
                    String.Join(",", fts.Items.Select(x => x.CatalogRecordId)), fts.Items.Any(x => x.CatalogRecordId == "R1"));
                var mixed = p.Search(new CatalogQuery { Text = "ĐỘNG CƠ" });
                var plain = p.Search(new CatalogQuery { Text = "dong co" });
                Check("P-08", "mixed case == no-diacritic query",
                    String.Join(",", plain.Items.Select(x => x.CatalogRecordId)),
                    String.Join(",", mixed.Items.Select(x => x.CatalogRecordId)),
                    String.Join(",", mixed.Items.Select(x => x.CatalogRecordId)) == String.Join(",", plain.Items.Select(x => x.CatalogRecordId)));

                var sub = p.Search(new CatalogQuery { Text = "AG40" });
                Check("P-09", "trigram substring >=3", "contains R1", String.Join(",", sub.Items.Select(x => x.CatalogRecordId)),
                    sub.Items.Any(x => x.CatalogRecordId == "R1"));
                var twoChar = p.Search(new CatalogQuery { Text = "AG" });
                Check("P-10", "2-char substring is explicitly unsupported (not silently matched)",
                    "SHORT_QUERY_UNSUPPORTED", twoChar.Notice, twoChar.Notice == "SHORT_QUERY_UNSUPPORTED" && twoChar.Items.Count == 0);
                var oneChar = p.Search(new CatalogQuery { Text = "6" });
                Check("P-11", "1-char substring is explicitly unsupported",
                    "SHORT_QUERY_UNSUPPORTED", oneChar.Notice, oneChar.Notice == "SHORT_QUERY_UNSUPPORTED" && oneChar.Items.Count == 0);

                using (var fallback = new SqliteCatalogProvider(path, new CatalogProviderOptions { AllowShortQueryTokenFallback = true }))
                {
                    var shortFallback = fallback.Search(new CatalogQuery { Text = "ab" });
                    Check("P-12", "2-char token fallback is labelled, not substring",
                        "SHORT_QUERY_TOKEN_FALLBACK + contains R8",
                        shortFallback.Notice + " " + String.Join(",", shortFallback.Items.Select(x => x.CatalogRecordId)),
                        shortFallback.Notice == "SHORT_QUERY_TOKEN_FALLBACK" && shortFallback.Items.Any(x => x.CatalogRecordId == "R8"));
                }

                int before = (int)p.Count();
                CatalogQueryResult hostile = null;
                Exception hostileError = null;
                try { hostile = p.Search(new CatalogQuery { Text = "\" AND OR NOT NEAR( * ^ :" }); }
                catch (Exception ex) { hostileError = ex; }
                Check("P-13", "FTS operator/punctuation input is escaped, no exception",
                    "no exception, not all rows", hostileError == null ? String.Join(",", hostile.Items.Select(x => x.CatalogRecordId)) : hostileError.GetType().Name,
                    hostileError == null && hostile.Items.Count < before);

                Exception injectionError = null;
                try { p.Search(new CatalogQuery { Text = "'; DROP TABLE catalog_records; --" }); }
                catch (Exception ex) { injectionError = ex; }
                Check("P-14", "injection-like text cannot change SQL structure",
                    "no exception, table intact", injectionError == null ? p.Count().ToString() : injectionError.GetType().Name,
                    injectionError == null && p.Count() == before);

                var punct = p.Search(new CatalogQuery { Text = "ABC-123/XY_9.8 \"quoted\"", AllowedValidationLevels = (CatalogValidationLevel[])Enum.GetValues(typeof(CatalogValidationLevel)) });
                Check("P-15", "valid punctuation/quoted input is searchable", "contains R3",
                    String.Join(",", punct.Items.Select(x => x.CatalogRecordId)), punct.Items.Any(x => x.CatalogRecordId == "R3"));

                var page1 = p.Search(new CatalogQuery { Limit = 2 });
                var page2 = p.Search(new CatalogQuery { Limit = 2, AfterPartKey = page1.NextPartKey, AfterRecordId = page1.NextRecordId });
                Check("P-16", "keyset pagination has no overlap",
                    "0 overlap",
                    String.Join(",", page1.Items.Select(x => x.CatalogRecordId).Intersect(page2.Items.Select(x => x.CatalogRecordId))),
                    !page1.Items.Select(x => x.CatalogRecordId).Intersect(page2.Items.Select(x => x.CatalogRecordId)).Any());
                var seen = new HashSet<string>();
                string ak = null, ai = null;
                while (true)
                {
                    var page = p.Search(new CatalogQuery { Limit = 2, AfterPartKey = ak, AfterRecordId = ai });
                    foreach (var item in page.Items) seen.Add(item.CatalogRecordId);
                    if (!page.HasMore) break;
                    ak = page.NextPartKey; ai = page.NextRecordId;
                }
                Check("P-17", "keyset walk returns every visible record once", "8 visible records", seen.Count, seen.Count == 8);

                var bounded = p.Search(new CatalogQuery { Limit = 10000 });
                Check("P-18", "limit is bounded", "<= 200", bounded.Items.Count, bounded.Items.Count <= CatalogQuery.MaxLimit);

                var visibleIds = p.Search(new CatalogQuery()).Items.Select(x => x.CatalogRecordId).ToList();
                Check("P-19", "default visibility hides STRUCTURAL_ONLY and GENERATED_UNVERIFIED",
                    "no R3/R4/R5/R6", String.Join(",", visibleIds),
                    !visibleIds.Contains("R3") && !visibleIds.Contains("R4") && !visibleIds.Contains("R5") && !visibleIds.Contains("R6"));
                var allLevels = p.Search(new CatalogQuery
                {
                    AllowedValidationLevels = (CatalogValidationLevel[])Enum.GetValues(typeof(CatalogValidationLevel))
                });
                Check("P-20", "explicit policy can include STRUCTURAL_ONLY",
                    "contains R3", String.Join(",", allLevels.Items.Select(x => x.CatalogRecordId)),
                    allLevels.Items.Any(x => x.CatalogRecordId == "R3"));

                var available = p.Search(new CatalogQuery { Availability = CatalogAvailability.Available });
                Check("P-21", "availability filter", "no PendingCache", String.Join(",", available.Items.Select(x => x.CatalogRecordId)),
                    available.Items.All(x => x.Availability == CatalogAvailability.Available));

                Check("P-22", "SOURCE_ORIGINAL badge text exact",
                    "Original source file — EPLAN import not independently verified.",
                    CatalogVisibilityPolicy.BadgeText(CatalogValidationLevel.SourceOriginal, null),
                    CatalogVisibilityPolicy.BadgeText(CatalogValidationLevel.SourceOriginal, null) == "Original source file — EPLAN import not independently verified.");
                Check("P-23", "STRUCTURAL_ONLY badge text exact",
                    "Package structure checked — EPLAN import not confirmed.",
                    CatalogVisibilityPolicy.BadgeText(CatalogValidationLevel.StructuralOnly, null),
                    CatalogVisibilityPolicy.BadgeText(CatalogValidationLevel.StructuralOnly, null) == "Package structure checked — EPLAN import not confirmed.");
                Check("P-24", "EPLAN_APPROVED badge shows tested version",
                    "contains 2022.0.3", CatalogVisibilityPolicy.BadgeText(CatalogValidationLevel.EplanApproved, "2022.0.3"),
                    CatalogVisibilityPolicy.BadgeText(CatalogValidationLevel.EplanApproved, "2022.0.3").Contains("2022.0.3"));

                // filename_key_v1 shared vectors: "@edz-file:" is the cross-system canonical prefix.
                var filenameVectors = new Dictionary<string, string>
                {
                    { "Part.edz", "@edz-file:part.edz" },
                    { "PART.EDZ", "@edz-file:part.edz" },
                    { "Động cơ.edz", "@edz-file:động cơ.edz" },
                    { "ĐỘNG CƠ.EDZ", "@edz-file:động cơ.edz" },
                    { "Ma\u0301y.edz", "@edz-file:máy.edz" },
                    { "Máy.edz", "@edz-file:máy.edz" },
                    { @"C:\dir\Part.edz", "@edz-file:part.edz" },
                    { "/dir/Part.edz", "@edz-file:part.edz" },
                    { "dir/sub/Part.edz", "@edz-file:part.edz" },
                    { " Part.edz", "@edz-file: part.edz" },
                    { "a.b.c.edz", "@edz-file:a.b.c.edz" },
                    { "Đ.edz", "@edz-file:đ.edz" },
                    { "\u0131.edz", "@edz-file:\u0131.edz" },
                    { "ß.edz", "@edz-file:ß.edz" },
                    { "電動機.edz", "@edz-file:電動機.edz" },
                    { "İstanbul.edz", "@edz-file:İstanbul.edz" },
                    { "Istanbul.edz", "@edz-file:istanbul.edz" },
                    { "ıstanbul.edz", "@edz-file:ıstanbul.edz" },
                    { "ẞtraße.edz", "@edz-file:ßtraße.edz" },
                    { "ßtraße.edz", "@edz-file:ßtraße.edz" },
                    { "ΟΣ.edz", "@edz-file:οσ.edz" },
                    { "ÉPLAN.edz", "@edz-file:éplan.edz" },
                    { "\U00010400.edz", "@edz-file:\U00010428.edz" },
                    { "\U00010428.edz", "@edz-file:\U00010428.edz" }
                };
                int vi = 0;
                foreach (var kv in filenameVectors)
                {
                    vi++;
                    string actual = FilenameIdentity.KeyV1(kv.Key);
                    Check("P-25." + vi, "filename_key_v1 vector " + vi, kv.Value, actual, actual == kv.Value);
                }
                bool storedKeysMatch = filenameVectors.All(kv =>
                    String.Equals(FilenameIdentity.StoredKeyV1(kv.Key),
                        kv.Value.Substring(FilenameIdentity.Prefix.Length), StringComparison.Ordinal));
                Check("P-27", "all shared vectors produce matching prefixless storage keys",
                    "24/24", storedKeysMatch ? "24/24" : "MISMATCH", storedKeysMatch);

                var prefixA = p.Search(new CatalogQuery { FilenamePrefix = "@edz-file:a" });
                var prefixIds = prefixA.Items.Select(x => x.CatalogRecordId).OrderBy(x => x).ToList();
                Check("P-26", "filename prefix boundary includes a/ab, excludes b",
                    "R10,R8,R9", String.Join(",", prefixIds),
                    prefixIds.SequenceEqual(new[] { "R10", "R8", "R9" }));
            }
        }

        // ================================================================ snapshot
        private static void RunManifestParserTests()
        {
            string goldenPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Fixtures", "snapshot_wire_v3_golden.json");
            byte[] goldenBytes = File.ReadAllBytes(goldenPath);
            string goldenSha = MockWorker.Sha256Hex(goldenBytes);
            Check("S-P25", "shared schema-v3 golden bytes match external SHA and Windows parser",
                "55b9c827a824c01a0fbeb4c3014def2447ce8d3ef1c8acf599c213509f2e6ce7 + ACCEPTED",
                goldenSha + " + " + ManifestParseError(goldenBytes),
                goldenSha == "55b9c827a824c01a0fbeb4c3014def2447ce8d3ef1c8acf599c213509f2e6ce7" &&
                    ManifestParseError(goldenBytes) == "ACCEPTED");

            string watermarkVectorPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Fixtures", "snapshot_watermark_v1_golden.json");
            Dictionary<string, object> watermarkVector = Json.Deserialize<Dictionary<string, object>>(
                File.ReadAllText(watermarkVectorPath, Encoding.UTF8));
            string keyHex = Convert.ToString(watermarkVector["test_key_hex"], CultureInfo.InvariantCulture);
            byte[] keyBytes = Enumerable.Range(0, keyHex.Length / 2)
                .Select(i => Convert.ToByte(keyHex.Substring(i * 2, 2), 16)).ToArray();
            string snapshotId = Convert.ToString(watermarkVector["snapshot_id"], CultureInfo.InvariantCulture);
            long watermarkSequence = Convert.ToInt64(watermarkVector["data_watermark_seq"], CultureInfo.InvariantCulture);
            string watermarkMessage = "oumijia.snapshot-watermark.v1\0" + snapshotId + "\0" +
                watermarkSequence.ToString(CultureInfo.InvariantCulture);
            byte[] watermarkMac;
            using (var hmac = new System.Security.Cryptography.HMACSHA256(keyBytes))
                watermarkMac = hmac.ComputeHash(Encoding.UTF8.GetBytes(watermarkMessage));
            string computedWatermark = "w1_" + Convert.ToBase64String(watermarkMac)
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            string expectedWatermark = Convert.ToString(watermarkVector["token"], CultureInfo.InvariantCulture);
            Check("S-P28", "shared HMAC watermark v1 known-answer vector", expectedWatermark,
                computedWatermark, computedWatermark == expectedWatermark);

            byte[] validBytes = BuildManifest(new[] { 1 }, new[] { new string('a', 64) }, new long[] { 120 }, "1.0.0.0", "3");
            string valid = Encoding.UTF8.GetString(validBytes);
            Check("S-P01", "strict canonical manifest accepted", "ACCEPTED",
                ManifestParseError(validBytes), ManifestParseError(validBytes) == "ACCEPTED");

            string duplicateTop = valid.Replace("\"schema_version\":3,", "\"schema_version\":3,\"schema_version\":3,");
            Check("S-P02", "duplicate top-level key rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(duplicateTop)), ManifestParseError(Utf8(duplicateTop)) == "MANIFEST_INVALID");

            string duplicateShard = valid.Replace("\"number\":0,", "\"number\":0,\"number\":0,");
            Check("S-P03", "duplicate shard key rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(duplicateShard)), ManifestParseError(Utf8(duplicateShard)) == "MANIFEST_INVALID");

            string escapedDuplicate = valid.Replace("\"schema_version\":3,", "\"schema_version\":3,\"\\u0073chema_version\":3,");
            Check("S-P04", "Unicode-escaped equivalent duplicate key rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(escapedDuplicate)), ManifestParseError(Utf8(escapedDuplicate)) == "MANIFEST_INVALID");

            string unknownTop = valid.Replace(",\"shards\":[", ",\"unexpected\":true,\"shards\":[");
            Check("S-P05", "unknown top-level key rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(unknownTop)), ManifestParseError(Utf8(unknownTop)) == "MANIFEST_INVALID");

            string unknownShard = valid.Replace("\"number\":0,", "\"number\":0,\"unexpected\":true,");
            Check("S-P06", "unknown shard key rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(unknownShard)), ManifestParseError(Utf8(unknownShard)) == "MANIFEST_INVALID");

            string missingRequired = valid.Replace(",\"generation\":1", "");
            Check("S-P07", "missing required property rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(missingRequired)), ManifestParseError(Utf8(missingRequired)) == "MANIFEST_INVALID");

            string wrongType = valid.Replace("\"record_count\":1", "\"record_count\":\"1\"");
            Check("S-P08", "wrong JSON field type rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(wrongType)), ManifestParseError(Utf8(wrongType)) == "MANIFEST_INVALID");

            string fractional = valid.Replace("\"record_count\":1", "\"record_count\":1.5");
            Check("S-P09", "fractional JSON number rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(fractional)), ManifestParseError(Utf8(fractional)) == "MANIFEST_INVALID");

            string exponent = valid.Replace("\"record_count\":1", "\"record_count\":1e0");
            Check("S-P10", "exponent JSON number rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(exponent)), ManifestParseError(Utf8(exponent)) == "MANIFEST_INVALID");

            string unsafeInteger = valid.Replace("\"total_bytes\":120", "\"total_bytes\":9007199254740992");
            Check("S-P20", "integer above cross-language safe range rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(unsafeInteger)), ManifestParseError(Utf8(unsafeInteger)) == "MANIFEST_INVALID");



            int timestampAt = valid.IndexOf("\"generated_at_utc\":\"", StringComparison.Ordinal);
            int timestampStart = timestampAt + "\"generated_at_utc\":\"".Length;
            int timestampEnd = valid.IndexOf('"', timestampStart);
            string invalidTimestamp = valid.Substring(0, timestampStart) + "2026-13-40T25:61:61Z" + valid.Substring(timestampEnd);
            Check("S-P11", "invalid timestamp rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(invalidTimestamp)), ManifestParseError(Utf8(invalidTimestamp)) == "MANIFEST_INVALID");

            string trailing = valid + "{}";
            Check("S-P12", "trailing JSON content rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(trailing)), ManifestParseError(Utf8(trailing)) == "MANIFEST_INVALID");

            string reordered = valid.Replace("\"schema_version\":3,\"contract_version\":\"m3-snapshot-v1\",",
                "\"contract_version\":\"m3-snapshot-v1\",\"schema_version\":3,");
            Check("S-P13", "non-canonical root property order rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(reordered)), ManifestParseError(Utf8(reordered)) == "MANIFEST_INVALID");

            string currentPayloadRef = SnapshotPayloadRef(0);
            string numericPayloadRef = valid.Replace(
                "\"payload_ref\":\"" + currentPayloadRef + "\"",
                "\"payload_ref\":\"0\"");
            Check("S-P21", "numeric-only payload_ref rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(numericPayloadRef)), ManifestParseError(Utf8(numericPayloadRef)) == "MANIFEST_INVALID");

            string wrongVersionPayloadRef = valid.Replace(
                "\"payload_ref\":\"" + currentPayloadRef + "\"",
                "\"payload_ref\":\"pr2_AAAAAAAAAAAAAAAAAAAAAA\"");
            Check("S-P24", "payload_ref with an unsupported version rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(wrongVersionPayloadRef)), ManifestParseError(Utf8(wrongVersionPayloadRef)) == "MANIFEST_INVALID");

            string currentWatermark = "w1_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
            string wrongWatermarkVersion = valid.Replace(
                "\"data_watermark\":\""+ currentWatermark + "\"",
                "\"data_watermark\":\"w2_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\"");
            Check("S-P26", "data watermark with unsupported version rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(wrongWatermarkVersion)), ManifestParseError(Utf8(wrongWatermarkVersion)) == "MANIFEST_INVALID");
            string shortWatermark = valid.Replace(
                "\"data_watermark\":\""+ currentWatermark + "\"",
                "\"data_watermark\":\"w1_short\"");
            Check("S-P27", "short data watermark token rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(shortWatermark)), ManifestParseError(Utf8(shortWatermark)) == "MANIFEST_INVALID");

            byte[] emptyManifest = BuildManifest(Array.Empty<int>(), Array.Empty<string>(), Array.Empty<long>(), "1.0.0.0", "3");
            Check("S-P22", "empty snapshot manifest rejected", "MANIFEST_INVALID",
                ManifestParseError(emptyManifest), ManifestParseError(emptyManifest) == "MANIFEST_INVALID");

            string rowTotalsBase = Encoding.UTF8.GetString(BuildManifest(new[] { 1, 1 },
                new[] { new string('a', 64), new string('b', 64) }, new long[] { 120, 120 }, "1.0.0.0", "3"));
            string unsafeRowTotals = rowTotalsBase.Replace("\"row_count\":1", "\"row_count\":9007199254740991")
                .Replace("\"record_count\":2", "\"record_count\":9007199254740991");
            Check("S-P23", "aggregate row count above JavaScript safe-integer range rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(unsafeRowTotals)), ManifestParseError(Utf8(unsafeRowTotals)) == "MANIFEST_INVALID");

            string byteTotalsBase = Encoding.UTF8.GetString(BuildManifest(new[] { 1, 1 },
                new[] { new string('a', 64), new string('b', 64) }, new long[] { 120, 120 }, "1.0.0.0", "3"));
            string unsafeByteTotals = byteTotalsBase.Replace("\"size_bytes\":120", "\"size_bytes\":9007199254740991")
                .Replace("\"total_bytes\":240", "\"total_bytes\":9007199254740991");
            Check("S-P24", "aggregate payload bytes above JavaScript safe-integer range rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(unsafeByteTotals)), ManifestParseError(Utf8(unsafeByteTotals)) == "MANIFEST_INVALID");

            string legacyWireCodec = valid.Replace("\"codec\":\"zip-deflate\"", "\"codec\":\"deflate\"");
            Check("S-P25", "raw deflate codec rejected by strict wire parser", "CODEC_UNSUPPORTED",
                ManifestParseError(Utf8(legacyWireCodec)), ManifestParseError(Utf8(legacyWireCodec)) == "CODEC_UNSUPPORTED");



            string nested = valid.Replace(",\"shards\":[", ",\"unexpected\":" + new string('[', 40) + "0" + new string(']', 40) + ",\"shards\":[");
            Check("S-P14", "excessive JSON nesting rejected", "MANIFEST_INVALID",
                ManifestParseError(Utf8(nested)), ManifestParseError(Utf8(nested)) == "MANIFEST_INVALID");

            byte[] invalidUtf8 = { 0x7b, 0xff, 0x7d };
            Check("S-P15", "invalid UTF-8 rejected", "MANIFEST_INVALID",
                ManifestParseError(invalidUtf8), ManifestParseError(invalidUtf8) == "MANIFEST_INVALID");

            Check("S-P16", "trusted exact-byte digest verified before JSON parse", "MANIFEST_HASH_MISMATCH",
                ManifestParseError(Utf8("{not-json"), new string('0', 64)),
                ManifestParseError(Utf8("{not-json"), new string('0', 64)) == "MANIFEST_HASH_MISMATCH");

            byte[] overSize = new byte[SnapshotManifest.MaxManifestBytes + 1];
            Check("S-P17", "manifest over 2 MiB rejected", "MANIFEST_TOO_LARGE",
                ManifestParseError(overSize), ManifestParseError(overSize) == "MANIFEST_TOO_LARGE");

            byte[] unsupportedSchema = BuildManifest(new[] { 1 }, new[] { new string('a', 64) }, new long[] { 120 }, "1.0.0.0", "4");
            Check("S-P18", "unsupported snapshot schema rejected by parser", "SCHEMA_UNSUPPORTED",
                ManifestParseError(unsupportedSchema), ManifestParseError(unsupportedSchema) == "SCHEMA_UNSUPPORTED");

            int[] manyRows = Enumerable.Repeat(1, SnapshotManifest.MaxShardCount + 1).ToArray();
            string[] manyHashes = Enumerable.Repeat(new string('b', 64), manyRows.Length).ToArray();
            long[] manySizes = Enumerable.Repeat(120L, manyRows.Length).ToArray();
            byte[] tooManyShards = BuildManifest(manyRows, manyHashes, manySizes, "1.0.0.0", "3");
            Check("S-P19", "more than 2,048 shard descriptors rejected", "MANIFEST_INVALID",
                ManifestParseError(tooManyShards), ManifestParseError(tooManyShards) == "MANIFEST_INVALID");
        }

        private static void RunSnapshotTests(MockWorker mock)
        {
            RunManifestParserTests();
            int[] shardRows = { 3, 2 };
            var shards = new List<byte[]>();
            var hashes = new List<string>();
            var sizes = new List<long>();
            int start = 0;
            for (int i = 0; i < shardRows.Length; i++)
            {
                long rows; string sha; long size;
                shards.Add(MakeShardDb(i, start, shardRows[i], out rows, out sha, out size));
                hashes.Add(sha); sizes.Add(size);
                start += shardRows[i];
                mock.SnapshotShards[SnapshotPayloadRef(i)] = shards[i];
            }
            byte[] manifest = BuildManifest(shardRows, hashes.ToArray(), sizes.ToArray(), "1.0.0.0", "3");
            mock.SnapshotManifestBytes = manifest;

            // S-01 happy path + atomic swap.
            string active = NewActiveDb("active-happy.db");
            SnapshotApplyResult happy = ApplySnapshot(mock, manifest, "1.0.0.0", active);
            long activeRows = 0;
            bool shard2Found = false;
            using (var provider = new SqliteCatalogProvider(active))
            {
                activeRows = provider.Count();
                shard2Found = provider.Search(new CatalogQuery { ExactPartKey = "SHARD1-PART-4" }).Items.Count == 1;
            }
            Check("S-01", "full snapshot bootstrap + atomic swap",
                "applied, 5 rows, shard2 searchable, backup present",
                "applied=" + happy.Applied + " code=" + happy.ErrorCode + " msg=" + happy.Message + " rows=" + activeRows + " shard2=" + shard2Found + " backup=" + File.Exists(happy.BackupPath),
                happy.Applied && activeRows == 5 && shard2Found && File.Exists(happy.BackupPath));

            // S-02 manifest hash mismatch.
            string active2 = NewActiveDb("active-manifest.db");
            var descriptorBadHash = Descriptor(manifest);
            descriptorBadHash.ManifestSha256 = new string('0', 64);
            SnapshotApplyResult badHash = new SnapshotBootstrapper().Apply(descriptorBadHash, new MockSnapshotTransport(mock), Options(active2, "1.0.0.0"), CancellationToken.None);
            Check("S-02", "manifest SHA-256 mismatch fails closed",
                "MANIFEST_HASH_MISMATCH + active unchanged", badHash.ErrorCode + " rows=" + CountActive(active2),
                badHash.ErrorCode == "MANIFEST_HASH_MISMATCH" && CountActive(active2) == 1);

            // S-03 shard hash mismatch.
            string active3 = NewActiveDb("active-shard.db");
            mock.SnapshotShards[SnapshotPayloadRef(1)] = new byte[] { 1, 2, 3 };
            SnapshotApplyResult badShard = ApplySnapshot(mock, manifest, "1.0.0.0", active3);
            mock.SnapshotShards[SnapshotPayloadRef(1)] = shards[1];
            Check("S-03", "shard SHA-256/size mismatch fails closed",
                "SHARD_HASH_MISMATCH + active unchanged", badShard.ErrorCode + " rows=" + CountActive(active3),
                badShard.ErrorCode == "SHARD_HASH_MISMATCH" && CountActive(active3) == 1);

            // S-04 shard is not a valid SQLite DB (hash is correct for the payload).
            string active4 = NewActiveDb("active-integrity.db");
            byte[] notSqlite = Zip("shard-00001.sqlite", Encoding.UTF8.GetBytes("this is not a sqlite database at all"));
            mock.SnapshotShards[SnapshotPayloadRef(1)] = notSqlite;
            byte[] manifestCorrupt = BuildManifest(shardRows, new[] { hashes[0], MockWorker.Sha256Hex(notSqlite) },
                new[] { sizes[0], notSqlite.Length }, "1.0.0.0", "3");
            SnapshotApplyResult badIntegrity = ApplySnapshot(mock, manifestCorrupt, "1.0.0.0", active4);
            mock.SnapshotShards[SnapshotPayloadRef(1)] = shards[1];
            Check("S-04", "invalid SQLite shard fails integrity check",
                "SHARD_INTEGRITY_FAILED + active unchanged", badIntegrity.ErrorCode + " rows=" + CountActive(active4),
                badIntegrity.ErrorCode == "SHARD_INTEGRITY_FAILED" && CountActive(active4) == 1);

            // S-05 shard row count mismatch.
            string active5 = NewActiveDb("active-rowcount.db");
            byte[] manifestRows = BuildManifest(new[] { 3, 99 }, hashes.ToArray(), sizes.ToArray(), "1.0.0.0", "3");
            SnapshotApplyResult badRows = ApplySnapshot(mock, manifestRows, "1.0.0.0", active5);
            Check("S-05", "shard row count mismatch fails closed",
                "SHARD_ROW_COUNT_MISMATCH + active unchanged", badRows.ErrorCode + " rows=" + CountActive(active5),
                badRows.ErrorCode == "SHARD_ROW_COUNT_MISMATCH" && CountActive(active5) == 1);

            // S-06 total count mismatch.
            string active6 = NewActiveDb("active-total.db");
            byte[] manifestTotal = BuildManifest(shardRows, hashes.ToArray(), sizes.ToArray(), "1.0.0.0", "3", totalOverride: 50);
            string totalError = ManifestParseError(manifestTotal);
            Check("S-06", "manifest record_count must equal shard row_count sum",
                "ROW_COUNT_MISMATCH", totalError, totalError == "ROW_COUNT_MISMATCH");

            // S-07 client version gate (current Tool is UNASSIGNED).
            string active7 = NewActiveDb("active-client.db");
            byte[] manifestMin = BuildManifest(shardRows, hashes.ToArray(), sizes.ToArray(), "2.0.0.0", "3");
            SnapshotApplyResult oldClient = ApplySnapshot(mock, manifestMin, "1.0.0.0");
            SnapshotApplyResult noClient = ApplySnapshot(mock, manifestMin, null);
            Check("S-07", "minimum client version fails closed",
                "CLIENT_VERSION_UNSUPPORTED for old and unassigned",
                oldClient.ErrorCode + "/" + noClient.ErrorCode,
                oldClient.ErrorCode == "CLIENT_VERSION_UNSUPPORTED" && noClient.ErrorCode == "CLIENT_VERSION_UNSUPPORTED");

            // S-08 schema unsupported.
            string active8 = NewActiveDb("active-schema.db");
            byte[] manifestSchema = BuildManifest(shardRows, hashes.ToArray(), sizes.ToArray(), "1.0.0.0", "99");
            string badSchema = ManifestParseError(manifestSchema);
            Check("S-08", "unsupported snapshot schema rejected by strict parser",
                "SCHEMA_UNSUPPORTED", badSchema, badSchema == "SCHEMA_UNSUPPORTED");

            // S-09 zstd codec not verified.
            string active9 = NewActiveDb("active-zstd.db");
            byte[] manifestZstd = BuildManifest(shardRows, hashes.ToArray(), sizes.ToArray(), "1.0.0.0", "3", codec: "zstd");
            string zstd = ManifestParseError(manifestZstd);
            Check("S-09", "zstd is rejected by the first-integration wire manifest",
                "CODEC_UNSUPPORTED", zstd, zstd == "CODEC_UNSUPPORTED");

            // S-10 interrupted shard download leaves active usable and cleans staging.
            string active10 = NewActiveDb("active-interrupted.db");
            var failingTransport = new FailingTransport(mock, failAfterCalls: 1);
            SnapshotApplyResult interrupted = new SnapshotBootstrapper().Apply(Descriptor(manifest), failingTransport, Options(active10, "1.0.0.0"), CancellationToken.None);
            Check("S-10", "interrupted bootstrap leaves active catalogue usable",
                "not applied + active rows 1", interrupted.Applied + " rows=" + CountActive(active10),
                !interrupted.Applied && CountActive(active10) == 1);

            // S-11 swap blocked by an open .NET connection.
            string active11 = NewActiveDb("active-swap.db");
            using (var held = new SqliteConnection("Data Source=" + active11 + ";Pooling=True"))
            {
                held.Open();
                SnapshotApplyResult swapFail = ApplySnapshot(mock, manifest, "1.0.0.0", active11);
                Check("S-11", "atomic swap fails safely while the active DB is open",
                    "SWAP_FAILED + old active readable", swapFail.ErrorCode + " rows=" + CountWithoutClose(held),
                    swapFail.ErrorCode == "SWAP_FAILED" && CountWithoutClose(held) == 1);
            }

            // S-12 cursor compatibility.
            string active12 = NewActiveDb("active-cursor.db");
            var store = new SyncCursorStore(active12);
            store.Save(new SyncCursor
            {
                StreamId = "catalog", CursorValue = "cur_opaque_xyz", BaseSnapshotId = "snap-1",
                FromWatermark = "wm-1", ToWatermark = "wm-2", ContractVersion = "draft-m3", SchemaVersion = "3",
                ExpiresAtUtc = DateTime.UtcNow.AddHours(1)
            });
            SyncCursor loaded = store.Load("catalog");
            Check("S-12a", "opaque cursor round-trip", "cur_opaque_xyz", loaded.CursorValue, loaded.CursorValue == "cur_opaque_xyz");
            Check("S-12b", "cursor compatibility OK", "Ok", store.Validate(loaded, "draft-m3", "3", "snap-1", DateTime.UtcNow), store.Validate(loaded, "draft-m3", "3", "snap-1", DateTime.UtcNow) == CursorValidationStatus.Ok);
            Check("S-12c", "cursor expired", "Expired", store.Validate(loaded, "draft-m3", "3", "snap-1", DateTime.UtcNow.AddHours(2)), store.Validate(loaded, "draft-m3", "3", "snap-1", DateTime.UtcNow.AddHours(2)) == CursorValidationStatus.Expired);
            Check("S-12d", "cursor schema mismatch", "SchemaMismatch", store.Validate(loaded, "draft-m3", "4", "snap-1", DateTime.UtcNow), store.Validate(loaded, "draft-m3", "4", "snap-1", DateTime.UtcNow) == CursorValidationStatus.SchemaMismatch);
            Check("S-12e", "cursor snapshot mismatch", "SnapshotMismatch", store.Validate(loaded, "draft-m3", "3", "snap-2", DateTime.UtcNow), store.Validate(loaded, "draft-m3", "3", "snap-2", DateTime.UtcNow) == CursorValidationStatus.SnapshotMismatch);

            // S-13..S-16 delta.
            string active13 = NewActiveDb("active-delta.db");
            var disabled = new DeltaApplier(active13, false).Apply(new DeltaBatch { Events = new List<DeltaEvent>() }, new SyncCursor());
            Check("S-13", "delta disabled by default", "Disabled", disabled.Status, disabled.Status == DeltaApplyStatus.Disabled);
            var cursor = new SyncCursor { StreamId = "catalog", BaseSnapshotId = "snap-1", FromWatermark = "wm-1", ToWatermark = "wm-2", CursorValue = "cur-2" };
            var mismatch = new DeltaApplier(active13, true).Apply(new DeltaBatch { BaseSnapshotId = "snap-OTHER", FromWatermark = "wm-2", Events = new List<DeltaEvent>() }, cursor);
            Check("S-14", "delta base mismatch rejected", "BaseMismatch", mismatch.Status, mismatch.Status == DeltaApplyStatus.BaseMismatch);
            var batch = new DeltaBatch
            {
                BatchId = "batch-1", BaseSnapshotId = "snap-1", FromWatermark = "wm-2", ToWatermark = "wm-3", NextCursor = "cur-3",
                Events = new List<DeltaEvent>
                {
                    new DeltaEvent { EventId = "ev-1", EntityType = "record", EntityId = "OLD", EntityRevision = 1, Operation = "UPSERT", Fields = new Dictionary<string,string> { ["description"] = "delta description" } },
                    new DeltaEvent { EventId = "ev-2", EntityType = "record", EntityId = "OLD", EntityRevision = 2, Operation = "TOMBSTONE", ReasonCode = "OWNER_WITHDRAWN" }
                }
            };
            var applied = new DeltaApplier(active13, true).Apply(batch, cursor);
            var replay = new DeltaApplier(active13, true).Apply(batch, cursor);
            string desc;
            bool withdrawn;
            using (var c = Open(active13))
            {
                using (var cmd = c.CreateCommand()) { cmd.CommandText = "SELECT description,is_withdrawn FROM catalog_records WHERE record_id='OLD'"; using (var r = cmd.ExecuteReader()) { r.Read(); desc = r.GetString(0); withdrawn = r.GetInt64(1) == 1; } }
            }
            Check("S-15", "delta apply + replay idempotent",
                "Applied then Replay; description updated; withdrawn",
                applied.Status + "/" + replay.Status + " desc=" + desc + " withdrawn=" + withdrawn,
                applied.Status == DeltaApplyStatus.Applied && replay.Status == DeltaApplyStatus.Replay && desc == "delta description" && withdrawn);
            var stale = new DeltaBatch
            {
                BatchId = "batch-2", BaseSnapshotId = "snap-1", FromWatermark = "wm-3", ToWatermark = "wm-4", NextCursor = "cur-4",
                Events = new List<DeltaEvent> { new DeltaEvent { EventId = "ev-3", EntityType = "record", EntityId = "OLD", EntityRevision = 1, Operation = "UPSERT", Fields = new Dictionary<string,string> { ["description"] = "stale" } } }
            };
            var staleResult = new DeltaApplier(active13, true).Apply(stale, new SyncCursor { StreamId = "catalog", BaseSnapshotId = "snap-1", FromWatermark = "wm-2", ToWatermark = "wm-3" });
            Check("S-16", "stale entity revision skipped", "skipped=1", staleResult.Skipped, staleResult.Skipped == 1);

            // S-17 shard boundary overlap (disjoint record_id ranges are required).
            string active17 = NewActiveDb("active-boundary.db");
            long r0, r1; string h0, h1; long z0, z1;
            mock.SnapshotShards[SnapshotPayloadRef(0)] = MakeShardDbFromIds(0, new[] { "A-1", "A-3" }, out r0, out h0, out z0);
            mock.SnapshotShards[SnapshotPayloadRef(1)] = MakeShardDbFromIds(1, new[] { "A-2", "A-4" }, out r1, out h1, out z1);
            byte[] manifest17 = BuildManifest(new[] { (int)r0, (int)r1 }, new[] { h0, h1 }, new[] { z0, z1 }, "1.0.0.0", "3");
            SnapshotApplyResult overlap = ApplySnapshot(mock, manifest17, "1.0.0.0", active17);
            Check("S-17", "overlapping shard record_id ranges rejected",
                "SHARD_BOUNDARY_OVERLAP + active unchanged",
                overlap.ErrorCode + " rows=" + CountActive(active17),
                overlap.ErrorCode == "SHARD_BOUNDARY_OVERLAP" && CountActive(active17) == 1);

            // S-18 legacy raw-deflate extraction remains an internal codec test only; it is not a valid wire codec.
            string rawPath18 = Path.Combine(_work, "legacy-raw-deflate.payload");
            string extractedPath18 = Path.Combine(_work, "legacy-raw-deflate.sqlite");
            long r18; string h18; long z18;
            byte[] zip18 = MakeShardDb(0, 0, 3, out r18, out h18, out z18);
            byte[] raw18 = UnzipSingle(zip18);
            byte[] def18 = Deflate(raw18);
            File.WriteAllBytes(rawPath18, def18);
            new DeflateShardCodec().Extract(rawPath18, extractedPath18);
            long legacyRows18;
            using (var c18 = new SqliteConnection(new SqliteConnectionStringBuilder
                { DataSource = extractedPath18, Mode = SqliteOpenMode.ReadOnly }.ToString()))
            {
                c18.Open();
                using (var cmd18 = c18.CreateCommand())
                {
                    cmd18.CommandText = "SELECT count(*) FROM catalog_records";
                    legacyRows18 = Convert.ToInt64(cmd18.ExecuteScalar(), CultureInfo.InvariantCulture);
                }
            }
            Check("S-18", "legacy raw-deflate helper remains available internally but is not a wire codec",
                "3 rows extracted", legacyRows18, legacyRows18 == 3);

            // S-20 ZIP entry must match the shard number from the manifest.
            string active20 = NewActiveDb("active-zip-entry-name.db");
            long rows20; string sha20; long size20;
            byte[] validZip20 = MakeShardDb(0, 0, 3, out rows20, out sha20, out size20);
            byte[] wrongEntry20 = Zip("shard-00001.sqlite", UnzipSingle(validZip20));
            mock.SnapshotShards[SnapshotPayloadRef(0)] = wrongEntry20;
            byte[] manifest20 = BuildManifest(new[] { (int)rows20 }, new[] { MockWorker.Sha256Hex(wrongEntry20) },
                new[] { (long)wrongEntry20.Length }, "1.0.0.0", "3");
            SnapshotApplyResult wrongZipName = ApplySnapshot(mock, manifest20, "1.0.0.0", active20);
            mock.SnapshotShards[SnapshotPayloadRef(0)] = validZip20;
            Check("S-20", "ZIP entry name must match manifest shard number",
                "ZIP_ENTRY_NAME_MISMATCH + active unchanged",
                wrongZipName.ErrorCode + " rows=" + CountActive(active20),
                wrongZipName.ErrorCode == "ZIP_ENTRY_NAME_MISMATCH" && CountActive(active20) == 1);


        }

        private static byte[] UnzipSingle(byte[] zip)
        {
            using (var ms = new MemoryStream(zip))
            using (var archive = new ZipArchive(ms, ZipArchiveMode.Read, true))
            using (var entry = archive.Entries[0].Open())
            using (var output = new MemoryStream())
            {
                entry.CopyTo(output);
                return output.ToArray();
            }
        }

        // ================================================================ local end-to-end workflow
        // Exercises the isolated library against one loopback-only mock service:
        // snapshot bootstrap -> local search -> License Key activation -> version-scoped
        // authorization -> verified EDZ download. This is not a Tool runtime test.
        private static void RunEndToEndWorkflow(MockWorker mock)
        {
            string active = Path.Combine(_work, "e2e-active-catalog.db");
            SqliteCatalogProvider.CreateDatabase(active, new CatalogProviderOptions(), true);

            long shardRows; string shardSha; long shardSize;
            byte[] shard = MakeShardDb(0, 0, 1, out shardRows, out shardSha, out shardSize);
            mock.SnapshotManifestBytes = BuildManifest(
                new[] { (int)shardRows },
                new[] { shardSha },
                new[] { shardSize },
                "1.0.0.0",
                "3");
            mock.SnapshotShards[SnapshotPayloadRef(0)] = shard;

            SnapshotApplyResult sync;
            using (var snapshotTransport = new HttpSnapshotTransport(new HttpSnapshotTransportOptions
            {
                BaseUrl = mock.BaseUrl,
                ApiAllowedHosts = new[] { "127.0.0.1" },
                StorageAllowedHosts = new[] { "127.0.0.1" },
                SessionToken = mock.SessionToken,
                ClientVersion = "1.0.0.0",
                AllowLoopbackHttp = true
            }))
            {
                sync = new SnapshotBootstrapper().ApplyLatest(
                    snapshotTransport,
                    Options(active, "1.0.0.0"),
                    CancellationToken.None);
            }

            CatalogRecord selected = null;
            long localRows = 0;
            if (sync.Applied)
            {
                using (var provider = new SqliteCatalogProvider(active))
                {
                    localRows = provider.Count();
                    CatalogQueryResult search = provider.Search(new CatalogQuery
                    {
                        ExactPartKey = "SHARD0-PART-1"
                    });
                    if (search.Items.Count == 1) selected = search.Items[0];
                }
            }

            Check("E2E-01", "authenticated HTTP manifest/shard bootstrap -> local search",
                "applied + one row + exact part key returns version V1",
                "applied=" + sync.Applied + " error=" + sync.ErrorCode + " rows=" + localRows +
                    " version=" + (selected == null ? "<none>" : selected.VersionId) +
                    " snapshotApi=" + mock.SnapshotApiRequests + " snapshotR2=" + mock.SnapshotR2Requests,
                sync.Applied && localRows == 1 && selected != null &&
                    selected.VersionId == "V1" && selected.DownloadCapable &&
                    selected.RelationType == CatalogRelationType.Primary &&
                    mock.SnapshotApiRequests == 2 && mock.SnapshotR2Requests == 1 &&
                    mock.SnapshotAuthHeaders.All(x => x == "Bearer " + mock.SessionToken) &&
                    mock.SnapshotClientVersionHeaders.All(x => x == "1.0.0.0") &&
                    mock.SnapshotStorageAuthHeaders.All(String.IsNullOrEmpty) &&
                    mock.SnapshotStorageProbeHeaders.All(x => x == "snapshot-probe-v1"));

            if (selected == null)
            {
                Check("E2E-02", "License Key activation and verified download use the searched record",
                    "not attempted because snapshot/search gate failed", "BLOCKED",
                    false);
                return;
            }

            // The download authorization must use the opaque version_id returned by
            // the installed catalogue row, not a filename, hash or Telegram locator.
            mock.VersionId = selected.VersionId;
            mock.EdzBytes = Encoding.UTF8.GetBytes("synthetic-edz-payload-for-local-end-to-end-test");
            string downloadFolder = Path.Combine(_work, "e2e-downloads");
            Directory.CreateDirectory(downloadFolder);
            R2DownloadResult downloaded = null;
            Exception downloadError = null;

            using (var worker = new WorkerClient(new WorkerClientOptions
            {
                BaseUrl = mock.BaseUrl,
                AllowedHosts = new[] { "127.0.0.1" }
            }))
            {
                SessionActivation session = worker.Activate(
                    mock.LicenseKey,
                    "e2e-device-installation",
                    "1.0.0.0");
                DownloadAuthorization authorization = worker.AuthorizeDownload(
                    session.SessionToken,
                    selected.VersionId,
                    "e2e-idempotency-0001");

                try
                {
                    downloaded = new R2Downloader(new R2DownloadOptions
                    {
                        AllowedHosts = new[] { "127.0.0.1" }
                    }).DownloadAsync(
                        authorization,
                        downloadFolder,
                        selected.FileName,
                        null,
                        () => worker.GetDownloadAuthorization(session.SessionToken, authorization),
                        CancellationToken.None).GetAwaiter().GetResult();
                }
                catch (Exception ex)
                {
                    downloadError = ex;
                }
            }

            bool fileVerified = downloaded != null &&
                File.Exists(downloaded.FinalPath) &&
                downloaded.Sha256 == mock.EdzSha &&
                downloaded.SizeBytes == mock.EdzBytes.Length;
            bool requestedVersion = mock.LastAuthorizationBody != null &&
                mock.LastAuthorizationBody.Contains("\"" + selected.VersionId + "\"");

            Check("E2E-02", "License Key activation -> version authorization -> verified EDZ download",
                "same catalogue version_id + correct size/SHA + final file",
                "version=" + selected.VersionId + " requested=" + requestedVersion +
                    " verified=" + fileVerified + " error=" + ErrorCode(downloadError),
                requestedVersion && fileVerified && downloadError == null);

            // E2E-03: trusted manifest digest is checked before any shard download.
            string badDigestDb = Path.Combine(_work, "e2e-bad-digest.db");
            SqliteCatalogProvider.CreateDatabase(badDigestDb, new CatalogProviderOptions(), true);
            mock.SnapshotManifestShaOverride = new string('0', 64);
            int badDigestR2Before = mock.SnapshotR2Requests;
            SnapshotApplyResult badDigestResult;
            using (var transport = new HttpSnapshotTransport(new HttpSnapshotTransportOptions
            {
                BaseUrl = mock.BaseUrl, ApiAllowedHosts = new[] { "127.0.0.1" },
                StorageAllowedHosts = new[] { "127.0.0.1" }, SessionToken = mock.SessionToken,
                ClientVersion = "1.0.0.0", AllowLoopbackHttp = true
            }))
                badDigestResult = new SnapshotBootstrapper().ApplyLatest(
                    transport, Options(badDigestDb, "1.0.0.0"), CancellationToken.None);
            mock.SnapshotManifestShaOverride = null;
            Check("E2E-03", "manifest digest mismatch stops before shard transfer",
                "MANIFEST_HASH_MISMATCH and no shard R2 request",
                badDigestResult.ErrorCode + " R2delta=" + (mock.SnapshotR2Requests - badDigestR2Before),
                badDigestResult.ErrorCode == "MANIFEST_HASH_MISMATCH" &&
                    mock.SnapshotR2Requests == badDigestR2Before && CountActive(badDigestDb) == 0);

            // E2E-04: an invalid session cannot fetch a customer snapshot.
            string unauthorizedDb = Path.Combine(_work, "e2e-unauthorized.db");
            SqliteCatalogProvider.CreateDatabase(unauthorizedDb, new CatalogProviderOptions(), true);
            SnapshotApplyResult unauthorizedResult;
            using (var transport = new HttpSnapshotTransport(new HttpSnapshotTransportOptions
            {
                BaseUrl = mock.BaseUrl, ApiAllowedHosts = new[] { "127.0.0.1" },
                StorageAllowedHosts = new[] { "127.0.0.1" }, SessionToken = "sess-invalid",
                ClientVersion = "1.0.0.0", AllowLoopbackHttp = true
            }))
                unauthorizedResult = new SnapshotBootstrapper().ApplyLatest(
                    transport, Options(unauthorizedDb, "1.0.0.0"), CancellationToken.None);
            Check("E2E-04", "snapshot manifest requires a valid session token",
                "UNAUTHORIZED and empty local catalog",
                unauthorizedResult.ErrorCode + " rows=" + CountActive(unauthorizedDb),
                unauthorizedResult.ErrorCode == "UNAUTHORIZED" && CountActive(unauthorizedDb) == 0);

            // E2E-05: a storage URL outside the allow-list is rejected before network access.
            string badHostDb = Path.Combine(_work, "e2e-bad-host.db");
            SqliteCatalogProvider.CreateDatabase(badHostDb, new CatalogProviderOptions(), true);
            mock.SnapshotStorageUrlOverride = "https://evil.example/snapshot-shard";
            int badHostR2Before = mock.SnapshotR2Requests;
            SnapshotApplyResult badHostResult;
            using (var transport = new HttpSnapshotTransport(new HttpSnapshotTransportOptions
            {
                BaseUrl = mock.BaseUrl, ApiAllowedHosts = new[] { "127.0.0.1" },
                StorageAllowedHosts = new[] { "127.0.0.1" }, SessionToken = mock.SessionToken,
                ClientVersion = "1.0.0.0", AllowLoopbackHttp = true
            }))
                badHostResult = new SnapshotBootstrapper().ApplyLatest(
                    transport, Options(badHostDb, "1.0.0.0"), CancellationToken.None);
            mock.SnapshotStorageUrlOverride = null;
            Check("E2E-05", "snapshot shard storage host is allow-listed",
                "HOST_NOT_ALLOWED and no storage request",
                badHostResult.ErrorCode + " R2delta=" + (mock.SnapshotR2Requests - badHostR2Before),
                badHostResult.ErrorCode == "HOST_NOT_ALLOWED" &&
                    mock.SnapshotR2Requests == badHostR2Before && CountActive(badHostDb) == 0);

            // E2E-06: the signed storage URL may receive required object headers,
            // but never the customer session bearer token (checked in E2E-01).
            // E2E-07: HTTP redirects from storage are rejected; no second request follows.
            string redirectDb = Path.Combine(_work, "e2e-storage-redirect.db");
            SqliteCatalogProvider.CreateDatabase(redirectDb, new CatalogProviderOptions(), true);
            mock.SnapshotStorageRedirectTarget = mock.BaseUrl + "/snapshot-r2-redirected/must-not-follow";
            int redirectedBefore = mock.SnapshotRedirectFollowedRequests;
            SnapshotApplyResult redirectResult;
            using (var transport = new HttpSnapshotTransport(new HttpSnapshotTransportOptions
            {
                BaseUrl = mock.BaseUrl, ApiAllowedHosts = new[] { "127.0.0.1" },
                StorageAllowedHosts = new[] { "127.0.0.1" }, SessionToken = mock.SessionToken,
                ClientVersion = "1.0.0.0", AllowLoopbackHttp = true
            }))
                redirectResult = new SnapshotBootstrapper().ApplyLatest(
                    transport, Options(redirectDb, "1.0.0.0"), CancellationToken.None);
            mock.SnapshotStorageRedirectTarget = null;
            Check("E2E-06", "snapshot storage redirects are blocked",
                "SNAPSHOT_SHARD_HTTP_ERROR and redirect target is never requested",
                redirectResult.ErrorCode + " redirectFollowed=" +
                    (mock.SnapshotRedirectFollowedRequests - redirectedBefore),
                redirectResult.ErrorCode == "SNAPSHOT_SHARD_HTTP_ERROR" &&
                    mock.SnapshotRedirectFollowedRequests == redirectedBefore &&
                    CountActive(redirectDb) == 0);
        }

        // ================================================================ download
        private static void RunDownloadTests(MockWorker mock)
        {
            string storeDir = Path.Combine(_work, "dpapi");
            var store = new DpapiSessionStore(storeDir);
            using (var worker = new WorkerClient(new WorkerClientOptions { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" } }))
            {
                SessionActivation session = worker.Activate(mock.LicenseKey, "device-test-1", "1.0.0.0");
                Check("D-01", "activation with one License Key returns session token",
                    "token == mock session", session.SessionToken == mock.SessionToken, session.SessionToken == mock.SessionToken);
                Check("D-02", "activation body has license_key/device_id/client_version",
                    "all three fields", mock.LastActivationBody,
                    mock.LastActivationBody.Contains("\"license_key\"") && mock.LastActivationBody.Contains("\"device_id\"") && mock.LastActivationBody.Contains("\"client_version\""));

                store.Save("session", session.SessionToken);
                bool stored = store.TryLoad("session") == session.SessionToken;
                byte[] raw = File.ReadAllBytes(Path.Combine(storeDir, "session.dpapi"));
                string rawText = Encoding.UTF8.GetString(raw);
                Check("D-03", "session token stored with DPAPI; license key never stored",
                    "roundtrip true, plaintext absent",
                    "roundtrip=" + stored + " tokenPlain=" + rawText.Contains(mock.SessionToken) + " keyPlain=" + rawText.Contains(mock.LicenseKey),
                    stored && !rawText.Contains(mock.SessionToken) && !rawText.Contains(mock.LicenseKey));

                DownloadAuthorization auth = worker.AuthorizeDownload(session.SessionToken, mock.VersionId, "idem-test-1");
                Check("D-04", "download request uses opaque version_id only",
                    "version_id present, no sha/telegram", mock.LastAuthorizationBody,
                    mock.LastAuthorizationBody.Contains(mock.VersionId) && !mock.LastAuthorizationBody.Contains("sha256") &&
                    !mock.LastAuthorizationBody.Contains("telegram") && !mock.LastAuthorizationBody.Contains("idempotency_key") &&
                    mock.LastIdempotencyKey == "idem-test-1");
                Check("D-05", "authorization DTO carries separate reservation/URL expiries, size/sha and short URL",
                    "fields present", "sha=" + (auth.ExpectedSha256 == mock.EdzSha) + " size=" + (auth.ExpectedSizeBytes == mock.EdzBytes.Length) +
                    " reservationExpiry=" + (auth.ReservationExpiresAtUtc > DateTime.UtcNow) +
                    " urlExpiry=" + (auth.DownloadUrlExpiresAtUtc > DateTime.UtcNow && auth.DownloadUrlExpiresAtUtc < auth.ReservationExpiresAtUtc) +
                    " url=" + (auth.DownloadUrl != null),
                    auth.ExpectedSha256 == mock.EdzSha && auth.ExpectedSizeBytes == mock.EdzBytes.Length && auth.DownloadUrl != null &&
                    auth.DownloadId == mock.DownloadId && auth.ReservationExpiresAtUtc > DateTime.UtcNow &&
                    auth.DownloadUrlExpiresAtUtc > DateTime.UtcNow && auth.DownloadUrlExpiresAtUtc < auth.ReservationExpiresAtUtc);
            }

            var allowed = new[] { "127.0.0.1" };
            var downloader = new R2Downloader(new R2DownloadOptions { AllowedHosts = allowed });
            string folder = Path.Combine(_work, "downloads");
            Directory.CreateDirectory(folder);

            // D-06 happy path.
            mock.DownloadScript.Clear();
            DownloadAuthorization ok = Auth(mock);
            R2DownloadResult happy = downloader.DownloadAsync(ok, folder, "part.edz", null, () => Auth(mock), CancellationToken.None).GetAwaiter().GetResult();
            Check("D-06", "direct download .part verify + atomic rename",
                "final exists, hash matches, no .part", happy.Sha256 == mock.EdzSha && File.Exists(happy.FinalPath) && !File.Exists(happy.FinalPath + ".part"),
                happy.Sha256 == mock.EdzSha && File.Exists(happy.FinalPath) && !File.Exists(Path.Combine(folder, "part.edz.part")));

            // D-07 hash mismatch.
            mock.DownloadScript.Clear(); mock.DownloadScript.Enqueue("corrupt");
            Exception hashError = null;
            try { downloader.DownloadAsync(Auth(mock), folder, "bad.edz", null, () => Auth(mock), CancellationToken.None).GetAwaiter().GetResult(); }
            catch (Exception ex) { hashError = ex; }
            Check("D-07", "SHA-256 mismatch rejected, no final file",
                "DOWNLOAD_HASH_MISMATCH + no final", ErrorCode(hashError) + " part=" + File.Exists(Path.Combine(folder, "bad.edz.part")),
                ErrorCode(hashError) == "DOWNLOAD_HASH_MISMATCH" && !File.Exists(Path.Combine(folder, "bad.edz")));

            // D-08 size mismatch.
            mock.DownloadScript.Clear(); mock.DownloadScript.Enqueue("wrongsize");
            Exception sizeError = null;
            try { downloader.DownloadAsync(Auth(mock), folder, "size.edz", null, () => Auth(mock), CancellationToken.None).GetAwaiter().GetResult(); }
            catch (Exception ex) { sizeError = ex; }
            Check("D-08", "size mismatch rejected", "DOWNLOAD_SIZE_MISMATCH", ErrorCode(sizeError), ErrorCode(sizeError) == "DOWNLOAD_SIZE_MISMATCH");

            // D-09 local URL expiry is distinct from reservation expiry.
            mock.DownloadScript.Clear();
            DownloadAuthorization expired = Auth(mock);
            DownloadAuthorization first = expired;
            expired.DownloadUrlExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
            int refreshes = 0;
            Func<DownloadAuthorization> refresh = () =>
            {
                refreshes++;
                using (var worker = new WorkerClient(new WorkerClientOptions { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" } }))
                    return worker.GetDownloadAuthorization(mock.SessionToken, first);
            };
            R2DownloadResult retried = downloader.DownloadAsync(expired, folder, "retry.edz", null, refresh, CancellationToken.None).GetAwaiter().GetResult();
            Check("D-09", "expired URL refreshed only while same reservation remains live",
                "attempts=2, same authorization/idempotency key", "attempts=" + retried.Attempts + " refreshes=" + refreshes,
                retried.Attempts == 2 && refreshes == 1 && retried.Sha256 == mock.EdzSha &&
                mock.LastIdempotencyKey == first.IdempotencyKey);

            // D-16 generic R2 HTTP statuses must never trigger URL refresh.
            foreach (var failure in new[] { Tuple.Create("forbidden", 403), Tuple.Create("notfound", 404), Tuple.Create("gone", 410) })
            {
                mock.DownloadScript.Clear();
                mock.DownloadScript.Enqueue(failure.Item1);
                DownloadAuthorization current = Auth(mock);
                int beforeR2 = mock.R2Requests;
                int invalidRefreshes = 0;
                Exception downloadError = null;
                try
                {
                    downloader.DownloadAsync(current, folder, "http-" + failure.Item2 + ".edz", null, () =>
                    {
                        invalidRefreshes++;
                        return Auth(mock);
                    }, CancellationToken.None).GetAwaiter().GetResult();
                }
                catch (Exception ex) { downloadError = ex; }
                Check("D-16-" + failure.Item2, "generic HTTP " + failure.Item2 + " does not renew URL",
                    "DOWNLOAD_FAILED, refreshes=0", ErrorCode(downloadError) + ", refreshes=" + invalidRefreshes,
                    ErrorCode(downloadError) == "DOWNLOAD_FAILED" && invalidRefreshes == 0 && mock.R2Requests == beforeR2 + 1);
            }

            // D-17 reservation expiry is terminal and cannot trigger URL renewal.
            DownloadAuthorization terminal = Auth(mock);
            terminal.ReservationExpiresAtUtc = DateTime.UtcNow.AddMinutes(-1);
            terminal.DownloadUrlExpiresAtUtc = DateTime.UtcNow.AddMinutes(-2);
            int terminalRefreshes = 0;
            int terminalR2Before = mock.R2Requests;
            Exception reservationExpired = null;
            try
            {
                downloader.DownloadAsync(terminal, folder, "reservation-expired.edz", null, () =>
                {
                    terminalRefreshes++;
                    return Auth(mock);
                }, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception ex) { reservationExpired = ex; }
            Check("D-17", "expired reservation is terminal; no URL renewal or R2 request",
                "RESERVATION_EXPIRED, refreshes=0, no R2 request",
                ErrorCode(reservationExpired) + ", refreshes=" + terminalRefreshes,
                ErrorCode(reservationExpired) == "RESERVATION_EXPIRED" && terminalRefreshes == 0 && mock.R2Requests == terminalR2Before);

            // D-18 Worker 410 RESERVATION_EXPIRED must remain a terminal, typed error.
            mock.RejectAuthorizeAsReservationExpired = true;
            Exception workerExpired = null;
            try { Auth(mock); }
            catch (Exception ex) { workerExpired = ex; }
            finally { mock.RejectAuthorizeAsReservationExpired = false; }
            Check("D-18", "Worker 410 RESERVATION_EXPIRED is surfaced as a terminal error code",
                "RESERVATION_EXPIRED", ErrorCode(workerExpired), ErrorCode(workerExpired) == "RESERVATION_EXPIRED");

            // D-19/D-20 deferred signing returns 202 RESERVED and is completed through GET on the same ID.
            mock.DeferUrlSigning = true;
            int r2BeforeDeferred = mock.R2Requests;
            DownloadAuthorization pending = null;
            DownloadAuthorization ready = null;
            int pendingErrorBefore = mock.R2Requests;
            Exception notReady = null;
            try
            {
                using (var worker = new WorkerClient(new WorkerClientOptions { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" } }))
                {
                    pending = worker.AuthorizeDownload(mock.SessionToken, mock.VersionId, "idem-deferred-01");
                    try
                    {
                        downloader.DownloadAsync(pending, folder, "deferred.edz", null, null, CancellationToken.None).GetAwaiter().GetResult();
                    }
                    catch (Exception ex) { notReady = ex; }
                    ready = worker.GetDownloadAuthorization(mock.SessionToken, pending);
                }
            }
            finally { mock.DeferUrlSigning = false; }
            Check("D-19", "202 RESERVED does not start R2 download before a signed URL exists",
                "DOWNLOAD_NOT_READY, no R2 request",
                ErrorCode(notReady) + ", R2 delta=" + (mock.R2Requests - pendingErrorBefore),
                pending != null && pending.State == "RESERVED" && ErrorCode(notReady) == "DOWNLOAD_NOT_READY" &&
                mock.R2Requests == pendingErrorBefore);
            R2DownloadResult deferredResult = downloader.DownloadAsync(ready, folder, "deferred-ready.edz", null, null, CancellationToken.None).GetAwaiter().GetResult();
            Check("D-20", "GET /downloads/{download_id} completes deferred signing for same ID",
                "same download_id, DOWNLOADING, verified content",
                "same=" + (pending != null && ready.DownloadId == pending.DownloadId) + " state=" + ready.State,
                pending != null && ready.DownloadId == pending.DownloadId && ready.State == "DOWNLOADING" &&
                ready.IdempotencyKey == pending.IdempotencyKey && deferredResult.Sha256 == mock.EdzSha &&
                mock.LastIdempotencyKey == "idem-deferred-01" && mock.R2Requests == r2BeforeDeferred + 1);

            // D-34: bounded 202 polling must GET the same reservation, never POST a replacement.
            mock.DeferUrlSigning = true;
            mock.DeferredGetResponsesRemaining = 2;
            mock.DeferredGetState = null;
            mock.DeferredGetErrorCode = null;
            mock.DeferredGetReturnsMissingUrl = false;
            mock.DeferredGetReturnsMissingUrlExpiry = false;
            int createBeforePoll = mock.DownloadCreateRequests;
            int getBeforePoll = mock.DownloadGetRequests;
            DownloadAuthorization polled = null;
            try
            {
                using (var worker = new WorkerClient(new WorkerClientOptions { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" } }))
                {
                    DownloadAuthorization pollStart = worker.AuthorizeDownload(mock.SessionToken, mock.VersionId, "idem-poller-01");
                    polled = worker.WaitForDownloadAuthorization(mock.SessionToken, pollStart,
                        TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(100), 8, CancellationToken.None);
                }
            }
            finally
            {
                mock.DeferUrlSigning = false;
                mock.DeferredGetResponsesRemaining = 0;
            }
            Check("D-34", "bounded 202 poller waits for URL on same reservation",
                "same ID/key/hash/size, 3 GETs, exactly 1 create",
                "GET delta=" + (mock.DownloadGetRequests - getBeforePoll) + ", create delta=" + (mock.DownloadCreateRequests - createBeforePoll),
                polled != null && polled.State == "DOWNLOADING" &&
                polled.DownloadId == mock.DownloadId && polled.IdempotencyKey == "idem-poller-01" &&
                polled.ExpectedSha256 == mock.EdzSha && polled.ExpectedSizeBytes == mock.EdzBytes.Length &&
                mock.DownloadGetRequests - getBeforePoll == 3 &&
                mock.DownloadCreateRequests - createBeforePoll == 1 &&
                mock.LastIdempotencyKey == "idem-poller-01");

            // D-35: timeout is bounded and does not trigger a second reservation.
            mock.DeferUrlSigning = true;
            mock.DeferredGetResponsesRemaining = 1000;
            int createBeforeTimeout = mock.DownloadCreateRequests;
            Exception waitTimeout = null;
            try
            {
                using (var worker = new WorkerClient(new WorkerClientOptions { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" } }))
                {
                    DownloadAuthorization pollStart = worker.AuthorizeDownload(mock.SessionToken, mock.VersionId, "idem-poller-timeout");
                    try
                    {
                        worker.WaitForDownloadAuthorization(mock.SessionToken, pollStart,
                            TimeSpan.FromMilliseconds(350), TimeSpan.FromMilliseconds(100), 20, CancellationToken.None);
                    }
                    catch (Exception ex) { waitTimeout = ex; }
                }
            }
            finally
            {
                mock.DeferUrlSigning = false;
                mock.DeferredGetResponsesRemaining = 0;
            }
            Check("D-35", "202 poller obeys caller timeout without creating a replacement",
                "DOWNLOAD_URL_WAIT_TIMEOUT", ErrorCode(waitTimeout),
                ErrorCode(waitTimeout) == "DOWNLOAD_URL_WAIT_TIMEOUT" &&
                mock.DownloadCreateRequests - createBeforeTimeout == 1);

            // D-36: cancellation interrupts the wait and is not converted into WORKER_TIMEOUT.
            mock.DeferUrlSigning = true;
            mock.DeferredGetResponsesRemaining = 1000;
            Exception cancelledWait = null;
            try
            {
                using (var worker = new WorkerClient(new WorkerClientOptions { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" } }))
                using (var cancel = new CancellationTokenSource(150))
                {
                    DownloadAuthorization pollStart = worker.AuthorizeDownload(mock.SessionToken, mock.VersionId, "idem-poller-cancel");
                    try
                    {
                        worker.WaitForDownloadAuthorization(mock.SessionToken, pollStart,
                            TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(100), 100, cancel.Token);
                    }
                    catch (Exception ex) { cancelledWait = ex; }
                }
            }
            finally
            {
                mock.DeferUrlSigning = false;
                mock.DeferredGetResponsesRemaining = 0;
            }
            Check("D-36", "202 poller honors cancellation",
                "OperationCanceledException", cancelledWait == null ? "" : cancelledWait.GetType().Name,
                cancelledWait is OperationCanceledException);

            // D-37: an expired reservation is terminal before another GET can be attempted.
            mock.DeferUrlSigning = true;
            Exception expiredWait = null;
            int getBeforeExpiredWait = mock.DownloadGetRequests;
            try
            {
                using (var worker = new WorkerClient(new WorkerClientOptions { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" } }))
                {
                    DownloadAuthorization pollStart = worker.AuthorizeDownload(mock.SessionToken, mock.VersionId, "idem-poller-expired");
                    pollStart.ReservationExpiresAtUtc = DateTime.UtcNow.AddMilliseconds(-1);
                    try
                    {
                        worker.WaitForDownloadAuthorization(mock.SessionToken, pollStart,
                            TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(100), 5, CancellationToken.None);
                    }
                    catch (Exception ex) { expiredWait = ex; }
                }
            }
            finally { mock.DeferUrlSigning = false; }
            Check("D-37", "202 poller stops at reservation expiry",
                "RESERVATION_EXPIRED, no GET", ErrorCode(expiredWait),
                ErrorCode(expiredWait) == "RESERVATION_EXPIRED" && mock.DownloadGetRequests == getBeforeExpiredWait);

            // D-38: a terminal COMMITTED state is not treated as deferred URL issuance.
            mock.DeferUrlSigning = true;
            mock.DeferredGetState = "COMMITTED";
            Exception committedWait = null;
            try
            {
                using (var worker = new WorkerClient(new WorkerClientOptions { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" } }))
                {
                    DownloadAuthorization pollStart = worker.AuthorizeDownload(mock.SessionToken, mock.VersionId, "idem-poller-committed");
                    try
                    {
                        worker.WaitForDownloadAuthorization(mock.SessionToken, pollStart,
                            TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(100), 5, CancellationToken.None);
                    }
                    catch (Exception ex) { committedWait = ex; }
                }
            }
            finally { mock.DeferUrlSigning = false; mock.DeferredGetState = null; }
            Check("D-38", "202 poller treats COMMITTED as terminal",
                "DOWNLOAD_ALREADY_COMMITTED", ErrorCode(committedWait),
                ErrorCode(committedWait) == "DOWNLOAD_ALREADY_COMMITTED");

            // D-39: a non-retryable Worker terminal error is surfaced, not polled again.
            mock.DeferUrlSigning = true;
            mock.DeferredGetErrorCode = "RESERVATION_NOT_ACTIVE";
            int getBeforeReleased = mock.DownloadGetRequests;
            Exception releasedWait = null;
            try
            {
                using (var worker = new WorkerClient(new WorkerClientOptions { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" } }))
                {
                    DownloadAuthorization pollStart = worker.AuthorizeDownload(mock.SessionToken, mock.VersionId, "idem-poller-released");
                    try
                    {
                        worker.WaitForDownloadAuthorization(mock.SessionToken, pollStart,
                            TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(100), 5, CancellationToken.None);
                    }
                    catch (Exception ex) { releasedWait = ex; }
                }
            }
            finally { mock.DeferUrlSigning = false; mock.DeferredGetErrorCode = null; }
            Check("D-39", "202 poller stops on released reservation",
                "RESERVATION_NOT_ACTIVE, one GET", ErrorCode(releasedWait),
                ErrorCode(releasedWait) == "RESERVATION_NOT_ACTIVE" && mock.DownloadGetRequests - getBeforeReleased == 1);

            // D-40: DOWNLOADING is not enough if the Worker omitted the signed URL.
            mock.DeferUrlSigning = true;
            mock.DeferredGetReturnsMissingUrl = true;
            Exception missingPolledUrl = null;
            try
            {
                using (var worker = new WorkerClient(new WorkerClientOptions { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" } }))
                {
                    DownloadAuthorization pollStart = worker.AuthorizeDownload(mock.SessionToken, mock.VersionId, "idem-poller-missing-url");
                    try
                    {
                        worker.WaitForDownloadAuthorization(mock.SessionToken, pollStart,
                            TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(100), 5, CancellationToken.None);
                    }
                    catch (Exception ex) { missingPolledUrl = ex; }
                }
            }
            finally { mock.DeferUrlSigning = false; mock.DeferredGetReturnsMissingUrl = false; }
            Check("D-40", "202 poller fails closed when DOWNLOADING has no URL",
                "DOWNLOAD_URL_MISSING", ErrorCode(missingPolledUrl),
                ErrorCode(missingPolledUrl) == "DOWNLOAD_URL_MISSING");

            // D-41: DOWNLOADING must include a valid URL expiry.
            mock.DeferUrlSigning = true;
            mock.DeferredGetReturnsMissingUrlExpiry = true;
            Exception missingPolledExpiry = null;
            try
            {
                using (var worker = new WorkerClient(new WorkerClientOptions { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" } }))
                {
                    DownloadAuthorization pollStart = worker.AuthorizeDownload(mock.SessionToken, mock.VersionId, "idem-poller-missing-expiry");
                    try
                    {
                        worker.WaitForDownloadAuthorization(mock.SessionToken, pollStart,
                            TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(100), 5, CancellationToken.None);
                    }
                    catch (Exception ex) { missingPolledExpiry = ex; }
                }
            }
            finally { mock.DeferUrlSigning = false; mock.DeferredGetReturnsMissingUrlExpiry = false; }
            Check("D-41", "202 poller fails closed when signed URL expiry is absent",
                "DOWNLOAD_URL_EXPIRY_MISSING", ErrorCode(missingPolledExpiry),
                ErrorCode(missingPolledExpiry) == "DOWNLOAD_URL_EXPIRY_MISSING");

                        // D-42: poll attempts are capped independently of timeout.
            mock.DeferUrlSigning = true;
            mock.DeferredGetResponsesRemaining = 1000;
            int createBeforeMaxAttempts = mock.DownloadCreateRequests;
            int getBeforeMaxAttempts = mock.DownloadGetRequests;
            Exception maxAttemptsWait = null;
            try
            {
                using (var worker = new WorkerClient(new WorkerClientOptions { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" } }))
                {
                    DownloadAuthorization pollStart = worker.AuthorizeDownload(mock.SessionToken, mock.VersionId, "idem-poller-max-attempts");
                    try
                    {
                        worker.WaitForDownloadAuthorization(mock.SessionToken, pollStart,
                            TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(100), 2, CancellationToken.None);
                    }
                    catch (Exception ex) { maxAttemptsWait = ex; }
                }
            }
            finally
            {
                mock.DeferUrlSigning = false;
                mock.DeferredGetResponsesRemaining = 0;
            }
            Check("D-42", "202 poller enforces maximum GET attempts",
                "DOWNLOAD_URL_WAIT_MAX_ATTEMPTS, 2 GETs, 1 POST",
                ErrorCode(maxAttemptsWait) + ", GET delta=" + (mock.DownloadGetRequests - getBeforeMaxAttempts) +
                    ", POST delta=" + (mock.DownloadCreateRequests - createBeforeMaxAttempts),
                ErrorCode(maxAttemptsWait) == "DOWNLOAD_URL_WAIT_MAX_ATTEMPTS" &&
                mock.DownloadGetRequests - getBeforeMaxAttempts == 2 &&
                mock.DownloadCreateRequests - createBeforeMaxAttempts == 1);

            // D-43: a Worker 410 expiry response is terminal; do not create a replacement reservation.
            mock.DeferUrlSigning = true;
            int createBeforeWorkerExpiry = mock.DownloadCreateRequests;
            int getBeforeWorkerExpiry = mock.DownloadGetRequests;
            Exception workerExpiryWait = null;
            try
            {
                using (var worker = new WorkerClient(new WorkerClientOptions { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" } }))
                {
                    DownloadAuthorization pollStart = worker.AuthorizeDownload(mock.SessionToken, mock.VersionId, "idem-poller-worker-expired");
                    mock.DownloadReservationExpiresAtUtc = DateTime.UtcNow.AddMilliseconds(-1);
                    try
                    {
                        worker.WaitForDownloadAuthorization(mock.SessionToken, pollStart,
                            TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(100), 5, CancellationToken.None);
                    }
                    catch (Exception ex) { workerExpiryWait = ex; }
                }
            }
            finally { mock.DeferUrlSigning = false; }
            Check("D-43", "202 poller stops on Worker 410 RESERVATION_EXPIRED",
                "RESERVATION_EXPIRED, 1 GET, 1 POST",
                ErrorCode(workerExpiryWait) + ", GET delta=" + (mock.DownloadGetRequests - getBeforeWorkerExpiry) +
                    ", POST delta=" + (mock.DownloadCreateRequests - createBeforeWorkerExpiry),
                ErrorCode(workerExpiryWait) == "RESERVATION_EXPIRED" &&
                mock.DownloadGetRequests - getBeforeWorkerExpiry == 1 &&
                mock.DownloadCreateRequests - createBeforeWorkerExpiry == 1);

            // D-21 unknown API states fail closed even when a URL is present.
            DownloadAuthorization unknownState = Auth(mock);
            unknownState.State = "UNKNOWN";
            int beforeUnknownStateR2 = mock.R2Requests;
            Exception unknownStateError = null;
            try
            {
                downloader.DownloadAsync(unknownState, folder, "unknown-state.edz", null, null, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch (Exception ex) { unknownStateError = ex; }
            Check("D-21", "unrecognized download state cannot reach R2",
                "DOWNLOAD_NOT_READY, no R2 request",
                ErrorCode(unknownStateError) + ", R2 delta=" + (mock.R2Requests - beforeUnknownStateR2),
                ErrorCode(unknownStateError) == "DOWNLOAD_NOT_READY" && mock.R2Requests == beforeUnknownStateR2);

            // D-22 every successful Worker response must use the versioned API envelope.
            Exception rawResponseError = null;
            mock.UseApiEnvelope = false;
            try
            {
                using (var malformedWorker = new WorkerClient(new WorkerClientOptions
                {
                    BaseUrl = mock.BaseUrl,
                    AllowedHosts = new[] { "127.0.0.1" }
                }))
                    malformedWorker.Activate(mock.LicenseKey, "device-test-envelope", "1.0.0.0");
            }
            catch (Exception ex) { rawResponseError = ex; }
            finally { mock.UseApiEnvelope = true; }
            Check("D-22", "legacy root-level Worker response is rejected; data must come from API envelope",
                "WORKER_ENVELOPE_INVALID", ErrorCode(rawResponseError), ErrorCode(rawResponseError) == "WORKER_ENVELOPE_INVALID");

            // D-10 redirect blocked.
            mock.DownloadScript.Clear(); mock.DownloadScript.Enqueue("redirect");
            Exception redirectError = null;
            try { downloader.DownloadAsync(Auth(mock), folder, "redir.edz", null, () => Auth(mock), CancellationToken.None).GetAwaiter().GetResult(); }
            catch (Exception ex) { redirectError = ex; }
            Check("D-10", "cross-origin redirect blocked, no URL in error",
                "REDIRECT_BLOCKED + no URL", ErrorCode(redirectError) + " leaks=" + (redirectError != null && redirectError.ToString().Contains("X-Amz")),
                ErrorCode(redirectError) == "REDIRECT_BLOCKED" && !redirectError.ToString().Contains("X-Amz"));

            // D-11 host not allowed.
            DownloadAuthorization evil = Auth(mock); evil.DownloadUrl = "https://evil.example/r2/x";
            Exception hostError = null;
            try { downloader.DownloadAsync(evil, folder, "evil.edz", null, () => evil, CancellationToken.None).GetAwaiter().GetResult(); }
            catch (Exception ex) { hostError = ex; }
            Check("D-11", "host allow-list enforced", "HOST_NOT_ALLOWED", ErrorCode(hostError), ErrorCode(hostError) == "HOST_NOT_ALLOWED");

            // D-12 HTTPS required for non-loopback.
            DownloadAuthorization http = Auth(mock); http.DownloadUrl = "http://example.com/r2/x";
            Exception httpsError = null;
            try { downloader.DownloadAsync(http, folder, "http.edz", null, () => http, CancellationToken.None).GetAwaiter().GetResult(); }
            catch (Exception ex) { httpsError = ex; }
            Check("D-12", "HTTPS required for non-loopback", "HTTPS_REQUIRED", ErrorCode(httpsError), ErrorCode(httpsError) == "HTTPS_REQUIRED");

            // D-13 redaction helpers.
            string redacted = Redaction.RedactUrl("https://r2.example.com/edz/ab/x.edz?X-Amz-Signature=SECRET&X-Amz-Expires=120");
            string masked = Redaction.RedactSecrets("token=sess-123 key=OUMI-KEY", new[] { "sess-123", "OUMI-KEY" });
            Check("D-13", "URL and secret redaction", "query removed, secrets masked", redacted + " | " + masked,
                redacted == "https://r2.example.com/edz/ab/x.edz" && !masked.Contains("sess-123") && !masked.Contains("OUMI-KEY"));

            // D-14 resume with Range.
            mock.DownloadScript.Clear();
            DownloadAuthorization resumeAuth = Auth(mock);
            string partPath = Path.Combine(folder, "resume.edz.part");
            File.WriteAllBytes(partPath, mock.EdzBytes.Take(5).ToArray());
            R2DownloadResult resumed = downloader.DownloadAsync(resumeAuth, folder, "resume.edz", null, () => resumeAuth, CancellationToken.None).GetAwaiter().GetResult();
            Check("D-14", "Range resume appends and verifies", "resumedFrom=5, hash ok", "resumedFrom=" + resumed.ResumedFrom + " sha=" + (resumed.Sha256 == mock.EdzSha),
                resumed.ResumedFrom == 5 && resumed.Sha256 == mock.EdzSha);

            // D-15 retry keeps the idempotency key.
            Check("D-15", "retry uses the same idempotency key",
                "idem-test-1", mock.LastIdempotencyKey, mock.LastIdempotencyKey == "idem-test-1");

            // D-25 commit only the locally verified sha/size.
            DownloadAuthorization commitAuth = Auth(mock);
            R2DownloadResult commitFile = downloader.DownloadAsync(commitAuth, folder, "commit.edz", null, () => Auth(mock), CancellationToken.None).GetAwaiter().GetResult();
            string commitState;
            using (var worker = new WorkerClient(new WorkerClientOptions { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" } }))
                commitState = worker.CommitDownload(mock.SessionToken, commitAuth, commitFile.Sha256, commitFile.SizeBytes);
            Check("D-25", "commit sends verified sha/size", "COMMITTED + sha in body",
                commitState + " " + mock.LastCommitBody,
                commitState == "COMMITTED" && mock.LastCommitBody.Contains(commitFile.Sha256));

            // D-26 release reservation.
            using (var worker = new WorkerClient(new WorkerClientOptions { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" } }))
                worker.ReleaseDownload(mock.SessionToken, commitAuth);
            Check("D-26", "release reservation", "true", mock.Released, mock.Released);

            // D-27 connection refused.
            using (var refused = new WorkerClient(new WorkerClientOptions { BaseUrl = "https://nonexistent.invalid", AllowedHosts = new[] { "nonexistent.invalid" }, TimeoutMs = 5000 }))
            {
                Exception refusedError = null;
                try { refused.Activate(mock.LicenseKey, "d", "1.0.0.0"); } catch (Exception ex) { refusedError = ex; }
                Check("D-27", "connection refused -> WORKER_UNAVAILABLE", "WORKER_UNAVAILABLE",
                    ErrorCode(refusedError), ErrorCode(refusedError) == "WORKER_UNAVAILABLE");
            }

            // D-28 bounded timeout.
            mock.DelayResponses = true; mock.DelayMs = 400;
            try
            {
                using (var slow = new WorkerClient(new WorkerClientOptions { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" }, TimeoutMs = 100 }))
                {
                    Exception timeoutError = null;
                    try { slow.Activate(mock.LicenseKey, "d", "1.0.0.0"); } catch (Exception ex) { timeoutError = ex; }
                    Check("D-28", "timeout -> WORKER_TIMEOUT", "WORKER_TIMEOUT",
                        ErrorCode(timeoutError), ErrorCode(timeoutError) == "WORKER_TIMEOUT");
                }
            }
            finally { mock.DelayResponses = false; System.Threading.Thread.Sleep(500); }

            // D-29..D-31 Worker error mapping (server quota/license gate stays authoritative).
            using (var worker = new WorkerClient(new WorkerClientOptions { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" } }))
            {
                mock.CreateErrorCode = "INTERNAL"; mock.CreateErrorStatus = 500;
                Exception internalError = null;
                try { worker.AuthorizeDownload(mock.SessionToken, mock.VersionId, "idem-err-1"); } catch (Exception ex) { internalError = ex; }
                Check("D-29", "500 INTERNAL mapped", "INTERNAL", ErrorCode(internalError), ErrorCode(internalError) == "INTERNAL");

                mock.CreateErrorCode = "LICENSE_REQUIRED"; mock.CreateErrorStatus = 403;
                Exception licenseError = null;
                try { worker.AuthorizeDownload(mock.SessionToken, mock.VersionId, "idem-err-2"); } catch (Exception ex) { licenseError = ex; }
                Check("D-30", "403 LICENSE_REQUIRED mapped (quota/license gate)", "LICENSE_REQUIRED",
                    ErrorCode(licenseError), ErrorCode(licenseError) == "LICENSE_REQUIRED");

                mock.CreateErrorCode = "CACHE_PENDING"; mock.CreateErrorStatus = 503;
                Exception cacheError = null;
                try { worker.AuthorizeDownload(mock.SessionToken, mock.VersionId, "idem-err-3"); } catch (Exception ex) { cacheError = ex; }
                Check("D-31", "503 CACHE_PENDING mapped as retryable", "CACHE_PENDING",
                    ErrorCode(cacheError), ErrorCode(cacheError) == "CACHE_PENDING");
                mock.CreateErrorCode = null;
            }

            using (var worker = new WorkerClient(new WorkerClientOptions
            { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" }, CatalogClientVersion = "1.0.0.0" }))
                worker.Activate(mock.LicenseKey, "device-version", "1.0.0.0");
            Check("D-32", "catalog client version header sent", "1.0.0.0",
                String.Join(",", mock.ClientVersionHeaders), mock.ClientVersionHeaders.Contains("1.0.0.0"));

            using (var worker = new WorkerClient(new WorkerClientOptions
            { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" }, CatalogClientVersion = "1.2.3" }))
            {
                Exception invalidVersion = null;
                try { worker.Activate(mock.LicenseKey, "d", "1.0.0.0"); } catch (Exception ex) { invalidVersion = ex; }
                Check("D-33", "non-canonical catalog client version rejected", "INVALID_CLIENT_VERSION",
                    ErrorCode(invalidVersion), ErrorCode(invalidVersion) == "INVALID_CLIENT_VERSION");
            }
        }

        // ================================================================= helpers
        private static CatalogRecord Rec(string id, string version, string product, string artifact, string part,
            string filename, string manufacturer, string description, CatalogValidationLevel level,
            CatalogAvailability availability, bool downloadCapable, string eplanVersion = null,
            bool withdrawn = false, bool conflict = false)
        {
            return new CatalogRecord
            {
                CatalogRecordId = id, VersionId = version, ProductId = product, ArtifactId = artifact,
                PublicationId = "pub-" + id, Sha256 = new string('a', 64), SizeBytes = 1000,
                PartKey = part, PartKeyNorm = SearchTextNormalizer.Normalize(part),
                FileName = filename, FilenameKeyV1 = FilenameIdentity.KeyV1(filename),
                ManufacturerId = "m-" + manufacturer, ManufacturerName = manufacturer,
                ManufacturerNorm = SearchTextNormalizer.Normalize(manufacturer),
                ProductGroupId = "g1", ProductGroupName = "PLC", Description = description,
                Ean = null, MetadataState = "AVAILABLE", ValidationLevel = level, ValidationResult = "PASS",
                EplanVersionBuild = eplanVersion, Availability = availability, DownloadCapable = downloadCapable,
                IsCurrentSelected = id == "R1", SelectionState = "SELECTED", RelationType = CatalogRelationType.Primary,
                IsConflictHidden = conflict, IsWithdrawn = withdrawn
            };
        }

        private static string Describe(CatalogQueryResult r)
        {
            return r.Items.Count + " result(s): " + String.Join(",", r.Items.Select(x => x.CatalogRecordId)) + " notice=" + r.Notice;
        }

        private static string NewActiveDb(string name)
        {
            string path = Path.Combine(_work, name);
            SqliteCatalogProvider.CreateDatabase(path, new CatalogProviderOptions(), true);
            using (var p = new SqliteCatalogProvider(path))
                p.UpsertRecord(Rec("OLD", "VOLD", "POLD", "ARTOLD", "OLD-PART", "OLD.edz", "Old", "Old record",
                    CatalogValidationLevel.SourceOriginal, CatalogAvailability.Available, true));
            return path;
        }

        private static long CountActive(string path)
        {
            using (var p = new SqliteCatalogProvider(path)) return p.Count();
        }

        private static long CountWithoutClose(SqliteConnection c)
        {
            using (var cmd = c.CreateCommand()) { cmd.CommandText = "SELECT count(*) FROM catalog_records"; return Convert.ToInt64(cmd.ExecuteScalar()); }
        }

        private static SqliteConnection Open(string path)
        {
            var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = true }.ToString());
            c.Open();
            return c;
        }

        private static SnapshotDescriptor Descriptor(byte[] manifestBytes)
        {
            return new SnapshotDescriptor
            {
                ManifestBytes = manifestBytes,
                ManifestSha256 = MockWorker.Sha256Hex(manifestBytes),
                Manifest = SnapshotManifest.Parse(manifestBytes, MockWorker.Sha256Hex(manifestBytes))
            };
        }

        private static SnapshotApplyOptions Options(string active, string clientVersion)
        {
            return new SnapshotApplyOptions
            {
                ActiveDatabasePath = active,
                StagingDirectory = Path.GetDirectoryName(active),
                ClientVersion = clientVersion,
                Codecs = SnapshotBootstrapper.DefaultCodecs()
            };
        }

        private static SnapshotApplyResult ApplySnapshot(MockWorker mock, byte[] manifestBytes, string clientVersion, string active = null)
        {
            if (active == null) active = NewActiveDb("active-" + Guid.NewGuid().ToString("N") + ".db");
            return new SnapshotBootstrapper().Apply(Descriptor(manifestBytes), new MockSnapshotTransport(mock), Options(active, clientVersion), CancellationToken.None);
        }

        private static string SnapshotPayloadRef(int shardNumber)
        {
            return "pr1_" + shardNumber.ToString("D22", CultureInfo.InvariantCulture);
        }

        private static byte[] BuildManifest(int[] shardRows, string[] shas, long[] sizes, string minClient, string schema,
            string codec = "zip-deflate", long? totalOverride = null)
        {
            int schemaNumber = Int32.Parse(schema, CultureInfo.InvariantCulture);
            var b = new StringBuilder();
            b.Append("{\"schema_version\":").Append(schemaNumber);
            b.Append(",\"contract_version\":\"m3-snapshot-v1\"");
            b.Append(",\"snapshot_id\":\"snapshot_m3_test\"");
            b.Append(",\"generation\":1");
            b.Append(",\"generated_at_utc\":\"").Append(DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)).Append('"');
            b.Append(",\"record_count\":").Append((totalOverride ?? shardRows.Sum()).ToString(CultureInfo.InvariantCulture));
            b.Append(",\"total_bytes\":").Append(sizes.Sum().ToString(CultureInfo.InvariantCulture));
            b.Append(",\"previous_snapshot_id\":null");
            b.Append(",\"min_client_version\":\"").Append(minClient).Append('"');
            b.Append(",\"data_watermark\":\"w1_AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA\"");
            b.Append(",\"shards\":[");
            for (int i = 0; i < shardRows.Length; i++)
            {
                if (i > 0) b.Append(',');
                b.Append("{\"number\":").Append(i.ToString(CultureInfo.InvariantCulture));
                b.Append(",\"sha256\":\"").Append(shas[i]).Append('"');
                b.Append(",\"size_bytes\":").Append(sizes[i].ToString(CultureInfo.InvariantCulture));
                b.Append(",\"row_count\":").Append(shardRows[i].ToString(CultureInfo.InvariantCulture));
                b.Append(",\"codec\":\"").Append(codec).Append('"');
                b.Append(",\"payload_ref\":\"").Append(SnapshotPayloadRef(i)).Append("\"}");
            }
            b.Append("]}");
            return Encoding.UTF8.GetBytes(b.ToString());
        }

        private static string ManifestParseError(byte[] bytes, string expectedSha256 = null)
        {
            if (expectedSha256 == null) expectedSha256 = MockWorker.Sha256Hex(bytes);
            try
            {
                SnapshotManifest.Parse(bytes, expectedSha256);
                return "ACCEPTED";
            }
            catch (CatalogException ex) { return ex.ErrorCode; }
            catch (Exception ex) { return ex.GetType().Name; }
        }

        private static byte[] Utf8(string value) { return Encoding.UTF8.GetBytes(value); }

        private static byte[] MakeShardDb(int shardNumber, int start, int count, out long rows, out string sha, out long size)
        {
            string path = Path.Combine(_work, "shard-" + shardNumber + "-" + Guid.NewGuid().ToString("N") + ".db");
            using (var c = new SqliteConnection("Data Source=" + path))
            {
                c.Open();
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = ShardDdl;
                    cmd.ExecuteNonQuery();
                }
                for (int i = 0; i < count; i++)
                {
                    int n = start + i + 1;
                    using (var cmd = c.CreateCommand())
                    {
                        cmd.CommandText = @"INSERT INTO catalog_records
                            (record_id,version_id,product_id,artifact_id,sha256,size_bytes,part_key,part_key_norm,
                             filename,filename_key_v1,manufacturer_name,manufacturer_norm,description,description_norm,validation_level,
                             availability,download_capable,relation_type)
                            VALUES($id,$v,$p,$a,$sha,$size,$pk,$pkn,$fn,$fk,$mn,$mnn,$desc,$descn,'SourceOriginal','Available',1,'Primary')";
                        cmd.Parameters.AddWithValue("$id", "SHARD" + shardNumber + "-R" + n);
                        cmd.Parameters.AddWithValue("$v", "V" + n);
                        cmd.Parameters.AddWithValue("$p", "P" + n);
                        cmd.Parameters.AddWithValue("$a", "A" + n);
                        cmd.Parameters.AddWithValue("$sha", MockWorker.Sha256Hex(Encoding.UTF8.GetBytes("shard-" + n)));
                        cmd.Parameters.AddWithValue("$size", 100 + n);
                        cmd.Parameters.AddWithValue("$pk", "SHARD" + shardNumber + "-PART-" + n);
                        cmd.Parameters.AddWithValue("$pkn", SearchTextNormalizer.Normalize("SHARD" + shardNumber + "-PART-" + n));
                        cmd.Parameters.AddWithValue("$fn", "shard" + shardNumber + "-" + n + ".edz");
                        cmd.Parameters.AddWithValue("$fk", FilenameIdentity.KeyV1("shard" + shardNumber + "-" + n + ".edz"));
                        cmd.Parameters.AddWithValue("$mn", "Synthetic");
                        cmd.Parameters.AddWithValue("$mnn", "synthetic");
                        cmd.Parameters.AddWithValue("$desc", "Synthetic shard record " + n);
                        cmd.Parameters.AddWithValue("$descn", SearchTextNormalizer.Normalize("Synthetic shard record " + n));
                        cmd.ExecuteNonQuery();
                    }
                }
            }
            SqliteConnection.ClearAllPools();
            byte[] raw = File.ReadAllBytes(path);
            byte[] compressed = Zip("shard-" + shardNumber.ToString("D5", CultureInfo.InvariantCulture) + ".sqlite", raw);
            rows = count;
            sha = MockWorker.Sha256Hex(compressed);
            size = compressed.Length;
            File.Delete(path);
            return compressed;
        }

        private static byte[] MakeShardDbFromIds(int shardNumber, string[] ids, out long rows, out string sha, out long size)
        {
            string path = Path.Combine(_work, "shard-ids-" + shardNumber + "-" + Guid.NewGuid().ToString("N") + ".db");
            using (var c = new SqliteConnection("Data Source=" + path))
            {
                c.Open();
                using (var cmd = c.CreateCommand()) { cmd.CommandText = ShardDdl; cmd.ExecuteNonQuery(); }
                for (int i = 0; i < ids.Length; i++)
                {
                    using (var cmd = c.CreateCommand())
                    {
                        cmd.CommandText = @"INSERT INTO catalog_records
                            (record_id,version_id,product_id,artifact_id,sha256,size_bytes,part_key,part_key_norm,
                             filename,filename_key_v1,description,description_norm,validation_level,availability,
                             download_capable,relation_type)
                            VALUES($id,$v,$p,$a,$sha,$size,$pk,$pkn,$fn,$fk,$desc,$descn,'SourceOriginal','Available',1,'Primary')";
                        cmd.Parameters.AddWithValue("$id", ids[i]);
                        cmd.Parameters.AddWithValue("$v", "V-" + ids[i]);
                        cmd.Parameters.AddWithValue("$p", "P-" + ids[i]);
                        cmd.Parameters.AddWithValue("$a", "A-" + shardNumber);
                        cmd.Parameters.AddWithValue("$sha", MockWorker.Sha256Hex(Encoding.UTF8.GetBytes(ids[i])));
                        cmd.Parameters.AddWithValue("$size", 100 + i);
                        cmd.Parameters.AddWithValue("$pk", "PART-" + ids[i]);
                        cmd.Parameters.AddWithValue("$pkn", SearchTextNormalizer.Normalize("PART-" + ids[i]));
                        cmd.Parameters.AddWithValue("$fn", ids[i] + ".edz");
                        cmd.Parameters.AddWithValue("$fk", FilenameIdentity.KeyV1(ids[i] + ".edz"));
                        cmd.Parameters.AddWithValue("$desc", "Boundary test " + ids[i]);
                        cmd.Parameters.AddWithValue("$descn", SearchTextNormalizer.Normalize("Boundary test " + ids[i]));
                        cmd.ExecuteNonQuery();
                    }
                }
            }
            SqliteConnection.ClearAllPools();
            byte[] raw = File.ReadAllBytes(path);
            byte[] compressed = Zip("shard-" + shardNumber.ToString("D5", CultureInfo.InvariantCulture) + ".sqlite", raw);
            rows = ids.Length;
            sha = MockWorker.Sha256Hex(compressed);
            size = compressed.Length;
            File.Delete(path);
            return compressed;
        }

        private static byte[] Zip(string entryName, byte[] content)
        {
            using (var ms = new MemoryStream())
            {
                using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, true))
                {
                    ZipArchiveEntry entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                    using (Stream s = entry.Open()) s.Write(content, 0, content.Length);
                }
                return ms.ToArray();
            }
        }

        private static byte[] Deflate(byte[] raw)
        {
            using (var ms = new MemoryStream())
            {
                using (var ds = new DeflateStream(ms, CompressionLevel.Optimal, true)) ds.Write(raw, 0, raw.Length);
                return ms.ToArray();
            }
        }

        private static DownloadAuthorization Auth(MockWorker mock)
        {
            using (var worker = new WorkerClient(new WorkerClientOptions { BaseUrl = mock.BaseUrl, AllowedHosts = new[] { "127.0.0.1" } }))
                return worker.AuthorizeDownload(mock.SessionToken, mock.VersionId, "idem-test-1");
        }

        private static string ErrorCode(Exception ex)
        {
            var ce = ex as CatalogException;
            return ce == null ? (ex == null ? "" : ex.GetType().Name) : ce.ErrorCode;
        }

        private static void Check(string id, string name, string expected, object actual, bool ok)
        {
            if (ok) { _pass++; Console.WriteLine("PASS | " + id + " | " + name); }
            else
            {
                _fail++;
                Console.WriteLine("FAIL | " + id + " | " + name + " | expected=" + expected + " | actual=" + actual);
                Failures.AppendLine(id + " " + name + ": expected=" + expected + " actual=" + actual);
            }
        }

        private static void Skip(string id, string name, string reason)
        {
            _skip++;
            Console.WriteLine("SKIP | " + id + " | " + name + " | " + reason);
        }

        private static void Section(string title)
        {
            Console.WriteLine();
            Console.WriteLine("== " + title + " ==");
        }

        private const string ShardDdl = @"CREATE TABLE catalog_records(
            rowid INTEGER PRIMARY KEY,
            record_id TEXT NOT NULL UNIQUE, version_id TEXT NOT NULL, product_id TEXT NOT NULL,
            artifact_id TEXT NOT NULL, publication_id TEXT, sha256 TEXT NOT NULL, size_bytes INTEGER NOT NULL,
            part_key TEXT NOT NULL, part_key_norm TEXT NOT NULL, filename TEXT NOT NULL, filename_key_v1 TEXT NOT NULL,
            manufacturer_id TEXT, manufacturer_name TEXT, manufacturer_norm TEXT, product_group_id TEXT,
            product_group_name TEXT, description TEXT, description_norm TEXT, ean TEXT, metadata_state TEXT NOT NULL DEFAULT 'MISSING',
            validation_level TEXT NOT NULL DEFAULT 'Unknown', validation_result TEXT, eplan_version_build TEXT,
            availability TEXT NOT NULL DEFAULT 'Unknown', download_capable INTEGER NOT NULL DEFAULT 0,
            is_current_selected INTEGER NOT NULL DEFAULT 0, selection_state TEXT,
            relation_type TEXT NOT NULL DEFAULT 'Related', is_conflict_hidden INTEGER NOT NULL DEFAULT 0,
            is_withdrawn INTEGER NOT NULL DEFAULT 0, withdrawn_reason TEXT, updated_at TEXT NOT NULL DEFAULT '')";
    }

    internal sealed class MockSnapshotTransport : ISnapshotTransport
    {
        private readonly MockWorker _mock;
        public MockSnapshotTransport(MockWorker mock) { _mock = mock; }
        public Task<byte[]> GetManifestAsync(CancellationToken ct) { return Task.FromResult(_mock.SnapshotManifestBytes); }
        public Task<Stream> OpenShardAsync(SnapshotShard shard, CancellationToken ct)
        {
            byte[] payload;
            if (!_mock.SnapshotShards.TryGetValue(shard.PayloadRef, out payload))
                throw new FileNotFoundException("Synthetic snapshot shard not found.", shard.PayloadRef);
            return Task.FromResult<Stream>(new MemoryStream((byte[])payload.Clone(), writable: false));
        }
    }

    internal sealed class FailingTransport : ISnapshotTransport
    {
        private readonly MockWorker _mock;
        private readonly MockSnapshotTransport _inner;
        private readonly int _failAfterCalls;
        private int _calls;
        public FailingTransport(MockWorker mock, int failAfterCalls) { _mock = mock; _inner = new MockSnapshotTransport(mock); _failAfterCalls = failAfterCalls; }
        public Task<byte[]> GetManifestAsync(CancellationToken ct) { return _inner.GetManifestAsync(ct); }
        public Task<Stream> OpenShardAsync(SnapshotShard shard, CancellationToken ct)
        {
            _calls++;
            if (_calls > _failAfterCalls) throw new IOException("synthetic transport interruption");
            return _inner.OpenShardAsync(shard, ct);
        }
    }
}
