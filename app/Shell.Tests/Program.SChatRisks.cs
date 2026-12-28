using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>CHAT_RISKS T940-: Leaf Chat's old risks, part 1 (spec _handoff/CHAT_RISKS_SPEC_zh_TW.md, R1-R4, O1, O2 all A, the user 2026-12-27).</summary>
internal static partial class Program
{
    /// <summary>T940 (R4a A): a question is on the disk once it is asked; Leaf Studio closed while the answer comes keeps what came (stopped);
    /// 重新產生 writes nothing early (the old answer stays on the disk), and closed meanwhile the old one is what is kept.</summary>
    private static void T940ChatCloseKeeps()
    {
        string chat = NewDir("cr-close");
        var history = new ChatHistory(chat);
        var runtime = new S642Runtime(() => new ChatStart(new S668Quick(), null));
        var vm = new HomeChatViewModel(() => runtime, history, chat);
        True(vm.Send("關掉前的問題"), "asked");
        Guid id = vm.Id;
        Pump(() => history.Load(id) is { Turns.Count: 1 });
        Eq("關掉前的問題", history.Load(id)!.Turns[0].Text, "the question is on the disk while the answer comes");
        Pump(() => vm.Lines[1].Latest?.Invoke() == "甲0甲1甲2甲3甲4");
        vm.Dispose();
        var kept = history.Load(id)!;
        Eq((2, "甲0甲1甲2甲3甲4", true), (kept.Turns.Count, kept.Turns[1].Text, kept.Turns[1].Stopped), "closed: what came is kept, stopped");

        // 重新產生: the old answer stays on the disk; closed meanwhile, it is the one kept
        var model = new S642Model { Wait = 1 };
        var runtime2 = new S642Runtime(() => new ChatStart(model, null));
        var vm2 = new HomeChatViewModel(() => runtime2, history, chat);
        True(vm2.Send("第二題"), "asked");
        Pump(() => !vm2.Answering);
        Guid second = vm2.Id;
        string old = vm2.Lines[^1].Text;
        Pump(() => history.Load(second) is { Turns.Count: 2 } c && c.Turns[1].Text == old);
        model.Wait = 60;
        model.Part = i => i < 40 ? "新" + i : null;
        True(vm2.Regenerate(), "regenerate");
        Pump(() => vm2.Lines[^1].Text.Contains("新1", StringComparison.Ordinal));
        Pump(() => vm2.Saving.IsCompleted);
        Eq(old, history.Load(second)!.Turns[^1].Text, "the old answer is still on the disk while the new one comes");
        vm2.Dispose();
        // CHAT_VERSIONS V4 A (user 2026-12-27: 「四個都可以改」): what came is kept (stopped) and the old answer is its first version
        var closed = history.Load(second)!;
        Eq((2, true, old), (closed.Turns.Count, closed.Turns[^1].Stopped && closed.Turns[^1].Text.StartsWith("新0", StringComparison.Ordinal), closed.Turns[^1].Versions?[0].Text),
            "closed: what came is kept, the old answer is a version");
    }

