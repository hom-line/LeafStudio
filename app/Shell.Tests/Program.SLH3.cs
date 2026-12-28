using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.HomeChat;
using DuplexScanPDF.Translate;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.LH3 (spec _handoff/S6_LH3_CHAT_TODO_STEER_SPEC_zh_TW.md, D1-D14 A): the model's to-do list (its card, kept, carried, the reminder),
/// questions typed while an answer comes (interjections at a tool's end, the queue, 停止) and the grey suggestion of the next question. Never the
/// internet: fake models and a fake bridge.</summary>
internal static partial class Program
{
    /// <summary>A local model: each question's parts from <see cref="Parts"/> (its number from 1); <see cref="Hold"/>, while set, holds every
    /// question before its first part; <see cref="Fail"/> may throw instead.</summary>
    private sealed class SLH3Model : IChatModel
    {
        public readonly List<ChatAsk> Asks = [];
        public Func<int, ChatAsk, ChatPart[]> Parts = (_, _) => [new ChatPart("好。", false)];
        public Func<int, Exception?> Fail = _ => null;
        public TaskCompletionSource? Hold;

        public int Count
        {
            get { lock (Asks) return Asks.Count; }
        }

        public static bool Ghost(ChatAsk a) => a.Turns is [{ Role: "user" } t] && t.Text.StartsWith("根據下面的對話，猜使用者", StringComparison.Ordinal);

        public async IAsyncEnumerable<string> Answer(IReadOnlyList<ChatTurn> turns, [EnumeratorCancellation] CancellationToken cancel)
        {
            await foreach (var p in Stream(new ChatAsk(turns), cancel)) if (!p.Thought) yield return p.Text;
        }

        public async IAsyncEnumerable<ChatPart> Stream(ChatAsk ask, [EnumeratorCancellation] CancellationToken cancel)
        {
            int n;
            lock (Asks)
            {
                Asks.Add(ask);
                n = Asks.Count;
            }
            if (Hold is { } hold) await hold.Task.WaitAsync(cancel);
            await Task.Delay(1, cancel);
            if (Fail(n) is { } e) throw e;
            foreach (var p in Parts(n, ask))
            {
                await Task.Delay(1, cancel);
                yield return p;
            }
        }
    }

    private static (HomeChatViewModel Vm, SLH3Model Model, S645Tools Tools, string Chat) SLH3Vm(string name)
    {
        string chat = NewDir(name);
        var model = new SLH3Model();
        var tools = new S645Tools();
        var vm = new HomeChatViewModel(() => new S642Runtime(() => new ChatStart(model, null)), new ChatHistory(chat), chat) { Tools = tools };
        return (vm, model, tools, chat);
    }

    private static string SLH3Todos(params (string Id, string Content, string Status)[] items) =>
        new JsonObject { ["items"] = new JsonArray([.. items.Select(t => (JsonNode)new JsonObject { ["id"] = t.Id, ["content"] = t.Content, ["status"] = t.Status })]) }.ToJsonString();

    private static ChatPart[] SLH3Call(params (string Name, string Arguments)[] calls) => [S645Call(calls)];

    private static void SLH3Send(HomeChatViewModel vm, string text)
    {
        True(vm.Send(text), "asked: " + text);
        Pump(() => !vm.Answering);
    }

    /// <summary>T970 (D1 A; LeafHarness's todo.py): what todo_write takes: a list (or a JSON string of one), at most 20, ids (strings or whole
    /// numbers) not empty and not twice, words, a known state, at most one in progress; what it answers; the tool for the model.</summary>
    private static void T970TodoRead()
    {
        var (ok, error) = ChatTodos.Read(SLH3Todos(("1", "讀筆記", "completed"), ("2", " 寫摘要 ", "in_progress"), ("3", "存成果", "pending")));
        True(ok is { Count: 3 } && ok[1] == new ChatTodo("2", "寫摘要", "in_progress") && error.Length == 0, "a good list, words trimmed");
        True(ChatTodos.Read("{\"items\":[{\"id\":7,\"content\":\"x\",\"status\":\"PENDING\"}]}").Items is [{ Id: "7", Status: "pending" }], "a whole number id; the state in any case");
        True(ChatTodos.Read("{\"items\":\"[{\\\"id\\\":\\\"a\\\",\\\"content\\\":\\\"x\\\",\\\"status\\\":\\\"pending\\\"}]\"}").Items is [{ Id: "a" }], "a JSON string of the list");
        True(ChatTodos.Read("{\"items\":[]}").Items is { Count: 0 }, "an empty list clears it");
        foreach (var (args, why) in new[]
        {
            (SLH3Todos(("1", "a", "pending"), ("1", "b", "pending")), "twice"),
            (SLH3Todos(("1", "a", "in_progress"), ("2", "b", "in_progress")), "in_progress"),
            (SLH3Todos(("1", "", "pending")), "content"),
            (SLH3Todos(("1", "a", "doing")), "state"),
            ("{\"items\":[{\"id\":true,\"content\":\"a\",\"status\":\"pending\"}]}", "id"),
            ("{\"items\":[{\"id\":1.5,\"content\":\"a\",\"status\":\"pending\"}]}", "id"),
            ("{\"items\":{}}", "list"),
            ("not json", "JSON"),
            (SLH3Todos([.. Enumerable.Range(0, 21).Select(i => (i.ToString(System.Globalization.CultureInfo.InvariantCulture), "a", "pending"))]), "at most 20"),
        })
        {
            var (none, said) = ChatTodos.Read(args);
            True(none is null && said.Contains(why, StringComparison.Ordinal), why + ": " + said);
        }
        Eq(ChatTodos.MaxContent, ChatTodos.Read(SLH3Todos(("1", new string('字', 300), "pending"))).Items![0].Content.Length, "at most 200 characters");
        string result = ChatTodos.Result(ok!);
        True(result.Contains("1/3 完成", StringComparison.Ordinal) && result.Contains("[>] (2) 寫摘要", StringComparison.Ordinal) && result.Contains("[x] (1)", StringComparison.Ordinal), "what it answers: " + result);
        True(ChatTodos.Reminder(ok!).Contains("2 項沒完成", StringComparison.Ordinal) && ChatTodos.Reminder(ok!).Contains("todo_write", StringComparison.Ordinal), "the reminder");
        Eq("", ChatTodos.Carried([new ChatTodo("1", "a", "completed")]), "nothing carried when all is closed");
        True(ChatTodos.Carried(ok).Contains("(3) 存成果", StringComparison.Ordinal), "what is carried");
        var spec = ChatTodos.ToolSpec();
        True((string?)spec["function"]!["name"] == "todo_write" && spec["function"]!["parameters"]!["properties"]!["items"] is JsonObject, "the tool");
        True(!ChatToolCatalog.All.Contains("todo.write") && ChatToolCatalog.ActionOf(ChatTodos.Tool) is null, "not one of Leaf Studio's actions (no card, no undo)");
        True(ChatTodos.FromJson(ChatTodos.ToJson(ok!))!.SequenceEqual(ok!) && ChatTodos.FromJson(JsonNode.Parse("[{\"id\":\"1\",\"content\":\"a\",\"status\":\"x\"}]")) is null, "kept and read back; not understood: left out");
    }

