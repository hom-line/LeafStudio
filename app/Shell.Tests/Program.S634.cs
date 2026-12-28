extern alias leafcore;

using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Chat;
using DuplexScanPDF.Shell.UI.Projects;
using leafcore::Leaf.Bridge;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Workspace;
using CN = DuplexScanPDF.Shell.UI.Chat.ChatCard.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.34 T489-T495 (spec _handoff/S6_34_CHAT_BRIDGE_READONLY_SPEC_zh_TW.md, H1-H7 A): the window's side of the bridge to Leaf
/// Chat. Real named pipes with names of their own; the pairing is in memory, except T495's, which is in a test folder.</summary>
internal static partial class Program
{
    private sealed class S634Kept : IPairingStore
    {
        public Pairing? Value;
        public Pairing? Load() => Value;
        public void Save(Pairing pairing) => Value = pairing;
        public void Delete() => Value = null;
    }

    private sealed class S634Chat : IDisposable
    {
        private readonly NamedPipeClientStream _pipe;
        private readonly StreamReader _in;
        private int _id;
        public bool Ended;

        public S634Chat(string pipe)
        {
            _pipe = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
            _pipe.Connect(5000);
            _in = new StreamReader(_pipe, new UTF8Encoding(false));
        }

        /// <summary>Asks without holding the window up; null: the connection ended.</summary>
        public Task<JsonObject?> Ask(string method, JsonObject? p = null) => Task.Run(async () =>
        {
            int id = ++_id;
            try
            {
                await _pipe.WriteAsync(Encoding.UTF8.GetBytes(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = p ?? [] }.ToJsonString() + "\n"));
                while (await _in.ReadLineAsync() is { } line)
                    if (JsonNode.Parse(line) is JsonObject o && (int?)o["id"] == id) return o;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            Ended = true;
            return null;
        });

        /// <summary>S6.40: the next event of this name, the others passed over; null: the connection ended. Not while a call waits.</summary>
        public Task<JsonObject?> Event(string method) => Task.Run(async () =>
        {
            try
            {
                while (await _in.ReadLineAsync() is { } line)
                    if (JsonNode.Parse(line) is JsonObject o && (string?)o["method"] == method) return o;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            Ended = true;
            return null;
        });

        public JsonObject? Call(string method, JsonObject? p = null)
        {
            var t = Ask(method, p);
            Pump(() => t.IsCompleted);
            return t.Result;
        }

        public static JsonObject Who => new() { ["name"] = "leaf-desktop", ["version"] = "1.0", ["hostKind"] = "webview" };

        public void Hello() => Call("bridge.hello", new JsonObject { ["protocol"] = "leaf.bridge/1", ["client"] = Who });

        public Task<JsonObject?> Start(string action, Guid? project = null, JsonObject? input = null, bool cloud = false)
        {
            var p = new JsonObject
            {
                ["actionId"] = action, ["invocationId"] = Guid.CreateVersion7().ToString("D"), ["input"] = input ?? [],
                ["origin"] = new JsonObject { ["conversationId"] = "c", ["messageId"] = "m", ["modelId"] = "Leaf-M1-V8.0-2B", ["modelLocation"] = cloud ? "cloud" : "local", ["userInitiated"] = true },
            };
            if (project is { } id) p["projectId"] = id.ToString("D");
            return Ask("action.invoke", p);
        }

        public JsonObject Invoke(string action, Guid? project = null, JsonObject? input = null, bool cloud = false)
        {
            var t = Start(action, project, input, cloud);
            Pump(() => t.IsCompleted);
            return (JsonObject)(t.Result?["result"] ?? throw new InvalidOperationException("no answer: " + t.Result?.ToJsonString()));
        }

        public void Dispose() => _pipe.Dispose();
    }

