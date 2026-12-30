using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;
using DuplexScanPDF.Shell.UI.Sync;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;
using Folds = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Folds;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>ACCOUNT_MENU segment 1, T1023-T1029 (spec _handoff/ACCOUNT_MENU_SPEC_zh_TW.md, A1-A8 all A, the user 2026-12-28; A7: 「聊天筆記也自動」):
/// Leaf Chat's account row and the menu rising above it, 立即同步 from there, chats and notes written here sync a few seconds later.
/// The shell of S6.83r's tests: a throw-away sync folder, nothing reaches the network or a real folder. vw0a uses T1030 and up.</summary>
internal static partial class Program
{
    private sealed record AmWorld(Window Window, ShellViewModel Vm, ShellView View, string Tk, string Remote, SyncHooks415 Hooks, ChatConversation Shown);

    /// <summary>The shell on the home page with a conversation shown (the side bar with its foot).</summary>
    private static AmWorld AmOpen(string tag)
    {
        string tk = NewDir(tag + "-tk"), remote = NewDir(tag + "-remote");
        var records = new Shell.UI.Records.AppRecords(tk);
        var hooks = new SyncHooks415 { Folder = remote, Chat = NewDir(tag + "-chat"), LeafBase = NewDir(tag + "-leaf"), LeafTemp = NewDir(tag + "-leaftemp") };
        var (window, vm, view) = Open415(RealEngine(), tk, records, hooks);
        vm.Navigate(ShellViewModel.Home);
        Pump(() => S621Has(view, HN.Bar));
        var shown = S667Long(2);
        True(new ChatHistory(hooks.Chat!).Save(shown), "a conversation kept");
        True(vm.HomeChat.Open(shown), "and shown");
        Pump(() => AmShown(view, HN.Account));
        return new(window, vm, view, tk, remote, hooks, shown);
    }

