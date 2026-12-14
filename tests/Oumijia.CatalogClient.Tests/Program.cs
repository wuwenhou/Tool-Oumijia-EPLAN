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
                    { "ÉPLAN.edz", "@edz-file:éplan.edz" }
                int vi = 0;
                foreach (var kv in filenameVectors)
                {
                    vi++;
                    string actual = FilenameIdentity.KeyV1(kv.Key);
                    Check("P-25." + vi, "filename_key_v1 vector " + vi, kv.Value, actual, actual == kv.Value);
                }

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