using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;

namespace DuplexScanPDF.Shell.UI.Sync;

/// <summary>S4.15 automation names (contract for T129).</summary>
public static class SyncNames
{
    public const string Window = "AccountSyncWindow", Status = "SyncStatus", Last = "SyncLast", Now = "SyncNow", Contents = "SyncContents",
        Folder = "SyncFolder", Google = "SyncGoogle", Stop = "SyncStop", Privacy = "SyncPrivacy", Busy = "SyncBusy";
    public const string ContentsWindow = "SyncContentsWindow", CategoryPrefix = "SyncCategory_", Agree = "SyncAgree", Save = "SyncSave", Cancel = "SyncCancel", Where = "SyncWhere";
    public const string ClientWindow = "SyncClientWindow", ClientChoose = "SyncClientChoose", ClientGuide = "SyncClientGuide", ClientCancel = "SyncClientCancel";
    public const string SignInWindow = "SyncSignInWindow", SignInCancel = "SyncSignInCancel";
    public const string StopWindow = "SyncStopWindow", StopYes = "SyncStopYes", StopNo = "SyncStopNo", StopCancel = "SyncStopCancel";
    public const string MessageWindow = "SyncMessageWindow", MessageText = "SyncMessageText", MessageOk = "SyncMessageOk";
    // S6.83r (S2, S4, S7 A)
    public const string Mode = "SyncMode", ModeHint = "SyncModeHint", Delete = "SyncDeleteRemote";
    public const string StartWindow = "SyncStartWindow", StartText = "SyncStartText", StartMerge = "SyncStartMerge", StartCloud = "SyncStartCloud", StartThis = "SyncStartThis", StartCancel = "SyncStartCancel";
    public const string DeleteWindow = "SyncDeleteWindow", DeleteYes = "SyncDeleteYes", DeleteCancel = "SyncDeleteCancel";
    /// <summary>S6.83u (G2 A): what the other side holds, in the 刪除雲端上的 Leaf 資料 window.</summary>
    public const string DeleteCounts = "SyncDeleteCounts";
    // S6.83s (N1, N8 A)
    public const string Chats = "SyncCategory_chats";          // S6.83t (C1 A)
    /// <summary>S6.83v (H5 A): 手寫記憶, off by default; the note when this computer's 本機記憶 is off (H1 A); the 清除 question (H4 A).</summary>
    public const string Handwriting = "SyncCategory_handwriting", HandwritingOff = "SyncHandwritingOff";
    public const string Projects = "SyncCategory_projects";          // S6.83w
    public const string ClearWindow = "SyncHwClearWindow", ClearYes = "SyncHwClearYes", ClearKeep = "SyncHwClearKeep", ClearLater = "SyncHwClearLater";
    public const string Notes = "SyncCategory_notes", NotesFolderPrefix = "SyncNotesFolder_", NotesAskWindow = "SyncNotesAskWindow";
}

/// <summary>S4.15 (D197 A): 「帳號與同步」, opened by the 同步 row's 設定 on the components card. Its items are the Tk
/// 「帳號 ▾」 menu's nine, in the same order and with the same grey states: status (grey), last sync (grey), 立即同步,
/// 同步內容…, 使用同步資料夾…, 連結 Google 帳號…, 停止同步…, 同步說明與隱私. The dialogs are Tk's (the consent / contents
/// window, the client-missing window, the sign-in wait, the stop question, the messages) as small Leaf windows. All
/// file and network work runs in the background.</summary>
public sealed class AccountSyncWindow : Window
{
    private readonly ShellViewModel _shell;
    private readonly AccountSync _sync;
    private readonly TextBlock _status, _last, _busy, _mode, _modeHint;
    private readonly LeafButton _now, _contents, _folder, _google, _stop, _privacy, _delete;

    private string T(string key) => _shell.T(key);
    private bool English => ShellText.EnglishBase(_shell.Language);

    /// <summary>ACCOUNT_MENU A4: opened from Leaf Chat's account menu, with what was picked there started at once
    /// (<c>now</c>, <c>contents</c>, <c>folder</c>, <c>google</c>, <c>stop</c>; anything else: only the window).
    /// The same steps as the window's own buttons: the same questions and messages.</summary>
    public AccountSyncWindow(ShellViewModel shell, AccountSync sync, string? start) : this(shell, sync)
    {
        Opened += (_, _) =>
        {
            switch (start)
            {
                case "now": if (_now.IsEnabled) _ = SyncNow(); break;
                case "contents": _ = Contents(null, ""); break;
                case "folder": _ = FolderSetup(); break;
                case "google": _ = GoogleConnect(); break;
                case "stop": if (_stop.IsEnabled) _ = StopSync(); break;
            }
        };
    }

