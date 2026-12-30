using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.HomeChat;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.49 (spec _handoff/S6_49_CANVAS_COMPARE_CLI_MCP_SPEC_zh_TW.md, W1-W10 A): Canvas, two models side by side and Beam, the CLI, MCP.
/// Nothing is run and no program is started: a fake command runner and an MCP server in memory. The real WebView2 is tools/smoke_canvas.py.</summary>
internal static partial class Program
{
    /// <summary>A runtime that gives the model of the side asked (ChatRuntimeOptions.Use: null = A, the conversation's model).</summary>
    private sealed class S649Runtime(Func<string?, IChatModel> model) : IChatRuntime
    {
        public readonly List<string?> Used = [];

        public Task<ChatStart> Start(CancellationToken cancel)
        {
            string? use = ChatRuntimeOptions.Use.Value;
            lock (Used) Used.Add(use);
            return Task.FromResult(new ChatStart(model(use), null));
        }

        public void Dispose() { }
    }

    /// <summary>A preview that remembers the pages (no web view).</summary>
    private sealed class S649Preview : ICanvasPreview
    {
        public readonly List<string> Pages = [];
        public Control View { get; } = new Border { Name = "S649Preview" };
        public event Action<string>? LinkClicked;
        public event Action<string>? Problem;
        public void Show(string page) => Pages.Add(page);
        public void Click(string url) => LinkClicked?.Invoke(url);
        public void Hang() => Problem?.Invoke("chat.canvas.hung");
        public int Disposed;
        public void Dispose() => Disposed++;
    }

    /// <summary>Commands are never run: what was asked, and an answer.</summary>
    private sealed class S649Runner : ICommandRunner
    {
        public readonly List<CommandRequest> Asked = [];
        public TaskCompletionSource? Hold;
        public Func<CommandRequest, CommandResult> Answer = r => new CommandResult(0, "", "");

        public async Task<CommandResult> Run(CommandRequest request, Action<string> output, CancellationToken cancel)
        {
            lock (Asked) Asked.Add(request);
            output("out:" + request.Command + "\n");
            if (Hold is { } hold)
            {
                var stopped = new TaskCompletionSource();
                using (cancel.Register(() => stopped.TrySetResult()))
                    if (await Task.WhenAny(hold.Task, stopped.Task) == stopped.Task) return new CommandResult(null, "chat.cli.stopped", "");
            }
            return Answer(request);
        }
    }

    /// <summary>An MCP server in memory: initialize, two pages of tools, tools/call; it first asks Leaf Studio for sampling (refused).</summary>
    private sealed class S649Mcp : IMcpTransport
    {
        private readonly Channel<string> _out = Channel.CreateUnbounded<string>();
        public readonly List<JsonObject> Got = [];
        public bool Disposed, NoTools, EndOnCall, Silent;
        public JsonNode? Error;
        public const string Data = "{\"名稱\":\"葉\\u003Cb>";