    /// <summary>T971 (D1, D4 A): a question with tools offers todo_write; the list is one card above the answer, written again in its place;
    /// the answer keeps the latest; nothing is asked of the bridge for it.</summary>
    private static void T971TodoCard()
    {
        var (vm, model, tools, _) = SLH3Vm("slh3-card");
        try
        {
            model.Parts = (n, _) => n switch
            {
                1 => SLH3Call(("todo_write", SLH3Todos(("1", "列出專案", "in_progress"), ("2", "回答", "pending")))),
                2 => SLH3Call(("project_list", "{}"), ("todo_write", SLH3Todos(("1", "列出專案", "completed"), ("2", "回答", "in_progress")))),
                3 => SLH3Call(("todo_write", SLH3Todos(("1", "列出專案", "completed"), ("2", "回答", "completed")))),
                _ => [new ChatPart("都做好了。", false)],
            };
            SLH3Send(vm, "列出專案再回答");
            Eq(4, model.Count, "three rounds of tools, then the answer");
            True(ChatModelClient.Request(model.Asks[0])["tools"] is JsonArray offered && offered.Any(t => (string?)t!["function"]!["name"] == "todo_write"), "todo_write offered");
            var todoLines = vm.Lines.Where(l => l.Role == ChatTodos.Role).ToList();
            Eq(1, todoLines.Count, "one card for the answer");
            True(vm.Lines.IndexOf(todoLines[0]) < vm.Lines.Count - 1 && vm.Lines[^1].Role == "assistant", "above the answer");
            True(todoLines[0].Todos is [{ Status: "completed" }, { Status: "completed" }] && ReferenceEquals(vm.Lines[^1].Todos, todoLines[0].Todos), "written again in its place; the answer keeps it");
            True(tools.Calls.All(c => c.Action == "project.list"), "the bridge only for project_list");
            True(vm.Lines[^1].Text == "都做好了。" && !vm.Lines[^1].Done.Contains("chat.todo.reminded", StringComparison.Ordinal), "all closed: no reminder");
            True(!vm.TurnsNow.Any(t => t.Role == "todo") && vm.TurnsNow[^1].Todos is { Count: 2 }, "the card is not a turn; the answer's turn has the list");
            // a wrong list is a wrong call, said to the model
            model.Asks.Clear();
            model.Parts = (n, _) => n == 1 ? SLH3Call(("todo_write", SLH3Todos(("1", "a", "in_progress"), ("2", "b", "in_progress")))) : [new ChatPart("好。", false)];
            SLH3Send(vm, "再一次");
            True(model.Asks[1].Exchange.Any(m => (string?)m["role"] == "tool" && ((string?)m["content"])!.Contains("only one item may be in_progress", StringComparison.Ordinal)), "told what was wrong");
            True(vm.Lines[^1].Todos is null && vm.Lines.Count(l => l.Role == ChatTodos.Role) == 1, "no new card");
            // no tools at all (Leaf Chat's tools off): no todo_write
            vm.Prefs.Tools = false;
            model.Asks.Clear();
            model.Parts = (_, _) => [new ChatPart("好。", false)];
            SLH3Send(vm, "沒有工具");
            True(ChatModelClient.Request(model.Asks[0])["tools"] is null, "nothing offered without tools");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T972 (D3, D4 A): the list is kept with the answer in the conversation's file and comes back as its card; a file without it opens
    /// as before; 匯出 writes it as a checklist.</summary>
    private static void T972TodoKept()
    {
        var (vm, model, _, chat) = SLH3Vm("slh3-kept");
        try
        {
            model.Parts = (n, _) => n == 1 ? SLH3Call(("todo_write", SLH3Todos(("1", "讀", "completed"), ("2", "寫", "cancelled"), ("3", "存", "pending")))) : [new ChatPart("好。", false)];
            SLH3Send(vm, "做三件事");
            Guid id = vm.Id;
            // CHAT_RISKS R4a: the question is written at send, so the file may have one turn for a while (user: 「T972 的改法可以」)
            Pump(() => Directory.GetFiles(chat, "*.json").Any(f => S643Json(f)?["turns"] is JsonArray { Count: >= 2 } t && t[1]?["todos"] is JsonArray { Count: 3 }));
            var file = Directory.GetFiles(chat, "*.json").Single(f => S643Json(f)?["id"]?.GetValue<string>() == id.ToString("D"));
            var turns = (JsonArray)S643Json(file)!["turns"]!;
            True(turns.Count == 2 && turns[0]!["todos"] is null && (string?)turns[1]!["todos"]![2]!["status"] == "pending", "on the answer's turn only");
            var back = new ChatHistory(chat).Load(id)!;
            vm.New();
            True(vm.Open(back), "opened again");
            True(vm.Lines.Select(l => l.Role).SequenceEqual(["user", ChatTodos.Role, "assistant"]) && vm.Lines[1].Todos is { Count: 3 }, "its card again, above the answer");
            string md = HomeChatViewModel.ConversationMarkdown("t", back.Turns, k => k);
            True(md.Contains("- [x] 讀", StringComparison.Ordinal) && md.Contains("- [ ] ~~寫~~", StringComparison.Ordinal) && md.Contains("- [ ] 存", StringComparison.Ordinal), "匯出: a checklist: " + md);
            // a file of before
            var old = new ChatConversation(Guid.NewGuid(), "舊", DateTimeOffset.Now, [new ChatTurn("user", "q"), new ChatTurn("assistant", "a")]);
            var json = ChatHistory.ToJson(old);
            True(json["turns"]![1]!["todos"] is null && json["turns"]![0]!["steer"] is null, "nothing written when there is none");
            True(ChatHistory.FromJson(old.Id, json) is { } read && read.Turns.All(t => t.Todos is null && !t.Steer), "read as before");
            True(vm.Open(old) && vm.Lines.Count == 2, "opens as before");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T973 (D5 A): the model would end with items still open: told once (with what is open), then it ends; the answer says so; a list
    /// written in an earlier answer (not this one) is no reason.</summary>
    private static void T973TodoReminder()
    {
        var (vm, model, _, _) = SLH3Vm("slh3-remind");
        try
        {
            model.Parts = (n, _) => n switch
            {
                1 => SLH3Call(("todo_write", SLH3Todos(("1", "讀筆記", "completed"), ("2", "寫摘要", "pending")))),
                2 => [new ChatPart("做完了。", false)],
                _ => [new ChatPart("其實還差摘要。", false)],
            };
            SLH3Send(vm, "讀筆記再寫摘要");
            Eq(3, model.Count, "asked once more after the reminder, and not again");
            var exchange = model.Asks[2].Exchange;
            True((string?)exchange[^2]["role"] == "assistant" && (string?)exchange[^2]["content"] == "做完了。", "what it said before");
            True((string?)exchange[^1]["role"] == "user" && ((string?)exchange[^1]["content"])!.StartsWith("〔提醒〕待辦清單還有 1 項沒完成", StringComparison.Ordinal)
                && ((string?)exchange[^1]["content"])!.Contains("(2) 寫摘要", StringComparison.Ordinal), "the reminder with what is open");
            True(vm.Lines[^1].Text == "做完了。\n\n其實還差摘要。", "both said: " + vm.Lines[^1].Text);
            True(vm.Lines[^1].Done.Contains("chat.todo.reminded", StringComparison.Ordinal), "the answer says the model was reminded");
            // the next question: the list is from the answer before; no reminder in this one
            model.Asks.Clear();
            model.Parts = (_, _) => [new ChatPart("好。", false)];
            SLH3Send(vm, "謝謝");
            Eq(1, model.Count, "not reminded for an earlier answer's list");
            // tried with a 2B model in LeafHarness: reminded, it only said the same again: shown once
            vm.New();
            model.Asks.Clear();
            model.Parts = (n, _) => n switch
            {
                1 => SLH3Call(("todo_write", SLH3Todos(("1", "讀筆記", "pending")))),
                _ => [new ChatPart("已完成所有步驟：\n1. 讀了筆記。", false)],
            };
            SLH3Send(vm, "讀筆記");
            Eq(3, model.Count, "reminded once");
            Eq("已完成所有步驟：\n1. 讀了筆記。", vm.Lines[^1].Text, "the same words shown once");
            True(vm.Lines[^1].Done.Contains("chat.todo.reminded", StringComparison.Ordinal), "still says it was reminded");
            True(ChatTodos.Same(" a\nb ", "ab") && !ChatTodos.Same("", "") && !ChatTodos.Same("ab", "abc"), "same but for spaces");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T974 (D6 A): rounds of only todo_write are not counted, at most 4: 4 + 8 rounds of tools, then the last round without them; no
    /// reminder in the last round.</summary>
    private static void T974TodoRounds()
    {
        var (vm, model, _, _) = SLH3Vm("slh3-rounds");
        try
        {
            model.Parts = (n, a) => a.NoTools ? [new ChatPart("先到這裡。", false)] : SLH3Call(("todo_write", SLH3Todos(("1", "第 " + n + " 步", "in_progress"))));
            SLH3Send(vm, "很多步驟");
            Eq(ChatTodos.FreeRounds + ChatToolCatalog.MaxRounds + 1, model.Count, "4 not counted, 8 counted, then the last");
            True(model.Asks[^1] is { NoTools: true, LastRound: true } && model.Asks.Take(model.Count - 1).All(a => !a.NoTools), "only the last without tools");
            True(!vm.Lines[^1].Done.Contains("chat.todo.reminded", StringComparison.Ordinal) && vm.Lines[^1].Text.StartsWith("先到這裡。", StringComparison.Ordinal), "not reminded in the last round");
            // with another tool in the same round: counted
            model.Asks.Clear();
            model.Parts = (n, a) => a.NoTools ? [new ChatPart("好。", false)] : SLH3Call(("project_list", "{\"n\":" + n + "}"), ("todo_write", SLH3Todos(("1", "第 " + n + " 步", "in_progress"))));
            SLH3Send(vm, "很多步驟二");
            True(model.Count <= ChatToolCatalog.MaxRounds + 1, "with another tool every round counts: " + model.Count);
            // tried with a 2B model in LeafHarness: the same list written again and again is going round in circles (S6.LH1's guard)
            model.Asks.Clear();
            model.Parts = (_, a) => a.NoTools ? [new ChatPart("好。", false)] : SLH3Call(("todo_write", SLH3Todos(("1", "讀 calc.py", "completed"), ("2", "改 mean", "pending"))));
            SLH3Send(vm, "同一張清單");
            True(model.Count <= ChatLoopGuard.RepeatStop + 1 && vm.Lines[^1].Text.Contains("chat.tool.stop.loop", StringComparison.Ordinal), "stopped as going round: " + model.Count);
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T975 (D2 A): what the conversation's list still has open goes with the next question (for a model with tools); not when it is all
    /// closed or cleared.</summary>
    private static void T975TodoCarried()
    {
        var (vm, model, _, _) = SLH3Vm("slh3-carried");
        try
        {
            model.Parts = (n, _) => n == 1 ? SLH3Call(("todo_write", SLH3Todos(("1", "整理資料", "completed"), ("2", "寫結論", "pending")))) : [new ChatPart("好。", false)];
            SLH3Send(vm, "第一步");
            model.Asks.Clear();
            model.Parts = (_, _) => [new ChatPart("好。", false)];
            SLH3Send(vm, "繼續");
            string system = (string)ChatModelClient.Request(model.Asks[0])["messages"]![0]!["content"]!;
            True(model.Asks[0].Todos.Contains("(2) 寫結論", StringComparison.Ordinal) && system.Contains("目前的待辦清單", StringComparison.Ordinal), "the open list goes with it: " + system[^80..]);
            model.Asks.Clear();
            model.Parts = (n, _) => n == 1 ? SLH3Call(("todo_write", SLH3Todos(("1", "整理資料", "completed"), ("2", "寫結論", "completed")))) : [new ChatPart("好。", false)];
            SLH3Send(vm, "寫完");
            model.Asks.Clear();
            model.Parts = (_, _) => [new ChatPart("好。", false)];
            SLH3Send(vm, "下一件事");
            Eq("", model.Asks[0].Todos, "all closed: nothing");
            model.Asks.Clear();
            model.Parts = (n, _) => n == 1 ? SLH3Call(("todo_write", "{\"items\":[]}")) : [new ChatPart("好。", false)];
            SLH3Send(vm, "清掉");
            model.Asks.Clear();
            model.Parts = (_, _) => [new ChatPart("好。", false)];
            SLH3Send(vm, "再下一件");
            Eq("", model.Asks[0].Todos, "cleared: nothing");
            True(!((string)ChatModelClient.Request(new ChatAsk([new ChatTurn("user", "q")]) { Todos = "目前的待辦清單" })["messages"]![0]!["content"]!).Contains("目前的待辦清單", StringComparison.Ordinal), "not without tools");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>The model's first question waits until it is let go (the window's thread is never held).</summary>
    private static void SLH3Release(SLH3Model model)
    {
        var hold = model.Hold;
        model.Hold = null;
        hold?.TrySetResult();
    }

    /// <summary>T976 (D8, D10 A): interjected while a tool runs: the rest of that round is not done (each call still has its answer), the
    /// interjection goes to the model right after, stands above the answer and is kept as the person's line (marked); sent later with the
    /// question before it.</summary>
    private static void T976SteerAtToolEnd()
    {
        var (vm, model, tools, chat) = SLH3Vm("slh3-steer");
        try
        {
            model.Parts = (n, _) => n == 1 ? SLH3Call(("project_list", "{}"), ("search_query", "{\"query\":\"x\"}")) : [new ChatPart("好，改查別的。", false)];
            model.Hold = new TaskCompletionSource();
            True(vm.Send("列出專案再搜尋"), "asked");
            Pump(() => model.Count == 1);
            True(vm.CanQueue && vm.Interject("  不用搜尋了，改查筆記  "), "interjected");
            True(vm.Queued is [{ Steer: true, Text: "不用搜尋了，改查筆記" }], "waits, trimmed");
            SLH3Release(model);
            Pump(() => !vm.Answering);
            True(tools.Calls.Select(c => c.Action).SequenceEqual(["project.list"]), "the rest of the round not done");
            var exchange = model.Asks[1].Exchange;
            var ids = ((JsonArray)exchange[0]["tool_calls"]!).Select(c => (string?)c!["id"]).ToList();
            var answered = exchange.Where(m => (string?)m["role"] == "tool").Select(m => (string?)m["tool_call_id"]).ToList();
            True(ids.SequenceEqual(answered), "each call has its answer: " + string.Join(",", answered));
            Eq(ChatSteer.Skipped, (string?)exchange.Single(m => (string?)m["tool_call_id"] == "call1")["content"], "the one not done says so");
            True((string?)exchange[^1]["role"] == "user" && (string?)exchange[^1]["content"] == "〔使用者插話〕\n不用搜尋了，改查筆記", "then the interjection");
            True(vm.Lines.Select(l => (l.Role, l.Steer)).SequenceEqual([("user", false), ("tool", false), ("user", true), ("assistant", false)]), "above the answer: " + string.Join(",", vm.Lines.Select(l => l.Role)));
            True(vm.Queued.Count == 0 && vm.Lines[^1].Text == "好，改查別的。", "nothing waits; answered");
            Pump(() => Directory.GetFiles(chat, "*.json").Any(f => S643Json(f)?["turns"] is JsonArray { Count: 3 } t && (bool?)t[1]!["steer"] == true));
            var turns = vm.TurnsNow;
            True(turns.Count == 3 && turns[1] is { Role: "user", Steer: true } && turns[0] is { Steer: false }, "kept as the person's line, marked");
            var messages = (JsonArray)ChatModelClient.Request(new ChatAsk([.. turns, new ChatTurn("user", "下一題")]))["messages"]!;
            True(messages.Count == 4 && ((string?)messages[1]!["content"])!.EndsWith("〔使用者插話〕\n不用搜尋了，改查筆記", StringComparison.Ordinal) && (string?)messages[2]!["role"] == "assistant",
                "later: with the question before it, not two questions in a row");
            // ShellViewModel's 重新產生 asks the question again as it was (the interjection goes with what it replaces)
            model.Asks.Clear();
            model.Parts = (_, _) => [new ChatPart("重答。", false)];
            True(vm.Regenerate(), "regenerated");
            Pump(() => !vm.Answering);
            True(model.Asks[0].Turns[^1].Text == "列出專案再搜尋" && vm.Lines.Count(l => l.Steer) == 0, "the question again");
        }
        finally
        {
            SLH3Release(model);
            vm.Dispose();
        }
    }

    /// <summary>T977 (D8, D11 A): several interjections are given as one; at most 5 wait; one taken back or away; only while an answer comes.</summary>
    private static void T977SteerMany()
    {
        var (vm, model, tools, _) = SLH3Vm("slh3-many");
        try
        {
            True(!vm.CanQueue && !vm.Interject("現在沒有在回答") && !vm.Later("x"), "only while an answer comes");
            model.Parts = (n, _) => n == 1 ? SLH3Call(("project_list", "{}")) : [new ChatPart("好。", false)];
            model.Hold = new TaskCompletionSource();
            True(vm.Send("列出專案"), "asked");
            Pump(() => model.Count == 1);
            True(vm.Interject("一") && vm.Interject("二") && vm.Later("之後") && vm.Interject("三") && vm.Interject("要拿掉的"), "five wait");
            True(vm.QueueFull && !vm.Interject("六") && vm.Queued.Count == ChatSteer.Max, "at most 5");
            Eq("要拿掉的", vm.Unqueue(4), "taken away");
            True(vm.Unqueue(9) is null && !vm.Interject("") && !vm.Interject("   "), "nothing to take; nothing typed");
            SLH3Release(model);
            Pump(() => !vm.Answering && vm.Queued.Count == 0 && model.Count == 3);
            Pump(() => !vm.Answering);
            True((string?)model.Asks[1].Exchange[^1]["content"] == "〔使用者插話〕\n一\n二\n三", "given as one: " + (string?)model.Asks[1].Exchange[^1]["content"]);
            True(vm.Lines.Count(l => l.Steer) == 1 && model.Asks[2].Turns[^1].Text == "之後", "then the one for later is asked");
        }
        finally
        {
            SLH3Release(model);
            vm.Dispose();
        }
    }

    /// <summary>T978 (D9 A): interjected while a card waits: kept until it is answered; 不同意: it is the reason (nothing waits after); 同意: the
    /// tool is done, then it goes to the model.</summary>
    private static void T978SteerOnCard()
    {
        var (vm, model, tools, _) = SLH3Vm("slh3-card-steer");
        try
        {
            model.Parts = (n, _) => n == 1 ? SLH3Call(("note_create_draft", "{\"title\":\"草稿\",\"markdown\":\"x\"}")) : [new ChatPart("好。", false)];
            True(vm.Send("寫草稿"), "asked");
            Pump(() => vm.WaitsForYou);
            True(vm.Interject("標題改成期末報告"), "interjected");
            for (int k = 0; k < 5; k++) Pump(() => true);
            True(vm.WaitsForYou && vm.Queued.Count == 1, "the card still waits; the interjection with it");
            var card = vm.Lines.First(l => l.ToolState == "asking");
            True(vm.Decide(card, false, "不要"), "不同意");
            Pump(() => !vm.Answering);
            True(card.ToolState == "denied" && vm.Queued.Count == 0 && model.Count == 2, "said no; nothing waits; not asked again");
            var no = model.Asks[1].Exchange.Single(m => (string?)m["role"] == "tool");
            True(((string?)no["content"])!.Contains("不要\\n標題改成期末報告", StringComparison.Ordinal) || ((string?)no["content"])!.Contains("不要\n標題改成期末報告", StringComparison.Ordinal), "the reason with it: " + (string?)no["content"]);
            True(tools.Calls.Count == 0 && !vm.Lines.Any(l => l.Steer), "nothing done");

            // 同意: done, then given to the model
            model.Asks.Clear();
            True(vm.Send("寫草稿"), "asked again");
            Pump(() => vm.WaitsForYou);
            True(vm.Interject("寫完告訴我"), "interjected");
            True(vm.Decide(vm.Lines.First(l => l.ToolState == "asking"), true), "同意");
            Pump(() => !vm.Answering);
            True(tools.Calls.Count == 1 && (string?)model.Asks[1].Exchange[^1]["content"] == "〔使用者插話〕\n寫完告訴我", "done, then the interjection");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T979 (D8 A): an answer without tools (or a cloud model's): what was interjected is the next question, asked right after.</summary>
    private static void T979SteerNoTools()
    {
        var (vm, model, _, _) = SLH3Vm("slh3-notools");
        try
        {
            vm.Prefs.Tools = false;
            model.Hold = new TaskCompletionSource();
            True(vm.Send("說個故事"), "asked");
            Pump(() => model.Count == 1);
            True(vm.Interject("短一點"), "interjected");
            SLH3Release(model);
            Pump(() => !vm.Answering && model.Count == 2);
            Pump(() => !vm.Answering);
            True(vm.Lines.Select(l => l.Role).SequenceEqual(["user", "assistant", "user", "assistant"]) && vm.Lines[2] is { Text: "短一點", Steer: false }, "the next question");
            Eq("短一點", model.Asks[1].Turns[^1].Text, "asked");
        }
        finally
        {
            model.Hold?.TrySetResult();
            vm.Dispose();
        }
    }

    /// <summary>T980 (D11 A): one for later is asked after a good answer; an answer that failed pauses what waits until 繼續.</summary>
    private static void T980QueueLater()
    {
        var (vm, model, _, _) = SLH3Vm("slh3-later");
        try
        {
            vm.Prefs.Tools = false;
            model.Hold = new TaskCompletionSource();
            model.Fail = n => n == 1 ? new ModelEngineException("ENGINE_HTTP", "500") : null;
            True(vm.Send("第一題"), "asked");
            Pump(() => model.Count == 1);
            True(vm.Later("第二題") && vm.Later("第三題"), "two for later");
            var hold = model.Hold;
            model.Hold = null;
            hold.TrySetResult();
            Pump(() => !vm.Answering);
            for (int k = 0; k < 5; k++) Pump(() => true);
            True(vm.Lines[1].Problem is not null && vm.QueuePaused && vm.Queued.Count == 2 && model.Count == 1, "failed: they wait, paused");
            True(vm.Resume(), "繼續");
            Pump(() => model.Count == 3 && !vm.Answering);
            True(!vm.QueuePaused && vm.Queued.Count == 0 && model.Asks[1].Turns[^1].Text == "第二題" && model.Asks[2].Turns[^1].Text == "第三題", "asked in order");
        }
        finally
        {
            model.Hold?.TrySetResult();
            vm.Dispose();
        }
    }

    /// <summary>T981 (D12 A): 停止 gives what waited back to the input (one a line), nothing is asked; so does 新對話.</summary>
    private static void T981QueueStop()
    {
        var (vm, model, _, _) = SLH3Vm("slh3-stop");
        var back = new List<string>();
        vm.PutBack += back.Add;
        try
        {
            vm.Prefs.Tools = false;
            model.Hold = new TaskCompletionSource();
            True(vm.Send("第一題"), "asked");
            Pump(() => model.Count == 1);
            True(vm.Interject("插話") && vm.Later("之後"), "two wait");
            vm.Stop();
            Pump(() => !vm.Answering);
            for (int k = 0; k < 5; k++) Pump(() => true);
            True(back is ["插話\n之後"] && vm.Queued.Count == 0 && model.Count == 1, "back to the input: " + string.Join("|", back));
            True(vm.Send("再問"), "asked again");
            Pump(() => model.Count == 2);
            True(vm.Later("留著"), "one waits");
            vm.New();
            True(back.Count == 2 && back[1] == "留著" && vm.Queued.Count == 0, "新對話 too");
        }
        finally
        {
            model.Hold?.TrySetResult();
            vm.Dispose();
        }
    }

    /// <summary>T982 (D7, D9, D11 A): in the window: Enter interjects while an answer comes, Alt+Enter asks after it, not while a word is being put
    /// together; the grey words say how; 插話 shows with words typed; what waits is shown with ✕ and can be taken back; the waiting card says what
    /// was interjected; side by side and voice: nothing waits.</summary>
    private static void T982SteerKeys()
    {
        string chat = NewDir("slh3-keys");
        var model = new SLH3Model { Hold = new TaskCompletionSource() };
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, shell, view) = S642Open(chat, () => runtime);
        var vm = shell.HomeChat;
        vm.Tools = new S645Tools();
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var input = Named<TextBox>(view, HN.Input);
            S642Say(view, "第一題");
            Pump(() => vm.Answering && model.Count == 1);
            Pump(() => input.PlaceholderText == shell.T("chat.steer.placeholder"));
            input.Text = "插一句";
            Pump(() => Named<SplitButton>(view, HN.Steer).IsVisible);
            S621Key(input, Avalonia.Input.Key.Enter);
            Pump(() => vm.Queued.Count == 1);
            True(vm.Queued[0] is { Steer: true, Text: "插一句" } && input.Text == "", "Enter interjects");
            input.Text = "等一下再問";
            S621Key(input, Avalonia.Input.Key.Enter, KeyModifiers.Alt);
            Pump(() => vm.Queued.Count == 2);
            True(vm.Queued[1] is { Steer: false } && !Named<SplitButton>(view, HN.Steer).IsVisible, "Alt+Enter: for later; nothing typed: no 插話");
            // a word being put together: Enter is the input method's
            input.Text = "ㄅ";
            var presenter = input.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().First();
            presenter.PreeditText = "ㄅ";
            S621Key(input, Avalonia.Input.Key.Enter);
            for (int k = 0; k < 3; k++) Pump(() => true);
            True(vm.Queued.Count == 2 && input.Text == "ㄅ", "not while a word is chosen");
            presenter.PreeditText = null;
            input.Text = "";
            Pump(() => S621Has(view, HN.Queued(1)) && S621Has(view, HN.Unqueue(0)));
            // taken back to be changed
            S643Click(view, HN.Queued(1));
            Pump(() => vm.Queued.Count == 1);
            Eq("等一下再問", input.Text, "taken back into the input");
            input.Text = "";
            S643Click(view, HN.Unqueue(0));
            Pump(() => vm.Queued.Count == 0 && !S621Has(view, HN.Queued(0)));
            model.Hold.TrySetResult();
            model.Hold = null;
            Pump(() => !vm.Answering);
            Pump(() => input.PlaceholderText != shell.T("chat.steer.placeholder"));

            // a card waits: it says what was interjected
            model.Asks.Clear();
            model.Parts = (n, _) => n == 1 ? SLH3Call(("note_create_draft", "{\"title\":\"草稿\",\"markdown\":\"x\"}")) : [new ChatPart("好。", false)];
            S642Say(view, "寫草稿");
            Pump(() => vm.WaitsForYou);
            int at = vm.Lines.FindIndex(l => l.ToolState == "asking");
            input.Text = "標題用期末報告";
            S621Key(input, Avalonia.Input.Key.Enter);
            Pump(() => S621Has(view, HN.SteerOnCard(at)));
            True(Named<TextBlock>(view, HN.SteerOnCard(at)).Text!.Contains("標題用期末報告", StringComparison.Ordinal), "the card says it");
            True(vm.Decide(vm.Lines[at], true), "同意");
            Pump(() => !vm.Answering);
            int steer = vm.Lines.FindIndex(l => l.Steer);
            Pump(() => S621Has(view, HN.SteerLabel(steer)));
            Eq(shell.T("chat.steer.label"), Named<TextBlock>(view, HN.SteerLabel(steer)).Text, "the interjection is marked");

            // a voice conversation: Enter while it answers does nothing more (as before)
            True(!vm.CanQueue, "nothing answering");
        }
        finally
        {
            model.Hold?.TrySetResult();
            window.Close();
        }
    }

    /// <summary>T983 (D13, D14 A): after a local model's answer, the next question it suggests is grey in the empty input: Tab takes it (not while
    /// a word is chosen), Esc takes it away; typing stops it; off in the settings, after 停止, a failed answer or a cloud model: none.</summary>
    private static void T983Ghost()
    {
        bool was = HomeChatViewModel.GhostAllowed;
        HomeChatViewModel.GhostAllowed = true;
        string chat = NewDir("slh3-ghost");
        var model = new SLH3Model();
        model.Parts = (_, a) => SLH3Model.Ghost(a) ? [new ChatPart("「那第二章呢？」\n第二行不要", false)] : [new ChatPart("第一章講的是背景。", false)];
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, shell, view) = S642Open(chat, () => runtime);
        var vm = shell.HomeChat;
        try
        {
            True(vm.Prefs.Ghost, "on by default");
            Pump(() => S621Has(view, HN.Bar));
            var input = Named<TextBox>(view, HN.Input);
            S642Say(view, "第一章講什麼？");
            Pump(() => vm.Ghost.Length > 0);
            Eq("那第二章呢？", vm.Ghost, "one line, without quotes");
            var ghostAsk = model.Asks.Single(SLH3Model.Ghost);
            string said = ghostAsk.Turns[0].Text;
            True(said.Contains("第一章講什麼？", StringComparison.Ordinal) && said.Contains("第一章講的是背景。", StringComparison.Ordinal) && ghostAsk is { Thinking: ChatThinking.Off, MaxTokens: 96, Tools: null }, "the last question and answer, no tools, no thinking");
            Pump(() => input.PlaceholderText == string.Format(System.Globalization.CultureInfo.CurrentCulture, shell.T("chat.ghost.hint"), "那第二章呢？"));
            Eq(2, model.Count, "asked once more");
            True(vm.TurnsNow.Count == 2, "not kept");
            // Tab, not while a word is chosen
            var presenter = input.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().First();
            presenter.PreeditText = "ㄋ";
            S621Key(input, Avalonia.Input.Key.Tab);
            True((input.Text ?? "") == "" && vm.Ghost.Length > 0, "not while a word is chosen");
            presenter.PreeditText = null;
            input.Focus();
            S621Key(input, Avalonia.Input.Key.Tab);
            Pump(() => input.Text == "那第二章呢？");
            True(vm.Ghost.Length == 0, "taken");
            // Esc
            input.Text = "";
            model.Asks.Clear();
            S642Say(view, "再一題");
            Pump(() => vm.Ghost.Length > 0);
            input.Focus();
            S621Key(input, Avalonia.Input.Key.Escape);
            Pump(() => vm.Ghost.Length == 0);
            True((input.Text ?? "") == "" && input.PlaceholderText != string.Format(System.Globalization.CultureInfo.CurrentCulture, shell.T("chat.ghost.hint"), "那第二章呢？"), "Esc takes it away");
            // typing: none made
            model.Asks.Clear();
            var slow = new TaskCompletionSource();
            model.Parts = (_, a) => SLH3Model.Ghost(a) ? [new ChatPart("不該出現", false)] : [new ChatPart("答。", false)];
            S642Say(view, "第三題");
            Pump(() => !vm.Answering);
            input.Text = "我自己打";
            for (int k = 0; k < 10; k++) Pump(() => true);
            True(vm.Ghost.Length == 0 && !vm.GhostComing, "typing: none");
            input.Text = "";
            // off
            vm.Prefs.Ghost = false;
            model.Asks.Clear();
            S642Say(view, "第四題");
            Pump(() => !vm.Answering);
            for (int k = 0; k < 10; k++) Pump(() => true);
            True(!model.Asks.Any(SLH3Model.Ghost) && vm.Ghost.Length == 0, "off: none");
            vm.Prefs.Ghost = true;
            // a failed answer: none
            model.Asks.Clear();
            model.Fail = n => new ModelEngineException("ENGINE_HTTP", "500");
            S642Say(view, "第五題");
            Pump(() => !vm.Answering);
            for (int k = 0; k < 10; k++) Pump(() => true);
            True(model.Count == 1 && vm.Ghost.Length == 0, "failed: none");
            model.Fail = _ => null;
            // the model changed since: not shown
            model.Asks.Clear();
            S642Say(view, "第六題");
            Pump(() => vm.Ghost.Length > 0);
            vm.Prefs.Model = "other.gguf";
            True(vm.Ghost.Length == 0, "another model: not its suggestion");
        }
        finally
        {
            HomeChatViewModel.GhostAllowed = was;
            window.Close();
        }
    }

    /// <summary>T984 (D13 A): 送出 stops a suggestion still being made (its model question is cancelled, nothing shown); a cloud model gets
    /// none.</summary>
    private static void T984GhostStops()
    {
        bool was = HomeChatViewModel.GhostAllowed;
        HomeChatViewModel.GhostAllowed = true;
        var (vm, model, _, _) = SLH3Vm("slh3-ghost-stop");
        try
        {
            vm.Prefs.Tools = false;
            var hold = new TaskCompletionSource();
            CancellationToken ghostStop = default;
            model.Parts = (_, a) => [new ChatPart("答。", false)];
            SLH3Send(vm, "第一題");
            Pump(() => model.Asks.Any(SLH3Model.Ghost) || !vm.GhostComing);
            True(vm.GhostComing || vm.Ghost.Length > 0, "a suggestion is made");
            Pump(() => !vm.GhostComing);
            vm.ClearGhost();
            // held while it is made: 送出 stops it
            model.Asks.Clear();
            model.Hold = hold;
            True(vm.Send("第二題"), "asked");
            Pump(() => model.Count == 1);
            model.Hold = null;
            hold.TrySetResult();
            Pump(() => !vm.Answering);
            model.Hold = new TaskCompletionSource();
            Pump(() => vm.GhostComing && model.Asks.Any(SLH3Model.Ghost));
            True(vm.Send("第三題"), "asked while it is made");
            True(!vm.GhostComing && vm.Ghost.Length == 0, "stopped");
            model.Hold.TrySetResult();
            model.Hold = null;
            Pump(() => !vm.Answering);
            for (int k = 0; k < 10; k++) Pump(() => true);
            _ = ghostStop;
            Eq("", HomeChatViewModel.GhostLine("   \n「」\n"), "nothing: nothing shown");
            Eq(220, HomeChatViewModel.GhostLine(new string('字', 500)).Length, "at most 220");
        }
        finally
        {
            HomeChatViewModel.GhostAllowed = was;
            model.Hold?.TrySetResult();
            vm.Dispose();
        }

        // a cloud model: never
        HomeChatViewModel.GhostAllowed = true;
        try
        {
            var vm2 = new HomeChatViewModel(() => null, null);
            vm2.Prefs.Model = ChatNetwork.CloudPrefix + "x";
            True(vm2.Ghost.Length == 0 && !vm2.GhostComing, "a cloud model: none");
            vm2.Dispose();
        }
        finally { HomeChatViewModel.GhostAllowed = was; }
    }

    /// <summary>T985 (D13 A): the setting is kept and read back (on by default; an old file has it on); the settings sheet has it.</summary>
    private static void T985GhostKept()
    {
        string chat = NewDir("slh3-prefs");
        var p = ChatPrefs.Load(chat);
        True(p.Ghost, "on by default");
        p.Ghost = false;
        True(ChatPrefs.Write(chat, p.ToJson()), "written");
        True(!ChatPrefs.Load(chat).Ghost, "read back off");
        var copy = ChatPrefs.Load(null);
        copy.CopyFrom(ChatPrefs.Load(chat));
        True(!copy.Ghost, "copied");
        var o = JsonNode.Parse(p.ToJson())!.AsObject();
        o.Remove("ghost");
        True(ChatPrefs.Write(chat, o.ToJsonString()) && ChatPrefs.Load(chat).Ghost, "an old file: on");
        foreach (var key in new[] { "chat.ghost.title", "chat.ghost.on", "chat.steer.button", "chat.todo.title", "chat.queue.paused" })
            True(DuplexScanPDF.Dsp.ShellText.Get("zh-TW", key) != key && DuplexScanPDF.Dsp.ShellText.Get("en", key) != key, "said: " + key);
    }
}
