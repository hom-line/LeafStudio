using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using DuplexScanPDF.Shell.UI.HomeChat;
using DuplexScanPDF.Translate;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.LH2 (spec _handoff/S6_LH2_CHAT_CONTEXT_SPEC_zh_TW.md, C1-C10 A): Leaf Chat knows how long a conversation is for its model,
/// writes a long one short before it is too long (a local model by itself, a cloud one when asked), asks once more when the model said it
/// was too long, sends long tool results as their start and end, and says which questions were not sent. Never the internet: fake models
/// and fake handlers.</summary>
internal static partial class Program
{
    /// <summary>A local model: 壓縮's question is answered with <see cref="Summary"/> (after <see cref="Gate"/>); the others by
    /// <see cref="Ask"/> (it may throw), else "好。".</summary>
    private sealed class SLH2Model : IChatModel
    {
        public List<ChatAsk> Asks { get; } = [];
        public Func<int, ChatAsk, Exception?> Ask { get; set; } = (_, _) => null;
        public string Summary { get; set; } = "前情摘要。";
        public Task Gate { get; set; } = Task.CompletedTask;
        public int Questions { get; private set; }

        public static bool Compacting(ChatAsk a) => a.Turns is [{ Role: "user" } t] && t.Text.StartsWith("chat.compact.ask", StringComparison.Ordinal);

        public async IAsyncEnumerable<string> Answer(IReadOnlyList<ChatTurn> turns, [EnumeratorCancellation] CancellationToken cancel)
        {
            await foreach (var p in Stream(new ChatAsk(turns), cancel)) yield return p.Text;
        }

        public async IAsyncEnumerable<ChatPart> Stream(ChatAsk ask, [EnumeratorCancellation] CancellationToken cancel)
        {
            lock (Asks) Asks.Add(ask);
            await Task.Delay(1, cancel);
            if (Compacting(ask))
            {
                await Gate.WaitAsync(cancel);
                yield return new ChatPart(Summary, false);
                yield break;
            }
            if (Ask(++Questions, ask) is { } e) throw e;
            yield return new ChatPart("好。", false);
        }
    }

    private static ModelEngineException SLH2LocalTooLong() =>
        new("ENGINE_HTTP", "400") { Said = "{\"error\":{\"code\":400,\"message\":\"the request exceeds the available context size, try increasing it\",\"type\":\"exceed_context_size_error\"}}" };

    /// <summary>A conversation of <paramref name="rounds"/> questions and answers of <paramref name="chars"/> characters each, opened.</summary>
    private static void SLH2Open(HomeChatViewModel vm, int rounds, int chars)
    {
        var turns = new List<ChatTurn>();
        for (int i = 0; i < rounds; i++)
        {
            turns.Add(new ChatTurn("user", "問題" + i + new string('問', Math.Max(0, chars - 4))));
            turns.Add(new ChatTurn("assistant", "回答" + i + new string('答', Math.Max(0, chars - 4))));
        }
        True(vm.Open(new ChatConversation(Guid.NewGuid(), "長對話", DateTimeOffset.Now, turns)), "opened");
    }

    private static (HomeChatViewModel Vm, SLH2Model Model, string Folder) SLH2Local(string name)
    {
        ChatContext.Forget();
        string chat = NewDir(name);
        var model = new SLH2Model();
        var vm = new HomeChatViewModel(() => new S642Runtime(() => new ChatStart(model, null)), new ChatHistory(chat), chat);
        return (vm, model, chat);
    }

    private static void SLH2Send(HomeChatViewModel vm, string text)
    {
        True(vm.Send(text), "asked: " + text);
        Pump(() => !vm.Answering);
    }

