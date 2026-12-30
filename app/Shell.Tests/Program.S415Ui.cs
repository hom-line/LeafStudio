using System.Text;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Components;
using DuplexScanPDF.Shell.UI.Sync;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.15 T129: 帳號與同步 on screen (spec section 3). Every folder is a throw-away folder (the Tk data folder
/// too); Google answers come from a fake HTTP handler, the browser is a fake and the token stays in memory, so nothing
/// reaches the network or the user's %APPDATA%\DuplexScanPDF.</summary>
internal static partial class Program
{
    private sealed class SyncHooks415
    {
        public string? Folder;
        public int FolderAsks;
        public string? Client;
        public Func<string, bool> Browser = _ => true;
        public FakeHttp415 Http = new([]);
        public MemoryTokenStore Tokens = new();
        /// <summary>S6.83s: the throw-away notes folder, notes data folder and Documents of the shell.</summary>
        public string NotesRoot = "", NotesData = "", Documents = "";
        public List<string> Roots = [];
        /// <summary>S6.83t: Leaf Chat's conversations folder (null: none, as before).</summary>
        public string? Chat;
        /// <summary>S6.83w: the 專案 page's throw-away Leaf folder and its temporary folder (null: none, as before).</summary>
        public string? LeafBase, LeafTemp;
    }

    private static (Window Window, ShellViewModel Vm, ShellView View) Open415(EngineHost engine, string tkData, Shell.UI.Records.AppRecords records, SyncHooks415 hooks)
    {
        var notes = NotesEnv(hooks.Roots, out _);
        notes = new NotesEnvironment { DataDirectory = notes.DataDirectory, Engine = engine, Recordings = notes.Recordings, LegacyRootsFile = null, DefaultRoot = notes.DefaultRoot };
        (hooks.NotesRoot, hooks.NotesData, hooks.Documents) = (hooks.Roots.FirstOrDefault() ?? notes.DefaultRoot, notes.DataDirectory, NewDir("s415-docs"));
        var basic = Services(notes, NewDir("s415-shell"), records: records);
        string trustDir = NewDir("s415-trust");
        var services = new ShellServices
        {
            Camera = basic.Camera,
            Records = basic.Records, OpenInSystem = basic.OpenInSystem, Notes = basic.Notes, Settings = basic.Settings, LocateAlgo = basic.LocateAlgo,
            AlgoSessionBase = basic.AlgoSessionBase, AlgoStartDelay = basic.AlgoStartDelay, CreateNotes = basic.CreateNotes, EngineStatus = () => null,
            TkDataDir = tkData,
            Trust = () => new TrustStore(trustDir),
            PickExecutable = _ => Task.FromResult<string?>(null),
            PickPdf = () => Task.FromResult<string?>(null),
            LaunchTestNotes = (_, _) => throw new InvalidOperationException("the screen tests never start test_notes"),
            Components = env => new ComponentEnvironment
            {
                DataDir = env.DataDir, LocateEngine = env.LocateEngine, LastEngineCheck = env.LastEngineCheck, EngineHealthy = env.EngineHealthy,
                EngineHandshake = () => null, AlgoState = env.AlgoState, AlgoPing = env.AlgoPing, Env = _ => null, Which = _ => null, Windows = false,
                GlyphBankPath = env.GlyphBankPath, GoogleClientPaths = [], RunProcess = (_, _, _) => throw new InvalidOperationException("no process"),
            },
            SyncHttp = () => hooks.Http,
            SyncOpenBrowser = url => hooks.Browser(url),
            SyncTokenStore = _ => hooks.Tokens,
            SyncProgramDir = NewDir("s415-prog"),
            PickSyncFolder = _ => { hooks.FolderAsks++; return Task.FromResult(hooks.Folder); },
            PickGoogleClient = () => Task.FromResult(hooks.Client),
            SyncDocuments = hooks.Documents,
            ChatData = hooks.Chat,
            LeafBase = hooks.LeafBase, TempRoot = hooks.LeafTemp ?? NewDir("s415-leaftemp"),
        };
        return Open(services);
    }

    /// <summary>Windows a step already handled (a closed small window can linger in OwnedWindows for a moment).</summary>
    private static readonly HashSet<Window> Seen415 = [];

    private static Window? Owned415(Window owner, string name) =>
        owner.OwnedWindows.FirstOrDefault(w => w.Name == name && w.IsVisible && !Seen415.Contains(w))
        ?? owner.OwnedWindows.Select(w => Owned415(w, name)).FirstOrDefault(w => w is not null);

    private static Window Wait415(Window owner, string name, double seconds = 10)
    {
        Pump(() => Owned415(owner, name) is not null, seconds);
        var w = Owned415(owner, name)!;
        Seen415.Add(w);
        Pump(() => w.Bounds.Width > 0);
        return w;
    }

    private static T Need415<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name) ?? throw new InvalidOperationException("missing " + name);

    /// <summary>Presses a button of the panel or its small windows through its accessibility Invoke action (what a
    /// screen reader does). Mouse clicks on a window whose modal child just closed are sometimes dropped by the
    /// headless test platform (the same symptom as T114's), which made this test fail at random places; the
    /// components card's 設定 in the main window is still pressed with the mouse.</summary>
    private static void Click415(Window w, string name)
    {
        var b = Need415<Button>(w, name);
        b.BringIntoView();
        Pump(() => true);
        True(b.IsEnabled && b.IsEffectivelyVisible, name + " can be pressed");
        var peer = Avalonia.Automation.Peers.ControlAutomationPeer.CreatePeerForElement(b);
        (peer.GetProvider<Avalonia.Automation.Provider.IInvokeProvider>() ?? throw new InvalidOperationException(name + " has no Invoke")).Invoke();
        Pump(() => true);
    }

    /// <summary>T129 failure text only: the visible message windows' text, not pressed.</summary>
    private static string Texts415(Window owner) =>
        string.Join(" | ", owner.OwnedWindows.Where(w => w.IsVisible).SelectMany(w =>
            w.GetVisualDescendants().OfType<SelectableTextBlock>().Where(t => t.Name == SyncNames.MessageText).Select(t => w.Name + ": " + t.Text)
            .Concat(new[] { Texts415(w) }.Where(x => x.Length > 0))));

    /// <summary>Closes the message window and returns its text.</summary>
    private static string Message415(Window owner, double seconds = 15)
    {
        var m = Wait415(owner, SyncNames.MessageWindow, seconds);
        string text = Need415<SelectableTextBlock>(m, SyncNames.MessageText).Text ?? "";
        Click415(m, SyncNames.MessageOk);
        Pump(() => !m.IsVisible, 5);
        return text;
    }

    private static void T129AccountSyncScreen()
    {
        var r = Ref415();
        var engine = RealEngine();
        string tk = NewDir("t129-tk");
        string remote = NewDir("t129-remote");
        var records = new Shell.UI.Records.AppRecords(tk);
        records.History.Add("export", Path.Combine(remote, "..", "a.pdf"), 2, 1, "edit", "0.10.0");
        var hooks = new SyncHooks415();
        var (window, vm, view) = Open415(engine, tk, records, hooks);
        try
        {
            // Tk's texts (Chinese and English) for the codes, categories, providers and the never-synced list
            foreach (var (key, pair) in r["texts"]!.AsObject())
            {
                string zh = AppStore.Str(pair![0]), en = AppStore.Str(pair[1]);
                string leaf = key switch
                {
                    _ when key.StartsWith("code.", StringComparison.Ordinal) => "sync.code." + key[5..],
                    _ when key.StartsWith("category.", StringComparison.Ordinal) => "sync.cat." + key[9..],
                    _ when key.StartsWith("provider.", StringComparison.Ordinal) => "sync.provider." + key[9..],
                    _ => "",
                };
                if (leaf.Length > 0)
                {
                    // D64 A (as S4.13a): on screen the product is Leaf Studio (T13; S6.20 R4 A); otherwise Tk's words
                    Eq(AppInfo.OnScreen(zh, false), ShellText.Get(ShellText.Zh, leaf), "Tk text " + key);
                    Eq(AppInfo.OnScreen(en, true), ShellText.Get(ShellText.En, leaf), "Tk English " + key);
                }
                // S6.83v (H5 A, the user agreed 2026-12-27): Leaf's list is Tk's without 「手寫筆跡與筆跡記憶」 (the handwriting memory is ticked now)
                else Eq(zh.Replace("手寫筆跡與筆跡記憶、", "", StringComparison.Ordinal), string.Join("、", Enumerable.Range(0, 4).Select(i => ShellText.Get(ShellText.Zh, "sync.never." + i))), "never synced (Tk, without the handwriting)");
            }

            // the components card: 同步 → 設定 opens the panel
            var sync = vm.Sync ?? throw new InvalidOperationException("no sync");
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => Find413b<Control>(view.CurrentPage!, ComponentNames.Card) is not null, 10);
            var card = Find413b<Control>(view.CurrentPage!, ComponentNames.Card)!;
            Control Row() => card.GetVisualDescendants().OfType<Control>().First(x => x.Name == ComponentNames.RowPrefix + "sync");
            var set = Row().GetVisualDescendants().OfType<Button>().First(b => b.Name == ComponentNames.Set);
            set.BringIntoView();
            Pump(() => true);
            MouseClick(window, set);
            var panel = Wait415(window, SyncNames.Window);

            // the nine items in Tk's order, the grey ones grey (sync off)
            string[] order = [SyncNames.Status, SyncNames.Last, SyncNames.Now, SyncNames.Contents, SyncNames.Folder, SyncNames.Google, SyncNames.Stop, SyncNames.Privacy];
            var named = panel.GetVisualDescendants().OfType<Control>().Where(c => order.Contains(c.Name)).Select(c => c.Name!).ToList();
            Eq(string.Join(",", order), string.Join(",", named), "Tk's order");
            Eq("同步：未開啟", Need415<TextBlock>(panel, SyncNames.Status).Text, "status (off)");
            Eq("尚未同步", Need415<TextBlock>(panel, SyncNames.Last).Text, "last sync (never)");
            True(!Need415<Button>(panel, SyncNames.Now).IsEnabled && !Need415<Button>(panel, SyncNames.Stop).IsEnabled, "立即同步 and 停止同步 grey while off");
            foreach (string n in new[] { SyncNames.Contents, SyncNames.Folder, SyncNames.Google, SyncNames.Privacy })
                True(Need415<Button>(panel, n).IsEnabled, n + " can be pressed");

            // 同步說明與隱私
            Click415(panel, SyncNames.Privacy);
            string privacy = Message415(panel);
            True(privacy.StartsWith("同步預設關閉。", StringComparison.Ordinal) && privacy.Contains("永遠不同步：文件與 PDF、OCR 文字、譯文、密碼與登入憑證", StringComparison.Ordinal), "privacy text (Tk; S6.83v H5 A: without the handwriting)");

            // 同步內容…: Tk's defaults (settings and statistics on, history off); 取消 keeps everything
            Click415(panel, SyncNames.Contents);
            var contents = Wait415(panel, SyncNames.ContentsWindow);
            Eq(true, Need415<CheckBox>(contents, SyncNames.CategoryPrefix + "settings").IsChecked, "settings on by default");
            Eq(true, Need415<CheckBox>(contents, SyncNames.CategoryPrefix + "statistics").IsChecked, "statistics on by default");
            Eq(false, Need415<CheckBox>(contents, SyncNames.CategoryPrefix + "history").IsChecked, "history off by default");
            True(contents.GetVisualDescendants().All(c => c.Name != SyncNames.Agree), "the contents window has no 同意");
            Click415(contents, SyncNames.Cancel);
            Pump(() => !contents.IsVisible, 5);
            True(!File.Exists(Path.Combine(tk, "sync_settings.json")), "取消 wrote nothing");

            // 使用同步資料夾: the settings folder and a missing folder are refused
            hooks.Folder = tk;
            Click415(panel, SyncNames.Folder);
            Eq("不能選擇程式自己的設定資料夾。", Message415(panel), "the program's own settings folder");
            hooks.Folder = Path.Combine(remote, "missing");
            Click415(panel, SyncNames.Folder);
            Eq("同步資料夾不存在或無法寫入。", Message415(panel), "a missing folder");
            hooks.Folder = null;
            Click415(panel, SyncNames.Folder);
            Pump(() => hooks.FolderAsks == 3, 10);
            Pump(() => true);
            True(Owned415(panel, SyncNames.ContentsWindow) is null, "a cancelled folder choice opens nothing");

            // a usable folder: the consent window, history ticked, 同意並開始同步 → the first sync
            hooks.Folder = remote;
            Click415(panel, SyncNames.Folder);
            var consent = Wait415(panel, SyncNames.ContentsWindow);
            Eq("開啟同步", consent.Title, "consent window title");
            Eq("同步到：" + remote, Need415<TextBlock>(consent, SyncNames.Where).Text, "where it syncs");
            Eq("同意並開始同步", AutomationName415(Need415<Button>(consent, SyncNames.Agree)), "同意 text");
            Need415<CheckBox>(consent, SyncNames.CategoryPrefix + "history").IsChecked = true;
            double outer = _maxUiSlice;
            _maxUiSlice = 0;
            Click415(consent, SyncNames.Agree);
            string done = Message415(panel);
            Measurements["t129_sync_max_slice_s"] = Math.Round(_maxUiSlice, 3);
            True(_maxUiSlice < 0.1, $"the UI stayed responsive while syncing (longest slice {_maxUiSlice:0.000}s)");
            _maxUiSlice = Math.Max(outer, _maxUiSlice);
            Eq("同步完成：1 台電腦，1 筆歷史紀錄。", done, "first sync message");
            string syncFile = Path.Combine(remote, SyncCore.SyncFile);
            True(File.Exists(syncFile), "the sync file was written");
            var settings = new SyncSettings(Path.Combine(tk, "sync_settings.json"));
            Eq("folder", settings.Provider, "provider");
            Eq(true, settings.Category("history"), "history ticked");
            True(settings.ConsentAt > 0 && settings.LastSync > 0, "consent and last sync recorded");
            Pump(() => Need415<TextBlock>(panel, SyncNames.Status).Text == "同步：同步資料夾 - " + remote, 5);
            True((Need415<TextBlock>(panel, SyncNames.Last).Text ?? "").StartsWith("上次同步：", StringComparison.Ordinal), "last sync shown");
            True(Need415<Button>(panel, SyncNames.Now).IsEnabled && Need415<Button>(panel, SyncNames.Stop).IsEnabled, "立即同步 and 停止同步 on");

            // 立即同步 with a broken sync file: not overwritten, Tk's message, the last text says so
            File.WriteAllText(syncFile, "{\"schema\": \"other/1\"}");
            Click415(panel, SyncNames.Now);
            Eq("同步檔不是 Leaf Studio 的格式，沒有覆蓋它。\nother/1", Message415(panel), "bad sync file (S6.20 R4 A: Leaf Studio)");
            Eq("{\"schema\": \"other/1\"}", File.ReadAllText(syncFile), "the broken file is left alone");
            Pump(() => Need415<TextBlock>(panel, SyncNames.Last).Text == "上次同步失敗：同步檔不是 Leaf Studio 的格式，沒有覆蓋它。", 5);
            File.Delete(syncFile);

            // automatic: an export schedules a quiet sync (no message); a failing one shows the notice
            sync.DebounceDelayMs = 150;
            double before = new SyncSettings(settings.FilePath).LastSync;
            vm.Record(new Shell.UI.Records.ActivityRecord("export", Path.Combine(remote, "..", "b.pdf"), 3, 1, "edit"));
            True(sync.Scheduled, "an export schedules a sync");
            try { Pump(() => File.Exists(syncFile) && new SyncSettings(settings.FilePath).LastSync > before && !sync.Running, 15); }
            catch (TimeoutException) { throw new InvalidOperationException($"automatic sync: scheduled {sync.Scheduled}, running {sync.Running}, file {File.Exists(syncFile)}, settings {File.ReadAllText(settings.FilePath)}"); }
            Pump(() => true);
            True(Owned415(panel, SyncNames.MessageWindow) is null, "an automatic sync shows no message");
            string moved = remote + "-away";
            Directory.Move(remote, moved);
            sync.AfterChange();
            Pump(() => view.ToastText == "同步沒有完成；請看「設定 → 元件 → 同步」", 15);
            Directory.Move(moved, remote);

            // 停止同步: 取消 keeps syncing; 否 stops and keeps the file; 是 stops and deletes it
            Click415(panel, SyncNames.Stop);
            var stop = Wait415(panel, SyncNames.StopWindow);
            Click415(stop, SyncNames.StopCancel);
            Pump(() => !stop.IsVisible, 5);
            Eq("folder", new SyncSettings(settings.FilePath).Provider, "取消 keeps syncing");
            Click415(panel, SyncNames.Stop);
            stop = Wait415(panel, SyncNames.StopWindow);
            Click415(stop, SyncNames.StopNo);
            try { Pump(() => new SyncSettings(settings.FilePath).Provider == "none" && Need415<TextBlock>(panel, SyncNames.Status).Text == "同步：未開啟", 10); }
            catch (TimeoutException) { throw new InvalidOperationException($"stop no: stop window visible {stop.IsVisible}, owned [{string.Join(",", panel.OwnedWindows.Select(w => w.Name + ":" + w.IsVisible))}], calls {((AccountSyncWindow)panel).StopCalls}, status {Need415<TextBlock>(panel, SyncNames.Status).Text}, messages [{Texts415(panel)}], toast {view.ToastText}, last {Need415<TextBlock>(panel, SyncNames.Last).Text}, settings {File.ReadAllText(settings.FilePath)}"); }
            True(File.Exists(syncFile), "否 keeps the sync file");
            sync.SaveContents(new Dictionary<string, bool>(), start: true, folderProvider: remote);
            Pump(() => Need415<Button>(panel, SyncNames.Stop).IsEnabled, 5);
            Click415(panel, SyncNames.Stop);
            try { stop = Wait415(panel, SyncNames.StopWindow, 5); }
            catch (TimeoutException) { throw new InvalidOperationException($"third stop: owned [{string.Join(",", panel.OwnedWindows.Select(w => w.Name + ":" + w.IsVisible))}], panel enabled {panel.IsEnabled}, stop calls {((AccountSyncWindow)panel).StopCalls}, settings {File.ReadAllText(settings.FilePath)}"); }
            Click415(stop, SyncNames.StopYes);
            try { Pump(() => new SyncSettings(settings.FilePath).Provider == "none" && !File.Exists(syncFile), 10); }
            catch (TimeoutException) { throw new InvalidOperationException($"stop yes: stop window visible {stop.IsVisible}, owned [{string.Join(",", panel.OwnedWindows.Select(w => w.Name + ":" + w.IsVisible))}], file {File.Exists(syncFile)}, messages [{Texts415(panel)}], toast {view.ToastText}, last {Need415<TextBlock>(panel, SyncNames.Last).Text}, settings {File.ReadAllText(settings.FilePath)}"); }

            // Google without a client: Tk's window; a web client is refused; a Desktop app client is installed
            Click415(panel, SyncNames.Google);
            var client = Wait415(panel, SyncNames.ClientWindow);
            True(client.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == "這個版本還沒有內建 Google 登入"), "client-missing heading (Tk)");
            string cdir = NewDir("t129-client");
            hooks.Client = Path.Combine(cdir, "web.json");
            File.WriteAllText(hooks.Client, "{\"web\": {\"client_id\": \"w\"}}");
            Click415(client, SyncNames.ClientChoose);
            True(Message415(client).StartsWith("尚未設定 Google OAuth 用戶端（google_oauth_client.json）。請看 SYNC_GUIDE。", StringComparison.Ordinal), "a web client is refused");
            hooks.Client = Path.Combine(cdir, "desktop.json");
            File.WriteAllText(hooks.Client, "{\"installed\": {\"client_id\": \"cid.apps.googleusercontent.com\", \"client_secret\": \"cs\"}}");
            string idToken = Jwt415(new JsonObject { ["email"] = "me@example.com" });
            hooks.Http = new FakeHttp415([
                (200, new JsonObject { ["access_token"] = "A", ["refresh_token"] = "R", ["expires_in"] = 3600, ["id_token"] = idToken }.ToJsonString()),
                (200, "{\"files\": []}"), (200, "{\"files\": []}"), (200, "{\"id\": \"F1\"}"),
            ]);
            hooks.Browser = url => Browser415(url, [], null);
            Click415(client, SyncNames.ClientChoose);
            Pump(() => File.Exists(Path.Combine(tk, GoogleSync.ClientFile)), 10);   // the client file is copied into the settings folder
            consent = Wait415(panel, SyncNames.ContentsWindow);
            Eq("同步到：Google 雲端硬碟的應用程式資料夾（drive.appdata）", Need415<TextBlock>(consent, SyncNames.Where).Text, "Google consent: where");
            Eq("同意並用 Google 登入", AutomationName415(Need415<Button>(consent, SyncNames.Agree)), "Google 同意 text");
            Click415(consent, SyncNames.Agree);
            Eq("同步完成：1 台電腦，2 筆歷史紀錄。", Message415(panel, 30), "Google: sign-in, then the first sync");
            Eq(string.Join(",", ["POST https://oauth2.googleapis.com/token", "GET " + GoogleSync.DriveFiles, "GET " + GoogleSync.DriveFiles, "POST " + GoogleSync.DriveUpload]),
                string.Join(",", hooks.Http.Calls.Select(c => AppStore.Str(c["method"]) + " " + AppStore.Str(c["url"]).Split('?')[0])), "Google requests");
            Eq("me@example.com", AppStore.Str(hooks.Tokens.Load()?["email"]), "the token is kept (memory store in the test)");
            Pump(() => Need415<TextBlock>(panel, SyncNames.Status).Text == "同步：Google 帳號 - me@example.com", 5);
            True(!File.ReadAllText(Path.Combine(tk, "sync_settings.json")).Contains("\"R\"", StringComparison.Ordinal), "no token in the settings file");

            // a cancelled sign-in: no message, nothing changes
            hooks.Browser = _ => true;
            hooks.Http = new FakeHttp415([]);
            Click415(panel, SyncNames.Google);
            consent = Wait415(panel, SyncNames.ContentsWindow);
            Click415(consent, SyncNames.Agree);
            var wait = Wait415(panel, SyncNames.SignInWindow);
            Click415(wait, SyncNames.SignInCancel);
            Pump(() => !wait.IsVisible, 5);
            Pump(() => true);
            True(Owned415(panel, SyncNames.MessageWindow) is null, "cancelling shows no message");
            Eq(0, hooks.Http.Calls.Count, "cancelling sends nothing");

            // 停止同步 → 是 (Google): delete the file, revoke, the token deleted. S6.83u (G2 A, the user 2026-12-27): first every other Leaf file
            // there is listed and deleted (here none), whatever this computer syncs
            hooks.Http = new FakeHttp415([(200, "{\"files\": []}"), (200, "{\"files\": [{\"id\": \"F1\"}]}"), (204, ""), (200, "")]);
            Click415(panel, SyncNames.Stop);
            stop = Wait415(panel, SyncNames.StopWindow);
            Click415(stop, SyncNames.StopYes);
            Pump(() => new SyncSettings(settings.FilePath).Provider == "none", 10);
            Eq(string.Join(",", ["GET " + GoogleSync.DriveFiles, "GET " + GoogleSync.DriveFiles, "DELETE " + GoogleSync.DriveFiles + "/F1", "POST " + GoogleSync.RevokeUrl]),
                string.Join(",", hooks.Http.Calls.Select(c => AppStore.Str(c["method"]) + " " + AppStore.Str(c["url"]).Split('?')[0])), "Google stop requests");
            True(hooks.Tokens.Deleted && hooks.Tokens.Load() is null, "the token is deleted");
            panel.Close();
            Pump(() => !panel.IsVisible, 5);

            // English, dark, 1024 wide
            vm.SetLanguage(ShellText.En);
            Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
            window.Width = 1024;
            Pump(() => true);
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => Find413b<Control>(view.CurrentPage!, ComponentNames.Card) is not null, 10);
            card = Find413b<Control>(view.CurrentPage!, ComponentNames.Card)!;
            set = Row().GetVisualDescendants().OfType<Button>().First(b => b.Name == ComponentNames.Set);
            set.BringIntoView();
            Pump(() => true);
            MouseClick(window, set);
            panel = Wait415(window, SyncNames.Window);
            Eq("Account and sync", panel.Title, "English title");
            Eq("Sync: off", Need415<TextBlock>(panel, SyncNames.Status).Text, "English status");
            Eq("Sync now", AutomationName415(Need415<Button>(panel, SyncNames.Now)), "English item");
            Eq(ThemeVariant.Dark, panel.ActualThemeVariant, "dark");
            True(panel.Bounds.Width <= 1024, "the panel fits a 1024-wide screen");
            panel.Close();
            Pump(() => !panel.IsVisible, 5);
        }
        finally
        {
            Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
            Close(window, vm);
        }
    }

    private static string AutomationName415(Control c) => Avalonia.Automation.AutomationProperties.GetName(c) ?? "";
}
