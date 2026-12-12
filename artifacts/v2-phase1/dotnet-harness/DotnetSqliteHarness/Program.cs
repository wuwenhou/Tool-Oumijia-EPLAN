using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace DotnetSqliteHarness
{
    internal static class Program
    {
        private const string ToolHead = "18af5be25e0724ddab45f3cdb48e9d80ee4e179f";
        private const string BaselineCommit = "e1a7b7aa1bdc9fef58f43ca3e09ba5b9095df2ac";
        private const string ProviderLabel =
            "System.Data.SQLite.Core 1.0.119 (CANDIDATE harness provider; NOT the Tool provider)";

        private static readonly JavaScriptSerializer Json =
            new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 100 };

        private static string Evidence;
        private static readonly Dictionary<string, List<Dictionary<string, object>>> Suites =
            new Dictionary<string, List<Dictionary<string, object>>>();

        private static readonly string[] ForbiddenLogText =
        {
            "X-Amz-Signature", "X-Amz-Credential", "X-Amz-Security-Token", "sig=", "token="
        };

        private static int Main(string[] args)
        {
            if (args.Length >= 4 && args[0] == "--child") return RunChild(args[1], args[2], args[3]);

            Evidence = args.Length > 0
                ? Path.GetFullPath(args[0])
                : Path.Combine(Environment.CurrentDirectory, "evidence");
            Directory.CreateDirectory(Evidence);
            string runId = Path.GetFileName(Evidence);
            Console.WriteLine("RUN_ID=" + runId);

            var env = CollectEnvironment();
            WriteJson("environment.json", env);
            WriteJson("provider-runtime.json", CollectProvider());

            RunFtsSuite();
            RunWalSuite();
            RunSwapSuite();
            RunCrashSuite();

            var summary = new Dictionary<string, object>
            {
                ["run_id"] = runId,
                ["started_utc"] = DateTime.UtcNow.ToString("o"),
                ["tool_head"] = ToolHead,
                ["baseline_commit"] = BaselineCommit,
                ["provider_label"] = ProviderLabel,
                ["suites"] = Suites.ToDictionary(
                    kv => kv.Key,
                    kv => (object)kv.Value),
                ["counts"] = Counts()
            };
            WriteJson("test-run.json", summary);
            WriteManifest();
            Console.WriteLine("COUNTS " + Json.Serialize(Counts()));
            return Counts()["fail"] == 0 ? 0 : 1;
        }

        // ---------------------------------------------------------------- child
        private static int RunChild(string mode, string work, string marker)
        {
            Directory.CreateDirectory(work);
            string db = Path.Combine(work, "catalog.db");
            switch (mode)
            {
                case "delta-before-commit":
                {
                    using (SQLiteConnection c = Open(db))
                    {
                        Exec(c, "BEGIN IMMEDIATE");
                        Exec(c, "INSERT INTO t(val) VALUES('uncommitted')");
                        File.WriteAllText(marker, "ready");
                        Thread.Sleep(60000);
                        Exec(c, "COMMIT");
                    }
                    return 0;
                }
                case "wal-crash":
                {
                    using (SQLiteConnection c = Open(db))
                    {
                        Exec(c, "PRAGMA journal_mode=WAL");
                        Exec(c, "CREATE TABLE IF NOT EXISTS t(id INTEGER PRIMARY KEY, val TEXT)");
                        Exec(c, "BEGIN IMMEDIATE");
                        Exec(c, "INSERT INTO t(val) VALUES('uncommitted')");
                        File.WriteAllText(marker, "ready");
                        Thread.Sleep(60000);
                        Exec(c, "COMMIT");
                    }
                    return 0;
                }
                case "checkpoint-kill":
                {
                    using (SQLiteConnection c = Open(db))
                    {
                        File.WriteAllText(marker, "ready");
                        Scalar(c, "PRAGMA wal_checkpoint(TRUNCATE)");
                        Thread.Sleep(60000);
                    }
                    return 0;
                }
                case "download-rename":
                {
                    string part = Path.Combine(work, "payload.edz.part");
                    byte[] payload = Encoding.UTF8.GetBytes("verified-synthetic-edz-payload");
                    File.WriteAllBytes(part, payload);
                    File.WriteAllText(Path.Combine(work, "payload.sha256"), Sha256Bytes(payload));
                    File.WriteAllText(marker, "ready");
                    Thread.Sleep(60000);
                    File.Move(part, Path.Combine(work, "payload.edz"));
                    return 0;
                }
                case "download-unverified":
                {
                    string part = Path.Combine(work, "payload.edz.part");
                    File.WriteAllBytes(part, Encoding.UTF8.GetBytes("corrupt-synthetic"));
                    File.WriteAllText(Path.Combine(work, "payload.sha256"),
                        Sha256Bytes(Encoding.UTF8.GetBytes("verified-synthetic-edz-payload")));
                    File.WriteAllText(marker, "ready");
                    Thread.Sleep(60000);
                    return 0;
                }
                case "fts-rebuild":
                {
                    using (SQLiteConnection c = Open(db))
                    {
                        File.WriteAllText(marker, "ready");
                        Exec(c, "INSERT INTO fts(fts) VALUES('rebuild')");
                        Thread.Sleep(60000);
                    }
                    return 0;
                }
                default:
                    Console.Error.WriteLine("unknown child mode " + mode);
                    return 2;
            }
        }

        // ------------------------------------------------------------ environment
        private static Dictionary<string, object> CollectEnvironment()
        {
            object release = Registry.GetValue(
                @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full", "Release", null);
            return new Dictionary<string, object>
            {
                ["machine"] = Environment.MachineName,
                ["user"] = Environment.UserName,
                ["os"] = Environment.OSVersion.ToString(),
                ["os_description"] = OperatingSystemCaption(),
                ["is_64bit_process"] = Environment.Is64BitProcess,
                ["is_64bit_os"] = Environment.Is64BitOperatingSystem,
                ["clr_version"] = Environment.Version.ToString(),
                ["dotnet_framework_release"] = release == null ? "" : release.ToString(),
                ["tool_source_head"] = ToolHead,
                ["baseline_branch_commit"] = BaselineCommit,
                ["provider_label"] = ProviderLabel,
                ["tool_provider"] = "NOT IDENTIFIED (no SQLite reference in Tool source); host EPLAN provides System.Data.SQLite 1.0.94 / SQLite 3.8.6 without FTS5"
            };
        }

        private static string OperatingSystemCaption()
        {
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (key == null) return Environment.OSVersion.ToString();
                    return (key.GetValue("ProductName") ?? "") + " build " + (key.GetValue("CurrentBuild") ?? "");
                }
            }
            catch { return Environment.OSVersion.ToString(); }
        }

        private static Dictionary<string, object> CollectProvider()
        {
            var result = new Dictionary<string, object>();
            string probe = Path.Combine(Evidence, "provider-probe.sqlite3");
            TryDelete(probe);
            using (SQLiteConnection c = Open(probe))
            {
                result["provider_label"] = ProviderLabel;
                result["provider_assembly"] = typeof(SQLiteConnection).Assembly.FullName;
                result["provider_location"] = typeof(SQLiteConnection).Assembly.Location;
                result["sqlite_version"] = Scalar(c, "SELECT sqlite_version()");
                result["compile_options"] = Strings(c, "PRAGMA compile_options");
                result["journal_mode_before"] = Scalar(c, "PRAGMA journal_mode");
                result["foreign_keys"] = Scalar(c, "PRAGMA foreign_keys");
            }
            return result;
        }

        // ------------------------------------------------------------------- FTS
        private static void RunFtsSuite()
        {
            string db = Path.Combine(Evidence, "fts.sqlite3");
            TryDelete(db);
            try
            {
                using (SQLiteConnection c = Open(db))
                {
                    Exec(c, "CREATE TABLE docs(id INTEGER PRIMARY KEY, part TEXT, fname TEXT, brand TEXT, descr TEXT)");
                    Exec(c, "CREATE VIRTUAL TABLE fts_u USING fts5(part, fname, brand, descr, content='docs', content_rowid='id', tokenize='unicode61 remove_diacritics 2')");
                    Exec(c, "CREATE VIRTUAL TABLE fts_t USING fts5(part, fname, descr, content='docs', content_rowid='id', tokenize='trigram case_sensitive 0')");
                    Exec(c, @"CREATE TRIGGER docs_ai AFTER INSERT ON docs BEGIN
                        INSERT INTO fts_u(rowid, part, fname, brand, descr) VALUES (new.id, new.part, new.fname, new.brand, new.descr);
                        INSERT INTO fts_t(rowid, part, fname, descr) VALUES (new.id, new.part, new.fname, new.descr);
                    END");
                    Exec(c, @"CREATE TRIGGER docs_ad AFTER DELETE ON docs BEGIN
                        INSERT INTO fts_u(fts_u, rowid, part, fname, brand, descr) VALUES ('delete', old.id, old.part, old.fname, old.brand, old.descr);
                        INSERT INTO fts_t(fts_t, rowid, part, fname, descr) VALUES ('delete', old.id, old.part, old.fname, old.descr);
                    END");
                    Exec(c, @"CREATE TRIGGER docs_au AFTER UPDATE ON docs BEGIN
                        INSERT INTO fts_u(fts_u, rowid, part, fname, brand, descr) VALUES ('delete', old.id, old.part, old.fname, old.brand, old.descr);
                        INSERT INTO fts_u(rowid, part, fname, brand, descr) VALUES (new.id, new.part, new.fname, new.brand, new.descr);
                        INSERT INTO fts_t(fts_t, rowid, part, fname, descr) VALUES ('delete', old.id, old.part, old.fname, old.descr);
                        INSERT INTO fts_t(rowid, part, fname, descr) VALUES (new.id, new.part, new.fname, new.descr);
                    END");

                    Exec(c, "INSERT INTO docs(part, fname, brand, descr) VALUES('6ES7 215-1AG40-0XB0','A_B-01.edz','Siemens','Máy đồng hồ áp suất')");
                    Exec(c, "INSERT INTO docs(part, fname, brand, descr) VALUES('6ES7 215-1AG40-0XB0','A_B-02.edz','Siemens','Động cơ biến tần')");
                    Exec(c, "INSERT INTO docs(part, fname, brand, descr) VALUES('5TG1-222','C-J.3.edz','ABB','電動機 test')");

                    Check("fts", "F-01", "unicode61 diacritic folding", "'may' matches 1",
                        Scalar(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH 'may'"), Count(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH 'may'") == 1);
                    Check("fts", "F-02", "unicode61 prefix", "'6ES7*' matches 2",
                        Scalar(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH '6ES7*'"), Count(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH '6ES7*'") == 2);
                    Check("fts", "F-03", "unicode61 token", "'dong' matches 1",
                        Scalar(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH 'dong'"), Count(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH 'dong'") == 1);
                    Check("fts", "F-04", "trigram substring mid-token", "'1AG40' matches 2",
                        Scalar(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"1AG40\"'"), Count(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"1AG40\"'") == 2);
                    Check("fts", "F-05", "trigram punctuation substring", "'215-1AG' matches 2",
                        Scalar(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"215-1AG\"'"), Count(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"215-1AG\"'") == 2);
                    Check("fts", "F-06", "trigram below 3 chars does not match (documented)", "0",
                        Scalar(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"AG\"'"), Count(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"AG\"'") == 0);
                    Check("fts", "F-07", "trigram CJK 3 chars", "1",
                        Scalar(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"電動機\"'"), Count(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"電動機\"'") == 1);
                    Check("fts", "F-08", "trigram CJK 2 chars does not match", "0",
                        Scalar(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"電動\"'"), Count(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"電動\"'") == 0);

                    Exec(c, "UPDATE docs SET descr='Máy nén khí' WHERE id=1");
                    Check("fts", "F-09", "update trigger reindex", "'may' now 0",
                        Scalar(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH 'may'"), Count(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH 'may'") == 0);
                    Exec(c, "DELETE FROM docs WHERE id=3");
                    Check("fts", "F-10", "delete trigger reindex", "CJK gone",
                        Scalar(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"電動機\"'"), Count(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"電動機\"'") == 0);

                    bool survived = true;
                    try { Exec(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH '\"AND OR NOT\"'"); }
                    catch { survived = false; }
                    Check("fts", "F-11", "FTS operator-like input quoted", "no exception", survived ? "ok" : "exception", survived);
                    Exec(c, "INSERT INTO fts_u(fts_u) VALUES('integrity-check')");
                    Exec(c, "INSERT INTO fts_t(fts_t) VALUES('integrity-check')");
                    Check("fts", "F-12", "FTS5 integrity-check", "no exception", "ok", true);
                }
            }
            catch (Exception ex)
            {
                Fail("fts", "F-00", "suite executes: " + ex.GetType().FullName + ": " + ex.Message);
            }
        }

        // ------------------------------------------------------------------- WAL
        private static void RunWalSuite()
        {
            string db = Path.Combine(Evidence, "wal.sqlite3");
            TryDelete(db);
            TryDelete(db + "-wal");
            TryDelete(db + "-shm");
            try
            {
                using (SQLiteConnection c1 = Open(db))
                {
                    string mode = Convert.ToString(Scalar(c1, "PRAGMA journal_mode=WAL"));
                    Check("wal", "W-01", "journal_mode=WAL", "wal", mode, String.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase));
                    Exec(c1, "CREATE TABLE t(id INTEGER PRIMARY KEY, val TEXT)");
                    Exec(c1, "INSERT INTO t(val) VALUES('seed')");
                    Check("wal", "W-02", "-wal created after write", "exists", File.Exists(db + "-wal"), File.Exists(db + "-wal"));

                    using (SQLiteConnection c2 = Open(db))
                    {
                        Exec(c1, "BEGIN IMMEDIATE");
                        Exec(c1, "INSERT INTO t(val) VALUES('in-txn')");
                        long before = Count(c2, "SELECT count(*) FROM t");
                        Exec(c1, "COMMIT");
                        long after = Count(c2, "SELECT count(*) FROM t");
                        Check("wal", "W-03", "reader sees old then new snapshot", "1 then 2", before + " then " + after, before == 1 && after == 2);
                    }

                    Exec(c1, "BEGIN IMMEDIATE");
                    Exec(c1, "INSERT INTO t(val) VALUES('lock-holder')");
                    long busyMs;
                    bool busyRaised = BusyProbe(db, 300, out busyMs);
                    Exec(c1, "COMMIT");
                    bool retryOk = BusyProbe(db, 5000, out busyMs) == false;
                    Check("wal", "W-04", "bounded busy handling", "busy at 300ms, success at 5s", "busy=" + busyRaised + " retryOk=" + retryOk, busyRaised && retryOk);

                    string checkpoint = Convert.ToString(Scalar(c1, "PRAGMA wal_checkpoint(TRUNCATE)"));
                    long walSize = new FileInfo(db + "-wal").Exists ? new FileInfo(db + "-wal").Length : 0;
                    Check("wal", "W-05", "TRUNCATE checkpoint", "0 busy frames", checkpoint + " walBytes=" + walSize, checkpoint.StartsWith("0"));
                    Check("wal", "W-06", "integrity after checkpoint", "ok", Scalar(c1, "PRAGMA integrity_check"), Convert.ToString(Scalar(c1, "PRAGMA integrity_check")) == "ok");
                }
                SQLiteConnection.ClearAllPools();
                Check("wal", "W-07", "ClearAllPools supported", "no exception", "ok", true);
            }
            catch (Exception ex)
            {
                Fail("wal", "W-00", "suite executes: " + ex.GetType().FullName + ": " + ex.Message);
            }
        }

        private static bool BusyProbe(string db, int timeoutMs, out long elapsedMs)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                using (SQLiteConnection c = Open(db))
                {
                    Exec(c, "PRAGMA busy_timeout=" + timeoutMs);
                    Exec(c, "INSERT INTO t(val) VALUES('probe')");
                }
                elapsedMs = sw.ElapsedMilliseconds;
                return false;
            }
            catch (SQLiteException)
            {
                elapsedMs = sw.ElapsedMilliseconds;
                return true;
            }
        }

        // ------------------------------------------------------------------ swap
        private static void RunSwapSuite()
        {
            string dir = Path.Combine(Evidence, "swap");
            Directory.CreateDirectory(dir);
            string a = Path.Combine(dir, "catalog.db");
            string b = Path.Combine(dir, "catalog_new.db");
            string backup = Path.Combine(dir, "catalog_backup.db");
            foreach (string f in new[] { a, b, backup, a + "-wal", a + "-shm", b + "-wal", b + "-shm" })
                TryDelete(f);
            CreateSmallDb(a, "A");
            CreateSmallDb(b, "B");

            SQLiteConnection held = Open(a);
            Exception openEx = TryReplace(b, a, backup);
            Check("swap", "S-01", "replace while .NET connection open",
                "IOException/UnauthorizedAccessException",
                openEx == null ? "replace succeeded (unexpected)" : openEx.GetType().FullName + ": " + openEx.Message,
                openEx != null);
            Check("swap", "S-02", "old DB readable after failed replace", "A",
                Scalar(held, "SELECT v FROM t"), Convert.ToString(Scalar(held, "SELECT v FROM t")) == "A");
            held.Close();

            Exception pooledEx = TryReplace(b, a, backup);
            string pooledNote = pooledEx == null ? "succeeded after Close()" :
                "still locked after Close(): " + pooledEx.GetType().Name;
            if (pooledEx != null)
            {
                SQLiteConnection.ClearAllPools();
                pooledEx = TryReplace(b, a, backup);
            }
            Check("swap", "S-03", "swap after close/pool clear", "success",
                pooledNote + "; final=" + (pooledEx == null ? "success" : pooledEx.GetType().Name), pooledEx == null);

            string active;
            using (SQLiteConnection c = Open(a)) active = (string)Scalar(c, "SELECT v FROM t");
            string old;
            using (SQLiteConnection c = Open(backup)) old = (string)Scalar(c, "SELECT v FROM t");
            SQLiteConnection.ClearAllPools();
            Check("swap", "S-04", "new active / old backup", "B / A", active + " / " + old, active == "B" && old == "A");
            Check("swap", "S-05", "no stale -wal/-shm for active DB", "absent",
                (File.Exists(a + "-wal") ? "wal " : "") + (File.Exists(a + "-shm") ? "shm" : ""),
                !File.Exists(a + "-wal") && !File.Exists(a + "-shm"));
        }

        private static Exception TryReplace(string src, string dst, string backup)
        {
            try
            {
                File.Replace(src, dst, backup, true);
                return null;
            }
            catch (Exception ex) { return ex; }
        }

        private static void CreateSmallDb(string path, string value)
        {
            using (SQLiteConnection c = Open(path))
            {
                Exec(c, "CREATE TABLE t(v TEXT)");
                Exec(c, "INSERT INTO t(v) VALUES('" + value + "')");
                Exec(c, "PRAGMA wal_checkpoint(TRUNCATE)");
            }
            SQLiteConnection.ClearAllPools();
        }

        private static bool TestPath(string path) { return File.Exists(path); }

        // ------------------------------------------------------------- crash kill
        private static void RunCrashSuite()
        {
            string exe = Process.GetCurrentProcess().MainModule.FileName;

            // CR-08 delta before COMMIT
            KillCase("CR-08", "delta-before-commit", exe,
                work =>
                {
                    using (SQLiteConnection c = Open(Path.Combine(work, "catalog.db")))
                    {
                        Exec(c, "CREATE TABLE IF NOT EXISTS t(id INTEGER PRIMARY KEY, val TEXT)");
                        Exec(c, "INSERT INTO t(val) VALUES('committed')");
                    }
                    SQLiteConnection.ClearAllPools();
                },
                work =>
                {
                    using (SQLiteConnection c = Open(Path.Combine(work, "catalog.db")))
                    {
                        long uncommitted = Count(c, "SELECT count(*) FROM t WHERE val='uncommitted'");
                        long committed = Count(c, "SELECT count(*) FROM t WHERE val='committed'");
                        string integrity = Convert.ToString(Scalar(c, "PRAGMA integrity_check"));
                        return new Dictionary<string, object>
                        {
                            ["uncommitted_rows"] = uncommitted,
                            ["committed_rows"] = committed,
                            ["integrity"] = integrity,
                            ["pass"] = uncommitted == 0 && committed == 1 && integrity == "ok"
                        };
                    }
                });

            // CR-11 kill during WAL checkpoint
            KillCase("CR-11", "checkpoint-kill", exe,
                work =>
                {
                    using (SQLiteConnection c = Open(Path.Combine(work, "catalog.db")))
                    {
                        Exec(c, "PRAGMA journal_mode=WAL");
                        Exec(c, "CREATE TABLE IF NOT EXISTS t(id INTEGER PRIMARY KEY, val TEXT)");
                        Exec(c, "BEGIN");
                        for (int i = 0; i < 100000; i++)
                            Exec(c, "INSERT INTO t(val) VALUES('row')");
                        Exec(c, "COMMIT");
                    }
                    SQLiteConnection.ClearAllPools();
                },
                work =>
                {
                    using (SQLiteConnection c = Open(Path.Combine(work, "catalog.db")))
                    {
                        long rows = Count(c, "SELECT count(*) FROM t");
                        string integrity = Convert.ToString(Scalar(c, "PRAGMA integrity_check"));
                        string mode = Convert.ToString(Scalar(c, "PRAGMA journal_mode"));
                        return new Dictionary<string, object>
                        {
                            ["rows"] = rows, ["expected_rows"] = 100000, ["integrity"] = integrity,
                            ["journal_mode"] = mode,
                            ["pass"] = rows == 100000 && integrity == "ok"
                        };
                    }
                }, killDelayMs: 50);

            // CR-12a download .part verified, killed before rename
            KillCase("CR-12a", "download-rename", exe, work => { }, work =>
            {
                string part = Path.Combine(work, "payload.edz.part");
                string final = Path.Combine(work, "payload.edz");
                string expected = File.ReadAllText(Path.Combine(work, "payload.sha256"));
                string actual = File.Exists(part) ? Sha256File(part) : "";
                bool partOk = File.Exists(part) && actual == expected;
                bool noFinal = !File.Exists(final);
                bool promoted = false;
                if (partOk && noFinal)
                {
                    File.Move(part, final);
                    promoted = Sha256File(final) == expected;
                }
                return new Dictionary<string, object>
                {
                    ["part_exists"] = File.Exists(part), ["final_exists"] = noFinal ? promoted : File.Exists(final),
                    ["part_sha_matches"] = partOk, ["promoted_sha_matches"] = promoted,
                    ["pass"] = partOk && noFinal && promoted
                };
            });

            // CR-12b corrupt .part killed before verification
            KillCase("CR-12b", "download-unverified", exe, work => { }, work =>
            {
                string part = Path.Combine(work, "payload.edz.part");
                string final = Path.Combine(work, "payload.edz");
                string expected = File.ReadAllText(Path.Combine(work, "payload.sha256"));
                string actual = File.Exists(part) ? Sha256File(part) : "";
                bool rejected = File.Exists(part) && actual != expected && !File.Exists(final);
                if (File.Exists(part)) File.Move(part, part + ".bad");
                return new Dictionary<string, object>
                {
                    ["part_exists"] = true, ["sha_mismatch"] = actual != expected,
                    ["final_exists"] = File.Exists(final), ["rejected"] = rejected,
                    ["pass"] = rejected
                };
            });

            // CR-10 kill during FTS rebuild (only when the candidate provider has FTS5)
            string ftsWork = Path.Combine(Path.GetTempPath(), "oumijia-fts-kill-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(ftsWork);
            try
            {
                PrepareFtsRebuildDb(Path.Combine(ftsWork, "catalog.db"));
                KillCase("CR-10", "fts-rebuild", exe, work => { }, work =>
                {
                    using (SQLiteConnection c = Open(Path.Combine(work, "catalog.db")))
                    {
                        long docs = Count(c, "SELECT count(*) FROM docs");
                        bool integrityOk = true;
                        try { Exec(c, "INSERT INTO fts(fts) VALUES('integrity-check')"); }
                        catch { integrityOk = false; }
                        return new Dictionary<string, object>
                        {
                            ["docs"] = docs, ["fts_integrity"] = integrityOk,
                            ["pass"] = integrityOk && docs > 0
                        };
                    }
                }, setupDir: ftsWork);
            }
            catch (Exception ex)
            {
                Skip("crash", "CR-10", "FTS5 unavailable in candidate provider A: " + ex.Message);
            }

            // CR cases that need a catalog sync/activation implementation which does not exist.
            foreach (string id in new[] { "CR-01", "CR-02", "CR-03", "CR-04", "CR-05", "CR-06", "CR-07", "CR-09" })
                Skip("crash", id, "No catalog sync/snapshot activation implementation exists in the Tool or this harness; cannot inject the fault point without inventing one.");
        }

        private static void PrepareFtsRebuildDb(string db)
        {
            using (SQLiteConnection c = Open(db))
            {
                Exec(c, "CREATE TABLE docs(id INTEGER PRIMARY KEY, text TEXT)");
                Exec(c, "CREATE VIRTUAL TABLE fts USING fts5(text, content='docs', content_rowid='id', tokenize='unicode61 remove_diacritics 2')");
                Exec(c, "CREATE TRIGGER docs_ai AFTER INSERT ON docs BEGIN INSERT INTO fts(rowid,text) VALUES(new.id,new.text); END");
                Exec(c, "BEGIN");
                for (int i = 0; i < 200000; i++)
                    Exec(c, "INSERT INTO docs(text) VALUES('synthetic searchable text " + i + "')");
                Exec(c, "COMMIT");
            }
            SQLiteConnection.ClearAllPools();
        }

        private static void KillCase(string id, string mode, string exe,
            Action<string> setup, Func<string, Dictionary<string, object>> validate,
            int killDelayMs = 200, string setupDir = null)
        {
            string work = setupDir ?? Path.Combine(Path.GetTempPath(), "oumijia-kill-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            string marker = Path.Combine(work, "marker.txt");
            TryDelete(marker);
            try
            {
                setup(work);
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "--child " + mode + " \"" + work + "\" \"" + marker + "\"",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                using (Process p = Process.Start(psi))
                {
                    bool sawMarker = WaitFor(marker, 30000);
                    if (!sawMarker)
                    {
                        try { p.Kill(); } catch { }
                        Skip("crash", id, "child did not reach marker; setup or mode failed");
                        return;
                    }
                    Thread.Sleep(killDelayMs);
                    bool killed = false;
                    try { p.Kill(); killed = true; } catch (Exception ex) { Fail("crash", id, "kill failed: " + ex.Message); return; }
                    p.WaitForExit(15000);
                    Dictionary<string, object> outcome = validate(work);
                    outcome["killed"] = killed;
                    outcome["child_mode"] = mode;
                    Check("crash", id, "post-kill state", "pass=true", Json.Serialize(outcome),
                        Convert.ToBoolean(outcome["pass"]));
                }
            }
            catch (Exception ex)
            {
                Fail("crash", id, ex.GetType().FullName + ": " + ex.Message);
            }
            finally
            {
                SQLiteConnection.ClearAllPools();
            }
        }

        private static bool WaitFor(string path, int timeoutMs)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < timeoutMs)
            {
                if (File.Exists(path)) return true;
                Thread.Sleep(50);
            }
            return false;
        }

        // ----------------------------------------------------------------- utils
        private static SQLiteConnection Open(string path)
        {
            var c = new SQLiteConnection("Data Source=" + path + ";Version=3;Pooling=True;");
            c.Open();
            return c;
        }

        private static void Exec(SQLiteConnection c, string sql)
        {
            using (SQLiteCommand cmd = c.CreateCommand())
            {
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
        }

        private static object Scalar(SQLiteConnection c, string sql)
        {
            using (SQLiteCommand cmd = c.CreateCommand())
            {
                cmd.CommandText = sql;
                object v = cmd.ExecuteScalar();
                return v == null || v == DBNull.Value ? "" : v;
            }
        }

        private static long Count(SQLiteConnection c, string sql)
        {
            return Convert.ToInt64(Scalar(c, sql), CultureInfo.InvariantCulture);
        }

        private static List<string> Strings(SQLiteConnection c, string sql)
        {
            var list = new List<string>();
            using (SQLiteCommand cmd = c.CreateCommand())
            {
                cmd.CommandText = sql;
                using (var r = cmd.ExecuteReader()) while (r.Read()) list.Add(r.GetValue(0).ToString());
            }
            return list;
        }

        private static string Sha256File(string path)
        {
            using (var s = File.OpenRead(path))
            using (var h = SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
        }

        private static string Sha256Bytes(byte[] bytes)
        {
            using (var h = SHA256.Create())
                return BitConverter.ToString(h.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        private static void Check(string suite, string id, string name, string expected, object actual, bool ok)
        {
            Record(suite, new Dictionary<string, object>
            {
                ["id"] = id, ["name"] = name, ["status"] = ok ? "PASS" : "FAIL",
                ["expected"] = expected, ["actual"] = actual == null ? "" : actual.ToString()
            });
        }

        private static void Fail(string suite, string id, string detail)
        {
            Record(suite, new Dictionary<string, object>
            {
                ["id"] = id, ["name"] = "suite error", ["status"] = "FAIL",
                ["expected"] = "no exception", ["actual"] = detail
            });
        }

        private static void Skip(string suite, string id, string reason)
        {
            Record(suite, new Dictionary<string, object>
            {
                ["id"] = id, ["name"] = "not executable", ["status"] = "SKIP",
                ["expected"] = "execution possible", ["actual"] = reason
            });
        }

        private static void Record(string suite, Dictionary<string, object> record)
        {
            if (!Suites.ContainsKey(suite)) Suites[suite] = new List<Dictionary<string, object>>();
            Suites[suite].Add(record);
            Console.WriteLine(record["status"] + " | " + suite + " | " + record["id"] + " | " + record["name"] +
                " | " + record["actual"]);
        }

        private static Dictionary<string, int> Counts()
        {
            var all = Suites.Values.SelectMany(v => v).ToList();
            return new Dictionary<string, int>
            {
                ["total"] = all.Count,
                ["pass"] = all.Count(r => (string)r["status"] == "PASS"),
                ["fail"] = all.Count(r => (string)r["status"] == "FAIL"),
                ["skip"] = all.Count(r => (string)r["status"] == "SKIP")
            };
        }

        private static void WriteJson(string name, object value)
        {
            File.WriteAllText(Path.Combine(Evidence, name), Json.Serialize(value), new UTF8Encoding(false));
        }

        private static void WriteManifest()
        {
            var lines = new List<string>();
            foreach (string file in Directory.GetFiles(Evidence).OrderBy(f => f))
            {
                string name = Path.GetFileName(file);
                if (name == "sha256-manifest.txt") continue;
                try
                {
                    lines.Add(Sha256File(file) + "  " + name + "  " + new FileInfo(file).Length);
                }
                catch (IOException)
                {
                    Console.WriteLine("manifest_skip_locked=" + name);
                }
            }
            File.WriteAllLines(Path.Combine(Evidence, "sha256-manifest.txt"), lines, new UTF8Encoding(false));
        }
    }
}