    /// <summary>T941 (R4b A): an answer with only thinking, or with nothing, says so and can be asked again from there; neither is saved.</summary>
    private static void T941ChatNoWords()
    {
        string chat = NewDir("cr-nowords");
        var model = new S643Model { Wait = 5, Part = (_, i) => i < 3 ? new ChatPart("想" + i, true) : null };
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar));
            var home = vm.HomeChat;
            S642Say(view, "只會想的問題");
            Pump(() => !home.Answering);
            Eq(("thought", "", "想0想1想2"), (home.Lines[^1].Problem, home.Lines[^1].Text, home.Lines[^1].Thought), "only thinking: said so");
            Pump(() => S621Has(view, HN.Regenerate));
            Pump(() => home.Saving.IsCompleted);
            Eq(1, new ChatHistory(chat).Load(home.Id)!.Turns.Count, "not saved (the question is)");

            model.Part = (_, i) => i == 0 ? new ChatPart("答案", false) : null;
            S621Click(view, HN.Regenerate);
            Pump(() => !home.Answering && home.Lines[^1].Problem is null);
            Eq((2, "答案"), (home.Lines.Count, home.Lines[^1].Text), "asked again from there");
            Pump(() => new ChatHistory(chat).Load(home.Id) is { Turns.Count: 2 });

            model.Part = (_, _) => null;
            S642Say(view, "什麼都不答的問題");
            Pump(() => !home.Answering);
            Eq(("empty", ""), (home.Lines[^1].Problem, home.Lines[^1].Text), "nothing: said so");
            Pump(() => S621Has(view, HN.Regenerate));
            Pump(() => home.Saving.IsCompleted);
            Eq(3, new ChatHistory(chat).Load(home.Id)!.Turns.Count, "not saved");
            Eq(vm.T("chat.home.problem.empty"), Named<Border>(view, HN.Line(home.Lines.Count - 1)).GetVisualDescendants().OfType<SelectableTextBlock>().First().Text, "the words on it");

            // stopped before anything came: no such note (it was stopped)
            model.Wait = 2000;
            model.Part = (_, i) => i == 0 ? new ChatPart("慢", false) : null;
            S642Say(view, "停下來的問題");
            Pump(() => home.Answering);
            home.Stop();
            Pump(() => !home.Answering);
            Eq(null as string, home.Lines[^1].Problem, "stopped: not called empty");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T942 (R4c A): a regenerated answer stopped gives the old one back and the note says so; asking again clears it.</summary>
    private static void T942ChatPutBack()
    {
        string chat = NewDir("cr-putback");
        var model = new S642Model { Wait = 1 };
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar));
            var home = vm.HomeChat;
            S642Say(view, "第一題");
            Pump(() => !home.Answering);
            string old = home.Lines[^1].Text;
            string Note() => Named<TextBlock>(view, HN.Note).Text ?? "";
            Eq(vm.T("chat.home.hint"), Note(), "the usual note");
            model.Wait = 60;
            model.Part = i => i < 40 ? "新" + i : null;
            True(home.Regenerate(), "regenerate");
            Pump(() => home.Lines[^1].Text.Contains("新1", StringComparison.Ordinal));
            home.Stop();
            Pump(() => !home.Answering);
            Pump(() => true);
            // CHAT_VERSIONS V4 A (user 2026-12-27: 「四個都可以改」): stopped with words is a version (nothing put back); one where nothing came gives the old one back
            Eq((false, 2, vm.T("chat.home.hint")), (home.OldBack, home.Lines[^1].Versions.Count, Note()), "stopped with words: kept as a version, no note");
            string shown = home.Lines[^1].Text;
            model.Wait = 1;
            model.Part = _ => null;
            True(home.Regenerate(), "regenerate: nothing comes");
            Pump(() => !home.Answering);
            Pump(() => true);
            Eq((true, shown), (home.OldBack, home.Lines[^1].Text), "the old answer is back");
            Eq(vm.T("chat.home.putback"), Note(), "and the note says so");
            model.Wait = 1;
            model.Part = i => i < 3 ? "再" + i : null;
            S642Say(view, "第二題");
            Pump(() => !home.Answering);
            Pump(() => true);
            Eq((false, vm.T("chat.home.hint")), (home.OldBack, Note()), "asked again: the note is the usual one");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T943 (R1b A): of a side-by-side turn, a side not chosen that was stopped is kept so (a file without the mark: not stopped) and
    /// shown so again.</summary>
    private static void T943ChatSideStopped()
    {
        string chat = NewDir("cr-sides");
        var history = new ChatHistory(chat);
        var c = S668Sides(1);
        var side = c.Turns[1].Side!;
        c = c with { Turns = [c.Turns[0], c.Turns[1] with { Side = side with { Others = [side.Others[0] with { Stopped = true }, side.Others[1]] } }] };
        True(history.Save(c), "saved");
        string json = File.ReadAllText(Path.Combine(chat, c.Id.ToString("D") + ".json"));
        Eq(1, json.Split("\"stopped\"").Length - 1, "only the stopped side has the mark");
        var back = history.Load(c.Id)!;
        Eq((true, false), (back.Turns[1].Side!.Others[0].Stopped, back.Turns[1].Side!.Others[1].Stopped), "read back");

        var model = new S642Model { Wait = 1 };
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var vm = new HomeChatViewModel(() => runtime, history, chat);
        True(vm.Open(back), "opened");
        Eq((false, true, false), (vm.Lines[1].Stopped, vm.Lines[2].Stopped, vm.Lines[3].Stopped), "B shown stopped, A and beam not");
        True(vm.Send("下一題"), "asked");
        Pump(() => !vm.Answering);
        Pump(() => history.Load(c.Id) is { Turns.Count: 4 });
        Eq(true, history.Load(c.Id)!.Turns[1].Side!.Others[0].Stopped, "still stopped when saved again");
        vm.Dispose();
    }

    /// <summary>T944 (R1 A, S6.68 2nd #12): 重新產生 with tools: a tool that did something keeps the new answer though it is stopped; one that
    /// did nothing (不同意) gives the old one back.</summary>
    private static void T944ChatRegenerateTools()
    {
        string chat = NewDir("cr-tools");
        var history = new ChatHistory(chat);
        var model = new S643Model { Wait = 5, Part = (_, i) => i == 0 ? new ChatPart("舊答", false) : null };
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var tools = new S645Tools();
        var vm = new HomeChatViewModel(() => runtime, history, chat) { Tools = tools };
        try
        {
            True(vm.Send("把貓的圖片去背"), "asked");
            Pump(() => !vm.Answering);
            Pump(() => history.Load(vm.Id) is { Turns.Count: 2 });
            const string call = "{\"sourceId\":\"0193a1b2-0000-7000-8000-0000000000bb\",\"projectId\":\"0193a1b2-0000-7000-8000-000000000002\"}";
            // the tool does something, then the answer is stopped
            int first = model.Asks.Count;
            model.Wait = 30;
            model.Part = (n, i) => n == first + 1 ? (i == 0 ? S645Call(("image_remove_background", call)) : null) : i < 200 ? new ChatPart("新" + i, false) : null;
            True(vm.Regenerate(), "regenerate");
            Pump(() => vm.Lines.Any(l => l.Role == "tool" && l.ToolState == "asking"));
            True(vm.Decide(vm.Lines.Last(l => l.Role == "tool"), true), "同意");
            Pump(() => vm.Lines[^1].Text.Contains("新1", StringComparison.Ordinal));
            vm.Stop();
            Pump(() => !vm.Answering);
            Pump(() => true);
            Eq(1, tools.Calls.Count, "the tool was done");
            True(vm.Lines[^1].Text.StartsWith("新0", StringComparison.Ordinal) && !vm.OldBack, "the new answer stays: " + vm.Lines[^1].Text);
            Pump(() => vm.Saving.IsCompleted);
            var saved = history.Load(vm.Id)!;
            True(saved.Turns[^1].Text.StartsWith("新0", StringComparison.Ordinal) && saved.Turns[^1].Done is { Length: > 0 }, "and on the disk, with what was done");

            // 不同意: nothing done; stopped: the old one is back
            string kept = vm.Lines[^1].Text;
            int second = model.Asks.Count;
            model.Part = (n, i) => n == second + 1 ? (i == 0 ? S645Call(("image_remove_background", call)) : null) : i < 200 ? new ChatPart("又" + i, false) : null;
            True(vm.Regenerate(), "regenerate again");
            Pump(() => vm.Lines.Any(l => l.Role == "tool" && l.ToolState == "asking"));
            True(vm.Decide(vm.Lines.Last(l => l.Role == "tool" && l.ToolState == "asking"), false), "不同意");
            Pump(() => vm.Lines[^1].Text.Contains("又1", StringComparison.Ordinal));
            vm.Stop();
            Pump(() => !vm.Answering);
            Pump(() => true);
            // CHAT_VERSIONS V4 A (user 2026-12-27: 「四個都可以改」): nothing done, stopped with words: the new one stays, the old one is a version
            Eq((1, false, kept), (tools.Calls.Count, vm.OldBack, vm.Lines[^1].Versions.Count >= 2 ? vm.Lines[^1].Versions[^2].Text : ""), "nothing done, stopped with words: the old one is a version");
            True(vm.Lines[^1].Stopped && vm.Lines[^1].Text.StartsWith("又0", StringComparison.Ordinal), "the new one stays, stopped: " + vm.Lines[^1].Text);
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T945 (R1 A, S6.68 2nd #14): a long side-by-side conversation drawn in steps: a question jumped to stays at the top while the
    /// ones above it are drawn.</summary>
    private static void T945ChatSidesStayPut()
    {
        var (window, vm, view) = S642Open(NewDir("cr-sides-stay"), () => null);
        try
        {
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar));
            var c = S668Sides(200);
            True(vm.HomeChat.Open(c), "opened");
            Pump(() => S621Has(view, HN.Line(799)), 60);
            True(!S621Has(view, HN.Line(0)), "the older lines come after the newest");
            int q = 4 * 120;          // question 121: its line (each turn is a question and three answers)
            S667Home(view).GoTo(q);
            Pump(() => true);
            var sv = S667Scroll(view);
            var lines = Named<StackPanel>(view, HN.Lines);
            double Gap() => Named<Border>(view, HN.Line(q)).TranslatePoint(default, lines)!.Value.Y - sv.Offset.Y;
            True(Math.Abs(Gap()) < 40, "question 121 at the top: " + Gap());
            Pump(() => S621Has(view, HN.Line(0)), 60);
            Pump(() => true);
            True(Math.Abs(Gap()) < 40, "it stayed there while the ones above were drawn: " + Gap());
        }
        finally { Close(window, vm); }
    }

    /// <summary>T946 (R2 A): Leaf Chat's own switch (允許執行命令和 MCP 伺服器) off ends a program a command left behind, and an MCP server still
    /// connecting with the program it started.</summary>
    private static void T946ChatSwitchOff()
    {
        string chat = NewDir("cr-switch");
        string folder = NewDir("cr-switch-cwd");
        ProcessCommandRunner.EndAll();
        var vm = new HomeChatViewModel(() => null, new ChatHistory(chat), chat);
        try
        {
            var on = vm.AllowCommands(true);
            Pump(() => on.IsCompleted);
            var cli = vm.SetCli("cmd", folder);
            Pump(() => cli.IsCompleted);
            var before = S677Pings();
            Eq(null as string, vm.RunCommand("start \"\" /b ping -n 120 127.0.0.1 >nul"), "ran");
            Pump(() => !vm.CliRunning, 20);
            int[] left = [];
            Pump(() => (left = [.. S677Pings().Except(before)]).Length > 0, 10);
            var off = vm.AllowCommands(false);
            Pump(() => off.IsCompleted);
            True(S672Until(() => left.All(id => !S677Runs(id)), 15), "the switch off ends what a command left");

            var on2 = vm.AllowCommands(true);
            Pump(() => on2.IsCompleted);
            var server = new McpServer("cr946", "cr946", "cmd", ["/d", "/c", "start /b ping -n 120 127.0.0.1 >nul & ping -n 120 127.0.0.1 >nul"], folder, [], []);
            var saved = vm.SaveMcpServer(server, null);
            Pump(() => saved.IsCompleted);
            Eq(null as string, saved.Result, "server saved");
            before = S677Pings();
            var connecting = vm.ConnectMcp("cr946");
            int[] mine = [];
            Pump(() => (mine = [.. S677Pings().Except(before)]).Length == 2, 15);
            var off2 = vm.AllowCommands(false);
            Pump(() => off2.IsCompleted);
            Pump(() => connecting.IsCompleted, 20);
            True(S672Until(() => mine.All(id => !S677Runs(id)), 15), "the switch off ends an MCP server still connecting, with what it started");
        }
        finally { vm.Dispose(); }
    }
}