    /// <summary>T907 (C3 A): characters per token learned from what the model said it read (the last 5, within 0.8-4), 1.5 before any;
    /// what a request makes the model read; a cloud answer's usage carries the characters that were sent.</summary>
    private static void T907ContextEstimate()
    {
        ChatContext.Forget();
        Eq(ChatContext.Fallback, ChatContext.Ratio("m"), "1.5 before any answer");
        Eq(667, ChatContext.Tokens(1000, "m"), "1000 characters: about 667 tokens");
        ChatContext.Learn("m", 3000, 1000);
        Eq(3.0, ChatContext.Ratio("m"), "3 characters per token");
        ChatContext.Learn("m", 100, 1000);
        Eq((3.0 + ChatContext.MinRatio) / 2, ChatContext.Ratio("m"), "within 0.8 at least");
        for (int i = 0; i < 6; i++) ChatContext.Learn("m", 9000, 1000);
        Eq(ChatContext.MaxRatio, ChatContext.Ratio("m"), "the last 5 only, at most 4");
        ChatContext.Learn("m", 0, 10);
        ChatContext.Learn("m", 10, 0);
        Eq(ChatContext.MaxRatio, ChatContext.Ratio("m"), "nothing learned from nothing");
        Eq(ChatContext.Fallback, ChatContext.Ratio("other"), "each model its own");
        var body = ChatModelClient.Request(new ChatAsk([new ChatTurn("user", "你好")]) { Tools = new JsonArray { new JsonObject { ["type"] = "function" } } }, null);
        int chars = ChatContext.Chars(body);
        True(chars > "你好".Length + ChatModelClient.ToolPrompt.Length - 1, "the system words, the question and the tools: " + chars);
        int tools = new JsonArray { new JsonObject { ["type"] = "function" } }.ToJsonString().Length;
        Eq((int)Math.Ceiling("你好".Length + ChatModelClient.ToolPrompt.Length + tools * ChatContext.JsonShare), chars, "the tools' JSON as 0.4 of its characters");

        // a cloud answer: its usage carries what was sent
        const string answer = "data: {\"choices\":[{\"delta\":{\"content\":\"好\"}}]}\n\ndata: {\"choices\":[],\"usage\":{\"prompt_tokens\":40,\"completion_tokens\":1}}\n\ndata: [DONE]\n\n";
        using var web = new WebAccess(new S648Handler((_, _) => S648Answer(200, answer, "text/event-stream")));
        var cloud = new ChatModelClient(web, new Uri("https://api.example.com/v1/chat/completions"), "gpt-test", "sk-test-FAKE-KEY-0001");
        var ask = new ChatAsk([new ChatTurn("user", "你好")]);
        ChatUsage? usage = null;
        Task.Run(async () => { await foreach (var p in cloud.Stream(ask, CancellationToken.None)) usage ??= p.Usage; }).GetAwaiter().GetResult();
        True(usage is { Prompt: 40 } u && u.Sent == ChatContext.Chars(ChatModelClient.Request(ask, "gpt-test")), "usage with the characters sent: " + usage);
    }

