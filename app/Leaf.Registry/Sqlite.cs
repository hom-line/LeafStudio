using System.Runtime.InteropServices;

namespace Leaf.Registry;

/// <summary>A SQLite failure inside the registry. It never leaves <see cref="ProjectRegistry"/>: every public call turns
/// it into DB_ERROR.</summary>
internal sealed class SqliteError(int code, string what) : Exception(what + " (sqlite " + code + ")")
{
    public int Code { get; } = code;
}

/// <summary>S6.2 Y2 A (ADR-0005): the small part of SQLite the registry needs, through Windows' own winsqlite3.dll
/// (System32 only, the same way as Dsp.Core's NativeSqlite, which is internal to Dsp.Core). One connection; not for use
/// from two threads at once.</summary>
internal sealed class Sqlite : IDisposable
{
    private const int Ok = 0, Row = 100, Done = 101;
    private const int OpenReadWrite = 0x2, OpenCreate = 0x4;
    private const int TypeNull = 5;
    private static readonly IntPtr Transient = new(-1);

    private IntPtr _db;

    public Sqlite(string path, bool create)
    {
        int code = Native.Open(path, out _db, OpenReadWrite | (create ? OpenCreate : 0), IntPtr.Zero);
        if (code != Ok || _db == IntPtr.Zero)
        {
            Dispose();
            throw new SqliteError(code, "open");
        }
        Native.ExtendedResultCodes(_db, 0);
    }

    public void BusyTimeout(int milliseconds) => Check(Native.BusyTimeout(_db, milliseconds), "busy_timeout");

    /// <summary>Runs one or more statements without parameters (the migrations and the pragmas).</summary>
    public void Script(string sql) => Check(Native.Exec(_db, sql, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero), "exec");

    /// <summary>Runs one statement and returns how many rows it changed.</summary>
    public int Execute(string sql, params object?[] args)
    {
        Run(sql, args, null);
        return Native.Changes(_db);
    }

    /// <summary>Runs one statement and returns its rows; every value as text (or null).</summary>
    public List<string?[]> Query(string sql, params object?[] args)
    {
        var rows = new List<string?[]>();
        Run(sql, args, rows);
        return rows;
    }

    public string? Scalar(string sql, params object?[] args)
    {
        var rows = Query(sql, args);
        return rows.Count == 0 ? null : rows[0][0];
    }

    /// <summary>BEGIN IMMEDIATE (the write lock first, so two writers never both read and then both write), the body,
    /// COMMIT; anything thrown rolls the whole body back.</summary>
    public T Transaction<T>(Func<T> body)
    {
        Script("BEGIN IMMEDIATE");
        try
        {
            T value = body();
            Script("COMMIT");
            return value;
        }
        catch
        {
            try { Script("ROLLBACK"); } catch (SqliteError) { }
            throw;
        }
    }

    /// <summary>S6.35: a write inside an open <see cref="Transaction{T}"/>; anything thrown takes back only this body.</summary>
    public T Inner<T>(Func<T> body)
    {
        Script("SAVEPOINT leaf_inner");
        try
        {
            T value = body();
            Script("RELEASE leaf_inner");
            return value;
        }
        catch
        {
            try { Script("ROLLBACK TO leaf_inner; RELEASE leaf_inner"); } catch (SqliteError) { }
            throw;
        }
    }

    private void Run(string sql, object?[] args, List<string?[]>? rows)
    {
        Check(Native.Prepare(_db, sql, -1, out IntPtr statement, IntPtr.Zero), "prepare");
        try
        {
            for (int i = 0; i < args.Length; i++)
            {
                int code = args[i] switch
                {
                    null => Native.BindNull(statement, i + 1),
                    string s => Native.BindText(statement, i + 1, s, -1, Transient),
                    int n => Native.BindInt64(statement, i + 1, n),
                    long n => Native.BindInt64(statement, i + 1, n),
                    _ => throw new ArgumentException("unsupported SQLite argument " + args[i]!.GetType().Name),
                };
                Check(code, "bind");
            }
            int columns = Native.ColumnCount(statement);
            while (true)
            {
                int code = Native.Step(statement);
                if (code == Done) break;
                if (code != Row) throw new SqliteError(code, "step");
                if (rows is null) continue;
                var row = new string?[columns];
                for (int c = 0; c < columns; c++)
                    row[c] = Native.ColumnType(statement, c) == TypeNull ? null : Marshal.PtrToStringUTF8(Native.ColumnText(statement, c));
                rows.Add(row);
            }
        }
        finally { Native.Finalize(statement); }
    }

    private static void Check(int code, string what)
    {
        if (code != Ok) throw new SqliteError(code, what);
    }

    public void Dispose()
    {
        if (_db != IntPtr.Zero) { Native.Close(_db); _db = IntPtr.Zero; }
    }

    private static class Native
    {
        private const string Dll = "winsqlite3.dll";

        [DllImport(Dll, EntryPoint = "sqlite3_open_v2", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr db, int flags, IntPtr vfs);

        [DllImport(Dll, EntryPoint = "sqlite3_close_v2", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int Close(IntPtr db);

        [DllImport(Dll, EntryPoint = "sqlite3_extended_result_codes", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int ExtendedResultCodes(IntPtr db, int on);

        [DllImport(Dll, EntryPoint = "sqlite3_busy_timeout", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int BusyTimeout(IntPtr db, int milliseconds);

        [DllImport(Dll, EntryPoint = "sqlite3_exec", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int Exec(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, IntPtr callback,
            IntPtr argument, IntPtr errorMessage);

        [DllImport(Dll, EntryPoint = "sqlite3_changes", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int Changes(IntPtr db);

        [DllImport(Dll, EntryPoint = "sqlite3_prepare_v2", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int Prepare(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int bytes,
            out IntPtr statement, IntPtr tail);

        [DllImport(Dll, EntryPoint = "sqlite3_bind_text", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int BindText(IntPtr statement, int index, [MarshalAs(UnmanagedType.LPUTF8Str)] string value,
            int bytes, IntPtr destructor);

        [DllImport(Dll, EntryPoint = "sqlite3_bind_int64", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int BindInt64(IntPtr statement, int index, long value);

        [DllImport(Dll, EntryPoint = "sqlite3_bind_null", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int BindNull(IntPtr statement, int index);

        [DllImport(Dll, EntryPoint = "sqlite3_step", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int Step(IntPtr statement);

        [DllImport(Dll, EntryPoint = "sqlite3_finalize", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int Finalize(IntPtr statement);

        [DllImport(Dll, EntryPoint = "sqlite3_column_count", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int ColumnCount(IntPtr statement);

        [DllImport(Dll, EntryPoint = "sqlite3_column_type", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int ColumnType(IntPtr statement, int index);

        [DllImport(Dll, EntryPoint = "sqlite3_column_text", CallingConvention = CallingConvention.Cdecl)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern IntPtr ColumnText(IntPtr statement, int index);
    }
}