    private static (string Leaf, ProjectId A, ProjectId B, NoteId Note, string Files) S634World()
    {
        string leaf = NewDir("s634-leaf"), files = NewDir("s634-files");
        File.WriteAllText(Path.Combine(files, "清單.txt"), "第一行" + new string('字', 9000) + "結尾");
        S621Write(Path.Combine(files, "報告.pdf"), "%PDF-1.7 封面\f第二頁\n%%EOF\n");
        S621Write(Path.Combine(files, "鎖.pdf"), "LOCKED");
        var (s, a, root) = S633Project(leaf, files, "甲");
        foreach (string f in Directory.GetFiles(files)) True(s.RegisterSource(a, root.Id, Path.GetFileName(f)).Ok, "a source");
        var ws = s.Tree(false).Value[0].Workspace.Id;
        s.CreateProject(ws, a, "甲的子專案");
        var b = s.CreateProject(ws, null, "關閉的").Value.Id;
        var note = s.Notes.Create(a, "會議", [NoteEditing.Paragraph(null, "三月五日開會，討論預算")]);
        True(note.Ok, "a note");
        s.Dispose();
        return (leaf, a, b, note.Value.Id, files);
    }

    private static (Window Window, ShellViewModel Vm, ShellView View, string Pipe, S634Kept Kept) S634Open(string leaf, string? shell = null, string? pipe = null, S634Kept? kept = null,
        List<string>? opened = null, Func<string, leafcore::Leaf.Worker.LocalWorker?>? worker = null)
    {
        pipe ??= "leaf-studio-test-" + Guid.NewGuid().ToString("N");
        kept ??= new S634Kept();
        shell ??= NewDir("s634-shell");
        var s = Services(NotesEnv([], out _), shell);
        var (window, vm, view) = Open(new ShellServices
        {
            Records = s.Records, OpenInSystem = opened is null ? s.OpenInSystem : opened.Add, LocalWorker = worker, Notes = s.Notes, Camera = s.Camera, RestoreCameraTempRoot = s.RestoreCameraTempRoot, Settings = s.Settings,
            LocateAlgo = s.LocateAlgo, AlgoSessionBase = s.AlgoSessionBase, AlgoStartDelay = null, HandwritingUserData = s.HandwritingUserData, CreateNotes = s.CreateNotes,
            EngineStatus = s.EngineStatus, LeafBase = leaf, TempRoot = NewDir("s634-temp"), SearchEngine = () => new S633Pdf(), RecycleBin = new S621Bin(NewDir("s634-bin")),
            ChatPipe = pipe, ChatPairing = () => kept,
        });
        return (window, vm, view, pipe, kept);
    }