    /// <summary>T908 (C1, C9, C10 A): a local model's conversation about to be longer than 75% of its context is written short first
    /// (the last 2 rounds as they are), marked as Leaf Chat's own; then the question is asked with the summary. Turned off: as before.</summary>
    private static void T908AutoCompact()
    {
        var (vm, model, chat) = SLH2Local("slh2-auto");
        try
        {
            True(vm.Prefs.AutoCompact, "on by default");
            SLH2Open(vm, 4, 1500);              // 12,000 characters: more than 75% of 8192 tokens at 1.5 characters a token
            SLH2Send(vm, "下一題");
            True(model.Asks.Count == 2 && SLH2Model.Compacting(model.Asks[0]) && !SLH2Model.Compacting(model.Asks[1]), "written short, then asked: " + model.Asks.Count);
            True(model.Asks[1].Turns[0].Text.StartsWith("chat.compact.intro", StringComparison.Ordinal) && model.Asks[1].Turns[^1].Text == "下一題", "asked with the summary");
            True(vm.Summary is { Auto: true, Text: "前情摘要。", Turns: 6 }, "the summary stands for the first 6 turns, Leaf Chat's own: " + vm.Summary);
            True(vm.Lines[^1].Text == "好。" && vm.Lines[^1].Waiting.Length == 0 && vm.Lines[^1].ContextNote.Length == 0, "answered: " + vm.Lines[^1].Text);
            Pump(() => Directory.GetFiles(chat, "*.json").Any(f => S643Json(f)?["summary"]?["auto"]?.GetValue<bool>() == true));
            // the next question: not written short again (the summary is enough)
            model.Asks.Clear();
            SLH2Send(vm, "再一題");
            True(model.Asks.Count == 1 && !SLH2Model.Compacting(model.Asks[0]), "not again: " + model.Asks.Count);

            // turned off: as before (nothing written short)
            vm.New();
            vm.Prefs.AutoCompact = false;
            SLH2Open(vm, 4, 1500);
            model.Asks.Clear();
            SLH2Send(vm, "下一題");
            True(model.Asks.Count == 1 && !SLH2Model.Compacting(model.Asks[0]) && vm.Summary is null, "off: not written short");
            // a short conversation: nothing either
            vm.New();
            vm.Prefs.AutoCompact = true;
            SLH2Open(vm, 3, 20);
            model.Asks.Clear();
            SLH2Send(vm, "短的");
            True(model.Asks.Count == 1 && vm.Summary is null, "short: not written short");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T909 (C2, C4, C5 A): a cloud model's long conversation is not written short by itself (no other request): the answer says so,
    /// with 壓縮; pressed, then it is. The cloud model's own context length is used. A cloud model that says it is too long: said, with
    /// 壓縮, nothing sent again.</summary>
    private static void T909CloudContext()
    {
        ChatContext.Forget();
        string chat = NewDir("slh2-cloud");
        var model = new SLH2Model();
        int code = 200;
        string said = "{}";
        var cloud = new S648Handler((u, body) => code != 200 ? S648Answer(code, said, "application/json")
            : S648Answer(200, "data: {\"choices\":[{\"delta\":{\"content\":\"" + (body.Contains("chat.compact.ask", StringComparison.Ordinal) ? "雲端摘要" : "雲端答案") + "\"}}]}\n\ndata: [DONE]\n\n", "text/event-stream"));
        var vm = new HomeChatViewModel(() => new S642Runtime(() => new ChatStart(model, null)), new ChatHistory(chat), chat) { MakeWeb = _ => new WebAccess(cloud) };
        try
        {
            Wait(vm.AllowNetwork(true));
            var c = new CloudModel("t1", "測試雲", "https://api.example.com/v1", "gpt-test") { Context = ChatContext.CloudMin };
            Eq(null, S647Get(vm.SaveCloud(c, "sk-test-FAKE-KEY-0001")), "saved");
            Eq(ChatContext.CloudMin, vm.Network.Clouds[0].Context, "its context kept");
            vm.Prefs.Model = c.ModelId;
            vm.AgreeCloud();
            SLH2Open(vm, 4, 800);               // 6,400 characters: more than 75% of 4,000 tokens, not of 8192
            vm.AgreeCloud();
            SLH2Send(vm, "下一題");
            True(cloud.Seen.Count == 1 && !cloud.Seen[0].Body.Contains("chat.compact.ask", StringComparison.Ordinal), "one request, not written short: " + cloud.Seen.Count);
            True(vm.Lines[^1].Text == "雲端答案" && vm.Lines[^1].ContextNote.Contains("chat.context.full.cloud", StringComparison.Ordinal) && vm.Lines[^1].ContextCompact,
                "the answer says it is long, with 壓縮: " + vm.Lines[^1].ContextNote);
            True(model.Asks.Count == 0, "the local model never asked");
            Eq("chat.compact.done", S647Get(vm.Compact()), "壓縮 pressed");
            True(cloud.Seen.Count == 2 && cloud.Seen[1].Body.Contains("chat.compact.ask", StringComparison.Ordinal) && vm.Summary is { Auto: false }, "then written short (by the person)");

            // too long: said, with 壓縮, not asked again
            code = 400;
            said = "{\"error\":{\"message\":\"This model's maximum context length is 4000 tokens.\",\"code\":\"context_length_exceeded\"}}";
            int seen = cloud.Seen.Count;
            SLH2Send(vm, "還有一題");
            True(cloud.Seen.Count == seen + 1, "asked once: " + (cloud.Seen.Count - seen));
            True(vm.Lines[^1].Problem == "cloud" && vm.Lines[^1].Detail.Contains("chat.context.toolong", StringComparison.Ordinal), "too long: " + vm.Lines[^1].Detail);
            Pump(() => vm.Lines[^1].ContextNote.Length > 0);
            True(vm.Lines[^1].ContextNote.Contains("chat.context.toolong.cloud", StringComparison.Ordinal), "with 壓縮: " + vm.Lines[^1].ContextNote);
            // another 400: as before
            said = "{\"error\":{\"message\":\"bad request\"}}";
            SLH2Send(vm, "別的錯");
            True(vm.Lines[^1].Detail.Contains("chat.web.http", StringComparison.Ordinal) && !vm.Lines[^1].Detail.Contains("chat.context", StringComparison.Ordinal), "another 400: " + vm.Lines[^1].Detail);
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T910 (C5 A): a local model that says it is too long before it said anything: written short, asked once more; still too long:
    /// it stops and says so (written short once); another 400 is not written short.</summary>
    private static void T910TooLongAgain()
    {
        var (vm, model, _) = SLH2Local("slh2-toolong");
        try
        {
            SLH2Open(vm, 3, 30);
            model.Ask = (n, _) => n == 1 ? SLH2LocalTooLong() : null;
            SLH2Send(vm, "下一題");
            True(model.Asks.Count == 3 && !SLH2Model.Compacting(model.Asks[0]) && SLH2Model.Compacting(model.Asks[1]) && !SLH2Model.Compacting(model.Asks[2]),
                "too long, written short, asked again: " + model.Asks.Count);
            True(vm.Lines[^1].Text == "好。" && vm.Lines[^1].Problem is null && vm.Summary is { Auto: true }, "answered: " + vm.Lines[^1].Text + vm.Lines[^1].Detail);
            True(model.Asks[2].Turns[0].Text.StartsWith("chat.compact.intro", StringComparison.Ordinal), "asked with the summary");

            vm.New();
            SLH2Open(vm, 3, 30);
            model.Asks.Clear();
            model.Ask = (_, _) => SLH2LocalTooLong();
            SLH2Send(vm, "下一題");
            Eq(1, model.Asks.Count(SLH2Model.Compacting), "written short once");
            True(vm.Lines[^1].Problem == "engine" && vm.Lines[^1].Detail.Contains("chat.context.stilltoolong", StringComparison.Ordinal), "still too long: it stops: " + vm.Lines[^1].Detail);

            vm.New();
            SLH2Open(vm, 3, 30);
            model.Asks.Clear();
            model.Ask = (_, _) => new ModelEngineException("ENGINE_HTTP", "400") { Said = "{\"error\":\"bad grammar\"}" };
            SLH2Send(vm, "下一題");
            True(model.Asks.Count == 1 && vm.Summary is null && vm.Lines[^1].Problem == "engine" && !vm.Lines[^1].Detail.Contains("chat.context", StringComparison.Ordinal),
                "another 400: as before: " + vm.Lines[^1].Detail);
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T911 (C5 A): what says too long (llama.cpp, OpenAI-compatible services), and only the first 4 KB of a refused answer is read.</summary>
    private static void T911TooLongSigns()
    {
        foreach (string s in new[] { "exceed_context_size_error", "the request exceeds the available context size", "\"code\":\"context_length_exceeded\"",
            "This model's maximum context length is 8192 tokens", "prompt is too long: 200000 tokens" })
            True(ChatContext.TooLong(s), "too long: " + s);
        foreach (string s in new[] { "", "bad request", "{\"error\":\"invalid json\"}", "rate limit" }) True(!ChatContext.TooLong(s), "not: " + s);
        True(!ChatContext.TooLong(new WebProblem("chat.web.http", "500") { Said = "context_length_exceeded" }), "a 500 is not");
        True(!ChatContext.TooLong(new ModelEngineException("ENGINE_HTTP", "503") { Said = "exceeds the available context size" }), "a 503 is not");

        Exception? Fail(string body)
        {
            using var web = new WebAccess(new S648Handler((_, _) => S648Answer(400, body, "application/json")));
            var cloud = new ChatModelClient(web, new Uri("https://api.example.com/v1/chat/completions"), "gpt-test", null);
            try { Task.Run(async () => { await foreach (var _ in cloud.Stream(new ChatAsk([new ChatTurn("user", "x")]), CancellationToken.None)) { } }).GetAwaiter().GetResult(); }
            catch (Exception e) { return e; }
            return null;
        }
        var early = Fail("{\"error\":{\"code\":\"context_length_exceeded\"}}" + new string(' ', 10_000));
        True(early is WebProblem { Said.Length: ChatContext.ErrorRead } w && ChatContext.TooLong(w), "the first 4 KB: " + (early as WebProblem)?.Said.Length);
        var late = Fail(new string(' ', 5000) + "context_length_exceeded");
        True(late is WebProblem { Said.Length: ChatContext.ErrorRead } l && !ChatContext.TooLong(l), "after 4 KB: not read");
        // the local model too
        var local = new ChatModelClient("http://127.0.0.1:9", new S648Handler((_, _) => S648Answer(400, "{\"type\":\"exceed_context_size_error\"}", "application/json")));
        Exception? refused = null;
        try { Task.Run(async () => { await foreach (var _ in local.Stream(new ChatAsk([new ChatTurn("user", "x")]), CancellationToken.None)) { } }).GetAwaiter().GetResult(); }
        catch (Exception e) { refused = e; }
        True(refused is ModelEngineException { Detail: "400" } m && ChatContext.TooLong(m), "llama.cpp's 400 too long: " + refused);
    }

    /// <summary>T912 (C6 A): a result longer than 4000 characters goes as its start and its end with how much was left out; JSON stays JSON;
    /// through Leaf Chat the model gets the short one, the card all of it.</summary>
    private static void T912HeadTail()
    {
        string plain = "開頭" + new string('中', 9000) + "結尾";
        string cut = ChatContext.HeadTail(plain);
        True(cut.Length < ChatContext.Long + 40 && cut.StartsWith("開頭", StringComparison.Ordinal) && cut.EndsWith("結尾", StringComparison.Ordinal), "start and end: " + cut.Length);
        True(cut.Contains(string.Format(System.Globalization.CultureInfo.InvariantCulture, ChatContext.Skipped, plain.Length - ChatContext.Head - ChatContext.Tail), StringComparison.Ordinal), "how much was left out");
        Eq("短的", ChatContext.HeadTail("短的"), "a short one as it is");
        string json = ChatToolCatalog.Result(new JsonObject { ["status"] = "succeeded", ["output"] = new JsonObject { ["text"] = "前" + new string('文', 6500) + "後", ["n"] = 3 } });
        string shortJson = ChatContext.HeadTail(json);
        True(shortJson.StartsWith(json[..json.IndexOf('{')], StringComparison.Ordinal), "its first line kept");
        var parsed = JsonNode.Parse(shortJson[shortJson.IndexOf('{')..]);
        True(parsed?["status"]?.GetValue<string>() == "succeeded" && parsed["output"]?["n"]?.GetValue<int>() == 3, "still JSON: " + shortJson[..80]);
        string text = parsed!["output"]!["text"]!.GetValue<string>();
        True(shortJson.Length <= ChatContext.Long + 80 && text.StartsWith('前') && text.EndsWith('後') && text.Contains("〔中間省略", StringComparison.Ordinal), "its long text cut: " + shortJson.Length);
        string pair = "𠀀" + new string('a', 5000) + "𠀀";
        True(ChatContext.Cut(pair, 10).All(ch => !char.IsSurrogate(ch)) || ChatContext.Cut(pair, 10).Count(char.IsHighSurrogate) == ChatContext.Cut(pair, 10).Count(char.IsLowSurrogate), "never half a character");

        // through Leaf Chat
        string chat = NewDir("slh2-headtail");
        var model = new S643Model { Wait = 1 };
        var tools = new S645Tools { Answer = (_, _) => new JsonObject { ["status"] = "succeeded", ["output"] = new JsonObject { ["text"] = "前" + new string('文', 7000) + "後" } } };
        var vm = new HomeChatViewModel(() => new S642Runtime(() => new ChatStart(model, null)), new ChatHistory(chat), chat) { Tools = tools };
        try
        {
            S651Ask(vm, "列出專案", c => c == 1 ? new(("project_list", "{}")) : S651None, model);
            string sent = (string)model.Asks[^1].Exchange.Last(m => (string?)m["role"] == "tool")["content"]!;
            True(sent.Contains("〔中間省略", StringComparison.Ordinal) && sent.Length <= ChatContext.Long + 200, "the model gets the start and end: " + sent.Length);
            var card = vm.Lines.Last(l => l.Role == "tool");
            True(card.ToolOutput.Length == 0 || !card.ToolOutput.Contains("〔中間省略", StringComparison.Ordinal), "the card is not cut");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T913 (C7 A): the calls and results of one answer at most its budget: the earlier results shortened, the last round's kept.</summary>
    private static void T913ExchangeBudget()
    {
        var exchange = new List<JsonObject>();
        for (int r = 0; r < 3; r++)
        {
            exchange.Add(new JsonObject { ["role"] = "assistant", ["content"] = "", ["tool_calls"] = new JsonArray { new JsonObject { ["id"] = "c" + r, ["type"] = "function", ["function"] = new JsonObject { ["name"] = "project_list", ["arguments"] = "{}" } } } });
            exchange.Add(new JsonObject { ["role"] = "tool", ["tool_call_id"] = "c" + r, ["content"] = "結果" + r + new string('字', 3000) });
        }
        var ask = new ChatAsk([new ChatTurn("user", "查")]) { Exchange = exchange, ExchangeBudget = 6000 };
        var sent = ChatModelClient.Request(ask, null)["messages"]!.AsArray().OfType<JsonObject>().Where(m => (string?)m["role"] == "tool").Select(m => (string)m["content"]!).ToList();
        True(sent.Count == 3, "every result has its message");
        True(sent[0].EndsWith(ChatContext.Shortened, StringComparison.Ordinal) && sent[1].EndsWith(ChatContext.Shortened, StringComparison.Ordinal) && sent[0].Length < ChatContext.Earlier + 30,
            "the earlier ones shortened: " + sent[0].Length);
        True(sent[2].StartsWith("結果2", StringComparison.Ordinal) && sent[2].Length > 3000, "the last round's kept");
        var plain = ChatModelClient.Request(ask with { ExchangeBudget = 0 }, null)["messages"]!.AsArray().OfType<JsonObject>().Where(m => (string?)m["role"] == "tool").Select(m => (string)m["content"]!).ToList();
        True(plain.All(s => !s.EndsWith(ChatContext.Shortened, StringComparison.Ordinal)), "no budget: as before (24,000 characters)");
    }

    /// <summary>T914 (C8 A): the questions left out by the 20 earlier questions (or 16,000 characters) are said under the answer, with 壓縮.</summary>
    private static void T914Dropped()
    {
        var turns = new List<ChatTurn>();
        for (int i = 0; i < 25; i++) turns.AddRange([new ChatTurn("user", "問" + i), new ChatTurn("assistant", "答" + i)]);
        turns.Add(new ChatTurn("user", "現在"));
        ChatModelClient.KeptTurns(new ChatAsk(turns, HistoryTurns: 20), out int dropped);
        Eq(5, dropped, "26 questions, 21 sent");
        ChatModelClient.KeptTurns(new ChatAsk(turns), out int all);
        Eq(0, all, "all of them: none left out");

        var (vm, model, _) = SLH2Local("slh2-dropped");
        try
        {
            vm.Prefs.AutoCompact = false;
            True(vm.Open(new ChatConversation(Guid.NewGuid(), "很多輪", DateTimeOffset.Now, turns[..^1])), "opened");
            SLH2Send(vm, "現在");
            True(vm.Lines[^1].Text == "好。" && vm.Lines[^1].ContextNote.Contains("chat.context.dropped", StringComparison.Ordinal) && vm.Lines[^1].ContextCompact,
                "said under the answer, with 壓縮: " + vm.Lines[^1].ContextNote);
            vm.New();
            SLH2Open(vm, 3, 10);
            SLH2Send(vm, "短");
            Eq("", vm.Lines[^1].ContextNote, "nothing left out: nothing said");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T915 (C4, C9, C10 A): what is kept: the summary's "auto" only when it is (old files read as before), a cloud model's context
    /// (clamped), the setting (on by default).</summary>
    private static void T915ContextKept()
    {
        string chat = NewDir("slh2-kept");
        var history = new ChatHistory(chat);
        var turns = new List<ChatTurn> { new("user", "一"), new("assistant", "二"), new("user", "三"), new("assistant", "四") };
        var auto = new ChatConversation(Guid.NewGuid(), "自動", DateTimeOffset.Now, turns, Summary: new ChatSummary("摘要", 2) { Auto = true });
        var mine = new ChatConversation(Guid.NewGuid(), "手動", DateTimeOffset.Now, turns, Summary: new ChatSummary("摘要", 2));
        history.Save(auto);
        history.Save(mine);
        True(history.Load(auto.Id)?.Summary is { Auto: true, Turns: 2 }, "auto kept");
        True(history.Load(mine.Id)?.Summary is { Auto: false, Turns: 2 }, "pressed: not auto");
        string mineFile = Directory.GetFiles(chat, "*.json").Single(f => File.ReadAllText(f).Contains("手動", StringComparison.Ordinal));
        True(S643Json(mineFile)?["summary"] is JsonObject s && !s.ContainsKey("auto"), "no auto field when it is not");

        var n = new ChatNetwork();
        n.Clouds.Add(new CloudModel("a", "A", "https://api.example.com/v1", "m") { Context = 128_000 });
        n.Clouds.Add(new CloudModel("b", "B", "https://api.example.com/v1", "m"));
        string json = n.ToJson().ToJsonString();
        Directory.CreateDirectory(Path.Combine(chat, "net"));
        True(ChatNetwork.Write(Path.Combine(chat, "net"), json), "written");
        var read = ChatNetwork.Load(Path.Combine(chat, "net"));
        True(read.Clouds is [{ Context: 128_000 }, { Context: ChatContext.CloudDefault }], "contexts kept: " + string.Join(",", read.Clouds.Select(c => c.Context)));
        True(ChatNetwork.Write(Path.Combine(chat, "net"), json.Replace("128000", "5", StringComparison.Ordinal)), "written");
        Eq(ChatContext.CloudMin, ChatNetwork.Load(Path.Combine(chat, "net")).Clouds[0].Context, "clamped");

        True(new ChatPrefs().AutoCompact, "on by default");
        var off = new ChatPrefs { AutoCompact = false };
        True(!ChatPrefs.Parse(off.ToJson()).AutoCompact && ChatPrefs.Parse(new ChatPrefs().ToJson()).AutoCompact, "kept as set");
        var copy = new ChatPrefs();
        copy.CopyFrom(off);
        True(!copy.AutoCompact, "a backup's settings carry it");
    }

    /// <summary>T916 (C1 A): 停止 while it is being written short: it stops at once, nothing of the conversation changed.</summary>
    private static void T916StopWhileCompacting()
    {
        var (vm, model, _) = SLH2Local("slh2-stop");
        var gate = new TaskCompletionSource();
        model.Gate = gate.Task;
        try
        {
            SLH2Open(vm, 4, 1500);
            int lines = vm.Lines.Count;
            True(vm.Send("下一題"), "asked");
            Pump(() => vm.Lines[^1].Waiting.Contains("chat.context.compacting", StringComparison.Ordinal));
            True(vm.Lines[^1].Streaming, "the answer says it is written short first");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            vm.Stop();
            Pump(() => !vm.Answering);
            True(clock.Elapsed < TimeSpan.FromSeconds(3), "stopped at once: " + clock.Elapsed);
            True(vm.Summary is null && model.Asks.Count == 1 && SLH2Model.Compacting(model.Asks[0]), "nothing written short, the question not asked");
            True(vm.Lines.Count >= lines + 1 && vm.Lines[^1].Waiting.Length == 0, "safe again");
            gate.SetResult();
        }
        finally { vm.Dispose(); }
    }
}
