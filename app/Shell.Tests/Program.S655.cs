extern alias leafcore;

using System.Text.Json.Nodes;
using Avalonia.Controls;
using DuplexScanPDF.Shell.UI.HomeChat;
using leafcore::Leaf.Contracts;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.55 (spec _handoff/S6_55_FALSE_DONE_SPEC_zh_TW.md, V1-V6 A): an answer that says done when nothing was; a look-up not done a third time;
/// ④'s progress in the line; calls written as text gone after 停止.</summary>
internal static partial class Program
{
    /// <summary>T583 (V1 A): the fixed words, not after 沒有／無法／未／不能／不; only when tools that change things were offered and none did; kept, on the
    /// screen, never sent to a model.</summary>
    private static void T583SaidButNotDone()
    {
        foreach (string w in ChatToolResults.DoneWords) True(ChatToolResults.SaysDone("好的，" + w + "了。"), w);
        foreach (string s in new[] { "沒有已存的檔案。", "無法已建立。", "我未已完成。", "這不能已撤銷。", "已經查好了清單。", "", "目前還沒有任何已存的成果。", "筆記裡寫著「已完成」。", "程式碼 `已完成` 是字串。" })
            True(!ChatToolResults.SaysDone(s), "not: " + s);
        // agy #3: a negation in another clause does not count
        foreach (string s in new[] { "找不到，已建立新筆記。", "原檔不改，已存成新成果。", "沒有問題。已撤銷。" }) True(ChatToolResults.SaysDone(s), "said: " + s);
        // agy #1: 整理檔案 where nothing could be done is not done
        var organize = new ChatLine("tool", "") { Tool = "file.organize", Risk = "R3", ToolState = "done", ToolAnswer = new JsonObject { ["status"] = "succeeded", ["output"] = new JsonObject { ["done"] = 0 } } };
        var organized = new ChatLine("tool", "") { Tool = "file.organize", Risk = "R3", ToolState = "done", ToolAnswer = new JsonObject { ["status"] = "succeeded", ["output"] = new JsonObject { ["done"] = 2 } } };
        var a1 = new ChatLine("assistant", "a");
        True(!ChatToolResults.AnyDone([new ChatLine("user", "q"), organize, a1], a1) && ChatToolResults.AnyDone([new ChatLine("user", "q"), organized, a1], a1), "organized nothing");

        string chat = NewDir("s655-claimed");
        var model = new S643Model { Wait = 1 };
        var (window, vm, view) = S642Open(chat, () => new S642Runtime(() => new ChatStart(model, null)));
        var home = vm.HomeChat;
        home.Tools = new S645Tools { Answer = (action, _) => action == "artifact.save" ? S651Saved(Guid.CreateVersion7().ToString("D")) : new JsonObject { ["status"] = "succeeded", ["output"] = new JsonObject() } };
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            string T(string key) => vm.T(key);
            const string save = "{\"projectId\":\"" + "{P}" + "\",\"fileName\":\"a.md\",\"mediaType\":\"text/markdown\",\"text\":\"x\"}";
            string Save() => save.Replace("{P}", S645Project.ToString("D"), StringComparison.Ordinal);

            // nothing done, and it says it saved
            S651Ask(home, "把重點存成成果", _ => S651None, model, "已存成新成果。");
            Eq(T("chat.done.claimed") + "\n" + T("chat.done.none"), home.Lines[^1].Done, "said done, nothing done");
            Pump(() => S621Has(view, HN.Done(home.Lines.Count - 1)));
            True(Named<TextBlock>(view, HN.Done(home.Lines.Count - 1)).Text!.StartsWith(T("chat.done.claimed"), StringComparison.Ordinal), "on the screen");
            var history = new ChatHistory(chat);
            Pump(() => history.Load(home.Id)?.Turns[^1].Done?.StartsWith(T("chat.done.claimed"), StringComparison.Ordinal) == true);
            S651Ask(home, "接著", _ => S651None, model);
            True(!ChatModelClient.Request(model.Asks[0]).ToJsonString(ChatToolResults.Plain).Contains(T("chat.done.claimed"), StringComparison.Ordinal), "never sent to the model");

            // agy #9: the card was refused: said
            model.Asks.Clear();
            model.Part = (c, i) => i > 0 ? null : c == 1 ? S645Call(("artifact_save", Save())) : new ChatPart("已存成新成果。", false);
            True(home.Send("把重點存成成果"), "asked");
            Pump(() =>
            {
                foreach (var l in home.Lines.Where(l => l.Role == "tool" && l.ToolState == "asking").ToList()) home.Decide(l, false);
                return !home.Answering;
            });
            True(home.Lines[^1].Done.StartsWith(T("chat.done.claimed") + "\n", StringComparison.Ordinal), "refused, and said done: " + home.Lines[^1].Done);

            // it was done: not said
            S651Ask(home, "把重點存成成果", c => c == 1 ? new(("artifact_save", Save())) : S651None, model, "已存成新成果。");
            True(!home.Lines[^1].Done.Contains(T("chat.done.claimed"), StringComparison.Ordinal), "done: not said");
            // 沒有已…: not said
            S651Ask(home, "把重點存成成果", _ => S651None, model, "目前沒有已存的成果。");
            Eq(T("chat.done.none"), home.Lines[^1].Done, "not claimed");
            // no tool that changes things offered: not said (S6.53's line)
            S651Ask(home, "列出內容", c => c == 1 ? new(("project_list", "{}")) : S651None, model, "已完成查詢。");
            Eq(T("chat.read.listed"), home.Lines[^1].Done, "a look-up: as before");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T584 (V2 A): the same look-up with the same result twice: the third not sent, a card says so, the next round without tools; different
    /// results, things that change, and after a change: as before.</summary>
    private static void T584NotAgain()
    {
        string chat = NewDir("s655-repeat");
        var model = new S643Model { Wait = 1 };
        int n = 0;
        bool differ = false;
        var tools = new S645Tools { Answer = (action, _) => action == "artifact.save" ? S651Saved(Guid.CreateVersion7().ToString("D"))
            : new JsonObject { ["status"] = "succeeded", ["output"] = new JsonObject { ["n"] = differ ? ++n : 0 } } };
        var (window, shell, view) = S642Open(chat, () => new S642Runtime(() => new ChatStart(model, null)));
        var vm = shell.HomeChat;
        vm.Tools = tools;
        string T(string key) => shell.T(key);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            ChatCallList Lists(int call) => call <= 3 ? new(("project_list", "{}")) : S651None;
            S651Ask(vm, "有哪些專案？", Lists, model);
            Eq(2, tools.Calls.Count(c => c.Action == "project.list"), "the third not sent");
            Eq(4, model.Asks.Count, "then one round to answer");
            True(model.Asks[3] is { Again: true } && ChatModelClient.Request(model.Asks[3])["tools"] is null, "without tools");
            True(S651Last(model).Contains(ChatToolResults.RepeatEnough, StringComparison.Ordinal), "the model is told");
            var card = vm.Lines.Single(l => l.Role == "tool" && l.ToolState == ChatToolResults.Repeated);
            True(card.Tool == "project.list" && T("chat.tool.s." + card.ToolState) == "沒有再做（重複）", "a card says so");
            Eq(T("chat.read.listed"), vm.Lines[^1].Done, "not said as unread");

            // a state (the user, 2026-12-15): asked again as often as it likes
            tools.Calls.Clear();
            S651Ask(vm, "查狀態", c => c <= 4 ? new(("studio_context_get", "{}")) : S651None, model);
            Eq(4, tools.Calls.Count, "a state: not stopped");

            // agy #9: a read three times: not said as unread
            S651Ask(vm, "讀那份筆記", c => c <= 3 ? new(("note_read", "{\"projectId\":\"" + S645Project + "\",\"noteId\":\"" + S651Note + "\"}")) : S651None, model);
            Eq(2, tools.Calls.Count(c => c.Action == "note.read"), "a read: the third not sent");
            True(!vm.Lines[^1].Done.Contains(string.Format(T("chat.read.not"), "")[..3], StringComparison.Ordinal), "not said as unread: " + vm.Lines[^1].Done);
            // agy #2: without projectId it is about the project open now
            tools.Calls.Clear();
            var second = Guid.CreateVersion7();
            var before = tools.Answer;
            tools.Answer = (action, input) => { if (tools.Calls.Count == 2) tools.CurrentProject = second; return before(action, input); };
            S651Ask(vm, "列出內容", c => c <= 3 ? new(("project_content_list", "{\"kinds\":[\"note\"]}")) : S651None, model);
            Eq(3, tools.Calls.Count, "another project open: done");
            True(tools.Calls[2].Project == second, "in the project open now");
            (tools.Answer, tools.CurrentProject) = (before, S645Project);

            // different results: done each time
            tools.Calls.Clear();
            differ = true;
            S651Ask(vm, "有哪些專案？", c => c <= 3 ? new(("project_list", "{}")) : S651None, model);
            Eq(3, tools.Calls.Count, "different: done");
            differ = false;

            // things that change: as before (cards)
            tools.Calls.Clear();
            string save = "{\"projectId\":\"" + S645Project + "\",\"fileName\":\"a.md\",\"mediaType\":\"text/markdown\",\"text\":\"x\"}";
            S651Ask(vm, "存成成果三次", c => c <= 3 ? new(("artifact_save", save)) : S651None, model);
            Eq(3, tools.Calls.Count(c => c.Action == "artifact.save"), "changes: not stopped");
            // a change between: the look-ups may differ, done again
            tools.Calls.Clear();
            S651Ask(vm, "查專案，把重點存成成果，再查專案", c => c is 1 or 2 or 4 ? new(("project_list", "{}")) : c == 3 ? new(("artifact_save", save)) : S651None, model);
            Eq(1, tools.Calls.Count(c => c.Action == "artifact.save"), "saved");
            Eq(3, tools.Calls.Count(c => c.Action == "project.list"), "after a change: done again");
        }
        finally { Close(window, shell); }
    }

