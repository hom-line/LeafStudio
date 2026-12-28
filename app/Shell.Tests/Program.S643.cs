using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.43 T519-T524 (spec _handoff/S6_43_LEAF_CHAT_CORE_SPEC_zh_TW.md, LC1-LC8, LC10 A): Leaf Chat's own features on the
/// home page, with a fake model.</summary>
internal static partial class Program
{
    /// <summary>Gives thinking first, then the answer; keeps what it was asked.</summary>
    private sealed class S643Model : IChatModel
    {
        public Func<int, int, ChatPart?> Part = (_, i) => i < 3 ? new ChatPart("想" + i, true) : i == 3 ? new ChatPart("答", false)
            : i == 4 ? new ChatPart("案\n\n```py\nx=1\n```", false) : null;
        public int Wait = 60;
        public List<ChatAsk> Asks = [];

        public async IAsyncEnumerable<string> Answer(IReadOnlyList<ChatTurn> turns, [EnumeratorCancellation] CancellationToken cancel)
        {
            await foreach (var p in Stream(new ChatAsk(turns), cancel)) if (!p.Thought) yield return p.Text;
        }

        public async IAsyncEnumerable<ChatPart> Stream(ChatAsk ask, [EnumeratorCancellation] CancellationToken cancel)
        {
            Asks.Add(ask);
            int call = Asks.Count;
            for (int i = 0; Part(call, i) is { } part; i++)
            {
                await Task.Delay(Wait, cancel);
                yield return part;
            }
        }
    }

    /// <summary>S6.77 (T523): the conversation's file as Leaf reads it (a save may be replacing it at that moment: null then, and it is read
    /// again), not File.ReadAllText (which is refused then).</summary>
    private static JsonNode? S643Json(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonNode.Parse(stream);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { return null; }          // codex677 #18: half written
    }

