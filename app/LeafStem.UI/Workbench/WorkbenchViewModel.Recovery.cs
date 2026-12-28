using System.Globalization;
using AvaloniaEdit.Document;
using LeafStem.Core.Security;
using LeafStem.Engine.History;

namespace LeafStem.UI.Workbench;

/// <summary>S6.62 (G6 A): what the workbench keeps in the stem folder besides its settings: older versions (local-history) and what was
/// not saved when the program ended by itself (recovery). Text files, not encrypted.</summary>
public sealed class WorkbenchStorage(string folder)
{
    public static string HistoryIn(string data) => Path.Combine(StemFiles.Given(data, nameof(data)), "local-history");
    internal static string RecoveryIn(string data) => Path.Combine(StemFiles.Given(data, nameof(data)), "recovery");

    public long Size() => Bytes(HistoryIn(folder)) + Bytes(RecoveryIn(folder));

    private static long Bytes(string of)
    {
        try { return Directory.Exists(of) ? new DirectoryInfo(of).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>Deletes all of it, but not what a running workbench keeps for what is being typed now.</summary>
    public void Clear()
    {
        // a folder that is now a link to somewhere else: nothing there is deleted
        if (StemFiles.ReallyInside(HistoryIn(folder), folder)) new LocalHistoryService(HistoryIn(folder)).Clear();
        foreach (var lost in Lost(folder)) lost.ClearRecovery();
    }

    /// <summary>Each workbench has its own file, and while it runs a mark of Windows with the same name.</summary>
    internal static string Mark(string slot) => @"Global\LeafStem.Recovery." + slot;

    /// <summary>The files of workbenches that do not run any more.</summary>
    internal static List<SessionRecoveryService> Lost(string data)
    {
        string recovery = RecoveryIn(data);
        var lost = new List<SessionRecoveryService>();
        if (!Directory.Exists(recovery) || !StemFiles.ReallyInside(recovery, data)) return lost;
        // also of one that ended in the middle of writing: "session_1.json.0a1b2c3d.tmp"
        foreach (string slot in Directory.GetFiles(recovery, "session_*.json*").Select(f => Path.GetFileName(f)["session_".Length..]).Select(n => n[..n.IndexOf(".json", StringComparison.OrdinalIgnoreCase)]).Distinct())
        {
            if (Mutex.TryOpenExisting(Mark(slot), out var running)) running.Dispose();
            else lost.Add(new SessionRecoveryService(recovery, slot));
        }
        return lost;
    }
}

public sealed partial class WorkbenchViewModel
{
    private readonly string _slot = Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..8];
    private SessionRecoveryService? _recovery;
    private Mutex? _mark;
    private Task _kept = Task.CompletedTask;          // one writing after the other
    private bool _keeping, _offered, _leaving;
    private long _touched;

    /// <summary>So long after the last change it is kept; while the person types without a stop, at the latest after ten times as long.</summary>
    internal TimeSpan KeepPause { get; set; } = TimeSpan.FromSeconds(3);

    private async void KeepSoon()
    {
        _touched = Environment.TickCount64;
        if (_keeping || _services.DataFolder is null || _ending.IsCancellationRequested) return;
        _keeping = true;
        try
        {
            long seen;
            bool kept, said = false;
            do
            {
                long begun = Environment.TickCount64;
                do await Task.Delay(KeepPause / 10, _ending.Token);
                while (Environment.TickCount64 - _touched < KeepPause.TotalMilliseconds && Environment.TickCount64 - begun < 10 * KeepPause.TotalMilliseconds);
                seen = _touched;
                if (kept = await Keep()) continue;
                if (!said) Say(T("workbench.recover.notkept"));          // and it goes on trying
                said = true;
            }
            while (_touched != seen || !kept);
        }
        catch (OperationCanceledException) { }
        finally { _keeping = false; }
    }

    /// <summary>Writes what is not saved now, or deletes the file when there is nothing.</summary>
    private Task<bool> Keep()
    {
        if (_services.DataFolder is not { } data) return Task.FromResult(true);
        var tabs = Tabs.Where(t => t.Dirty && !t.Secret && !WorkbenchSecrets.Is(t.FullPath)).Select(t => (Tab: new RecoveredTabSnapshot
        {
            TabKey = t.FullPath, FullPath = t.FullPath, DisplayName = t.FileName, IsDirty = true, IsEditMode = true, CaretOffset = t.Caret, OpenedStamp = t.File?.Stamp, Encoding = t.File?.Encoding, LanguageExtension = Path.GetExtension(t.FullPath),
        }, Text: t.Document!.CreateSnapshot())).ToList();
        if (tabs.Count == 0 && _recovery is null) return Task.FromResult(true);
        if (_recovery is null)
        {
            _mark = new Mutex(false, WorkbenchStorage.Mark(_slot));          // before the file: another program must not take it for a lost one
            _recovery = new SessionRecoveryService(WorkbenchStorage.RecoveryIn(data), _slot);
        }
        var (recovery, root, active) = (_recovery, Root, Active is { } shown && !shown.Secret && !WorkbenchSecrets.Is(shown.FullPath) ? shown.FullPath : null);
        var job = _kept.ContinueWith(_ =>
        {
            try
            {
                if (tabs.Count == 0)
                {
                    recovery.ClearRecovery();
                    return true;
                }
                foreach (var (tab, text) in tabs) tab.UnsavedContent = text.Text;
                if (!StemFiles.ReallyInside(WorkbenchStorage.RecoveryIn(data), data)) return false;          // a link to somewhere else: it would not be found again
                return recovery.SaveSnapshot(new SessionRecoveryManifest { WorkspaceRoot = root, ActiveTabKey = active, Tabs = [.. tabs.Select(t => t.Tab)] });
            }
            catch (Exception e) when (e is SourceReadOnlyViolationException or IOException or UnauthorizedAccessException) { return false; }          // S6.64: said, and tried again
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        _kept = job;
        return job;
    }

    /// <summary>The program ends as it should: nothing is kept, unless something is not saved and the person was not asked.</summary>
    private void EndRecovery()
    {
        bool text = !_leaving && Tabs.Any(t => t.Dirty);
        if (text) _ = Keep();
        else if (_recovery is { } recovery) _kept = _kept.ContinueWith(_ =>
        {
            try { recovery.ClearRecovery(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }          // found and offered again next time
        }, TaskScheduler.Default);
        // what is not saved is worth a wait; a file that is only to be deleted is not
        if (_kept.Wait(TimeSpan.FromSeconds(text ? 5 : 1))) _mark?.Dispose();          // else Windows takes the mark when the program is gone
    }

    /// <summary>Asks once whether to take back what was not saved when the program ended by itself.</summary>
    public Task OfferRecovery() => Work(async () =>
    {
        if (_offered || !_services.OffersRecovery || _services.DataFolder is not { } data) return;
        _offered = true;
        var lost = await Task.Run(() => WorkbenchStorage.Lost(data).Select(s => (Service: s, s.LoadRecoverySession().Manifest)).Where(x => x.Manifest is not null)
            .OrderByDescending(x => x.Manifest!.SavedAtUtc).ToList());
        foreach (var (service, manifest) in lost)
        {
            if (_ending.IsCancellationRequested) return;
            var tabs = (manifest!.Tabs ?? []).Where(t => t is { UnsavedContent: not null, FullPath.Length: > 0 } && Path.IsPathFullyQualified(t.FullPath)).ToList();
            if (tabs.Count == 0)
            {
                await Task.Run(service.ClearRecovery);
                continue;
            }
            string when = manifest.SavedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            var (choice, _) = await Ask(() => Say("workbench.recover.ask", when) + "\n" + Names(tabs.Select(t => t.FullPath)), ["workbench.recover", "workbench.ask.discard", "workbench.recover.later"]);
            if (_ending.IsCancellationRequested) return;
            if (choice == 2) continue;
            if (choice == 0 && !(await TakeBack(manifest.WorkspaceRoot, tabs) && await Keep()))          // first kept again, then the old one goes
            {
                Say(T("workbench.recover.part"));
                continue;
            }
            await Task.Run(service.ClearRecovery);
        }
    });

    private async Task<bool> TakeBack(string? root, List<RecoveredTabSnapshot> tabs)
    {
        bool all = true;
        if (root is { Length: > 0 } && Path.IsPathFullyQualified(root) && !root.Equals(Root, StringComparison.OrdinalIgnoreCase)) await OpenFolder(root);
        foreach (var lost in tabs)
        {
            string path = Path.GetFullPath(lost.FullPath), text = lost.UnsavedContent!;
            if (Tabs.Any(t => t.Dirty && t.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase)))
            {
                all = false;          // something newer is there
                continue;
            }
            var tab = _tabs.OpenOrSelect(path);
            await Read(tab);
            if (!Tabs.Contains(tab) || tab.File is not { } disk) return false;
            if (disk.Text == text) continue;
            bool same = disk.Text is not null && disk.Stamp == lost.OpenedStamp;
            // what it was when it was opened: only such a file can have been edited, whatever is on the disk now
            var opened = new WorkbenchFile(path, FileLook.Full, disk.Text ?? "", lost.Encoding is "UTF-8 BOM" ? "UTF-8 BOM" : "UTF-8", disk.LineEnds, disk.Size, disk.WrittenUtc) { Stamp = lost.OpenedStamp ?? "" };
            if (disk.Text is null) await Put(tab, opened, ++tab.Reading);
            if (tab.Document is not { } document || tab.Dirty)          // typed meanwhile: that is newer
            {
                all = false;
                continue;
            }
            if (disk.Text is null) (tab.Gone, tab.Outside) = (disk.Look == FileLook.Missing, disk.Look == FileLook.Missing ? null : disk);
            document.Replace(0, document.TextLength, text);
            document.UndoStack.DiscardOriginalFileMarker();
            if (disk.Text is not null && !same) (tab.Outside, tab.File) = (disk, opened);
            (tab.Editing, tab.Secret) = (true, await Task.Run(() => WorkbenchSecrets.Leads(path)));
            if (tab.Secret) all = false;          // it is not kept again, so what is there must stay
            tab.Caret = Math.Clamp(lost.CaretOffset, 0, text.Length);
        }
        Raise(WorkbenchChange.Tabs);
        Raise(WorkbenchChange.Document);
        return all;
    }
}
