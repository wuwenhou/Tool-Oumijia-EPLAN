using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Data.Sqlite;

namespace Oumijia.CatalogBenchmark
{
    /// <summary>
    /// M2 benchmark harness: 3,000,000 synthetic EDZ catalog records on Windows/.NET Framework 4.8 x64.
    /// Test-only project. It is NOT referenced by the Tool and adds no provider to production csproj files.
    /// Synthetic data only; no EDZ binary, Telegram, customer or production data.
    /// </summary>
    internal static class Program
    {
        // Shared deterministic workload profile (Issue #8, seed 20261212).
        private const ulong Seed = 20261212UL;
        private const int ArtifactCount = 3000000;
        private const int ProductCount = 2500000;
        private const int ManufacturerCount = 2000;
        private const int LinkCount = 4500000;

        private static readonly JavaScriptSerializer Json =
            new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        private static readonly Dictionary<string, object> Results = new Dictionary<string, object>();
        private static string _runDir;
        private static string _strategy = "S1";
        private static int _productLimit = ProductCount;

        private static int Main(string[] args)
        {
            if (args.Length >= 4 && args[0] == "load-child")
                return LoadChild(args[1], Int(args[2]), args[3]);
            if (args.Length == 0) { Usage(); return 2; }

            var opt = ParseOptions(args);
            _runDir = Opt(opt, "run-dir", ".");
            _strategy = Opt(opt, "strategy", "S1");
            Directory.CreateDirectory(_runDir);

            try
            {
                switch (args[0])
                {
                    case "provider-probe": return ProviderProbe(opt);
                    case "query": return Query(opt);
                    case "evidence": return EvidenceMode(opt);
                    case "load": return Load(opt);
                    case "bench": return Bench(opt);
                    case "update": return Update(opt);
                    case "concurrent": return Concurrent(opt);
                    case "resume-test": return ResumeTest(opt);
                    case "all": return All(opt);
                    default: Usage(); return 2;
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine("FATAL " + ex.GetType().FullName + ": " + ex.Message);
                Console.WriteLine(ex.StackTrace);
                WriteResults("fatal-" + args[0] + ".json");
                return 1;
            }
        }

        private static void Usage()
        {
            Console.WriteLine("Oumijia.CatalogBenchmark <provider-probe|load|bench|update|concurrent|resume-test|all> --run-dir <dir> [--strategy S1|S2|S3] [--db <path>] [--fresh] [--iterations N]");
        }

        // ================================================================ provider
        private static int ProviderProbe(Dictionary<string, string> opt)
        {
            string db = Path.Combine(_runDir, "probe.sqlite3");
            TryDelete(db);
            using (var c = Open(db))
            {
                var info = new Dictionary<string, object>
                {
                    ["provider_assembly"] = typeof(SqliteConnection).Assembly.FullName,
                    ["provider_location"] = typeof(SqliteConnection).Assembly.Location,
                    ["sqlite_version"] = Text(c, "SELECT sqlite_version()"),
                    ["compile_options"] = Strings(c, "PRAGMA compile_options"),
                    ["process_x64"] = Environment.Is64BitProcess
                };
                bool ftsU = TryExec(c, "CREATE VIRTUAL TABLE p_u USING fts5(x, tokenize='unicode61 remove_diacritics 2')");
                bool ftsT = TryExec(c, "CREATE VIRTUAL TABLE p_t USING fts5(x, tokenize='trigram case_sensitive 0')");
                info["fts5_unicode61"] = ftsU;
                info["fts5_trigram"] = ftsT;
                Results["provider"] = info;
                Console.WriteLine("provider=" + info["provider_assembly"]);
                Console.WriteLine("sqlite_version=" + info["sqlite_version"]);
                Console.WriteLine("fts5_unicode61=" + ftsU + " fts5_trigram=" + ftsT);
            }
            WriteResults("provider-results.json");
            return 0;
        }

        // =============================================================== evidence
        // Query plans, short-substring limits, punctuation and FTS operator handling.
        // Sample scale only: the accepted 3M benchmark numbers are preserved from commit 58a3d89.
        private static int EvidenceMode(Dictionary<string, string> opt)
        {
            string db = Path.Combine(_runDir, "catalog-evidence.db");
            int rows = Int(Opt(opt, "rows", "300000"));
            if (File.Exists(db)) TryDelete(db);
            TryDelete(db + "-wal");
            TryDelete(db + "-shm");
            using (var fresh = Open(db)) CreateBaseSchema(fresh);
            Load(new Dictionary<string, string>(opt) { ["db"] = db, ["rows"] = rows.ToString(CultureInfo.InvariantCulture) });
            BuildIndexesAndFts(db);

            using (var c = Open(db))
            {
                Exec(c, "ANALYZE");
                var result = new Dictionary<string, object>
                {
                    ["scale_rows"] = rows,
                    ["scale_note"] = "EXPLAIN plans were captured at sample scale " + rows +
                                     "; the 3M plans were not re-run. Plan shape may differ at 3M.",
                    ["provider"] = typeof(SqliteConnection).Assembly.FullName,
                    ["sqlite_version"] = Text(c, "SELECT sqlite_version()")
                };

                int pid = 12345;
                string partNorm = Normalize(PartKey(pid));
                string prefix = partNorm.Substring(0, Math.Min(8, partNorm.Length));
                string token = partNorm.Split(new[] { ' ', '-', '_', '.' }, StringSplitOptions.RemoveEmptyEntries)[0];
                string substring = partNorm.Length >= 6 ? partNorm.Substring(2, 4) : partNorm;
                string fkey = FilenameKey(FileName(777));
                string fprefix = fkey.Substring(0, Math.Min(14, fkey.Length));
                string mfr = Normalize(ManufacturerName((pid % ManufacturerCount) + 1));

                var plans = new Dictionary<string, object>();
                plans["exact_part_number"] = Explain(c,
                    "SELECT rowid FROM catalog_search WHERE part_key_norm=$p LIMIT 50",
                    cmd => cmd.Parameters.AddWithValue("$p", partNorm));
                plans["filename_prefix"] = Explain(c,
                    "SELECT rowid FROM catalog_search WHERE filename_key>=$f AND filename_key<$g LIMIT 50",
                    cmd => { cmd.Parameters.AddWithValue("$f", fprefix); cmd.Parameters.AddWithValue("$g", fprefix + "\uFFFF"); });
                plans["unicode61_fts_token"] = Explain(c,
                    "SELECT rowid FROM fts_u WHERE fts_u MATCH $q ORDER BY rank LIMIT 50",
                    cmd => cmd.Parameters.AddWithValue("$q", token));
                plans["trigram_fts_substring"] = Explain(c,
                    "SELECT rowid FROM fts_t WHERE fts_t MATCH $q LIMIT 50",
                    cmd => cmd.Parameters.AddWithValue("$q", EscapeFtsPhrase(substring)));
                plans["manufacturer_filter"] = Explain(c,
                    "SELECT rowid FROM catalog_search WHERE manufacturer_norm=$m LIMIT 50",
                    cmd => cmd.Parameters.AddWithValue("$m", mfr));
                result["query_plans"] = plans;
                foreach (var kv in plans)
                    Console.WriteLine("PLAN " + kv.Key + " " + Json.Serialize(kv.Value));

                // Ensure the CJK cases have indexed data (the synthetic profile is Vietnamese-only).
                Exec(c, @"INSERT OR REPLACE INTO catalog_search
                    (rowid,catalog_record_id,version_id,product_id,artifact_id,part_key,part_key_norm,filename,filename_key,
                     manufacturer_name,manufacturer_norm,title,title_norm,validation_level,availability,download_capable,is_withdrawn,updated_at)
                    VALUES(9000002,'cjk:1',9000002,9000002,1,'CJK-TEST','cjk-test','CJK.edz','@edz-file:cjk.edz',
                     'Synthetic','synthetic','電動機 test','電動機 test','SOURCE_ORIGINAL','AVAILABLE',1,0,'2026-12-12')");

                // 1-, 2- and 3-character substring queries (Unicode characters, Vietnamese and CJK).
                var shortTests = new List<Dictionary<string, object>>();
                var cases = new[]
                {
                    new { id = "vi_1char", input = "đ" },
                    new { id = "vi_2char", input = "Độ" },
                    new { id = "vi_3char", input = "Độn" },
                    new { id = "cjk_1char", input = "電" },
                    new { id = "cjk_2char", input = "電動" },
                    new { id = "cjk_3char", input = "電動機" }
                };
                foreach (var t in cases)
                {
                    string normalized = Normalize(t.input);
                    long hits = Count(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH $q",
                        ("$q", EscapeFtsPhrase(normalized)));
                    shortTests.Add(new Dictionary<string, object>
                    {
                        ["id"] = t.id,
                        ["input"] = t.input,
                        ["normalized"] = normalized,
                        ["unicode_chars"] = normalized.Length,
                        ["trigram_hits"] = hits,
                        ["supported_by_trigram"] = hits > 0
                    });
                }
                // Measured fallback for a 2-character term: contains scan.
                var likeSw = Stopwatch.StartNew();
                long likeHits = Count(c, "SELECT count(*) FROM catalog_search WHERE title_norm LIKE $q",
                    ("$q", "%" + Normalize("Độ") + "%"));
                likeSw.Stop();
                shortTests.Add(new Dictionary<string, object>
                {
                    ["id"] = "fallback_2char_contains",
                    ["sql"] = "SELECT count(*) FROM catalog_search WHERE title_norm LIKE '%do%'",
                    ["hits"] = likeHits,
                    ["ms"] = Math.Round(likeSw.Elapsed.TotalMilliseconds, 3),
                    ["note"] = "full scan fallback; not accelerated by trigram"
                });
                result["short_substring"] = shortTests;
                foreach (var t in shortTests) Console.WriteLine("SHORT " + Json.Serialize(t));

                // Valid punctuation/quoted input through parameter binding + phrase escaping.
                string punctPart = "ABC-123/XY_9.8 \"quoted\" (test)";
                Exec(c, @"INSERT OR REPLACE INTO catalog_search
                    (rowid,catalog_record_id,version_id,product_id,artifact_id,part_key,part_key_norm,filename,filename_key,
                     manufacturer_name,manufacturer_norm,title,title_norm,validation_level,availability,download_capable,is_withdrawn,updated_at)
                    VALUES(9000001,'punct:1',9000001,9000001,1,$pk,$pkn,$fn,$fk,$mn,$mnn,$t,$tn,'SOURCE_ORIGINAL','AVAILABLE',1,0,'2026-12-12')",
                    ("$pk", punctPart), ("$pkn", Normalize(punctPart)),
                    ("$fn", "Punct (test) [1].edz"), ("$fk", FilenameKey("Punct (test) [1].edz")),
                    ("$mn", "Hãng Thử Nghiệm"), ("$mnn", Normalize("Hãng Thử Nghiệm")),
                    ("$t", "Tiêu đề có \"nháy\" (và dấu)" ), ("$tn", Normalize("Tiêu đề có \"nháy\" (và dấu)")));
                long punctHits = Count(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH $q",
                    ("$q", EscapeFtsPhrase(punctPart)));
                result["punctuation_valid_case"] = new Dictionary<string, object>
                {
                    ["input"] = punctPart,
                    ["escaped"] = EscapeFtsPhrase(punctPart),
                    ["hits"] = punctHits,
                    ["pass"] = punctHits >= 1
                };
                Console.WriteLine("PUNCT " + Json.Serialize(result["punctuation_valid_case"]));

                // Rejected operator / injection-style inputs (raw vs escaped), canary intact.
                Exec(c, "CREATE TABLE IF NOT EXISTS canary(x TEXT)");
                Exec(c, "DELETE FROM canary");
                Exec(c, "INSERT INTO canary VALUES('alive')");
                var rejected = new List<Dictionary<string, object>>();
                foreach (string raw in new[] { "AND", "\"", "NEAR(", "part_key_norm:secret", "'; DROP TABLE canary; --" })
                {
                    var record = new Dictionary<string, object> { ["input"] = raw };
                    try
                    {
                        Count(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH $q", ("$q", raw));
                        record["raw_outcome"] = "accepted";
                    }
                    catch (Exception ex)
                    {
                        record["raw_outcome"] = "rejected: " + ex.GetType().Name + ": " + ex.Message;
                    }
                    try
                    {
                        Count(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH $q", ("$q", EscapeFtsPhrase(raw)));
                        record["escaped_outcome"] = "accepted";
                    }
                    catch (Exception ex)
                    {
                        record["escaped_outcome"] = "rejected: " + ex.GetType().Name + ": " + ex.Message;
                    }
                    record["canary_alive"] = Count(c, "SELECT count(*) FROM canary") == 1;
                    rejected.Add(record);
                }
                result["rejected_inputs"] = rejected;
                result["canary_alive_all"] = rejected.All(r => (bool)r["canary_alive"]);
                foreach (var t in rejected) Console.WriteLine("REJECT " + Json.Serialize(t));

                result["not_ready"] = new List<string>
                {
                    "FTS query escaping exists only in this test harness; the production Windows client does not implement or verify it. NOT READY for M3.",
                    "1- and 2-Unicode-character substring search is not accelerated by trigram; only a full-scan fallback was measured.",
                    "EPLAN add-in native-DLL resolution, x86/x64 loading, initialization/disposal and runtime lifecycle are not tested. M3 integration gate.",
                    "The Tool has no SQLite provider; no production integration is authorized.",
                    "3M EXPLAIN plans were not re-captured; plans here are sample-scale evidence."
                };
                Results["evidence"] = result;
            }
            WriteResults("evidence-results.json");
            return 0;
        }

        private static List<Dictionary<string, object>> Explain(SqliteConnection c, string sql, Action<SqliteCommand> bind)
        {
            var list = new List<Dictionary<string, object>>();
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "EXPLAIN QUERY PLAN " + sql;
                bind(cmd);
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        list.Add(new Dictionary<string, object>
                        {
                            ["id"] = r.GetValue(0),
                            ["parent"] = r.GetValue(1),
                            ["notused"] = r.GetValue(2),
                            ["detail"] = Convert.ToString(r.GetValue(3), CultureInfo.InvariantCulture)
                        });
                    }
                }
            }
            return list;
        }

        private static string EscapeFtsPhrase(string input)
        {
            return "\"" + (input ?? String.Empty).Replace("\"", "\"\"") + "\"";
        }

        private static long Count(SqliteConnection c, string sql, params (string, object)[] args)
        {
            return Convert.ToInt64(Scalar(c, sql, args), CultureInfo.InvariantCulture);
        }

        // ================================================================== query
        private static int Query(Dictionary<string, string> opt)
        {
            string db = Opt(opt, "db", "");
            string sql = Opt(opt, "sql", "");
            using (var c = Open(db))
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = sql;
                if (opt.ContainsKey("param")) cmd.Parameters.AddWithValue("$q", opt["param"]);
                int n = 0;
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        n++;
                        var values = new object[r.FieldCount];
                        r.GetValues(values);
                        Console.WriteLine(String.Join(" | ", values.Select(v => Convert.ToString(v, CultureInfo.InvariantCulture))));
                    }
                }
                Console.WriteLine("rows=" + n);
            }
            return 0;
        }

        // ==================================================================== all
        private static int All(Dictionary<string, string> opt)
        {
            string db = Path.Combine(_runDir, "catalog-" + _strategy + ".db");
            var sw = Stopwatch.StartNew();
            if (!File.Exists(db) || opt.ContainsKey("fresh")) CreateDatabase(db);
            Load(new Dictionary<string, string>(opt) { ["db"] = db });
            BuildIndexesAndFts(db);
            MeasureSizes(db, "indexed");
            Bench(new Dictionary<string, string>(opt) { ["db"] = db });
            Update(new Dictionary<string, string>(opt) { ["db"] = db });
            Concurrent(new Dictionary<string, string>(opt) { ["db"] = db });
            Integrity(db);
            Results["strategy"] = _strategy;
            Results["total_seconds"] = sw.Elapsed.TotalSeconds;
            Console.WriteLine("ALL_DONE strategy=" + _strategy + " seconds=" + sw.Elapsed.TotalSeconds.ToString("0.0"));
            WriteResults("m2-" + _strategy + "-results.json");
            return 0;
        }

        // =================================================================== load
        private static int Load(Dictionary<string, string> opt)
        {
            string db = Opt(opt, "db", Path.Combine(_runDir, "catalog-" + _strategy + ".db"));
            int target = Int(Opt(opt, "rows", ArtifactCount.ToString(CultureInfo.InvariantCulture)));
            _productLimit = Math.Max(1, (int)((long)target * ProductCount / ArtifactCount));
            var sw = Stopwatch.StartNew();
            using (var c = Open(db))
            {
                EnsureProgress(c);
                LoadManufacturers(c);
                LoadProducts(c, target);
                LoadArtifacts(c, target);
                LoadVersions(c, target);
                LoadLinks(c, target);
                LoadCatalogSearch(c, target);
            }
            Results["load_seconds"] = sw.Elapsed.TotalSeconds;
            Results["load_target_artifacts"] = target;
            Console.WriteLine("LOAD_DONE seconds=" + sw.Elapsed.TotalSeconds.ToString("0.0"));
            MeasureSizes(db, "loaded");
            WriteResults("load-" + _strategy + ".json");
            return 0;
        }

        private static void EnsureProgress(SqliteConnection c)
        {
            Exec(c, "CREATE TABLE IF NOT EXISTS load_progress(name TEXT PRIMARY KEY, rows_done INTEGER NOT NULL, updated_at TEXT NOT NULL)");
        }

        private static int Progress(SqliteConnection c, string table)
        {
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT rows_done FROM load_progress WHERE name=$n";
                cmd.Parameters.AddWithValue("$n", table);
                object v = cmd.ExecuteScalar();
                return v == null ? 0 : Convert.ToInt32(v, CultureInfo.InvariantCulture);
            }
        }

        private static void SetProgress(SqliteConnection c, string table, int rows)
        {
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "INSERT INTO load_progress(name,rows_done,updated_at) VALUES($n,$r,$t) " +
                                  "ON CONFLICT(name) DO UPDATE SET rows_done=excluded.rows_done, updated_at=excluded.updated_at";
                cmd.Parameters.AddWithValue("$n", table);
                cmd.Parameters.AddWithValue("$r", rows);
                cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("o"));
                cmd.ExecuteNonQuery();
            }
        }

        private static void LoadManufacturers(SqliteConnection c)
        {
            int done = Progress(c, "manufacturers");
            if (done >= ManufacturerCount) return;
            var sw = Stopwatch.StartNew();
            using (var tx = c.BeginTransaction())
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "INSERT OR REPLACE INTO manufacturers(manufacturer_id,name,name_norm) VALUES($i,$n,$m)";
                var pi = cmd.Parameters.Add("$i", SqliteType.Integer);
                var pn = cmd.Parameters.Add("$n", SqliteType.Text);
                var pm = cmd.Parameters.Add("$m", SqliteType.Text);
                for (int i = done; i < ManufacturerCount; i++)
                {
                    string name = ManufacturerName(i + 1);
                    pi.Value = i + 1; pn.Value = name; pm.Value = Normalize(name);
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            SetProgress(c, "manufacturers", ManufacturerCount);
            Console.WriteLine("manufacturers done " + sw.Elapsed.TotalSeconds.ToString("0.0") + "s");
        }

        private static void LoadProducts(SqliteConnection c, int target)
        {
            int count = Math.Max(1, (int)((long)target * ProductCount / ArtifactCount));
            int done = Progress(c, "products");
            if (done >= count) return;
            var sw = Stopwatch.StartNew();
            int batch = 20000;
            while (done < count)
            {
                int end = Math.Min(count, done + batch);
                using (var tx = c.BeginTransaction())
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = "INSERT OR REPLACE INTO products(product_id,part_key,part_key_norm,manufacturer_id,title,title_norm,ean) " +
                                      "VALUES($i,$p,$pn,$m,$t,$tn,$e)";
                    var pi = cmd.Parameters.Add("$i", SqliteType.Integer);
                    var pp = cmd.Parameters.Add("$p", SqliteType.Text);
                    var ppn = cmd.Parameters.Add("$pn", SqliteType.Text);
                    var pm = cmd.Parameters.Add("$m", SqliteType.Integer);
                    var pt = cmd.Parameters.Add("$t", SqliteType.Text);
                    var ptn = cmd.Parameters.Add("$tn", SqliteType.Text);
                    var pe = cmd.Parameters.Add("$e", SqliteType.Text);
                    for (int i = done; i < end; i++)
                    {
                        int id = i + 1;
                        string part = PartKey(id);
                        string title = Title(id);
                        pi.Value = id; pp.Value = part; ppn.Value = Normalize(part);
                        pm.Value = (id % ManufacturerCount) + 1; pt.Value = title; ptn.Value = Normalize(title);
                        pe.Value = id % 3 == 0 ? (object)DBNull.Value : Ean(id);
                        cmd.ExecuteNonQuery();
                    }
                    tx.Commit();
                }
                done = end;
                SetProgress(c, "products", done);
            }
            Console.WriteLine("products " + done + " done " + sw.Elapsed.TotalSeconds.ToString("0.0") + "s");
        }

        private static void LoadArtifacts(SqliteConnection c, int target)
        {
            int done = Progress(c, "artifacts");
            if (done >= target) return;
            var sw = Stopwatch.StartNew();
            int batch = 20000;
            while (done < target)
            {
                int end = Math.Min(target, done + batch);
                using (var tx = c.BeginTransaction())
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = "INSERT OR REPLACE INTO catalog_artifacts(artifact_id,publication_id,filename,filename_key,sha256,size_bytes,created_at) " +
                                      "VALUES($i,$p,$f,$fk,$s,$z,$d)";
                    var pi = cmd.Parameters.Add("$i", SqliteType.Integer);
                    var pp = cmd.Parameters.Add("$p", SqliteType.Text);
                    var pf = cmd.Parameters.Add("$f", SqliteType.Text);
                    var pfk = cmd.Parameters.Add("$fk", SqliteType.Text);
                    var ps = cmd.Parameters.Add("$s", SqliteType.Text);
                    var pz = cmd.Parameters.Add("$z", SqliteType.Integer);
                    var pd = cmd.Parameters.Add("$d", SqliteType.Text);
                    for (int i = done; i < end; i++)
                    {
                        int id = i + 1;
                        string fname = FileName(id);
                        pi.Value = id; pp.Value = "pub-" + id.ToString("x16"); pf.Value = fname;
                        pfk.Value = FilenameKey(fname); ps.Value = Sha256Hex(id);
                        pz.Value = 4096 + (id % 5000000); pd.Value = "2026-12-12";
                        cmd.ExecuteNonQuery();
                    }
                    tx.Commit();
                }
                done = end;
                SetProgress(c, "artifacts", done);
            }
            Console.WriteLine("artifacts " + done + " done " + sw.Elapsed.TotalSeconds.ToString("0.0") + "s");
        }

        private static void LoadVersions(SqliteConnection c, int target)
        {
            int done = Progress(c, "artifact_versions");
            if (done >= target) return;
            var sw = Stopwatch.StartNew();
            int batch = 20000;
            while (done < target)
            {
                int end = Math.Min(target, done + batch);
                using (var tx = c.BeginTransaction())
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = "INSERT OR REPLACE INTO artifact_versions(version_id,artifact_id,sha256,availability,validation_level,is_withdrawn,updated_at) " +
                                      "VALUES($i,$a,$s,$av,$v,$w,$d)";
                    var pi = cmd.Parameters.Add("$i", SqliteType.Integer);
                    var pa = cmd.Parameters.Add("$a", SqliteType.Integer);
                    var ps = cmd.Parameters.Add("$s", SqliteType.Text);
                    var pav = cmd.Parameters.Add("$av", SqliteType.Text);
                    var pv = cmd.Parameters.Add("$v", SqliteType.Text);
                    var pw = cmd.Parameters.Add("$w", SqliteType.Integer);
                    var pd = cmd.Parameters.Add("$d", SqliteType.Text);
                    for (int i = done; i < end; i++)
                    {
                        int id = i + 1;
                        pi.Value = id; pa.Value = id; ps.Value = Sha256Hex(id);
                        pav.Value = id % 10 == 0 ? "PENDING_CACHE" : "AVAILABLE";
                        pv.Value = id % 7 == 0 ? "STRUCTURAL_ONLY" : (id % 5 == 0 ? "EPLAN_APPROVED" : "SOURCE_ORIGINAL");
                        pw.Value = id % 97 == 0 ? 1 : 0; pd.Value = "2026-12-12";
                        cmd.ExecuteNonQuery();
                    }
                    tx.Commit();
                }
                done = end;
                SetProgress(c, "artifact_versions", done);
            }
            Console.WriteLine("versions " + done + " done " + sw.Elapsed.TotalSeconds.ToString("0.0") + "s");
        }

        private static void LoadLinks(SqliteConnection c, int target)
        {
            int done = Progress(c, "artifact_product_links"); // count of artifacts whose links are loaded
            if (done >= target) return;
            var sw = Stopwatch.StartNew();
            // Explicit scheme: for each artifact a, links = 1 + (a odd ? 1 : 0) -> 1.5 average = 4.5M for 3M.
            int batch = 20000;
            while (done < target)
            {
                int end = Math.Min(target, done + batch);
                using (var tx = c.BeginTransaction())
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = "INSERT OR IGNORE INTO artifact_product_links(artifact_id,product_id,relation_type) VALUES($a,$p,$r)";
                    var pa = cmd.Parameters.Add("$a", SqliteType.Integer);
                    var pp = cmd.Parameters.Add("$p", SqliteType.Integer);
                    var pr = cmd.Parameters.Add("$r", SqliteType.Text);
                    for (int a = done + 1; a <= end; a++)
                    {
                        int primary = LinkedProduct(a, 0);
                        pa.Value = a; pp.Value = primary; pr.Value = "PRIMARY";
                        cmd.ExecuteNonQuery();
                        if (a % 2 == 1)
                        {
                            pa.Value = a; pp.Value = LinkedProduct(a, 1); pr.Value = "RELATED";
                            cmd.ExecuteNonQuery();
                        }
                    }
                    tx.Commit();
                }
                done = end;
                SetProgress(c, "artifact_product_links", done);
            }
            Console.WriteLine("links " + done + " artifacts -> " + (done + done / 2) + " link rows in " + sw.Elapsed.TotalSeconds.ToString("0.0") + "s");
        }

        private static void LoadCatalogSearch(SqliteConnection c, int target)
        {
            int done = Progress(c, "catalog_search");
            if (done >= target) return;
            var sw = Stopwatch.StartNew();
            int batch = 10000;
            while (done < target)
            {
                int end = Math.Min(target, done + batch);
                using (var tx = c.BeginTransaction())
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = @"INSERT OR REPLACE INTO catalog_search
                        (catalog_record_id,version_id,product_id,artifact_id,part_key,part_key_norm,filename,filename_key,
                         manufacturer_name,manufacturer_norm,title,title_norm,validation_level,availability,download_capable,is_withdrawn,updated_at)
                        VALUES($id,$v,$p,$a,$pk,$pkn,$fn,$fk,$mn,$mnn,$t,$tn,$vl,$av,$dc,$w,$u)";
                    var p = new[] {
                        cmd.Parameters.Add("$id", SqliteType.Text), cmd.Parameters.Add("$v", SqliteType.Integer),
                        cmd.Parameters.Add("$p", SqliteType.Integer), cmd.Parameters.Add("$a", SqliteType.Integer),
                        cmd.Parameters.Add("$pk", SqliteType.Text), cmd.Parameters.Add("$pkn", SqliteType.Text),
                        cmd.Parameters.Add("$fn", SqliteType.Text), cmd.Parameters.Add("$fk", SqliteType.Text),
                        cmd.Parameters.Add("$mn", SqliteType.Text), cmd.Parameters.Add("$mnn", SqliteType.Text),
                        cmd.Parameters.Add("$t", SqliteType.Text), cmd.Parameters.Add("$tn", SqliteType.Text),
                        cmd.Parameters.Add("$vl", SqliteType.Text), cmd.Parameters.Add("$av", SqliteType.Text),
                        cmd.Parameters.Add("$dc", SqliteType.Integer), cmd.Parameters.Add("$w", SqliteType.Integer),
                        cmd.Parameters.Add("$u", SqliteType.Text)
                    };
                    for (int i = done; i < end; i++)
                    {
                        int a = i + 1;
                        int primary = LinkedProduct(a, 0);
                        string pk = PartKey(primary);
                        string title = Title(primary);
                        string mfr = ManufacturerName((primary % ManufacturerCount) + 1);
                        string fname = FileName(a);
                        p[0].Value = a + ":" + primary;
                        p[1].Value = a; p[2].Value = primary; p[3].Value = a;
                        p[4].Value = pk; p[5].Value = Normalize(pk);
                        p[6].Value = fname; p[7].Value = FilenameKey(fname);
                        p[8].Value = mfr; p[9].Value = Normalize(mfr);
                        p[10].Value = title; p[11].Value = Normalize(title);
                        p[12].Value = a % 7 == 0 ? "STRUCTURAL_ONLY" : (a % 5 == 0 ? "EPLAN_APPROVED" : "SOURCE_ORIGINAL");
                        p[13].Value = a % 10 == 0 ? "PENDING_CACHE" : "AVAILABLE";
                        p[14].Value = a % 10 == 0 ? 0 : 1;
                        p[15].Value = a % 97 == 0 ? 1 : 0;
                        p[16].Value = "2026-12-12";
                        cmd.ExecuteNonQuery();
                    }
                    tx.Commit();
                }
                done = end;
                SetProgress(c, "catalog_search", done);
            }
            Console.WriteLine("catalog_search " + done + " done " + sw.Elapsed.TotalSeconds.ToString("0.0") + "s");
        }

        // ============================================================== indexes/FTS
        private static void BuildIndexesAndFts(string db)
        {
            using (var c = Open(db))
            {
                var sw = Stopwatch.StartNew();
                string[] indexes =
                {
                    "CREATE INDEX IF NOT EXISTS idx_search_part_norm ON catalog_search(part_key_norm)",
                    "CREATE INDEX IF NOT EXISTS idx_search_filename_key ON catalog_search(filename_key)",
                    "CREATE INDEX IF NOT EXISTS idx_search_mfr_norm ON catalog_search(manufacturer_norm)",
                    "CREATE INDEX IF NOT EXISTS idx_search_flags ON catalog_search(validation_level, availability, is_withdrawn)",
                    "CREATE INDEX IF NOT EXISTS idx_search_updated ON catalog_search(updated_at, catalog_search_id)"
                };
                foreach (string sql in indexes) Exec(c, sql.Replace("catalog_search_id", "rowid"));
                Results["index_build_seconds"] = sw.Elapsed.TotalSeconds;
                Console.WriteLine("indexes built " + sw.Elapsed.TotalSeconds.ToString("0.0") + "s");

                if (_strategy == "S1" || _strategy == "S2") BuildFtsTable(c, "unicode");
                if (_strategy == "S1" || _strategy == "S3") BuildFtsTable(c, "trigram");
                Checkpoint(c);
            }
        }

        private static void BuildFtsTable(SqliteConnection c, string kind)
        {
            var sw = Stopwatch.StartNew();
            string table = kind == "unicode" ? "fts_u" : "fts_t";
            string columns = kind == "unicode"
                ? "part_key_norm,filename_key,manufacturer_norm,title_norm"
                : "part_key_norm,filename_key,title_norm";
            string create = kind == "unicode"
                ? "CREATE VIRTUAL TABLE fts_u USING fts5(part_key_norm,filename_key,manufacturer_norm,title_norm,content='catalog_search',content_rowid='rowid',tokenize='unicode61 remove_diacritics 2')"
                : "CREATE VIRTUAL TABLE fts_t USING fts5(part_key_norm,filename_key,title_norm,content='catalog_search',content_rowid='rowid',tokenize='trigram case_sensitive 0')";

            Exec(c, "DROP TRIGGER IF EXISTS " + table + "_ai");
            Exec(c, "DROP TRIGGER IF EXISTS " + table + "_ad");
            Exec(c, "DROP TRIGGER IF EXISTS " + table + "_au");
            bool exists = Count(c, "SELECT count(*) FROM sqlite_master WHERE name='" + table + "'") > 0;
            // External-content FTS count(*) reports the CONTENT table count even when the index is empty.
            // Use the FTS shadow docsize table to count what is actually indexed.
            if (exists && Count(c, "SELECT count(*) FROM " + table + "_docsize") != Count(c, "SELECT count(*) FROM catalog_search"))
                Exec(c, "DROP TABLE " + table);

            Exec(c, create.Replace("CREATE VIRTUAL TABLE ", "CREATE VIRTUAL TABLE IF NOT EXISTS "));
            if (Count(c, "SELECT count(*) FROM " + table + "_docsize") == 0)
                Exec(c, "INSERT INTO " + table + "(rowid," + columns + ") SELECT rowid," + columns + " FROM catalog_search");
            Exec(c, "INSERT INTO " + table + "(" + table + ") VALUES('optimize')");
            CreateTriggers(c, table, columns);
            Results["fts_" + kind + "_build_seconds"] = sw.Elapsed.TotalSeconds;
            Console.WriteLine("fts " + kind + " built " + sw.Elapsed.TotalSeconds.ToString("0.0") + "s");
        }

        private static void CreateTriggers(SqliteConnection c, string fts, string columns)
        {
            string[] cols = columns.Split(',');
            string colList = String.Join(",", cols);
            string newVals = String.Join(",", cols.Select(x => "new." + x));
            string oldVals = String.Join(",", cols.Select(x => "old." + x));
            Exec(c, "CREATE TRIGGER IF NOT EXISTS " + fts + "_ai AFTER INSERT ON catalog_search BEGIN " +
                    "INSERT INTO " + fts + "(rowid," + colList + ") VALUES(new.rowid," + newVals + "); END");
            Exec(c, "CREATE TRIGGER IF NOT EXISTS " + fts + "_ad AFTER DELETE ON catalog_search BEGIN " +
                    "INSERT INTO " + fts + "(" + fts + ",rowid," + colList + ") VALUES('delete',old.rowid," + oldVals + "); END");
            Exec(c, "CREATE TRIGGER IF NOT EXISTS " + fts + "_au AFTER UPDATE ON catalog_search BEGIN " +
                    "INSERT INTO " + fts + "(" + fts + ",rowid," + colList + ") VALUES('delete',old.rowid," + oldVals + "); " +
                    "INSERT INTO " + fts + "(rowid," + colList + ") VALUES(new.rowid," + newVals + "); END");
        }

        // =================================================================== bench
        private static int Bench(Dictionary<string, string> opt)
        {
            string db = Opt(opt, "db", Path.Combine(_runDir, "catalog-" + _strategy + ".db"));
            int iterations = Int(Opt(opt, "iterations", "100"));
            using (var c = Open(db))
            {
                var b = new Dictionary<string, object>();
                // Cold connection (OS file cache is NOT flushed; documented).
                SqliteConnection.ClearAllPools();
                var cold = Stopwatch.StartNew();
                using (var c2 = Open(db)) { Scalar(c2, "SELECT count(*) FROM catalog_search WHERE part_key_norm=$p", ("$p", Normalize(PartKey(12345)))); }
                b["cold_open_first_query_ms"] = cold.Elapsed.TotalMilliseconds;

                int pid = 12345;
                string part = PartKey(pid);
                string partNorm = Normalize(part);
                string prefix = partNorm.Substring(0, Math.Min(8, partNorm.Length));
                string token = partNorm.Split(new[] { ' ', '-', '_', '.' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? partNorm;
                string substring = partNorm.Length >= 6 ? partNorm.Substring(2, 4) : partNorm;
                string fname = FileName(777);
                string fkey = FilenameKey(fname);
                string mfr = Normalize(ManufacturerName((pid % ManufacturerCount) + 1));
                string title = Title(pid);
                string titleNorm = Normalize(title);
                string titleNoDia = titleNorm;
                string titleMixed = title.ToUpperInvariant();

                b["exact_part_number"] = Measure(c, "SELECT rowid FROM catalog_search WHERE part_key_norm=$p LIMIT 50", cmd => cmd.Parameters.AddWithValue("$p", partNorm), iterations);
                b["prefix_part_number_range"] = Measure(c, "SELECT rowid FROM catalog_search WHERE part_key_norm>=$p AND part_key_norm<$q LIMIT 50", cmd => { cmd.Parameters.AddWithValue("$p", prefix); cmd.Parameters.AddWithValue("$q", prefix + "\uFFFF"); }, iterations);
                b["filename_exact"] = Measure(c, "SELECT rowid FROM catalog_search WHERE filename_key=$f LIMIT 50", cmd => cmd.Parameters.AddWithValue("$f", fkey), iterations);
                b["manufacturer_filter"] = Measure(c, "SELECT rowid FROM catalog_search WHERE manufacturer_norm=$m AND is_withdrawn=0 LIMIT 50", cmd => cmd.Parameters.AddWithValue("$m", mfr), iterations);
                b["vietnamese_diacritics"] = Measure(c, "SELECT rowid FROM catalog_search WHERE title_norm=$t LIMIT 50", cmd => cmd.Parameters.AddWithValue("$t", titleNorm), iterations);
                b["vietnamese_no_diacritics"] = Measure(c, "SELECT rowid FROM catalog_search WHERE title_norm=$t LIMIT 50", cmd => cmd.Parameters.AddWithValue("$t", titleNoDia), iterations);
                b["vietnamese_mixed_case"] = Measure(c, "SELECT rowid FROM catalog_search WHERE title_norm=$t LIMIT 50", cmd => cmd.Parameters.AddWithValue("$t", Normalize(titleMixed)), iterations);

                if (_strategy == "S1" || _strategy == "S2")
                {
                    b["fts_token"] = Measure(c, "SELECT rowid FROM fts_u WHERE fts_u MATCH $q ORDER BY rank LIMIT 50", cmd => cmd.Parameters.AddWithValue("$q", token), iterations);
                    b["fts_prefix"] = Measure(c, "SELECT rowid FROM fts_u WHERE fts_u MATCH $q ORDER BY rank LIMIT 50", cmd => cmd.Parameters.AddWithValue("$q", token + "*"), iterations);
                    b["fts_token_no_rank"] = Measure(c, "SELECT rowid FROM fts_u WHERE fts_u MATCH $q LIMIT 50", cmd => cmd.Parameters.AddWithValue("$q", token), iterations);
                    b["fts_prefix_no_rank"] = Measure(c, "SELECT rowid FROM fts_u WHERE fts_u MATCH $q LIMIT 50", cmd => cmd.Parameters.AddWithValue("$q", token + "*"), iterations);
                    b["fts_multi_field"] = Measure(c, "SELECT rowid FROM fts_u WHERE fts_u MATCH $q ORDER BY rank LIMIT 50", cmd => cmd.Parameters.AddWithValue("$q", "{part_key_norm title_norm} : " + token), iterations);
                    b["fts_pagination_offset_10000"] = Measure(c, "SELECT rowid FROM fts_u WHERE fts_u MATCH $q ORDER BY rank LIMIT 50 OFFSET 10000", cmd => cmd.Parameters.AddWithValue("$q", token), Math.Max(10, iterations / 5));
                }
                else b["fts_token"] = "NOT SUPPORTED (trigram strategy)";

                if (_strategy == "S1" || _strategy == "S3")
                {
                    b["fts_substring"] = Measure(c, "SELECT rowid FROM fts_t WHERE fts_t MATCH $q ORDER BY rank LIMIT 50", cmd => cmd.Parameters.AddWithValue("$q", "\"" + substring + "\""), iterations);
                    b["fts_prefix_substring"] = Measure(c, "SELECT rowid FROM fts_t WHERE fts_t MATCH $q ORDER BY rank LIMIT 50", cmd => cmd.Parameters.AddWithValue("$q", "\"" + prefix + "\""), iterations);
                }
                else b["fts_substring"] = "NOT SUPPORTED (unicode61 strategy)";

                b["pagination_offset_0"] = b["exact_part_number"];
                b["pagination_offset_1000"] = Measure(c, "SELECT rowid FROM catalog_search WHERE part_key_norm>=$p ORDER BY part_key_norm LIMIT 50 OFFSET 1000", cmd => cmd.Parameters.AddWithValue("$p", prefix), Math.Max(10, iterations / 5));

                b["safety"] = Safety(c);
                b["counts"] = new Dictionary<string, object>
                {
                    ["catalog_rows"] = Count(c, "SELECT count(*) FROM catalog_search"),
                    ["products"] = Count(c, "SELECT count(*) FROM products"),
                    ["artifacts"] = Count(c, "SELECT count(*) FROM catalog_artifacts"),
                    ["links"] = Count(c, "SELECT count(*) FROM artifact_product_links"),
                    ["manufacturers"] = Count(c, "SELECT count(*) FROM manufacturers"),
                    ["fts_u_indexed"] = _strategy == "S3" ? 0 : Count(c, "SELECT count(*) FROM fts_u_docsize"),
                    ["fts_t_indexed"] = _strategy == "S2" ? 0 : Count(c, "SELECT count(*) FROM fts_t_docsize")
                };
                b["peak_working_set_mb"] = Process.GetCurrentProcess().PeakWorkingSet64 / 1024.0 / 1024.0;
                Results["bench"] = b;
                Console.WriteLine("BENCH exact_p50=" + P50(b["exact_part_number"]) + "ms fts_token_p50=" + P50(b["fts_token"]) + "ms substring_p50=" + P50(b["fts_substring"]) + "ms");
            }
            WriteResults("bench-" + _strategy + ".json");
            return 0;
        }

        private static Dictionary<string, object> Safety(SqliteConnection c)
        {
            Exec(c, "CREATE TABLE IF NOT EXISTS canary(x TEXT)");
            Exec(c, "DELETE FROM canary");
            Exec(c, "INSERT INTO canary VALUES('alive')");
            string[] bad = { "\"", "AND", "OR", "NOT", "NEAR(", "*", "^", "part:foo", "'; DROP TABLE canary; --", "x')) UNION SELECT 1; DROP TABLE canary; --" };
            bool intact = true;
            int rejected = 0;
            string fts = _strategy == "S3" ? "fts_t" : "fts_u";
            foreach (string input in bad)
            {
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = "SELECT rowid FROM " + fts + " WHERE " + fts + " MATCH $q LIMIT 5";
                    cmd.Parameters.AddWithValue("$q", input);
                    try { cmd.ExecuteScalar(); } catch (SqliteException) { rejected++; }
                }
                intact &= Count(c, "SELECT count(*) FROM canary") == 1;
            }
            return new Dictionary<string, object>
            {
                ["parameter_binding_used"] = true,
                ["adversarial_inputs"] = bad.Length,
                ["fts_rejected"] = rejected,
                ["structure_intact"] = intact,
                ["note"] = "SQL parameterization prevents SQL structure changes; FTS5 still parses the value as a query expression, so escaping is required separately."
            };
        }

        private static Dictionary<string, object> Measure(SqliteConnection c, string sql, Action<SqliteCommand> bind, int iterations)
        {
            for (int i = 0; i < 10; i++) Run(c, sql, bind);
            var times = new List<double>(iterations);
            long lastRows = 0;
            for (int i = 0; i < iterations; i++)
            {
                var sw = Stopwatch.StartNew();
                lastRows = Run(c, sql, bind);
                sw.Stop();
                times.Add(sw.Elapsed.TotalMilliseconds);
            }
            times.Sort();
            return new Dictionary<string, object>
            {
                ["iterations"] = iterations,
                ["rows_sampled"] = lastRows,
                ["p50_ms"] = Percentile(times, 50),
                ["p95_ms"] = Percentile(times, 95),
                ["p99_ms"] = Percentile(times, 99),
                ["min_ms"] = times[0],
                ["max_ms"] = times[times.Count - 1]
            };
        }

        private static long Run(SqliteConnection c, string sql, Action<SqliteCommand> bind)
        {
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = sql;
                bind(cmd);
                using (var r = cmd.ExecuteReader())
                {
                    long n = 0;
                    while (r.Read()) n++;
                    return n;
                }
            }
        }

        private static object Percentile(List<double> sorted, int p)
        {
            if (sorted.Count == 0) return null;
            int rank = (int)Math.Ceiling(p / 100.0 * sorted.Count) - 1;
            return Math.Round(sorted[Math.Max(0, Math.Min(sorted.Count - 1, rank))], 3);
        }

        private static string P50(object metric)
        {
            var d = metric as Dictionary<string, object>;
            return d == null ? "-" : Convert.ToString(d["p50_ms"], CultureInfo.InvariantCulture);
        }

        // ================================================================== update
        private static int Update(Dictionary<string, string> opt)
        {
            string db = Opt(opt, "db", Path.Combine(_runDir, "catalog-" + _strategy + ".db"));
            int n = Int(Opt(opt, "rows", "30000"));
            int third = Math.Max(1, n / 3);
            using (var c = Open(db))
            {
                Checkpoint(c);
                long sizeBefore = DbBytes(db);
                var phases = new Dictionary<string, object>();

                // 1) New catalog rows; FTS triggers are active, so this measures incremental write cost.
                var sw = Stopwatch.StartNew();
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = @"INSERT OR REPLACE INTO catalog_search
                        (catalog_record_id,version_id,product_id,artifact_id,part_key,part_key_norm,filename,filename_key,
                         manufacturer_name,manufacturer_norm,title,title_norm,validation_level,availability,download_capable,is_withdrawn,updated_at)
                        VALUES($id,$v,$p,$a,$pk,$pkn,$fn,$fk,$mn,$mnn,$t,$tn,$vl,$av,$dc,$w,$u)";
                    var pId = cmd.Parameters.Add("$id", SqliteType.Text);
                    var pV = cmd.Parameters.Add("$v", SqliteType.Integer);
                    var pP = cmd.Parameters.Add("$p", SqliteType.Integer);
                    var pA = cmd.Parameters.Add("$a", SqliteType.Integer);
                    var pPk = cmd.Parameters.Add("$pk", SqliteType.Text);
                    var pPkn = cmd.Parameters.Add("$pkn", SqliteType.Text);
                    var pFn = cmd.Parameters.Add("$fn", SqliteType.Text);
                    var pFk = cmd.Parameters.Add("$fk", SqliteType.Text);
                    var pMn = cmd.Parameters.Add("$mn", SqliteType.Text);
                    var pMnn = cmd.Parameters.Add("$mnn", SqliteType.Text);
                    var pT = cmd.Parameters.Add("$t", SqliteType.Text);
                    var pTn = cmd.Parameters.Add("$tn", SqliteType.Text);
                    var pVl = cmd.Parameters.Add("$vl", SqliteType.Text);
                    var pAv = cmd.Parameters.Add("$av", SqliteType.Text);
                    var pDc = cmd.Parameters.Add("$dc", SqliteType.Integer);
                    var pW = cmd.Parameters.Add("$w", SqliteType.Integer);
                    var pU = cmd.Parameters.Add("$u", SqliteType.Text);
                    for (int done = 0; done < third; done += 1000)
                    {
                        using (var tx = c.BeginTransaction())
                        {
                            cmd.Transaction = tx;
                            for (int i = done; i < Math.Min(third, done + 1000); i++)
                            {
                                long id = 4000000 + i;
                                int product = (int)(id % _productLimit) + 1;
                                pId.Value = "upd:" + id;
                                pV.Value = id;
                                pP.Value = product;
                                pA.Value = (int)(id % ArtifactCount) + 1;
                                pPk.Value = PartKey(product);
                                pPkn.Value = Normalize(PartKey(product));
                                pFn.Value = "UPD_" + id + ".edz";
                                pFk.Value = FilenameKey("UPD_" + id + ".edz");
                                pMn.Value = ManufacturerName((int)(id % ManufacturerCount) + 1);
                                pMnn.Value = Normalize(ManufacturerName((int)(id % ManufacturerCount) + 1));
                                pT.Value = "Cập nhật " + id;
                                pTn.Value = Normalize("Cập nhật " + id);
                                pVl.Value = "SOURCE_ORIGINAL";
                                pAv.Value = "AVAILABLE";
                                pDc.Value = 1;
                                pW.Value = 0;
                                pU.Value = "2026-12-12";
                                cmd.ExecuteNonQuery();
                            }
                            tx.Commit();
                        }
                    }
                }
                phases["insert_seconds"] = Math.Round(sw.Elapsed.TotalSeconds, 3);

                // 2) Metadata update through the FTS update trigger.
                sw.Restart();
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = "UPDATE catalog_search SET title=$t,title_norm=$tn WHERE rowid=$id";
                    var pT = cmd.Parameters.Add("$t", SqliteType.Text);
                    var pTn = cmd.Parameters.Add("$tn", SqliteType.Text);
                    var pId = cmd.Parameters.Add("$id", SqliteType.Integer);
                    for (int done = 0; done < third; done += 1000)
                    {
                        using (var tx = c.BeginTransaction())
                        {
                            cmd.Transaction = tx;
                            for (int i = done; i < Math.Min(third, done + 1000); i++)
                            {
                                pT.Value = "Đã cập nhật " + i;
                                pTn.Value = Normalize("Đã cập nhật " + i);
                                pId.Value = (i % 1000000) + 1;
                                cmd.ExecuteNonQuery();
                            }
                            tx.Commit();
                        }
                    }
                }
                phases["metadata_update_seconds"] = Math.Round(sw.Elapsed.TotalSeconds, 3);

                // 3) Tombstone (soft withdraw).
                sw.Restart();
                using (var cmd = c.CreateCommand())
                {
                    cmd.CommandText = "UPDATE catalog_search SET is_withdrawn=1 WHERE rowid=$id";
                    var pId = cmd.Parameters.Add("$id", SqliteType.Integer);
                    for (int done = 0; done < third; done += 1000)
                    {
                        using (var tx = c.BeginTransaction())
                        {
                            cmd.Transaction = tx;
                            for (int i = done; i < Math.Min(third, done + 1000); i++)
                            {
                                pId.Value = (i % 1000000) + 1;
                                cmd.ExecuteNonQuery();
                            }
                            tx.Commit();
                        }
                    }
                }
                phases["tombstone_seconds"] = Math.Round(sw.Elapsed.TotalSeconds, 3);

                Checkpoint(c);
                long sizeAfter = DbBytes(db);
                Results["update"] = new Dictionary<string, object>
                {
                    ["rows"] = n,
                    ["phases"] = phases,
                    ["db_bytes_before"] = sizeBefore,
                    ["db_bytes_after"] = sizeAfter,
                    ["growth_ratio"] = sizeBefore == 0 ? 0 : Math.Round((double)(sizeAfter - sizeBefore) / sizeBefore, 6),
                    ["write_amplification_note"] = "growth_ratio is final file growth / previous size; WAL churn is not included."
                };
            }
            WriteResults("update-" + _strategy + ".json");
            return 0;
        }

        // ============================================================== concurrent
        private static int Concurrent(Dictionary<string, string> opt)
        {
            string db = Opt(opt, "db", Path.Combine(_runDir, "catalog-" + _strategy + ".db"));
            var gate = new object();
            var readTimes = new List<double>();
            var errors = new Dictionary<string, int>();
            Action<string> addError = message =>
            {
                lock (gate)
                {
                    string key = message.Length > 180 ? message.Substring(0, 180) : message;
                    errors[key] = errors.ContainsKey(key) ? errors[key] + 1 : 1;
                }
            };
            var stop = new ManualResetEventSlim(false);
            var readers = new List<Thread>();
            for (int t = 0; t < 4; t++)
            {
                int tid = t;
                var th = new Thread(() =>
                {
                    using (var c = Open(db))
                    {
                        while (!stop.IsSet)
                        {
                            try
                            {
                                var sw = Stopwatch.StartNew();
                                Run(c, "SELECT rowid FROM catalog_search WHERE part_key_norm>=$p LIMIT 20",
                                    cmd => cmd.Parameters.AddWithValue("$p", Normalize(PartKey(1000 + (tid * 37) + Environment.TickCount % 100))));
                                sw.Stop();
                                lock (gate) readTimes.Add(sw.Elapsed.TotalMilliseconds);
                            }
                            catch (Exception ex) { addError("reader: " + ex.GetType().Name + ": " + ex.Message); }
                        }
                    }
                });
                th.IsBackground = true; th.Start(); readers.Add(th);
            }
            int written = 0;
            using (var w = Open(db))
            using (var cmd = w.CreateCommand())
            {
                cmd.CommandText = "UPDATE catalog_search SET title_norm=$t WHERE rowid=$id";
                cmd.Parameters.Add("$t", SqliteType.Text);
                cmd.Parameters.Add("$id", SqliteType.Integer);
                var sw = Stopwatch.StartNew();
                while (written < 20000 && sw.Elapsed.TotalSeconds < 10)
                {
                    using (var tx = w.BeginTransaction())
                    {
                        cmd.Transaction = tx;
                        for (int i = 0; i < 1000 && written < 20000; i++)
                        {
                            cmd.Parameters["$t"].Value = "concurrent " + written;
                            cmd.Parameters["$id"].Value = (written % 1000000) + 1;
                            try { cmd.ExecuteNonQuery(); written++; }
                            catch (Exception ex) { addError("writer: " + ex.GetType().Name + ": " + ex.Message); }
                        }
                        try { tx.Commit(); } catch (Exception ex) { addError("commit: " + ex.GetType().Name + ": " + ex.Message); }
                    }
                }
            }
            stop.Set();
            foreach (var th in readers) th.Join(5000);
            readTimes.Sort();
            Results["concurrent"] = new Dictionary<string, object>
            {
                ["readers"] = 4,
                ["writes_done"] = written,
                ["errors_by_message"] = errors,
                ["reads"] = readTimes.Count,
                ["read_p50_ms"] = Percentile(readTimes, 50),
                ["read_p95_ms"] = Percentile(readTimes, 95),
                ["read_p99_ms"] = Percentile(readTimes, 99)
            };
            WriteResults("concurrent-" + _strategy + ".json");
            return 0;
        }

        // ============================================================= resume test
        private static int ResumeTest(Dictionary<string, string> opt)
        {
            string db = Path.Combine(_runDir, "resume.db");
            TryDelete(db); TryDelete(db + "-wal"); TryDelete(db + "-shm");
            string marker = Path.Combine(_runDir, "resume-marker.txt");
            TryDelete(marker);
            using (var c = Open(db)) CreateBaseSchema(c);
            string exe = Process.GetCurrentProcess().MainModule.FileName;
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = "load-child \"" + db + "\" 200000 \"" + marker + "\"",
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            bool killed = false; int markersAtKill = 0;
            using (var p = Process.Start(psi))
            {
                var sw = Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < 120000)
                {
                    if (File.Exists(marker))
                    {
                        int lines = File.ReadAllLines(marker).Length;
                        if (lines >= 2) { markersAtKill = lines; p.Kill(); killed = true; break; }
                    }
                    Thread.Sleep(100);
                }
                p.WaitForExit(15000);
            }
            using (var c = Open(db))
            {
                string integrity = Text(c, "PRAGMA integrity_check");
                int rowsAfterKill = Count(c, "SELECT count(*) FROM products");
                using (var tx = c.BeginTransaction()) { tx.Commit(); }
                const int resumeTargetArtifacts = 400000;
                int expectedProducts = (int)((long)resumeTargetArtifacts * ProductCount / ArtifactCount);
                Results["resume"] = new Dictionary<string, object>
                {
                    ["killed"] = killed, ["markers_at_kill"] = markersAtKill,
                    ["rows_after_kill"] = rowsAfterKill,
                    ["integrity_after_kill"] = integrity,
                    ["pass"] = killed && integrity == "ok" && rowsAfterKill > 0 && rowsAfterKill < expectedProducts
                };
                Console.WriteLine("RESUME killed=" + killed + " markers=" + markersAtKill + " rows=" + rowsAfterKill + " integrity=" + integrity);
                // Resume to completion.
                LoadProducts(c, resumeTargetArtifacts);
                int final = Count(c, "SELECT count(*) FROM products");
                ((Dictionary<string, object>)Results["resume"])["final_products"] = final;
                ((Dictionary<string, object>)Results["resume"])["expected_products"] = expectedProducts;
                ((Dictionary<string, object>)Results["resume"])["resume_pass"] = final == expectedProducts;
                Console.WriteLine("RESUME final_products=" + final);
            }
            WriteResults("resume-" + _strategy + ".json");
            return 0;
        }

        private static int LoadChild(string db, int limit, string marker)
        {
            using (var c = Open(db))
            {
                CreateBaseSchema(c);
                EnsureProgress(c);
                int done = Progress(c, "products");
                int batch = 20000;
                while (done < limit)
                {
                    int end = Math.Min(limit, done + batch);
                    using (var tx = c.BeginTransaction())
                    using (var cmd = c.CreateCommand())
                    {
                        cmd.CommandText = "INSERT OR REPLACE INTO products(product_id,part_key,part_key_norm,manufacturer_id,title,title_norm,ean) VALUES($i,$p,$pn,$m,$t,$tn,$e)";
                        var pi = cmd.Parameters.Add("$i", SqliteType.Integer);
                        var pp = cmd.Parameters.Add("$p", SqliteType.Text);
                        var ppn = cmd.Parameters.Add("$pn", SqliteType.Text);
                        var pm = cmd.Parameters.Add("$m", SqliteType.Integer);
                        var pt = cmd.Parameters.Add("$t", SqliteType.Text);
                        var ptn = cmd.Parameters.Add("$tn", SqliteType.Text);
                        var pe = cmd.Parameters.Add("$e", SqliteType.Text);
                        for (int i = done; i < end; i++)
                        {
                            int id = i + 1;
                            pi.Value = id; pp.Value = PartKey(id); ppn.Value = Normalize(PartKey(id));
                            pm.Value = (id % ManufacturerCount) + 1; pt.Value = Title(id); ptn.Value = Normalize(Title(id));
                            pe.Value = Ean(id);
                            cmd.ExecuteNonQuery();
                        }
                        tx.Commit();
                    }
                    done = end;
                    SetProgress(c, "products", done);
                    File.AppendAllText(marker, done + "\n");
                }
            }
            return 0;
        }

        // =================================================================== schema
        private static void CreateDatabase(string db)
        {
            TryDelete(db); TryDelete(db + "-wal"); TryDelete(db + "-shm");
            using (var c = Open(db)) CreateBaseSchema(c);
        }

        private static void CreateBaseSchema(SqliteConnection c)
        {
            string[] ddl =
            {
                "CREATE TABLE IF NOT EXISTS manufacturers(manufacturer_id INTEGER PRIMARY KEY, name TEXT NOT NULL, name_norm TEXT NOT NULL)",
                "CREATE TABLE IF NOT EXISTS products(product_id INTEGER PRIMARY KEY, part_key TEXT NOT NULL, part_key_norm TEXT NOT NULL, manufacturer_id INTEGER, title TEXT, title_norm TEXT, ean TEXT)",
                "CREATE TABLE IF NOT EXISTS catalog_artifacts(artifact_id INTEGER PRIMARY KEY, publication_id TEXT NOT NULL, filename TEXT NOT NULL, filename_key TEXT NOT NULL, sha256 TEXT NOT NULL, size_bytes INTEGER NOT NULL, created_at TEXT NOT NULL)",
                "CREATE TABLE IF NOT EXISTS artifact_versions(version_id INTEGER PRIMARY KEY, artifact_id INTEGER NOT NULL, sha256 TEXT NOT NULL, availability TEXT NOT NULL, validation_level TEXT NOT NULL, is_withdrawn INTEGER NOT NULL DEFAULT 0, updated_at TEXT NOT NULL, FOREIGN KEY(artifact_id) REFERENCES catalog_artifacts(artifact_id))",
                "CREATE TABLE IF NOT EXISTS artifact_product_links(artifact_id INTEGER NOT NULL, product_id INTEGER NOT NULL, relation_type TEXT NOT NULL CHECK(relation_type IN ('PRIMARY','RELATED')), PRIMARY KEY(artifact_id,product_id,relation_type), FOREIGN KEY(artifact_id) REFERENCES catalog_artifacts(artifact_id), FOREIGN KEY(product_id) REFERENCES products(product_id))",
                @"CREATE TABLE IF NOT EXISTS catalog_search(
                    rowid INTEGER PRIMARY KEY,
                    catalog_record_id TEXT NOT NULL UNIQUE,
                    version_id INTEGER NOT NULL,
                    product_id INTEGER NOT NULL,
                    artifact_id INTEGER NOT NULL,
                    part_key TEXT NOT NULL,
                    part_key_norm TEXT NOT NULL,
                    filename TEXT NOT NULL,
                    filename_key TEXT NOT NULL,
                    manufacturer_name TEXT NOT NULL,
                    manufacturer_norm TEXT NOT NULL,
                    title TEXT NOT NULL,
                    title_norm TEXT NOT NULL,
                    validation_level TEXT NOT NULL,
                    availability TEXT NOT NULL,
                    download_capable INTEGER NOT NULL DEFAULT 0,
                    is_withdrawn INTEGER NOT NULL DEFAULT 0,
                    updated_at TEXT NOT NULL)",
                "CREATE TABLE IF NOT EXISTS sync_state(key TEXT PRIMARY KEY, value TEXT NOT NULL)",
                "CREATE TABLE IF NOT EXISTS download_history(id INTEGER PRIMARY KEY AUTOINCREMENT, version_id INTEGER NOT NULL, sha256 TEXT NOT NULL, status TEXT NOT NULL, authorization_id TEXT NOT NULL DEFAULT '', requested_at TEXT NOT NULL)"
            };
            foreach (string sql in ddl) Exec(c, sql);
            Exec(c, "PRAGMA journal_mode=WAL");
        }

        // ================================================================== helpers
        private static SqliteConnection Open(string path)
        {
            var cs = new SqliteConnectionStringBuilder { DataSource = path, Pooling = true }.ToString();
            var c = new SqliteConnection(cs);
            c.Open();
            Exec(c, "PRAGMA journal_mode=WAL");
            Exec(c, "PRAGMA synchronous=NORMAL");
            Exec(c, "PRAGMA temp_store=MEMORY");
            Exec(c, "PRAGMA cache_size=-65536");
            Exec(c, "PRAGMA busy_timeout=5000");
            return c;
        }

        private static void Exec(SqliteConnection c, string sql)
        {
            using (var cmd = c.CreateCommand()) { cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
        }

        private static void Exec(SqliteConnection c, string sql, params (string, object)[] args)
        {
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = sql;
                foreach (var a in args) cmd.Parameters.AddWithValue(a.Item1, a.Item2 ?? DBNull.Value);
                cmd.ExecuteNonQuery();
            }
        }

        private static bool TryExec(SqliteConnection c, string sql)
        {
            try { Exec(c, sql); return true; } catch { return false; }
        }

        private static object Scalar(SqliteConnection c, string sql, params (string, object)[] args)
        {
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = sql;
                foreach (var a in args) cmd.Parameters.AddWithValue(a.Item1, a.Item2 ?? DBNull.Value);
                object v = cmd.ExecuteScalar();
                return v == null || v == DBNull.Value ? "" : v;
            }
        }

        private static string Text(SqliteConnection c, string sql) { return Convert.ToString(Scalar(c, sql), CultureInfo.InvariantCulture); }
        private static int Count(SqliteConnection c, string sql) { return Convert.ToInt32(Scalar(c, sql), CultureInfo.InvariantCulture); }

        private static List<string> Strings(SqliteConnection c, string sql)
        {
            var list = new List<string>();
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = sql;
                using (var r = cmd.ExecuteReader()) while (r.Read()) list.Add(Convert.ToString(r.GetValue(0), CultureInfo.InvariantCulture));
            }
            return list;
        }

        private static void Checkpoint(SqliteConnection c)
        {
            try { Scalar(c, "PRAGMA wal_checkpoint(TRUNCATE)"); } catch { }
        }

        private static long DbBytes(string db)
        {
            long total = 0;
            foreach (string f in new[] { db, db + "-wal" })
                if (File.Exists(f)) total += new FileInfo(f).Length;
            return total;
        }

        private static void MeasureSizes(string db, string stage)
        {
            using (var c = Open(db))
            {
                Checkpoint(c);
                var sizes = new Dictionary<string, object>
                {
                    ["stage"] = stage,
                    ["db_file_bytes"] = new FileInfo(db).Length,
                    ["page_count"] = Scalar(c, "PRAGMA page_count"),
                    ["page_size"] = Scalar(c, "PRAGMA page_size"),
                    ["catalog_rows"] = Count(c, "SELECT count(*) FROM catalog_search"),
                    ["products"] = Count(c, "SELECT count(*) FROM products"),
                    ["artifacts"] = Count(c, "SELECT count(*) FROM catalog_artifacts"),
                    ["links"] = Count(c, "SELECT count(*) FROM artifact_product_links")
                };
                if (!Results.ContainsKey("sizes")) Results["sizes"] = new List<object>();
                ((List<object>)Results["sizes"]).Add(sizes);
                Console.WriteLine("SIZE " + stage + " db=" + sizes["db_file_bytes"] + " pages=" + sizes["page_count"]);
            }
        }

        private static void Integrity(string db)
        {
            using (var c = Open(db))
            {
                string ok = Text(c, "PRAGMA integrity_check");
                var fts = new List<string>();
                if (_strategy == "S1" || _strategy == "S2") { try { Exec(c, "INSERT INTO fts_u(fts_u) VALUES('integrity-check')"); fts.Add("u:OK"); } catch (Exception e) { fts.Add("u:FAIL " + e.Message); } }
                if (_strategy == "S1" || _strategy == "S3") { try { Exec(c, "INSERT INTO fts_t(fts_t) VALUES('integrity-check')"); fts.Add("t:OK"); } catch (Exception e) { fts.Add("t:FAIL " + e.Message); } }
                Results["integrity"] = new Dictionary<string, object> { ["db"] = ok, ["fts"] = fts };
                Console.WriteLine("INTEGRITY db=" + ok + " fts=" + String.Join(",", fts));
            }
        }

        // ============================================================ data profile
        private sealed class SplitMix64
        {
            private ulong _state;
            public SplitMix64(ulong seed) { _state = seed; }
            public ulong Next()
            {
                _state += 0x9E3779B97F4A7C15UL;
                ulong z = _state;
                z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
                z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
                return z ^ (z >> 31);
            }
            public int NextInt(int max) { return (int)(Next() % (ulong)max); }
        }

        private static SplitMix64 Rng(int id) { return new SplitMix64(Seed ^ ((ulong)id * 0x9E3779B97F4A7C15UL)); }

        private static readonly string[] ManufacturerBase =
        {
            "Siemens", "Schneider Electric", "ABB", "Mitsubishi Electric", "Festo", "Rittal", "Omron",
            "Điện Hà Nội", "Thiết bị Đông Dương", "Cơ điện Sài Gòn", "Delta Electronics", "Phoenix Contact",
            "WAGO", "Weidmüller", "Pilz", "Sick", "B&R", "Beckhoff", "Lenze", "Nidec"
        };

        private static string ManufacturerName(int id)
        {
            string baseName = ManufacturerBase[(id - 1) % ManufacturerBase.Length];
            int variant = ((id - 1) / ManufacturerBase.Length) % 6;
            switch (variant)
            {
                case 0: return baseName;
                case 1: return baseName.ToUpperInvariant();
                case 2: return baseName + " AG";
                case 3: return baseName.ToLowerInvariant();
                case 4: return RemoveDiacritics(baseName);
                default: return baseName + " " + (id % 50);
            }
        }

        private static readonly string[] PartFamilies = { "6ES7", "6AV5", "3RK1", "ATV3", "1SBL", "GV2", "CP1", "NX", "E3Z", "RVi" };

        private static string PartKey(int productId)
        {
            var rng = Rng(productId);
            string family = PartFamilies[productId % PartFamilies.Length];
            int a = 100 + rng.NextInt(900);
            int b = rng.NextInt(97);
            int c = rng.NextInt(89);
            int d = rng.NextInt(7);
            string value = family + " " + a + "-" + b + "AG" + c + "-" + d + "XB" + (productId % 10);
            switch (productId % 17)
            {
                case 0: value = "Động cơ " + (productId % 400) + "kW"; break;
                case 1: value = "Máy biến áp " + (productId % 500) + "V/" + (10 + productId % 50) + "V"; break;
                case 2: value = value.ToLowerInvariant(); break;
                case 3: value = value.ToUpperInvariant(); break;
                case 4: value = value.Replace("-", "_"); break;
                case 5: value = value.Replace(" ", ""); break;
            }
            return value;
        }

        private static readonly string[] TitleBase =
        {
            "Động cơ xoay chiều", "Máy biến áp", "Bộ điều khiển", "Cảm biến áp suất", "Van điện từ",
            "Đồng hồ đo", "Bơm ly tâm", "Quạt tản nhiệt", "Dây cáp điện", "Aptomat", "Rơ le nhiệt",
            "Bộ nguồn", "Biến tần", "Servo driver", "Công tắc hành trình", "Đầu nối", "Cảm biến quang",
            "Màn hình HMI", "PLC module", "Contactor"
        };

        private static string Title(int productId)
        {
            string baseTitle = TitleBase[productId % TitleBase.Length];
            return baseTitle + " " + (100 + productId % 900) + (productId % 3 == 0 ? " loại mới" : "");
        }

        private static string FileName(int artifactId)
        {
            var rng = Rng(artifactId);
            string mfr = ManufacturerName(rng.NextInt(ManufacturerCount) + 1).Replace(" ", "");
            switch (artifactId % 8)
            {
                case 0: return "EDZ_" + artifactId.ToString("D7") + "_" + mfr + ".edz";
                case 1: return "Động cơ " + (artifactId % 500) + "kW_" + mfr + ".edz";
                case 2: return "Máy biến áp " + (artifactId % 400) + "V.edz";
                case 3: return "PART-" + (artifactId % 100000).ToString("D6") + "_" + mfr + "_v" + (artifactId % 9) + ".edz";
                case 4: return "edz_" + artifactId + ".EDZ";
                case 5: return "Cảm biến áp suất " + (artifactId % 300) + " bar.edz";
                case 6: return "part_" + artifactId.ToString("D8") + "__" + mfr.ToLowerInvariant() + ".edz";
                default: return "EDZ_" + artifactId.ToString("D7") + "_" + mfr + ".edz";
            }
        }

        private static string FilenameKey(string filename)
        {
            return "@edz-file:" + filename.Normalize(NormalizationForm.FormC).ToLowerInvariant();
        }

        private static string Ean(int id)
        {
            return "4" + (id % 100000000000L).ToString("D12", CultureInfo.InvariantCulture);
        }

        private static string Sha256Hex(int id)
        {
            var rng = Rng(id * 7 + 1);
            var sb = new StringBuilder(64);
            for (int i = 0; i < 8; i++) sb.Append(rng.Next().ToString("x16"));
            return sb.ToString().Substring(0, 64);
        }

        private static int LinkedProduct(int artifactId, int index)
        {
            uint v = unchecked((uint)artifactId * 2654435761u + (uint)(index * 40503));
            return (int)(v % (uint)_productLimit) + 1;
        }

        /// <summary>Search normalization only (test harness): NFD, strip marks, đ→d, lowercase.</summary>
        private static string Normalize(string input)
        {
            if (input == null) return "";
            string d = input.Normalize(NormalizationForm.FormD);
            var sb = new StringBuilder(d.Length);
            foreach (char raw in d)
            {
                if (CharUnicodeInfo.GetUnicodeCategory(raw) == UnicodeCategory.NonSpacingMark) continue;
                char ch = raw;
                if (ch == '\u0110' || ch == '\u0111') ch = 'd';
                sb.Append(Char.ToLowerInvariant(ch));
            }
            return sb.ToString().Normalize(NormalizationForm.FormC);
        }

        private static string RemoveDiacritics(string input) { return Normalize(input); }

        // =================================================================== misc
        private static Dictionary<string, string> ParseOptions(string[] args)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < args.Length; i++)
            {
                if (args[i].StartsWith("--", StringComparison.Ordinal))
                {
                    string key = args[i].Substring(2);
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal)) { d[key] = args[++i]; }
                    else d[key] = "true";
                }
            }
            return d;
        }

        private static string Opt(Dictionary<string, string> o, string k, string d) { return o.ContainsKey(k) ? o[k] : d; }
        private static int Int(string s) { return Int32.Parse(s, CultureInfo.InvariantCulture); }

        private static void WriteResults(string name)
        {
            File.WriteAllText(Path.Combine(_runDir, name), Json.Serialize(Results), new UTF8Encoding(false));
        }

        private static void TryDelete(string path) { try { if (File.Exists(path)) File.Delete(path); } catch { } }
    }
}