    /// <summary>T585 (V3, V4 A): ④'s progress as Leaf Studio read it, in the line (some, none loaded, failed: nothing); after tools, 停止 leaves no call
    /// written as text; without tools the words stay as they are.</summary>
    private static void T585ProgressAndStop()
    {
        string chat = NewDir("s655-progress");
        var model = new S643Model { Wait = 1 };
        JsonObject state = new() { ["open"] = true, ["pages"] = 2, ["done"] = 10, ["total"] = 30, ["translating"] = false };
        bool fail = false;
        var tools = new S645Tools { Answer = (action, _) => action == "translate.status" ? fail ? S651Fail(LeafErrors.RegistryNotFound.Code, "project")
            : new JsonObject { ["status"] = "succeeded", ["output"] = state.DeepClone() } : new JsonObject { ["status"] = "succeeded", ["output"] = new JsonObject() } };
        var (window, shell, view) = S642Open(chat, () => new S642Runtime(() => new ChatStart(model, null)));
        var vm = shell.HomeChat;
        vm.Tools = tools;
        string T(string key) => shell.T(key);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            S651Ask(vm, "翻譯進度如何？", c => c == 1 ? new(("translate_status", "{}")) : S651None, model, "翻譯完成了。");
            // agy #8: the progress before the list (only the list is cut)
            Eq("翻譯進度：共 2 頁，翻好 10／30 段，現在沒有在翻譯。\n" + T("chat.read.looked"), vm.Lines[^1].Done, "the progress read");
            state = new() { ["open"] = false };
            S651Ask(vm, "翻譯進度如何？", c => c == 1 ? new(("translate_status", "{}")) : S651None, model);
            True(vm.Lines[^1].Done.StartsWith("翻譯進度：④ 翻譯裡沒有 Leaf Chat 為這個專案載入的檔案。", StringComparison.Ordinal), "nothing loaded");
            state = new() { ["open"] = true, ["pages"] = 6, ["done"] = 40, ["total"] = 40, ["translating"] = false };
            S651Ask(vm, "翻譯進度如何？", c => c == 1 ? new(("translate_status", "{}")) : S651None, model);
            True(vm.Lines[^1].Done.StartsWith("翻譯進度：共 6 頁，40 段全部翻好了，現在沒有在翻譯。", StringComparison.Ordinal), "all done");
            fail = true;
            S651Ask(vm, "翻譯進度如何？", c => c == 1 ? new(("translate_status", "{}")) : S651None, model);
            True(!vm.Lines[^1].Done.Contains("翻譯進度", StringComparison.Ordinal), "failed: nothing");

            // V4: after tools, 停止 while a call is written as text
            model.Wait = 200;
            model.Asks.Clear();
            model.Part = (c, i) => c == 1 ? i == 0 ? S645Call(("project_list", "{}")) : null : i == 0 ? new ChatPart("查好了。<tool_call>{\"name\":\"project_list\"}</tool_call>", false) : i < 8 ? new ChatPart("想", true) : null;
            True(vm.Send("查一下"), "asked");
            Pump(() => model.Asks.Count == 2 && vm.Lines[^1].Text.Length > 0);
            vm.Stop();
            Pump(() => !vm.Answering);
            True(vm.Lines[^1].Text.Contains("查好了", StringComparison.Ordinal) && !vm.Lines[^1].Text.Contains("tool_call", StringComparison.Ordinal), "the call gone: " + vm.Lines[^1].Text);
            // agy #5: an error after tools, and an ordinary end: the call gone too
            model.Wait = 1;
            model.Asks.Clear();
            model.Part = (c, i) => c == 1 ? i == 0 ? S645Call(("project_list", "{}")) : null : i == 0 ? new ChatPart("查好了。<tool_call>{\"name\":\"project_list\"}</tool_call>", false) : throw new IOException("斷線");
            True(vm.Send("查一下"), "asked");
            Pump(() => !vm.Answering);
            Eq("查好了。", vm.Lines[^1].Text.Trim(), "an error: the call gone (an answer with words shows no problem)");
            S651Ask(vm, "查一下", c => c == 1 ? new(("project_list", "{}")) : S651None, model, "查好了。<tool_call>{\"name\":\"project_list\"}</tool_call>");
            Eq("查好了。", vm.Lines[^1].Text.Trim(), "an ordinary end: the call gone");
            model.Wait = 200;
            // without tools: as it was
            model.Asks.Clear();
            model.Part = (c, i) => i == 0 ? new ChatPart("格式像這樣：<tool_call>{\"name\":\"x\"}</tool_call>", false) : i < 8 ? new ChatPart("想", true) : null;
            True(vm.Send("你好"), "asked");
            Pump(() => vm.Lines[^1].Text.Length > 0);
            vm.Stop();
            Pump(() => !vm.Answering);
            True(vm.Lines[^1].Text.Contains("<tool_call>", StringComparison.Ordinal), "no tools: the words stay");
        }
        finally { Close(window, shell); }
    }
}