    public AccountSyncWindow(ShellViewModel shell, AccountSync sync)
    {
        _shell = shell;
        _sync = sync;
        Name = SyncNames.Window;
        RecordsUi.Dress(this, T("sync.title"), 560);
        _status = RecordsUi.Label(SyncNames.Status, "", wrap: true, token: "Muted");
        _last = RecordsUi.Label(SyncNames.Last, "", wrap: true, token: "Muted");
        _busy = RecordsUi.Label(SyncNames.Busy, "", LeafMetrics.Small, wrap: true, token: "Muted");
        _now = Item(SyncNames.Now, "sync.now", () => _ = SyncNow());
        _contents = Item(SyncNames.Contents, "sync.contents", () => _ = Contents(null, ""));
        _folder = Item(SyncNames.Folder, "sync.folder", () => _ = FolderSetup());
        _google = Item(SyncNames.Google, "sync.google", () => _ = GoogleConnect());
        _stop = Item(SyncNames.Stop, "sync.stop", () => _ = StopSync());
        _privacy = Item(SyncNames.Privacy, "sync.privacy", () => _ = Message(T("sync.privacy"), PrivacyText()));
        _delete = Item(SyncNames.Delete, "sync.delete", () => _ = DeleteRemote());          // S6.83r (S7 A)
        // S6.83r (S2 A): 訪客模式 named at the top: everything works without an account, the data only on this computer
        _mode = RecordsUi.Label(SyncNames.Mode, "", wrap: true);
        _mode.FontWeight = FontWeight.SemiBold;
        _modeHint = RecordsUi.Label(SyncNames.ModeHint, T("sync.mode.guest.hint"), LeafMetrics.Small, wrap: true, token: "Muted");
        var list = new StackPanel
        {
            Spacing = 6,
            Children = { _mode, _modeHint, Separator(), _status, _last, Separator(), _now, _contents, Separator(), _folder, _google, Separator(), _stop, _delete, _privacy, _busy },
        };
        Content = new ScrollViewer { Content = new Border { Padding = new Thickness(20, 16), Child = list } };
        RequestedThemeVariant = Avalonia.Application.Current?.ActualThemeVariant;
        _sync.Changed += Refresh;
        _sync.Finished += OnFinished;
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
        Closed += (_, _) => { _sync.Changed -= Refresh; _sync.Finished -= OnFinished; };
        _sync.Reload();
        Refresh();
    }

    private LeafButton Item(string name, string key, Action action)
    {
        var b = RecordsUi.Button(name, T(key), LeafButtonKind.Secondary, _shell.Prefs, English, action);
        b.HorizontalAlignment = HorizontalAlignment.Stretch;
        b.HorizontalContentAlignment = HorizontalAlignment.Left;
        AutomationProperties.SetName(b, T(key));
        return b;
    }

    private static LeafButton Btn(string name, string text, LeafButtonKind kind, UiPrefs? prefs, bool english, Action action)
    {
        var b = RecordsUi.Button(name, text, kind, prefs, english, action);
        AutomationProperties.SetName(b, text);
        return b;
    }

    private static Control Separator()
    {
        var s = new Border { Height = 1, Margin = new Thickness(0, 4) };
        s[!Border.BackgroundProperty] = Leaf.Res("Border");
        return s;
    }

    private void Refresh()
    {
        _status.Text = _sync.StatusText();
        _last.Text = _sync.LastText();
        bool on = _sync.Settings.Provider != "none";
        _now.IsEnabled = on && !_sync.Running;
        _stop.IsEnabled = on;
        _delete.IsEnabled = on;
        var s = _sync.Settings;
        _mode.Text = s.Provider switch
        {
            "folder" => string.Format(T("sync.mode.folder"), s.Folder),
            "google" => string.Format(T("sync.mode.google"), s.Account.Length > 0 ? s.Account : T("sync.provider.google")),
            _ => T("sync.mode.guest"),
        };
        _modeHint.IsVisible = !on;
        _busy.Text = _sync.Running ? T("sync.running") : "";
        _busy.IsVisible = _busy.Text.Length > 0;
    }

    private string PrivacyText() =>
        T("sync.privacy.p1") + "\n\n" + T("sync.privacy.never") + _sync.NeverText() + "\n\n" + T("sync.privacy.p3") + "\n\n" + T("sync.privacy.p4")
        + "\n\n" + T("sync.privacy.notes") + "\n\n" + T("sync.privacy.chats") + "\n\n" + T("sync.privacy.handwriting")
        + "\n\n" + T("sync.privacy.projects");          // S6.83s, S6.83t, S6.83v, S6.83w

    // ------------------------------------------------------------------ running
    private bool _waitingManual;

    private async Task SyncNow()
    {
        _waitingManual = true;
        var task = _sync.SyncNow(quiet: false);
        Refresh();
        if (await task is null) _waitingManual = false;
    }

