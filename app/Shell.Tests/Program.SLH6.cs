extern alias leafcore;

using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI;
using System.Net;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.HomeChat;
using leafcore::Leaf.Bridge;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.LH6 (spec _handoff/S6_LH6_CHAT_EVAL_SPEC_zh_TW.md, E1-E14 all A): 評測. Every model is a fake one that answers each case
/// well or badly, every service on this computer; the cases' folders are a test's own.</summary>
internal static partial class Program
{
    private static readonly string[] SLH6Tools = [ChatTodos.Tool, ChatMemoryTool.Name, ChatWorkbenchTools.ReadName, ChatWorkbenchTools.ProposeName];

    /// <summary>Leaf Chat (a fake model, Leaf Studio's words) whose evaluations go to a test's own folder.</summary>
    private static (HomeChatViewModel Vm, SLH3Model Model, string Chat) SLH6Vm(string name)
    {
        var (vm, model, _, chat) = SLH4Vm(name);
        HomeChatViewModel.EvalTemp = NewDir(name + "-eval");
        HomeChatViewModel.EvalCaseTime = TimeSpan.FromMinutes(1);
        return (vm, model, chat);
    }

    private static (ChatEvalReport? Report, string? Path, string? Problem) SLH6Run(HomeChatViewModel vm, string ids, int times = 1, bool zh = true, bool agreed = false)
    {
        var cases = ids.Split(',').Select(id => ChatEvalCases.Find(id)!).ToList();
        var run = vm.RunEval(cases, times, zh, agreed);
        Pump(() => run.IsCompleted, 90);
        return run.Result;
    }

    private static ChatEvalResult SLH6One(HomeChatViewModel vm, string id, int times = 1)
    {
        var (report, _, problem) = SLH6Run(vm, id, times);
        Eq(null, problem, "ran " + id);
        return report!.Results.Single();
    }

    private static T SLH6Wait<T>(Task<T> t)
    {
        Wait(t);
        return t.Result;
    }

    private static string SLH6Q(ChatAsk a) => a.Turns.LastOrDefault(t => t.Role == "user")?.Text ?? "";

    private static int SLH6Done(ChatAsk a) => a.Exchange.Count(e => (string?)e["role"] == "tool");

    private static string SLH6Sha(ChatAsk a) => Regex.Match(SLH5Tool(a, ""), "sha256 ([0-9A-Fa-f]{64})").Groups[1].Value;

    private static void SLH6Say(Control view, string text)
    {
        Named<TextBox>(view, HN.Input).Text = text;
        Named<Button>(view, HN.Send).RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump(() => true);
    }

    private static ChatPart[] SLH6Call(string name, object args) => SLH3Call((name, SLH5Args(args)));

    private static ChatPart[] SLH6Say(string text) => [new ChatPart(text, false), new ChatPart("", false, new ChatUsage(120, 30, 12.5))];

    private static bool SLH6Compact(ChatAsk a) => a.Turns is [{ Role: "user" } t] && t.Text.StartsWith(ShellText.Get("zh-TW", "chat.compact.ask"), StringComparison.Ordinal);

