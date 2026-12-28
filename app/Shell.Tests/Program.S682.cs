extern alias leafcore;

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.AiPrograms;
using leafcore::Leaf.Bridge;
using LeafStem.Engine.Companion;
using MN = DuplexScanPDF.Shell.UI.AiPrograms.AiManagerWindow.Names;
using AN = DuplexScanPDF.Shell.UI.AiPrograms.AiProgramsCard.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.82 (spec _handoff/S6_82_COMPANION_SPEC_zh_TW.md, K1-K8 A; plan _handoff/S6_82_MULTI_AI_PLAN_zh_TW.md, D1-D5 A): the window
/// dock's geometry, the AI-program finder, the AI programs' pipe (each program paired with its own folders), the real --mcp-stdio
/// program, the reading helpers, 設定 → AI 程式. The real windows' dock is tools/smoke_dock.py.</summary>
internal static partial class Program
{
    private sealed class S682Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class S682Secrets : IAiSecrets
    {
        public readonly Dictionary<Guid, byte[]> Keys = [];
        public byte[]? Load(Guid id) { lock (Keys) return Keys.TryGetValue(id, out var k) ? k : null; }
        public void Save(Guid id, byte[] key) { lock (Keys) Keys[id] = key; }
        public void Delete(Guid id) { lock (Keys) Keys.Remove(id); }
    }

    /// <summary>The Leaf side of the pipe: the person's answer is given here, the viewers are not used.</summary>
    private sealed class S682Port : IAiLinkPort
    {
        public Func<string, string, AiScope?> Answer = (_, _) => null;
        public readonly List<(string Name, string Code)> Asked = [];
        public List<AiWindowNow> Shown = [];
        public readonly List<string> ShownFiles = [];

        public Task<AiScope?> Ask(string name, string code, CancellationToken cancel)
        {
            lock (Asked) Asked.Add((name, code));
            return Task.FromResult(Answer(name, code));
        }
        public IReadOnlyList<string> Folders() => [];
        public Func<Task>? Hold;          // T738: a slow viewer
        public List<string> GitFiles = [];          // T738: what git would name

        public async Task<string?> Summary(string path, CancellationToken cancel)
        {
            if (Hold is { } hold) await hold();
            return "summary of " + Path.GetFileName(path) + " key sk-ABCDEFGHIJKLMNOPQRSTUVWX12";
        }
        public Task<string?> Outline(string path, CancellationToken cancel) => Task.FromResult<string?>(null);
        public Task<string> Git(string folder, bool diff, Func<string, bool> may, CancellationToken cancel) =>
            Task.FromResult("git of " + folder + "\n" + string.Join("\n", GitFiles.Where(may)));
        public Task<IReadOnlyList<AiWindowNow>> Now(CancellationToken cancel) => Task.FromResult<IReadOnlyList<AiWindowNow>>(Shown);
        public Task<bool> Show(string path, CancellationToken cancel) { ShownFiles.Add(path); return Task.FromResult(true); }
    }

    private static T S682Wait<T>(Task<T> task, double seconds = 20)
    {
        if (!task.Wait(TimeSpan.FromSeconds(seconds))) throw new TimeoutException("the pipe did not answer in time");
        return task.Result;
    }

    [SupportedOSPlatform("windows")]
    private static (AiLinkHost Host, S682Port Port, S682Secrets Secrets, string Pipe, string Folder) S682Host(IReadOnlyList<string>? forbidden = null, TimeProvider? clock = null)
    {
        string folder = NewDir("s682-link"), pipe = "leaf-studio-ai-test-" + Guid.NewGuid().ToString("N");
        var port = new S682Port();
        var secrets = new S682Secrets();
        var host = new AiLinkHost(new AiLinkStore(folder), secrets, port, pipe, forbidden ?? [], clock) { AskTime = TimeSpan.FromSeconds(5) };
        host.Start();
        return (host, port, secrets, pipe, folder);
    }

    /// <summary>A program that connects and pairs (the person answers with <paramref name="folders"/>).</summary>
    [SupportedOSPlatform("windows")]
    private static (AiLinkClient Client, Guid Id, byte[] Key) S682Pair((AiLinkHost Host, S682Port Port, S682Secrets Secrets, string Pipe, string Folder) h, string name,
        params string[] folders)
    {
        h.Port.Answer = (n, _) => n == name ? new AiScope(folders) : null;
        var client = S682Wait(AiLinkClient.Connect(h.Pipe, TimeSpan.FromSeconds(5), CancellationToken.None))!;
        True(client is not null, name + " connects");
        False(S682Wait(client!.Hello(name, null, null, CancellationToken.None)), name + " is not paired yet");
        var made = S682Wait(client.Pair(name, "4821", CancellationToken.None));
        True(made is not null, name + " is paired");
        return (client, made!.Value.Id, made.Value.Key);
    }

    private static void False(bool condition, string what) => True(!condition, what);

    [SupportedOSPlatform("windows")]
    private static string S682Call(AiLinkClient c, string tool, JsonObject? args, bool error)
    {
        var (text, failed) = S682Wait(c.Call(tool, args ?? [], CancellationToken.None));
        Eq(error, failed, tool + (error ? " is refused" : " works") + ": " + (text.Length > 160 ? text[..160] : text));
        return text;
    }

    // ------------------------------------------------------------------ T730 dock geometry (Stem V530, V531)