    private void OnFinished(SyncOutcome outcome)
    {
        Refresh();
        if (outcome.Quiet || !_waitingManual) return;
        _waitingManual = false;
        if (outcome.Code is { } code) { _ = Message(T("sync.dialog"), _sync.Message(code, outcome.Detail)); return; }
        var r = outcome.Report!;
        string msg = string.Format(T("sync.done"), r.Devices, r.HistoryItems);
        if (r.Changed.Contains("settings")) msg += "\n" + T("sync.done.settings");
        if (outcome.Notes is { } n)
        {   // S6.83s
            msg += "\n" + string.Format(T("sync.done.notes"), n.Uploaded, n.Downloaded, n.Conflicts, n.Removed);
            if (n.Skipped > 0) msg += "\n" + string.Format(T("sync.done.notes.open"), n.Skipped);
            if (n.TooBig.Count > 0) msg += "\n" + T("sync.done.notes.big") + string.Join("、", n.TooBig.Select(k => k[(k.IndexOf('/') + 1)..]));
        }
        if (outcome.Chats is { } c)
        {   // S6.83t
            msg += "\n" + string.Format(T("sync.done.chats"), c.Uploaded, c.Downloaded, c.Conflicts, c.Removed);
            if (c.Skipped > 0) msg += "\n" + string.Format(T("sync.done.chats.open"), c.Skipped);
        }
        if (outcome.Handwriting is { } h)
        {   // S6.83v (H6 A: what came in; H1 A: 本機記憶 off; H4 A: cleared as the other computer did)
            if (h.Off) msg += "\n" + T("sync.done.handwriting.off");
            else if (!h.ClearWait) msg += "\n" + string.Format(T("sync.done.handwriting"), h.Glyphs + h.Chars + h.Confirmed, h.Phrases);
            if (h.Cleared && h.Backup is { } hb) msg += "\n" + string.Format(T("sync.done.handwriting.cleared"), hb);
            else if (h.Backup is { } hk) msg += "\n" + string.Format(T("sync.done.handwriting.backup"), hk);
        }
        if (outcome.Projects is { } pj)
        {   // S6.83w
            if (pj.Error is { } pe) msg += "\n" + string.Format(T("sync.done.projects.error"), pe);
            else msg += "\n" + string.Format(T("sync.done.projects"), pj.Sent, pj.Projects, pj.Notes, pj.Files);
            if (pj.Copies > 0) msg += "\n" + string.Format(T("sync.done.projects.copies"), pj.Copies);
            if (pj.Busy > 0) msg += "\n" + string.Format(T("sync.done.projects.busy"), pj.Busy);
            if (pj.Skipped > 0) msg += "\n" + string.Format(T("sync.done.projects.skipped"), pj.Skipped);
            if (pj.PutAway > 0) msg += "\n" + string.Format(T("sync.done.projects.putaway"), pj.PutAway);
        }
        if (_backupNote is { } backup) msg += "\n\n" + string.Format(T("sync.start.backup"), backup);          // S6.83r
        _backupNote = null;
        var shown = Message(T("sync.dialog"), msg);
        bool hwWait = outcome.Handwriting?.ClearWait == true;
        if (outcome.NotesWait || hwWait) _ = AfterMessage(shown, outcome.NotesWait, hwWait);
    }

    private async Task AfterMessage(Task shown, bool notes = true, bool handwriting = false)
    {
        await shown;
        if (notes) await AskNotes();
        if (handwriting) await AskHandwritingClear();
    }

    /// <summary>S6.83v (H4 A): 「另一台電腦清除了手寫記憶，這台也要清除嗎？」 清除 (this computer's files to _to_delete first) / 保留 (they go up
    /// again) / 以後再說 (the handwriting waits for the next 立即同步).</summary>
    private async Task AskHandwritingClear()
    {
        var current = ViewContinuation.Capture(this);
        var win = Small(SyncNames.ClearWindow, T("sync.hwclear.title"), 520);
        var yes = Btn(SyncNames.ClearYes, T("sync.hwclear.yes"), LeafButtonKind.Secondary, _shell.Prefs, English, () => win.Close("clear"));
        var keep = Btn(SyncNames.ClearKeep, T("sync.hwclear.keep"), LeafButtonKind.Primary, _shell.Prefs, English, () => win.Close("keep"));
        var later = Btn(SyncNames.ClearLater, T("sync.hwclear.later"), LeafButtonKind.Secondary, _shell.Prefs, English, () => win.Close("later"));
        later.IsCancel = true;
        keep.IsDefault = true;
        win.Content = Pad(new StackPanel
        {
            Spacing = 10,
            Children = { Heading(T("sync.hwclear.ask")), RecordsUi.Label("", T("sync.hwclear.note"), LeafMetrics.Small, wrap: true, token: "Muted"), Buttons(later, yes, keep) },
        });
        string? answer = await win.ShowDialog<string?>(this);
        if (!current() || answer is not ("clear" or "keep")) return;
        _waitingManual = true;
        var task = _sync.SyncHandwritingClear(answer == "clear");
        Refresh();
        if (await task is null) _waitingManual = false;
    }

