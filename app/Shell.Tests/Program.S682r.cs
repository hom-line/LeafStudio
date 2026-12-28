using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.AiPrograms;
using LeafStem.Engine.History;
using LeafStem.UI.Workbench;
using Microsoft.Win32;
using RN = DuplexScanPDF.Shell.UI.AiPrograms.AiRegisterCard.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.82b T740-T744 (spec _handoff/S6_82b_REGISTER_QUICKEDIT_SPEC_zh_TW.md, E1-E5 A): Leaf written into AI programs'
/// settings, the right-click menu's 快速編輯 and its window. Only test folders and a test key of the registry are used.</summary>
internal static partial class Program
{
    private const string S682rExe = @"C:\Program Files\葉 Leaf\Leaf Studio.exe";

    private static AiRegistrar S682rRegistrar(out string home, out string app, out string back, string exe = S682rExe)
    {
        home = NewDir("s682r-home");
        app = NewDir("s682r-app");
        back = NewDir("s682r-back");
        var clock = new DateTime(2026, 12, 23, 12, 0, 0);
        return new AiRegistrar(home, app, exe, back, () => clock = clock.AddMilliseconds(1));
    }

    private static AiTarget S682rT(string id) => AiRegistrar.Targets.Single(t => t.Id == id);

    private static JsonObject S682rItem(string path, string root = "mcpServers") => JsonNode.Parse(File.ReadAllText(path))![root]![AiRegistrar.Key]!.AsObject();

    private static AiRegResult S682rDo(AiRegistrar r, AiTarget t, AiRegAction action)
    {
        var (plan, reason) = r.Plan(t, action);
        True(plan is not null, t.Id + " " + action + ": a plan (" + reason + ")");
        return r.Write(plan!);
    }