    private static bool S634Pipe(string name) => Directory.GetFiles(@"\\.\pipe\").Any(p => p.EndsWith(name, StringComparison.Ordinal));

    private static void S634Press(ShellView view, string name) => Named<Button>(view, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void S634Tick(ShellView view, string name, bool on)
    {
        var box = Named<CheckBox>(view, name);
        True(box.IsEffectivelyEnabled, name + " can be used");
        box.IsChecked = on;
        box.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void S634On(ShellViewModel vm)
    {
        vm.Navigate(ShellViewModel.SettingsKey);
        var t = vm.Chat.SetOn(true);
        Pump(() => t.IsCompleted && vm.Chat.Projects.Count > 0);
        Eq(null, vm.Chat.Error, "it works");
    }

    /// <summary>Pairs through the buttons.</summary>
    private static S634Chat S634Paired(ShellViewModel vm, ShellView view, string pipe)
    {
        S634Press(view, CN.Pair);
        var chat = new S634Chat(pipe);
        chat.Hello();
        var asked = chat.Ask("bridge.pair", new JsonObject { ["code"] = vm.Chat.Code, ["client"] = S634Chat.Who });
        Pump(() => S621Has(view, CN.Allow));
        S634Press(view, CN.Allow);
        Pump(() => asked.IsCompleted && vm.Chat.Connected == 1);
        True(asked.Result?["result"]?["key"] is not null, "paired");
        return chat;
    }

    private static string? S634Error(JsonObject r) => (string?)r["error"]?["code"];

    /// <summary>T489 (H1 A): off at first, with no pipe, no label and no database; on; off again; the next start.</summary>
    private static void T489ChatSwitch()
    {
        string leaf = NewDir("s634-leaf"), shell = NewDir("s634-shell");
        var (window, vm, view, pipe, kept) = S634Open(leaf, shell);
        try
        {
            vm.StartBackground();
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => S621Has(view, CN.Card));
            True(Named<RadioButton>(view, CN.Off).IsChecked == true && !Named<Button>(view, CN.Mark).IsVisible && !S634Pipe(pipe), "off at first");
            True(!File.Exists(Path.Combine(leaf, "catalog", "leaf.sqlite")) && !S621Has(view, CN.Revoke), "nothing was made for it");
            Named<RadioButton>(view, CN.On).IsChecked = true;
            Pump(() => S634Pipe(pipe) && !vm.Chat.Busy);
            True(Named<Button>(view, CN.Mark).IsVisible && Named<TextBlock>(view, CN.State).Text == vm.T("chat.state.unpaired"), "on: the label, and nobody is paired");
            vm.Navigate(ShellViewModel.Home);
            S634Press(view, CN.Mark);
            Eq(ShellViewModel.SettingsKey, vm.CurrentKey, "the label goes to the section");
            Pump(() => S621Has(view, CN.Stop));
            S634Press(view, CN.Stop);
            Pump(() => !S634Pipe(pipe));
            True(Named<RadioButton>(view, CN.Off).IsChecked == true && !Named<Button>(view, CN.Mark).IsVisible, "停止 moves the switch");
            Named<RadioButton>(view, CN.On).IsChecked = true;
            Pump(() => S634Pipe(pipe) && !vm.Chat.Busy && vm.Chat.Error is null);
        }
        finally { Close(window, vm); }
        True(!S634Pipe(pipe), "closed with the program");
        (window, vm, view, _, _) = S634Open(leaf, shell, pipe, kept);
        var (window2, vm2, _, _, _) = S634Open(leaf, shell, pipe, kept);
        try
        {
            vm.StartBackground();
            Pump(() => S634Pipe(pipe) && vm.Chat is { On: true, Busy: false });
            vm2.StartBackground();
            Pump(() => vm2.Chat.Error is not null);
            Eq(vm2.T("chat.error.in_use"), vm2.Chat.Error, "a second Leaf Studio says why");
        }
        finally
        {
            Close(window2, vm2);
            Close(window, vm);
        }
    }

    /// <summary>T490 (H2, H3 A): pairing and permissions with the buttons; no, yes, subprojects, cloud, the end of the 30 days, revoke.</summary>
    private static void T490ChatPermissions()
    {
        var (leaf, a, b, _, _) = S634World();
        var (window, vm, view, pipe, kept) = S634Open(leaf);
        try
        {
            S634On(vm);
            Pump(() => S621Has(view, CN.Pair));
            S634Press(view, CN.Pair);
            string code = vm.Chat.Code!;
            Eq(code[..3] + " " + code[3..], Named<TextBlock>(view, CN.Code).Text, "the code");
            using (var no = new S634Chat(pipe))
            {
                no.Hello();
                var asked = no.Ask("bridge.pair", new JsonObject { ["code"] = code, ["client"] = S634Chat.Who });
                Pump(() => S621Has(view, CN.Ask));
                string question = Named<TextBlock>(view, CN.Ask).Text!;
                True(question.Contains("「leaf-desktop 1.0」", StringComparison.Ordinal) && question.Contains("0 個", StringComparison.Ordinal), "who asks: " + question);
                Eq(vm.T("chat.mark.asking"), Named<Button>(view, CN.Mark).Content, "the label says so");
                S634Press(view, CN.Refuse);
                Pump(() => asked.IsCompleted);
                True(kept.Value is null && asked.Result!["error"] is not null, "不允許");
            }
            Pump(() => S621Has(view, CN.Pair));
            using var chat = S634Paired(vm, view, pipe);
            Eq(vm.T("chat.mark.connected"), Named<Button>(view, CN.Mark).Content, "the label");
            string Seen(bool cloud = false) => string.Join(",", ((JsonArray)chat.Invoke("project.list", cloud: cloud)["output"]!["projects"]!).Select(p => (string)p!["name"]!));
            Eq("", Seen(), "nothing at first");
            var card = view.GetVisualDescendants().OfType<ChatCard>().Single();
            string asks = "";
            bool answer = false;
            card.Confirm = q => { asks = q; return Task.FromResult(answer); };
            S634Tick(view, CN.Read(0), true);
            Pump(() => asks.Length > 0);
            True(asks.Contains("甲的子專案", StringComparison.Ordinal) && Named<CheckBox>(view, CN.Read(0)).IsChecked == false && Seen() == "", "the subprojects are listed; no");
            answer = true;
            S634Tick(view, CN.Read(0), true);
            Pump(() => vm.Chat.Projects[0].Readable);
            Eq("甲,甲的子專案", Seen(), "yes");
            True(!Named<CheckBox>(view, CN.Read(1)).IsEnabled && Named<CheckBox>(view, CN.Read(1)).IsChecked == true, "the one below follows");
            Eq("", Seen(cloud: true), "not for a cloud model");
            S634Tick(view, CN.Cloud(0), true);
            Pump(() => vm.Chat.Projects[0].Cloud);
            Eq("甲", Seen(cloud: true), "only this one");
            True(!S621Has(view, CN.Renew), "no reminder yet");
            using (var past = BridgeStore.Open(leaf, new S620Clock(DateTimeOffset.UtcNow.AddDays(-28))).Value) True(past.SetRead(a, true).Ok, "allowed 28 days ago");
            _ = vm.Chat.Reload();
            Pump(() => S621Has(view, CN.Renew));
            S634Press(view, CN.Renew);
            Pump(() => !S621Has(view, CN.Renew));
            True(vm.Chat.Projects[0].Until > DateTimeOffset.UtcNow.AddDays(29), "延長 30 天");
            S634Press(view, CN.Revoke);
            Pump(() => kept.Value is null && vm.Chat.Projects.All(p => !p.Readable));
            var after = chat.Ask("action.list");
            Pump(() => after.IsCompleted);
            True(after.Result is null, "全部撤銷 ends the connection");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T491 (H4 A): what Leaf Chat sees of the window: nothing of a closed project; the note and the selected text of an open one.</summary>
    private static void T491ChatContext()
    {
        var (leaf, a, b, note, _) = S634World();
        var (window, vm, view, pipe, _) = S634Open(leaf);
        try
        {
            S634On(vm);
            using var chat = S634Paired(vm, view, pipe);
            vm.ShowProjectItem(a.Value, "note", note.Value);
            Pump(() => vm.Projects is { Busy: false, OpenNote: not null });
            var page = (ProjectsPage)view.CurrentPage!;
            var box = Named<TextBox>(page, NoteEditorView.Names.Block(0) + "Text");
            box.Focus();
            (box.SelectionStart, box.SelectionEnd) = (4, 6);
            var o = (JsonObject)chat.Invoke("studio.context.get")["output"]!;
            True((string?)o["page"]!["key"] == "projects" && o["project"] is null && o["openNote"] is null && (string?)o["selection"]!["kind"] == "none", "closed: only the page");
            var allow = vm.Chat.SetRead(a, true);
            Pump(() => allow.IsCompleted);
            o = (JsonObject)chat.Invoke("studio.context.get")["output"]!;
            Eq("甲|會議|開會", o["project"]!["name"] + "|" + o["openNote"]!["title"] + "|" + o["selection"]!["text"], "open: the note and what is selected");
            Named<Button>(page, NoteEditorView.Names.History).Focus();
            Eq("開會", (string?)chat.Invoke("studio.context.get")["output"]!["selection"]!["text"], "it stays selected when the focus goes away");
            var ui = chat.Call("studio.getContext", new JsonObject { ["modelLocation"] = "local" })!["result"]!["ui"]!;
            Eq("zh-Hant-TW", (string?)ui["locale"], "the language");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T492 (H5 A): opens a note and says so; not while the person types, has 搜尋全部 open or has something not saved.</summary>
    private static void T492ChatOpen()
    {
        var (leaf, a, _, note, _) = S634World();
        var (window, vm, view, pipe, _) = S634Open(leaf);
        try
        {
            S634On(vm);
            using var chat = S634Paired(vm, view, pipe);
            var allow = vm.Chat.SetRead(a, true);
            Pump(() => allow.IsCompleted);
            JsonObject Page(string page) => chat.Invoke("view.open", null, new JsonObject { ["page"] = page });
            True(!view.PersonBusy(), "the person is not busy");
            var open = new JsonObject { ["page"] = "projects", ["projectId"] = a.Value.ToString("D"), ["item"] = new JsonObject { ["kind"] = "note", ["id"] = note.Value.ToString("D"), ["name"] = "x" } };
            Eq("succeeded", (string?)chat.Invoke("view.open", null, open)["status"], "a note");
            Pump(() => vm.Projects is { Busy: false, OpenNote: not null });
            Eq(string.Format(vm.T("chat.opened"), "會議"), view.ToastText, "the window says so");
            Eq("succeeded", (string?)Page("help")["status"], "a page");
            Eq(ShellViewModel.HelpKey, vm.CurrentKey, "it is shown");

            window.KeyPressQwerty(PhysicalKey.A, RawInputModifiers.None);
            Eq("BRIDGE_BUSY", S634Error(Page("home")), "just typed");
            var quiet = Stopwatch.StartNew();
            Pump(() => quiet.ElapsedMilliseconds > 2100);
            vm.Search.Open();
            Pump(() => true);
            Eq("BRIDGE_BUSY", S634Error(Page("home")), "搜尋全部 is open");
            vm.Search.Close();
            Pump(() => true);
            vm.ShowProjectItem(a.Value, "note", note.Value);
            Pump(() => vm.Projects is { Busy: false });
            var box = Named<TextBox>((ProjectsPage)view.CurrentPage!, NoteEditorView.Names.Block(0) + "Text");
            box.Text += "！";
            Pump(() => vm.Projects!.NoteDirty);
            Eq("BRIDGE_BUSY", S634Error(Page("home")), "not saved");
            Eq(ShellViewModel.ProjectsKey, vm.CurrentKey, "nothing moved");
            var leave = vm.Projects!.SaveNote();
            Pump(() => leave.IsCompleted && !vm.Projects.NoteDirty && !vm.Projects.Busy);
            Eq("succeeded", (string?)Page("home")["status"], "saved");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T493 (H4, H6 A): files by the rules of the search, in parts; nothing is left on the disk; the 紀錄 page shows it all.</summary>
    private static void T493ChatFiles()
    {
        var (leaf, a, _, _, files) = S634World();
        var before = Directory.GetFiles(files).ToDictionary(f => f, Sha);
        string shell = NewDir("s634-shell");
        var (window, vm, view, pipe, _) = S634Open(leaf, shell);
        try
        {
            S634On(vm);
            using var chat = S634Paired(vm, view, pipe);
            var allow = vm.Chat.SetRead(a, true);
            Pump(() => allow.IsCompleted);
            var items = ((JsonArray)chat.Invoke("project.content.list", a.Value, new JsonObject { ["kinds"] = new JsonArray("source") })["output"]!["items"]!).ToDictionary(i => (string)i!["name"]!, i => i!);
            JsonObject Read(string name, int from = 0) => chat.Invoke("content.read_text", a.Value, new JsonObject { ["item"] = items[name].DeepClone(), ["offsetChars"] = from });
            int reads = 0;
            vm.Texts!.Reading = _ => reads++;
            var first = Read("清單.txt")["output"]!;
            True(((string)first["text"]!).StartsWith("第一行", StringComparison.Ordinal) && (int)first["nextOffset"]! == 8000, "the first part");
            True(((string)Read("清單.txt", 8000)["output"]!["text"]!).EndsWith("結尾", StringComparison.Ordinal) && reads == 1, "the rest, without reading the file again");
            Eq("%PDF-1.7 封面\n\n第二頁\n%%EOF\n", (string?)Read("報告.pdf")["output"]!["text"], "a PDF's pages");
            Eq("BRIDGE_NOT_READABLE", S634Error(Read("鎖.pdf")), "an encrypted one");
            File.AppendAllText(Path.Combine(files, "清單.txt"), "改過");
            Eq("BRIDGE_NOT_READABLE", S634Error(Read("清單.txt")), "changed since it was registered");
            True(!Directory.Exists(Path.Combine(leaf, "work", "chat")) || Directory.GetFiles(Path.Combine(leaf, "work", "chat")).Length == 0, "no copy is left");
            Eq(0, S633Pdf.Open, "no engine is left");
            True(!File.Exists(vm.Texts.CachePath), "the search cache is not made");
            True(before.Where(f => !f.Key.EndsWith("清單.txt", StringComparison.Ordinal)).All(f => Sha(f.Key) == f.Value), "the files are as they were");

            vm.Navigate(ShellViewModel.HistoryKey);
            Pump(() => S621Has(view, ChatLogView.Open));
            var off = vm.Chat.SetOn(false);
            Pump(() => off.IsCompleted);
            S634Press(view, ChatLogView.Open);
            Pump(() => S621Has(view, ChatLogView.List) && Named<ListBox>(view, ChatLogView.List).ItemCount > 0);
            var lines = Named<ListBox>(view, ChatLogView.List).Items.Cast<string>().ToList();
            Eq(6, lines.Count, "six rows, also while it is off");
            True(lines[0].Contains("讀檔案文字　拒絕（BRIDGE_NOT_READABLE）　甲　Leaf-M1-V8.0-2B（本機）", StringComparison.Ordinal), lines[0]);
            S634Press(view, ChatLogView.Back);
            Pump(() => S621Has(view, DuplexScanPDF.Shell.UI.Records.HistoryPage.Names.Table));
        }
        finally { Close(window, vm); }
    }

    /// <summary>T494: requests without a pause while the window goes on.</summary>
    private static void T494ChatBusyWindow()
    {
        var (leaf, a, _, note, _) = S634World();
        using (var s = WorkspaceService.Open(leaf, NewDir("s634-temp")).Value)
            for (int i = 0; i < 300; i++)
                True(s.Notes.Create(a, "筆記" + i, [NoteEditing.Paragraph(null, "開會 " + new string('字', 2000))]).Ok, "a note");
        var (window, vm, view, pipe, _) = S634Open(leaf);
        try
        {
            S634On(vm);
            using var chat = S634Paired(vm, view, pipe);
            var allow = vm.Chat.SetRead(a, true);
            Pump(() => allow.IsCompleted);
            vm.ShowProjectItem(a.Value, "note", note.Value);
            Pump(() => vm.Projects is { Busy: false, OpenNote: not null });
            double longest = 0;
            var all = Stopwatch.StartNew();
            for (int i = 0; i < 55; i++)
            {
                var t = (i % 3) switch
                {
                    0 => chat.Start("studio.context.get"),
                    1 => chat.Start("search.query", a.Value, new JsonObject { ["query"] = "開會", ["limit"] = 50 }),
                    _ => chat.Start("project.content.list", a.Value),
                };
                while (!t.IsCompleted)
                {
                    var one = Stopwatch.StartNew();
                    Pump(() => true);
                    longest = Math.Max(longest, one.Elapsed.TotalSeconds);
                }
                Eq("succeeded", (string?)t.Result!["result"]!["status"], "request " + i);
            }
            Console.WriteLine($"  note: T494 55 requests in {all.Elapsed.TotalSeconds:0.0}s, longest pause {longest:0.000}s");
            True(longest < 1.5, "the window stays responsive");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T495 (H2 A): the pairing's own file, encrypted by Windows; a broken one is no pairing; every text in both languages.</summary>
    private static void T495ChatPairingFile()
    {
        string dir = NewDir("s634-pair"), path = Path.Combine(dir, ChatBridge.PairingFile);
        var store = new PairingStore(path);
        True(store.Load() is null, "none");
        var made = new Pairing(Guid.NewGuid(), [.. Enumerable.Range(0, 32).Select(i => (byte)i)], new ClientInfo("leaf-desktop", "1.0", "webview"), DateTimeOffset.UtcNow);
        store.Save(made);
        var read = new PairingStore(path).Load()!;
        True(read.Id == made.Id && read.Key.SequenceEqual(made.Key) && read.Client == made.Client, "read again");
        byte[] raw = File.ReadAllBytes(path);
        True(raw.AsSpan().IndexOf(made.Key) < 0 && raw.AsSpan().IndexOf(Encoding.UTF8.GetBytes(Convert.ToBase64String(made.Key))) < 0 && raw.AsSpan().IndexOf("leaf-desktop"u8) < 0, "encrypted");
        Eq(1, Directory.GetFiles(dir).Length, "one file");
        raw[^5] ^= 1;
        File.WriteAllBytes(path, raw);
        True(store.Load() is null, "a broken file is no pairing");
        store.Delete();
        store.Delete();
        Eq(0, Directory.GetFiles(dir).Length, "deleted");
        foreach (string action in BridgeContract.Actions)
            foreach (string language in new[] { ShellText.Zh, ShellText.En })
                True(ShellText.Get(language, "chat.action." + action) is { Length: > 0 } t && t != "chat.action." + action, "a name for " + action);
    }
}
