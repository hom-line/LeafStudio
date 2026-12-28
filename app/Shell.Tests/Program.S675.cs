using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using LeafStem.Engine.Lsp;
using LeafStem.Engine.Processes;
using LeafStem.UI.Workbench;
using WN = LeafStem.UI.Workbench.WorkbenchPage.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.75 T692-T697 (spec _handoff/S6_75_LSP_SPEC_zh_TW.md, L1-L8 A): language servers and the built-in analysis in the 工作台. No
/// real server is on this computer: Shell.Tests itself is a fake one (S675_LSP_MODE says how it behaves, S675_LSP_LOG gets what it heard).</summary>
internal static partial class Program
{
    /// <summary>The Python file of the tests: a function used twice, a name defined twice, and 壞 after an emoji (two UTF-16 units).</summary>
    private const string S675Code = "def leaf_one(x):\n    return x\n\nmany = 1\nmany = 2\ny = leaf_one(1)\ns = \"😀壞\"\n";

    /// <summary>The fake server: answers initialize, hover, completion, definition and references; says 壞 is an error and 注意 a warning.
    /// Modes: normal, split (one byte at a time), junk (a header without a length first), huge (a message too long), crash (dies at the
    /// first file), silent (never answers hover or completion), edit (asks to change files).</summary>
    private static int S675Lsp()
    {
        string mode = Environment.GetEnvironmentVariable("S675_LSP_MODE") ?? "normal";
        string? log = Environment.GetEnvironmentVariable("S675_LSP_LOG");
        void Log(string line) { if (log is not null) File.AppendAllText(log, line + "\n", new UTF8Encoding(false)); }
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        var parser = new LspFrameParser();
        var docs = new Dictionary<string, string>(StringComparer.Ordinal);
        void Write(byte[] frame)
        {
            if (mode == "split") foreach (byte x in frame) { output.WriteByte(x); output.Flush(); }
            else { output.Write(frame); output.Flush(); }
        }
        void Send(object message) => Write(LspJsonRpcTransport.Frame(LspJsonRpcTransport.Serialize(message)));
        string Word(string uri, JsonElement p)
        {
            var at = p.GetProperty("position");
            var lines = docs.GetValueOrDefault(uri, "").Split('\n');
            int l = at.GetProperty("line").GetInt32(), c = at.GetProperty("character").GetInt32();
            if (l >= lines.Length) return "";
            string line = lines[l].TrimEnd('\r');
            int s = Math.Min(c, line.Length), e = s;
            while (s > 0 && (char.IsLetterOrDigit(line[s - 1]) || line[s - 1] == '_')) s--;
            while (e < line.Length && (char.IsLetterOrDigit(line[e]) || line[e] == '_')) e++;
            return line[s..e];
        }
        List<object> Places(string uri, string word, Func<string, int, bool> which)
        {
            var found = new List<object>();
            var lines = docs.GetValueOrDefault(uri, "").Split('\n');
            for (int l = 0; l < lines.Length && word.Length > 0; l++)
                for (int c = lines[l].IndexOf(word, StringComparison.Ordinal); c >= 0; c = lines[l].IndexOf(word, c + 1, StringComparison.Ordinal))
                {
                    bool alone = (c == 0 || !(char.IsLetterOrDigit(lines[l][c - 1]) || lines[l][c - 1] == '_'))
                        && (c + word.Length == lines[l].Length || !(char.IsLetterOrDigit(lines[l][c + word.Length]) || lines[l][c + word.Length] == '_'));
                    if (alone && which(lines[l], c)) found.Add(new { uri, range = new { start = new { line = l, character = c }, end = new { line = l, character = c + word.Length } } });
                }
            return found;
        }
        void Diagnose(string uri)
        {
            var list = new List<object>();
            var lines = docs[uri].Split('\n');
            for (int l = 0; l < lines.Length; l++)
                foreach (var (sign, severity, message) in new[] { ("壞", 1, "壞字"), ("注意", 2, "注意這裡") })
                    for (int c = lines[l].IndexOf(sign, StringComparison.Ordinal); c >= 0; c = lines[l].IndexOf(sign, c + 1, StringComparison.Ordinal))
                        list.Add(new { range = new { start = new { line = l, character = c }, end = new { line = l, character = c + sign.Length } }, severity, message, source = "fake" });
            if (mode == "junk") Write("Content-Type: x\r\n\r\n"u8.ToArray());
            if (mode == "huge") Write(Encoding.ASCII.GetBytes("Content-Length: 100000000\r\n\r\n"));
            Send(new { jsonrpc = "2.0", method = "textDocument/publishDiagnostics", @params = new { uri, diagnostics = list } });
        }
        Log("start " + Environment.ProcessId);
        var buffer = new byte[65536];
        while (true)
        {
            int n = input.Read(buffer);
            if (n <= 0) return 0;
            parser.Append(buffer.AsSpan(0, n));
            while (parser.TryReadMessage(out string json))
            {
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;
                string? method = root.TryGetProperty("method", out var m) ? m.GetString() : null;
                var id = root.TryGetProperty("id", out var i) ? i.Clone() : default;
                var p = root.TryGetProperty("params", out var pp) ? pp.Clone() : default;
                if (method is null)
                {
                    Log("reply " + id.GetRawText() + " " + (root.TryGetProperty("result", out var r) ? r.GetRawText() : ""));
                    continue;
                }
                Log(method);
                void Reply(object? result) => Send(new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = JsonSerializer.Deserialize<object>(id.GetRawText()), ["result"] = result });
                string Uri() => p.GetProperty("textDocument").GetProperty("uri").GetString()!;
                switch (method)
                {
                    case "initialize":
                        Reply(new { capabilities = new { textDocumentSync = 1, hoverProvider = true, completionProvider = new { triggerCharacters = new[] { "." } }, definitionProvider = true, referencesProvider = true } });
                        break;
                    case "initialized":
                        break;
                    case "textDocument/didOpen":
                        if (mode == "crash") return 3;
                        docs[Uri()] = p.GetProperty("textDocument").GetProperty("text").GetString()!;
                        Log("text " + docs[Uri()].Length);
                        Diagnose(Uri());
                        // codex675 #19: a real change, at the start of the file
                        if (mode == "edit" && docs.Count == 1)
                            Send(new { jsonrpc = "2.0", id = "e1", method = "workspace/applyEdit", @params = new { label = "fix", edit = new { changes = new Dictionary<string, object>
                            {
                                [Uri()] = new[] { new { range = new { start = new { line = 0, character = 0 }, end = new { line = 0, character = 0 } }, newText = "import os  # 改了\n" } }
                            } } } });
                        if (mode == "edit" && docs.Count == 1)
                            Send(new { jsonrpc = "2.0", id = "s1", method = "window/showDocument", @params = new { uri = "https://example.invalid/leaf", external = true, takeFocus = true } });
                        break;
                    case "textDocument/didChange":
                        docs[Uri()] = p.GetProperty("contentChanges")[0].GetProperty("text").GetString()!;
                        Diagnose(Uri());
                        break;
                    case "textDocument/hover":
                        if (mode == "silent") break;
                        string word = Word(Uri(), p);
                        Reply(word.Length == 0 ? null : new { contents = new { kind = "markdown", value = "```python\n葉 " + word + "\n```" } });
                        break;
                    case "textDocument/completion":
                        if (mode == "silent") break;
                        Reply(new { isIncomplete = false, items = new object[] { new { label = "葉子" }, new { label = "leaf_one", detail = "function" } } });
                        break;
                    case "textDocument/definition":
                        string name = Word(Uri(), p);
                        Reply(Places(Uri(), name, (line, c) => line.TrimStart().StartsWith("def " + name, StringComparison.Ordinal) || line.StartsWith(name + " =", StringComparison.Ordinal) && c == 0));
                        break;
                    case "textDocument/references":
                        Reply(Places(Uri(), Word(Uri(), p), (_, _) => true));
                        break;
                    case "shutdown":
                        Reply(null);
                        break;
                    case "exit":
                        return 0;
                    default:
                        if (id.ValueKind != JsonValueKind.Undefined) Reply(null);
                        break;
                }
            }
        }
    }

    /// <summary>A fake "basedpyright-langserver.cmd" (the first Python server Leaf looks for) in a folder put first on the PATH.</summary>
    private sealed class S675Server : IDisposable
    {
        private static readonly string[] Names = ["PATH", "S675_LSP_MODE", "S675_LSP_LOG"];
        private readonly Dictionary<string, string?> _kept = Names.ToDictionary(n => n, Environment.GetEnvironmentVariable);
        public string Dir { get; }
        public string Log { get; }

        public S675Server(string mode = "normal", string? dir = null, string name = "basedpyright-langserver.cmd", string body = "")
        {
            Dir = dir ?? NewDir("s675-server");
            Directory.CreateDirectory(Dir);
            Log = Path.Combine(NewDir("s675-log"), "log.txt");
            File.WriteAllText(Path.Combine(Dir, name), body.Length > 0 ? body : "@\"" + S674Exe + "\" --s675-lsp %*\r\n", new UTF8Encoding(false));
            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            Environment.SetEnvironmentVariable("PATH", string.Join(Path.PathSeparator, Dir, Path.Combine(windows, "System32"), windows));          // no real server of this computer
            Environment.SetEnvironmentVariable("S675_LSP_MODE", mode);
            Environment.SetEnvironmentVariable("S675_LSP_LOG", Log);
        }

        public string[] Heard => File.Exists(Log) ? File.ReadAllLines(Log) : [];

        public void Dispose()
        {
            foreach (var (name, value) in _kept) Environment.SetEnvironmentVariable(name, value);
        }
    }

    /// <summary>The fake server's own process (its last start).</summary>
    private static int S675Pid(S675Server server)
    {
        True(S672Until(() => server.Heard.Any(l => l.StartsWith("start ", StringComparison.Ordinal)), 10), "the fake server started");
        return int.Parse(server.Heard.Last(l => l.StartsWith("start ", StringComparison.Ordinal))[6..], System.Globalization.CultureInfo.InvariantCulture);
    }

    private static bool S675Gone(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return process.HasExited;
        }
        catch (ArgumentException) { return true; }
    }

    /// <summary>A folder with a.py (<see cref="S675Code"/>).</summary>
    private static string S675Folder(string name)
    {
        string root = NewDir(name);
        S621Write(Path.Combine(root, "a.py"), S675Code);
        return root;
    }

    private static void S675Settle(S662Bench b)
    {
        Pump(() => true);
        True(S672Until(() => b.W.LspWorking == 0 && b.W.Working == 0, 30), "the language part is done");
        Pump(() => true);
    }

    private static string S675Status(S662Bench b) => ((TextBlock)Named<Button>(S673Page(b), WN.LspNote).Content!).Text ?? "";

    /// <summary>Opens a.py, answers the first card (啟動 or 只用內建分析) and waits for the server.</summary>
    private static void S675Start(S662Bench b, string? path = null, int? answer = 0)
    {
        S661Do(b.W, b.W.OpenFile(path ?? b.Path("a.py")));
        if (answer is { } choice)
        {
            True(S672Until(() => b.W.Asking is not null, 20), "the first time it asks: " + b.W.LspStatus(b.W.Active).Key + " working " + b.W.LspWorking + " manager " + (b.W.LspManager is null ? "none" : b.W.LspManager.ProblemOf("python") ?? "ok") + " active " + b.W.Active?.FullPath + " root " + b.W.Root);
            True(S662Answer(b, choice).Contains("basedpyright", StringComparison.Ordinal), "the card names the server");
        }
        S675Settle(b);
    }

    private static bool S675Served(S662Bench b) => S672Until(() => b.W.LspManager?.Has(b.W.Active!.FullPath) == true, 20);

    /// <summary>T692 (L1-L3 A, K5 A): nothing starts while the switch is off; the first time a card; 只用內建分析 is kept for the folder; a server
    /// in the open folder is not used (by the PATH), unless the person chose it; a .cmd with signs cmd.exe reads is not started.</summary>
    private static void T692Safety()
    {
        string root = S675Folder("s675-safety");
        var server = new S675Server();          // off the PATH again before the next folders
        S662Bench b;
        try { b = S672Open(root, allowed: false); }
        catch
        {
            server.Dispose();
            throw;
        }
        try
        {
            S661Do(b.W, b.W.OpenFile(b.Path("a.py")));
            S675Settle(b);
            True(b.W.Asking is null && server.Heard.Length == 0 && StemProcess.Running.Count == 0, "off: nothing asks, nothing runs");
            Eq(b.W.T("workbench.lsp.off"), S675Status(b), "off: the status says why");

            True(S672Wait(b.Vm.RunSwitch.Set(true)), "on");
            True(S672Until(() => b.W.Asking is not null, 20), "on: the card");
            string card = S662Answer(b, 1);
            True(card.Contains(b.W.T("workbench.lsp.start"), StringComparison.Ordinal) || card.Contains("basedpyright", StringComparison.Ordinal), "the card: " + card);
            S675Settle(b);
            True(server.Heard.Length == 0 && b.W.Asking is null, "只用內建分析: nothing ran");
            Eq(b.W.T("workbench.lsp.declined"), S675Status(b), "kept for this folder");
            S661Do(b.W, b.W.OpenFile(b.Path("a.py")));
            S675Settle(b);
            True(b.W.Asking is null, "not asked again");

            b.W.LspAgain();          // 重新啟動語言伺服器: asked again
            True(S672Until(() => b.W.Asking is not null, 20), "asked again after 重新啟動");
            S662Answer(b, 0);
            S675Settle(b);
            True(S675Served(b), "啟動: the server has the file");
            Eq(string.Format(System.Globalization.CultureInfo.CurrentCulture, b.W.T("workbench.lsp.on"), "basedpyright"), S675Status(b), "the status names the server");
            True(server.Heard.Contains("initialize") && server.Heard.Contains("textDocument/didOpen"), "it heard the file");
            True(server.Heard.Contains("text " + S675Code.Length), "all of the text: " + string.Join("|", server.Heard));

            True(S672Wait(b.Vm.RunSwitch.Set(false)), "off again");
            True(S672Until(() => StemProcess.Running.Count == 0, 10), "off: the server ended");
            Eq(b.W.T("workbench.lsp.off"), S675Status(b), "off again: said");
        }
        finally
        {
            S672Close(b);
            server.Dispose();
        }

        // a server the open folder brings is not used: its folder on the PATH, a link to it, and .venv\Scripts
        string inside = S675Folder("s675-inside");
        string marker = Path.Combine(NewDir("s675-marker"), "ran.txt");
        string planted = "@echo x>\"" + marker + "\"\r\n";
        using (new S675Server(dir: Path.Combine(inside, "tools"), body: planted))
        using (new S675Server(dir: Path.Combine(inside, ".venv", "Scripts"), name: "pyright-langserver.cmd", body: planted))
        {
            var c = S672Open(inside, allowed: true);
            try
            {
                S661Do(c.W, c.W.OpenFile(c.Path("a.py")));
                S675Settle(c);
                True(c.W.Asking is null && !File.Exists(marker), "not asked, nothing of the folder ran");
                Eq(c.W.T("workbench.lsp.none"), S675Status(c), "no server: built-in");

                // K5 A: the person chose one in the folder
                string mine = Path.Combine(inside, ".venv", "Scripts", "my-server.cmd");
                File.WriteAllText(mine, "@\"" + S674Exe + "\" --s675-lsp %*\r\n");
                c.W.ChooseServer("python", mine);
                True(S672Until(() => c.W.Asking is not null, 20), "chosen: asked");
                S662Answer(c, 0);
                S675Settle(c);
                True(S675Served(c), "the chosen one runs, also in the folder");
                Eq(string.Format(System.Globalization.CultureInfo.CurrentCulture, c.W.T("workbench.lsp.on"), "my-server"), S675Status(c), "named");
                True(File.ReadAllText(c.W.LspChoices!).Contains("my-server.cmd", StringComparison.Ordinal), "the choice is kept");
                c.W.ChooseServer("python", null);
                S675Settle(c);
                True(S672Until(() => StemProcess.Running.Count == 0, 10) && !File.ReadAllText(c.W.LspChoices!).Contains("my-server", StringComparison.Ordinal), "found by itself again: the chosen one ended");
            }
            finally { S672Close(c); }
        }

        // L3 A: a .cmd whose path has & is not given to cmd.exe
        string odd = S675Folder("s675-odd");
        using (new S675Server(dir: Path.Combine(NewDir("s675-cmd"), "a&b ^x"), body: planted))
        {
            var d = S672Open(odd, allowed: true);
            try
            {
                S661Do(d.W, d.W.OpenFile(d.Path("a.py")));
                S675Settle(d);
                True(d.W.Asking is null, "not asked: it would not start");
                True(!File.Exists(marker), "the .cmd did not run");
                Eq(d.W.T("workbench.lsp.cmd"), S675Status(d), "said why");
            }
            finally { S672Close(d); }
        }
        True(LspServerSafety.CmdUnsafe(@"C:\a\s.cmd", ["--x%PATH%"]) && LspServerSafety.CmdUnsafe(@"C:\a(b)\s.bat", []) && !LspServerSafety.CmdUnsafe(@"C:\a&b\s.exe", ["&"]),
            "only .cmd and .bat go through cmd.exe");
    }

    /// <summary>T693 (L4-L6 A): problems with the right columns after an emoji, the count, F8; hover; completion after "." and with Ctrl+I;
    /// F12 to one place and to the list of two, Alt+F7, Ctrl+- back; typing sends the text again.</summary>
    private static void T693Features()
    {
        string root = S675Folder("s675-features");
        using var server = new S675Server();
        var b = S672Open(root, allowed: true);
        try
        {
            S675Start(b);
            True(S675Served(b), "served");
            var page = S673Page(b);
            var tab = b.W.Active!;
            True(S672Until(() => b.W.ProblemsOf(tab).Count == 1, 10), "the error came");
            var problem = b.W.ProblemsOf(tab)[0];
            var (start, end) = CodeView.Span(tab.Document!, problem);
            Eq("壞", tab.Document!.GetText(start, end - start), "after an emoji the column is right (UTF-16)");
            Eq(1, problem.Severity, "an error");
            True(Named<Button>(page, WN.Problems).IsVisible, "the count is shown");
            Eq(string.Format(System.Globalization.CultureInfo.CurrentCulture, b.W.T("workbench.problems.count"), 1, 0), ((TextBlock)Named<Button>(page, WN.Problems).Content!).Text, "1 error");

            S662Press(b, PhysicalKey.F8);
            Eq(start, b.Editor.SelectionStart, "F8: to the problem");
            True(Named<TextBlock>(page, WN.ProblemHere).Text!.Contains("壞字", StringComparison.Ordinal), "its words in the status bar");

            var hover = S672Wait(b.W.HoverAt(tab, 0, 6));
            Eq("```python\n葉 leaf_one\n```", hover, "hover: the server's words");

            // editing: typing sends the text, a warning comes
            S661Do(b.W, b.W.SetEditing(tab, true));
            b.Editor.TextArea.Focus();
            Pump(() => b.Editor.TextArea.IsKeyboardFocusWithin);
            S662Type(b, "# 注意\n", 0);
            True(S672Until(() => b.W.ProblemsOf(tab).Any(p => p.Severity == 2), 10), "the warning came after typing");
            True(server.Heard.Contains("textDocument/didChange"), "the change was sent");

            // completion after "."
            int lineEnd = tab.Document.GetLineByNumber(tab.Document.LineCount).Offset;
            S662Type(b, "y", lineEnd);
            S662Type(b, ".");          // the "." alone, as a key gives it
            True(S672Until(() => page.Code.Completion is not null, 10), "the list opened after .");
            var words = page.Code.Completion!.CompletionList.CompletionData.Select(d => d.Text).ToList();
            True(words.Contains("葉子") && words.Contains("leaf_one"), "the server's words: " + string.Join(",", words));
            S662Press(b, PhysicalKey.Enter);
            True(tab.Document.Text.Contains("y.leaf_one", StringComparison.Ordinal), "Enter takes the first word (in the server's order)");
            page.Code.Completion?.Close();
            S662Press(b, PhysicalKey.I, RawInputModifiers.Control);
            True(S672Until(() => page.Code.Completion is not null, 10), "Ctrl+I opens it");
            S662Press(b, PhysicalKey.Escape);
            True(S672Until(() => page.Code.Completion is null, 5), "Esc closes it");

            // F12 to one place
            int call = tab.Document.Text.IndexOf("leaf_one(1)", StringComparison.Ordinal) + 2;
            b.Editor.Select(call, 0);
            S662Press(b, PhysicalKey.F12);
            S675Settle(b);
            True(S672Until(() => b.Editor.SelectionStart == tab.Document.Text.IndexOf("leaf_one", StringComparison.Ordinal), 10), "F12: to the definition, the name chosen");
            S662Press(b, PhysicalKey.Minus, RawInputModifiers.Control);
            S675Settle(b);
            True(S672Until(() => b.Editor.CaretOffset == call, 10), "Ctrl+-: back where F12 was pressed");

            // F12 to two places: listed in 搜尋
            b.Editor.Select(tab.Document.Text.IndexOf("many = 2", StringComparison.Ordinal) + 1, 0);
            S662Press(b, PhysicalKey.F12);
            S675Settle(b);
            True(S672Until(() => b.W.Pane == WorkbenchPane.Search, 10), "two: 搜尋 shows them");
            Eq(string.Format(System.Globalization.CultureInfo.CurrentCulture, b.W.T("workbench.lsp.definitions.of"), "many", 2), b.W.Search.Note(), "its title");
            Eq(3, b.W.Search.Rows.Count, "a.py and its two places");

            // Alt+F7
            b.Editor.TextArea.Focus();
            b.Editor.Select(call, 0);
            S662Press(b, PhysicalKey.F7, RawInputModifiers.Alt);
            S675Settle(b);
            True(S672Until(() => b.W.Search.Note().Contains("leaf_one", StringComparison.Ordinal), 10), "Alt+F7: the references");
            Eq(string.Format(System.Globalization.CultureInfo.CurrentCulture, b.W.T("workbench.lsp.uses.of"), "leaf_one", 3), b.W.Search.Note(), "three references (y.leaf_one was completed)");
            var first = b.W.Search.Rows[1].Hit!;
            Eq("leaf_one", first.Found, "the place is the name");
        }
        finally { S672Close(b); }
        True(S672Until(() => StemProcess.Running.Count == 0, 10), "closed: no server is left");
    }

    /// <summary>T694 (spec 4): split messages, a header without a length, a message too long, a server that dies (3 times: not again), one
    /// that never answers (2 s, the window goes on).</summary>
    private static void T694Robust()
    {
        foreach (string mode in new[] { "split", "junk" })
        {
            string root = S675Folder("s675-" + mode);
            using var server = new S675Server(mode);
            var b = S672Open(root, allowed: true);
            try
            {
                S675Start(b);
                True(S672Until(() => b.W.ProblemsOf(b.W.Active).Count == 1, 15), mode + ": the problem came");
                Eq("```python\n葉 leaf_one\n```", S672Wait(b.W.HoverAt(b.W.Active!, 0, 6)), mode + ": hover");
            }
            finally { S672Close(b); }
        }

        string silentRoot = S675Folder("s675-silent");
        using (new S675Server("silent"))
        {
            var b = S672Open(silentRoot, allowed: true);
            try
            {
                S675Start(b);
                True(S675Served(b), "served");
                var clock = Stopwatch.StartNew();
                var asking = b.W.HoverAt(b.W.Active!, 0, 6);
                int rounds = 0;
                while (!asking.IsCompleted) { Pump(() => true); rounds++; Thread.Sleep(10); True(clock.Elapsed.TotalSeconds < 10, "it gives up"); }
                True(asking.Result is null && clock.Elapsed.TotalSeconds is >= 1.5 and < 6, "no answer: nothing after about 2 s: " + clock.Elapsed.TotalSeconds);
                True(rounds > 20, "the window went on meanwhile");
                var words = S672Wait(b.W.CompleteAt(b.W.Active!, 0, 1));
                Eq(0, words.Count, "completion: nothing");
            }
            finally { S672Close(b); }
        }

        foreach (string mode in new[] { "crash", "huge" })
        {
            string root = S675Folder("s675-" + mode);
            using var server = new S675Server(mode);
            var b = S672Open(root, allowed: true);
            try
            {
                S675Start(b);
                for (int i = 0; i < 6 && b.W.LspManager?.ProblemOf("python") is null; i++)
                {
                    True(S672Until(() => b.W.LspManager?.Has(b.W.Active!.FullPath) != true && StemProcess.Running.Count == 0, 15), mode + ": it ended");
                    S661Do(b.W, b.W.OpenFile(b.Path("a.py")));          // the file again: started again
                    S675Settle(b);
                }
                Eq(LspProblem.Crashed, b.W.LspManager?.ProblemOf("python"), mode + ": after 3 it is not started again");
                Eq(LocalLspClientManager.MostCrashes, server.Heard.Count(l => l.StartsWith("start ", StringComparison.Ordinal)), mode + ": started 3 times");
                Eq(b.W.T("workbench.lsp.crashed"), S675Status(b), mode + ": said");
                True(S672Until(() => StemProcess.Running.Count == 0, 10), mode + ": nothing runs");
            }
            finally { S672Close(b); }
        }
    }

    /// <summary>T695 (L8 A, spec 3): a server that asks to change files is told no and nothing changes; another folder, the switch off and the
    /// window closed end the server.</summary>
    private static void T695Ends()
    {
        string root = S675Folder("s675-edit");
        using var server = new S675Server("edit");
        var b = S672Open(root, allowed: true);
        bool closed = false;
        try
        {
            S675Start(b);
            int first = S675Pid(server);
            True(S672Until(() => server.Heard.Any(l => l.StartsWith("reply \"e1\"", StringComparison.Ordinal)), 10), "the client answered the edit");
            string reply = server.Heard.First(l => l.StartsWith("reply \"e1\"", StringComparison.Ordinal));
            True(reply.Contains("\"applied\":false", StringComparison.Ordinal), "told no: " + reply);
            True(S672Until(() => b.W.Message == b.W.T("workbench.lsp.refused"), 10), "the person is told");
            Eq(1, b.W.LspManager!.RefusedEdits, "once");
            Eq(S675Code, File.ReadAllText(b.Path("a.py")), "the file did not change");
            Eq(S675Code, b.W.Active!.Document!.Text, "nor its text in the workbench");
            True(S672Until(() => server.Heard.Any(l => l.StartsWith("reply \"s1\"", StringComparison.Ordinal)), 10), "the client answered: show a page");
            True(server.Heard.First(l => l.StartsWith("reply \"s1\"", StringComparison.Ordinal)).Contains("\"success\":false", StringComparison.Ordinal), "told no: nothing is opened");
            Eq(1, b.W.Tabs.Count, "no tab was opened");

            // another folder: its a.py has nothing wrong, so a problem shown there would be one of the old folder
            string other = S675Folder("s675-other");
            S621Write(Path.Combine(other, "a.py"), "x = 1\n");
            S661Do(b.W, b.W.OpenFolder(other));
            True(S672Until(() => StemProcess.Running.Count == 0 && S675Gone(first), 10), "another folder: the server and its program ended");
            S675Start(b, Path.Combine(other, "a.py"));
            True(S675Served(b) && StemProcess.Running.Count == 1, "the new folder has its own");
            S675Settle(b);
            Eq(0, b.W.ProblemsOf(b.W.Active).Count, "nothing of the old folder is shown");
            int second = S675Pid(server);
            True(second != first, "a new program");

            // the window closed, before the tests' own clean-up
            S662Close(b);
            closed = true;
            True(S672Until(() => StemProcess.Running.Count == 0 && S675Gone(second), 10), "the window closed: no server is left");
        }
        finally
        {
            if (closed)
            {
                StemProcess.Allowed = false;
                Pump(() => StemProcess.Running.Count == 0, 10);
            }
            else S672Close(b);
        }
    }

    /// <summary>T696 (L7 A): with no server: F12 to another file, Alt+F7 in all files, completion with the file's words and keywords, hover with
    /// the line; JSON and brackets with the switch off; Python's syntax only with it on, by python -I (an ast.py of the folder or PYTHONPATH is
    /// not run); no file a link leads to is read.</summary>
    private static void T696BuiltIn()
    {
        string root = NewDir("s675-builtin");
        S621Write(Path.Combine(root, "lib.py"), "def 葉_find(x):\n    return x\n");
        S621Write(Path.Combine(root, "main.py"), "from lib import 葉_find\n\nprint(葉_find(1))\nprint(葉_find(2))\n");
        S621Write(Path.Combine(root, "bad.json"), "{\"a\": 1,,}\n");
        S621Write(Path.Combine(root, "broken.py"), "def f(:\n    pass\n");
        string marker = Path.Combine(NewDir("s675-ast"), "ran.txt");
        S621Write(Path.Combine(root, "ast.py"), "open(r'" + marker + "', 'w').write('x')\n");
        string kept = Environment.GetEnvironmentVariable("PYTHONPATH") ?? "";
        var b = S672Open(root, allowed: false);
        try
        {
            Environment.SetEnvironmentVariable("PYTHONPATH", root);          // in the try: put back whatever happens
            var page = S673Page(b);
            S661Do(b.W, b.W.OpenFile(b.Path("bad.json")));
            S675Settle(b);
            True(b.W.ProblemsOf(b.W.Active).Count == 1 && b.W.ProblemsOf(b.W.Active)[0].BuiltIn, "JSON: a problem with the switch off");
            Eq(b.W.T("workbench.lsp.builtin"), S675Status(b), "built-in");
            S661Do(b.W, b.W.OpenFile(b.Path("broken.py")));
            S675Settle(b);
            True(!b.W.ProblemsOf(b.W.Active).Any(p => p.Message.Contains("SyntaxError", StringComparison.Ordinal) || p.Source == "SyntaxError"), "off: python did not run");
            True(StemProcess.Running.Count == 0, "off: nothing runs");

            S661Do(b.W, b.W.OpenFile(b.Path("main.py")));
            S675Settle(b);
            var tab = b.W.Active!;
            int use = tab.Document!.Text.IndexOf("葉_find(1)", StringComparison.Ordinal) + 1;
            b.Editor.TextArea.Focus();
            b.Editor.Select(use, 0);
            S662Press(b, PhysicalKey.F12);
            S675Settle(b);
            True(S672Until(() => b.W.Active?.FileName == "lib.py", 10), "F12: to the other file");
            True(S672Until(() => b.W.Message == b.W.T("workbench.lsp.guess"), 10), "said: maybe not right (after the file is open)");
            Eq(4, b.Editor.SelectionStart, "the name is chosen");
            S662Press(b, PhysicalKey.Minus, RawInputModifiers.Control);
            S675Settle(b);
            True(S672Until(() => b.W.Active?.FileName == "main.py" && b.Editor.CaretOffset == use, 10), "Ctrl+-: back");

            S662Press(b, PhysicalKey.F7, RawInputModifiers.Alt);
            S675Settle(b);
            True(S672Until(() => b.W.Search.Rows.Count > 0, 10), "Alt+F7: listed");
            Eq(string.Format(System.Globalization.CultureInfo.CurrentCulture, b.W.T("workbench.lsp.uses.of"), "葉_find", 4) + "  " + b.W.T("workbench.lsp.guess"), b.W.Search.Note(), "four, in both files, maybe not right");

            var words = S672Wait(b.W.CompleteAt(tab, 1, 0));          // the empty line: the word at the cursor itself is not offered
            True(words.Any(w => w.Label == "葉_find") && words.Any(w => w.Label == "print") && words.Any(w => w.Label == "def" && w.Detail == b.W.T("workbench.lsp.keyword")), "completion: words and keywords");
            string? hover = S672Wait(b.W.HoverAt(b.W.Tabs.First(t => t.FileName == "lib.py"), 0, 6));
            Eq("def 葉_find(x):\n" + b.W.T("workbench.lsp.guess"), hover, "hover: the line");

            // on: Python's syntax, by python -I
            if (LeafStem.Engine.Terminal.LocalProcessRunnerService.FindProgram("python") is null) Console.WriteLine("  T696: no python, the syntax check is NOT_RUN");
            else
            {
                True(S672Wait(b.Vm.RunSwitch.Set(true)), "on");
                S661Do(b.W, b.W.OpenFile(b.Path("broken.py")));
                S675Settle(b);
                True(S672Until(() => b.W.ProblemsOf(b.W.Active).Any(p => p.Source == "SyntaxError"), 15), "on: python found the mistake");
                var syntax = b.W.ProblemsOf(b.W.Active).First(p => p.Source == "SyntaxError");
                Eq(0, syntax.Line0, "on its line");
                True(!File.Exists(marker), "the folder's ast.py did not run (python -I)");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("PYTHONPATH", kept.Length == 0 ? null : kept);
            S672Close(b);
        }

        // a link out of the folder is not read
        string linked = NewDir("s675-linked");
        string outside = NewDir("s675-outside");
        S621Write(Path.Combine(outside, "far.py"), "def 葉_find(x):\n    pass\n");
        S621Write(Path.Combine(linked, "main.py"), "print(葉_find(1))\n");
        if (S675Junction(Path.Combine(linked, "away"), outside))
        {
            var c = S672Open(linked, allowed: false);
            try
            {
                S661Do(c.W, c.W.OpenFile(c.Path("main.py")));
                var places = S672Wait(c.W.PlacesAt(c.W.Active!, 7, uses: false));
                Eq(0, places.Hits.Count, "nothing through the link");
            }
            finally { S672Close(c); }
        }
        else Console.WriteLine("  T696: no junction could be made, NOT_RUN");
    }

    private static bool S675Junction(string link, string target)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe")) { UseShellExecute = false, CreateNoWindow = true };
        foreach (string a in new[] { "/d", "/c", "mklink", "/J", link, target }) start.ArgumentList.Add(a);
        using var p = Process.Start(start)!;
        p.WaitForExit(10_000);
        return Directory.Exists(link);
    }

    /// <summary>T697 (K9 A, spec 3): the new keys are in the list and only in the workbench; Ctrl+- is read; texts in Chinese and English; the
    /// Python check runs with -I; servers are told files may not be changed.</summary>
    private static void T697Rules()
    {
        var b = S662Open(NewDir("s675-rules"));
        try
        {
            var mine = b.Vm.Actions.All.Where(a => a.Id.StartsWith("workbench.lsp.", StringComparison.Ordinal) || a.Id.StartsWith("workbench.problem.", StringComparison.Ordinal)).ToList();
            foreach (var (id, keys) in new[] { ("workbench.lsp.definition", "F12"), ("workbench.lsp.uses", "Alt+F7"), ("workbench.lsp.back", "Ctrl+-"), ("workbench.problem.next", "F8"),
                         ("workbench.problem.previous", "Shift+F8"), ("workbench.lsp.complete", "Ctrl+I") })
                Eq(keys, string.Join(",", mine.Single(a => a.Id == id).Keys), id);
            True(mine.All(a => a.Place == DuplexScanPDF.Shell.UI.ShellViewModel.WorkbenchKey), "only in the workbench");
            True(DuplexScanPDF.Shell.UI.Design.LeafActions.Parse("Ctrl+-").Any(k => k.Key == Avalonia.Input.Key.OemMinus) && DuplexScanPDF.Shell.UI.Design.LeafActions.Parse("Ctrl+-").Any(k => k.Key == Avalonia.Input.Key.Subtract), "Ctrl+- on both keys");

            // codex675 #18: the place of a bracket past a comment and a string, in UTF-16 units
            var bracket = LeafStem.Engine.CodeIntel.LocalDiagnosticsService.CheckWholeFileBracketBalance("x.js", "/* 註解\n 😀 */ s = \"葉(\"; f(", ".js");
            True(bracket is { Line: 2, Column: 19 }, "the open bracket after the comment and the string: " + bracket?.Line + "," + bracket?.Column);
            var three = LeafStem.Engine.CodeIntel.LocalDiagnosticsService.CheckWholeFileBracketBalance("x.py", "s = '''a\nb''' + )", ".py");
            True(three is { Line: 2, Column: 8 }, "after Python's three quotes: " + three?.Line + "," + three?.Column);

            // codex675 #4: the PATH a server gets has no folder of the open folder, nor a relative one
            string folder = NewDir("s675-clean"), venv = Path.Combine(folder, ".venv", "Scripts"), outside = NewDir("s675-out");
            Directory.CreateDirectory(venv);
            string clean = LeafStem.Engine.Lsp.LspServerSafety.CleanPath(string.Join(Path.PathSeparator, venv, "relative", outside, folder), folder, null);
            Eq(outside, clean, "only the folder outside");
            Eq(venv + Path.PathSeparator + outside, LeafStem.Engine.Lsp.LspServerSafety.CleanPath(string.Join(Path.PathSeparator, venv, outside), folder, venv), "a chosen server's folder stays");
        }
        finally { S662Close(b); }
        string repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string check = File.ReadAllText(Path.Combine(repo, "app", "LeafStem.Engine", "CodeIntel", "LocalDiagnosticsService.cs"));
        True(check.Contains("psi.ArgumentList.Add(\"-I\");", StringComparison.Ordinal), "python -I");
        string manager = File.ReadAllText(Path.Combine(repo, "app", "LeafStem.Engine", "Lsp", "LocalLspClientManager.cs"));
        True(manager.Contains("applyEdit = false", StringComparison.Ordinal) && manager.Contains("LspServerSafety.Find(group, env, _overrides, workspaceRoot)", StringComparison.Ordinal), "no edits; none of the folder");
        foreach (string key in new[] { "workbench.lsp.first", "workbench.lsp.none", "workbench.problems.count", "workbench.lsp.definition" })
            True(DuplexScanPDF.Dsp.ShellText.English.ContainsKey(key) && DuplexScanPDF.Dsp.ShellText.Get(DuplexScanPDF.Dsp.ShellText.Zh, key) != key, key + " in both");
    }

    /// <summary>Screenshots: squiggles, the hover, the completion list, the status bar; light and dark; Chinese, English, Arabic (right to left).</summary>
    private static void S675Shots(string dir)
    {
        string root = S675Folder("s675-shots");
        using var server = new S675Server();
        var b = S672Open(root, allowed: true);
        try
        {
            (b.Window.Width, b.Window.Height) = (1280, 800);
            S675Start(b);
            var tab = b.W.Active!;
            S672Until(() => b.W.ProblemsOf(tab).Count == 1, 10);
            S661Do(b.W, b.W.SetEditing(tab, true));
            var page = S673Page(b);
            foreach (var (theme, variant) in new[] { ("light", Avalonia.Styling.ThemeVariant.Light), ("dark", Avalonia.Styling.ThemeVariant.Dark) })
            {
                b.Window.RequestedThemeVariant = variant;
                foreach (string language in new[] { DuplexScanPDF.Dsp.ShellText.Zh, "en", "ar" })
                {
                    b.Vm.SetLanguage(language);
                    Pump(() => b.View.CurrentPage is WorkbenchPage { IsArrangeValid: true });
                    page = S673Page(b);
                    page.StepProblem(1, first: true);
                    b.Editor.TextArea.Focus();
                    b.Editor.Select(tab.Document!.TextLength, 0);
                    S662Press(b, PhysicalKey.I, RawInputModifiers.Control);
                    S672Until(() => page.Code.Completion is not null, 5);
                    for (int i = 0; i < 6; i++)
                    {
                        Pump(() => true);
                        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                    }
                    using var frame = b.Window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                    frame.Save(Path.Combine(dir, $"{theme}-{(language == DuplexScanPDF.Dsp.ShellText.Zh ? "zh" : language)}.png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    page.Code.Completion?.Close();
                }
            }
        }
        finally { S672Close(b); }
    }
}
