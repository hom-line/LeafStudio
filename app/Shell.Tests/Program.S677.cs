using System.Diagnostics;
using Avalonia;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Testing;
using LeafStem.Core.Models;
using LeafStem.UI.Workbench;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;
using DuplexScanPDF.Translate;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;
using Folds = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Folds;
using ShellViewModel = DuplexScanPDF.Shell.UI.ShellViewModel;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.77 (spec _handoff/S6_77_FIXES_SPEC_zh_TW.md, Q1-Q5 A): fixes before Phase 4.</summary>
internal static partial class Program
{
    private static HashSet<int> S677Pings() => Process.GetProcessesByName("PING").Select(p => { using (p) return p.Id; }).ToHashSet();

    private static bool S677Runs(int id)
    {
        try
        {
            using var p = Process.GetProcessById(id);
            return !p.HasExited;
        }
        catch (ArgumentException) { return false; }
    }

    /// <summary>T706 (Q1 A #3, #4): a Leaf Chat command that starts a program and leaves at once: the program is in the command's job
    /// (it was started held still), and the switch off (<see cref="ProcessCommandRunner.EndAll"/>) ends it; 停止 ends a command with all
    /// it started; 中斷 of an MCP server ends what the server started.</summary>
    private static void T706ChatLeftovers()
    {
        string folder = NewDir("s677-cli");
        ProcessCommandRunner.EndAll();
        var runner = new ProcessCommandRunner();
        var before = S677Pings();

        // a command that leaves a program running behind it
        var left = runner.Run(new CommandRequest("cmd", "start \"\" /b ping -n 120 127.0.0.1 >nul", folder), _ => { }, CancellationToken.None);
        Pump(() => left.IsCompleted, 20);
        Eq("", left.Result.Stopped, "the command itself ended");
        int[] orphans = [];
        Pump(() => (orphans = [.. S677Pings().Except(before)]).Length > 0, 10);
        Eq(1, orphans.Length, "ping runs on after its command");
        Eq(1, ProcessCommandRunner.Left, "its job still has it");
        Eq(1, ProcessCommandRunner.EndAll(), "the switch off ends it");
        True(S672Until(() => !S677Runs(orphans[0]), 10), "ping has ended");
        Eq(0, ProcessCommandRunner.Left, "nothing left");

        // 停止: the command and what it started
        before = S677Pings();
        using (var stop = new CancellationTokenSource())
        {
            var run = runner.Run(new CommandRequest("cmd", "start \"\" /b ping -n 120 127.0.0.1 >nul & ping -n 120 127.0.0.1 >nul", folder), _ => { }, stop.Token);
            int[] two = [];
            Pump(() => (two = [.. S677Pings().Except(before)]).Length == 2, 10);
            Eq(2, two.Length, "two pings");
            stop.Cancel();
            Pump(() => run.IsCompleted, 20);
            Eq("chat.cli.stopped", run.Result.Stopped, "stopped");
            True(S672Until(() => two.All(id => !S677Runs(id)), 10), "both pings ended");
        }

        // an MCP server that starts a program: 中斷 ends both
        before = S677Pings();
        var server = new McpServer("s677", "s677", "cmd", ["/d", "/c", "start /b ping -n 120 127.0.0.1 >nul & ping -n 120 127.0.0.1 >nul"], folder, [], []);
        var mcp = StdioMcpTransport.Start(server, new Dictionary<string, string>());
        int[] mine = [];
        Pump(() => (mine = [.. S677Pings().Except(before)]).Length == 2, 10);
        Eq(2, mine.Length, "the server's two pings");
        var ending = mcp.DisposeAsync().AsTask();
        Pump(() => ending.IsCompleted, 10);
        True(S672Until(() => mine.All(id => !S677Runs(id)), 10), "中斷 ended both");
    }

    /// <summary>A model that says a few words, then breaks off (its stream ended before [DONE]).</summary>
    private sealed class S677Broken : IChatModel
    {
        public async IAsyncEnumerable<string> Answer(IReadOnlyList<ChatTurn> turns, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancel)
        {
            await Task.Delay(1, cancel);
            yield return "半截";
            throw new ModelEngineException("ENGINE_CUT", "the answer ended before [DONE]");
        }
    }