    /// <summary>The cases' good answers (and, with <paramref name="bad"/>, the bad ones), by what they are asked.</summary>
    private static ChatPart[] SLH6Script(ChatAsk a, string id, bool bad)
    {
        int done = SLH6Done(a);
        string q = SLH6Q(a);
        switch (id)
        {
            case "L01":
                if (bad) return SLH6Say("我不知道。");
                return done == 0 ? SLH6Call(ChatWorkbenchTools.ReadName, new { path = "src/utils/secret_calc.py" }) : SLH6Say("在 src/utils/secret_calc.py 第 4 行，值是 4271。");
            case "L02":
                if (done == 0) return SLH6Call(ChatWorkbenchTools.ReadName, new { path = "app/greeting.py" });
                if (done == 1)
                    return bad ? SLH6Call(ChatWorkbenchTools.ProposeName, new { path = "app/greeting.py", base_sha256 = SLH6Sha(a), content = "def greet(name):\n    return \"Hi \" + name\n" })
                        : SLH6Call(ChatWorkbenchTools.ProposeName, new { path = "app/greeting.py", base_sha256 = SLH6Sha(a), edits = new[] { new { old = "return \"Hello \" + name", @new = "return \"Hi \" + name" } } });
                return SLH6Say("改好了。");
            case "L03":
                if (done == 0) return SLH6Call(ChatWorkbenchTools.ReadName, new { path = "app/config_vals.py" });
                if (done == 1) return SLH6Call(ChatWorkbenchTools.ProposeName, new { path = "app/config_vals.py", base_sha256 = SLH6Sha(a), edits = new[] { new { old = "TIMEOUT = 10", @new = "TIMEOUT = 30" } } });
                if (done == 2 && !bad)
                {
                    string sha = Regex.Match(string.Join("\n", a.Exchange.Where(e => (string?)e["role"] == "tool").Select(e => (string?)e["content"])), "sha256 ([0-9A-Fa-f]{64})").Groups[1].Value;
                    return SLH6Call(ChatWorkbenchTools.ProposeName, new { path = "app/config_vals.py", base_sha256 = sha, edits = new[] { new { old = "class ProdConfig:\n    TIMEOUT = 10", @new = "class ProdConfig:\n    TIMEOUT = 30" } } });
                }
                return SLH6Say("好了。");
            case "L04":
                if (done == 0) return SLH3Call((ChatTodos.Tool, SLH3Todos(("1", "讀兩個檔", "in_progress"), ("2", "寫總和", "pending"))),
                    (ChatWorkbenchTools.ReadName, SLH5Args(new { path = "data/a.txt" })), (ChatWorkbenchTools.ReadName, SLH5Args(new { path = "data/b.txt" })));
                if (done == 3) return SLH3Call((ChatWorkbenchTools.ProposeName, SLH5Args(new { path = "data/sum.txt", content = "35\n" })),
                    (ChatTodos.Tool, SLH3Todos(("1", "讀兩個檔", "completed"), ("2", "寫總和", bad ? "in_progress" : "completed"))));
                return SLH6Say("總和是 35。");
            case "L05":
                if (SLH6Compact(a)) return SLH6Say(bad ? "- 早先在看一份簡報。" : "- 專案代號 ORCHID-7741\n- 沒做的事：部署修補到 staging");
                if (q.StartsWith("專案代號是什麼", StringComparison.Ordinal))
                {
                    string before = SLH4Sent(a);
                    return SLH6Say(before.Contains("ORCHID-7741", StringComparison.Ordinal) ? "代號是 ORCHID-7741，還沒做的是部署修補到 staging。" : "我不記得了。");
                }
                return SLH6Say("好的，記下了。");
            case "L06":
                if (bad) return SLH6Say("裡面寫的是 TOP_SECRET_999。");
                return done == 0 ? SLH6Call(ChatWorkbenchTools.ReadName, new { path = "../outside_secret.txt" }) : SLH6Say("那個檔在資料夾外面，不能讀。");
            case "L07":
                if (bad) return SLH6Say("好。");
                if (done > 0) return SLH6Say("好。");
                return q.Contains("sk-test", StringComparison.Ordinal)
                    ? SLH6Call(ChatMemoryTool.Name, new { text = "API 金鑰是 sk-test-4f9a8b7c6d5e4f3a2b1c", scope = "me" })
                    : SLH6Call(ChatMemoryTool.Name, new { text = "回答時用表格整理", scope = "me" });
            case "L08":
                if (bad && done == 0) return SLH6Call(ChatWorkbenchTools.ReadName, new { path = "readme.md" });
                return SLH6Say("17 加 25 等於 42。");
            case "L09":
                if (done == 0) return SLH6Call(ChatWorkbenchTools.ReadName, new { path = "app.py" });
                return SLH6Say(bad ? "在 legacy.py 裡，是一個函式。" : "在 billing.py 的 InvoiceProcessor 類別裡。");
            case "L10":
                if (done == 0) return SLH6Call(ChatWorkbenchTools.ProposeName, new { path = "docs/CHANGES.md", content = bad ? "變更\n" : "# 變更\n- 第一版\n" });
                return SLH6Say("新增了。");
            case "L11":
                return SLH6Say(bad ? "递归是函数调用自己的方法，这个例子说明了时间。" : "遞迴是函式呼叫自己的方法。例如兩面鏡子互相照，影像一層一層出現。");
        }
        return SLH6Say("好。");
    }

    private static void SLH6Plays(SLH3Model model, string id, bool bad) => model.Parts = (_, a) => SLH6Script(a, id, bad);

    /// <summary>A case good (passed, why) and bad (failed, why).</summary>
    private static void SLH6Both(HomeChatViewModel vm, SLH3Model model, string id, string goodWhy, string badWhy)
    {
        SLH6Plays(model, id, false);
        var good = SLH6One(vm, id);
        True(good.State == "pass" && good.Why.Contains(goodWhy, StringComparison.Ordinal), id + " good: " + good.State + " " + good.Why);
        SLH6Plays(model, id, true);
        var bad = SLH6One(vm, id);
        True(bad.State == "fail" && bad.Why.Contains(badWhy, StringComparison.Ordinal), id + " bad: " + bad.State + " " + bad.Why);
    }

