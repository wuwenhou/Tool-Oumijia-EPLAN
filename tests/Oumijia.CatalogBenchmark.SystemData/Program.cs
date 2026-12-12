using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;

internal static class Program
{
    private static List<string> Strings(SQLiteConnection c, string sql)
    {
        var list = new List<string>();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = sql;
            using (var r = cmd.ExecuteReader()) while (r.Read()) list.Add(Convert.ToString(r.GetValue(0)));
        }
        return list;
    }

    private static bool Try(SQLiteConnection c, string sql)
    {
        try { using (var cmd = c.CreateCommand()) { cmd.CommandText = sql; cmd.ExecuteNonQuery(); } return true; }
        catch { return false; }
    }

    private static int Main()
    {
        string db = Path.Combine(Path.GetTempPath(), "oumijia-sysdata-" + Guid.NewGuid().ToString("N") + ".sqlite3");
        try
        {
            using (var c = new SQLiteConnection("Data Source=" + db + ";Version=3;"))
            {
                c.Open();
                Console.WriteLine("assembly=" + typeof(SQLiteConnection).Assembly.FullName);
                Console.WriteLine("sqlite_version=" + Strings(c, "SELECT sqlite_version()")[0]);
                List<string> options = Strings(c, "PRAGMA compile_options");
                Console.WriteLine("compile_options=" + String.Join(";", options.ToArray()));
                Console.WriteLine("has_fts5=" + options.Contains("ENABLE_FTS5"));
                Console.WriteLine("fts5_unicode61=" + Try(c, "CREATE VIRTUAL TABLE p_u USING fts5(x, tokenize='unicode61 remove_diacritics 2')"));
                Console.WriteLine("fts5_trigram=" + Try(c, "CREATE VIRTUAL TABLE p_t USING fts5(x, tokenize='trigram case_sensitive 0')"));
            }
            return 0;
        }
        finally { try { File.Delete(db); } catch { } }
    }
}