    /// <summary>T740 (K6 A, E1 A): the JSON files: made when only the folder is there; only Leaf's item added, changed, removed (adding and
    /// removing gives the same bytes back, CRLF, tabs and the byte order mark kept); comments, broken files, two items of one name, a servers
    /// value that is not an object and somebody else's leaf-studio are never written; VS Code gets "servers" and "type": "stdio", Copilot
    /// CLI "type": "local" and "tools"; a file changed after it was shown is not written; the file is copied beside itself and into Leaf's
    /// folder first, with new names; no temporary file is left; a path with spaces and Chinese comes back as it was.</summary>
    private static void T740RegisterFiles()
    {
        var r = S682rRegistrar(out string home, out string app, out string back);
        var cursor = S682rT("cursor-ide");
        Eq(AiRegState.NotFound, r.Status(cursor).State, "no ~\\.cursor: not on this computer");
        True(r.Plan(cursor, AiRegAction.Add).Plan is null, "nothing is written then");
        Eq(S682rExe, (string?)JsonNode.Parse(r.Snippet(cursor))!["mcpServers"]!["leaf-studio"]!["command"], "the text to paste names Leaf Studio.exe as it is");

        Directory.CreateDirectory(Path.Combine(home, ".cursor"));
        string path = Path.Combine(home, ".cursor", "mcp.json");
        Eq(AiRegState.NotRegistered, r.Status(cursor).State, "the folder without the file: not registered");
        var (made, _) = r.Plan(cursor, AiRegAction.Add);
        True(made is { Before: "", Hash: null }, "a new file is shown as new");
        var done = r.Write(made!);
        Eq(AiRegOutcome.Done, done.Outcome, "a new file is made");
        True(done.Backup is null, "nothing to back up");
        Eq(AiRegState.Registered, r.Status(cursor).State, "registered");
        var item = S682rItem(path);
        Eq(S682rExe, (string?)item["command"], "the path with spaces and Chinese, as it is");
        Eq("--mcp-stdio|--name|Cursor", string.Join("|", item["args"]!.AsArray().Select(a => (string?)a)), "its arguments");
        True(File.ReadAllText(path).Contains("葉 Leaf", StringComparison.Ordinal), "Chinese is written as Chinese");
        Eq(AiRegOutcome.Done, S682rDo(r, cursor, AiRegAction.Remove).Outcome, "removed");
        Eq(AiRegState.NotRegistered, r.Status(cursor).State, "not registered after");
        True(JsonNode.Parse(File.ReadAllText(path))!["mcpServers"]!.AsObject().Count == 0, "the servers object stays, empty");

        // VS Code: servers, CRLF, tabs, a byte order mark, other servers and keys: added and removed, the same bytes come back
        var vscode = S682rT("vscode");
        string vdir = Path.Combine(app, "Code", "User");
        Directory.CreateDirectory(vdir);
        string vpath = Path.Combine(vdir, "mcp.json");
        string vtext = "{\r\n\t\"servers\": {\r\n\t\t\"other\": {\r\n\t\t\t\"type\": \"stdio\",\r\n\t\t\t\"command\": \"node\"\r\n\t\t}\r\n\t},\r\n\t\"inputs\": []\r\n}\r\n";
        byte[] vbytes = [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(vtext)];
        File.WriteAllBytes(vpath, vbytes);
        Eq(AiRegOutcome.Done, S682rDo(r, vscode, AiRegAction.Add).Outcome, "VS Code");
        byte[] written = File.ReadAllBytes(vpath);
        True(written.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }), "the byte order mark is kept");
        string wtext = Encoding.UTF8.GetString(written, 3, written.Length - 3);
        False(wtext.Replace("\r\n", "", StringComparison.Ordinal).Contains('\n'), "only CRLF");
        True(wtext.Contains("\t\t\"leaf-studio\": {\r\n\t\t\t\"type\": \"stdio\"", StringComparison.Ordinal), "written with the file's own tabs: " + wtext);
        var vitem = S682rItem(vpath, "servers");
        Eq("stdio", (string?)vitem["type"], "VS Code's type");
        Eq("node", (string?)JsonNode.Parse(wtext)!["servers"]!["other"]!["command"], "the other server is there");
        True(JsonNode.Parse(wtext)!["inputs"] is JsonArray, "and the other key");
        True(Directory.GetFiles(vdir, "mcp.json.leaf-*.bak").Length == 1 && File.ReadAllBytes(Directory.GetFiles(vdir, "mcp.json.leaf-*.bak")[0]).SequenceEqual(vbytes), "a copy beside it, as it was");
        True(Directory.GetFiles(back, "*_vscode.json").Any(f => File.ReadAllBytes(f).SequenceEqual(vbytes)), "a copy in Leaf's folder, as it was");
        Eq(0, Directory.GetFiles(vdir, "*.tmp").Length, "no temporary file is left");
        Eq(AiRegOutcome.Done, S682rDo(r, vscode, AiRegAction.Remove).Outcome, "VS Code removed");
        True(File.ReadAllBytes(vpath).SequenceEqual(vbytes), "adding and removing gives every byte back");
        Eq(2, Directory.GetFiles(vdir, "mcp.json.leaf-*.bak").Length, "a second copy, under a new name");

        // Copilot CLI
        var copilot = S682rT("copilot-cli");
        Directory.CreateDirectory(Path.Combine(home, ".copilot"));
        string cpath = Path.Combine(home, ".copilot", "mcp-config.json");
        File.WriteAllText(cpath, "{\n  \"mcpServers\": {\n    \"github\": {\"type\": \"http\", \"url\": \"https://example.invalid\"}\n  }\n}\n");
        string cbefore = File.ReadAllText(cpath);
        Eq(AiRegOutcome.Done, S682rDo(r, copilot, AiRegAction.Add).Outcome, "Copilot CLI");
        var citem = S682rItem(cpath);
        Eq("local", (string?)citem["type"], "Copilot's type");
        Eq("*", (string?)citem["tools"]![0], "its tools");
        Eq(AiRegOutcome.Done, S682rDo(r, copilot, AiRegAction.Remove).Outcome, "removed");
        Eq(cbefore, File.ReadAllText(cpath), "the same text back (LF, one line of the other server)");

        // Claude: no servers yet, other keys; an empty file
        var claude = S682rT("claude-desktop");
        Directory.CreateDirectory(Path.Combine(app, "Claude"));
        string dpath = Path.Combine(app, "Claude", "claude_desktop_config.json");
        File.WriteAllText(dpath, "{\n    \"globalShortcut\": \"Ctrl+Space\"\n}");
        Eq(AiRegOutcome.Done, S682rDo(r, claude, AiRegAction.Add).Outcome, "Claude without a servers object");
        Eq("Ctrl+Space", (string?)JsonNode.Parse(File.ReadAllText(dpath))!["globalShortcut"], "its key is kept");
        Eq(AiRegState.Registered, r.Status(claude).State, "registered");
        File.WriteAllText(dpath, "   \n");
        Eq(AiRegOutcome.Done, S682rDo(r, claude, AiRegAction.Add).Outcome, "an empty file");
        Eq(AiRegState.Registered, r.Status(claude).State, "registered");

        // what is never written
        var windsurf = S682rT("windsurf");
        string sdir = Path.Combine(home, ".codeium", "windsurf");
        Directory.CreateDirectory(sdir);
        string spath = Path.Combine(sdir, "mcp_config.json");
        foreach (var (text, why) in new[]
        {
            ("// mine\n{\"mcpServers\": {}}", "comments"), ("{\"mcpServers\": {", "format"), ("{\"mcpServers\": {}, \"mcpServers\": {}}", "duplicate"),
            ("{\"mcpServers\": []}", "format"), ("[1, 2]", "format"), ("{\"mcpServers\": {\"a\": {}, \"a\": {}}}", "duplicate"),
        })
        {
            File.WriteAllText(spath, text);
            var st = r.Status(windsurf);
            Eq((AiRegState.Unreadable, why), (st.State, st.Reason), "not read: " + text);
            True(r.Plan(windsurf, AiRegAction.Add).Plan is null, "not written: " + text);
            Eq(text, File.ReadAllText(spath), "left as it was: " + text);
        }
        byte[] notUtf8 = [.. "{\"mcpServers\": {}, \"x\": \""u8, 0xFF, 0xFE, .. "\"}"u8];
        File.WriteAllBytes(spath, notUtf8);
        Eq((AiRegState.Unreadable, "encoding"), (r.Status(windsurf).State, r.Status(windsurf).Reason), "bytes that are not UTF-8: not read (Copilot review)");
        True(r.Plan(windsurf, AiRegAction.Add).Plan is null && File.ReadAllBytes(spath).SequenceEqual(notUtf8), "not written, every byte as it was");
        File.WriteAllText(spath, "{\"mcpServers\": {\"leaf-studio\": {\"command\": \"node\", \"args\": [\"x.js\"]}}}");
        Eq(AiRegState.Foreign, r.Status(windsurf).State, "somebody else's leaf-studio");
        True(r.Plan(windsurf, AiRegAction.Add).Plan is null && r.Plan(windsurf, AiRegAction.Remove).Plan is null && r.Plan(windsurf, AiRegAction.Update).Plan is null, "never touched");

        // an older Leaf: 更新 changes only its value
        string old = "{\n  \"mcpServers\": {\n    \"x\": {\"command\": \"a\"},\n    \"leaf-studio\": {\"command\": \"D:\\\\old\\\\Leaf Studio.exe\", \"args\": [\"--mcp-stdio\"]},\n    \"y\": {\"command\": \"b\"}\n  }\n}\n";
        File.WriteAllText(spath, old);
        Eq(AiRegState.Outdated, r.Status(windsurf).State, "another Leaf Studio.exe: outdated");
        Eq(AiRegOutcome.Done, S682rDo(r, windsurf, AiRegAction.Update).Outcome, "updated");
        Eq(AiRegState.Registered, r.Status(windsurf).State, "registered");
        string now = File.ReadAllText(spath);
        True(now.StartsWith("{\n  \"mcpServers\": {\n    \"x\": {\"command\": \"a\"},\n    \"leaf-studio\": {", StringComparison.Ordinal)
            && now.EndsWith("},\n    \"y\": {\"command\": \"b\"}\n  }\n}\n", StringComparison.Ordinal), "only the value changed: " + now);
        Eq(AiRegOutcome.Done, S682rDo(r, windsurf, AiRegAction.Remove).Outcome, "the middle one removed");
        Eq("{\n  \"mcpServers\": {\n    \"x\": {\"command\": \"a\"},\n    \"y\": {\"command\": \"b\"}\n  }\n}\n", File.ReadAllText(spath), "the others as they were");

        // changed after it was shown
        var (shown, _) = r.Plan(windsurf, AiRegAction.Add);
        File.WriteAllText(spath, "{\"mcpServers\": {\"z\": {}}}");
        Eq(AiRegOutcome.ChangedSince, r.Write(shown!).Outcome, "changed since: not written");
        Eq("{\"mcpServers\": {\"z\": {}}}", File.ReadAllText(spath), "what the other program wrote stays");
        Eq(AiRegOutcome.Done, S682rDo(r, windsurf, AiRegAction.Add).Outcome, "shown again, written");
        True(File.ReadAllText(spath).StartsWith("{\"mcpServers\": {\"z\": {}, \"leaf-studio\": {", StringComparison.Ordinal), "on one line, as the file had it: " + File.ReadAllText(spath));
        True(JsonNode.Parse(File.ReadAllText(spath))!["mcpServers"]!["z"] is JsonObject, "z is there");

        // another program has the file open for a moment (the manual check, 2026-12-24)
        string held = File.ReadAllText(spath);
        var swap = r.Swap;
        int tries = 0;
        r.Swap = (from, to) => { if (++tries < 3) throw new IOException("busy"); swap(from, to); };
        Eq(AiRegOutcome.Done, S682rDo(r, windsurf, AiRegAction.Remove).Outcome, "busy twice, then written");
        Eq((3, "{\"mcpServers\": {\"z\": {}}}"), (tries, File.ReadAllText(spath)), "tried three times, Leaf's item gone");
        File.WriteAllText(spath, held);
        r.Swap = (_, _) => throw new UnauthorizedAccessException("always busy");
        Eq((AiRegOutcome.Failed, "always busy"), (S682rDo(r, windsurf, AiRegAction.Remove) is var no ? (no.Outcome, no.Detail) : default), "busy all the time: said");
        Eq(held, File.ReadAllText(spath), "the file as it was");
        r.Swap = (_, to) => { File.WriteAllText(to, "{\"other\": 1}"); throw new IOException("busy"); };
        Eq(AiRegOutcome.ChangedSince, S682rDo(r, windsurf, AiRegAction.Remove).Outcome, "written by another program between two tries: not replaced");
        Eq("{\"other\": 1}", File.ReadAllText(spath), "what it wrote stays");
        Eq(0, Directory.GetFiles(Path.GetDirectoryName(spath)!, "*.tmp").Length, "no temp file left");
        r.Swap = swap;
    }

    /// <summary>T741 (E1 A): Claude Code and Codex: their files are only read; their own "mcp add" / "mcp remove" is what runs (a fake
    /// here), after their file is copied into Leaf's folder; 更新 removes and adds; a failing command says so; a file changed after it was
    /// shown is not acted on; without the program only the line to copy is offered.</summary>
    private static void T741RegisterCommands()
    {
        var r = S682rRegistrar(out string home, out _, out string back);
        var codex = S682rT("codex");
        var claude = S682rT("claude-code");
        Directory.CreateDirectory(Path.Combine(home, ".codex"));
        string toml = Path.Combine(home, ".codex", "config.toml");
        string first = "# mine\nmodel = \"x\"\n\n[mcp_servers.other]\ncommand = \"node\"\n";
        File.WriteAllText(toml, first);
        Eq(AiRegState.NotRegistered, r.Status(codex).State, "Codex: not registered");
        Eq("codex mcp add leaf-studio -- \"" + S682rExe + "\" --mcp-stdio --name Codex", r.CommandLine(codex, add: true), "the line shown and copied");
        Eq("claude mcp add --scope user leaf-studio -- \"" + S682rExe + "\" --mcp-stdio --name \"Claude Code\"", r.CommandLine(claude, add: true), "Claude Code's line");
        Directory.CreateDirectory(Path.Combine(home, ".local", "bin"));
        string fakeCodex = Path.Combine(home, ".local", "bin", "codex.exe");
        File.WriteAllText(fakeCodex, "");
        True(r.FindProgram(codex) is not null, "the program is found");
        var runs = new List<string>();
        int exit = 0;
        r.Starter = (program, words, _) =>
        {
            runs.Add(string.Join(' ', words));
            if (exit == 0 && words[1] == "add") File.AppendAllText(toml, "\n[mcp_servers.leaf-studio]\ncommand = '" + S682rExe + "'\nargs = [\"--mcp-stdio\"]\n");
            if (exit == 0 && words[1] == "remove") File.WriteAllText(toml, first);
            return Task.FromResult((exit, exit == 0 ? "ok" : "it failed"));
        };
        var (plan, _) = r.Plan(codex, AiRegAction.Add);
        True(plan is { Program: not null } && plan.After.StartsWith("codex mcp add", StringComparison.Ordinal), "a plan with the command");
        var result = S682Wait(r.Run(plan!));
        Eq(AiRegOutcome.Done, result.Outcome, "run: " + result.Detail);
        Eq("mcp add leaf-studio -- " + S682rExe + " --mcp-stdio --name Codex", runs.Single(), "only its own mcp add");
        True(result.Backup is { } b && File.ReadAllText(b) == first && Path.GetDirectoryName(b) == back.TrimEnd('\\'), "its file copied into Leaf's folder first");
        Eq(0, Directory.GetFiles(Path.Combine(home, ".codex"), "*.bak").Length, "nothing beside its file (it writes it itself)");
        Eq(AiRegState.Outdated, r.Status(codex).State, "the fake wrote only --mcp-stdio: the arguments differ, outdated (Copilot review)");
        File.WriteAllText(toml, first + "\n[mcp_servers.leaf-studio]\ncommand = '" + S682rExe + "'\nargs = [\"--mcp-stdio\", \"--name\", 'Codex']\n");
        Eq(AiRegState.Registered, r.Status(codex).State, "Codex: registered (its program and its arguments)");
        File.WriteAllText(toml, first + "\n[mcp_servers.\"leaf-studio\"]\ncommand = \"D:\\\\old\\\\Leaf Studio.exe\"\n");
        Eq(AiRegState.Outdated, r.Status(codex).State, "another Leaf: outdated");
        runs.Clear();
        Eq(AiRegOutcome.Done, S682Wait(r.Run(r.Plan(codex, AiRegAction.Update).Plan!)).Outcome, "updated");
        Eq("mcp remove leaf-studio|mcp add leaf-studio -- " + S682rExe + " --mcp-stdio --name Codex", string.Join("|", runs), "removed and added");
        File.WriteAllText(toml, first + "\n[mcp_servers.leaf-studio]\ncommand = \"python\"\n");
        Eq(AiRegState.Foreign, r.Status(codex).State, "somebody else's");
        True(r.Plan(codex, AiRegAction.Add).Plan is null, "not acted on");
        File.WriteAllText(toml, first);
        var (late, _) = r.Plan(codex, AiRegAction.Add);
        File.AppendAllText(toml, "\n# changed\n");
        Eq(AiRegOutcome.ChangedSince, S682Wait(r.Run(late!)).Outcome, "changed since: not run");
        exit = 1;
        File.WriteAllText(toml, first);
        var failed = S682Wait(r.Run(r.Plan(codex, AiRegAction.Add).Plan!));
        True(failed.Outcome == AiRegOutcome.Failed && failed.Detail.Contains("it failed", StringComparison.Ordinal), "a failing command is said, with its output");

        // Claude Code: ~\.claude.json read only
        string cj = Path.Combine(home, ".claude.json");
        File.WriteAllText(cj, "{\"numStartups\": 3, \"mcpServers\": {\"leaf-studio\": {\"type\": \"stdio\", \"command\": " + System.Text.Json.JsonSerializer.Serialize(S682rExe)
            + ", \"args\": [\"--mcp-stdio\", \"--name\", \"Claude Code\"], \"env\": {}}}}");
        Eq(AiRegState.Registered, r.Status(claude).State, "what claude mcp add writes counts as registered");
        File.WriteAllText(cj, "{\"mcpServers\": {\"leaf-studio\": {\"command\": \"node\", \"args\": []}}}");
        Eq(AiRegState.Foreign, r.Status(claude).State, "somebody else's");
        File.WriteAllText(cj, "{\"numStartups\": 3}");
        Eq(AiRegState.NotRegistered, r.Status(claude).State, "not registered");
        var (noProgram, why) = new AiRegistrar(NewDir("s682r-empty"), NewDir("s682r-empty2"), S682rExe, back).Plan(claude, AiRegAction.Add);
        True(noProgram is null && why is "noprogram" or "notfound", "no program: only the line to copy (" + why + ")");
    }

    /// <summary>T742 (K7 A, E5 A): the right-click menu's key, in a test place of HKCU: added with Leaf's mark, the text, the icon and
    /// "Leaf Studio.exe" --quick-edit "%1"; another Leaf Studio.exe: outdated; a key of that name without Leaf's mark is never changed or
    /// removed; removing takes away Leaf's whole key; the real key is the spec's and is not touched.</summary>
    [SupportedOSPlatform("windows")]
    private static void T742QuickEditMenu()
    {
        string testRoot = @"Software\LeafStudioTests\" + Guid.NewGuid().ToString("N");
        string key = testRoot + @"\shell\LeafStudio.QuickEdit";
        Eq(@"Software\Classes\*\shell\LeafStudio.QuickEdit", QuickEditMenu.RealKey, "the spec's key");
        var realBefore = new QuickEditMenu(S682rExe).State();
        try
        {
            var menu = new QuickEditMenu(S682rExe, key);
            Eq(QuickEditState.Off, menu.State(), "not there");
            True(menu.Remove(), "removing nothing is fine");
            True(menu.Add("用 Leaf Studio 快速編輯"), "added");
            Eq(QuickEditState.On, menu.State(), "on");
            using (var k = Registry.CurrentUser.OpenSubKey(key)!)
            {
                Eq("用 Leaf Studio 快速編輯", k.GetValue(null) as string, "its text");
                Eq("\"" + S682rExe + "\",0", k.GetValue("Icon") as string, "its icon");
                Eq("1", k.GetValue(QuickEditMenu.Mark) as string, "Leaf's mark");
                using var c = k.OpenSubKey("command")!;
                Eq("\"" + S682rExe + "\" --quick-edit \"%1\"", c.GetValue(null) as string, "what it runs");
            }
            var moved = new QuickEditMenu(@"D:\new place\Leaf Studio.exe", key);
            Eq(QuickEditState.Outdated, moved.State(), "Leaf moved: outdated");
            True(moved.Add("x"), "updated");
            Eq(QuickEditState.On, moved.State(), "on again");
            True(moved.Remove(), "removed");
            Eq(QuickEditState.Off, moved.State(), "gone");
            True(Registry.CurrentUser.OpenSubKey(key) is null, "the whole key");

            string foreign = testRoot + @"\shell\Foreign";
            using (var f = Registry.CurrentUser.CreateSubKey(foreign)) f.SetValue(null, "someone's");
            var theirs = new QuickEditMenu(S682rExe, foreign);
            Eq(QuickEditState.Foreign, theirs.State(), "without the mark: somebody else's");
            False(theirs.Add("x"), "not changed");
            False(theirs.Remove(), "not removed");
            using (var f = Registry.CurrentUser.OpenSubKey(foreign)!) Eq("someone's", f.GetValue(null) as string, "as it was");
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(testRoot, throwOnMissingSubKey: false);
        }
        Eq(realBefore, new QuickEditMenu(S682rExe).State(), "the real key as it was");
    }

    /// <summary>T743 (K6 A, K7 A): 設定's part: one row per program with its state; 登記 shows the file before and after and writes only on
    /// 寫入; 取消 writes nothing; a file Leaf will not write shows the text to paste (only 複製 and 關閉); 移除登記; the menu's buttons ask
    /// first and add / remove the (test) key.</summary>
    [SupportedOSPlatform("windows")]
    private static void T743RegisterCard()
    {
        var r = S682rRegistrar(out string home, out _, out _);
        Directory.CreateDirectory(Path.Combine(home, ".cursor"));
        Directory.CreateDirectory(Path.Combine(home, ".codeium", "windsurf"));
        File.WriteAllText(Path.Combine(home, ".codeium", "windsurf", "mcp_config.json"), "// x\n{}");
        string testRoot = @"Software\LeafStudioTests\" + Guid.NewGuid().ToString("N");
        var menu = new QuickEditMenu(S682rExe, testRoot + @"\shell\LeafStudio.QuickEdit");
        string T(string k) => DuplexScanPDF.Dsp.ShellText.ZhTable.TryGetValue(k, out var v) ? v : k;
        var card = new AiRegisterCard(r, menu, T, new DuplexScanPDF.Shell.UI.Design.UiPrefs(null, () => true), false);
        var window = new Window { Content = card, Width = 900, Height = 900 };
        window.Show();
        try
        {
            var shown = new List<AiRegView>();
            bool answer = false, asked = false;
            card.Show = v => { shown.Add(v); return Task.FromResult(answer); };
            card.Confirm = _ => { asked = true; return Task.FromResult(true); };
            Pump(() => S621Has(card, RN.Row("cursor-ide")) && S621Has(card, RN.Menu));
            Eq(string.Format(System.Globalization.CultureInfo.InvariantCulture, T("ai.reg.state.notregistered"), "Cursor"), Named<TextBlock>(card, RN.Row("cursor-ide")).Text, "Cursor: not registered");
            True(Named<TextBlock>(card, RN.Row("vscode")).Text!.Contains("VS Code", StringComparison.Ordinal) && !S621Has(card, RN.Add("vscode")), "VS Code: not found, no 登記");
            string cursorFile = Path.Combine(home, ".cursor", "mcp.json");
            S621Click(card, RN.Add("cursor-ide"));
            Pump(() => shown.Count == 1);
            True(shown[0].Action == T("ai.reg.write") && shown[0].After.Contains("leaf-studio", StringComparison.Ordinal), "before and after are shown, with 寫入");
            Pump(() => S621Has(card, RN.Add("cursor-ide")));
            False(File.Exists(cursorFile), "取消: nothing written");
            answer = true;
            S621Click(card, RN.Add("cursor-ide"));
            Pump(() => File.Exists(cursorFile) && S621Has(card, RN.Remove("cursor-ide")), 10);
            True(Named<TextBlock>(card, RN.Said).Text!.Contains("Cursor", StringComparison.Ordinal), "what was done is said");
            S621Click(card, RN.Paste("windsurf"));
            Pump(() => shown.Count == 3);
            True(shown[2].Action is null && shown[2].After.Contains("mcpServers", StringComparison.Ordinal), "the text to paste, no 寫入");
            S621Click(card, RN.Remove("cursor-ide"));
            Pump(() => S621Has(card, RN.Add("cursor-ide")), 10);
            Eq(0, JsonNode.Parse(File.ReadAllText(cursorFile))!["mcpServers"]!.AsObject().Count, "removed");

            S621Click(card, RN.MenuAdd);
            Pump(() => menu.State() == QuickEditState.On && S621Has(card, RN.MenuRemove), 10);
            True(asked, "asked first");
            S621Click(card, RN.MenuRemove);
            Pump(() => menu.State() == QuickEditState.Off && S621Has(card, RN.MenuAdd), 10);
        }
        finally
        {
            window.Close();
            Registry.CurrentUser.DeleteSubKeyTree(testRoot, throwOnMissingSubKey: false);
        }
    }

    /// <summary>T744 (K7 A, E2 A, E3 A): the 快速編輯 window: a text file opens ready to edit; Ctrl+S saves it and keeps the version before;
    /// a change by another program while it is not saved is seen; closing with something not saved asks and 取消 keeps the window;
    /// 「在 Leaf 工作台打開」 hands the file over and closes; a picture opens in the viewer, not for editing; the options are read.</summary>
    private static void T744QuickEdit()
    {
        Eq("C:\\a b.txt", ShellApp.After(["--quick-edit", "C:\\a b.txt"], "--quick-edit"), "--quick-edit <file>");
        True(ShellApp.After(["--quick-edit"], "--quick-edit") is null && ShellApp.After(["--quick-edit", "--smoke"], "--quick-edit") is null, "no file: none");
        string root = NewDir("s682r-quick"), stem = Path.Combine(NewDir("s682r-quickdata"), "stem");
        // Copilot review: what folder is opened for what is given
        string winDir = NewDir("s682r-windows");
        string inWin = Path.Combine(winDir, "System32");
        Directory.CreateDirectory(inWin);
        File.WriteAllText(Path.Combine(inWin, "hosts.txt"), "x");
        string fakeRootFile = Path.Combine(Path.GetPathRoot(winDir)!, "never-made-" + Guid.NewGuid().ToString("N") + ".txt");
        True(QuickEditWindow.FolderToOpen(Path.Combine(inWin, "hosts.txt"), winDir) is null, "nothing in Windows' own folder is opened");
        True(QuickEditWindow.FolderToOpen(Path.GetPathRoot(winDir)!, winDir) is null, "never a whole drive");
        True(QuickEditWindow.FolderToOpen(fakeRootFile, winDir) is null, "a file that is not there: no folder");
        string file = Path.Combine(root, "hello.py");
        File.WriteAllText(file, "print('hi')\n");
        string? handed = null;
        WorkbenchViewModel Bench() => new(k => DuplexScanPDF.Dsp.ShellText.ZhTable.TryGetValue(k, out var v) ? v : k, new WorkbenchServices { OpenInSystem = _ => { }, DataFolder = stem }) { KeepPause = TimeSpan.FromMilliseconds(300) };
        var w = new QuickEditWindow(Bench(), file, null, false, _ => { }, f => handed = f);
        w.Show();
        try
        {
            Pump(() => w.Ready.IsCompleted && w.Vm.Working == 0, 20);
            True(w.Vm.Active is { Editing: true } && !w.Page.Code.Editor.IsReadOnly, "a text file is ready to edit");
            Eq(file, Named<SelectableTextBlock>(w, QuickEditWindow.PathName).Text, "its path is shown");
            True(w.Title!.Contains("hello.py", StringComparison.Ordinal), "its name in the title");
            w.Page.Code.Editor.Select(0, 0);
            w.Page.Code.Editor.TextArea.PerformTextInput("# x\n");
            Pump(() => w.Vm.Active!.Dirty);
            w.Page.Code.Editor.TextArea.Focus();
            Pump(() => true);
            w.KeyPressQwerty(PhysicalKey.S, RawInputModifiers.Control);
            w.KeyReleaseQwerty(PhysicalKey.S, RawInputModifiers.Control);
            Pump(() => !w.Vm.Active!.Dirty && w.Vm.Working == 0, 10);
            Eq("# x\nprint('hi')\n", File.ReadAllText(file), "Ctrl+S saved it");
            var history = new LocalHistoryService(WorkbenchStorage.HistoryIn(stem));
            Eq(1, history.GetSnapshots(file).Count, "the version before is kept");

            w.Page.Code.Editor.TextArea.PerformTextInput("# y\n");
            Pump(() => w.Vm.Active!.Dirty);
            File.WriteAllText(file, "changed by another program\n");
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(5));
            var check = w.Vm.CheckFiles();
            Pump(() => check.IsCompleted && w.Vm.Working == 0, 10);
            True(w.Vm.Active!.Outside is not null, "the change by another program is seen");

            w.Close();
            Pump(() => w.Vm.Asking is not null, 10);
            True(w.IsVisible, "not closed while something is not saved");
            w.Vm.Asking!.Answer(w.Vm.Asking.Choices.Count - 1);
            Pump(() => w.Vm.Asking is null, 10);
            True(w.IsVisible, "取消 keeps it open");

            var full = w.OpenFull();
            Pump(() => w.Vm.Asking is not null, 10);
            int discard = w.Vm.Asking!.Choices.Count - 2;
            w.Vm.Asking!.Answer(discard);
            Pump(() => full.IsCompleted, 10);
            Eq(file, handed, "the file is handed to the whole Leaf");
            Pump(() => !w.IsVisible, 10);
        }
        finally
        {
            if (w.IsVisible) w.Close();
        }

        string picture = Path.Combine(root, "dot.png");
        File.WriteAllBytes(picture, Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg=="));
        var p = new QuickEditWindow(Bench(), picture, null, false, _ => { }, null);
        p.Show();
        try
        {
            Pump(() => p.Ready.IsCompleted && p.Vm.Working == 0, 20);
            True(p.Vm.Active is { Editing: false }, "a picture is not for editing");
            False(S621Has(p, QuickEditWindow.OpenFullName), "no 「在 Leaf 工作台打開」 without a way to open it");
        }
        finally { p.Close(); }

        File.WriteAllText(Path.Combine(root, "note.txt"), "x");
        Eq(Path.TrimEndingDirectorySeparator(root), QuickEditWindow.FolderToOpen(Path.Combine(root, "note.txt"), winDir), "a file's own folder is opened");
        Eq(Path.TrimEndingDirectorySeparator(root), QuickEditWindow.FolderToOpen(root, winDir), "a folder given is itself");
        var missing = new QuickEditWindow(Bench(), Path.Combine(root, "gone.txt"), null, false, _ => { }, null);
        missing.Show();
        try
        {
            Pump(() => missing.Ready.IsCompleted && missing.Vm.Working == 0, 20);
            True(missing.Vm.Root is null && missing.Vm.Active is { Editing: false }, "a file that is not there: no folder opened, nothing to edit");
        }
        finally { missing.Close(); }
        var folderGiven = new QuickEditWindow(Bench(), root, null, false, _ => { }, null);
        folderGiven.Show();
        try
        {
            Pump(() => folderGiven.Ready.IsCompleted && folderGiven.Vm.Working == 0, 20);
            True(folderGiven.Vm.Root is not null && folderGiven.Vm.Active is null, "a folder given: shown as the folder, no file opened");
        }
        finally { folderGiven.Close(); }
    }
}