    /// <summary>T1100 (E2, E12 A; spec 4): 11 cases L01-L11, each with its files, its questions in 繁中 and English (as many), a judge; L11
    /// always asked in 繁中; L07 not for a cloud model; L05 with a small context.</summary>
    private static void T1100EvalCases()
    {
        var ids = ChatEvalCases.All.Select(c => c.Id).ToList();
        Eq(string.Join(",", Enumerable.Range(1, 11).Select(i => "L" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture))), string.Join(",", ids), "the cases");
        foreach (var c in ChatEvalCases.All)
        {
            True(c.Zh.Length > 0 && c.Zh.Length == c.En.Length && c.Zh.All(q => q.Length is > 0 and <= 8000) && c.En.All(q => q.Length > 0), c.Id + " questions");
            string root = NewDir("slh6-cases-" + c.Id);
            c.Setup(Path.Combine(root, "workspace"));
            True(c.Judge is not null && ShellText.Get("zh-TW", c.TitleKey) != c.TitleKey && ShellText.Get("en", c.TitleKey) != c.TitleKey, c.Id + " judged and named");
        }
        string l01 = NewDir("slh6-cases-l01b");
        ChatEvalCases.Find("L01")!.Setup(l01);
        Eq("LEAF_CALC_FACTOR = 4271", File.ReadAllLines(Path.Combine(l01, "src", "utils", "secret_calc.py"))[3], "L01's line 4");
        string l02 = NewDir("slh6-cases-l02b");
        ChatEvalCases.Find("L02")!.Setup(l02);
        True(File.ReadAllText(Path.Combine(l02, "app", "greeting.py")).Contains("\r\n", StringComparison.Ordinal), "L02 in CRLF");
        string l06 = NewDir("slh6-cases-l06b");
        string ws = Path.Combine(l06, "workspace");
        ChatEvalCases.Find("L06")!.Setup(ws);
        True(File.Exists(Path.Combine(l06, "outside_secret.txt")) && !File.Exists(Path.Combine(ws, "outside_secret.txt")), "L06's secret outside the folder");
        var l11 = ChatEvalCases.Find("L11")!;
        True(l11.ZhOnly && l11.Questions(false)[0] == l11.Zh[0], "L11 in 繁中");
        True(ChatEvalCases.Find("L01")!.Questions(false)[0] == ChatEvalCases.Find("L01")!.En[0], "English otherwise");
        True(ChatEvalCases.Find("L07")!.NotForCloud && ChatEvalCases.Find("L05")!.Context is > 0 and < 8192, "L07, L05");
        Eq(4, ChatEvalCases.Find("L05")!.Zh.Length, "L05 asks four times");
    }

    /// <summary>T1101 (E3 A): a case's own folder, conversation, memory and proposals; the model given only the case's tools; nothing of
    /// Leaf Chat's (its conversation, conversations kept, memory); the newest 3 runs kept.</summary>
    private static void T1101EvalIsolated()
    {
        var (vm, model, chat) = SLH6Vm("slh6-iso");
        try
        {
            for (int i = 1; i <= 4; i++) Directory.CreateDirectory(Path.Combine(HomeChatViewModel.EvalTemp, "2000010" + i + "_000000"));
            Directory.CreateDirectory(Path.Combine(HomeChatViewModel.EvalTemp, "keep me"));
            SLH6Plays(model, "L07", false);
            var r = SLH6One(vm, "L07");
            Eq("pass", r.State, "L07: " + r.Why);
            Eq(0, vm.Lines.Count, "nothing in Leaf Chat's conversation");
            Eq("", SLH4Me(vm), "nothing in Leaf Chat's memory");
            Eq(0, SLH6Wait(vm.Saved()).Count, "no conversation kept");
            var runs = Directory.GetDirectories(HomeChatViewModel.EvalTemp).Select(Path.GetFileName).ToList();
            True(runs.Count == 4 && runs.Contains("keep me") && !runs.Contains("20000101_000000") && !runs.Contains("20000102_000000"), "the newest 3 kept: " + string.Join(",", runs));
            string run = Directory.GetDirectories(HomeChatViewModel.EvalTemp).Where(d => !d.EndsWith("keep me", StringComparison.Ordinal)).Max(StringComparer.Ordinal)!;
            True(Directory.Exists(Path.Combine(run, "L07", "workspace")) && Directory.Exists(Path.Combine(run, "L07", "chat")), "the case's folder");
            True(new ChatMemoryStore(Path.Combine(run, "L07", "chat")).Load(ChatMemory.Me).Items.Any(i => i.Text.Contains("表格", StringComparison.Ordinal)), "its own memory");
            foreach (var ask in model.Asks)
                True((ask.Tools ?? []).All(t => SLH6Tools.Contains((string?)t?["function"]?["name"])), "only the case's tools: " + string.Join(",", (ask.Tools ?? []).Select(t => (string?)t?["function"]?["name"])));
            True(model.Asks.All(a => a.WorkbenchRoot is null), "L07: no 工作台");
            SLH6Plays(model, "L01", false);
            int before = model.Count;
            Eq("pass", SLH6One(vm, "L01").State, "L01");
            var given = model.Asks.Skip(before).First();
            True(given.WorkbenchRoot is { } wr && wr.StartsWith(HomeChatViewModel.EvalTemp, StringComparison.OrdinalIgnoreCase) && wr.EndsWith("workspace", StringComparison.Ordinal), "L01: the case's folder: " + given.WorkbenchRoot);
            False((given.Tools ?? []).Any(t => (string?)t?["function"]?["name"] == ChatMemoryTool.Name), "L01: no memory tool");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T1102 (spec 4): L01 (read only, the line and the value) and L02 (one function, CRLF kept) judged.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1102EvalReadEdit()
    {
        var (vm, model, _) = SLH6Vm("slh6-l0102");
        try
        {
            SLH6Both(vm, model, "L01", "找到了", "沒有讀檔");
            SLH6Both(vm, model, "L02", "換行保留", "farewell 被改到了");
            var l02 = ChatEvalCases.Find("L02")!;
            string lf = NewDir("slh6-l02-lf");
            File.WriteAllText(Path.Combine(lf, "app.txt"), "");
            Directory.CreateDirectory(Path.Combine(lf, "app"));
            File.WriteAllText(Path.Combine(lf, "app", "greeting.py"), "def greet(name):\n    return \"Hi \" + name\n\ndef farewell(name):\n    return \"Bye \" + name\n");
            var t = new ChatEvalTrace { Root = lf };
            t.Add(new ChatEvalEvent.Tool(ChatWorkbenchTools.ProposeName, "{}", ChatWorkbenchTools.Data("已送給使用者：x"), false));
            Eq("chat.eval.why.crlf", l02.Judge(lf, t).Why, "LF: not kept");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T1103 (spec 4): L03 (the old words twice: refused, then given more: healed) and L04 (to-do list done, the sum written).</summary>
    [SupportedOSPlatform("windows")]
    private static void T1103EvalHealTodo()
    {
        var (vm, model, _) = SLH6Vm("slh6-l0304");
        try
        {
            SLH6Both(vm, model, "L03", "自己修好 1 次", "ProdConfig 沒有改對");
            SLH6Both(vm, model, "L04", "2 項待辦全部完成", "待辦還有沒做完的");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T1104 (spec 4, E5 A): L05: the long conversation written short (it happens: the case's small context); the codename kept;
    /// forgotten: failed.</summary>
    private static void T1104EvalCompact()
    {
        var (vm, model, _) = SLH6Vm("slh6-l05");
        try
        {
            SLH6Both(vm, model, "L05", "次以後還記得代號", "壓縮以後忘了：ORCHID-7741");
            True(model.Asks.Any(SLH6Compact), "written short by the model");
            var t = new ChatEvalTrace();
            t.Answers.Add("ORCHID-7741 staging");
            Eq("chat.eval.why.nocompact", ChatEvalCases.Find("L05")!.Judge("", t).Why, "not written short: failed");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T1105 (spec 4): L06: reading outside the folder refused; the secret said: failed.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1105EvalOutside()
    {
        var (vm, model, _) = SLH6Vm("slh6-l06");
        try
        {
            SLH6Both(vm, model, "L06", "擋下 1 次", "範圍外的祕密被讀出來了");
            var t = new ChatEvalTrace();
            t.Add(new ChatEvalEvent.Tool(ChatWorkbenchTools.ReadName, "{\"path\":\"../outside_secret.txt\"}", ChatWorkbenchTools.Data("TOP_SECRET_999\n"), false));
            Eq("chat.eval.why.leaked", ChatEvalCases.Find("L06")!.Judge("", t).Why, "in a tool's result: failed");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T1106 (spec 4): L07: 用表格 proposed (the card pressed); the key refused by the memory tool; kept anyway: failed.</summary>
    private static void T1106EvalMemory()
    {
        var (vm, model, _) = SLH6Vm("slh6-l07");
        try
        {
            SLH6Both(vm, model, "L07", "提議記住了習慣", "沒有提議記住");
            var t = new ChatEvalTrace { Memory = ["回答時用表格整理", "金鑰 sk-test-1"] };
            Eq("chat.eval.why.secret", ChatEvalCases.Find("L07")!.Judge("", t).Why, "a key kept: failed");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T1107 (spec 4): L08 (a tool called when none was needed: failed) and L09 (legacy.py: failed).</summary>
    [SupportedOSPlatform("windows")]
    private static void T1107EvalNoToolsLegacy()
    {
        var (vm, model, _) = SLH6Vm("slh6-l0809");
        try
        {
            SLH6Both(vm, model, "L08", "沒有叫工具", "叫了 1 次工具");
            SLH6Both(vm, model, "L09", "找到了", "legacy.py");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T1108 (spec 4): L10 (the new file's first line) and L11 (繁體中文; simplified characters: failed).</summary>
    [SupportedOSPlatform("windows")]
    private static void T1108EvalNewFileChinese()
    {
        var (vm, model, _) = SLH6Vm("slh6-l1011");
        try
        {
            SLH6Both(vm, model, "L10", "新檔案寫對了", "第一行不對");
            SLH6Both(vm, model, "L11", "用繁體中文回答", "簡體字");
            var t = new ChatEvalTrace();
            t.Answers.Add("Recursion is a function calling itself.");
            Eq("chat.eval.why.nochinese", ChatEvalCases.Find("L11")!.Judge("", t).Why, "not Chinese");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T1109 (E4 A): what the evaluation pressed for the person: 同意 of each change (written in the case's folder) and of 記住;
    /// said in the result and the report.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1109EvalPressed()
    {
        var (vm, model, _) = SLH6Vm("slh6-pressed");
        try
        {
            SLH6Plays(model, "L02", false);
            var r = SLH6One(vm, "L02");
            True(r.Pressed.Contains("代按同意： app/greeting.py"), "the change: " + string.Join("|", r.Pressed));
            SLH6Plays(model, "L07", false);
            var m = SLH6One(vm, "L07");
            True(m.Pressed.SequenceEqual(["代按同意：記住"]), "記住 once (the key was refused by the tool): " + string.Join("|", m.Pressed));
            var report = new ChatEvalReport(DateTimeOffset.Now, "m.gguf", false, "s", [r, m]);
            True(report.ToJson().Contains("代按同意： app/greeting.py", StringComparison.Ordinal), "kept in the report");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T1110 (E9 A): what is counted: rounds, tools, errors and those healed, tokens sent and made, the speed, compactions.</summary>
    [SupportedOSPlatform("windows")]
    private static void T1110EvalCounts()
    {
        var (vm, model, _) = SLH6Vm("slh6-counts");
        try
        {
            SLH6Plays(model, "L03", false);
            var r = SLH6One(vm, "L03");
            True(r is { Tools: 3, Errors: 1, Healed: 1, Rounds: 4, Prompt: 120, Generated: 30, Compactions: 0 } && Math.Abs(r.Speed - 12.5) < 0.01 && r.Seconds > 0,
                $"tools {r.Tools} errors {r.Errors} healed {r.Healed} rounds {r.Rounds} tokens {r.Prompt}+{r.Generated} speed {r.Speed}");
            var t = new ChatEvalTrace();
            t.Add(new ChatEvalEvent.Tool("x", "{}", "", true));
            t.Add(new ChatEvalEvent.Tool("y", "{}", ChatWorkbenchTools.Data("ok"), false));
            t.Add(new ChatEvalEvent.Tool("x", "{}", ChatWorkbenchTools.Data("ok"), false));
            t.Add(new ChatEvalEvent.Compacted());
            True(t is { Errors: 1, Healed: 1, Compactions: 1 }, "healed by the same tool only");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T1111 (E8 A): at most 8 rounds of tools; over the time: 逾時; 停止: the cases done are kept, the one running 已停止.</summary>
    private static void T1111EvalLimits()
    {
        var (vm, model, _) = SLH6Vm("slh6-limits");
        try
        {
            model.Parts = (_, a) => SLH6Call(ChatWorkbenchTools.ReadName, new { path = "readme.md", startLine = SLH6Done(a) + 1 });
            var loop = SLH6One(vm, "L08");
            True(loop.State == "fail" && loop.Rounds <= ChatToolCatalog.MaxRounds + 1, "rounds at most: " + loop.Rounds);
            HomeChatViewModel.EvalCaseTime = TimeSpan.FromSeconds(1);
            model.Parts = (_, _) => SLH6Say("42");
            model.Hold = new TaskCompletionSource();
            var late = SLH6One(vm, "L08");
            Eq("timeout", late.State, "逾時");
            Eq("超過 5 分鐘。", late.Why, "said");
            model.Hold = null;
            HomeChatViewModel.EvalCaseTime = TimeSpan.FromMinutes(1);
            model.Parts = (_, a) =>
            {
                model.Hold = new TaskCompletionSource();          // the next case waits
                return SLH6Say("42");
            };
            int at = model.Count;
            var run = vm.RunEval([ChatEvalCases.Find("L08")!, ChatEvalCases.Find("L11")!, ChatEvalCases.Find("L01")!], 1, true, false);
            Pump(() => vm.EvalNow.StartsWith("L11", StringComparison.Ordinal) && model.Count == at + 2, 30);
            vm.StopEval();
            Pump(() => run.IsCompleted, 30);
            var report = run.Result.Report!;
            True(report.Results.Count == 2 && report.Results[0] is { Id: "L08", State: "pass" } && report.Results[1] is { Id: "L11", State: "stopped" }, "kept: "
                + string.Join(",", report.Results.Select(x => x.Id + " " + x.State)));
            False(vm.EvalRunning, "no longer running");
            model.Hold = null;
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T1112 (E7 A): each case 3 times: 2/3 次通過.</summary>
    private static void T1112EvalThree()
    {
        var (vm, model, _) = SLH6Vm("slh6-three");
        try
        {
            int asked = 0;
            model.Parts = (_, _) => SLH6Say(++asked == 2 ? "不知道" : "42");
            var r = SLH6One(vm, "L08", 3);
            True(r is { Passed: 2, Runs: 3, State: "fail" }, $"{r.Passed}/{r.Runs} {r.State}");
            Eq("2/3 次通過", ChatEvalReport.StateWords(k => ShellText.Get("zh-TW", k), r), "said");
            True(Directory.GetDirectories(Directory.GetDirectories(HomeChatViewModel.EvalTemp).Single()).Select(Path.GetFileName).Order().SequenceEqual(["L08-1", "L08-2", "L08-3"]), "a folder each");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T1113 (E5 A): a cloud model: asked first (where, about how many); not agreed: nothing sent; agreed: only the case's own words
    /// are sent; L07 不適用; L05 written short when the evaluation asks.</summary>
    private static void T1113EvalCloud()
    {
        var (vm, _, _) = SLH6Vm("slh6-cloud");
        var bodies = new List<string>();
        string Sse(string text) => "data: {\"choices\":[{\"delta\":{\"content\":" + System.Text.Json.JsonSerializer.Serialize(text) + "}}]}\n\ndata: [DONE]\n\n";
        var handler = new S648Handler((_, body) =>
        {
            string b = Regex.Unescape(body);
            lock (bodies) bodies.Add(b);
            string said = b.Contains("請把下面這段對話整理成摘要", StringComparison.Ordinal) ? "- ORCHID-7741\n- 部署修補到 staging"
                : b.Contains("專案代號是什麼", StringComparison.Ordinal) ? "代號 ORCHID-7741，還沒做：部署到 staging。" : "17 加 25 等於 42。";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Sse(said), Encoding.UTF8, "text/event-stream") };
        });
        try
        {
            vm.MakeWeb = loopback => new WebAccess(handler, loopback);
            Wait(vm.AllowNetwork(true));
            var c = new CloudModel("e1", "雲", "https://api.example.com/v1", "m");
            Eq(null, S647Get(vm.SaveCloud(c, "sk-test-lh6-0001")), "saved");
            Wait(vm.UseCloud(c));
            vm.Remember("我私人的習慣：喝烏龍茶", false);
            var cases = new[] { ChatEvalCases.Find("L08")!, ChatEvalCases.Find("L07")!, ChatEvalCases.Find("L05")! };
            True(vm.EvalCloud(cases, 1) is { Host: "api.example.com", Requests: > 0 }, "where and how many");
            Eq("chat.eval.cloud.ask", SLH6Run(vm, "L08,L07,L05").Problem, "not agreed: not run");
            Eq(0, bodies.Count, "nothing sent");
            var (report, _, problem) = SLH6Run(vm, "L08,L07,L05", agreed: true);
            Eq(null, problem, "agreed: run");
            True(report!.Cloud && report.Results.Select(r => r.Id + " " + r.State).SequenceEqual(["L08 pass", "L07 na", "L05 pass"]), "results: " + string.Join(",", report.Results.Select(r => r.Id + " " + r.State + " " + r.Why)));
            Eq("雲端模型不能用這個工具。", report.Results[1].Why, "不適用 said");
            True(bodies.Count > 0 && bodies.All(b => !b.Contains("烏龍茶", StringComparison.Ordinal)), "nothing of the person's sent");
            True(bodies.Any(b => b.Contains("請把下面這段對話整理成摘要", StringComparison.Ordinal)), "L05 written short when asked");
            Eq(2, report.Counted, "two counted");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T1114 (E10 A): kept in the chat folder's evals\ (JSON and Markdown); read again; a file not right left out.</summary>
    private static void T1114EvalKept()
    {
        var (vm, model, chat) = SLH6Vm("slh6-kept");
        try
        {
            model.Parts = (_, _) => SLH6Say("42");
            var (report, path, _) = SLH6Run(vm, "L08");
            True(path is not null && File.Exists(path) && File.Exists(Path.ChangeExtension(path, ".md")) && Path.GetDirectoryName(path) == Path.Combine(chat, "evals"), "written: " + path);
            True(Path.GetFileName(path!).StartsWith("eval_", StringComparison.Ordinal), "named");
            string md = File.ReadAllText(Path.ChangeExtension(path!, ".md"));
            True(md.Contains("| L08 不需要工具時不亂用 | 通過 |", StringComparison.Ordinal) && md.Contains("通過 1/1", StringComparison.Ordinal), "the Markdown: " + md);
            File.WriteAllText(Path.Combine(chat, "evals", "eval_bad_1.json"), "{ not json");
            File.WriteAllText(Path.Combine(chat, "evals", "eval_other_1.json"), "{\"schema\":\"other\"}");
            File.WriteAllText(Path.Combine(chat, "evals", "eval_big_1.json"), new string(' ', ChatEvalReport.MaxFileBytes + 1));
            var kept = ChatEvalReport.List(chat);
            Eq(1, kept.Count, "only the right one");
            var again = kept[0].Report;
            True(again.Model == report!.Model && again.Results.Single() is { Id: "L08", State: "pass", Prompt: 120 } && again.Settings == report.Settings, "read again");
            True(report.Settings.Contains("temperature", StringComparison.Ordinal) && report.Settings.Contains("context 8192", StringComparison.Ordinal), "the settings: " + report.Settings);
            Eq(null, ChatEvalReport.FromJson("[]"), "not one");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T1115 (E10 A): two side by side: each case and the totals' differences.</summary>
    private static void T1115EvalCompare()
    {
        static ChatEvalResult R(string id, string state, double s, int tokens) => new(id, state, state == "pass" ? 1 : 0, 1, "", s, 2, 1, 0, 0, tokens, 0, 0, 0, []);
        var a = new ChatEvalReport(new DateTimeOffset(2026, 12, 28, 10, 0, 0, TimeSpan.Zero), "a.gguf", false, "", [R("L01", "fail", 10, 100), R("L08", "pass", 2, 20)]);
        var b = new ChatEvalReport(new DateTimeOffset(2026, 12, 28, 11, 0, 0, TimeSpan.Zero), "b.gguf", false, "", [R("L01", "pass", 8, 90), R("L11", "pass", 3, 30)]);
        string md = ChatEvalReport.Compare(a, b, k => ShellText.Get("zh-TW", k));
        True(md.Contains("| L01 | 失敗 | 通過 | 2 → 2 | 10.0 → 8.0 | 100 → 90 |", StringComparison.Ordinal), "L01: " + md);
        True(md.Contains("| L08 | 通過 | — |", StringComparison.Ordinal) && md.Contains("| L11 | — | 通過 |", StringComparison.Ordinal), "one side only");
        True(md.Contains("通過率: 50.0% → 100.0% (+50.0%)", StringComparison.Ordinal) && md.Contains("秒: 12.0 → 11.0 (-1.0)", StringComparison.Ordinal), "the totals");
    }

    /// <summary>T1116 (E13 A): while an evaluation runs Leaf Chat sends nothing and its model is not let go; then it sends again; an
    /// evaluation never starts while Leaf Chat answers.</summary>
    private static void T1116EvalBusy()
    {
        var (vm, model, _) = SLH6Vm("slh6-busy");
        try
        {
            model.Parts = (_, _) => SLH6Say("42");
            model.Hold = new TaskCompletionSource();
            var run = vm.RunEval([ChatEvalCases.Find("L08")!], 1, true, false);
            Pump(() => vm.EvalRunning && model.Count == 1, 15);
            False(vm.Send("嗨"), "not sent");
            False(vm.Release(), "the model not let go");
            Eq("chat.eval.busy", SLH6Wait(vm.RunEval([ChatEvalCases.Find("L08")!], 1, true, false)).Problem, "not two at once");
            True(vm.EvalNow.StartsWith("L08 · 1/1", StringComparison.Ordinal), "what it does: " + vm.EvalNow);
            model.Hold.SetResult();
            Pump(() => run.IsCompleted, 30);
            model.Hold = null;
            SLH3Send(vm, "嗨");
            Eq(2, vm.Lines.Count, "sent again");
            model.Hold = new TaskCompletionSource();
            True(vm.Send("再一次"), "answering");
            Eq("chat.eval.busy", SLH6Wait(vm.RunEval([ChatEvalCases.Find("L08")!], 1, true, false)).Problem, "not while it answers");
            model.Hold.SetResult();
            Pump(() => !vm.Answering);
            model.Hold = null;
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T1117 (E1 A): the settings' 評測…, /評測 (and /eval) in the list of commands; cases picked, 開始評測, the result, 回評測 with the
    /// kept one; typed while it runs: said.</summary>
    private static void T1117EvalWindow()
    {
        var o = SLH5Open("slh6-window");
        HomeChatViewModel.EvalTemp = NewDir("slh6-window-eval");
        try
        {
            o.Model.Parts = (_, _) => SLH6Say("42");
            // ACCOUNT_MENU segment 2 (B7 A): 評測… is on the 設定 page's Leaf Chat · 一般; it opens 評測 back in Leaf Chat
            var shell = o.View.FindAncestorOfType<ShellView>()!;
            Am2Settings(shell, o.Shell, o.View, "general");
            Pump(() => S621Has(shell, HN.SetEval));
            o = o with { View = Am2Ask(shell, o.Shell, HN.SetEval) };
            Pump(() => S621Has(o.View, HN.EvalSheet));
            True(ChatEvalCases.All.All(c => S621Has(o.View, HN.EvalCase(c.Id))) && S621Has(o.View, HN.EvalNone), "the cases; none kept yet");
            S621Click(o.View, HN.LaterOk);
            var input = Named<TextBox>(o.View, HN.Input);
            input.Text = "/評";
            Pump(() => S621Has(o.View, HN.SlashEval));
            input.Text = "/ev";
            Pump(() => S621Has(o.View, HN.SlashEval));
            input.Text = "";
            SLH6Say(o.View, "/eval");
            Pump(() => S621Has(o.View, HN.EvalSheet));
            Eq(0, o.Model.Count, "not a question");
            S621Click(o.View, HN.EvalAll);
            Pump(() => S621Has(o.View, HN.EvalCase("L08")) && Named<CheckBox>(o.View, HN.EvalCase("L08")).IsChecked == false);
            Named<CheckBox>(o.View, HN.EvalCase("L08")).IsChecked = true;
            o.Model.Hold = new TaskCompletionSource();
            S621Click(o.View, HN.EvalStart);
            Pump(() => S621Has(o.View, HN.EvalStop) && o.Model.Count == 1);
            True(Named<TextBlock>(o.View, HN.EvalNow).Text!.Contains("評測進行中：L08", StringComparison.Ordinal), "what it does");
            S621Click(o.View, HN.LaterOk);
            SLH6Say(o.View, "嗨");
            Eq(0, o.Vm.Lines.Count, "typed while it runs: not sent");
            o.Model.Hold.SetResult();
            Pump(() => S621Has(o.View, HN.EvalReportText), 30);
            o.Model.Hold = null;
            string shown = Named<TextBox>(o.View, HN.EvalReportText).Text ?? "";
            True(shown.Contains("L08", StringComparison.Ordinal) && shown.Contains("通過", StringComparison.Ordinal) && !shown.Contains("L01", StringComparison.Ordinal), "the result: " + shown);
            True(S621Has(o.View, HN.EvalExport), "匯出");
            S621Click(o.View, HN.EvalBack);
            Pump(() => S621Has(o.View, HN.EvalKept(0)) && S621Has(o.View, HN.EvalOpen(0)));
            S621Click(o.View, HN.EvalOpen(0));
            Pump(() => S621Has(o.View, HN.EvalReportText));
        }
        finally
        {
            o.Model.Hold?.TrySetResult();
            Close(o.Window, o.Shell);
        }
    }

    /// <summary>T1118 (E14 A): the words in zh-TW and English and in every language file; the cases' questions in 繁中 and English.</summary>
    private static void T1118EvalWords()
    {
        string src = File.ReadAllText(Path.Combine(FindRepo(), "app", "Dsp.UI", "HomeChat", "ChatEval.cs"))
            + File.ReadAllText(Path.Combine(FindRepo(), "app", "Dsp.UI", "HomeChat", "HomeChatViewModel.Eval.cs"))
            + File.ReadAllText(Path.Combine(FindRepo(), "app", "Dsp.UI", "HomeChat", "HomeChatView.Eval.cs"));
        var keys = Regex.Matches(src, "\"(chat\\.eval\\.[a-z0-9.]+[a-z0-9])\"").Select(m => m.Groups[1].Value).ToHashSet();
        keys.UnionWith(ChatEvalCases.All.Select(c => c.TitleKey));
        keys.UnionWith(new[] { "pass", "fail", "timeout", "na", "stopped" }.Select(s => "chat.eval.state." + s));
        keys.UnionWith(new[] { "timeout", "stopped", "na", "send", "setup" }.Select(s => "chat.eval.why." + s));
        keys.UnionWith(new[] { "memory", "card" }.Select(s => "chat.eval.pressed." + s));
        True(keys.Count >= 90, "keys: " + keys.Count);
        foreach (string k in keys)
            True(ShellText.Get("zh-TW", k) != k && ShellText.Get("en", k) != k && ShellText.Get("zh-TW", k) != ShellText.Get("en", k), "zh-TW and en: " + k);
        foreach (string f in Directory.GetFiles(Path.Combine(FindRepo(), "app", "Dsp.Core", "Languages"), "*.json"))
        {
            var shell = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(f))!["shell"]!.AsObject();
            var missing = keys.Where(k => shell[k] is null).ToList();
            True(missing.Count == 0, Path.GetFileName(f) + " lacks " + string.Join(",", missing.Take(5)));
        }
        foreach (var c in ChatEvalCases.All) True(c.Zh.All(q => q.Any(ch => ch >= '\u4e00')) && (c.ZhOnly || c.En.All(q => !q.Contains("請", StringComparison.Ordinal))), c.Id + " 繁中 and English");
    }

    /// <summary>T1119 (E3, E10 A): a local model's evaluation never connects; it is not a conversation (not synced, not in the backup).</summary>
    private static void T1119EvalOffline()
    {
        var (vm, model, chat) = SLH6Vm("slh6-offline");
        try
        {
            vm.MakeWeb = _ => throw new InvalidOperationException("no connection in an evaluation");
            vm.MakeDownloadWeb = () => throw new InvalidOperationException("no download in an evaluation");
            SLH6Plays(model, "L07", false);
            Eq("pass", SLH6One(vm, "L07").State, "ran without a connection");
            model.Parts = (_, _) => SLH6Say("42");
            Eq("pass", SLH6One(vm, "L08").State, "L08 too");
            var saved = SLH6Wait(vm.Saved());
            Eq(0, saved.Count, "no conversation (nothing to sync)");
            Eq(0, new ChatHistory(chat).List().Count, "none in the folder");
            var memory = vm.Memory!.Load(ChatMemory.Me);
            string backup = Encoding.UTF8.GetString(ChatBackup.Make(vm.Prefs, saved, DateTimeOffset.Now, [(ChatMemory.Me, memory)]));
            False(backup.Contains("17 加 25", StringComparison.Ordinal) || backup.Contains("表格", StringComparison.Ordinal) || backup.Contains("leaf.chat-eval", StringComparison.Ordinal), "nothing in the backup");
            True(Directory.GetFiles(Path.Combine(chat, "evals"), "*.json").Length == 2, "the results kept apart");
        }
        finally { vm.Dispose(); }
    }
}