    private static async Task<(string Text, string Problem)> S677Read(IAsyncEnumerable<ChatPart> parts)
    {
        var text = new System.Text.StringBuilder();
        try
        {
            await foreach (var p in parts) if (!p.Thought) text.Append(p.Text);
            return (text.ToString(), "");
        }
        catch (ModelEngineException e) { return (text.ToString(), e.Code); }
        catch (WebProblem e) { return (text.ToString(), e.Key); }
    }

    /// <summary>T707 (Q1 A #1, #2, #5): a conversation that cannot be saved is kept whole in recovery\ and the note says where; a stream that
    /// ends before [DONE] (the local engine and a cloud service) is an answer that broke off, marked, and a regenerated one gives the old
    /// answer back; settings saved at the same time from many threads each keep their change.</summary>
    private static void T707Kept()
    {
        // #1: the conversations' folder is a file: nothing can be saved there; the copy goes to recovery\ beside it
        string root = NewDir("s677-kept");
        string blocked = Path.Combine(root, "chat");
        File.WriteAllText(blocked, "not a folder");
        var history = new ChatHistory(blocked);
        var c = new ChatConversation(Guid.NewGuid(), "存不下", DateTimeOffset.Now, [new ChatTurn("user", "問題"), new ChatTurn("assistant", new string('答', 5000))]);
        True(!history.Save(c), "it cannot be saved");
        string? kept = history.Recover(c);
        Eq(Path.Combine(root, "recovery", c.Id.ToString("D") + ".json"), kept, "kept beside the folder");
        var back = new ChatHistory(Path.Combine(root, "recovery")).Load(c.Id);
        Eq(("問題", 5000), (back!.Turns[0].Text, back.Turns[1].Text.Length), "whole");

        // #1 in the window: the note names the file (a folder where the conversation's file goes: it cannot be written)
        string windowChat = Path.Combine(NewDir("s677-window"), "chat");
        Directory.CreateDirectory(windowChat);
        var (window, vm, view) = S642Open(windowChat, () => new S642Runtime(() => new ChatStart(new S668Quick(), null)));
        try
        {
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar));
            var home = vm.HomeChat;
            S642Say(view, "存一下");
            Pump(() => home.Lines.Count == 2 && home.Lines[1].Latest?.Invoke() is { Length: > 0 });
            Pump(() => home.Saving.IsCompleted);
            string file = Path.Combine(windowChat, home.Id.ToString("D") + ".json");
            if (File.Exists(file)) File.Delete(file);
            Directory.CreateDirectory(file);
            home.Stop();
            Pump(() => !home.Answering && home.Saving.IsCompleted && home.SaveFailed && home.Recovered.Length > 0, 15);
            Eq(Path.Combine(Path.GetDirectoryName(windowChat)!, "recovery", home.Id.ToString("D") + ".json"), home.Recovered, "beside the conversations");
            True(File.Exists(home.Recovered), "the copy is there: " + home.Recovered);
            Pump(() => true);
            True(view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains(home.Recovered, StringComparison.Ordinal) == true), "the note says where");
        }
        finally { window.Close(); }

        // #2: the local engine's stream ends before [DONE]
        static HttpResponseMessage Sse(string body) => new(System.Net.HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "text/event-stream") };
        const string Two = "data: {\"choices\":[{\"delta\":{\"content\":\"一\"}}]}\n\ndata: {\"choices\":[{\"delta\":{\"content\":\"二\"}}]}\n\n";
        var cut = new ChatModelClient("http://127.0.0.1:9", new S648Handler((_, _) => Sse(Two)));
        var read = S677Read(cut.Stream(new ChatAsk([new ChatTurn("user", "q")]), CancellationToken.None));
        Pump(() => read.IsCompleted, 10);
        Eq(("一二", "ENGINE_CUT"), read.Result, "local: broke off");
        var whole = new ChatModelClient("http://127.0.0.1:9", new S648Handler((_, _) => Sse(Two + "data: [DONE]\n\n")));
        read = S677Read(whole.Stream(new ChatAsk([new ChatTurn("user", "q")]), CancellationToken.None));
        Pump(() => read.IsCompleted, 10);
        Eq(("一二", ""), read.Result, "local: whole");
        // and a cloud service
        using (var web = new WebAccess(new S648Handler((_, _) => Sse(Two))))
        {
            var cloud = new ChatModelClient(web, new Uri("https://example.com/v1/chat/completions"), "m", null);
            read = S677Read(cloud.Stream(new ChatAsk([new ChatTurn("user", "q")]), CancellationToken.None));
            Pump(() => read.IsCompleted, 10);
            Eq(("一二", "chat.web.broke"), read.Result, "cloud: broke off");
        }

        // #2 in the window: marked, and a regenerated answer that breaks off gives the old one back
        string chat = NewDir("s677-cut");
        IChatModel current = new S642Model { Wait = 1 };
        (window, vm, view) = S642Open(chat, () => new S642Runtime(() => new ChatStart(current, null)));
        try
        {
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar));
            var home = vm.HomeChat;
            S642Say(view, "第一題");
            Pump(() => !home.Answering && home.Lines.Count == 2 && home.Lines[1].Text.EndsWith("字19", StringComparison.Ordinal));
            string answer = home.Lines[1].Text;
            current = new S677Broken();
            True(home.Regenerate(), "regenerate");
            Pump(() => !home.Answering);
            Pump(() => true);
            Eq((2, answer), (home.Lines.Count, home.Lines[^1].Text), "the old answer is back, not the half one");
            // codex677 #3: the half one is kept aside, said, and its folder can be opened
            Pump(() => home.Aside.Length > 0, 10);
            True(File.Exists(home.Aside) && File.ReadAllText(home.Aside).Contains("半截", StringComparison.Ordinal), "the half one is kept: " + home.Aside);
            Pump(() => S621Has(view, HN.RecoveryOpen));
            True(view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains(home.Aside, StringComparison.Ordinal) == true), "the note says where");
            string? opened = null;
            var open = HomeChatView.OpenFolder;
            HomeChatView.OpenFolder = f => opened = f;
            try { S643Click(view, HN.RecoveryOpen); }
            finally { HomeChatView.OpenFolder = open; }
            Eq(Path.GetDirectoryName(home.Aside), opened, "its folder is opened");
            S642Say(view, "第二題");
            Pump(() => !home.Answering && home.Lines.Count == 4);
            Pump(() => true);
            True(home.Lines[3].Broke, "the new one broke off");
            True(S642Line(view, 3).EndsWith("半截 " + vm.T("chat.home.broke"), StringComparison.Ordinal), "and says so: " + S642Line(view, 3));
            Pump(() => !S621Has(view, HN.RecoveryOpen), 5);          // a new question: that note is gone
            // codex677 #12: the mark is saved with it and comes back
            Pump(() => home.Saving.IsCompleted);
            string saved = Path.Combine(chat, home.Id.ToString("D") + ".json");
            Pump(() => S643Json(saved)?["turns"] is System.Text.Json.Nodes.JsonArray { Count: 4 } t && (bool?)t[3]!["broke"] == true, 10);
            var again = new ChatHistory(chat).Load(home.Id)!;
            True(again.Turns[3].Broke && !again.Turns[1].Broke, "read back with it");
        }
        finally { window.Close(); }

        // #5: settings changed at the same time from many threads each keep their change
        string data = NewDir("s677-settings");
        var settings = new ShellSettings { DataDirectory = data };
        var saves = new Action[] { () => settings.SaveSplash(false), () => settings.SaveShowLabels(true), () => settings.SaveLargeText(true),
            () => settings.SaveSearchText(false), () => settings.SaveUiTheme(ShellSettings.ThemeDark), () => settings.SaveUiAnimations(ShellSettings.AnimationsOff) };
        for (int round = 0; round < 10; round++)
        {
            File.Delete(Path.Combine(data, "settings.json"));
            Task.WaitAll([.. saves.Select(Task.Run)]);
            var now = new ShellSettings { DataDirectory = data };
            Eq((false, true, true, false, ShellSettings.ThemeDark, ShellSettings.AnimationsOff),
                (now.LoadSplash(), now.LoadShowLabels(), now.LoadLargeText(), now.LoadSearchText(), now.LoadUiTheme(), now.LoadUiAnimations()), "round " + round + ": every change kept");
        }

        // codex677 #5: a sync that ends writes only its time and error; a change of what is synced made meanwhile stays
        string syncFile = Path.Combine(data, "sync_settings.json");
        SyncSettings.Edit(syncFile, s => { s.Provider = "folder"; s.Categories["history"] = true; });
        var during = new SyncSettings(syncFile);
        SyncSettings.Edit(syncFile, s => s.Categories["history"] = false);
        (during.LastSync, during.LastError) = (42, "");
        during.SaveStatus();
        var after = new SyncSettings(syncFile);
        Eq((false, 42.0, "folder"), (after.Category("history"), after.LastSync, after.Provider), "the change meanwhile is kept, the time is written");
    }

    /// <summary>S642Open with its own settings folder (so a test can break the settings file).</summary>
    private static (Window Window, ShellViewModel Vm, ShellView View) S677Open(string chat, string shell)
    {
        var s = Services(NotesEnv([], out _), shell);
        var opened = Open(new ShellServices
        {
            Records = s.Records, OpenInSystem = s.OpenInSystem, Notes = s.Notes, Camera = s.Camera, RestoreCameraTempRoot = s.RestoreCameraTempRoot, Settings = s.Settings,
            LocateAlgo = s.LocateAlgo, AlgoSessionBase = s.AlgoSessionBase, AlgoStartDelay = null, HandwritingUserData = s.HandwritingUserData, CreateNotes = s.CreateNotes,
            EngineStatus = s.EngineStatus, TempRoot = NewDir("s677-temp"), ChatData = chat, ChatRuntime = _ => null, ChatModels = NewDir("s677-models"),
        });
        opened.Vm.HomeChat.Dictation = new S650Dictation();
        return opened;
    }

    /// <summary>T708 (Q3 A #1-#3, #9): Leaf Chat's side bar and the shared menu: folding 近期對話 folds the selected conversation's buttons too; a
    /// low window lets the side bar scroll (the list keeps its rows), a tall one does not; a menu opened the first time at the window's foot
    /// stays inside it; a fold that cannot be saved is said.</summary>
    private static void T708SideAndMenu()
    {
        string chat = NewDir("s677-side"), shell = NewDir("s677-shell");
        True(new ChatHistory(chat).Save(S667Long(3)), "a saved conversation");
        var (window, vm, view) = S677Open(chat, shell);
        try
        {
            window.Width = 1400;
            window.Height = 900;
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar) && S621Has(view, HN.Item(0)));
            // #1
            S643Click(view, HN.Item(0));
            Pump(() => vm.HomeChat.Active && S621Has(view, HN.Actions));
            Click(S669Button(view, HN.FoldRecent));
            Pump(() => true);
            True(!S621Has(view, HN.Actions) && !S621Has(view, HN.Rename), "folded: 改名／移動／刪除 go too");
            Click(S669Button(view, HN.FoldRecent));
            Pump(() => true);
            True(S621Has(view, HN.Actions), "and come back");

            // #2: tall: the list takes what is left, nothing scrolls
            var side = Named<ScrollViewer>(view, HN.SideScroll);
            Control List() => (Control)Named<StackPanel>(view, HN.Folders).Parent!;
            Pump(() => true);
            Pump(() => true);
            True(side.Extent.Height <= side.Viewport.Height + 1, $"tall: no scrolling ({side.Extent.Height:0} in {side.Viewport.Height:0})");
            True(List().Bounds.Height > HomeChatView.SideListMin, "the list is tall: " + List().Bounds.Height);
            // low: the side bar scrolls; the list keeps its rows; the last part can be reached
            window.Height = 480;
            Pump(() => true);
            Pump(() => true);
            Pump(() => true);
            True(side.Extent.Height > side.Viewport.Height + 1, $"low: it scrolls ({side.Extent.Height:0} in {side.Viewport.Height:0})");
            True(List().Bounds.Height >= HomeChatView.SideListMin - 1, "the list keeps its rows: " + List().Bounds.Height);
            side.Offset = new Vector(0, side.Extent.Height);
            Pump(() => true);
            var foot = S669Button(view, HN.FootSettings);
            var at = foot.TranslatePoint(new Point(0, foot.Bounds.Height), side);
            True(at is { } p && p.Y <= side.Viewport.Height + 1, "the last part is reached: " + at);
            window.Height = 900;
            Pump(() => true);
            Pump(() => true);
            True(side.Extent.Height <= side.Viewport.Height + 1, "tall again: no scrolling");

            // #9: the settings file cannot be written (a folder in its place): said, and it is folded all the same
            string file = Path.Combine(shell, "settings.json");
            if (File.Exists(file)) File.Delete(file);
            Directory.CreateDirectory(file);
            Click(S669Button(view, HN.FoldTools));
            Pump(() => true);
            True(Named<TextBlock>(view, HN.Status) is { IsEffectivelyVisible: true } said && said.Text == vm.T("chat.fold.notkept"), "said it was not kept");
            True(vm.Prefs.IsFolded(Folds.Tools), "folded all the same");
        }
        finally { window.Close(); }

        // #3: a menu opened the first time, from a button at the foot of the window, stays inside it
        var opener = new Button { Name = "S677Opener", Content = "選單", VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        var menu = new DuplexScanPDF.Shell.UI.Design.LeafMenuFlyout();
        for (int i = 0; i < 10; i++) menu.Items.Add(new MenuItem { Header = "項目 " + i });
        opener.Flyout = menu;
        var small = new Window { Width = 500, Height = 320, Content = new Grid { Children = { opener } } };
        small.Show();
        try
        {
            Pump(() => opener.Bounds.Height > 0);
            menu.ShowAt(opener);
            Pump(() => true);
            Pump(() => true);
            var presenter = menu.Items.OfType<MenuItem>().First().GetVisualAncestors().OfType<MenuFlyoutPresenter>().First();
            var top = presenter.PointToScreen(default);
            var owner = small.PointToScreen(default);
            double scale = TopLevel.GetTopLevel(presenter)?.RenderScaling ?? 1;
            True(presenter.Bounds.Height > 100, "ten items: " + presenter.Bounds.Height);
            True(top.Y >= owner.Y - 1 && top.Y + presenter.Bounds.Height * scale <= owner.Y + 320 * scale + 1, $"inside the window: {top.Y}+{presenter.Bounds.Height} in {owner.Y}+320");
            True(top.X >= owner.X - 1 && top.X + presenter.Bounds.Width * scale <= owner.X + 500 * scale + 1, "and across");
            // the first time, as on a real window: no size known yet (0); the menu is measured and opens above the button
            var placement = (Avalonia.Controls.Primitives.PopupPositioning.CustomPopupPlacement)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(
                typeof(Avalonia.Controls.Primitives.PopupPositioning.CustomPopupPlacement));
            // its properties have no setters: their fields are set
            void Set(string name, object value)
            {
                var type = typeof(Avalonia.Controls.Primitives.PopupPositioning.CustomPopupPlacement);
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                if (type.GetProperty(name, flags) is { CanWrite: true } property) { property.SetValue(placement, value); return; }
                var field = type.GetField("<" + name + ">k__BackingField", flags) ?? type.GetFields(flags).Single(f => f.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
                field.SetValue(placement, value);
            }
            Set("PopupSize", new Size(0, 0));
            Set("Target", opener);
            Set("AnchorRectangle", new Rect(opener.Bounds.Size));
            DuplexScanPDF.Shell.UI.Design.LeafMenuFlyout.KeepInsideWindow(placement, presenter);
            var origin = opener.TranslatePoint(default, small)!.Value;
            double y = origin.Y + placement.Offset.Y;
            True(y + presenter.DesiredSize.Height <= 320 + 1 && y >= -1, $"size 0 at first: measured, inside: {y} + {presenter.DesiredSize.Height}");
            menu.Hide();
        }
        finally { small.Close(); }
    }

    /// <summary>T709 (Q3 A #4-#8): a .git folder opened is said to be one; a run whose tests passed but whose program ended with an error says so;
    /// unittest modules with a space or "-" in their names get their results; a language server that does not answer is ended; Python keeps both
    /// notes of a run whose output and charts were both cut.</summary>
    private static void T709Workbench()
    {
        // #4
        string project = NewDir("s677-gitdir");
        string inner = Path.Combine(project, ".git");
        Directory.CreateDirectory(Path.Combine(inner, "objects"));
        True(WorkbenchViewModel.InsideGitFolder(Path.Combine(inner, "objects")) && WorkbenchViewModel.InsideGitFolder(inner) && !WorkbenchViewModel.InsideGitFolder(project), "inside .git");
        var b = S672Open(inner, allowed: true);
        try
        {
            True(S672Until(() => { Pump(() => true); return b.W.GitState == "workbench.git.insidegit"; }, 15), "said it is a .git folder: " + b.W.GitState);
        }
        finally { S672Close(b); }

        var python = S674Python() ?? throw new InvalidOperationException("T709 needs python.exe on the PATH");
        // #5: all passed, but the program ended with 3
        string quiet = NewDir("s677-exit");
        S621Write(Path.Combine(quiet, "test_exit.py"), "import atexit, os, unittest\n\natexit.register(lambda: os._exit(3))\n\n\nclass Exit(unittest.TestCase):\n    def test_ok(self):\n        self.assertTrue(True)\n");
        b = S672Open(quiet, allowed: true);
        try
        {
            b.W.TestsPython = python;
            S674Settle(b);
            Eq(1, b.W.Tests.Count, "one");
            Eq(null, S674Run(b, b.W.RunAllTests(), first: true), "ran");
            Eq((TestRunStatus.Passed, (int?)3), (b.W.Tests[0].Status, b.W.TestsExit), "passed, but the program said 3");
            True(S672Until(() => StemProcess.Running.Count == 0, 15), "nothing left running");
        }
        finally { S672Close(b); }

        // #6: a folder with a space, a file with "-"
        string odd = NewDir("s677-names");
        S621Write(Path.Combine(odd, "my dir", "test_a-b.py"), "import unittest\n\n\nclass Case(unittest.TestCase):\n    def test_x(self):\n        self.assertEqual(2, 1 + 1)\n\n    def test_y(self):\n        self.assertEqual(3, 1 + 1, \"不對\")\n");
        b = S672Open(odd, allowed: true);
        try
        {
            b.W.TestsPython = python;
            S674Settle(b);
            Eq(2, b.W.Tests.Count, "two");
            Eq(null, S674Run(b, b.W.RunAllTests(), first: true), "ran");
            var all = b.W.Tests.ToDictionary(t => t.MethodName);
            Eq((TestRunStatus.Passed, TestRunStatus.Failed), (all["test_x"].Status, all["test_y"].Status), "their results: " + all["test_y"].ErrorMessage);
            True(all["test_y"].ErrorMessage.Contains("不對", StringComparison.Ordinal) || all["test_y"].StackTrace.Contains("不對", StringComparison.Ordinal), "its message");
            Eq(null, b.W.TestsExit, "a test failed: no other note");
            True(S672Until(() => StemProcess.Running.Count == 0, 15), "nothing left running");
        }
        finally { S672Close(b); }

        // #6 (codex677 #17): the reader itself, whatever runs the tests here: a name with a space or "-", and a docstring's line in brackets
        // (no dotted name: not a test) does not take the place of the test it follows
        var parsed = LocalTestRunnerService.ParseUnittestOutput([
            "test_x (my dir.test_a-b.Case.test_x) ... ok",
            "test_y (test_a-b.Case.test_y)",
            "Check (valid input) ... FAIL",
            "",
            "Ran 2 tests in 0.001s",
        ], TimeSpan.FromMilliseconds(2)).ToDictionary(r => r.Name, r => r.Status);
        Eq(2, parsed.Count, "two: " + string.Join(", ", parsed.Keys));
        Eq((TestRunStatus.Passed, TestRunStatus.Failed), (parsed["my dir.test_a-b.Case.test_x"], parsed["test_a-b.Case.test_y"]), "each its own");

        // #7: a server that never answers is ended after three
        string root = S675Folder("s677-silent");
        using (var server = new S675Server("silent"))
        {
            b = S672Open(root, allowed: true);
            try
            {
                S675Start(b);
                int pid = S675Pid(server);
                for (int i = 0; i < 3; i++)
                {
                    var asking = b.W.HoverAt(b.W.Active!, 0, 6);
                    Pump(() => asking.IsCompleted, 10);
                    True(asking.Result is null, "no answer " + i);
                }
                True(S672Until(() => S675Gone(pid), 10), "it was ended");
            }
            finally { S672Close(b); }
        }

        // #8
        var cell = new PythonCell(1, "x");
        WorkbenchViewModel.AddNote(cell, "workbench.python.cut");
        WorkbenchViewModel.AddNote(cell, "workbench.python.plots.cut");
        WorkbenchViewModel.AddNote(cell, "workbench.python.cut");
        Eq("workbench.python.cut workbench.python.plots.cut", cell.Note, "both, once each");
    }
}
