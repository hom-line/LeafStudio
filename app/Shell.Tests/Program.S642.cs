using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;
using DuplexScanPDF.Translate;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.42 T513-T518 (spec _handoff/S6_42_CHAT_IN_STUDIO_SPEC_zh_TW.md, Z1-Z7 A): Leaf Chat on the home page, with a fake model.</summary>
internal static partial class Program
{
    private sealed class S642Model : IChatModel
    {
        public Func<int, string?> Part = i => i < 20 ? "字" + i : null;
        public int Wait = 25;
        public List<IReadOnlyList<ChatTurn>> Asked = [];

        public async IAsyncEnumerable<string> Answer(IReadOnlyList<ChatTurn> turns, [EnumeratorCancellation] CancellationToken cancel)
        {
            Asked.Add(turns);
            for (int i = 0; Part(i) is { } part; i++)
            {
                await Task.Delay(Wait, cancel);
                yield return part;
            }
        }
    }

    private sealed class S642Runtime(Func<ChatStart> start) : IChatRuntime
    {
        public int Starts, Disposed;
        public Task<ChatStart> Start(CancellationToken cancel) { Starts++; return Task.FromResult(start()); }
        public void Dispose() => Disposed++;
    }

    private static (Window Window, ShellViewModel Vm, ShellView View) S642Open(string chat, Func<IChatRuntime?> runtime)
    {
        var s = Services(NotesEnv([], out _), NewDir("s642-shell"));
        var opened = Open(new ShellServices
        {
            Records = s.Records, OpenInSystem = s.OpenInSystem, Notes = s.Notes, Camera = s.Camera, RestoreCameraTempRoot = s.RestoreCameraTempRoot, Settings = s.Settings,
            LocateAlgo = s.LocateAlgo, AlgoSessionBase = s.AlgoSessionBase, AlgoStartDelay = null, HandwritingUserData = s.HandwritingUserData, CreateNotes = s.CreateNotes,
            EngineStatus = s.EngineStatus, TempRoot = NewDir("s642-temp"), ChatData = chat, ChatRuntime = _ => runtime(),
            ChatModels = NewDir("s642-models"),
        });
        // S6.50 (agy650 #14): a fake recognizer in every chat test: 設定 → 一般 never asks Windows' own (tests that need it set their own)
        opened.Vm.HomeChat.Dictation = new S650Dictation();
        return opened;
    }