        public Task Send(string message, CancellationToken cancel)
        {
            var m = (JsonObject)JsonNode.Parse(message)!;
            lock (Got) Got.Add(m);
            if (Silent) return Task.CompletedTask;
            string? method = (string?)m["method"];
            var id = m["id"]?.DeepClone();
            void Reply(JsonObject result) => _out.Writer.TryWrite(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }.ToJsonString());
            switch (method)
            {
                case "initialize":
                    _out.Writer.TryWrite(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = 99, ["method"] = "sampling/createMessage", ["params"] = new JsonObject() }.ToJsonString());
                    _out.Writer.TryWrite("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/message\",\"params\":{}}");
                    Reply(new JsonObject
                    {
                        ["protocolVersion"] = McpClient.Protocol, ["serverInfo"] = new JsonObject { ["name"] = "fake" },
                        ["capabilities"] = NoTools ? new JsonObject() : new JsonObject { ["tools"] = new JsonObject() },
                    });
                    break;
                case "tools/list":
                    bool second = m["params"]?["cursor"] is not null;
                    var tools = second
                        ? new JsonArray(new JsonObject { ["name"] = "fail", ["description"] = "fails" }, new JsonObject { ["name"] = "big", ["inputSchema"] = new JsonObject { ["type"] = "array" } })
                        : new JsonArray(new JsonObject
                        {
                            ["name"] = "echo", ["description"] = "says it back",
                            ["inputSchema"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["text"] = new JsonObject { ["type"] = "string" } } },
                        }, new JsonObject { ["name"] = "echo" }, new JsonObject { ["description"] = "no name" });
                    var page = new JsonObject { ["tools"] = tools };
                    if (!second) page["nextCursor"] = "p2";
                    Reply(page);
                    break;
                case "tools/call":
                    if (EndOnCall) { _out.Writer.TryComplete(); break; }
                    if (Error is not null) { _out.Writer.TryWrite(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = Error.DeepClone() }.ToJsonString()); break; }
                    string name = (string)m["params"]!["name"]!;
                    string text = name == "big" ? new string('字', 20000) : "echo:" + m["params"]!["arguments"]?["text"];
                    if (name == "data") { Reply(new JsonObject { ["structuredContent"] = new JsonObject { ["名稱"] = "葉<b>" + new string('a', McpClient.MaxResultChars - 1 - Data.Length) + "😀" } }); break; }       // S6.51
                    Reply(new JsonObject
                    {
                        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }, new JsonObject { ["type"] = "image", ["data"] = "AAAA" }),
                        ["isError"] = name == "fail",
                    });
                    break;
            }
            return Task.CompletedTask;
        }

        public async Task<string?> Receive(CancellationToken cancel)
        {
            try { return await _out.Reader.ReadAsync(cancel).ConfigureAwait(false); }
            catch (ChannelClosedException) { return null; }
        }

        public string Errors => "fake ended";

        public ValueTask DisposeAsync()
        {
            Disposed = true;
            _out.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A task of the window's view model: the window's thread keeps running while it is waited for.</summary>
    private static T S649Done<T>(Task<T> task)
    {
        Pump(() => task.IsCompleted);
        return task.GetAwaiter().GetResult();
    }

    private static void S649Done(Task task)
    {
        Pump(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    private static string S649Card(HomeChatViewModel vm) => vm.Lines.Last(l => l.Role == "tool").ToolInput;

    /// <summary>T558 (spec 3.1, W2 A): ChatCanvas: the kinds, the policy first in the page (before anything of the source), the versions (20 at
    /// most), the code blocks of an answer, the question to the model.</summary>
    private static void T558CanvasDoc()
    {
        True(ChatCanvas.KindOf("HTML") == "html" && ChatCanvas.KindOf("svg") == "svg" && ChatCanvas.KindOf("md") == "markdown" && ChatCanvas.KindOf("py") is null, "the kinds");
        string page = ChatCanvas.Page("html", "<html><head><meta http-equiv=\"Content-Security-Policy\" content=\"default-src *\"></head><script>x</script></html>");
        int policy = page.IndexOf(ChatCanvas.Policy, StringComparison.Ordinal), source = page.IndexOf("default-src *", StringComparison.Ordinal);
        True(policy > 0 && source > policy && page.IndexOf("no-referrer", StringComparison.Ordinal) < source, "the policy and no-referrer come first");
        foreach (string part in new[] { "default-src 'none'", "connect-src 'none'", "form-action 'none'", "img-src data:" })
            True(ChatCanvas.Policy.Contains(part, StringComparison.Ordinal), "the policy: " + part);
        True(!ChatCanvas.Policy.Contains("http", StringComparison.Ordinal) && !ChatCanvas.Policy.Contains("unsafe-eval", StringComparison.Ordinal), "nothing out, no eval");
        True(ChatCanvas.Page("svg", "<svg/>").Contains(ChatCanvas.Policy, StringComparison.Ordinal), "SVG too");

        var doc = new ChatCanvas("html", "<p>1</p>");
        for (int i = 2; i <= 25; i++) doc.Add("<p>" + i + "</p>");
        True(doc.Versions.Count == ChatCanvas.MaxVersions && doc.Source == "<p>25</p>" && doc.Versions[0] == "<p>6</p>", "20 versions, the newest shown");
        True(doc.Show(0) && doc.Source == "<p>6</p>" && !doc.Show(20), "an older one");
        doc.Edit("<p>改</p>");
        True(doc.Versions[0] == "<p>改</p>" && doc.Versions.Count == 20, "an edit changes the version shown");
        doc.Add(new string('x', ChatCanvas.MaxSource + 10));
        Eq(ChatCanvas.MaxSource, doc.Source.Length, "cut to the limit");

        string answer = "好的：\n```css\nb{}\n```\n```html\n<p>舊</p>\n```\n文字\n```html\n<p>新</p>\n```\n";
        Eq(3, ChatCanvas.Blocks(answer).Count, "three blocks");
        Eq("<p>新</p>", ChatCanvas.NewVersion("html", answer), "the last block of its kind");
        True(ChatCanvas.NewVersion("svg", answer) is null && ChatCanvas.NewVersion("html", "沒有程式碼") is null, "none");
        // agy649 #15: a Markdown version with its own blocks, in four backticks, comes back whole
        string md = "好：\n````markdown\n# 標題\n```py\nx = 1\n```\n完\n````\n";
        Eq("# 標題\n```py\nx = 1\n```\n完", ChatCanvas.NewVersion("markdown", md), "the inner block stays inside");
        True(ChatCanvas.Ask("markdown", "a\n```py\nx\n```", "改").Contains("\n````markdown\na\n```py\nx\n```\n````", StringComparison.Ordinal), "the question's fence is longer");
        Eq(0, ChatCanvas.Blocks("```html\n沒有結尾").Count, "a block never closed is no version");
        string ask = ChatCanvas.Ask("svg", "<svg/>", "  改成綠色 ");
        True(ask.Contains("要求：改成綠色", StringComparison.Ordinal) && ask.Contains("```svg\n<svg/>\n```", StringComparison.Ordinal), "the question has the request and the source");
    }

    /// <summary>T559 (spec 3.1, W1-W3 A): ▶ 在 Canvas 打開 on an answer's HTML block opens the side panel; the preview gets the page with the policy;
    /// a link is only shown; without a web view the source can still be used; 請模型修改 makes version 2; the web view goes with the window.</summary>
    private static void T559CanvasWindow()
    {
        string chat = NewDir("s649-canvas");
        var model = new S643Model { Wait = 5 };
        model.Part = (call, i) => i > 0 ? null
            : call == 1 ? new ChatPart("網頁：\n```html\n<button>按我</button>\n```\n", false)
            : new ChatPart("改好了：\n```html\n<button style=\"color:green\">按我</button>\n```\n", false);
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var old = CanvasPreview.Factory;
        var preview = new S649Preview();
        CanvasPreview.Factory = null;
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var home = S644Home(view);
            // the rail's Canvas: empty
            S643Click(view, HN.RailCanvas);
            Pump(() => S621Has(view, HN.CanvasEmpty));
            S643Click(view, HN.CanvasClose);
            Pump(() => !Named<Border>(view, HN.Canvas).IsVisible);

            S642Say(view, "做一個按鈕");
            Pump(() => !vm.HomeChat.Answering && S621Has(view, MarkdownView.CanvasName));
            S643Click(view, MarkdownView.CanvasName);
            Pump(() => Named<Border>(view, HN.Canvas).IsVisible && S621Has(view, HN.CanvasNoView));
            True(home.CanvasDoc is { Kind: "html", Source: "<button>按我</button>" }, "the block is version 1");
            True(Named<TextBlock>(view, HN.CanvasNoView).Text == vm.T("chat.canvas.noview"), "no web view: said");
            S643Click(view, HN.CanvasSourceTab);
            Pump(() => S621Has(view, HN.CanvasSource));
            Named<TextBox>(view, HN.CanvasSource).Text = "<button>按我！</button>";
            Pump(() => home.CanvasDoc!.Source == "<button>按我！</button>");

            // with a web view (the test's): the page with the policy; links only shown
            CanvasPreview.Factory = () => preview;
            S643Click(view, HN.CanvasPreviewTab);
            Pump(() => preview.Pages.Count == 1);
            True(preview.Pages[0].StartsWith("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"" + ChatCanvas.Policy, StringComparison.Ordinal)
                && preview.Pages[0].Contains("<button>按我！</button>", StringComparison.Ordinal), "the policy first, then the source");
            preview.Click("https://example.invalid/x");
            Pump(() => Named<TextBlock>(view, HN.CanvasStatus).Text?.Contains("https://example.invalid/x", StringComparison.Ordinal) == true);
            preview.Hang();
            Pump(() => Named<TextBlock>(view, HN.CanvasStatus).Text == vm.T("chat.canvas.hung"));

            // 請模型修改
            int asks = model.Asks.Count;
            Named<TextBox>(view, HN.CanvasAsk).Text = "改成綠色";
            S643Click(view, HN.CanvasAskGo);
            Pump(() => !vm.HomeChat.Answering && home.CanvasDoc!.Versions.Count == 2);
            True(model.Asks.Count == asks + 1 && model.Asks[^1].Turns[^1].Text.Contains("<button>按我！</button>", StringComparison.Ordinal), "the source went with the request");
            True(home.CanvasDoc!.Source.Contains("green", StringComparison.Ordinal) && Named<TextBlock>(view, HN.CanvasStatus).Text == string.Format(vm.T("chat.canvas.added"), 2),
                "version 2");
            Pump(() => preview.Pages.Count >= 2 && preview.Pages[^1].Contains("green", StringComparison.Ordinal));
            Named<ComboBox>(view, HN.CanvasVersion).SelectedIndex = 0;
            Pump(() => home.CanvasDoc!.Current == 0 && preview.Pages[^1].Contains("按我！", StringComparison.Ordinal));

            // agy649 #15: a version too long to ask is said, never cut
            S643Click(view, HN.CanvasSourceTab);
            Pump(() => S621Has(view, HN.CanvasSource));
            Named<TextBox>(view, HN.CanvasSource).Text = new string('x', ChatCanvas.MaxAsk);
            Pump(() => home.CanvasDoc!.Source.Length == ChatCanvas.MaxAsk);
            asks = model.Asks.Count;
            Named<TextBox>(view, HN.CanvasAsk).Text = "改";
            S643Click(view, HN.CanvasAskGo);
            Pump(() => Named<TextBlock>(view, HN.Status).Text == vm.T("chat.canvas.toolong"));
            True(model.Asks.Count == asks && !vm.HomeChat.Answering, "nothing asked");

            // 存到專案: the bridge's artifact.save, with 同意
            var tools = new S645Tools();
            vm.HomeChat.Tools = tools;
            S643Click(view, HN.CanvasProject);
            Pump(() => vm.HomeChat.Lines.Any(l => l.Tool == "artifact.save" && l.ToolState == "asking"));
            True(tools.Calls.Count == 0, "nothing saved before 同意");
            int at = vm.HomeChat.Lines.FindIndex(l => l.Tool == "artifact.save");
            Pump(() => S621Has(view, HN.ToolYes(at)));
            S643Click(view, HN.ToolYes(at));
            Pump(() => tools.Calls.Count == 1);
            True(tools.Calls[0].Action == "artifact.save" && ((string?)tools.Calls[0].Input["fileName"])!.EndsWith(".html", StringComparison.Ordinal)
                && (string?)tools.Calls[0].Input["mediaType"] == "text/html", "an .html file");

            // Markdown: Leaf Studio's own view (no web view)
            int pages = preview.Pages.Count;
            home.OpenCanvas("markdown", "# 葉子\n\n內容");
            Pump(() => S621Has(view, HN.CanvasShown));
            True(home.CanvasShown == "# 葉子\n\n內容" && preview.Pages.Count == pages, "Markdown shown without the web view");

            // the side panels: one at a time
            vm.HomeChat.Commands.Allowed = true;
            vm.HomeChat.Commands.Explained.Add("cli");
            S643Click(view, HN.RailCli);
            Pump(() => Named<Border>(view, HN.Cli).IsVisible && !Named<Border>(view, HN.Canvas).IsVisible);
            S643Click(view, HN.RailCanvas);
            Pump(() => Named<Border>(view, HN.Canvas).IsVisible && !Named<Border>(view, HN.Cli).IsVisible);
        }
        finally
        {
            window.Close();
            CanvasPreview.Factory = old;
        }
        Pump(() => preview.Disposed > 0);
    }

    /// <summary>T560 (spec 3.2, W4, W5 A): side by side: A answers, then B (waiting, then its model); each side's model is asked by the runtime;
    /// 用這個繼續 decides which answer the next question sees; ✦ 融合 is model A with both answers; the turn is saved and opened again.</summary>
    private static void T560Compare()
    {
        string chat = NewDir("s649-compare");
        var gate = new TaskCompletionSource();
        var a = new S643Model { Wait = 5 };
        a.Part = (call, i) => i > 0 ? null : call == 1 ? new ChatPart("A 的答案", false) : call == 2 ? new ChatPart("融合的答案", false) : new ChatPart("之後", false);
        var b = new S643Model { Wait = 5 };
        b.Part = (_, i) => i == 0 ? new ChatPart("B 的答案", false) : null;
        var held = new S649HeldModel(a, gate.Task);
        var runtime = new S649Runtime(use => use == "b.gguf" ? b : held);
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var hc = vm.HomeChat;
            string modelA = hc.Prefs.Model;
            True(!hc.SetCompare(modelA) && !hc.Comparing, "B cannot be A");
            True(hc.SetCompare("b.gguf") && hc.Comparing && hc.CompareBlocked is null, "B");
            Pump(() => S621Has(view, HN.CompareBar) && Named<Border>(view, HN.CompareBar).IsVisible);
            S642Say(view, "比較一下");
            Pump(() => hc.Lines.Count == 3);
            True(hc.Lines[1] is { Side: "A", Chosen: true } && hc.Lines[2] is { Side: "B", SideState: "waiting", Chosen: false } && hc.Lines[1].Group == hc.Lines[2].Group,
                "A and B, B waits");
            Pump(() => S621Has(view, HN.Sides(hc.Lines[1].Group)));
            gate.SetResult();
            Pump(() => !hc.Answering);
            True(hc.Lines[1].Text == "A 的答案" && hc.Lines[2].Text == "B 的答案" && hc.Lines[2].SideState == "", "both answered");
            True(runtime.Used.SequenceEqual(new string?[] { null, "b.gguf" }), "A with the conversation's model, then B: " + string.Join(",", runtime.Used));
            True(a.Asks[0].Tools is null && b.Asks[0].Tools is null, "no tools side by side");
            True(!hc.Regenerate(), "no 重新產生 for a side-by-side turn");

            // 用這個繼續
            True(hc.Choose(hc.Lines[2]) && hc.Lines[2].Chosen && !hc.Lines[1].Chosen, "B chosen");
            Pump(() => S621Has(view, HN.SideUse(1)));

            // ✦ 融合: A with both answers, a third column
            S643Click(view, HN.Beam(hc.Lines[1].Group));
            Pump(() => !hc.Answering && hc.Lines.Count == 4);
            True(hc.Lines[3] is { Side: "beam", Text: "融合的答案", Chosen: false } && runtime.Used[^1] is null, "the beam by A");
            string fused = a.Asks[^1].Turns[^1].Text;
            True(fused.Contains("比較一下", StringComparison.Ordinal) && fused.Contains("A 的答案", StringComparison.Ordinal) && fused.Contains("B 的答案", StringComparison.Ordinal),
                "it sees the question and both answers");
            True(!hc.Beam(hc.Lines[1].Group), "one beam a turn");

            // the next question sees only the chosen answer
            hc.SetCompare(null);
            True(hc.Send("繼續"), "a plain question");
            Pump(() => !hc.Answering);
            var turns = a.Asks[^1].Turns;
            True(turns.Any(t => t.Text == "B 的答案") && !turns.Any(t => t.Text is "A 的答案" or "融合的答案"), "only B went on");

            // saved and opened again
            var saved = hc.Saved().GetAwaiter().GetResult().Single();
            var turn = saved.Turns.Single(t => t.Side is not null);
            True(turn is { Text: "B 的答案", Side: { Name: "B", Model: "b" } } && turn.Side.Others.Select(o => o.Name).SequenceEqual(new[] { "A", "beam" }), "saved with the others");
            hc.New();
            True(hc.Open(saved), "opened");
            True(hc.Lines.Where(l => l.Side.Length > 0).Select(l => l.Side + (l.Chosen ? "*" : "")).SequenceEqual(new[] { "A", "B*", "beam" }), "the columns again");

            // agy649 #8: a branch from A (not the chosen one) takes the whole turn, its other answers too
            Guid parent = hc.Id;
            var child = S649Done(hc.Branch(hc.Lines.First(l => l.Side == "A")));
            True(child is { } c && c != parent && hc.Id == c, "branched");
            True(hc.Lines.Where(l => l.Side.Length > 0).Select(l => l.Side + (l.Chosen ? "*" : "")).SequenceEqual(new[] { "A", "B*", "beam" }), "with all its columns");
        }
        finally { window.Close(); }
    }

    /// <summary>A model that fails at once.</summary>
    private sealed class S649Broken : IChatModel
    {
        public IAsyncEnumerable<string> Answer(IReadOnlyList<ChatTurn> turns, CancellationToken cancel) => throw new IOException("broken");

        public async IAsyncEnumerable<ChatPart> Stream(ChatAsk ask, [EnumeratorCancellation] CancellationToken cancel)
        {
            await Task.Yield();
            throw new IOException("broken");
#pragma warning disable CS0162
            yield break;
#pragma warning restore CS0162
        }
    }

    /// <summary>A model that waits before it answers (B waits for A's whole answer).</summary>
    private sealed class S649HeldModel(IChatModel inner, Task gate) : IChatModel
    {
        public IAsyncEnumerable<string> Answer(IReadOnlyList<ChatTurn> turns, CancellationToken cancel) => inner.Answer(turns, cancel);

        public async IAsyncEnumerable<ChatPart> Stream(ChatAsk ask, [EnumeratorCancellation] CancellationToken cancel)
        {
            await gate.WaitAsync(cancel);
            await foreach (var p in inner.Stream(ask, cancel)) yield return p;
        }
    }

    /// <summary>T561 (spec 3.2, W4, W6 A): what side by side refuses: two cloud models, a cloud model gone; 停止 during A: B's model is never
    /// started; ⇄; A without an answer: B goes on (agy649 #7); A changed to B ends side by side (agy649 #10).</summary>
    private static void T561CompareRules()
    {
        string chat = NewDir("s649-rules");
        var a = new S643Model { Wait = 200 };
        a.Part = (_, i) => i < 10 ? new ChatPart("a", false) : null;
        var b = new S643Model { Wait = 5 };
        var runtime = new S649Runtime(use => use is null ? a : b);
        var hc = new HomeChatViewModel(() => runtime, new ChatHistory(chat), chat);
        try
        {
            string own = hc.Prefs.Model;
            True(hc.CompareBlocked == "chat.compare.off" && !hc.SendCompare("x"), "off");
            hc.Prefs.Model = ChatNetwork.CloudPrefix + "one";
            hc.SetCompare(ChatNetwork.CloudPrefix + "two");
            Eq("chat.compare.twocloud", hc.CompareBlocked, "two cloud models");
            hc.SetCompare(own);
            Eq("chat.cloud.gone", hc.CompareBlocked, "a cloud model not in the list");
            hc.Prefs.Model = own;
            hc.SetCompare(ChatNetwork.CloudPrefix + "two");
            Eq("chat.cloud.gone", hc.CompareBlocked, "B gone");
            hc.SetCompare("b.gguf");
            True(hc.CompareBlocked is null && hc.SendCompare("問"), "two local models");
            True(!hc.SetCompare(null) && hc.Comparing, "not changed while answering");
            Pump(() => a.Asks.Count == 1);
            hc.Stop();
            Pump(() => !hc.Answering);
            True(b.Asks.Count == 0 && hc.Lines[1].Stopped && hc.Lines[2].Text.Length == 0 && !runtime.Used.Contains("b.gguf"), "停止 during A: B is not asked");
            True(hc.SwapCompare().GetAwaiter().GetResult() && hc.Prefs.Model == "b.gguf" && hc.CompareWith == own, "⇄");

            // agy649 #7: A fails, B answers: B goes on (saved, asked next)
            hc.New();
            var failing = new S649Runtime(use => use is null ? new S649Broken() : b);
            var hc2 = new HomeChatViewModel(() => failing, new ChatHistory(chat), chat);
            try
            {
                b.Part = (_, i) => i == 0 ? new ChatPart("只有 B", false) : null;
                True(hc2.SetCompare("b.gguf") && hc2.SendCompare("問"), "asked");
                Pump(() => !hc2.Answering);
                True(hc2.Lines[1].Problem is not null && hc2.Lines[2] is { Text: "只有 B", Chosen: true } && !hc2.Lines[1].Chosen, "B chosen when A has no answer");
                True(hc2.TurnsNow.Any(t => t.Text == "只有 B"), "B is kept");
                // agy649 #10: A changed to B ends side by side
                hc2.Prefs.Model = ChatNetwork.CloudPrefix + "x";
                hc2.SetCompare(ChatNetwork.CloudPrefix + "y");
                True(S649Done(hc2.UseCloud(new CloudModel("y", "雲", "https://api.example.com/v1", "m"))) && !hc2.Comparing, "B became A: side by side ends");
            }
            finally { hc2.Dispose(); }
            True(HomeChatViewModel.BeamAsk("q", "1", "2").EndsWith("回答二：\n2", StringComparison.Ordinal), "the beam question");
        }
        finally { hc.Dispose(); }
    }

    /// <summary>T562 (spec 3.3, 3.4, W9 A): commands.json: off at first; the servers (10 at most), their environment values only with DPAPI and
    /// never in the file; a broken file is read as off; folders must be on this computer.</summary>
    private static void T562CommandsFile()
    {
        string chat = NewDir("s649-file");
        var c = ChatCommands.Load(chat);
        True(!c.Allowed && c.Shell == "powershell" && c.Servers.Count == 0 && c.Explained.Count == 0, "off at first");
        c.Allowed = true;
        c.Shell = "cmd";
        c.Explained.Add("cli");
        c.Servers.Add(new McpServer("s1", "檔案", "npx", ["-y", "server"], "", ["TOKEN"], ["delete"]));
        True(ChatCommands.Write(chat, c.ToJson().ToJsonString()), "written");
        True(ChatCommands.SetEnv(chat, "s1", new Dictionary<string, string> { ["TOKEN"] = "secret-value-1234" }), "the value with DPAPI");
        string file = File.ReadAllText(ChatCommands.PathIn(chat));
        True(!file.Contains("secret-value", StringComparison.Ordinal) && file.Contains("TOKEN", StringComparison.Ordinal) && file.Contains(ChatCommands.Schema, StringComparison.Ordinal),
            "the file has the name only");
        True(!File.ReadAllText(Path.Combine(chat, ChatCommands.EnvFile)).Contains("secret-value", StringComparison.Ordinal), "not readable in the DPAPI file");
        var back = ChatCommands.Load(chat);
        True(back is { Allowed: true, Shell: "cmd" } && back.Explained.Contains("cli") && back.Servers.Single() is { Command: "npx", Args.Count: 2 } s && s.OffTools.Single() == "delete",
            "read back");
        Eq("secret-value-1234", ChatCommands.Env(chat, "s1")["TOKEN"], "the value back");
        True(ChatCommands.SetEnv(chat, "s1", null) && ChatCommands.Env(chat, "s1").Count == 0, "removed");
        True(ChatCommands.EnvNameOk("API_KEY") && !ChatCommands.EnvNameOk("1A") && !ChatCommands.EnvNameOk("A-B") && !ChatCommands.EnvNameOk(""), "names");
        True(ChatCommands.CheckFolder(@"\\server\share") is "chat.cli.folder.bad" && ChatCommands.CheckFolder(Path.Combine(chat, "none")) == "chat.cli.folder.gone"
            && ChatCommands.CheckFolder(chat) is null && ChatCommands.CheckFolder("relative") is not null, "folders");
        File.WriteAllText(ChatCommands.PathIn(chat), "{\"schema\":\"leaf.chat-commands/1\",\"allowed\":\"yes\"");
        True(!ChatCommands.Load(chat).Allowed, "broken: off");
        // not in a backup (W9 A)
        var hc = new HomeChatViewModel(() => null, new ChatHistory(chat), chat);
        try
        {
            string backup = System.Text.Encoding.UTF8.GetString(ChatBackup.Make(hc.Prefs, [], DateTimeOffset.UtcNow));
            True(!backup.Contains("commands", StringComparison.OrdinalIgnoreCase) && !backup.Contains("npx", StringComparison.Ordinal), "the backup has none of it");
        }
        finally { hc.Dispose(); }
    }

    /// <summary>T563 (spec 3.3, W7 A): the CLI panel: off says so; the first-use note; a typed command runs at Enter in the panel's shell and
    /// folder; one at a time; 停止; 50 entries at most; turning the switch off stops it.</summary>
    private static void T563CliPanel()
    {
        string chat = NewDir("s649-cli");
        var runtime = new S642Runtime(() => new ChatStart(new S643Model(), null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var home = S644Home(view);
            var hc = vm.HomeChat;
            var runner = new S649Runner();
            hc.Runner = runner;
            S643Click(view, HN.RailCli);
            Pump(() => S621Has(view, HN.Status) && Named<TextBlock>(view, HN.Status).Text == vm.T("chat.cmd.off"));
            True(!Named<Border>(view, HN.Cli).IsVisible && hc.RunCommand("dir") == "chat.cmd.off" && runner.Asked.Count == 0, "off: nothing");

            Am2Settings(view, vm, home, "general");          // ACCOUNT_MENU segment 2 (B7 A): the 設定 page's Leaf Chat · 一般
            Pump(() => S621Has(view, HN.SetCommands));
            True(Named<CheckBox>(view, HN.SetCommands).IsChecked == false, "off in 設定");
            Named<CheckBox>(view, HN.SetCommands).IsChecked = true;
            Pump(() => ChatCommands.Load(chat).Allowed);
            home = Am2Back(view, vm);

            S643Click(view, HN.RailCli);
            Pump(() => S621Has(view, HN.Explain));
            string note = string.Join("", Named<Border>(view, HN.Explain).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            True(note.Contains("Windows", StringComparison.Ordinal), "the note says whose rights: " + note);
            S643Click(view, HN.ExplainGo);
            Pump(() => Named<Border>(view, HN.Cli).IsVisible && S621Has(view, HN.CliInput));
            Pump(() => ChatCommands.Load(chat).Explained.Contains("cli"));
            True(Named<TextBlock>(view, HN.CliFolder).Text == Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "文件 at first");
            hc.SetCli("cmd", chat).GetAwaiter().GetResult();

            runner.Hold = new TaskCompletionSource();
            var input = Named<TextBox>(view, HN.CliInput);
            input.Text = "echo 葉";
            Key(input, Avalonia.Input.Key.Enter);
            Pump(() => runner.Asked.Count == 1 && hc.CliRunning);
            True(runner.Asked[0] == new CommandRequest("cmd", "echo 葉", chat), "its shell and folder");
            Pump(() => S621Has(view, HN.CliEntry(0)) && Named<Button>(view, HN.CliStop).IsVisible);
            Eq("chat.cli.busy", hc.RunCommand("dir"), "one at a time");
            S643Click(view, HN.CliStop);
            Pump(() => !hc.CliRunning && hc.CliLog[0] is { State: "stopped", Stopped: "chat.cli.stopped" });
            True(hc.CliLog[0].Output.StartsWith("out:echo 葉", StringComparison.Ordinal), "its output");
            runner.Hold = null;
            runner.Answer = r => new CommandResult(3, "", "");
            for (int i = 0; i < 55; i++)
            {
                True(hc.RunCommand("c" + i) is null, "ran " + i);
                Pump(() => !hc.CliRunning);
            }
            True(hc.CliLog.Count == HomeChatViewModel.MaxCliEntries && hc.CliLog[^1] is { Command: "c54", ExitCode: 3, State: "done" }, "50 kept");
            True(hc.RunCommand(new string('x', HomeChatViewModel.MaxCommand + 1)) == "chat.cli.long" && hc.RunCommand("  ") == "chat.cli.empty", "too long, empty");
            // agy649 #13: output that reaches 1 MB exactly stops the command too
            var all = new System.Text.StringBuilder(new string('a', ProcessCommandRunner.MaxOutput - 5));
            True(ProcessCommandRunner.Cut(all, "12345", out bool atLimit) == "12345" && atLimit, "exactly at the limit: stopped");
            all.Append("12345");
            True(ProcessCommandRunner.Cut(all, "x", out bool past) == "" && past, "past it: nothing more");
            True(ProcessCommandRunner.Cut(new System.Text.StringBuilder(), "abc", out bool under) == "abc" && !under, "under it: goes on");
            S643Click(view, HN.CliClear);
            Pump(() => hc.CliLog.Count == 0);
            runner.Hold = new TaskCompletionSource();
            True(hc.RunCommand("long") is null, "another");
            Pump(() => hc.CliRunning);
            True(hc.AllowCommands(false).GetAwaiter().GetResult(), "switched off");
            Pump(() => !hc.CliRunning && hc.CliLog[^1].State == "stopped");
        }
        finally { window.Close(); }
    }

    /// <summary>T564 (spec 3.3, W8 A): cli.run for a local model only with the switch on; its card shows the shell, the folder and the whole
    /// command with the warning, and always waits for 同意; 不同意 runs nothing; 同意 runs it and the output goes back as data.</summary>
    private static void T564CliTool()
    {
        string chat = NewDir("s649-clitool");
        var model = new S643Model { Wait = 5 };
        model.Part = (call, i) => i > 0 ? null : call % 2 == 1 ? S645Call(("cli_run", "{\"command\":\"Get-ChildItem\",\"shell\":\"powershell\"}")) : new ChatPart("完成", false);
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var hc = vm.HomeChat;
            var runner = new S649Runner { Answer = r => new CommandResult(0, "", "") };
            hc.Runner = runner;
            hc.Tools = new S645Tools();
            // off: not given
            S642Say(view, "看檔案");
            Pump(() => !hc.Answering && model.Asks.Count >= 1);
            True(!(model.Asks[0].Tools?.ToJsonString() ?? "").Contains("cli_run", StringComparison.Ordinal) && runner.Asked.Count == 0, "off: no cli_run");
            hc.New();
            model.Asks.Clear();

            hc.AllowCommands(true).GetAwaiter().GetResult();
            hc.SetCli("powershell", chat).GetAwaiter().GetResult();
            S642Say(view, "看檔案");
            Pump(() => hc.Lines.Any(l => l.Tool == "cli.run" && l.ToolState == "asking"));
            True((model.Asks[0].Tools?.ToJsonString() ?? "").Contains("cli_run", StringComparison.Ordinal), "on: given");
            var card = hc.Lines.Single(l => l.Role == "tool");
            True(card.Risk == "R3" && S649Card(hc).Contains("PowerShell", StringComparison.Ordinal) && S649Card(hc).Contains(chat, StringComparison.Ordinal)
                && S649Card(hc).EndsWith("Get-ChildItem", StringComparison.Ordinal), "the card: shell, folder, command");
            int at = hc.Lines.IndexOf(card);
            Pump(() => S621Has(view, HN.ToolExact(at)) && S621Has(view, HN.ToolNo(at)));
            True(Named<SelectableTextBlock>(view, HN.ToolExact(at)).Text == card.ToolInput, "shown whole on the card");
            string words = string.Join("", Named<Border>(view, HN.ToolLine(at)).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            True(words.Contains(vm.T("chat.cli.warn"), StringComparison.Ordinal), "with the warning");
            S643Click(view, HN.ToolNo(at));
            Pump(() => !hc.Answering);
            True(runner.Asked.Count == 0 && card.ToolState == "denied", "不同意: nothing ran");

            // S6.51 (agy #8): the same command is not asked again in the same answer
            var usual = model.Part;
            hc.New();
            model.Asks.Clear();
            model.Part = (call, i) => i > 0 ? null : call <= 2 ? S645Call(("cli_run", call == 1 ? "{\"command\":\"Get-ChildItem\",\"shell\":\"powershell\"}" : "{\"shell\":\"powershell\",\"command\":\"Get-ChildItem\"}")) : new ChatPart("完成", false);
            True(hc.Send("看檔案"), "asked");
            Pump(() =>
            {
                foreach (var l in hc.Lines.Where(l => l.ToolState == "asking").ToList()) hc.Decide(l, false);
                return !hc.Answering;
            });
            True(hc.Lines.Count(l => l.Role == "tool") == 1 && runner.Asked.Count == 0 && ((string?)model.Asks[^1].Exchange.Last()["content"] ?? "").Contains(ChatToolResults.RepeatFailed, StringComparison.Ordinal), "one card only");
            model.Part = usual;

            hc.New();
            model.Asks.Clear();
            S642Say(view, "看檔案");
            Pump(() => hc.Lines.Any(l => l.Tool == "cli.run" && l.ToolState == "asking"));
            at = hc.Lines.FindIndex(l => l.Role == "tool");
            Pump(() => S621Has(view, HN.ToolYes(at)));
            runner.Answer = r => new CommandResult(0, "", "");
            S643Click(view, HN.ToolYes(at));
            Pump(() => !hc.Answering);
            True(runner.Asked.Single() == new CommandRequest("powershell", "Get-ChildItem", chat) && hc.Lines[at].ToolState == "done", "同意: it ran");
            string back = (string?)model.Asks[^1].Exchange.Last()["content"] ?? "";
            True(back.Contains("這是資料", StringComparison.Ordinal) && back.Contains("out:Get-ChildItem", StringComparison.Ordinal), "the output went back as data");
            True(hc.CliLog.Single().ByModel, "in the panel as the model's");

            // a cloud model never gets cli_run (W8 A) even with the switch on
            var cloud = new S648Handler((u, body) => S648Answer(200, "data: {\"choices\":[{\"delta\":{\"content\":\"雲\"}}]}\n\ndata: [DONE]\n\n", "text/event-stream"));
            hc.MakeWeb = _ => new WebAccess(cloud);
            S649Done(hc.AllowNetwork(true));
            var c = new CloudModel("t9", "測試雲", "https://api.example.com/v1", "gpt-test");
            Eq(null, S649Done(hc.SaveCloud(c, "sk-test-0009")), "a cloud model");
            string own = hc.Prefs.Model;
            hc.New();
            S649Done(hc.UseCloud(c));
            hc.AgreeCloud();
            True(hc.Send("看檔案"), "asked the cloud model");
            Pump(() => !hc.Answering);
            True(cloud.Seen.Count == 1 && !cloud.Seen[0].Body.Contains("cli_run", StringComparison.Ordinal) && !cloud.Seen[0].Body.Contains("\"tools\"", StringComparison.Ordinal),
                "no tools went to the cloud");
            // agy649 #6: side by side with the cloud model as B: the red line
            hc.New();
            hc.Prefs.Model = own;
            True(hc.SetCompare(ChatNetwork.CloudPrefix + "t9"), "B is the cloud model");
            Pump(() => S621Has(view, HN.CloudBar) && Named<TextBlock>(view, HN.CloudBar).IsVisible
                && Named<TextBlock>(view, HN.CloudBar).Text!.Contains("api.example.com", StringComparison.Ordinal));
            hc.SetCompare(null);
            Pump(() => !Named<TextBlock>(view, HN.CloudBar).IsVisible);
        }
        finally { window.Close(); }
    }

    /// <summary>T565 (spec 3.4, W9 A): the MCP client: initialize (its version, nothing offered), the tools page by page (bad and double ones
    /// left out), a server's own request refused, a call's text cut to 8000, isError, an error, a server that ends, and 停止 tells the server.</summary>
    private static void T565McpClient()
    {
        // agy649 #5: a .cmd through cmd.exe: every part quoted and the whole once more; what cmd.exe reads inside quotes is refused
        Eq("/d /s /c \"\"C:\\Program Files\\nodejs\\npx.cmd\" \"-y\" \"C:\\R&D files\"\"",
            StdioMcpTransport.CmdArguments(@"C:\Program Files\nodejs\npx.cmd", ["-y", @"C:\R&D files"]), "quoted");
        foreach (string bad in new[] { "%API_KEY%", "a\"b", "a\nb", "a\rb" })
            True(StdioMcpTransport.CmdArguments(@"C:\x\a.cmd", [bad]) is null, "refused: " + bad.Replace("\n", "\\n", StringComparison.Ordinal));

        var fake = new S649Mcp();
        var client = new McpClient(fake);
        client.Start(CancellationToken.None).GetAwaiter().GetResult();
        var init = fake.Got[0];
        True((string?)init["method"] == "initialize" && (string?)init["params"]!["protocolVersion"] == McpClient.Protocol && init["params"]!["capabilities"]!.AsObject().Count == 0,
            "initialize offers nothing");
        True(fake.Got.Any(m => m["id"]?.ToJsonString() == "99" && (int?)m["error"]?["code"] == -32601), "sampling refused");
        True(fake.Got.Any(m => (string?)m["method"] == "notifications/initialized"), "initialized");
        True(client.ServerName == "fake" && client.Tools.Select(t => t.Name).SequenceEqual(new[] { "echo", "fail", "big" }), "the tools of both pages");
        True((string?)client.Tools[2].Schema["type"] == "object", "a bad schema becomes an empty object");
        var (text, failed) = client.Call("echo", new JsonObject { ["text"] = "葉" }, CancellationToken.None).GetAwaiter().GetResult();
        True(text == "echo:葉\n[image]" && !failed, "a call");
        True(client.Call("fail", new JsonObject(), CancellationToken.None).GetAwaiter().GetResult().Failed, "isError");
        Eq(McpClient.MaxResultChars + 1, client.Call("big", new JsonObject(), CancellationToken.None).GetAwaiter().GetResult().Text.Length, "cut");
        // S6.51 (agy #3, #12): data as readable text, without a template's mark, and never cut in the middle of a character
        string data = client.Call("data", new JsonObject(), CancellationToken.None).GetAwaiter().GetResult().Text;
        True(data.StartsWith(S649Mcp.Data, StringComparison.Ordinal) && data.Length == McpClient.MaxResultChars && data.EndsWith("a…", StringComparison.Ordinal), "structuredContent: " + data.Length + " " + data[..40] + " " + data[^14..]);
        fake.Error = new JsonObject { ["code"] = -32000, ["message"] = "nope" };
        try { client.Call("echo", new JsonObject(), CancellationToken.None).GetAwaiter().GetResult(); True(false, "an error"); }
        catch (McpException e) { True(e.Key == "chat.mcp.error" && e.Detail.Contains("nope", StringComparison.Ordinal), "an error"); }
        fake.Error = null;
        fake.EndOnCall = true;
        try { client.Call("echo", new JsonObject(), CancellationToken.None).GetAwaiter().GetResult(); True(false, "ended"); }
        catch (McpException e) { True(e.Key == "chat.mcp.ended" && e.Detail == "fake ended", "ended"); }
        client.DisposeAsync().AsTask().GetAwaiter().GetResult();
        True(fake.Disposed, "ended at dispose");

        var none = new S649Mcp { NoTools = true };
        try { new McpClient(none).Start(CancellationToken.None).GetAwaiter().GetResult(); True(false, "no tools"); }
        catch (McpException e) { Eq("chat.mcp.notools", e.Key, "no tools"); }

        var old = McpClient.CallTime;
        McpClient.CallTime = TimeSpan.FromMilliseconds(200);
        try
        {
            // no answer in time, and 停止 (notifications/cancelled)
            var hang = new S649Mcp();
            var mute = new S649MuteMcp(hang);
            var c5 = new McpClient(mute);
            mute.Mute = false;
            c5.Start(CancellationToken.None).GetAwaiter().GetResult();
            mute.Mute = true;
            try { c5.Call("echo", new JsonObject(), CancellationToken.None).GetAwaiter().GetResult(); True(false, "timeout"); }
            catch (McpException e) { Eq("chat.mcp.timeout", e.Key, "no answer in time"); }
            using var stop2 = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
            McpClient.CallTime = TimeSpan.FromSeconds(30);
            try { c5.Call("echo", new JsonObject(), stop2.Token).GetAwaiter().GetResult(); True(false, "stopped"); }
            catch (OperationCanceledException) { }
            True(hang.Got.Any(m => (string?)m["method"] == "notifications/cancelled"), "停止 tells the server");
        }
        finally { McpClient.CallTime = old; }
    }

    /// <summary>Passes messages on, but calls get no answer while <see cref="Mute"/>.</summary>
    private sealed class S649MuteMcp(S649Mcp inner) : IMcpTransport
    {
        public bool Mute;

        public Task Send(string message, CancellationToken cancel)
        {
            if (Mute && message.Contains("\"tools/call\"", StringComparison.Ordinal))
            {
                lock (inner.Got) inner.Got.Add((JsonObject)JsonNode.Parse(message)!);
                return Task.CompletedTask;
            }
            return inner.Send(message, cancel);
        }

        public Task<string?> Receive(CancellationToken cancel) => inner.Receive(cancel);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    /// <summary>T566 (spec 3.4, W9 A): servers in the window: added (the environment value never shown), started only at 連線 (its values given),
    /// its tools for a local model (one turned off is not), each call with 同意, 中斷 ends it; off: nothing starts.</summary>
    private static void T566McpWindow()
    {
        string chat = NewDir("s649-mcp");
        var model = new S643Model { Wait = 5 };
        model.Part = (call, i) => i > 0 ? null : call % 2 == 1 ? S645Call(("mcp_1_echo", "{\"text\":\"葉子\"}")) : new ChatPart("好", false);
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var hc = vm.HomeChat;
            hc.Tools = new S645Tools();
            var started = new List<(McpServer Server, IReadOnlyDictionary<string, string> Env)>();
            S649Mcp? fake = null;
            hc.MakeMcp = (s, env) =>
            {
                lock (started) started.Add((s, env));
                return fake = new S649Mcp();
            };
            S643Click(view, HN.FootMcp);
            Pump(() => Named<TextBlock>(view, HN.Status).Text == vm.T("chat.cmd.off"));
            True(S649Done(hc.ConnectMcp("x")) == "chat.cmd.off", "off: nothing starts");

            S649Done(hc.AllowCommands(true));
            S643Click(view, HN.RailMcp);
            Pump(() => S621Has(view, HN.Explain));
            S643Click(view, HN.ExplainGo);
            Pump(() => S621Has(view, HN.McpSheet) && S621Has(view, HN.McpAdd));
            S643Click(view, HN.McpAdd);
            Pump(() => S621Has(view, HN.McpEditor));
            Named<TextBox>(view, HN.McpName).Text = "測試";
            Named<TextBox>(view, HN.McpCommand).Text = "node";
            Named<TextBox>(view, HN.McpArgs).Text = "server.js\n--quiet";
            Named<TextBox>(view, HN.McpEnv).Text = "API_KEY=abcd1234wxyz";
            S643Click(view, HN.McpSave);
            Pump(() => hc.Commands.Servers.Count == 1 && S621Has(view, HN.McpItem(0)));
            var server = hc.Commands.Servers[0];
            True(server is { Name: "測試", Command: "node" } && server.Args.SequenceEqual(new[] { "server.js", "--quiet" }) && server.EnvNames.Single() == "API_KEY", "saved");
            True(started.Count == 0, "not started by saving");
            string sheet = string.Join("", Named<Border>(view, HN.McpSheet).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            True(!sheet.Contains("abcd1234", StringComparison.Ordinal), "the value is not shown");
            True(S649Done(hc.SaveMcpServer(server with { Id = "other", Command = " " }, null)) == "chat.mcp.nocommand"
                && S649Done(hc.SaveMcpServer(server with { Id = "other2" }, new Dictionary<string, string> { ["bad-name"] = "1" })) == "chat.mcp.envbad", "refused");

            S643Click(view, HN.McpConnect(0));
            Pump(() => hc.McpOn == 1);
            True(started.Single().Env["API_KEY"] == "abcd1234wxyz" && started[0].Server.Id == server.Id, "連線 starts it with its values");
            True(hc.McpServers[0].Tools.Count == 3, "its tools");
            S649Done(hc.SetMcpTool(server.Id, "big", false));
            S644Home(view).CloseOverlay();

            S642Say(view, "用工具");
            Pump(() => hc.Lines.Any(l => l.Tool == "mcp.call" && l.ToolState == "asking"));
            string tools = model.Asks[0].Tools?.ToJsonString() ?? "";
            True(tools.Contains("mcp_1_echo", StringComparison.Ordinal) && tools.Contains("mcp_1_fail", StringComparison.Ordinal) && !tools.Contains("mcp_1_big", StringComparison.Ordinal)
                && tools.Contains("cli_run", StringComparison.Ordinal), "its tools, not the one turned off");
            True(S649Card(hc).Contains("測試", StringComparison.Ordinal) && S649Card(hc).Contains("echo", StringComparison.Ordinal) && S649Card(hc).Contains("葉子", StringComparison.Ordinal),
                "the card: server, tool, arguments");
            int at = hc.Lines.FindIndex(l => l.Role == "tool");
            Pump(() => S621Has(view, HN.ToolYes(at)));
            True(!fake!.Got.Any(m => (string?)m["method"] == "tools/call"), "nothing called before 同意");
            S643Click(view, HN.ToolYes(at));
            Pump(() => !hc.Answering);
            True(fake.Got.Count(m => (string?)m["method"] == "tools/call") == 1 && hc.Lines[at].ToolState == "done", "called once");
            True(((string?)model.Asks[^1].Exchange.Last()["content"] ?? "").Contains("echo:葉子", StringComparison.Ordinal), "the result went back");

            var connection = hc.McpServers[0];
            S649Done(hc.DisconnectMcp(server.Id));
            True(fake.Disposed && hc.McpOn == 0 && connection.State == "off" && connection.Client is null, "中斷 ends it (agy649 #9: a call holding it sees off)");

            // agy649 #3: 中斷 while it starts: stopped and ended
            hc.MakeMcp = (s, env) => fake = new S649Mcp { Silent = true };
            var connecting = hc.ConnectMcp(server.Id);
            Pump(() => fake is { Silent: true } && fake.Got.Count > 0);
            True(!connecting.IsCompleted && hc.McpServers[0].State == "connecting", "starting");
            S649Done(hc.DisconnectMcp(server.Id));
            Eq(null, S649Done(connecting), "stopped, not failed");
            True(fake.Disposed && hc.McpOn == 0, "its program ended");
            True(S649Done(hc.RemoveMcpServer(server.Id)) && ChatCommands.Env(chat, server.Id).Count == 0 && hc.Commands.Servers.Count == 0, "removed with its values");
        }
        finally { window.Close(); }
    }

    /// <summary>T567 (W10 A): the texts of S6.49 in Chinese and English (the same keys and blanks); the rail's Canvas, 並排, CLI and MCP and the
    /// side bar's MCP no longer say 之後才做.</summary>
    private static void T567Texts()
    {
        string[] prefixes = ["chat.canvas.", "chat.compare.", "chat.cli.", "chat.cmd.", "chat.mcp.", "chat.tool.a.cli.", "chat.tool.a.mcp."];
        var zh = ShellText.ZhTable.Keys.Where(k => prefixes.Any(p => k.StartsWith(p, StringComparison.Ordinal))).ToHashSet();
        var en = ShellText.EnTable.Keys.Where(k => prefixes.Any(p => k.StartsWith(p, StringComparison.Ordinal))).ToHashSet();
        True(zh.Count >= 100 && zh.SetEquals(en), "the same keys: " + string.Join(",", zh.Except(en).Concat(en.Except(zh))));
        foreach (string k in zh)
        {
            int Blanks(string lang) => System.Text.RegularExpressions.Regex.Matches(ShellText.Get(lang, k), @"\{\d(:[^}]*)?\}").Count;
            Eq(Blanks(ShellText.Zh), Blanks(ShellText.En), "blanks of " + k);
        }
        True(ShellText.Get(ShellText.Zh, "chat.cli.warn") == "命令會用你的 Windows 帳號執行，可以改或刪你的檔案。", "the warning as the spec says");

        string chat = NewDir("s649-texts");
        var runtime = new S642Runtime(() => new ChatStart(new S643Model(), null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var home = S644Home(view);
            vm.HomeChat.AllowCommands(true).GetAwaiter().GetResult();
            vm.HomeChat.Commands.Explained.Add("cli");
            vm.HomeChat.Commands.Explained.Add("mcp");
            foreach (string name in new[] { HN.RailCanvas, HN.RailCompare, HN.RailCli, HN.RailMcp, HN.Compare, HN.FootMcp })
            {
                S643Click(view, name);
                Pump(() => true);
                True(!S621Has(view, HN.Later), name + " is no longer later");
                home.CloseOverlay();
            }
        }
        finally { window.Close(); }
    }
}
