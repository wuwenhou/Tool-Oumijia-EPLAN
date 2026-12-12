using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Data.Sqlite;

internal static class Program
{
    private static int _fail;

    private static object Scalar(SqliteConnection c, string sql)
    {
        using (SqliteCommand cmd = c.CreateCommand())
        {
            cmd.CommandText = sql;
            object v = cmd.ExecuteScalar();
            return v == null || v == DBNull.Value ? "" : v;
        }
    }

    private static void Exec(SqliteConnection c, string sql)
    {
        using (SqliteCommand cmd = c.CreateCommand())
        {
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
    }

    private static void Check(string id, string expected, object actual, bool ok)
    {
        if (!ok) _fail++;
        Console.WriteLine((ok ? "PASS" : "FAIL") + " | " + id + " | expected=" + expected + " | actual=" + actual);
    }

    private static int Main()
    {
        string db = Path.Combine(Path.GetTempPath(), "oumijia-fallback-" + Guid.NewGuid().ToString("N") + ".sqlite3");
        try
        {
            using (var c = new SqliteConnection("Data Source=" + db + ";Pooling=True"))
            {
                c.Open();
                Console.WriteLine("provider=" + typeof(SqliteConnection).Assembly.FullName);
                Console.WriteLine("sqlite_version=" + Scalar(c, "SELECT sqlite_version()"));
                var opts = new List<string>();
                using (SqliteCommand cmd = c.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA compile_options";
                    using (var r = cmd.ExecuteReader()) while (r.Read()) opts.Add(r.GetString(0));
                }
                Console.WriteLine("has_fts5=" + opts.Contains("ENABLE_FTS5"));
                Console.WriteLine("compile_options=" + String.Join(";", opts));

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

                Exec(c, "INSERT INTO docs(part,fname,brand,descr) VALUES('6ES7 215-1AG40-0XB0','A_B-01.edz','Siemens','Máy đồng hồ áp suất')");
                Exec(c, "INSERT INTO docs(part,fname,brand,descr) VALUES('6ES7 215-1AG40-0XB0','A_B-02.edz','Siemens','Động cơ biến tần')");
                Exec(c, "INSERT INTO docs(part,fname,brand,descr) VALUES('5TG1-222','C-J.3.edz','ABB','電動機 test')");

                Check("F-01 unicode61 diacritic folding", "'may' = 1", Scalar(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH 'may'"), (long)Scalar(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH 'may'") == 1);
                Check("F-02 unicode61 prefix", "'6ES7*' = 2", Scalar(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH '6ES7*'"), (long)Scalar(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH '6ES7*'") == 2);
                Check("F-03 unicode61 token (đ is NOT folded to d)", "'dong' = 1", Scalar(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH 'dong'"), (long)Scalar(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH 'dong'") == 1);
                Check("F-04 trigram substring", "'1AG40' = 2", Scalar(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"1AG40\"'"), (long)Scalar(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"1AG40\"'") == 2);
                Check("F-05 trigram punctuation", "'215-1AG' = 2", Scalar(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"215-1AG\"'"), (long)Scalar(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"215-1AG\"'") == 2);
                Check("F-06 trigram <3 chars no match", "0", Scalar(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"AG\"'"), (long)Scalar(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"AG\"'") == 0);
                Check("F-07 trigram CJK 3 chars", "1", Scalar(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"電動機\"'"), (long)Scalar(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"電動機\"'") == 1);
                Check("F-08 trigram CJK 2 chars", "0", Scalar(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"電動\"'"), (long)Scalar(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"電動\"'") == 0);

                Exec(c, "UPDATE docs SET descr='Nén khí' WHERE id=1");
                Check("F-09 update trigger", "'may' now 0", Scalar(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH 'may'"), (long)Scalar(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH 'may'") == 0);
                Exec(c, "DELETE FROM docs WHERE id=3");
                Check("F-10 delete trigger", "CJK gone", Scalar(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"電動機\"'"), (long)Scalar(c, "SELECT count(*) FROM fts_t WHERE fts_t MATCH '\"電動機\"'") == 0);

                // Mitigation demo: unicode61 remove_diacritics 2 does not fold đ/Đ;
                // the Windows client must index/query an additional normalized text (đ -> d).
                Exec(c, "CREATE TABLE docs_norm(id INTEGER PRIMARY KEY, text_norm TEXT)");
                Exec(c, "CREATE VIRTUAL TABLE fts_n USING fts5(text_norm, content='docs_norm', content_rowid='id', tokenize='unicode61 remove_diacritics 2')");
                Exec(c, "INSERT INTO docs_norm(id,text_norm) VALUES(2,'dong co bien tan')");
                Exec(c, "INSERT INTO fts_n(rowid,text_norm) VALUES(2,'dong co bien tan')");
                Check("F-13 đ-to-d normalization mitigation", "'dong' = 1", Scalar(c, "SELECT count(*) FROM fts_n WHERE fts_n MATCH 'dong'"), (long)Scalar(c, "SELECT count(*) FROM fts_n WHERE fts_n MATCH 'dong'") == 1);

                bool survived = true;
                try { Exec(c, "SELECT count(*) FROM fts_u WHERE fts_u MATCH '\"AND OR NOT\"'"); } catch { survived = false; }
                Check("F-11 operator-like input quoted", "no exception", survived ? "ok" : "exception", survived);

                bool integ = true;
                try
                {
                    Exec(c, "INSERT INTO fts_u(fts_u) VALUES('integrity-check')");
                    Exec(c, "INSERT INTO fts_t(fts_t) VALUES('integrity-check')");
                }
                catch (Exception ex) { integ = false; Console.WriteLine("integrity_exception=" + ex.Message); }
                Check("F-12 FTS5 integrity-check", "no exception", integ ? "ok" : "exception", integ);
            }
            Console.WriteLine("FALLBACK_TOTAL_FAIL=" + _fail);
            return _fail == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            Console.WriteLine("EXCEPTION=" + ex.GetType().FullName + ": " + ex.Message);
            return 1;
        }
        finally { try { File.Delete(db); } catch { } }
    }
}