    private static void S642Say(ShellView view, string text)
    {
        Named<TextBox>(view, HN.Input).Text = text;
        Named<Button>(view, HN.Send).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static string S642Line(ShellView view, int i) =>
        ((SelectableTextBlock)((StackPanel)Named<Border>(view, HN.Line(i)).Child!).Children[1]).Text ?? "";


    /// <summary>T513 (Z1, Z2, Z6 A): the bar on the home page; the answer comes in steps and the window does not wait for it; the cards
    /// become one row; the conversation is saved in the chat folder only.</summary>
    private static void T513HomeChat()
    {
        string chat = NewDir("s642-chat");
        var model = new S642Model();
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            True(Named<ScrollViewer>(view, HN.Cards).IsVisible && !Named<Grid>(view, HN.Conversation).IsVisible, "no conversation: the usual home page");
            True(S621Has(view, "Card_" + ShellViewModel.ProjectsKey), "its cards are there");
            Eq(0, runtime.Starts, "the model is not started before it is needed");

            double longest = 0;
            S642Say(view, "你好，Leaf");
            Eq("", Named<TextBox>(view, HN.Input).Text, "the box is emptied");
            True(Named<Button>(view, HN.Stop).IsVisible && !Named<Button>(view, HN.Send).IsVisible, "停止 while it answers");
            var parts = new HashSet<string>();
            for (var limit = Stopwatch.StartNew(); vm.HomeChat.Answering;)
            {
                var one = Stopwatch.StartNew();
                Pump(() => true);
                longest = Math.Max(longest, one.Elapsed.TotalSeconds);
                if (S621Has(view, HN.Line(1))) parts.Add(S642Line(view, 1));
                True(limit.Elapsed.TotalSeconds < 30, "in time");
            }
            Pump(() => !vm.HomeChat.Answering);
            string whole = string.Concat(Enumerable.Range(0, 20).Select(i => "字" + i));
            Pump(() => S642Line(view, 1) == whole);
            True(parts.Count >= 3, "the answer showed in steps: " + parts.Count);
            Console.WriteLine($"  note: T513 longest pause {longest:0.000}s");
            True(longest < 1.5, "the window stays responsive");
            Eq("你好，Leaf", S642Line(view, 0), "what the person said");
            True(!Named<ScrollViewer>(view, HN.Cards).IsVisible && Named<Grid>(view, HN.Conversation).IsVisible && S621Has(view, "Compact_" + ShellViewModel.ProjectsKey),
                "a conversation: the cards are one row above it");
            True(model.Asked.Count == 1 && model.Asked[0].Count == 1 && model.Asked[0][0] == new ChatTurn("user", "你好，Leaf"), "the model got the turn");

            Pump(() => Directory.GetFiles(chat, "*.json").Length == 1);
            var saved = JsonNode.Parse(File.ReadAllText(Directory.GetFiles(chat, "*.json")[0]))!;
            True((string?)saved["schema"] == ChatHistory.Schema && saved["turns"]!.AsArray().Count == 2 && (string?)saved["turns"]![1]!["text"] == whole, "saved: " + saved.ToJsonString());
            Eq("你好，Leaf", (string?)saved["title"], "its title is what the person said first");

            // a second turn: the model gets the earlier ones too, and is started once only
            S642Say(view, "再說一次");
            Pump(() => !vm.HomeChat.Answering && vm.HomeChat.Lines.Count == 4);
            True(model.Asked.Count == 2 && model.Asked[1].Count == 3 && runtime.Starts == 2, "the earlier turns go with it (the runtime is asked each time; the real one starts once)");
        }
        finally { Close(window, vm); }
        Eq(1, runtime.Disposed, "the runtime ends with the window");
    }