    /// <summary>The file's text, read as <see cref="S643Json"/> reads it.</summary>
    private static string S643Text(string file)
    {
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static void S643Click(Control root, string name) => Named<Button>(root, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void S643Wait(Task task) => Pump(() => task.IsCompleted);

    /// <summary>T519 (spec 4.4, 4.6): the settings file, presets, templates with blanks, /command names, the thinking budgets, and the
    /// runtime's arguments from the settings (only the listed values).</summary>
    private static void T519ChatPrefs()
    {
        string dir = NewDir("s643-prefs");
        var p = ChatPrefs.Load(dir);
        True(p.Thinking == ChatThinking.Low && p.Preset == "general" && p.Context == 8192 && p.Threads == 0 && p.Model == ChatRuntimePins.Default.ModelFile, "the defaults");
        Eq(ChatPrefs.BuiltInPresets.Count, p.Presets.Count, "the built-in presets");
        True(p.Templates.Any(t => t.Command == "translate") && p.Templates.Any(t => t.Command == "ocr") && p.Templates.Any(t => t.Command == "bg"), "the built-in commands");

        p.Thinking = ChatThinking.High;
        p.Preset = "translate";
        p.Context = 16384;
        p.Threads = 8;
        p.CustomPresets.Add(new ChatPreset("mine", "我的", "說台語", 0.9, ChatThinking.Off));
        p.CustomTemplates.Add(new ChatTemplate("cite", "引用", "請用 {{格式:APA}} 引用 {{來源}}"));
        True(p.Save(dir), "saved");
        True(File.ReadAllText(ChatPrefs.PathIn(dir)).Contains("說台語", StringComparison.Ordinal), "readable words in the file");
        var q = ChatPrefs.Load(dir);
        True(q.Thinking == ChatThinking.High && q.Preset == "translate" && q.Context == 16384 && q.Threads == 8, "read back");
        True(q.CurrentPreset.Id == "translate" && q.Presets.Count == ChatPrefs.BuiltInPresets.Count + 1 && q.Presets[^1] == new ChatPreset("mine", "我的", "說台語", 0.9, ChatThinking.Off),
            "the person's preset");
        True(q.Templates[^1] == new ChatTemplate("cite", "引用", "請用 {{格式:APA}} 引用 {{來源}}"), "the person's template");
        Eq(new ChatRuntimeOptions(ChatRuntimePins.Default.ModelFile, 16384, 8), ChatRuntimeOptions.From(q), "the runtime takes them");

        // what is not allowed is not taken
        File.WriteAllText(ChatPrefs.PathIn(dir), new JsonObject
        {
            ["schema"] = ChatPrefs.Schema, ["thinking"] = "Huge", ["model"] = "evil.gguf", ["context"] = 999, ["threads"] = 3, ["preset"] = "nothing",
            ["presets"] = new JsonArray(new JsonObject { ["id"] = "general", ["name"] = "x", ["prompt"] = "y", ["thinking"] = "Low" }),
            ["templates"] = new JsonArray(new JsonObject { ["command"] = "bad cmd!", ["name"] = "x", ["text"] = "y" }, new JsonObject { ["command"] = "translate", ["name"] = "x", ["text"] = "y" }),
        }.ToJsonString());
        var bad = ChatPrefs.Load(dir);
        True(bad.Thinking == ChatThinking.Low && bad.Model == ChatRuntimePins.Default.ModelFile && bad.Context == 8192 && bad.Threads == 0, "unlisted values: the defaults");
        True(bad.CustomPresets.Count == 0 && bad.CustomTemplates.Count == 0 && bad.CurrentPreset.Id == "general", "no built-in taken over, no bad command, an unknown preset is 一般");
        File.WriteAllText(ChatPrefs.PathIn(dir), "{not json");
        Eq(ChatThinking.Low, ChatPrefs.Load(dir).Thinking, "a broken file: the defaults");
        True(!new ChatPrefs().Save(null) && ChatPrefs.Load(null).Preset == "general", "no chat folder: nothing written");

        var t = new ChatTemplate("x", "x", "A {{a}} B {{ b : 預設}} C {{a}}");
        var blanks = t.Blanks();
        True(blanks.Count == 2 && blanks[0] == ("a", "") && blanks[1] == ("b", " 預設"), "the blanks, each once: " + string.Join("|", blanks));
        Eq("A 1 B  預設 C 1", t.Fill(new Dictionary<string, string> { ["a"] = "1" }), "filled; a blank not given takes its default");
        True(ChatPrefs.Command("/Trans-1") == "trans-1" && ChatPrefs.Command("a b") is null && ChatPrefs.Command("") is null && ChatPrefs.Command(new string('a', 25)) is null
            && ChatPrefs.Command("翻譯") is null, "command names");
        True(ChatPrefs.BudgetTokens(ChatThinking.Off) == 0 && ChatPrefs.BudgetTokens(ChatThinking.Low) == 256 && ChatPrefs.BudgetTokens(ChatThinking.Medium) == 768
            && ChatPrefs.BudgetTokens(ChatThinking.High) == 2048, "the budgets");

        Eq("-m|m.gguf|--host|127.0.0.1|--port|5|-c|8192", string.Join("|", LlamaRuntime.Arguments("m.gguf", 5)), "S6.42's arguments unchanged");
        Eq("-m|m.gguf|--host|127.0.0.1|--port|5|-c|16384|-t|8", string.Join("|", LlamaRuntime.Arguments("m.gguf", 5, 16384, 8)), "context and threads");
        Eq("-m|m.gguf|--host|127.0.0.1|--port|5|-c|8192", string.Join("|", LlamaRuntime.Arguments("m.gguf", 5, 999, 3)), "only the listed values");
        True(ChatRuntimePins.Registered.Contains(ChatRuntimePins.Default) && ChatRuntimePins.For("nope.gguf") == ChatRuntimePins.Default, "only registered models");
    }

    /// <summary>T520 (LC6 A, spec 4.4, 4.5): the request carries the thinking switch and budget, the preset's words and temperature, and
    /// the attachments; the thinking comes as its own parts (reasoning_content or &lt;think&gt;) and never in the answer.</summary>
    private static void T520ChatThinkingRequest()
    {
        static string Ev(string field, string text) =>
            "data: " + new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["delta"] = new JsonObject { [field] = text } }) }.ToJsonString() + "\n\n";
        string sse = Ev("reasoning_content", "先想") + Ev("reasoning_content", "一下") + Ev("content", "<think>內</th") + Ev("content", "ink>答") + Ev("content", "案") + "data: [DONE]\n\n";
        S642Http Http() => new((_, _) => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse, Encoding.UTF8, "text/event-stream") });

        var http = Http();
        var client = new ChatModelClient("http://127.0.0.1:1/v1", http);
        var ask = new ChatAsk([new ChatTurn("user", "問")], "只說英文", 0.1, ChatThinking.Medium);
        var parts = new List<ChatPart>();
        Task.Run(async () => { await foreach (var p in client.Stream(ask, CancellationToken.None)) parts.Add(p); }).GetAwaiter().GetResult();
        Eq("先想一下內", string.Concat(parts.Where(p => p.Thought).Select(p => p.Text)), "the thinking, from both places");
        Eq("答案", string.Concat(parts.Where(p => !p.Thought).Select(p => p.Text)), "the answer without the thinking");
        var body = JsonNode.Parse(http.Body)!;
        Eq(ChatModelClient.Prompt + "\n\n只說英文", (string?)body["messages"]![0]!["content"], "the preset's words after Leaf Chat's own");
        True((double?)body["temperature"] == 0.1 && (bool?)body["chat_template_kwargs"]!["enable_thinking"] == true && (int?)body["thinking_budget_tokens"] == 768,
            "temperature, thinking on, the budget: " + body.ToJsonString());

        http = Http();
        client = new ChatModelClient("http://127.0.0.1:1/v1", http);
        var got = new List<string>();
        Task.Run(async () => { await foreach (string p in client.Answer([new ChatTurn("user", "問")], CancellationToken.None)) got.Add(p); }).GetAwaiter().GetResult();
        Eq("答案", string.Concat(got), "Answer() gives the answer only");
        body = JsonNode.Parse(http.Body)!;
        True((bool?)body["chat_template_kwargs"]!["enable_thinking"] == true && (int?)body["thinking_budget_tokens"] == 256 && (string?)body["messages"]![0]!["content"] == ChatModelClient.Prompt,
            "the default: low thinking, Leaf Chat's words only");

        var off = ChatModelClient.Request(new ChatAsk([new ChatTurn("user", "問")], "", 0.6, ChatThinking.Off));
        True((bool?)off["chat_template_kwargs"]!["enable_thinking"] == false && off["thinking_budget_tokens"] is null, "off: no thinking, no budget");
        True((double?)ChatModelClient.Request(new ChatAsk([new ChatTurn("user", "問")], "", 9)).AsObject()["temperature"] == 2, "the temperature is kept between 0 and 2");

        var said = ChatModelClient.Said(new ChatTurn("user", "看附件", false,
            [new ChatAttachment("a.txt", "text", "內容```x"), new ChatAttachment("b.pdf", "pdf", ""), new ChatAttachment("big.md", "text", new string('長', ChatModelClient.MaxAttachmentChars + 10))]));
        True(said.StartsWith("看附件", StringComparison.Ordinal) && said.Contains("[附件：a.txt]", StringComparison.Ordinal) && said.Contains("內容ˋˋˋx", StringComparison.Ordinal),
            "a text file goes in a block that it cannot end");
        True(said.Contains("[附件：b.pdf]（這一版還不能讀", StringComparison.Ordinal) && said.Contains("…（後面省略）", StringComparison.Ordinal), "a PDF by name only; a long one is cut");
        var withFile = ChatModelClient.Request(new ChatAsk([new ChatTurn("user", "看", false, [new ChatAttachment("n.txt", "text", "筆記")])]));
        True(((string?)withFile["messages"]![1]!["content"])!.Contains("筆記", StringComparison.Ordinal), "the attachment is sent with its turn");
    }

    /// <summary>T521 (LC5, LC8 A): Markdown as the app's own controls: a plain text stays one text; headings, lists, quotes, tables and
    /// code blocks (複製, 存成檔案); a link is text with its address, never something that opens.</summary>
    private static void T521Markdown()
    {
        string T(string key) => key;
        var plain = MarkdownView.Render("只是一段話\n第二行", T);
        True(plain is SelectableTextBlock { Text: "只是一段話\n第二行" }, "a plain text is one text: " + plain.GetType().Name);

        string? copied = null;
        (string, string)? saved = null;
        var md = "# 標題\n\n**粗**和`code`\n\n- 一\n- 二\n\n1. 甲\n\n> 引用\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n```python\nprint(1)\n```\n\n[連結](https://x.example)\n\n---";
        var rich = MarkdownView.Render(md, T, c => copied = c, (l, c) => saved = (l, c));
        True(rich is StackPanel, "Markdown: several blocks");
        var all = rich.GetLogicalDescendants().ToList();
        var code = all.OfType<SelectableTextBlock>().Single(b => b.Name == MarkdownView.CodeName);
        Eq("print(1)", code.Text, "the code block");
        all.OfType<Button>().Single(b => b.Name == MarkdownView.CopyName).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        all.OfType<Button>().Single(b => b.Name == MarkdownView.SaveName).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        True(copied == "print(1)" && saved == ("python", "print(1)"), "複製 and 存成檔案 get the code");
        var texts = all.OfType<SelectableTextBlock>().Select(b => b.Inlines is { Count: > 0 } runs ? string.Concat(runs.OfType<Avalonia.Controls.Documents.Run>().Select(r => r.Text)) : b.Text ?? "").ToList();
        True(texts.Contains("標題") && texts.Contains("粗和code") && texts.Contains("一") && texts.Contains("甲") && texts.Contains("引用"), "the words without marks: " + string.Join("|", texts));
        True(texts.Contains("連結 (https://x.example)"), "a link shows its address");
        True(texts.Contains("1") && texts.Contains("b"), "the table's cells");
        True(!all.Any(c => c is HyperlinkButton), "nothing opens an address");
        Eq("粗和code 連結 (https://x.example)", MarkdownView.PlainText("**粗**和`code` [連結](https://x.example)"), "the words without marks");

        var many = (StackPanel)MarkdownView.Render(string.Concat(Enumerable.Repeat("- x\n", 5000)), T);
        True(many.Children.Count <= 2000, "a very long answer is shown in at most 2000 blocks: " + many.Children.Count);
        var watch = Stopwatch.StartNew();
        var hostile = MarkdownView.Render(new string('[', 50_000) + "](" + string.Concat(Enumerable.Repeat("*a`", 20_000)), T);
        True(watch.Elapsed.TotalSeconds < 1.5 && hostile is not null, $"many marks: quick ({watch.Elapsed.TotalSeconds:0.000}s)");
        True(MarkdownView.Render("```\nnever closed", T) is StackPanel open && open.GetLogicalDescendants().OfType<SelectableTextBlock>().Any(b => b.Text == "never closed"),
            "a code block without its end");
        Eq(".py", HomeChatView.Ext("Python"), "a code block's file kind");
        Eq(".txt", HomeChatView.Ext("??"), "an unknown one");
    }

    /// <summary>T522 (LC7 A, spec 4.7): folders, names, 停止 and attachments are kept; 刪除 moves the file to _to_delete; search reads
    /// the title, the folder and the words.</summary>
    private static void T522ChatFolders()
    {
        string chat = NewDir("s643-history");
        var h = new ChatHistory(chat);
        var id = Guid.NewGuid();
        var c = new ChatConversation(id, "題", DateTimeOffset.Now,
            [new ChatTurn("user", "問", false, [new ChatAttachment("a.txt", "text", "內")]), new ChatTurn("assistant", "答", true)], "  報告\n資料夾 ", true);
        True(h.Save(c), "saved");
        var back = h.List().Single();
        True(back.Folder == "報告 資料夾" && back.Named && back.Turns[1].Stopped && !back.Turns[0].Stopped, "folder, name, stopped: " + back);
        True(back.Turns[0].Attachments is [{ Name: "a.txt", Kind: "text", Text: "內" }], "the attachment");
        True(!File.ReadAllText(Path.Combine(chat, id.ToString("D") + ".json")).Contains("thought", StringComparison.OrdinalIgnoreCase), "no thinking in the file");
        Eq(new string('夾', 40), ChatHistory.FolderName(new string('夾', 50)), "a folder name is at most 40 characters");

        True(HomeChatViewModel.Matches(back, "答") && HomeChatViewModel.Matches(back, "報告") && HomeChatViewModel.Matches(back, "題 答") && !HomeChatViewModel.Matches(back, "無"),
            "search: title, folder and words, every part");

        True(h.Delete(id) && h.List().Count == 0 && File.Exists(Path.Combine(chat, ChatHistory.ToDelete, id.ToString("D") + ".json")), "刪除: to _to_delete");
        True(h.Save(c) && h.Delete(id) && File.Exists(Path.Combine(chat, ChatHistory.ToDelete, id.ToString("D") + "-2.json")), "a second one does not replace the first");
        True(!h.Delete(Guid.NewGuid()), "nothing to delete");

        var vm = new HomeChatViewModel(() => null, h, chat);
        try
        {
            var c2 = c with { Id = Guid.NewGuid(), Folder = "", Named = false };
            True(h.Save(c2), "another");
            var renamed = vm.Rename(c2, "新名");
            S643Wait(renamed);
            True(renamed.Result && h.List().Single() is { Title: "新名", Named: true }, "改名");
            var moved = vm.Move(h.List().Single(), "實驗");
            S643Wait(moved);
            True(h.List().Single() is { Folder: "實驗", Title: "新名" }, "移到資料夾");
            var back2 = vm.Rename(h.List().Single(), "  ");
            S643Wait(back2);
            True(h.List().Single() is { Title: "問", Named: false }, "an empty name: the first words again");
            True(vm.Open(h.List().Single()) && vm.Lines[1].Stopped && vm.Lines[0].Attachments.Count == 1 && vm.Folder == "實驗", "opened with its flags");
            var deleted = vm.Delete(h.List().Single());
            S643Wait(deleted);
            True(deleted.Result && !vm.Active && h.List().Count == 0, "deleting the one shown: a new conversation");
        }
        finally { vm.Dispose(); }

        // the one shown: 改名 keeps its newest turns (the list's copy is older); 刪除 while it answers is not written back
        var model = new S643Model { Part = (_, i) => i < 2 ? new ChatPart("答" + i, false) : null, Wait = 10 };
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var live = new HomeChatViewModel(() => runtime, h, chat);
        try
        {
            True(live.Send("一"), "asked");
            Pump(() => !live.Answering && h.List().Count == 1);
            var older = h.List().Single();
            True(live.Send("二"), "asked again");
            Pump(() => !live.Answering && h.List().Single().Turns.Count == 4);
            var renamed = live.Rename(older, "名");
            S643Wait(renamed);
            True(h.List().Single() is { Title: "名", Turns.Count: 4 }, "改名 keeps the newest turns: " + h.List().Single().Turns.Count);
            model.Part = (_, i) => i < 200 ? new ChatPart("長" + i, false) : null;
            model.Wait = 20;
            True(live.Send("三"), "a long answer");
            Pump(() => live.Answering && live.Lines[^1].Text.Length > 0);
            var gone = live.Delete(h.List().Single());
            S643Wait(gone);
            Pump(() => !live.Answering);
            Pump(() => true, 0.5);
            True(gone.Result && h.List().Count == 0 && !live.Active, "刪除 while it answers: stopped, not written back");
        }
        finally { live.Dispose(); }
    }

    /// <summary>T523 (spec 3, 4.1-4.5, 4.7): the home page with Leaf Chat: the side bar, thinking (思考中…, folded, not saved), the preset
    /// and the thinking level going with the question, attachments, Markdown answers, /commands that only fill the box, 停止 kept,
    /// 改名/移動/刪除 from the side bar; the window never waits.</summary>
    private static void T523HomeChatCore()
    {
        string chat = NewDir("s643-chat");
        var model = new S643Model();
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var home = view.GetVisualDescendants().OfType<HomeChatView>().Single();
            True(S621Has(view, HN.Side) && S621Has(view, HN.Search) && S621Has(view, HN.Suggest) && !S621Has(view, HN.Tools), "the side bar; no tools while the cards are shown");
            True(Named<ScrollViewer>(view, HN.Cards).IsVisible && !S621Has(view, HN.Result), "the usual page in the middle; no result panel");
            Eq((int)ChatThinking.Low, Named<ComboBox>(view, HN.Think).SelectedIndex, "thinking: the default");

            // 附加目前頁面 with no other page yet
            home.AttachCurrentPage();
            True(S621Has(view, HN.Status) && Named<TextBlock>(view, HN.Status).Text == vm.T("chat.home.attach.nopage"), "no page to attach");

            // a /command fills the box; nothing is sent
            Named<TextBox>(view, HN.Input).Text = "/tr";
            Pump(() => S621Has(view, HN.SlashItem(0)));
            S643Click(view, HN.SlashItem(0));
            Pump(() => S621Has(view, HN.Blank(1)));
            Eq("台灣繁體中文", Named<TextBox>(view, HN.Blank(0)).Text, "a blank's default");
            Named<TextBox>(view, HN.Blank(1)).Text = "Hello";
            S643Click(view, HN.SlashFill);
            Eq("請把下面的文字翻成台灣繁體中文，只輸出譯文：\n\nHello", Named<TextBox>(view, HN.Input).Text, "filled in");
            Named<TextBox>(view, HN.Input).Text = "/zzz";
            S643Click(view, HN.Send);
            True(!vm.HomeChat.Active && Named<TextBlock>(view, HN.Status).Text == vm.T("chat.home.slash.none"), "an unknown command is not sent");
            Named<TextBox>(view, HN.Input).Text = "";

            // preset and thinking go with the question
            Named<ComboBox>(view, HN.Preset).SelectedIndex = 1;
            Named<ComboBox>(view, HN.Think).SelectedIndex = (int)ChatThinking.High;
            Pump(() => ChatPrefs.Load(chat).Preset == "translate");
            True(vm.HomeChat.Thinking == ChatThinking.High, "the preset is kept; the thinking is this conversation's");

            // attachments
            string files = NewDir("s643-files");
            File.WriteAllText(Path.Combine(files, "n.md"), "# 筆記\n內容");
            File.WriteAllBytes(Path.Combine(files, "p.pdf"), [37, 80, 68, 70]);
            File.WriteAllBytes(Path.Combine(files, "big.txt"), new byte[HomeChatViewModel.MaxAttachBytes + 1]);
            var a1 = vm.HomeChat.Attach(Path.Combine(files, "n.md"));
            S643Wait(a1);
            var a2 = vm.HomeChat.Attach(Path.Combine(files, "p.pdf"));
            S643Wait(a2);
            var a3 = vm.HomeChat.Attach(Path.Combine(files, "big.txt"));
            S643Wait(a3);
            True(a1.Result is null && a2.Result is null && a3.Result == "chat.home.attach.toobig", "attached; too big: " + a3.Result);
            Pump(() => S621Has(view, HN.Unattach(1)));
            True(vm.HomeChat.Pending[1] is { Name: "p.pdf", Text: "" }, "a PDF by its name only");
            S643Click(view, HN.Unattach(1));
            Pump(() => vm.HomeChat.Pending.Count == 1 && !S621Has(view, HN.Unattach(1)));

            double longest = 0;
            bool sawThinking = false, sawThought = false;
            S642Say(view, "請看附件");
            True(!S621Has(view, HN.Pending), "the attachments went with the question");
            for (var limit = Stopwatch.StartNew(); vm.HomeChat.Answering;)
            {
                var one = Stopwatch.StartNew();
                Pump(() => true);
                longest = Math.Max(longest, one.Elapsed.TotalSeconds);
                if (S621Has(view, HN.Line(1)) && vm.HomeChat.Lines[1].Text.Length == 0)
                {
                    sawThinking |= S642Line(view, 1) == vm.T("chat.home.thinking");
                    sawThought |= S621Has(view, HN.Thought(1));
                }
                True(limit.Elapsed.TotalSeconds < 30, "in time");
            }
            Console.WriteLine($"  note: T523 longest pause {longest:0.000}s");
            True(longest < 1.5, "the window stays responsive");
            True(sawThinking && sawThought, $"思考中… while it thinks ({sawThinking}), the thinking folded ({sawThought})");
            var asked = model.Asks.Single();
            var preset = ChatPrefs.BuiltInPresets[1];
            True(asked.Thinking == ChatThinking.High && asked.Extra == preset.Prompt && asked.Temperature == preset.Temperature, "the preset and the thinking went with it");
            True(asked.Turns[0].Attachments is [{ Name: "n.md", Text: "# 筆記\n內容" }], "the attachment went with it");
            Pump(() => S621Has(view, HN.Thought(1)) && Named<Border>(view, HN.Line(1)).GetLogicalDescendants().OfType<SelectableTextBlock>().Any(b => b.Name == MarkdownView.CodeName));
            True(!Named<Expander>(view, HN.Thought(1)).IsExpanded, "the thinking is folded");
            True(Named<Expander>(view, HN.Thought(1)).GetLogicalDescendants().OfType<SelectableTextBlock>().Any(b => b.Text == "想0想1想2"), "the thinking is there");
            True(S621Has(view, "Compact_" + ShellViewModel.ProjectsKey) && S621Has(view, HN.Tools), "the cards are tools in the side bar");

            S643Click(view, HN.Attached(0, 0));
            Pump(() => S621Has(view, HN.Result));
            Eq("# 筆記\n內容", Named<SelectableTextBlock>(view, HN.ResultText).Text, "the result panel shows the attachment");
            S643Click(view, HN.ResultClose);
            Pump(() => !S621Has(view, HN.Result));

            // 停止 is kept
            model.Part = (call, i) => call == 1 ? null : i < 400 ? new ChatPart("段" + i, false) : null;
            model.Wait = 20;
            S642Say(view, "再一次");
            Pump(() => vm.HomeChat.Lines.Count == 4 && vm.HomeChat.Lines[3].Text.Length > 0);
            S643Click(view, HN.Stop);
            Pump(() => !vm.HomeChat.Answering);
            string file = Path.Combine(chat, vm.HomeChat.Id.ToString("D") + ".json");
            // codex677 #18: an earlier version (fewer turns) is waited past, not an error
            Pump(() => File.Exists(file) && S643Json(file)?["turns"] is JsonArray { Count: > 3 } turns && (bool?)turns[3]!["stopped"] == true);
            var json = S643Json(file)!;
            True((string?)json["turns"]![0]!["attachments"]![0]!["name"] == "n.md" && !S643Text(file).Contains("想0", StringComparison.Ordinal), "the attachment is kept; the thinking is not");

            // the side bar: open, 改名, 移到資料夾, search, 刪除
            S643Click(view, HN.New);
            Pump(() => !vm.HomeChat.Active && S621Has(view, HN.Item(0)));
            S643Click(view, HN.Item(0));
            Pump(() => vm.HomeChat.Active && vm.HomeChat.Lines.Count == 4 && S621Has(view, HN.Actions));
            True(S642Line(view, 3).EndsWith(vm.T("chat.home.stopped"), StringComparison.Ordinal) && !S621Has(view, HN.Thought(1)), "opened again: still stopped; no thinking");
            S643Click(view, HN.Rename);
            Pump(() => S621Has(view, HN.EditBox));
            Named<TextBox>(view, HN.EditBox).Text = "我的對話";
            S643Click(view, HN.EditOk);
            Pump(() => (string?)S643Json(file)?["title"] == "我的對話");
            S643Click(view, HN.Move);
            Pump(() => S621Has(view, HN.EditBox) && S621Has(view, HN.FolderPick(0)));
            Named<TextBox>(view, HN.EditBox).Text = "實驗";
            S643Click(view, HN.EditOk);
            Pump(() => (string?)S643Json(file)?["folder"] == "實驗" && S621Has(view, HN.Folder(0))
                && Named<TextBlock>(view, HN.Folder(0)).Text == "📁 實驗");
            Named<TextBox>(view, HN.Search).Text = "沒有這種字";
            Pump(() => !S621Has(view, HN.Item(0)));
            Named<TextBox>(view, HN.Search).Text = "再一次";
            Pump(() => S621Has(view, HN.Item(0)));
            Named<TextBox>(view, HN.Search).Text = "";
            S643Click(view, HN.Delete);
            Pump(() => S621Has(view, HN.EditOk) && !S621Has(view, HN.EditBox));
            S643Click(view, HN.EditOk);
            Pump(() => !File.Exists(file) && File.Exists(Path.Combine(chat, ChatHistory.ToDelete, Path.GetFileName(file))) && !vm.HomeChat.Active);
            Pump(() => !S621Has(view, HN.Item(0)) && Named<ScrollViewer>(view, HN.Cards).IsVisible);

            // 附加目前頁面 after another page
            vm.Navigate(ShellViewModel.ExplorerKey);
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar));
            view.GetVisualDescendants().OfType<HomeChatView>().Single().AttachCurrentPage();
            True(vm.HomeChat.Pending is [{ Kind: "page" } page] && page.Name == vm.Nav.First(n => n.Key == ShellViewModel.ExplorerKey).Label, "the page used before");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T524 (spec 4.6): 設定's Leaf Chat card: the model (only registered ones), the context, the default thinking and the threads,
    /// saved in the chat folder; the runtime reads them.</summary>
    private static void T524ChatSettings()
    {
        string chat = NewDir("s643-settings");
        var runtime = new S642Runtime(() => new ChatStart(null, "runtime"));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => S621Has(view, "ChatSettingsCard"));
            var page = view.CurrentPage!;
            RadioButton R(string name) => page.GetVisualDescendants().OfType<RadioButton>().Single(r => r.Name == name);
            True(R("ChatModel_0").IsChecked == true && R("ChatContext_8192").IsChecked == true && R("ChatThinking_Low").IsChecked == true && R("ChatThreads_0").IsChecked == true,
                "the defaults shown");
            Eq(ChatRuntimePins.Registered.Count, page.GetVisualDescendants().OfType<RadioButton>().Count(r => r.Name?.StartsWith("ChatModel_", StringComparison.Ordinal) == true),
                "only registered models");
            R("ChatContext_16384").IsChecked = true;
            R("ChatThreads_8").IsChecked = true;
            R("ChatThinking_Off").IsChecked = true;
            Pump(() => ChatPrefs.Load(chat) is { Context: 16384, Threads: 8, Thinking: ChatThinking.Off });
            var saved = ChatPrefs.Load(chat);
            True(saved.Context == 16384 && saved.Threads == 8 && saved.Thinking == ChatThinking.Off, "saved");
            Eq(ChatThinking.Off, vm.HomeChat.Thinking, "a new conversation takes the default");
            Eq(new ChatRuntimeOptions(ChatRuntimePins.Default.ModelFile, 16384, 8), ChatRuntimeOptions.From(saved), "the runtime reads them");
            True(File.Exists(ChatPrefs.PathIn(chat)) && Directory.GetFiles(chat, "*.json").Length == 0, "in config, not among the conversations");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T525 (agy S6.43 review, _handoff/S6_43_AGY_REVIEW_zh_TW.md): hostile Markdown and templates stay quick and do not
    /// crash; nothing is dropped; attachment names cannot leave their block and one turn's attachments are limited; a stale copy
    /// cannot undo a rename or bring back a deleted conversation; the settings are read whole while they are written; network
    /// and relative paths are not attached; a lone &lt;/think&gt; is thinking.</summary>
    private static void T525AgyFixes()
    {
        string T(string key) => key;
        double Took(Action a)
        {
            var w = Stopwatch.StartNew();
            a();
            return w.Elapsed.TotalSeconds;
        }

        // #1 quotes in quotes
        Control? deep = null;
        double s = Took(() => deep = MarkdownView.Render(new string('>', 5000) + " hi", T));
        True(deep is not null && s < 1.5, $"5000 quote marks: no crash, quick ({s:0.000}s)");
        True(deep!.GetLogicalDescendants().OfType<SelectableTextBlock>().Any(b => (b.Text ?? "").EndsWith("hi", StringComparison.Ordinal)), "its words are there");
        // #2 no backtracking
        s = Took(() => MarkdownView.Render("# a" + new string(' ', 20_000) + "!", T));
        True(s < 1.5, $"a heading of many spaces: quick ({s:0.000}s)");
        s = Took(() => new ChatTemplate("x", "x", "{{" + new string(' ', 8000) + "!").Blanks());
        True(s < 1.5, $"a template of many spaces: quick ({s:0.000}s)");
        True(MarkdownView.HeadingOf("## 標題 ##") == (2, "標題") && MarkdownView.HeadingOf("#不是") == (0, "") && MarkdownView.HeadingOf("####### 七") == (0, ""), "headings");
        True(MarkdownView.IsRule("- - -") && MarkdownView.IsRule("***") && !MarkdownView.IsRule("-*-") && !MarkdownView.IsRule("--"), "rules");
        // #11 nothing dropped
        var one = MarkdownView.Render("用 ```x = 1``` 就好\n後面還有字", T);
        True(one.GetLogicalDescendants().Prepend(one).OfType<SelectableTextBlock>().All(b => b.Name != MarkdownView.CodeName)
            && MarkdownView.PlainText("用 ```x = 1``` 就好\n後面還有字").Contains("後面還有字", StringComparison.Ordinal), "```code``` in a line is not a block");
        Eq("a**b", MarkdownView.PlainText("a**b"), "** that does not close stays");
        Eq("[a] [b (c)", MarkdownView.PlainText("[a] [b (c)"), "brackets that are not a link stay");
        var many = MarkdownView.Render(string.Concat(Enumerable.Range(0, 2100).Select(i => "- 第" + i + "\n")), T);
        True(many.GetLogicalDescendants().OfType<SelectableTextBlock>().Any(b => (b.Text ?? "").Contains("第2099", StringComparison.Ordinal)), "past 2000 blocks: the rest as text");
        var table = MarkdownView.Render("| a |\n|---|\n" + string.Concat(Enumerable.Range(0, 230).Select(i => "| 列" + i + " |\n")), T);
        True(table.GetLogicalDescendants().OfType<SelectableTextBlock>().Any(b => (b.Text ?? "").Contains("列229", StringComparison.Ordinal)), "past 200 rows: the rest as text");

        // #4 names and one turn's attachments
        string said = ChatModelClient.Said(new ChatTurn("user", "看", false,
            [new ChatAttachment("a```\n] b.txt", "text", "x"), new ChatAttachment("空.txt", "text", ""),
             new ChatAttachment("1.txt", "text", new string('一', 10_000)), new ChatAttachment("2.txt", "text", new string('二', 10_000)), new ChatAttachment("3.txt", "text", "三")]));
        True(said.Contains("[附件：aˋˋˋ ］ b.txt]", StringComparison.Ordinal), "a name cannot end the block: " + said[..40]);
        True(said.Contains("[附件：空.txt]（空白）", StringComparison.Ordinal), "an empty text file is empty, not unreadable");
        True(said.Count(c => c is '一' or '二') == ChatModelClient.MaxTurnAttachmentChars && said.Contains("[附件：3.txt]（這一題的附件太多", StringComparison.Ordinal),
            "one turn's attachments together are limited");

        // #12 a lone </think>
        var f = new ThinkFilter();
        string shown = f.Pass("想了一下</think>答案");
        True(shown == "答案" && f.Thought() == "想了一下", "a lone </think> at the start: thinking");
        var g = new ThinkFilter();
        True(g.Pass("答案裡有 ") + g.Pass("</think> 字") + g.End() == "答案裡有 </think> 字", "after words were shown it is only text");

        // #3 stale copies
        string chat = NewDir("s643-agy");
        var h = new ChatHistory(chat);
        var c = new ChatConversation(Guid.NewGuid(), "問", DateTimeOffset.Now, [new ChatTurn("user", "問"), new ChatTurn("assistant", "答")]);
        True(h.Save(c), "saved");
        var vm = new HomeChatViewModel(() => null, h, chat);
        try
        {
            var stale = h.List().Single();
            var renamed = vm.Rename(stale, "新名");
            S643Wait(renamed);
            var moved = vm.Move(stale, "夾");
            S643Wait(moved);
            True(h.List().Single() is { Title: "新名", Named: true, Folder: "夾" }, "moving an older copy keeps the new name");
            True(h.Delete(c.Id), "deleted");
            var back = vm.Rename(stale, "回來");
            S643Wait(back);
            True(!back.Result && h.List().Count == 0, "a deleted conversation does not come back");
        }
        finally { vm.Dispose(); }

        // #6 read whole while written
        var prefs = new ChatPrefs { Context = 16384, Threads = 8 };
        True(prefs.Save(chat), "settings saved");
        int wrong = 0;
        var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            for (int i = 0; i < 150; i++) if (ChatPrefs.Load(chat).Context != 16384) Interlocked.Increment(ref wrong);
        })).ToArray();
        for (int i = 0; i < 150; i++) prefs.Save(chat);
        Task.WaitAll(readers);
        Eq(0, wrong, "read while written: never the defaults");

        // #5 attachments
        True(HomeChatViewModel.ReadAttachment(@"\\server\share\a.txt").Problem == "chat.home.attach.failed", "a network path is not attached");
        True(HomeChatViewModel.ReadAttachment("a.txt").Problem == "chat.home.attach.failed", "a relative path is not attached");
        string dir = NewDir("s643-agy-files");
        File.WriteAllBytes(Path.Combine(dir, "bom.txt"), [0xEF, 0xBB, 0xBF, (byte)'o', (byte)'k']);
        True(HomeChatViewModel.ReadAttachment(Path.Combine(dir, "bom.txt")).File is { Text: "ok", Kind: "text" }, "a text file read once (its BOM taken off)");
    }
}