    /// <summary>S6.83s (N8 A): both sides already have notes and none were synced yet: 合併 / 只用另一邊的 / 只用這台的 for the notes;
    /// 取消 leaves them (they wait for the next 立即同步).</summary>
    private async Task AskNotes()
    {
        var current = ViewContinuation.Capture(this);
        _sync.Choosing = true;
        try
        {
            var (peek, code, _) = await _sync.Peek();
            if (!current() || code is not null || peek is null) return;
            string counts = string.Join("\n", new[]
            {
                peek.Notes is { } np && NotesSync.NeedsAsk(np) ? string.Format(T("sync.start.notes"), np.Remote, np.Local) : "",
                peek.Chats is { } cp && NotesSync.NeedsAsk(cp) ? string.Format(T("sync.start.chats"), cp.Remote, cp.Local) : "",
                peek.Projects is { NeedsAsk: true } pp          // S6.83w (P7 A)
                    ? string.Format(T("sync.start.projects"), pp.RemoteProjects, pp.RemoteNotes, pp.RemoteFiles, pp.LocalProjects, pp.LocalNotes, pp.LocalFiles) : "",
            }.Where(x => x.Length > 0));
            if (counts.Length == 0) { _sync.Release(); return; }
            string? answer = await AskStart(SyncNames.NotesAskWindow, counts);
            _sync.Release();
            if (!current() || answer is null or "cancel") return;
            var how = answer switch { "cloud" => SyncStart.Cloud, "this" => SyncStart.This, _ => SyncStart.Merge };
            _waitingManual = true;
            var task = _sync.SyncNotesFirst(how);
            _backupNote = _sync.LastBackup;
            Refresh();
            if (await task is null) _waitingManual = false;
        }
        finally { _sync.Choosing = false; }
    }

    /// <summary>The 開始同步 window: the counts, then 合併 / 只用另一邊的 / 只用這台的 / 取消.</summary>
    private Task<string?> AskStart(string name, string counts)
    {
        var win = Small(name, T("sync.start.title"), 560);
        var text = RecordsUi.Label(SyncNames.StartText, counts, wrap: true);
        var merge = Btn(SyncNames.StartMerge, T("sync.start.merge"), LeafButtonKind.Primary, _shell.Prefs, English, () => win.Close("merge"));
        var cloud = Btn(SyncNames.StartCloud, T("sync.start.cloud"), LeafButtonKind.Secondary, _shell.Prefs, English, () => win.Close("cloud"));
        var mine = Btn(SyncNames.StartThis, T("sync.start.this"), LeafButtonKind.Secondary, _shell.Prefs, English, () => win.Close("this"));
        var cancel = Btn(SyncNames.StartCancel, T("sync.cancel"), LeafButtonKind.Secondary, _shell.Prefs, English, () => win.Close("cancel"));
        cancel.IsCancel = true;
        win.Content = Pad(new StackPanel
        {
            Spacing = 10,
            Children = { Heading(T("sync.start.ask")), text, RecordsUi.Label("", T("sync.start.note"), LeafMetrics.Small, wrap: true, token: "Muted"), Buttons(cancel, mine, cloud, merge) },
        });
        return win.ShowDialog<string?>(this);
    }

