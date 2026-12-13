using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using Eplan.EplApi.Scripting;

public class EplanSqliteProbe
{
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetDllDirectory(string path);

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadLibrary(string path);

    private static string _dir;
    private static StringBuilder _log;

    [Start]
    public void Run()
    {
        _dir = @"C:\Users\oumijia\Documents\Default Project\edzlib-m3\artifacts\m3-eplan-probe";
        _log = new StringBuilder();
        try
        {
            _log.AppendLine("is64bit_process=" + Environment.Is64BitProcess);
            _log.AppendLine("clr=" + Environment.Version);
            _log.AppendLine("probe_dir=" + _dir);
            _log.AppendLine("set_dll_directory=" + SetDllDirectory(_dir));

            AppDomain.CurrentDomain.AssemblyResolve += delegate(object sender, ResolveEventArgs args)
            {
                string simple = new AssemblyName(args.Name).Name;
                string candidate = Path.Combine(_dir, simple + ".dll");
                return File.Exists(candidate) ? Assembly.LoadFrom(candidate) : null;
            };

            Assembly core = Assembly.LoadFrom(Path.Combine(_dir, "SQLitePCLRaw.core.dll"));
            Assembly provider = Assembly.LoadFrom(Path.Combine(_dir, "SQLitePCLRaw.provider.dynamic_cdecl.dll"));
            Assembly batteries = Assembly.LoadFrom(Path.Combine(_dir, "SQLitePCLRaw.batteries_v2.dll"));
            Assembly mds = Assembly.LoadFrom(Path.Combine(_dir, "Microsoft.Data.Sqlite.dll"));
            _log.AppendLine("mds=" + mds.FullName);

            Type batteriesType = batteries.GetType("SQLitePCL.Batteries_V2", true);
            batteriesType.GetMethod("Init", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null).Invoke(null, null);
            _log.AppendLine("batteries_init=OK");

            Type connType = mds.GetType("Microsoft.Data.Sqlite.SqliteConnection", true);
            object conn = Activator.CreateInstance(connType, new object[] {
                "Data Source=" + Path.Combine(_dir, "probe.sqlite3") + ";Pooling=False" });
            connType.GetMethod("Open", Type.EmptyTypes).Invoke(conn, null);
            Type cmdType = connType.GetMethod("CreateCommand", Type.EmptyTypes).Invoke(conn, null).GetType();
            object cmd = connType.GetMethod("CreateCommand", Type.EmptyTypes).Invoke(conn, null);
            PropertyInfo commandText = cmdType.GetProperty("CommandText");

            commandText.SetValue(cmd, "select sqlite_version()", null);
            _log.AppendLine("sqlite_version=" + cmdType.GetMethod("ExecuteScalar", Type.EmptyTypes).Invoke(cmd, null));

            commandText.SetValue(cmd, "pragma compile_options", null);
            object reader = cmdType.GetMethod("ExecuteReader", Type.EmptyTypes).Invoke(cmd, null);
            MethodInfo read = reader.GetType().GetMethod("Read", Type.EmptyTypes);
            MethodInfo getString = reader.GetType().GetMethod("GetString", new Type[] { typeof(int) });
            StringBuilder options = new StringBuilder();
            while ((bool)read.Invoke(reader, null)) options.Append(getString.Invoke(reader, new object[] { 0 })).Append(";");
            reader.GetType().GetMethod("Close", Type.EmptyTypes).Invoke(reader, null);
            _log.AppendLine("compile_options=" + options);
            _log.AppendLine("has_fts5=" + options.ToString().Contains("ENABLE_FTS5"));

            commandText.SetValue(cmd, "CREATE VIRTUAL TABLE probe_u USING fts5(x, tokenize='unicode61 remove_diacritics 2')", null);
            cmdType.GetMethod("ExecuteNonQuery", Type.EmptyTypes).Invoke(cmd, null);
            commandText.SetValue(cmd, "CREATE VIRTUAL TABLE probe_t USING fts5(x, tokenize='trigram case_sensitive 0')", null);
            cmdType.GetMethod("ExecuteNonQuery", Type.EmptyTypes).Invoke(cmd, null);
            commandText.SetValue(cmd, "INSERT INTO probe_u(x) VALUES('Máy đồng hồ áp suất')", null);
            cmdType.GetMethod("ExecuteNonQuery", Type.EmptyTypes).Invoke(cmd, null);
            commandText.SetValue(cmd, "INSERT INTO probe_t(x) VALUES('6ES7 215-1AG40-0XB0')", null);
            cmdType.GetMethod("ExecuteNonQuery", Type.EmptyTypes).Invoke(cmd, null);
            commandText.SetValue(cmd, "INSERT INTO probe_t(x) VALUES('電動機')", null);
            cmdType.GetMethod("ExecuteNonQuery", Type.EmptyTypes).Invoke(cmd, null);

            _log.AppendLine("unicode_may=" + Scalar(cmd, cmdType, commandText, "SELECT count(*) FROM probe_u WHERE probe_u MATCH 'may'"));
            _log.AppendLine("trigram_1AG40=" + Scalar(cmd, cmdType, commandText, "SELECT count(*) FROM probe_t WHERE probe_t MATCH '\"1AG40\"'"));
            _log.AppendLine("trigram_2char=" + Scalar(cmd, cmdType, commandText, "SELECT count(*) FROM probe_t WHERE probe_t MATCH '\"AG\"'"));
            _log.AppendLine("trigram_cjk3=" + Scalar(cmd, cmdType, commandText, "SELECT count(*) FROM probe_t WHERE probe_t MATCH '\"電動機\"'"));

            foreach (System.Diagnostics.ProcessModule module in System.Diagnostics.Process.GetCurrentProcess().Modules)
            {
                if (module.ModuleName.ToLowerInvariant().Contains("e_sqlite3"))
                    _log.AppendLine("native_module=" + module.FileName);
            }

            // Wrong-architecture native DLL must be rejected by the x64 process.
            IntPtr x86 = LoadLibrary(Path.Combine(_dir, "e_sqlite3_x86.dll"));
            int loadError = Marshal.GetLastWin32Error();
            _log.AppendLine("x86_load_handle_zero=" + (x86 == IntPtr.Zero));
            _log.AppendLine("x86_load_error=" + loadError + " (193=ERROR_BAD_EXE_FORMAT)");

            // Atomic swap while a .NET connection is open, then after pool clear.
            string swapA = Path.Combine(_dir, "swap-a.db");
            string swapB = Path.Combine(_dir, "swap-b.db");
            string swapBackup = Path.Combine(_dir, "swap-backup.db");
            foreach (string f in new[] { swapA, swapB, swapBackup, swapA + "-wal", swapA + "-shm" }) if (File.Exists(f)) File.Delete(f);
            CreateDb(connType, swapA, "A");
            CreateDb(connType, swapB, "B");
            object held = Activator.CreateInstance(connType, new object[] { "Data Source=" + swapA + ";Pooling=True" });
            connType.GetMethod("Open", Type.EmptyTypes).Invoke(held, null);
            try
            {
                File.Replace(swapB, swapA, swapBackup, true);
                _log.AppendLine("swap_while_open=UNEXPECTED_SUCCESS");
            }
            catch (Exception ex)
            {
                _log.AppendLine("swap_while_open=BLOCKED " + ex.GetType().Name);
            }
            connType.GetMethod("Close", Type.EmptyTypes).Invoke(held, null);
            connType.GetMethod("ClearAllPools", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null).Invoke(null, null);
            try
            {
                File.Replace(swapB, swapA, swapBackup, true);
                _log.AppendLine("swap_after_clear=OK");
            }
            catch (Exception ex)
            {
                _log.AppendLine("swap_after_clear=FAIL " + ex.GetType().Name + ": " + ex.Message);
            }

            connType.GetMethod("Close", Type.EmptyTypes).Invoke(conn, null);
            connType.GetMethod("ClearAllPools", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null).Invoke(null, null);
            object conn2 = Activator.CreateInstance(connType, new object[] { "Data Source=" + Path.Combine(_dir, "probe.sqlite3") + ";Pooling=True" });
            connType.GetMethod("Open", Type.EmptyTypes).Invoke(conn2, null);
            object cmd2 = connType.GetMethod("CreateCommand", Type.EmptyTypes).Invoke(conn2, null);
            cmdType.GetProperty("CommandText").SetValue(cmd2, "select count(*) from probe_u", null);
            _log.AppendLine("reopen_count=" + cmdType.GetMethod("ExecuteScalar", Type.EmptyTypes).Invoke(cmd2, null));
            connType.GetMethod("Close", Type.EmptyTypes).Invoke(conn2, null);
            connType.GetMethod("ClearAllPools", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null).Invoke(null, null);
            _log.AppendLine("RESULT=PASS");
        }
        catch (Exception ex)
        {
            _log.AppendLine("RESULT=FAIL " + ex.GetType().FullName + ": " + ex.Message);
            if (ex.InnerException != null) _log.AppendLine("inner=" + ex.InnerException.GetType().FullName + ": " + ex.InnerException.Message);
        }
        finally
        {
            File.WriteAllText(Path.Combine(_dir, "eplan-probe-alignment.log"), _log.ToString());
        }
    }

    private static object Scalar(object cmd, Type cmdType, PropertyInfo commandText, string sql)
    {
        commandText.SetValue(cmd, sql, null);
        return cmdType.GetMethod("ExecuteScalar", Type.EmptyTypes).Invoke(cmd, null);
    }

    private static void CreateDb(Type connType, string path, string value)
    {
        object local = Activator.CreateInstance(connType, new object[] { "Data Source=" + path + ";Pooling=False" });
        connType.GetMethod("Open", Type.EmptyTypes).Invoke(local, null);
        object cmd = connType.GetMethod("CreateCommand", Type.EmptyTypes).Invoke(local, null);
        Type cmdType = cmd.GetType();
        cmdType.GetProperty("CommandText").SetValue(cmd,
            "CREATE TABLE t(v TEXT); INSERT INTO t VALUES('" + value + "')", null);
        cmdType.GetMethod("ExecuteNonQuery", Type.EmptyTypes).Invoke(cmd, null);
        connType.GetMethod("Close", Type.EmptyTypes).Invoke(local, null);
    }
}
