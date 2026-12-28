extern alias leafcore;

using System.Text.Json.Nodes;
using Avalonia.Controls;
using DuplexScanPDF.Shell.UI.HomeChat;
using leafcore::Leaf.Contracts;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.54 (spec _handoff/S6_54_EMPTY_ANSWER_SPEC_zh_TW.md, W1-W5 A): an answer asked for once more when the model wrote none after its tools;
/// the projects Leaf Chat may use when no projectId was given; 也 after 用了.</summary>
internal static partial class Program
{
    /// <summary>T581 (W1 A): tools used and no words: one more round without tools, the words after the last result, not one of the rounds; its answer shown;
    /// still nothing: fixed words above the line of what was read, kept, never sent to a model; not after 停止, in the last round, without tools; once.</summary>
    private static void T581AskedAgain()
    {
        string chat = NewDir("s654-again");
        var model = new S643Model { Wait = 1 };
        var (window, vm, view) = S642Open(chat, () => new S642Runtime(() => new ChatStart(model, null)));
        var home = vm.HomeChat;
        home.Tools = new S645Tools();
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            string T(string key) => vm.T(key);
            // round 1: a tool; round 2: only thinking; then what round 3 says
            void Ask(string text, Func<int, int, ChatPart?> part)
            {
                model.Asks.Clear();
                model.Part = part;
                True(home.Send(text), "asked: " + text);
                Pump(() => !home.Answering);
            }
            ChatPart? Then(int call, int i, string? third) => call == 1 ? i == 0 ? S645Call(("project_list", "{}")) : null
                : call == 2 ? i == 0 ? new ChatPart("想好了，我將直接回覆。", true) : null
                : i == 0 && third is not null ? new ChatPart(third, false) : null;

            // asked again, and answered
            Ask("有哪些專案？", (c, i) => Then(c, i, "期末報告。"));
            Eq(3, model.Asks.Count, "one more round");
            var again = model.Asks[2];
            True(again.Again && !again.LastRound && model.Asks[1] is { Again: false, Tools: not null }, "the round that asks again");
            var request = ChatModelClient.Request(again);
            True(request["tools"] is null && ChatModelClient.Request(model.Asks[1])["tools"] is not null, "without tools");
            True(((string?)((JsonArray)request["messages"]!)[^1]!["content"])!.EndsWith(ChatModelClient.AgainPrompt, StringComparison.Ordinal), "after the last result");
            Eq("期末報告。", home.Lines[^1].Text, "its answer");
            Eq(T("chat.read.listed"), home.Lines[^1].Done, "the line as before");

            // still nothing: once, then the fixed words
            Ask("有哪些專案？", (c, i) => Then(c, i, null));
            Eq(3, model.Asks.Count, "asked again once");
            Eq("", home.Lines[^1].Text.Trim(), "no words made up");
            Eq(T("chat.noanswer") + "\n" + T("chat.read.listed"), home.Lines[^1].Done, "said, above the line");
            Pump(() => S621Has(view, HN.Done(home.Lines.Count - 1)));
            True(Named<TextBlock>(view, HN.Done(home.Lines.Count - 1)).Text!.StartsWith(T("chat.noanswer"), StringComparison.Ordinal), "on the screen");
            var history = new ChatHistory(chat);
            Pump(() => history.Load(home.Id)?.Turns[^1].Done?.StartsWith(T("chat.noanswer"), StringComparison.Ordinal) == true);
            Ask("接著", (c, i) => c == 1 && i == 0 ? new ChatPart("好。", false) : null);
            True(!ChatModelClient.Request(model.Asks[0]).ToJsonString(ChatToolResults.Plain).Contains(T("chat.noanswer"), StringComparison.Ordinal), "never sent to the model");

            // words written before the tools are words of an earlier round: the last round's words count
            Ask("查一下", (c, i) => c == 1 ? i == 0 ? new ChatPart("我查一下。", false) : i == 1 ? S645Call(("project_list", "{}")) : null : c == 2 ? null : i == 0 ? new ChatPart("查好了。", false) : null);
            Eq(3, model.Asks.Count, "the last round had no words");
            // a call written as text is no answer
            Ask("查一下", (c, i) => c == 1 ? i == 0 ? S645Call(("project_list", "{}")) : null : c == 2 ? i == 0 ? new ChatPart("<tool_call>{\"name\":\"project_list\"}</tool_call>", false) : null : i == 0 ? new ChatPart("好。", false) : null);
            Eq(3, model.Asks.Count, "a call as text: asked again");
            True(!home.Lines[^1].Text.Contains("tool_call", StringComparison.Ordinal), "the call left out");

            // agy #2: words of an earlier round, then nothing: still said; nothing but spaces is no answer
            Ask("查一下", (c, i) => c == 1 ? i == 0 ? new ChatPart("我查一下。", false) : i == 1 ? S645Call(("project_list", "{}")) : null : null);
            Eq("我查一下。", home.Lines[^1].Text.Trim(), "the earlier words kept");
            True(home.Lines[^1].Done.StartsWith(T("chat.noanswer"), StringComparison.Ordinal), "said after earlier words");
            Ask("查一下", (c, i) => c == 1 ? i == 0 ? new ChatPart(" \n", false) : i == 1 ? S645Call(("project_list", "{}")) : null : null);
            Eq("", home.Lines[^1].Text, "only spaces: no answer");
            // agy #1: a call written as text, shown while it came: gone from the screen before the answer
            model.Wait = 120;
            Ask("查一下", (c, i) => c == 1 ? i == 0 ? S645Call(("project_list", "{}")) : null : c == 2 ? i < 3 ? new ChatPart(i == 0 ? "<tool_call>{\"name\":" : i == 1 ? "\"project_list\"}" : "</tool_call>", false) : null : i == 0 ? new ChatPart("好。", false) : null);
            model.Wait = 1;
            Eq("好。", home.Lines[^1].Text.Trim(), "the call never kept");
            // agy #5: after MaxRounds - 1 rounds of tools: asked again, not the last round
            Ask("一直查再停", (c, i) => c < ChatToolCatalog.MaxRounds ? i == 0 ? S645Call(("studio_context_get", "{}")) : null : c == ChatToolCatalog.MaxRounds ? null : i == 0 ? new ChatPart("好了。", false) : null);
            Eq(ChatToolCatalog.MaxRounds + 1, model.Asks.Count, "one more after the rounds");
            True(model.Asks[^1] is { Again: true, LastRound: false } && model.Asks[^2] is { Again: false, LastRound: false }, "not one of the rounds");
            Eq("好了。", home.Lines[^1].Text, "its answer");
            // agy #5: an error in the round: not asked again
            Ask("查一下", (c, i) => c == 1 ? i == 0 ? S645Call(("project_list", "{}")) : null : throw new IOException("斷線"));
            Eq(2, model.Asks.Count, "an error: not asked again");
            True(home.Lines[^1].Problem is not null && !home.Lines[^1].Done.Contains(T("chat.noanswer"), StringComparison.Ordinal), "an error: said as an error");

            // no tool: as before
            Ask("你好", (c, i) => i == 0 ? new ChatPart("想", true) : null);
            Eq(1, model.Asks.Count, "no tool: not asked again");
            Eq("", home.Lines[^1].Done, "no tool: nothing");

            // the last round: S6.51's words, not asked again
            Ask("一直查", (c, i) => c <= ChatToolCatalog.MaxRounds ? i == 0 ? S645Call(("studio_context_get", "{}")) : null : null);
            Eq(ChatToolCatalog.MaxRounds + 1, model.Asks.Count, "the last round: not again");
            True(home.Lines[^1].Text.Contains(T("chat.tool.stop.rounds"), StringComparison.Ordinal) && !home.Lines[^1].Done.Contains(T("chat.noanswer"), StringComparison.Ordinal), "S6.51's words");

            // 停止 in the round with no words: not asked again
            model.Wait = 300;
            model.Asks.Clear();
            model.Part = (c, i) => c == 1 ? i == 0 ? S645Call(("project_list", "{}")) : null : i < 5 ? new ChatPart("想", true) : null;
            True(home.Send("查一下"), "asked");
            Pump(() => model.Asks.Count == 2);
            home.Stop();
            Pump(() => !home.Answering);
            Eq(2, model.Asks.Count, "停止: not asked again");
            True(!home.Lines[^1].Done.Contains(T("chat.noanswer"), StringComparison.Ordinal), "停止: not said to have no answer");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T582 (W2, W3 A): no projectId and no project open (or view_open without one): the model is told the projects Leaf Chat may use now, with ids,
    /// at most five, cleaned names; none: said so; the screen keeps the bridge's answer; 也 after 用了.</summary>
    private static void T582ProjectsGiven()
    {
        var a = Guid.Parse("01a27885-c7d1-761f-80ac-236637a890a3");
        Eq("沒有填 projectId，Leaf Studio 現在也沒有打開專案。授權給 Leaf Chat 的專案：期末研究（id 01a27885-c7d1-761f-80ac-236637a890a3）。照抄 id 填進 projectId 再試一次。",
            ChatToolResults.NoProject([(a, "期末研究")], true), "one");
        Eq("沒有填 projectId。沒有授權給 Leaf Chat 的專案。照實告訴使用者。", ChatToolResults.NoProject([], false), "none");
        string seven = ChatToolResults.NoProject([.. Enumerable.Range(0, 7).Select(n => (Guid.CreateVersion7(), "專案" + n))], true);
        True(seven.Contains("專案4", StringComparison.Ordinal) && !seven.Contains("專案5", StringComparison.Ordinal) && seven.Contains("等 7 個，用 project_list 看全部", StringComparison.Ordinal), "at most five: " + seven);
        string odd = ChatToolResults.NoProject([(a, "期末\u202E\n研究"), (Guid.CreateVersion7(), "\u200B ")], true);
        True(odd.Contains("期末 研究（id", StringComparison.Ordinal) && odd.Contains("（沒有名稱）（id", StringComparison.Ordinal) && !odd.Contains('\u202E'), "names cleaned: " + odd);
        const string schema = "BRIDGE_SCHEMA";
        True(ChatToolResults.LacksProject("view.open", schema, "input.projectId", []) && !ChatToolResults.LacksProject("view.open", schema, "input.projectId", new JsonObject { ["projectId"] = "期末研究" })
            && !ChatToolResults.LacksProject("note.read", LeafErrors.RegistryNotFound.Code, "project", []) && ChatToolResults.LacksProject("note.read", schema, "projectId: no project is open; use project_list first", []), "when");

        string chat = NewDir("s654-projects");
        var model = new S643Model { Wait = 1 };
        var other = Guid.CreateVersion7();
        var tools = new S645Tools
        {
            CurrentProject = null,
            Mine = [(S645Project, "期末\u202E報告"), (other, "已經關掉的")],
            Answer = (action, input) => action == "view.open" && !input.ContainsKey("projectId") ? S651Fail(schema, "input.projectId") : new JsonObject { ["status"] = "succeeded", ["output"] = new JsonObject() },
        };
        var vm = new HomeChatViewModel(() => new S642Runtime(() => new ChatStart(model, null)), new ChatHistory(chat), chat) { Tools = tools };
        try
        {
            string Hint() => (string?)S651Read(S651Last(model))["error"]?["hint"] ?? "";
            S651Ask(vm, "翻譯進度如何？", c => c == 1 ? new(("translate_status", "{}")) : S651None, model);
            Eq("沒有填 projectId，Leaf Studio 現在也沒有打開專案。授權給 Leaf Chat 的專案：期末 報告（id " + S645Project.ToString("D") + "）。照抄 id 填進 projectId 再試一次。", Hint(), "the projects it may use now");
            S651Ask(vm, "打開 WGAN 實驗紀錄", c => c == 1 ? new(("view_open", "{\"page\":\"projects\",\"item\":{\"kind\":\"note\",\"id\":\"" + S651Note + "\",\"name\":\"WGAN 實驗紀錄\"}}")) : S651None, model);
            True(Hint().StartsWith("沒有填 projectId。授權給 Leaf Chat 的專案：期末 報告（id ", StringComparison.Ordinal), "view_open: " + Hint());
            True(!vm.Lines.Last(l => l.Role == "tool").ToolOutput.Contains("授權給 Leaf Chat 的專案", StringComparison.Ordinal), "not on the screen");
            S651Ask(vm, "打開 WGAN 實驗紀錄", c => c == 1 ? new(("view_open", "{\"page\":\"projects\",\"projectId\":\"期末研究\",\"item\":{\"kind\":\"note\",\"id\":\"" + S651Note + "\",\"name\":\"WGAN 實驗紀錄\"}}")) : S651None, model);
            True(!Hint().Contains("授權給 Leaf Chat 的專案", StringComparison.Ordinal), "a projectId given: as before");
            tools.Closed = true;
            S651Ask(vm, "翻譯進度如何？", c => c == 1 ? new(("translate_status", "{}")) : S651None, model);
            Eq("沒有填 projectId，Leaf Studio 現在也沒有打開專案。沒有授權給 Leaf Chat 的專案。照實告訴使用者。", Hint(), "none now");
        }
        finally { vm.Dispose(); }

        // W3 A: 也 after 用了
        string T(string key) => DuplexScanPDF.Dsp.ShellText.Get(DuplexScanPDF.Dsp.ShellText.Zh, key);
        var page = new ChatLine("tool", "") { Tool = "view.open", ToolState = "done", ToolAnswer = new JsonObject { ["status"] = "succeeded" } };
        var list = new ChatLine("tool", "") { Tool = "project.content.list", ToolState = "done", ToolAnswer = new JsonObject { ["status"] = "succeeded", ["output"] = new JsonObject { ["items"] = new JsonArray() } } };
        var state = new ChatLine("tool", "") { Tool = "studio.context.get", ToolState = "done", ToolAnswer = new JsonObject { ["status"] = "succeeded" } };
        string Of(params ChatLine[] cards)
        {
            var answer = new ChatLine("assistant", "a");
            return ChatToolResults.ReadSaid([new ChatLine("user", "q"), .. cards, answer], answer, T);
        }
        Eq(string.Format(T("chat.read.used"), T("chat.tool.a.view.open")) + T("chat.read.also.listed"), Of(page, list), "也 after 用了");
        Eq(string.Format(T("chat.read.used"), T("chat.tool.a.view.open")) + T("chat.read.also.looked"), Of(page, state), "also Leaf Studio's state");
        Eq(T("chat.read.listed"), Of(list), "only lists: as before");
        True(!T("chat.read.also.listed").Contains('只'), "no 只");
    }
}