    /// <summary>T514: 停止 keeps what came, says it stopped, and the next question can be asked.</summary>
    private static void T514HomeChatStop()
    {
        string chat = NewDir("s642-chat");
        var model = new S642Model { Part = i => "段" + i, Wait = 20 };
        var (window, vm, view) = S642Open(chat, () => new S642Runtime(() => new ChatStart(model, null)));
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            S642Say(view, "說個不停");
            Pump(() => vm.HomeChat.Lines.Count == 2 && vm.HomeChat.Lines[1].Text.Length > 10);
            Named<Button>(view, HN.Stop).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => !vm.HomeChat.Answering);
            var line = vm.HomeChat.Lines[1];
            True(line.Stopped && line.Text.StartsWith("段0段1", StringComparison.Ordinal), "what came is kept");
            True(S642Line(view, 1).EndsWith(vm.T("chat.home.stopped"), StringComparison.Ordinal), "it says it stopped");
            True(Named<Button>(view, HN.Send).IsVisible, "送出 again");
            Pump(() => Directory.GetFiles(chat, "*.json").Length == 1 && File.ReadAllText(Directory.GetFiles(chat, "*.json")[0]).Contains("段0段1", StringComparison.Ordinal));
        }
        finally { Close(window, vm); }
    }

    /// <summary>T515 (Z3 A): no runtime, or no model: the line says why; the window goes on.</summary>
    private static void T515HomeChatProblems()
    {
        string chat = NewDir("s642-chat");
        int n = 0;
        var (window, vm, view) = S642Open(chat, () => n++ == 0 ? null : new S642Runtime(() => new ChatStart(null, "model", "size")));
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            S642Say(view, "在嗎");
            Pump(() => !vm.HomeChat.Answering && vm.HomeChat.Lines.Count == 2);
            Eq(vm.T("chat.home.problem.runtime"), S642Line(view, 1), "no runtime");
            S642Say(view, "現在呢");
            Pump(() => !vm.HomeChat.Answering && vm.HomeChat.Lines.Count == 4);
            Eq(vm.T("chat.home.problem.model") + " (size)", S642Line(view, 3), "the model is not the registered one");
            Pump(() => Directory.GetFiles(chat, "*.json").Length == 1 && vm.HomeChat.Saving.IsCompleted);          // R3 check (user: 「Both can change」): written at send too (R4a); the last save first
            var turns = JsonNode.Parse(File.ReadAllText(Directory.GetFiles(chat, "*.json")[0]))!["turns"]!.AsArray();
            True(turns.Count == 2 && turns.All(t => (string?)t!["role"] == "user"), "only what the person said is kept");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T516 (Z1, Z6 A): back to the conversation from another page; 新對話; 對話紀錄 opens a saved one.</summary>
    private static void T516HomeChatHistory()
    {
        string chat = NewDir("s642-chat");
        var model = new S642Model { Part = i => i < 2 ? "答" + i : null, Wait = 1 };
        var (window, vm, view) = S642Open(chat, () => new S642Runtime(() => new ChatStart(model, null)));
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            S642Say(view, "第一段對話");
            Pump(() => !vm.HomeChat.Answering && Directory.GetFiles(chat, "*.json").Length == 1);
            True(!Named<Button>(view, HN.Return).IsVisible, "no button on the home page itself");
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => Named<Button>(view, HN.Return).IsVisible);
            Named<Button>(view, HN.Return).Command!.Execute(ShellViewModel.Home);
            Pump(() => vm.CurrentKey == ShellViewModel.Home && S621Has(view, HN.Line(1)));
            Eq("答0答1", S642Line(view, 1), "the conversation is still there");

            Named<Button>(view, HN.New).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => Named<ScrollViewer>(view, HN.Cards).IsVisible);
            True(vm.HomeChat.Lines.Count == 0, "新對話: empty");
            S642Say(view, "第二段");
            Pump(() => !vm.HomeChat.Answering && Directory.GetFiles(chat, "*.json").Length == 2);

            Named<Button>(view, HN.History).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => Named<StackPanel>(view, HN.HistoryList).IsVisible && S621Has(view, HN.Saved(1)));
            True(((string)Named<Button>(view, HN.Saved(0)).Content!).StartsWith("第二段", StringComparison.Ordinal), "the newest first");
            Named<Button>(view, HN.Saved(1)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => vm.HomeChat.Lines.Count == 2 && vm.HomeChat.Lines[0].Text == "第一段對話");
            Pump(() => S642Line(view, 1) == "答0答1");
            True(!Named<StackPanel>(view, HN.HistoryList).IsVisible, "the list closes");
            S642Say(view, "接著問");
            Pump(() => !vm.HomeChat.Answering && vm.HomeChat.Lines.Count == 4);
            Pump(() => Directory.GetFiles(chat, "*.json").Length == 2 && Directory.GetFiles(chat, "*.json").Any(f => File.ReadAllText(f).Contains("接著問", StringComparison.Ordinal)));
            True(Directory.GetFiles(chat).All(f => f.EndsWith(".json", StringComparison.Ordinal)), "nothing else in the folder");
        }
        finally { Close(window, vm); }
    }

    private sealed class S642Http(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public string Body = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            Body = await request.Content!.ReadAsStringAsync(cancel);
            return answer(request, Body);
        }
    }

    /// <summary>T517 (Z3, Z7 A): the model client reads the stream, hides &lt;think&gt; also when a tag is split, sends the prompt and the
    /// newest turns, and talks to this computer only.</summary>
    private static void T517ChatModelClient()
    {
        string Event(string content) => "data: " + new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { ["content"] = content } }) }.ToJsonString() + "\n\n";
        string sse = Event("<th") + Event("ink>想一想</thi") + Event("nk>你") + "data: {not json}\n\n" + Event("好") + ": comment\n" + "data: [DONE]\n\n" + Event("不該出現");
        var http = new S642Http((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") });
        var client = new ChatModelClient("http://127.0.0.1:1/v1", http);
        var turns = new List<ChatTurn> { new("user", new string('舊', ChatModelClient.MaxHistoryChars)), new("assistant", "答"), new("user", "新問題") };
        var got = new List<string>();
        Task.Run(async () => { await foreach (string p in client.Answer(turns, CancellationToken.None)) got.Add(p); }).GetAwaiter().GetResult();
        Eq("你好", string.Concat(got), "the answer, without the thinking");
        var body = JsonNode.Parse(http.Body)!;
        var messages = body["messages"]!.AsArray();
        True((bool?)body["stream"] == true && (string?)messages[0]!["role"] == "system" && (string?)messages[0]!["content"] == ChatModelClient.Prompt, "the prompt first");
        True(messages.Count == 3 && (string?)messages[1]!["content"] == "答" && (string?)messages[2]!["content"] == "新問題", "the newest turns only: " + messages.Count);
        True(((string?)messages[0]!["content"])!.Contains("還不能讀取", StringComparison.Ordinal), "it says it cannot act yet");

        var failing = new ChatModelClient("http://127.0.0.1:1/v1", new S642Http((_, _) => new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        try
        {
            Task.Run(async () => { await foreach (string _ in failing.Answer(turns, CancellationToken.None)) { } }).GetAwaiter().GetResult();
            True(false, "an error answer is an error");
        }
        catch (ModelEngineException e) { True(e.Code == "ENGINE_HTTP", e.Code); }
        foreach (string far in new[] { "http://example.com/v1", "http://10.0.0.1:1234/v1", "https://user@127.0.0.1/v1" })
        {
            try { _ = new ChatModelClient(far); True(false, "refused: " + far); }
            catch (ModelEngineException) { }
        }
        // agy S6.42 #8: an answer without end stops at MaxAnswerChars
        string endless = string.Concat(Enumerable.Repeat(Event(new string('長', 1000)), 150)) + "data: [DONE]\n\n";
        var many = new ChatModelClient("http://127.0.0.1:1/v1", new S642Http((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(endless, Encoding.UTF8, "text/event-stream") }));
        int length = 0;
        Task.Run(async () => { await foreach (string p in many.Answer(turns, CancellationToken.None)) length += p.Length; }).GetAwaiter().GetResult();
        Eq(ChatModelClient.MaxAnswerChars, length, "the answer is cut");
        // a conversation too long for one file keeps its newest turns
        var store = new ChatHistory(NewDir("s642-long"));
        var longTalk = new ChatConversation(Guid.NewGuid(), "長", DateTimeOffset.Now,
            [.. Enumerable.Range(0, 300).Select(i => new ChatTurn(i % 2 == 0 ? "user" : "assistant", i.ToString("000", System.Globalization.CultureInfo.InvariantCulture) + new string('字', 20_000)))]);
        True(store.Save(longTalk), "saved");
        var back = store.Load(longTalk.Id)!;
        True(back.Turns.Count is > 0 and < 300 && back.Turns[^1].Text.StartsWith("299", StringComparison.Ordinal), "the newest turns: " + back.Turns.Count);
        True(Directory.GetFiles(store.Folder).Length == 1, "no temporary file left");
        var filter = new ThinkFilter();
        Eq("a<b", filter.Pass("a<") + filter.Pass("b") + filter.End(), "a lone < is kept");
    }

    /// <summary>T518 (Z3 A): the runtime is used only when every file is the registered one; the arguments are fixed and local; no
    /// runtime is accepted before one is pinned.</summary>
    private static void T518LlamaRuntime()
    {
        string models = NewDir("s642-models"), cache = NewDir("s642-cache");
        string runtime = Path.Combine(models, "runtime"), chatModels = Path.Combine(models, "chat");
        Directory.CreateDirectory(runtime);
        Directory.CreateDirectory(chatModels);
        static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));
        byte[] exe = Encoding.ASCII.GetBytes("not really a program"), dll = Encoding.ASCII.GetBytes("ggml"), gguf = Encoding.ASCII.GetBytes("GGUF model");
        File.WriteAllBytes(Path.Combine(runtime, LlamaRuntime.Exe), exe);
        File.WriteAllBytes(Path.Combine(runtime, "ggml.dll"), dll);
        File.WriteAllBytes(Path.Combine(chatModels, "m.gguf"), gguf);
        byte[] manifest = Encoding.UTF8.GetBytes(new JsonObject { ["files"] = new JsonObject { [LlamaRuntime.Exe] = Sha(exe), ["ggml.dll"] = Sha(dll) } }.ToJsonString());
        File.WriteAllBytes(Path.Combine(runtime, LlamaRuntime.Manifest), manifest);
        var pins = new ChatRuntimePins(Sha(manifest), "m.gguf", Sha(gguf), gguf.Length);
        string? Why(ChatRuntimePins p) => new LlamaRuntime(models, cache, p).Check(CancellationToken.None) is { } s ? s.Problem + "/" + s.Detail : null;

        Eq(null, Why(pins), "every file is the registered one");
        True(File.Exists(Path.Combine(cache, "model-check.json")), "the model's check is remembered");
        Eq("runtime/", Why(pins with { ManifestSha256 = null }), "nothing pinned: no runtime");
        Eq("runtime/manifest", Why(pins with { ManifestSha256 = Sha(dll) }), "another manifest");
        File.WriteAllBytes(Path.Combine(runtime, "ggml.dll"), Encoding.ASCII.GetBytes("changed"));
        Eq("runtime/ggml.dll", Why(pins), "a changed library");
        File.WriteAllBytes(Path.Combine(runtime, "ggml.dll"), dll);
        // agy S6.42 #1: no file the manifest does not list (a DLL the program would load), no folder
        File.WriteAllBytes(Path.Combine(runtime, "version.dll"), dll);
        Eq("runtime/version.dll", Why(pins), "a library the manifest does not list");
        File.Delete(Path.Combine(runtime, "version.dll"));
        Directory.CreateDirectory(Path.Combine(runtime, "sub"));
        Eq("runtime/folder", Why(pins), "a folder in the runtime");
        Directory.Delete(Path.Combine(runtime, "sub"));
        Eq(null, Why(pins), "as before");
        Eq("model/size", Why(pins with { ModelSize = 1 }), "a model of another size");
        File.Delete(Path.Combine(cache, "model-check.json"));
        Eq("model/sha256", Why(pins with { ModelSha256 = Sha(dll) }), "another model");
        File.Delete(Path.Combine(chatModels, "m.gguf"));
        Eq("model/", Why(pins), "no model");

        var args = LlamaRuntime.Arguments(@"C:\m.gguf", 4321);
        True(args.SequenceEqual(["-m", @"C:\m.gguf", "--host", "127.0.0.1", "--port", "4321", "-c", "8192"]), "fixed arguments: " + string.Join(' ', args));
        // the pinned runtime: llama.cpp b13132 Vulkan (S6.44: the user changed the runtime and agreed to this new pin, 2026-12-10); this folder's list is another
        Eq("1cbfd5f25e0ee38506b391294546b7d5b7ca4c2d364d1d4838d49f2ac74e8914", ChatRuntimePins.Default.ManifestSha256, "the pinned list");
        var none = new LlamaRuntime(models, cache).Start(CancellationToken.None).GetAwaiter().GetResult();
        True(none.Model is null && none.Problem == "model", "no model (deleted above), another list: it says so and starts nothing");
        True(Directory.GetFiles(runtime).Length == 3, "nothing written in the runtime folder");
    }
}
