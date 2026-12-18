using System.IO;
using System.Runtime.InteropServices;

namespace TokenPulse;

/// <summary>Read-only metadata snapshots. No message text or log bodies leave SQLite.</summary>
internal static class LocalDb
{
    public static List<(string Id, string Path, string Model, bool Agent, string Project)> Sessions(
        string root, long sinceMs) =>
        Query(root, "state", sinceMs, """
            SELECT id, rollout_path, model, COALESCE(agent_path, '') <> '', cwd
            FROM threads
            WHERE updated_at >= ?1 / 1000 - 2 AND rollout_path <> ''
            ORDER BY updated_at DESC, id DESC
            """, s => (Text(s, 0), Text(s, 1), Text(s, 2), sqlite3_column_int64(s, 3) != 0,
                        ProjectName(Text(s, 4))));

    public static List<(string Id, long At, bool Done)> Events(string root, long sinceMs) =>
        Query(root, "logs", sinceMs, """
            SELECT thread_id, ts * 1000 + ts_nanos / 1000000,
                   instr(feedback_log_body, 'handle_output_item_done') > 0
            FROM logs
            WHERE ts >= ?1 / 1000 AND ts * 1000 + ts_nanos / 1000000 >= ?1
              AND target = 'codex_core::stream_events_utils' AND thread_id <> ''
            ORDER BY ts, ts_nanos, id
            """, s => (Text(s, 0), sqlite3_column_int64(s, 1), sqlite3_column_int64(s, 2) != 0));

    private static string ProjectName(string cwd)
    {
        if (string.IsNullOrWhiteSpace(cwd)) return "";
        var path = cwd.TrimEnd('\\', '/');
        return path.Length <= (Path.GetPathRoot(cwd)?.Length ?? 0) ? "" : Path.GetFileName(path);
    }

    private static string Latest(string root, string name)
    {
        int latest = -1;
        string? selected = null;
        foreach (var path in Directory.EnumerateFiles(root, name + "_*.sqlite"))
        {
            var suffix = Path.GetFileNameWithoutExtension(path).AsSpan(name.Length + 1);
            if (suffix.IsEmpty || suffix.ContainsAnyExceptInRange('0', '9') ||
                !int.TryParse(suffix, out var version) || version <= latest) continue;
            selected = path;
            latest = version;
        }
        return selected ?? throw new InvalidOperationException($"未找到 Codex {name} 数据库");
    }

    private static List<T> Query<T>(string root, string name, long sinceMs, string sql, Func<nint, T> read)
    {
        const int ReadOnly = 1, Row = 100, Done = 101;
        nint db = 0, stmt = 0;
        try
        {
            Check(sqlite3_open_v2(Latest(root, name), out db, ReadOnly, 0));
            Check(sqlite3_busy_timeout(db, 150));
            Check(sqlite3_prepare_v2(db, sql, -1, out stmt, 0));
            Check(sqlite3_bind_int64(stmt, 1, sinceMs));
            var result = new List<T>();
            int rc;
            while ((rc = sqlite3_step(stmt)) == Row) result.Add(read(stmt));
            if (rc != Done) Check(rc);
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                                   DllNotFoundException or EntryPointNotFoundException)
        {
            throw new InvalidOperationException($"无法读取 Codex {name} 数据库", ex);
        }
        finally
        {
            if (stmt != 0) sqlite3_finalize(stmt);
            if (db != 0) sqlite3_close(db);
        }

        void Check(int code)
        {
            if (code != 0)
                throw new InvalidOperationException($"Codex {name} 读取失败 (SQLite {code})");
        }
    }

    private static string Text(nint stmt, int column) =>
        Marshal.PtrToStringUTF8(sqlite3_column_text(stmt, column)) ?? "";

    private const string Lib = "winsqlite3.dll";
    private const CallingConvention Cdecl = CallingConvention.Cdecl;
    private const DllImportSearchPath System32 = DllImportSearchPath.System32;

    [DllImport(Lib, CallingConvention = Cdecl), DefaultDllImportSearchPaths(System32)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string file, out nint db, int flags, nint vfs);
    [DllImport(Lib, CallingConvention = Cdecl), DefaultDllImportSearchPaths(System32)]
    private static extern int sqlite3_busy_timeout(nint db, int ms);
    [DllImport(Lib, CallingConvention = Cdecl), DefaultDllImportSearchPaths(System32)]
    private static extern int sqlite3_prepare_v2(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int bytes, out nint stmt, nint tail);
    [DllImport(Lib, CallingConvention = Cdecl), DefaultDllImportSearchPaths(System32)]
    private static extern int sqlite3_bind_int64(nint stmt, int index, long value);
    [DllImport(Lib, CallingConvention = Cdecl), DefaultDllImportSearchPaths(System32)]
    private static extern int sqlite3_step(nint stmt);
    [DllImport(Lib, CallingConvention = Cdecl), DefaultDllImportSearchPaths(System32)]
    private static extern nint sqlite3_column_text(nint stmt, int column);
    [DllImport(Lib, CallingConvention = Cdecl), DefaultDllImportSearchPaths(System32)]
    private static extern long sqlite3_column_int64(nint stmt, int column);
    [DllImport(Lib, CallingConvention = Cdecl), DefaultDllImportSearchPaths(System32)]
    private static extern int sqlite3_finalize(nint stmt);
    [DllImport(Lib, CallingConvention = Cdecl), DefaultDllImportSearchPaths(System32)]
    private static extern int sqlite3_close(nint db);
}