    /// <summary>On the page, or in the floating menu (its content is not under the page).</summary>
    private static T AmFind<T>(ShellView view, string name) where T : Control =>
        view.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name)
        ?? (S667Home(view).AccountPopup.Child as Control)?.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name)
        ?? throw new InvalidOperationException("missing " + name);
    private static Button AmButton(ShellView view, string name) => AmFind<Button>(view, name);
    /// <summary>Shown: on the page and visible, or in the menu while it is open.</summary>
    private static bool AmShown(ShellView view, string name)
    {
        if (view.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == name) is { } here) return here.IsEffectivelyVisible;
        return AmMenuOpen(view) && AmFind<Control>(view, name).IsEffectivelyVisible;
    }
    private static bool AmMenuOpen(ShellView view) => S667Home(view).AccountPopup.IsOpen;
    private static string AmText(ShellView view, string name) => view.GetVisualDescendants().OfType<TextBlock>().First(t => t.Name == name).Text ?? "";
    private static string AmDot(ShellView view) => (string)view.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().First(e => e.Name == HN.AccountDot).Tag!;
    private static string AmWords(Button b) => b.Content is TextBlock t ? t.Text ?? "" : "";

    /// <summary>Sync on with the sync folder (使用同步資料夾… 同意, without the windows), the history and chats ticked.</summary>
    private static void AmFolderOn(AmWorld w)
    {
        var chats = w.Vm.Sync!.Chats.Load();
        chats.On = true;
        w.Vm.Sync.Chats.Save(chats);
        w.Vm.Sync.SaveContents(new Dictionary<string, bool> { ["history"] = true }, start: true, folderProvider: w.Remote);
    }

    /// <summary>T1023 (A2 A): 訪客 · 本機 with a grey dot and 立即同步／同步內容 grey; the sync folder: 同步資料夾 · 資料夾, green once synced,
    /// orange after a failure; Google: the e-mail · Google and 登出 Google…. No "Pro".</summary>
    private static void T1023AccountLook()
    {
        var w = AmOpen("t1023");
        try
        {
            var t = w.Vm.T;
            Eq(t("chat.account.guest"), AmText(w.View, HN.AccountName), "訪客");
            Eq(t("chat.account.kind.local"), AmText(w.View, HN.AccountKind), "本機");
            Eq("off", AmDot(w.View), "grey");
            Eq(t("sync.google"), AmWords(AmButton(w.View, HN.AccountSign)), "連結 Google 帳號…");
            False(AmButton(w.View, HN.AccountNow).IsEnabled || AmButton(w.View, HN.AccountContents).IsEnabled, "nothing to sync yet");
            True(AmButton(w.View, HN.AccountNow).Resources["ButtonBackgroundDisabled"] == Brushes.Transparent, "only fainter, no grey block (check fix)");
            False(w.View.GetVisualDescendants().OfType<TextBlock>().Any(x => (x.Text ?? "").Contains("Pro")), "no plan shown");

            AmFolderOn(w);
            Pump(() => AmText(w.View, HN.AccountName) == t("sync.provider.folder"), 5);
            Eq(t("chat.account.kind.folder"), AmText(w.View, HN.AccountKind), "資料夾");
            Eq("off", AmDot(w.View), "not synced yet");
            Eq(t("sync.stop"), AmWords(AmButton(w.View, HN.AccountSign)), "停止同步…");
            var done = w.Vm.Sync!.SyncNow(quiet: true);
            Pump(() => done.IsCompleted && AmDot(w.View) == "synced", 20);
            True(AmButton(w.View, HN.AccountNow).IsEnabled && AmButton(w.View, HN.AccountContents).IsEnabled, "立即同步, 同步內容");
            SyncSettings.Edit(w.Vm.Sync.Settings.FilePath, s => s.LastError = "REMOTE_UNAVAILABLE");
            w.Vm.Sync.ContentsSaved(start: true);
            Pump(() => AmDot(w.View) == "conflict", 5);
            SyncSettings.Edit(w.Vm.Sync.Settings.FilePath, s => s.LastError = "");

            w.Vm.Sync.SignedIn(new JsonObject { ["email"] = "someone@example.test" });
            Pump(() => AmText(w.View, HN.AccountName) == "someone@example.test", 5);
            Eq(t("chat.account.kind.google"), AmText(w.View, HN.AccountKind), "Google");
            Eq(t("chat.account.signout"), AmWords(AmButton(w.View, HN.AccountSign)), "登出 Google…");
            True(Avalonia.Automation.AutomationProperties.GetName(AmButton(w.View, HN.Account))?.Contains("someone@example.test") == true, "read out with the name");
            Eq(0, w.Hooks.Http.Calls.Count, "nothing went to the network");
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T1024 (A1 A): kept open (the default): the five as before, the row opens and closes the account part; Esc closes it.</summary>
    private static void T1024AccountPinned()
    {
        var w = AmOpen("t1024");
        try
        {
            False(w.Vm.Prefs.IsFolded(Folds.Unpinned), "kept open at first");
            var home = S667Home(w.View);
            True(AmShown(w.View, HN.FootModels), "the five as before");
            False(AmMenuOpen(w.View), "the account part closed");
            var side = Named<ScrollViewer>(w.View, HN.SideScroll);
            double tall = side.Extent.Height;
            Click(AmButton(w.View, HN.Account));
            Pump(() => true);
            True(home.AccountOpen && AmMenuOpen(w.View) && AmShown(w.View, HN.AccountSign), "opened");
            // check fix: it floats above the row; the side bar is as long as before (it ran past a low window's bottom)
            Eq(tall, side.Extent.Height, "the side bar not made longer");
            True(AmShown(w.View, HN.FootModels), "the five still there");
            Click(AmButton(w.View, HN.Account));
            Pump(() => true);
            False(home.AccountOpen || AmMenuOpen(w.View), "closed again");
            Click(AmButton(w.View, HN.Account));
            Pump(() => true);
            var esc = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Escape, Source = AmButton(w.View, HN.Account) };
            AmButton(w.View, HN.Account).RaiseEvent(esc);
            Pump(() => true);
            True(esc.Handled && !home.AccountOpen && !AmMenuOpen(w.View), "Esc closes it");
            True(AmShown(w.View, HN.FootModels), "kept open: the five stay");
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T1025 (A1 A): not kept open: only the row; it opens both, a pick closes them (定住 and 縮成一排圖示 do not); kept in the settings.</summary>
    private static void T1025AccountUnpinned()
    {
        var w = AmOpen("t1025");
        try
        {
            var home = S667Home(w.View);
            Click(AmButton(w.View, HN.Account));
            Pump(() => true);
            Click(AmButton(w.View, HN.AccountPin));
            Pump(() => true);
            True(w.Vm.Prefs.IsFolded(Folds.Unpinned), "not kept open: in the settings");
            // check fix 4 (the user watching): the five never move into the floating menu (a window of its own: Leaf crashed on 定住),
            // and the menu floats above them, so it covers neither them nor the row
            True(TopLevel.GetTopLevel(AmButton(w.View, HN.FootModels)) == w.Window, "the five stay in the window");
            True(S667Home(w.View).AccountPopup.PlacementTarget is Visual target && target.IsVisualAncestorOf(AmButton(w.View, HN.FootModels))
                && target.IsVisualAncestorOf(AmButton(w.View, HN.Account)), "the menu floats above the five and the row");
            True(home.AccountOpen && AmShown(w.View, HN.FootModels), "定住 does not close it");
            Click(AmButton(w.View, HN.Account));
            Pump(() => true);
            False(AmShown(w.View, HN.FootModels) || AmMenuOpen(w.View), "only the row");
            Click(AmButton(w.View, HN.Account));
            Pump(() => true);
            True(AmShown(w.View, HN.FootModels) && AmMenuOpen(w.View), "the row opens both");
            Click(AmButton(w.View, HN.FoldFoot));
            Pump(() => true);
            True(home.AccountOpen, "縮成一排圖示 does not close it");
            Click(AmButton(w.View, HN.FoldFoot));
            Pump(() => true);
            Click(AmButton(w.View, HN.FootKb));
            Pump(() => true);
            False(home.AccountOpen || AmMenuOpen(w.View), "a pick closes it");
            True(!AmShown(w.View, HN.FootModels), "the five go too");
            w.Vm.Prefs.Fold(Folds.Unpinned, false);
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T1026 (A3 A): 介面動畫 on: what opens rises (opacity and a small move, about 150 ms); off: at once, nothing moves.</summary>
    private static void T1026AccountRise()
    {
        var w = AmOpen("t1026");
        try
        {
            Eq(150.0, HomeChatView.AccountRise.TotalMilliseconds, "about 150 ms");
            var items = (Control)S667Home(w.View).AccountPopup.Child!;
            w.Vm.Prefs.Animations = ShellSettings.AnimationsOff;
            Click(AmButton(w.View, HN.Account));
            Pump(() => true);
            True(AmMenuOpen(w.View) && items.Transitions is null && items.RenderTransform is null && items.Opacity == 1, "off: at once");
            Click(AmButton(w.View, HN.Account));
            Pump(() => true);
            w.Vm.Prefs.Animations = ShellSettings.AnimationsOn;
            Click(AmButton(w.View, HN.Account));
            Pump(() => true);
            True(AmMenuOpen(w.View) && items.Transitions?.Count == 1 && items.RenderTransform is TranslateTransform { Transitions.Count: 1 }, "on: it rises");
            Click(AmButton(w.View, HN.Account));
            Pump(() => true);
            False(AmMenuOpen(w.View), "closed at once");
            w.Vm.Prefs.Animations = ShellSettings.AnimationsSystem;
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T1027 (A4 A): 同步資料夾… opens 帳號與同步 at that step (the folder asked, 同步內容 with 同意); 同步內容… there too;
    /// Leaf Studio 設定 opens the 設定 page.</summary>
    private static void T1027AccountItems()
    {
        var w = AmOpen("t1027");
        try
        {
            // check fix 2 (the user watching): a real mouse press on the row opens the menu, the next one closes it, the next opens it
            var home = S667Home(w.View);
            (w.Window.Width, w.Window.Height) = (1400, 900);
            Pump(() => true);
            Pump(() => true);
            var row = AmButton(w.View, HN.Account);
            int clicks = 0;
            row.Click += (_, _) => clicks++;
            var mid = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), w.Window);
            var under = mid is { } m ? w.Window.InputHitTest(m) : null;
            MouseClick(w.Window, row);
            Pump(() => true);
            True(home.AccountOpen && AmMenuOpen(w.View), $"a real click opens it (open {home.AccountOpen}, shown {AmMenuOpen(w.View)}, clicks {clicks}, at {mid}, under {(under as Control)?.GetType().Name}/{(under as Control)?.Name}, window {w.Window.Bounds.Size})");
            MouseClick(w.Window, AmButton(w.View, HN.Account));
            Pump(() => true);
            True(!home.AccountOpen && !AmMenuOpen(w.View), $"the next closes it (open {home.AccountOpen}, shown {AmMenuOpen(w.View)})");
            Thread.Sleep(400);
            MouseClick(w.Window, AmButton(w.View, HN.Account));
            Pump(() => true);
            True(home.AccountOpen && AmMenuOpen(w.View), $"and the next opens it again (open {home.AccountOpen}, shown {AmMenuOpen(w.View)})");
            // a real press elsewhere in the window closes it; a real Esc, wherever the focus is, closes it too
            var centre = new Point(w.Window.Bounds.Width * 0.6, w.Window.Bounds.Height * 0.4);
            w.Window.MouseDown(centre, MouseButton.Left, RawInputModifiers.None);
            w.Window.MouseUp(centre, MouseButton.Left, RawInputModifiers.None);
            Pump(() => true);
            True(!home.AccountOpen && !AmMenuOpen(w.View), "a press elsewhere closes it");
            MouseClick(w.Window, AmButton(w.View, HN.Account));
            Pump(() => true);
            Press(w.Window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
            True(!home.AccountOpen && !AmMenuOpen(w.View), "a real Esc closes it");
            // a real click in the menu does its work (check 3: the press closed it first, so 定住 and the items did nothing)
            MouseClick(w.Window, AmButton(w.View, HN.Account));
            var pin = AmButton(w.View, HN.AccountPin);
            var layer = TopLevel.GetTopLevel(pin)!;
            var at = pin.TranslatePoint(new Point(pin.Bounds.Width / 2, pin.Bounds.Height / 2), layer)!.Value;
            layer.MouseMove(at, RawInputModifiers.None);
            layer.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
            layer.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
            Pump(() => true);
            True(w.Vm.Prefs.IsFolded(Folds.Unpinned) && home.AccountOpen && AmMenuOpen(w.View), $"a real click on 定住 works and keeps it open (unpinned {w.Vm.Prefs.IsFolded(Folds.Unpinned)}, open {home.AccountOpen}, layer {layer.GetType().Name})");
            Click(AmButton(w.View, HN.AccountPin));
            Pump(() => true);
            False(w.Vm.Prefs.IsFolded(Folds.Unpinned), "kept open again");
            MouseClick(w.Window, AmButton(w.View, HN.Account));
            Pump(() => !home.AccountOpen);
            Click(AmButton(w.View, HN.AccountFolder));
            var panel = Wait415(w.Window, SyncNames.Window);
            var consent = Wait415(panel, SyncNames.ContentsWindow);
            Eq(1, w.Hooks.FolderAsks, "the folder asked, as 使用同步資料夾… does");
            Need415<CheckBox>(consent, SyncNames.CategoryPrefix + "history").IsChecked = true;
            Click415(consent, SyncNames.Agree);
            Message415(panel);
            Pump(() => new SyncSettings(Path.Combine(w.Tk, "sync_settings.json")).Provider == "folder", 5);
            panel.Close();
            Pump(() => AmText(w.View, HN.AccountName) == w.Vm.T("sync.provider.folder"), 5);

            Click(AmButton(w.View, HN.AccountContents));
            var again = Wait415(w.Window, SyncNames.Window);
            var contents = Wait415(again, SyncNames.ContentsWindow);
            True(Need415<CheckBox>(contents, SyncNames.CategoryPrefix + "history").IsChecked == true, "同步內容 as it is");
            Click415(contents, SyncNames.Cancel);
            Pump(() => !contents.IsVisible, 5);
            again.Close();
            Pump(() => true);

            Click(AmButton(w.View, HN.AccountStudio));
            Pump(() => w.Vm.CurrentKey == ShellViewModel.SettingsKey, 5);
            Eq(0, w.Hooks.Http.Calls.Count, "nothing went to the network");
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T1028 (A7, the user: 「聊天筆記也自動」): a conversation written here syncs a few seconds later; a guest's does not;
    /// conversations that came from the other computer do not start another; a note saved, made or restored here does too
    /// (an unchanged save does not).</summary>
    private static void T1028AccountAutoSync()
    {
        var w = AmOpen("t1028");
        try
        {
            var sync = w.Vm.Sync!;
            sync.DebounceDelayMs = 60_000;
            var c = w.Shown;
            var rename = w.Vm.HomeChat.Rename(c, "訪客改的");
            Pump(() => rename.IsCompleted && w.Vm.HomeChat.Saving.IsCompleted);
            Pump(() => true);
            False(sync.Scheduled, "a guest: nothing");

            AmFolderOn(w);
            sync.DebounceDelayMs = 200;
            var first = sync.SyncNow(quiet: true);
            Pump(() => first.IsCompleted, 20);
            var before = sync.Settings.LastSync;
            // the sync folder keeps conversations as blobs (ChatSync.BlobPrefix) listed in ChatSync.ListFile
            string Snap() => string.Join("|", Directory.GetFiles(w.Remote, "*", SearchOption.AllDirectories)
                .Where(f => Path.GetFileName(f).StartsWith(ChatSync.BlobPrefix, StringComparison.Ordinal) || Path.GetFileName(f) == ChatSync.ListFile).Order(StringComparer.Ordinal)
                .Select(f => Path.GetFileName(f) + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))));
            True(Directory.GetFiles(w.Remote, ChatSync.BlobPrefix + "*", SearchOption.AllDirectories).Length > 0, "the conversation went with the first sync");
            string was = Snap();
            var renamed = w.Vm.HomeChat.Rename(c, "同步時改的");
            Pump(() => renamed.IsCompleted && w.Vm.HomeChat.Saving.IsCompleted);
            Pump(() => sync.Scheduled || sync.Running || sync.Settings.LastSync > before, 5);
            Pump(() => !sync.Scheduled && !sync.Running, 20);
            True(Snap() != was, "the change sent to the sync folder by itself");

            w.Vm.ChatsArrived();
            Pump(() => true);
            False(sync.Scheduled, "from the other computer: no sync again");

            sync.DebounceDelayMs = 60_000;
            w.Vm.Navigate(ShellViewModel.NotesKey);
            Pump(() => w.Vm.Notes is not null, 10);
            var notes = w.Vm.Notes!;
            void Raise(string name, object arg) =>
                ((Delegate?)typeof(Notes.UI.ViewModels.AllNotesViewModel).GetField(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(notes))!.DynamicInvoke(arg);
            Raise("SaveFinished", new Notes.Edit.NoteWriteResult(null, [], []));
            False(sync.Scheduled, "a note saved unchanged: nothing");
            Raise("RestoreFinished", (IReadOnlyList<Notes.Edit.RestoreResult>)[]);
            True(sync.Scheduled, "a note restored: a sync waits");
            Eq(0, w.Hooks.Http.Calls.Count, "nothing went to the network");
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T1029 (A4 A): 立即同步 from the menu is the window's own 立即同步: the same sync, the same message; the dot green after it.</summary>
    private static void T1029AccountSyncNow()
    {
        var w = AmOpen("t1029");
        try
        {
            AmFolderOn(w);
            Pump(() => AmButton(w.View, HN.AccountNow).IsEnabled, 5);
            Click(AmButton(w.View, HN.Account));
            Pump(() => true);
            Click(AmButton(w.View, HN.AccountNow));
            var panel = Wait415(w.Window, SyncNames.Window);
            string said = Message415(panel);
            True(said.StartsWith(w.Vm.T("sync.done")[..4], StringComparison.Ordinal), "同步完成 as the window says it: " + said);
            True(File.Exists(Path.Combine(w.Remote, SyncCore.SyncFile)), "the sync file written");
            Pump(() => AmDot(w.View) == "synced", 5);
            panel.Close();
            Pump(() => true);
            Eq(0, w.Hooks.Http.Calls.Count, "nothing went to the network");
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T1090 (T129 fix, the user 2026-12-29: 「修存檔」): a save while another program reads the file waits and
    /// tries again (Windows refuses to replace an open file), so the new content is there once the reader lets go; a
    /// reader that never lets go still makes the save fail (nothing is lost silently); no .tmp is left after a good save.</summary>
    private static void T1090SaveWhileRead()
    {
        string dir = NewDir("t1090");
        string path = Path.Combine(dir, "sync_settings.json");
        File.WriteAllText(path, "{\"provider\": \"folder\"}");
        // the cause: replacing a file that is open for reading is refused
        File.WriteAllText(path + ".x", "{}");
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            bool refused = false;
            try { File.Move(path + ".x", path, overwrite: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { refused = true; }
            True(refused, "Windows refuses to replace a file another reader has open");
        }
        File.Delete(path + ".x");

        // a reader that lets go after 60 ms: the save waits and the new content is there
        var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var letGo = Task.Run(async () => { await Task.Delay(60); reader.Dispose(); });
        var sw = System.Diagnostics.Stopwatch.StartNew();
        AppStore.WriteObject(path, new JsonObject { ["provider"] = "none" });
        sw.Stop();
        letGo.Wait();
        Eq("none", (string?)JsonNode.Parse(File.ReadAllText(path))!["provider"], "the save went through after the reader let go");
        True(!File.Exists(path + ".tmp"), "no .tmp left after a good save");
        True(sw.Elapsed.TotalSeconds < 0.5, $"the wait is short ({sw.Elapsed.TotalSeconds:0.000} s < 0.5 s)");

        // a reader that never lets go: the save still fails after the tries
        var saved = AppStore.ReplaceWaits;
        AppStore.ReplaceWaits = [5, 5, 5];
        try
        {
            using var stuck = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            bool failed = false;
            try { AppStore.WriteObject(path, new JsonObject { ["provider"] = "google" }); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed = true; }
            True(failed, "a reader that never lets go still makes the save fail");
        }
        finally { AppStore.ReplaceWaits = saved; }
        Eq("none", (string?)JsonNode.Parse(File.ReadAllText(path))!["provider"], "the file is the last good save");
    }
}
