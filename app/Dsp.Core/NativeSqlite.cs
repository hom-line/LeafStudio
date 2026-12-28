using System.Globalization;
using System.Runtime.InteropServices;

namespace DuplexScanPDF.Dsp;

/// <summary>The small SQLite surface needed by the Tk compatible handwriting stores.</summary>
internal sealed class NativeSqlite : IDisposable
{
    private IntPtr _db;

    internal NativeSqlite(string path, string schema)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        int code = Native.Open(path, out _db, 0x2 | 0x4, IntPtr.Zero);
        if (code != 0 || _db == IntPtr.Zero) throw new AlgoException("WORKER_ERROR");
        try
        {
            Check(Native.BusyTimeout(_db, 2000));
            Execute(schema);
        }
        catch { Dispose(); throw; }
    }

    internal void Execute(string sql, params object[] args) => Query(sql, args);

    internal List<string?[]> Query(string sql, params object[] args)
    {
        Check(Native.Prepare(_db, sql, -1, out IntPtr statement, IntPtr.Zero));
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                int code = args[i] switch
                {
                    string s => Native.BindText(statement, i + 1, s, -1, new IntPtr(-1)),
                    int n => Native.BindInt(statement, i + 1, n),
                    _ => throw new ArgumentException("Unsupported SQLite argument."),
                };
                Check(code);
            }
            var rows = new List<string?[]>();
            int count = Native.ColumnCount(statement);
            while (true)
            {
                int code = Native.Step(statement);
                if (code == 101) break;
                Check(code == 100 ? 0 : code);
                var row = new string?[count];
                for (int i = 0; i < count; i++)
                    row[i] = Native.ColumnType(statement, i) == 5 ? null :
                        Marshal.PtrToStringUTF8(Native.ColumnText(statement, i));
                rows.Add(row);
            }
            return rows;
        }
        finally { Native.Finalize(statement); }
    }

    internal int ScalarInt(string sql, params object[] args) =>
        int.Parse(Query(sql, args)[0][0]!, CultureInfo.InvariantCulture);

    internal void Transaction(Action body)
    {
        Execute("BEGIN");
        try { body(); Execute("COMMIT"); }
        catch { try { Execute("ROLLBACK"); } catch { } throw; }
    }

    private void Check(int code)
    {
        if (code != 0) throw new AlgoException("WORKER_ERROR");
    }

    public void Dispose()
    {
        if (_db != IntPtr.Zero) { Native.Close(_db); _db = IntPtr.Zero; }
    }

    private static class Native
    {
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr db, int flags, IntPtr vfs);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_close", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int Close(IntPtr db);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_busy_timeout", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int BusyTimeout(IntPtr db, int milliseconds);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_prepare_v2", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int Prepare(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int bytes,
            out IntPtr statement, IntPtr tail);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_bind_text", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int BindText(IntPtr statement, int index, [MarshalAs(UnmanagedType.LPUTF8Str)] string value,
            int bytes, IntPtr destructor);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_bind_int", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int BindInt(IntPtr statement, int index, int value);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_step", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int Step(IntPtr statement);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_finalize", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int Finalize(IntPtr statement);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_count", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int ColumnCount(IntPtr statement);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_type", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int ColumnType(IntPtr statement, int index);
        [DllImport("winsqlite3.dll", EntryPoint = "sqlite3_column_text", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern IntPtr ColumnText(IntPtr statement, int index);
    }
}
