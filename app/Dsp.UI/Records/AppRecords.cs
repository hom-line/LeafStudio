using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.UI.Records;

/// <summary>One thing a mode tells the shell to record (spec 2.2): "open" (①②③ sources loaded: the folder, or ③'s one
/// file), "export" (①②③ PDF exported) or "translate" (④ export other than the work file; <see cref="Prompt"/> true
/// only for the translated and the side-by-side PDF). Pages and sources as the Tk version counts them.</summary>
public sealed record ActivityRecord(string Kind, string Path, int Pages, int Sources, string Mode, bool Prompt = true);

/// <summary>S4.13a: the shell's records (history, usage statistics, the first-launch notice) in one place, as
/// community_ui._after_export and history_ui._history_record_open. Every method swallows its own errors (a locked
/// or full disk never stops the work, spec 2.2). Thread: the UI thread (the files are small; history refresh, which
/// reads every recorded file's dates, is the history page's background work).</summary>
public sealed class AppRecords
{
    private readonly Func<double> _now;

    /// <summary>The records in <paramref name="dataDir"/> (history.json, usage_stats.json,
    /// community_preferences.json); <paramref name="now"/> = seconds since 1970 (UTC), tests pass a fake clock.</summary>
    public AppRecords(string dataDir, Func<double>? now = null)
    {
        DataDir = dataDir;
        _now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0);
        History = new History(System.IO.Path.Combine(dataDir, "history.json"));
        Stats = new UsageStats(System.IO.Path.Combine(dataDir, "usage_stats.json"));
        Community = new CommunityPreferences(System.IO.Path.Combine(dataDir, "community_preferences.json"));
    }

    /// <summary>The real ones: <see cref="AppStore.DefaultDataDir"/> (D168 A: shared with the Tk version).</summary>
    public static AppRecords Default() => new(AppStore.DefaultDataDir());

    public string DataDir { get; }
    public History History { get; }
    public UsageStats Stats { get; }
    public CommunityPreferences Community { get; }
    public double Now() => _now();

    /// <summary>Raised on the UI thread after the history changed (a record added, removed, cleared, turned on or off),
    /// so the home page's 最近 row refreshes.</summary>
    public event Action? HistoryChanged;

    /// <summary>Records <paramref name="record"/>: the history item (kind as given, app version
    /// <see cref="AppInfo.ProductVersion"/>), and the statistics: "open" = a document opened; "export" = a PDF export
    /// (pages); "translate" = a translation export. Returns the support prompt's reason when one is due, the prompt is
    /// enabled (使用統計 switch) and <see cref="ActivityRecord.Prompt"/> is true; else null.</summary>
    public string? Record(ActivityRecord record)
    {
        double now = Now();
        try
        {
            if (History.Add(record.Kind, record.Path, record.Pages, record.Sources, record.Mode, AppInfo.ProductVersion, now) is not null)
                RaiseHistoryChanged();
        }
        catch (Exception e) when (IsDiskProblem(e)) { }
        string? reason = null;
        try
        {
            switch (record.Kind)
            {
                case "open":
                    Stats.DocumentOpened(now);
                    break;
                case "export":
                    reason = Stats.RecordExport(record.Pages, "pdf", now);
                    break;
                case "translate":
                    reason = Stats.RecordExport(record.Pages, "translation", now);
                    break;
            }
            // community_ui._after_export: the Tk record_export answers even when the prompt is off
            if (!Stats.PromptEnabled) reason = null;
        }
        catch (Exception e) when (IsDiskProblem(e)) { reason = null; }
        if (record.Kind is "export" or "translate") RaiseSyncWorthy();
        return record.Prompt ? reason : null;
    }

    /// <summary>Leaf started / its window closed (UsageStats.start_session / end_session).</summary>
    public void SessionStarted()
    {
        try { Stats.StartSession(Now()); }
        catch (Exception e) when (IsDiskProblem(e)) { }
    }

    public void SessionEnded()
    {
        try { Stats.EndSession(Now()); }
        catch (Exception e) when (IsDiskProblem(e)) { }
    }

    internal void RaiseHistoryChanged() => HistoryChanged?.Invoke();

    /// <summary>S4.15 (D199 A): raised after an export (PDF or translation) and after a history item was removed, the
    /// two moments the Tk version schedules a quiet sync (community_ui._after_export, history_ui remove).</summary>
    public event Action? SyncWorthy;
    internal void RaiseSyncWorthy() => SyncWorthy?.Invoke();

    internal static bool IsDiskProblem(Exception e) =>
        e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Text.Json.JsonException;
}