    /// <summary>T730: Leaf beside the other window: 30% by default, at least 420 px (more with the screen's scale), never more than 48%,
    /// the other window gets the rest; on the left too; the invisible frames are added; following the other window stays on the screen.</summary>
    private static void T730DockGeometry()
    {
        var work = new DockRect(0, 0, 1920, 1040);
        var l = CompanionDockGeometry.ComputeSideBySideLayout(work, DockSide.Right);
        Eq(576, l.CompanionRect.Width, "30% of 1920");
        Eq(1920 - 576, l.TargetRect.Width, "the other window gets the rest");
        Eq(l.TargetRect.Right, l.CompanionRect.Left, "side by side");
        Eq(1040, l.CompanionRect.Height, "the full height");
        Eq(461, CompanionDockGeometry.ComputeSideBySideLayout(work, DockSide.Right, 0.01).CompanionRect.Width, "never less than 24%");
        Eq(420, CompanionDockGeometry.ComputeSideBySideLayout(new DockRect(0, 0, 1280, 800), DockSide.Right, 0.01).CompanionRect.Width, "never narrower than 420 px");
        Eq(630, CompanionDockGeometry.ComputeSideBySideLayout(work, DockSide.Right, 0.01, dpiScale: 1.5).CompanionRect.Width, "420 px at 150%");
        Eq(864, CompanionDockGeometry.ComputeSideBySideLayout(work, DockSide.Right, 0.99).CompanionRect.Width, "at most 45% asked");
        var narrow = CompanionDockGeometry.ComputeSideBySideLayout(new DockRect(0, 0, 800, 600), DockSide.Right, 0.3, dpiScale: 2.5);
        Eq(384, narrow.CompanionRect.Width, "never more than 48% even when 420 px at its scale would be more");
        var left = CompanionDockGeometry.ComputeSideBySideLayout(new DockRect(100, 20, 1920, 1040), DockSide.Left);
        Eq(100, left.CompanionRect.Left, "on the left");
        Eq(left.CompanionRect.Right, left.TargetRect.Left, "the other window to its right");
        var framed = CompanionDockGeometry.ComputeSideBySideLayout(work, DockSide.Right, 0.3, new FrameInsets(7, 0, 7, 7), new FrameInsets(8, 0, 8, 8));
        Eq(576 + 16, framed.CompanionRect.Width, "the invisible frame is added");
        Eq(1920 - 576 - 8, framed.CompanionRect.Left, "and the window starts inside its frame");
        var follow = CompanionDockGeometry.ComputeMagneticFollowRect(new DockRect(200, 100, 1000, 700), work, DockSide.Right, 576);
        Eq(new DockRect(1200, 100, 576, 700), follow, "Leaf follows the other window");
        var edge = CompanionDockGeometry.ComputeMagneticFollowRect(new DockRect(1500, 900, 1000, 700), work, DockSide.Right, 576);
        True(edge.Right <= work.Right && edge.Bottom <= work.Bottom, "and stays on the screen");
    }

    // ------------------------------------------------------------------ T731 finder and matcher (Stem V415 part, V530, V531)