    // ------------------------------------------------------------------ consent / contents
    /// <summary>_sync_contents_dialog: with <paramref name="provider"/> it is the first-time consent window. Returns
    /// true when the user agreed (consent) or saved (contents).</summary>
    private async Task<bool> Contents(string? provider, string folder)
    {
        bool first = provider is not null;
        var win = Small(SyncNames.ContentsWindow, T(first ? "sync.consent.title" : "sync.contents.title"), 560);
        var box = new StackPanel { Spacing = 6 };
        box.Children.Add(Heading(T("sync.contents.ask")));
        if (first)
        {
            string where = provider == "folder" ? folder : T("sync.to.google");
            box.Children.Add(RecordsUi.Label(SyncNames.Where, string.Format(T("sync.to"), where), LeafMetrics.Small, wrap: true, token: "Muted"));
        }
        var checks = new Dictionary<string, CheckBox>(StringComparer.Ordinal);
        foreach (string key in SyncCore.CategoryKeys)
        {
            var c = RecordsUi.Check(SyncNames.CategoryPrefix + key, T("sync.cat." + key));
            c.IsChecked = _sync.Settings.Category(key);
            checks[key] = c;
            box.Children.Add(c);
        }
        // S6.83s (N1 A): the notes, and which notes folders (all ticked by default)
        var notesState = _sync.Notes.Load();
        var notes = RecordsUi.Check(SyncNames.Notes, T("sync.cat.notes"));
        notes.IsChecked = notesState.On;
        box.Children.Add(notes);
        var folderChecks = new Dictionary<string, CheckBox>(StringComparer.OrdinalIgnoreCase);
        var folders = new StackPanel { Spacing = 4, Margin = new Thickness(24, 0, 0, 0) };
        foreach (var (name, path) in await Task.Run(_sync.Notes.Folders))
        {
            var c = RecordsUi.Check(SyncNames.NotesFolderPrefix + name, name);
            ToolTip.SetTip(c, path);
            c.IsChecked = !notesState.Folders.TryGetValue(name, out bool on) || on;
            folderChecks[name] = c;
            folders.Children.Add(c);
        }
        folders.Children.Add(RecordsUi.Label("", T("sync.notes.note"), LeafMetrics.Small, wrap: true, token: "Muted"));
        void NotesOn() => folders.IsEnabled = notes.IsChecked == true;
        notes.IsCheckedChanged += (_, _) => NotesOn();
        NotesOn();
        box.Children.Add(folders);
        // S6.83t (C1 A): Leaf Chat's conversations, off by default
        var chats = RecordsUi.Check(SyncNames.Chats, T("sync.cat.chats"));
        chats.IsChecked = _sync.Chats.Load().On;
        box.Children.Add(chats);
        // S6.83v (H5 A): the handwriting memory, off by default; nothing travels while this computer's 本機記憶 is off (H1 A)
        var handwriting = RecordsUi.Check(SyncNames.Handwriting, T("sync.cat.handwriting"));
        handwriting.IsChecked = _sync.Handwriting.Load().On;
        box.Children.Add(handwriting);
        if (!await Task.Run(_sync.Handwriting.MemoryOn))
            box.Children.Add(RecordsUi.Label(SyncNames.HandwritingOff, T("sync.handwriting.off"), LeafMetrics.Small, wrap: true, token: "Muted"));
        // S6.83w (P7 A): the 專案 page's projects, off by default
        var projects = RecordsUi.Check(SyncNames.Projects, T("sync.cat.projects"));
        projects.IsChecked = _sync.Projects.Load().On;
        box.Children.Add(projects);
        box.Children.Add(RecordsUi.Label("", T("sync.projects.note"), LeafMetrics.Small, wrap: true, token: "Muted"));
        box.Children.Add(Heading(T("sync.never.heading")));
        box.Children.Add(RecordsUi.Label("", _sync.NeverText(), LeafMetrics.Small, wrap: true, token: "Muted"));
        box.Children.Add(RecordsUi.Label("", T("sync.contents.note"), LeafMetrics.Small, wrap: true, token: "Muted"));
        var ok = Btn(first ? SyncNames.Agree : SyncNames.Save, T(first ? (provider == "google" ? "sync.agree.google" : "sync.agree") : "sync.save"),
            LeafButtonKind.Primary, _shell.Prefs, English, () => win.Close(true));
        var cancel = Btn(SyncNames.Cancel, T("sync.cancel"), LeafButtonKind.Secondary, _shell.Prefs, English, () => win.Close(false));
        cancel.IsCancel = true;
        box.Children.Add(Buttons(cancel, ok));
        win.Content = Pad(box);
        var current = ViewContinuation.Capture(this);
        if (!await win.ShowDialog<bool>(this) || !current()) return false;
        var cats = checks.ToDictionary(p => p.Key, p => p.Value.IsChecked == true, StringComparer.Ordinal);
        bool notesOn = notes.IsChecked == true, chatsOn = chats.IsChecked == true, hwOn = handwriting.IsChecked == true, projectsOn = projects.IsChecked == true;
        var ticked = folderChecks.ToDictionary(p => p.Key, p => p.Value.IsChecked == true, StringComparer.OrdinalIgnoreCase);
        await Task.Run(() =>
        {
            _sync.WriteContents(cats, first, provider == "folder" ? folder : null);
            var st = _sync.Notes.Load();
            st.On = notesOn;
            foreach (var (k, v) in ticked) st.Folders[k] = v;
            _sync.Notes.Save(st);
            var cs = _sync.Chats.Load();
            cs.On = chatsOn;
            _sync.Chats.Save(cs);
            var hs = _sync.Handwriting.Load();
            hs.On = hwOn;
            _sync.Handwriting.Save(hs);
            var ps = _sync.Projects.Load();
            ps.On = projectsOn;
            _sync.Projects.Save(ps);
        });
        _sync.ContentsSaved(first);
        return current();
    }

    // ------------------------------------------------------------------ folder
    /// <summary>_sync_folder_setup: asks for a folder (starting at a guessed Google Drive folder), checks it (it must
    /// exist and must not be the program's own settings folder), then the consent window; 同意 starts the sync.</summary>
    private async Task FolderSetup()
    {
        var current = ViewContinuation.Capture(this);
        var guesses = await Task.Run(() => SyncCore.GuessGoogleDriveFolders());
        if (!current()) return;
        string? folder = _shell.Services.PickSyncFolder is { } pick ? await pick(guesses.FirstOrDefault()) : await PickFolder(guesses.FirstOrDefault());
        if (folder is null || !current()) return;
        if (_sync.CheckFolder(folder) is { } problem)
        {
            await Message(T("sync.dialog"), problem);
            return;
        }
        if (await Contents("folder", folder)) await FirstSync();
    }