    /// <summary>T731: only programs that are on this computer (fake places here: a folder, a list of installed programs, a running window);
    /// Windows' own helpers and Leaf Studio left out; pins added and removed (kept in a file, at most 50); the window title gives a folder
    /// only among the folders given, as a suggestion.</summary>
    private static void T731Finder()
    {
        string root = NewDir("s682-root");
        string cursor = Path.Combine(root, "Programs", "cursor", "Cursor.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(cursor)!);
        File.WriteAllText(cursor, "x");
        string claude = Path.Combine(NewDir("s682-claude"), "Claude.exe");
        File.WriteAllText(claude, "x");
        string mine = Path.Combine(NewDir("s682-mine"), "mytool.exe");
        File.WriteAllText(mine, "x");
        var windows = new List<OpenWindow>
        {
            new(11, 1, "Claude", "Claude", claude), new(12, 2, "explorer", "Downloads", @"C:\Windows\explorer.exe"),
            new(13, 3, "TextInputHost", "Windows Input Experience", ""), new(14, 4, "Leaf Studio", "Leaf Studio", ""),
        };
        string pins = Path.Combine(NewDir("s682-pins"), "pins.json");
        var places = new AiAppPlaces(() => windows, [root], () => new Dictionary<string, string>(), () => []);
        var finder = new AiAppFinder(pins, places);
        var found = finder.Find();
        True(found.Any(a => a.Name.Contains("Cursor", StringComparison.Ordinal) && a.Exe == cursor && !a.Running), "Cursor found in its folder, not running");
        True(found.Any(a => a.Name.Contains("Claude", StringComparison.Ordinal) && a.Running && a.Window == 11), "Claude found running, with its window");
        False(found.Any(a => a.Name.Contains("VS Code", StringComparison.Ordinal) || a.Name.Contains("PyCharm", StringComparison.Ordinal)), "programs that are not here are not listed");
        True(AiAppFinder.IsSystemHost("TextInputHost", "x") && AiAppFinder.IsSystemHost("explorer", "x") && AiAppFinder.IsSystemHost("Leaf Studio", "Leaf Studio"), "helpers and Leaf left out");
        False(AiAppFinder.IsSystemHost("Cursor", "main.py - Cursor"), "an AI program is not a helper");
        var pinned = finder.Pin(mine, "My tool");
        True(finder.Find().Any(a => a.Pinned && a.Exe == mine && a.Name == "My tool"), "a pinned program is listed");
        True(File.Exists(pins), "pins are kept");
        True(new AiAppFinder(pins, places).Find().Any(a => a.Pinned && a.Exe == mine), "and read again");
        True(finder.Unpin(pinned.Id), "unpinned");
        False(finder.Find().Any(a => a.Pinned), "gone");
        for (int i = 0; i < 60; i++)
        {
            string f = Path.Combine(Path.GetDirectoryName(mine)!, "t" + i + ".exe");
            File.WriteAllText(f, "x");
            try { finder.Pin(f); }
            catch (InvalidOperationException) { True(finder.Pins().Count == 50, "more than 50 is refused"); }
        }
        Eq(50, finder.Pins().Count, "at most 50 pins");
        string folderA = NewDir("leaf-notes"), folderB = NewDir("other");
        string? named = SmartWorkspaceMatcher.ExtractProjectNameFromWindowTitle("main.py - " + Path.GetFileName(folderA) + " - Cursor");
        Eq(Path.GetFileName(folderA), named, "the project's name from the title");
        Eq(folderA, SmartWorkspaceMatcher.ResolveMatchingWorkspacePath("main.py - " + Path.GetFileName(folderA) + " - Cursor", [folderB, folderA]), "found among the folders given");
        Eq(null, SmartWorkspaceMatcher.ResolveMatchingWorkspacePath("main.py - " + Path.GetFileName(folderA) + " - Cursor", [folderB]), "nowhere else");
    }

    // ------------------------------------------------------------------ T732 two programs, each with its own folders

    /// <summary>T732: two programs pair on their own (the person sees each one's name and code); each reads only its own folders and
    /// does not even see the other's in leaf_now; revoking one cuts it off and leaves the other working; a wrong key is refused; the
    /// person refusing gives nothing; Leaf closed (or turned off): no connection.</summary>
    [SupportedOSPlatform("windows")]
    private static void T732TwoPrograms()
    {
        var h = S682Host();
        string a = NewDir("s682-a"), b = NewDir("s682-b");
        File.WriteAllText(Path.Combine(a, "a.txt"), "only for Claude");
        File.WriteAllText(Path.Combine(b, "b.txt"), "only for Cursor");
        try
        {
            var (claude, claudeId, claudeKey) = S682Pair(h, "Claude", a);
            var (cursor, cursorId, _) = S682Pair(h, "Cursor", b);
            Eq("Claude|4821,Cursor|4821", string.Join(",", h.Port.Asked.Select(x => x.Name + "|" + x.Code)), "the person was asked for each, with its code");
            Eq(2, h.Host.Pairings.Count, "two pairings");
            True(S682Call(claude, "leaf_scope", null, false).Contains(a, StringComparison.OrdinalIgnoreCase), "Claude is told its folder");
            False(S682Call(claude, "leaf_scope", null, false).Contains(b, StringComparison.OrdinalIgnoreCase), "not Cursor's");
            True(S682Call(claude, "leaf_read_file", new JsonObject { ["path"] = Path.Combine(a, "a.txt") }, false).Contains("only for Claude", StringComparison.Ordinal), "Claude reads its file");
            S682Call(claude, "leaf_read_file", new JsonObject { ["path"] = Path.Combine(b, "b.txt") }, true);
            True(S682Call(cursor, "leaf_read_file", new JsonObject { ["path"] = Path.Combine(b, "b.txt") }, false).Contains("only for Cursor", StringComparison.Ordinal), "Cursor reads its file");
            S682Call(cursor, "leaf_list_files", new JsonObject { ["path"] = a }, true);
            h.Port.Shown = [new("main window", a, Path.Combine(a, "a.txt"), 3, 5), new("second workbench window", b, Path.Combine(b, "b.txt"), null, null)];
            string now = S682Call(claude, "leaf_now", null, false);
            True(now.Contains("a.txt", StringComparison.Ordinal) && now.Contains("lines 3–5", StringComparison.Ordinal), "Claude sees what is open of its own, with the lines");
            False(now.Contains("b.txt", StringComparison.Ordinal) || now.Contains("second", StringComparison.Ordinal), "and not even the window of Cursor's folder");
            S682Call(claude, "leaf_show", new JsonObject { ["path"] = Path.Combine(a, "a.txt") }, false);
            S682Call(claude, "leaf_show", new JsonObject { ["path"] = Path.Combine(b, "b.txt") }, true);
            Eq(1, h.Port.ShownFiles.Count, "only its own file is shown");
            True(h.Host.Connected.Contains(claudeId) && h.Host.Connected.Contains(cursorId), "both connected");

            h.Host.Revoke(cursorId);
            Pump(() => !h.Host.Connected.Contains(cursorId), 10);
            Eq(1, h.Host.Pairings.Count, "one pairing left");
            False(h.Secrets.Keys.ContainsKey(cursorId), "Cursor's key is deleted");
            True(S682Wait(cursor.Call("leaf_scope", [], CancellationToken.None).ContinueWith(t => t.IsFaulted || t.Result.Error)), "Cursor is cut off");
            True(S682Call(claude, "leaf_scope", null, false).Contains(a, StringComparison.OrdinalIgnoreCase), "Claude goes on");

            // a pairing used again (a new start of the program): the key proves it; a wrong key does not
            var again = S682Wait(AiLinkClient.Connect(h.Pipe, TimeSpan.FromSeconds(5), CancellationToken.None))!;
            True(S682Wait(again.Hello("Claude", claudeId, claudeKey, CancellationToken.None)), "the same program comes back without asking");
            Eq(2, h.Port.Asked.Count, "the person was not asked again");
            var wrong = S682Wait(AiLinkClient.Connect(h.Pipe, TimeSpan.FromSeconds(5), CancellationToken.None))!;
            bool wrongOk;
            try { wrongOk = S682Wait(wrong.Hello("Claude", claudeId, new byte[32], CancellationToken.None)); }
            catch (AggregateException) { wrongOk = false; }
            False(wrongOk, "a wrong key is refused");

            h.Port.Answer = (_, _) => null;
            var refused = S682Wait(AiLinkClient.Connect(h.Pipe, TimeSpan.FromSeconds(5), CancellationToken.None))!;
            S682Wait(refused.Hello("ChatGPT", null, null, CancellationToken.None));
            Eq(null, S682Wait(refused.Pair("ChatGPT", "1234", CancellationToken.None)), "the person refused: nothing");
            Eq(1, h.Host.Pairings.Count, "no pairing made");
            foreach (var c in new[] { claude, cursor, again, wrong, refused }) S682Wait(c.DisposeAsync().AsTask().ContinueWith(_ => true));
        }
        finally { h.Host.Dispose(); }
        Eq(null, S682Wait(AiLinkClient.Connect(h.Pipe, TimeSpan.FromSeconds(1), CancellationToken.None)), "Leaf closed: no connection");
        var store = new AiLinkStore(h.Folder);
        Eq("Claude", string.Join(",", store.Load().Select(p => p.Name)), "the pairing is kept for the next start (no key in it)");
        False(File.ReadAllText(Path.Combine(h.Folder, "ai-link.json")).Contains("key", StringComparison.OrdinalIgnoreCase), "no key in the list");
    }

    // ------------------------------------------------------------------ T733 refusals and masking

    /// <summary>T733: never outside the folders: another folder, "..", a relative path, a network path, \\?\, a file's other stream, a
    /// link (junction) inside the folder that leads out, .env, keys, certificates, .git, .ssh, Leaf's own folders inside a given one;
    /// what is listed hides them; key-like words in what is read are masked; a large file comes in parts; a binary one is not read.</summary>
    [SupportedOSPlatform("windows")]
    private static void T733Refusals()
    {
        string root = NewDir("s682-scope"), outside = NewDir("s682-outside"), own = Path.Combine(root, "leafdata");
        Directory.CreateDirectory(own);
        File.WriteAllText(Path.Combine(own, "settings.json"), "{}");
        var h = S682Host(forbidden: [own]);
        File.WriteAllText(Path.Combine(outside, "secret.txt"), "outside");
        File.WriteAllText(Path.Combine(root, "readme.md"), "token = abcdefgh12345678\nAuthorization: Bearer eyJhbGciOiJIUzI1NiJ9.abc.def\nhf_abcdefghijklmnopqrstuvwxyz123456 ghp_abcdefghijklmnopqrstuvwxyz0123456789\nplain words");
        File.WriteAllText(Path.Combine(root, ".env"), "API_KEY=1");
        File.WriteAllText(Path.Combine(root, "server.pem"), "x");
        File.WriteAllText(Path.Combine(root, "id_rsa"), "x");
        Directory.CreateDirectory(Path.Combine(root, ".git"));
        File.WriteAllText(Path.Combine(root, ".git", "config"), "x");
        Directory.CreateDirectory(Path.Combine(root, ".ssh"));
        File.WriteAllBytes(Path.Combine(root, "data.bin"), [1, 2, 0, 4, 5]);
        var big = new StringBuilder();
        for (int i = 1; i <= 40000; i++) big.Append("line ").Append(i).Append(" of a long file\n");
        File.WriteAllText(Path.Combine(root, "big.txt"), big.ToString());
        string link = Path.Combine(root, "out");
        using (var mk = Process.Start(new ProcessStartInfo("cmd.exe", "/c mklink /J \"" + link + "\" \"" + outside + "\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true }))
            mk!.WaitForExit(10000);
        True(Directory.Exists(link) && new DirectoryInfo(link).Attributes.HasFlag(FileAttributes.ReparsePoint), "a junction to the outside folder");
        try
        {
            var (c, _, _) = S682Pair(h, "Claude", root);
            JsonObject P(string p) => new() { ["path"] = p };
            S682Call(c, "leaf_read_file", P(Path.Combine(outside, "secret.txt")), true);
            S682Call(c, "leaf_read_file", P(Path.Combine(root, "..", Path.GetFileName(outside), "secret.txt")), true);
            S682Call(c, "leaf_read_file", P("readme.md"), true);
            S682Call(c, "leaf_read_file", P(@"\\localhost\c$\Windows\win.ini"), true);
            S682Call(c, "leaf_read_file", P(@"\\?\" + Path.Combine(root, "readme.md")), true);
            S682Call(c, "leaf_read_file", P(Path.Combine(root, "readme.md") + ":hidden"), true);
            S682Call(c, "leaf_read_file", P(Path.Combine(link, "secret.txt")), true);
            S682Call(c, "leaf_list_files", P(link), true);
            foreach (string s in new[] { ".env", "server.pem", "id_rsa", Path.Combine(".git", "config") }) S682Call(c, "leaf_read_file", P(Path.Combine(root, s)), true);
            S682Call(c, "leaf_list_files", P(Path.Combine(root, ".ssh")), true);
            S682Call(c, "leaf_read_file", P(Path.Combine(own, "settings.json")), true);
            string listed = S682Call(c, "leaf_list_files", P(root), false);
            True(listed.Contains("readme.md", StringComparison.Ordinal) && listed.Contains("big.txt", StringComparison.Ordinal), "the folder is listed");
            foreach (string s in new[] { ".env", "server.pem", "id_rsa", ".git", ".ssh", "leafdata", "out" })
                False(listed.Contains(" " + s + "\n", StringComparison.Ordinal) || listed.Contains("] " + s + "\n", StringComparison.Ordinal), s + " is not listed");
            string read = S682Call(c, "leaf_read_file", P(Path.Combine(root, "readme.md")), false);
            True(read.Contains("plain words", StringComparison.Ordinal), "the file is read");
            foreach (string s in new[] { "abcdefgh12345678", "eyJhbGciOiJIUzI1NiJ9", "hf_abcdefghij", "ghp_abcdefghij" }) False(read.Contains(s, StringComparison.Ordinal), s[..6] + "… is masked");
            True(read.Contains(AiLinkContract.Hidden, StringComparison.Ordinal), "with " + AiLinkContract.Hidden);
            True(S682Call(c, "leaf_file_summary", P(Path.Combine(root, "data.bin")), false).Contains(AiLinkContract.Hidden, StringComparison.Ordinal), "what Leaf's viewers say is masked too");
            S682Call(c, "leaf_read_file", P(Path.Combine(root, "data.bin")), true);
            string part = S682Call(c, "leaf_read_file", P(Path.Combine(root, "big.txt")), false);
            True(part.Length <= AiLinkContract.MaxRead + 300, "at most 256 KB at once");
            True(part.Contains("more: use startLine", StringComparison.Ordinal), "and it says how to go on");
            string later = S682Call(c, "leaf_read_file", new JsonObject { ["path"] = Path.Combine(root, "big.txt"), ["startLine"] = 39999, ["lines"] = 5 }, false);
            True(later.Contains("line 39999 of", StringComparison.Ordinal) && later.Contains("line 40000 of", StringComparison.Ordinal) && later.Contains("the end", StringComparison.Ordinal), "from a line on");
            S682Call(c, "leaf_nothing", null, true);
        }
        finally
        {
            h.Host.Dispose();
            try { Directory.Delete(link); } catch (IOException) { }
        }
        True(File.Exists(Path.Combine(outside, "secret.txt")), "the junction's target is still there");
    }

    // ------------------------------------------------------------------ T734 limits and the record

    /// <summary>T734: at most 60 calls a minute for each program (another program is not slowed); the record says when, who, which tool,
    /// what and how it went, with no file's content; it is kept below 1 MB (the older half in .old).</summary>
    [SupportedOSPlatform("windows")]
    private static void T734LimitsRecord()
    {
        var clock = new S682Clock();
        var h = S682Host(clock: clock);
        string a = NewDir("s682-rate");
        File.WriteAllText(Path.Combine(a, "a.txt"), "the words inside");
        try
        {
            var (c, _, _) = S682Pair(h, "Claude", a);
            var (d, _, _) = S682Pair(h, "Cursor", a);
            for (int i = 0; i < AiLinkContract.PerMinute; i++) S682Call(c, "leaf_scope", null, false);
            True(S682Call(c, "leaf_scope", null, true).Contains("Too many", StringComparison.Ordinal), "the 61st in a minute is refused");
            S682Call(d, "leaf_scope", null, false);
            clock.Now = clock.Now.AddSeconds(61);
            S682Call(c, "leaf_scope", null, false);
            S682Call(c, "leaf_read_file", new JsonObject { ["path"] = Path.Combine(a, "a.txt") }, false);
            S682Call(c, "leaf_read_file", new JsonObject { ["path"] = @"C:\Windows\win.ini" }, true);
            var recent = h.Host.Recent(5);
            string all = string.Join("\n", recent);
            True(all.Contains("Claude\tleaf_read_file\t" + Path.Combine(a, "a.txt") + "\tok", StringComparison.Ordinal), "a reading is recorded: who, tool, file, ok");
            True(all.Contains("Claude\tleaf_read_file\tC:\\Windows\\win.ini\trefused", StringComparison.Ordinal), "a refusal too");
            True(File.ReadAllText(Path.Combine(h.Folder, "ai-link-log.txt")).Contains("too many", StringComparison.Ordinal), "and the calls over the limit");
            False(File.ReadAllText(Path.Combine(h.Folder, "ai-link-log.txt")).Contains("the words inside", StringComparison.Ordinal), "never what was read");
            string when = new DateTimeOffset(2026, 12, 23, 9, 1, 1, TimeSpan.Zero).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
            True(recent.Any(r => r.StartsWith(when, StringComparison.Ordinal)), "with the time, as the computer's clock says it");
        }
        finally { h.Host.Dispose(); }
        var store = new AiLinkStore(NewDir("s682-log"));
        for (int i = 0; i < 12000; i++) store.Record(clock.Now, "Claude", "leaf_read_file", new string('x', 80), "ok");
        True(new FileInfo(store.LogFile).Length <= AiLinkStore.MaxLog + 4096, "the record stays below 1 MB");
        True(File.Exists(store.LogFile + ".old"), "the older part in .old");
    }

    // ------------------------------------------------------------------ T735 the real --mcp-stdio program

    [SupportedOSPlatform("windows")]
    private sealed class S682Mcp : IDisposable
    {
        private readonly Process _p;
        private int _id;

        public S682Mcp(string exe, string kit, string name)
        {
            var info = new ProcessStartInfo(exe, ["--mcp-stdio", "--name", name])
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
                StandardOutputEncoding = new UTF8Encoding(false), StandardInputEncoding = new UTF8Encoding(false),
            };
            info.Environment[DataFolders.KitVariable] = kit;
            _p = Process.Start(info)!;
        }

        public JsonObject Ask(string method, JsonObject? args = null)
        {
            int id = ++_id;
            _p.StandardInput.WriteLine(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method, ["params"] = args ?? [] }.ToJsonString());
            _p.StandardInput.Flush();
            var line = _p.StandardOutput.ReadLineAsync();
            if (!line.Wait(TimeSpan.FromSeconds(30)) || line.Result is null) throw new TimeoutException("--mcp-stdio did not answer " + method);
            var m = (JsonObject)JsonNode.Parse(line.Result)!;
            Eq(id, (int?)m["id"], "the answer to " + method);
            return m;
        }

        /// <summary>T739: a line as it is, and the answer.</summary>
        public JsonObject Raw(string line)
        {
            _p.StandardInput.WriteLine(line);
            _p.StandardInput.Flush();
            var answer = _p.StandardOutput.ReadLineAsync();
            if (!answer.Wait(TimeSpan.FromSeconds(30)) || answer.Result is null) throw new TimeoutException("--mcp-stdio did not answer " + line);
            return (JsonObject)JsonNode.Parse(answer.Result)!;
        }

        public void Tell(string method) { _p.StandardInput.WriteLine(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method }.ToJsonString()); _p.StandardInput.Flush(); }

        public (string Text, bool Error) Call(string tool, JsonObject? args = null)
        {
            var r = Ask("tools/call", new JsonObject { ["name"] = tool, ["arguments"] = args ?? [] })["result"]!;
            return ((string)r["content"]![0]!["text"]!, (bool)r["isError"]!);
        }

        public int End()
        {
            _p.StandardInput.Close();
            if (!_p.WaitForExit(10000)) { _p.Kill(); return -1; }
            return _p.ExitCode;
        }

        public void Dispose()
        {
            if (!_p.HasExited) { try { _p.Kill(); } catch (InvalidOperationException) { } }
            _p.Dispose();
        }
    }

    /// <summary>T735 (Stem V531 end to end): Leaf Studio.exe --mcp-stdio, the real program, with a test kit (its own pipe and keys): it
    /// answers initialize, tools/list (only reading tools, none for projects in S6.82), ping; a call while Leaf is closed says to open it;
    /// the first call with Leaf open tells the code that Leaf shows the person; after 允許 it reads; a new start of the program comes back
    /// with its key and is not asked again; a revoked one must pair again.</summary>
    [SupportedOSPlatform("windows")]
    private static void T735McpStdio()
    {
        string exe = Path.Combine(_repo, "app", "Shell.Desktop", "bin", "Release", "net10.0", "Leaf Studio.exe");
        True(File.Exists(exe), "Leaf Studio.exe is built");
        string kit = NewDir("s682-kit"), folder = NewDir("s682-mcp");
        File.WriteAllText(Path.Combine(folder, "notes.md"), "# hello from the folder");
        string pipe = AiPrograms.PipeFor(kit);
        using (var closed = new S682Mcp(exe, kit, "Claude Code"))
        {
            var init = closed.Ask("initialize", new JsonObject { ["protocolVersion"] = "2025-06-18", ["capabilities"] = new JsonObject(), ["clientInfo"] = new JsonObject { ["name"] = "test" } });
            Eq("2025-06-18", (string?)init["result"]?["protocolVersion"], "the version asked");
            Eq("leaf-studio", (string?)init["result"]?["serverInfo"]?["name"], "its name");
            closed.Tell("notifications/initialized");
            var tools = closed.Ask("tools/list")["result"]!["tools"]!.AsArray();
            Eq(AiLinkContract.Tools.Count, tools.Count, "every tool");
            // S6.83 (H4 A; was S6.82: every tool only reads, no project tool): only the three that add something for the person to decide do not only read
            True(tools.All(t => (bool?)t!["annotations"]?["readOnlyHint"] == !AiLinkContract.Proposes((string)t!["name"]!)), "only the proposing tools do not only read");
            Eq(4, tools.Count(t => (bool?)t!["annotations"]?["readOnlyHint"] == false), "four propose (S6.83b: leaf_file_propose)");
            True(tools.All(t => (bool?)t!["annotations"]?["destructiveHint"] == false), "none deletes or changes");
            Eq(new JsonObject().ToJsonString(), closed.Ask("ping")["result"]!.ToJsonString(), "ping");
            Eq(-32601, (int?)closed.Ask("resources/list")["error"]?["code"], "what it does not have");
            var (text, error) = closed.Call("leaf_scope");
            True(error && text.Contains("Leaf Studio is not open", StringComparison.Ordinal), "Leaf closed: it says to open Leaf Studio");
            Eq(0, closed.End(), "it ends with its input");
        }
        var port = new S682Port { Answer = (n, _) => n == "Claude Code" ? new AiScope([folder]) : null };
        var secrets = new S682Secrets();
        var host = new AiLinkHost(new AiLinkStore(Path.Combine(kit, "ai-link")), secrets, port, pipe, []) { AskTime = TimeSpan.FromSeconds(20) };
        host.Start();
        try
        {
            using (var mcp = new S682Mcp(exe, kit, "Claude Code"))
            {
                mcp.Ask("initialize", new JsonObject { ["protocolVersion"] = "2025-03-26" });
                var (first, firstError) = mcp.Call("leaf_scope");
                True(firstError && first.Contains("Not paired yet", StringComparison.Ordinal), "the first call: not paired yet");
                var sw = Stopwatch.StartNew();
                while (port.Asked.Count == 0 && sw.Elapsed < TimeSpan.FromSeconds(20)) Thread.Sleep(50);
                Eq(1, port.Asked.Count, "Leaf asked the person");
                True(first.Contains(port.Asked[0].Code, StringComparison.Ordinal), "with the same code the AI program was told");
                Eq("Claude Code", port.Asked[0].Name, "and its name");
                (string Text, bool Error) scope = ("", true);
                for (sw.Restart(); sw.Elapsed < TimeSpan.FromSeconds(20); Thread.Sleep(100))
                    if (!(scope = mcp.Call("leaf_scope")).Error) break;
                False(scope.Error, "after 允許 it works");
                True(scope.Text.Contains(folder, StringComparison.OrdinalIgnoreCase), "its folder");
                True(mcp.Call("leaf_read_file", new JsonObject { ["path"] = Path.Combine(folder, "notes.md") }).Text.Contains("hello from the folder", StringComparison.Ordinal), "it reads");
                Eq(0, mcp.End(), "ended");
            }
            True(Directory.GetFiles(Path.Combine(kit, "ai-link", "clients")).Length == 1, "its key is kept in the kit, by Windows' encryption");
            using (var again = new S682Mcp(exe, kit, "Claude Code"))
            {
                again.Ask("initialize");
                var (t, e) = again.Call("leaf_list_files", new JsonObject { ["path"] = folder });
                False(e, "a new start comes back with its key: " + t);
                Eq(1, port.Asked.Count, "the person is not asked again");
                host.Revoke(host.Pairings[0].Id);
                Thread.Sleep(300);
                var (t2, e2) = again.Call("leaf_scope");
                True(e2, "revoked: refused (" + t2 + ")");
                again.End();
            }
            Eq(0, secrets.Keys.Count, "Leaf's key for it is gone");
        }
        finally { host.Dispose(); }
    }

    // ------------------------------------------------------------------ T736 reading helpers

    /// <summary>T736: what leaf_file_summary and leaf_code_outline give, as the 工作台 reads them: a .zip's list, a picture's size, the
    /// first bytes of a binary file, nothing for plain text (read it as text), a program's classes and functions with their lines;
    /// git only when the 工作台's programs are allowed.</summary>
    private static void T736Reading()
    {
        string d = NewDir("s682-read");
        string zip = Path.Combine(d, "a.zip");
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(z.CreateEntry("docs/readme.txt").Open())) w.Write("hi");
            z.CreateEntry("src/");
        }
        string zs = LeafStem.UI.Companion.AiReading.Summary(zip, k => k, null)!;
        True(zs.Contains("docs/readme.txt", StringComparison.Ordinal) && zs.Contains("2 items", StringComparison.Ordinal), "a .zip's list");
        string png = Path.Combine(d, "p.png");
        File.WriteAllBytes(png, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 1, 0x2C, 0, 0, 0, 0xC8, 8, 6, 0, 0, 0, 0, 0, 0, 0]);
        True(LeafStem.UI.Companion.AiReading.Summary(png, k => k, null)!.Contains("300 × 200", StringComparison.Ordinal), "a picture's size");
        string bin = Path.Combine(d, "x.dat");
        File.WriteAllBytes(bin, [0xDE, 0xAD, 0, 0xBE, 0xEF]);
        True(LeafStem.UI.Companion.AiReading.Summary(bin, k => k, null)!.Contains("DEAD00BEEF", StringComparison.Ordinal), "a binary file's first bytes");
        string txt = Path.Combine(d, "t.log");
        File.WriteAllText(txt, "plain text");
        Eq(null, LeafStem.UI.Companion.AiReading.Summary(txt, k => k, null), "plain text: read it as text");
        True(LeafStem.UI.Companion.AiReading.Summary(Path.Combine(d, "doc.pdf"), k => k, null) is null, "no file: nothing");
        string cs = Path.Combine(d, "Shop.cs");
        File.WriteAllText(cs, "namespace N;\npublic class Shop\n{\n    public int Total(int a) => a;\n    private void Clear() { }\n}\n");
        string outline = S682Wait(LeafStem.UI.Companion.AiReading.Outline(cs))!;
        True(outline.Contains("Shop", StringComparison.Ordinal) && outline.Contains("Total", StringComparison.Ordinal) && outline.Contains("line 4", StringComparison.Ordinal), "a program's outline with lines");
        Eq(null, S682Wait(LeafStem.UI.Companion.AiReading.Outline(txt)), "no language: no outline");
        bool was = LeafStem.Engine.Processes.StemProcess.Allowed;
        LeafStem.Engine.Processes.StemProcess.Allowed = false;
        try { True(S682Wait(LeafStem.UI.Companion.AiReading.Git(d, false, _ => true)).Contains("git was not run", StringComparison.Ordinal), "git only when programs are allowed"); }
        finally { LeafStem.Engine.Processes.StemProcess.Allowed = was; }
    }

    // ------------------------------------------------------------------ T737 設定 → AI 程式

    [SupportedOSPlatform("windows")]
    private static (Window Window, ShellViewModel Vm, ShellView View, string Pipe, string Data) S682Open(string? kit = null)
    {
        var s = Services(NotesEnv([], out _), NewDir("s682-shell"));
        string data = NewDir("s682-data"), pipe = "leaf-studio-ai-ui-" + Guid.NewGuid().ToString("N");
        var (window, vm, view) = Open(new ShellServices
        {
            Records = s.Records, OpenInSystem = s.OpenInSystem, Notes = s.Notes, Camera = s.Camera, RestoreCameraTempRoot = s.RestoreCameraTempRoot, Settings = s.Settings,
            LocateAlgo = s.LocateAlgo, AlgoSessionBase = s.AlgoSessionBase, AlgoStartDelay = null, HandwritingUserData = s.HandwritingUserData, CreateNotes = s.CreateNotes,
            EngineStatus = s.EngineStatus, TempRoot = NewDir("s682-temp"), StemData = NewDir("s682-stem"), AiPipe = pipe, AiData = data,
        });
        return (window, vm, view, pipe, data);
    }

    /// <summary>T737: the section is there only with a pipe and a folder (never the person's in tests); off at first (nothing listens);
    /// turned on it is saved and listens; a program asks: the pairing card shows its name, the code, the warning that what it reads may
    /// go to an outside service, the 工作台's folders to tick; 允許 pairs it with the folder ticked; the row says connected; 範圍 changes
    /// the folders; 中斷連線 cuts it off and keeps the pairing; 撤銷配對 (asked first) removes it; off: nothing listens; the record is shown.</summary>
    [SupportedOSPlatform("windows")]
    private static void T737Settings()
    {
        var plain = Open(Services(NotesEnv([], out _), NewDir("s682-plain")));
        plain.Vm.Navigate(ShellViewModel.SettingsKey);
        Pump(() => true);
        False(S621Has(plain.View, AN.Card), "no AI programs section without a pipe and a folder");
        Close(plain.Window, plain.Vm);

        var (window, vm, view, pipe, data) = S682Open();
        string folder = NewDir("s682-wbfolder"), other = NewDir("s682-wbother");
        File.WriteAllText(Path.Combine(folder, "a.txt"), "words");
        try
        {
            vm.Navigate(ShellViewModel.WorkbenchKey);
            Pump(() => vm.Workbench is not null);
            var open = vm.Workbench!.OpenFolder(folder);
            Pump(() => open.IsCompleted && vm.Workbench.Root is not null);
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => S621Has(view, AN.Card));
            True(Named<RadioButton>(view, AN.Off).IsChecked == true, "off at first");
            False(S634Pipe(pipe), "nothing listens");
            True(Named<SelectableTextBlock>(view, AN.How).Text!.Contains("--mcp-stdio", StringComparison.Ordinal), "how to add it in the AI program");
            Named<RadioButton>(view, AN.On).IsChecked = true;
            S682cAllow(AiAllowKind.Access, vm);          // S6.82c (spec 9.1): the first time, the small window asks; the judgments below are the same
            Pump(() => S634Pipe(pipe) && vm.Ai!.State == BridgeState.Listening, 10);
            True(vm.Services.Settings.LoadAiPrograms(), "saved");

            Window? card = null;
            void Seen(Window w) => card = w;
            AiPairDialog.Opened += Seen;
            AiLinkClient? client = null;
            Task<(Guid Id, byte[] Key)?>? paired = null;
            try
            {
                client = S682Wait(AiLinkClient.Connect(pipe, TimeSpan.FromSeconds(5), CancellationToken.None))!;
                var hello = client.Hello("Cursor", null, null, CancellationToken.None);
                Pump(() => hello.IsCompleted, 10);
                paired = client.Pair("Cursor", "7305", CancellationToken.None);
                Pump(() => card is not null, 10);
                string said = string.Join("\n", card!.GetVisualDescendantsText());
                True(said.Contains("Cursor", StringComparison.Ordinal) && said.Contains("7305", StringComparison.Ordinal), "the card shows the name and the code");
                True(said.Contains(vm.T("ai.pair.cloud"), StringComparison.Ordinal), "and the warning");
                var box = Named<CheckBox>(card!, AiPairDialog.Folder(0));
                Eq(folder, (string?)box.Content, "the 工作台's folder is offered");
                False(box.IsChecked == true, "not ticked at first");
                box.IsChecked = true;
                Named<Button>(card!, AiPairDialog.Allow).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(() => paired.IsCompleted, 10);
                True(paired.Result is not null, "paired");
            }
            finally { AiPairDialog.Opened -= Seen; }
            // S6.82c (F5 A): the paired programs and the record are in the AI task manager now
            True(vm.Ai!.SetManager(true), "the AI task manager may look");
            _ = view.OpenAiManager();
            Pump(() => view.AiManager is not null, 10);
            var manager = view.AiManager!;
            string key = "";
            Pump(() => vm.Ai.Pairings.Count == 1 && vm.Ai.Connected.Count == 1 && (key = manager.Rows?.Rows.FirstOrDefault(r => r.Pairing is not null && r.Connected)?.Key ?? "").Length > 0, 20);
            S682cUnfold(manager, key);
            Pump(() => S621Has(manager, MN.Button(key, "pause")), 10);
            Eq(folder, vm.Ai!.Pairings[0].Scope.Folders.Single(), "with the folder ticked");
            True(Named<TextBlock>(manager, MN.Leaf(key)).Text!.Contains(vm.T("ai.row.connected"), StringComparison.Ordinal), "the row says connected");
            var read = client!.Call("leaf_read_file", new JsonObject { ["path"] = Path.Combine(folder, "a.txt") }, CancellationToken.None);
            Pump(() => read.IsCompleted, 10);
            False(read.Result.Error, "it reads its folder through the real shell");
            var now = client.Call("leaf_now", [], CancellationToken.None);
            Pump(() => now.IsCompleted, 10);
            True(now.Result.Text.Contains(folder, StringComparison.OrdinalIgnoreCase), "leaf_now sees the 工作台's folder");
            Named<TabControl>(manager, MN.Tabs).SelectedIndex = 1;
            Pump(() => S621Has(manager, MN.Log) && Named<TextBlock>(manager, MN.Log).Text!.Contains("leaf_read_file", StringComparison.Ordinal), 10);
            Named<TabControl>(manager, MN.Tabs).SelectedIndex = 0;
            Pump(() => S621Has(manager, MN.Button(key, "pause")), 5);

            vm.Ai.SetFolders(vm.Ai.Pairings[0].Id, [folder, other]);
            Pump(() => vm.Ai.Pairings[0].Scope.Folders.Count == 2, 5);
            // S6.83 (H6 A; was 中斷連線, which let it come back with its next call): 暫停 keeps the pairing and refuses every call until 繼續
            Named<Button>(manager, MN.Button(key, "pause")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => vm.Ai.Pairings[0].Paused && S621Has(manager, MN.Button(key, "resume")), 10);
            Eq(1, vm.Ai.Pairings.Count, "暫停 keeps the pairing");
            var paused = client.Call("leaf_read_file", new JsonObject { ["path"] = Path.Combine(folder, "a.txt") }, CancellationToken.None);
            Pump(() => paused.IsCompleted, 10);
            True(paused.Result.Error && paused.Result.Text.Contains("paused", StringComparison.Ordinal), "paused: refused (" + paused.Result.Text + ")");
            Named<Button>(manager, MN.Button(key, "resume")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => !vm.Ai.Pairings[0].Paused && S621Has(manager, MN.Button(key, "pause")), 10);
            var again = client.Call("leaf_read_file", new JsonObject { ["path"] = Path.Combine(folder, "a.txt") }, CancellationToken.None);
            Pump(() => again.IsCompleted, 10);
            False(again.Result.Error, "繼續: it reads again");
            string? asked = null;
            manager.Confirm = q => { asked = q; return Task.FromResult(true); };
            Pump(() => S621Has(manager, MN.Button(key, "revoke")), 5);
            Named<Button>(manager, MN.Button(key, "revoke")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => vm.Ai.Pairings.Count == 0, 10);
            True(asked?.Contains("Cursor", StringComparison.Ordinal) == true, "asked before revoking");
            Eq(0, Directory.Exists(Path.Combine(data, "keys")) ? Directory.GetFiles(Path.Combine(data, "keys")).Length : 0, "its key is deleted");
            Named<RadioButton>(view, AN.Off).IsChecked = true;
            Pump(() => !S634Pipe(pipe), 10);
            False(vm.Services.Settings.LoadAiPrograms(), "off is saved");
            S682Wait(client.DisposeAsync().AsTask().ContinueWith(_ => true));
        }
        finally { Close(window, vm); }
        False(S634Pipe(pipe), "closed: nothing listens");
    }
}

internal static class S682Visual
{
    public static IEnumerable<string> GetVisualDescendantsText(this Control root) =>
        Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<TextBlock>().Select(t => t.Text ?? "")
            .Concat(Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<ContentControl>().Select(c => c.Content as string ?? ""));

    public static IEnumerable<T> GetVisualDescendantsOf<T>(this Control root) => Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(root).OfType<T>();
}