    private async Task<string?> PickFolder(string? start)
    {
        if (StorageProvider is not { CanPickFolder: true } sp) return null;
        IStorageFolder? at = start is null ? null : await sp.TryGetFolderFromPathAsync(start);
        var picked = await sp.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = T("sync.folder.pick"), AllowMultiple = false, SuggestedStartLocation = at });
        return picked.FirstOrDefault()?.TryGetLocalPath();
    }

    // ------------------------------------------------------------------ Google
    /// <summary>_google_connect: without a client, the client-missing window; else the consent window, then the
    /// browser sign-in.</summary>
    private async Task GoogleConnect()
    {
        var current = ViewContinuation.Capture(this);
        var client = await Task.Run(_sync.FindClient);
        if (!current()) return;
        if (client is null)
        {
            if (await ClientMissing() && current()) await GoogleConnect();
            return;
        }
        if (!await Contents("google", "")) return;
        await SignIn(client);
    }

    /// <summary>_google_client_missing: true when a client file was chosen and installed.</summary>
    private async Task<bool> ClientMissing()
    {
        var win = Small(SyncNames.ClientWindow, T("sync.google.title"), 600);
        var box = new StackPanel { Spacing = 8 };
        box.Children.Add(Heading(T("sync.client.heading")));
        box.Children.Add(RecordsUi.Label("", T("sync.client.p1"), wrap: true));
        foreach (string k in new[] { "sync.client.p2", "sync.client.p3", "sync.client.p4" })
            box.Children.Add(RecordsUi.Label("", T(k), LeafMetrics.Small, wrap: true, token: "Muted"));
        bool installed = false;
        var choose = Btn(SyncNames.ClientChoose, T("sync.client.choose"), LeafButtonKind.Primary, _shell.Prefs, English, async () =>
        {
            var current = ViewContinuation.Capture(win);
            string? path = _shell.Services.PickGoogleClient is { } pick ? await pick() : await ShellServices.PickFile(win, T("sync.client.pick"), "*.json");
            if (path is null || !current()) return;
            try
            {
                await Task.Run(() => GoogleSync.InstallClient(path, _sync.DataDir));
            }
            catch (SyncError e)
            {
                if (current()) await Message(T("sync.google.title"), _sync.Message(e.Code, e.Detail), win);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Diagnostics.Record(e, fileSystemOperation: true);
                if (current()) await Message(T("sync.google.title"), T("error.operation"), win);
                return;
            }
            if (current())
            {
                installed = true;
                win.Close();
            }
        });
        var guide = Btn(SyncNames.ClientGuide, T("sync.client.guide"), LeafButtonKind.Secondary, _shell.Prefs, English, () =>
        {
            if (FindGuide() is { } g) _shell.Services.OpenInSystem(g);
            else _ = Message(T("sync.google.title"), T("sync.client.noguide"), win);
        });
        var cancel = Btn(SyncNames.ClientCancel, T("sync.cancel"), LeafButtonKind.Secondary, _shell.Prefs, English, () => win.Close());
        cancel.IsCancel = true;
        var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(cancel, Dock.Left);
        row.Children.Add(cancel);
        var right = RecordsUi.Row(guide, choose);
        right.HorizontalAlignment = HorizontalAlignment.Right;
        row.Children.Add(right);
        box.Children.Add(row);
        win.Content = Pad(box);
        await win.ShowDialog(this);
        return installed;
    }

    /// <summary>SYNC_GUIDE_*.md next to the program, in its docs folder, or (development copy) in a parent folder.</summary>
    private string? FindGuide()
    {
        string? dir = _sync.ProgramDir ?? AppContext.BaseDirectory;
        for (int i = 0; i < 7 && dir is not null; i++, dir = Path.GetDirectoryName(dir))
            foreach (string d in new[] { dir, Path.Combine(dir, "docs") })
                if (Directory.Exists(d) && Directory.EnumerateFiles(d, "SYNC_GUIDE_*.md").Order(StringComparer.Ordinal).FirstOrDefault() is { } g)
                    return g;
        return null;
    }

    /// <summary>_google_sign_in: the browser sign-in in the background; a small window can cancel it. After it: the
    /// token kept, provider google, and a sync.</summary>
    private async Task SignIn(GoogleClient client)
    {
        var current = ViewContinuation.Capture(this);
        using var cts = new CancellationTokenSource();
        var win = Small(SyncNames.SignInWindow, T("sync.google.title"), 480);
        var cancel = Btn(SyncNames.SignInCancel, T("sync.cancel"), LeafButtonKind.Secondary, _shell.Prefs, English, () => win.Close());
        cancel.IsCancel = true;
        cancel.HorizontalAlignment = HorizontalAlignment.Right;
        win.Content = Pad(new StackPanel
        {
            Spacing = 8,
            Children = { Heading(T("sync.signin.heading")), RecordsUi.Label("", T("sync.signin.text"), wrap: true), cancel },
        });
        win.Closed += (_, _) => cts.Cancel();
        var signIn = _sync.SignIn(client, cts.Token);
        _ = win.ShowDialog(this);
        System.Text.Json.Nodes.JsonObject token;
        try { token = await signIn; }
        catch (SyncError e)
        {
            bool cancelled = cts.IsCancellationRequested;
            win.Close();
            if (!cancelled && current()) await Message(T("sync.google.title"), _sync.Message(e.Code, e.Detail));
            return;
        }
        bool wasCancelled = cts.IsCancellationRequested;
        win.Close();
        if (wasCancelled || !current()) return;
        if (_sync.SignedIn(token) is { } warn) await Message(T("sync.google.title"), warn);
        if (current())
        {
            Refresh();
            await FirstSync();
        }
    }

    // ------------------------------------------------------------------ stop
    /// <summary>_sync_stop: yes = delete the sync file and stop; no = only stop; cancel = keep syncing.</summary>
    /// <summary>How often 停止同步 was asked for (tests).</summary>
    internal int StopCalls { get; private set; }

    private async Task StopSync()
    {
        StopCalls++;
        if (_sync.Settings.Provider == "none") return;
        var win = Small(SyncNames.StopWindow, T("sync.stop.title"), 480);
        var yes = Btn(SyncNames.StopYes, T("common.yes"), LeafButtonKind.Primary, _shell.Prefs, English, () => win.Close("yes"));
        var no = Btn(SyncNames.StopNo, T("common.no"), LeafButtonKind.Secondary, _shell.Prefs, English, () => win.Close("no"));
        var cancel = Btn(SyncNames.StopCancel, T("sync.cancel"), LeafButtonKind.Secondary, _shell.Prefs, English, () => win.Close("cancel"));
        cancel.IsCancel = true;
        cancel.IsDefault = true;
        win.Content = Pad(new StackPanel { Spacing = 14, Children = { RecordsUi.Label("", T("sync.stop.ask"), wrap: true), Buttons(cancel, no, yes) } });
        var current = ViewContinuation.Capture(this);
        string? answer = await win.ShowDialog<string?>(this);
        if (answer is not ("yes" or "no") || !current()) return;
        var errors = await _sync.Stop(answer == "yes");
        if (!current()) return;
        Refresh();
        if (errors.Count > 0) await Message(T("sync.stop.title"), T("sync.stop.partial") + string.Join(", ", errors));
    }

    // ------------------------------------------------------------------ S6.83r (S4 A): the first sync after 訪客模式
    private string? _backupNote;

    /// <summary>How the first sync went: merge / cloud / this, or "cancel" (back to 訪客模式), or "plain" (nothing on the other side).</summary>
    internal string? FirstChoice { get; private set; }

    /// <summary>When the other side already holds Leaf's data, asks how to start (with how much each side has); cancelling goes back
    /// to 訪客模式. Nothing there: the usual first sync.</summary>
    private async Task FirstSync()
    {
        var current = ViewContinuation.Capture(this);
        _sync.Choosing = true;
        try { await FirstSyncAsked(current); }
        finally { _sync.Choosing = false; }
    }

    private async Task FirstSyncAsked(Func<bool> current)
    {
        var (peek, code, detail) = await _sync.Peek();
        if (!current()) return;
        if (code is not null)
        {
            await Message(T("sync.dialog"), _sync.Message(code, detail));
            return;
        }
        bool notesAsk = peek?.Notes is { } np0 && NotesSync.NeedsAsk(np0) || peek?.Chats is { } cp0 && NotesSync.NeedsAsk(cp0)
                        || peek?.Projects is { NeedsAsk: true };          // S6.83w
        if (peek is null || !peek.HasData && !notesAsk)
        {
            FirstChoice = "plain";
            await SyncNow();
            return;
        }
        var p = peek;
        string settings = p.SettingsUpdated > 0 ? string.Format(T("sync.start.settings"), AppStore.Iso(p.SettingsUpdated)) : "";
        string counts = string.Format(T("sync.start.counts"), p.HistoryItems, p.OtherDevices, settings, p.LocalHistoryItems);
        if (p.Notes is { } np) counts += "\n" + string.Format(T("sync.start.notes"), np.Remote, np.Local);          // S6.83s
        if (p.Chats is { } cp) counts += "\n" + string.Format(T("sync.start.chats"), cp.Remote, cp.Local);          // S6.83t
        if (p.Projects is { } pp)          // S6.83w (P7 A)
            counts += "\n" + string.Format(T("sync.start.projects"), pp.RemoteProjects, pp.RemoteNotes, pp.RemoteFiles, pp.LocalProjects, pp.LocalNotes, pp.LocalFiles);
        string answer = await AskStart(SyncNames.StartWindow, counts) ?? "cancel";
        if (!current()) return;
        FirstChoice = answer;
        if (answer == "cancel")
        {
            _sync.Release();
            await _sync.Stop(false);          // back to 訪客模式: nothing was synced, both sides as they were
            if (current()) Refresh();
            return;
        }
        var how = answer switch { "cloud" => SyncStart.Cloud, "this" => SyncStart.This, _ => SyncStart.Merge };
        _waitingManual = true;
        var task = _sync.SyncFirst(how);
        _backupNote = _sync.LastBackup;
        Refresh();
        if (await task is null) _waitingManual = false;
    }

    // ------------------------------------------------------------------ S6.83r (S7 A): 刪除雲端上的 Leaf 資料
    /// <summary>Asked first (it cannot be undone; this computer's data stays); then the other side's sync file is deleted and it goes
    /// back to 訪客模式.</summary>
    private async Task DeleteRemote()
    {
        var s = _sync.Settings;
        if (s.Provider == "none") return;
        var win = Small(SyncNames.DeleteWindow, T("sync.delete.title"), 480);
        string where = s.Provider == "folder" ? s.Folder : T("sync.to.google");
        var yes = Btn(SyncNames.DeleteYes, T("sync.delete.yes"), LeafButtonKind.Primary, _shell.Prefs, English, () => win.Close(true));
        var cancel = Btn(SyncNames.DeleteCancel, T("sync.cancel"), LeafButtonKind.Secondary, _shell.Prefs, English, () => win.Close(false));
        cancel.IsCancel = true;
        cancel.IsDefault = true;
        // S6.83u (G2 A): every kind is deleted; what is there is counted first (the person pressed the button), 刪除 waits for it
        var counts = RecordsUi.Label(SyncNames.DeleteCounts, T("sync.delete.counting"), wrap: true);
        yes.IsEnabled = false;
        win.Content = Pad(new StackPanel { Spacing = 14, Children = { RecordsUi.Label("", string.Format(T("sync.delete.ask"), where), wrap: true), counts, Buttons(cancel, yes) } });
        var current = ViewContinuation.Capture(this);
        var shown = win.ShowDialog<bool>(this);
        var (c, code, detail) = await _sync.CountRemote();
        counts.Text = c is { } n
            ? string.Format(T("sync.delete.counts"), T(n.SyncFile ? "sync.delete.has" : "sync.delete.none"), n.History, n.Notes, n.Chats,
                T(n.Handwriting ? "sync.delete.has" : "sync.delete.none"), n.Projects)
            : string.Format(T("sync.delete.uncounted"), _sync.Message(code ?? "ERROR", detail));
        yes.IsEnabled = true;
        if (!await shown || !current()) return;
        var errors = await _sync.Stop(true);
        if (!current()) return;
        Refresh();
        if (errors.Count > 0) await Message(T("sync.delete.title"), T("sync.stop.partial") + string.Join(", ", errors));
    }

    // ------------------------------------------------------------------ small windows
    private Window Small(string name, string title, double width)
    {
        var w = new Window { Name = name };
        RecordsUi.Dress(w, title, width);
        w.RequestedThemeVariant = ActualThemeVariant;
        return w;
    }

    private static Control Pad(Control c) => new ScrollViewer { MaxHeight = 640, Content = new Border { Padding = new Thickness(20, 16), Child = c } };

    private static TextBlock Heading(string text)
    {
        var h = RecordsUi.Label("", text, LeafMetrics.Body, wrap: true);
        h.FontWeight = FontWeight.SemiBold;
        return h;
    }

    private static StackPanel Buttons(params Control[] buttons)
    {
        var row = RecordsUi.Row(buttons);
        row.HorizontalAlignment = HorizontalAlignment.Right;
        row.Margin = new Thickness(0, 8, 0, 0);
        return row;
    }

    /// <summary>A message with 確定 (Tk's showinfo / showerror / showwarning).</summary>
    private async Task Message(string title, string text, Window? owner = null)
    {
        var win = Small(SyncNames.MessageWindow, title, 460);
        var ok = Btn(SyncNames.MessageOk, T("sync.ok"), LeafButtonKind.Primary, _shell.Prefs, English, () => win.Close());
        ok.IsDefault = true;
        ok.IsCancel = true;
        win.Content = Pad(new StackPanel { Spacing = 14, Children = { RecordsUi.LongText(SyncNames.MessageText, text), Buttons(ok) } });
        await win.ShowDialog(owner ?? this);
    }
}
