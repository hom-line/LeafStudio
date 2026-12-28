extern alias leafcore;

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using DuplexScanPDF.Shell.UI.AiPrograms;
using leafcore::Leaf.Bridge;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.82, after the Codex and Copilot reviews (2026-12-23): the holes they found, closed.</summary>
internal static partial class Program
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern uint GetShortPathNameW(string longPath, [Out] char[] shortPath, uint size);

    private static string S682Short(string path)
    {
        var b = new char[1024];
        uint n = GetShortPathNameW(path, b, (uint)b.Length);
        return n is > 0 and < 1024 ? new string(b, 0, (int)n) : path;
    }

    /// <summary>T738: an 8.3 name (ENV~1) or a trailing dot does not get past the secret names; a folder given that is itself .ssh gives
    /// nothing; a whole drive may be given (D:\); a private key is hidden in every piece asked for; "password": "…" in JSON and .crt
    /// files; UTF-16 text is read and masked; a line longer than 256 KB is cut, not skipped for ever; the limit is bytes (Chinese
    /// text stays under the pipe's line); git names only what the program may read; what may be read narrowed during a slow call: the
    /// answer is not given.</summary>
    [SupportedOSPlatform("windows")]
    private static void T738ReviewPaths()
    {
        string root = NewDir("s682-review");
        File.WriteAllText(Path.Combine(root, ".env"), "API_KEY=abcdefgh123");
        File.WriteAllText(Path.Combine(root, "site.crt"), "x");
        File.WriteAllText(Path.Combine(root, "config.json"), "{\"password\": \"example-value\", \"name\": \"plain\"}");
        File.WriteAllText(Path.Combine(root, "key.txt"), "before\n-----BEGIN RSA PRIVATE KEY-----\nMIIEsecretline1\nMIIEsecretline2\n-----END RSA PRIVATE KEY-----\nafter\n");
        File.WriteAllText(Path.Combine(root, "wide.txt"), "hello wide sk-ABCDEFGHIJKLMNOPQRSTUVWX12\n", new UnicodeEncoding(false, true));
        File.WriteAllText(Path.Combine(root, "long.txt"), new string('a', 300 * 1024) + "\nsecond line\n");
        var zh = new StringBuilder();
        for (int i = 0; i < 100; i++) zh.Append(new string('字', 3000)).Append('\n');
        File.WriteAllText(Path.Combine(root, "zh.txt"), zh.ToString());
        string ssh = Path.Combine(root, ".ssh");
        Directory.CreateDirectory(ssh);
        File.WriteAllText(Path.Combine(ssh, "notes.txt"), "x");
        File.WriteAllText(Path.Combine(root, "a.txt"), "x");
        var h = S682Host();
        try
        {
            var (c, id, _) = S682Pair(h, "Codex", root, ssh);
            JsonObject P(string p) => new() { ["path"] = p };
            string shortEnv = S682Short(Path.Combine(root, ".env"));
            if (!shortEnv.EndsWith(".env", StringComparison.OrdinalIgnoreCase))
                True(S682Call(c, "leaf_read_file", P(shortEnv), true).Contains("never gives", StringComparison.Ordinal), "the 8.3 name " + Path.GetFileName(shortEnv) + " is .env too");
            else Console.WriteLine("    (8.3 names are off on this disk: that part is not checked)");
            S682Call(c, "leaf_read_file", P(Path.Combine(root, ".env.")), true);
            S682Call(c, "leaf_read_file", P(Path.Combine(root, ".ENV")), true);
            S682Call(c, "leaf_read_file", P(Path.Combine(root, "site.crt")), true);
            S682Call(c, "leaf_read_file", P(Path.Combine(ssh, "notes.txt")), true);
            S682Call(c, "leaf_list_files", P(ssh), true);
            string json = S682Call(c, "leaf_read_file", P(Path.Combine(root, "config.json")), false);
            True(!json.Contains("example-value", StringComparison.Ordinal) && json.Contains("plain", StringComparison.Ordinal), "\"password\": \"…\" is masked");
            string whole = S682Call(c, "leaf_read_file", P(Path.Combine(root, "key.txt")), false);
            True(whole.Contains("before", StringComparison.Ordinal) && whole.Contains("after", StringComparison.Ordinal) && !whole.Contains("MIIE", StringComparison.Ordinal), "a key is hidden");
            string middle = S682Call(c, "leaf_read_file", new JsonObject { ["path"] = Path.Combine(root, "key.txt"), ["startLine"] = 3, ["lines"] = 1 }, false);
            False(middle.Contains("MIIE", StringComparison.Ordinal), "and its middle lines alone too");
            string wide = S682Call(c, "leaf_read_file", P(Path.Combine(root, "wide.txt")), false);
            True(wide.Contains("hello wide", StringComparison.Ordinal) && !wide.Contains("sk-ABCDEF", StringComparison.Ordinal), "UTF-16 text is read, and masked");
            string longLine = S682Call(c, "leaf_read_file", P(Path.Combine(root, "long.txt")), false);
            True(longLine.Contains("only its start", StringComparison.Ordinal) && longLine.Contains("startLine 2", StringComparison.Ordinal), "a too long line: its start, then the next line");
            True(S682Call(c, "leaf_read_file", new JsonObject { ["path"] = Path.Combine(root, "long.txt"), ["startLine"] = 2 }, false).Contains("second line", StringComparison.Ordinal), "and the next line comes");
            string chinese = S682Call(c, "leaf_read_file", P(Path.Combine(root, "zh.txt")), false);
            True(Encoding.UTF8.GetByteCount(chinese) <= AiLinkContract.MaxRead + 2000 && chinese.Contains('字'), "at most 256 KB of bytes (" + Encoding.UTF8.GetByteCount(chinese) + "), through the pipe");
            h.Port.GitFiles = [Path.Combine(root, "a.txt"), Path.Combine(root, ".env"), Path.Combine(root, "gone.txt"), Path.Combine(NewDir("s682-other"), "b.txt")];
            string git = S682Call(c, "leaf_git", new JsonObject { ["folder"] = root }, false);
            True(git.Contains("a.txt", StringComparison.Ordinal) && git.Contains("gone.txt", StringComparison.Ordinal), "git names its files (a deleted one too)");
            False(git.Contains(".env", StringComparison.Ordinal) || git.Contains("b.txt", StringComparison.Ordinal), "never a secret's or another folder's");
            // narrowed while a slow viewer reads
            var release = new TaskCompletionSource();
            h.Port.Hold = () => release.Task;
            var slow = c.Call("leaf_file_summary", P(Path.Combine(root, "a.txt")), CancellationToken.None);
            Thread.Sleep(300);
            h.Host.SetScope(id, new AiScope([ssh]));
            release.SetResult();
            var (said, refused) = S682Wait(slow);
            True(refused && said.Contains("changed", StringComparison.Ordinal), "narrowed meanwhile: no answer (" + said + ")");
            h.Port.Hold = null;
            // a whole drive
            string drive = Path.GetPathRoot(root)!;
            h.Host.SetScope(id, new AiScope([drive]));
            True(S682Call(c, "leaf_read_file", P(Path.Combine(root, "a.txt")), false).Contains("the end", StringComparison.Ordinal), "a whole drive (" + drive + ") may be given");
        }
        finally { h.Host.Dispose(); }
    }

    /// <summary>T739: --mcp-stdio answers what is not a request with JSON-RPC's errors and goes on; after three refused pairings the
    /// connection ends (its place is free again); another Leaf Studio's revoke is seen; a pairing file with a number for a name loses
    /// that pairing only; a refusal is told once, then a new code is asked.</summary>
    [SupportedOSPlatform("windows")]
    private static void T739ReviewPipe()
    {
        string exe = Path.Combine(_repo, "app", "Shell.Desktop", "bin", "Release", "net10.0", "Leaf Studio.exe");
        string kit = NewDir("s682-kit2");
        using (var mcp = new S682Mcp(exe, kit, "Cursor"))
        {
            Eq(-32600, (int?)mcp.Raw("[1,2]")["error"]?["code"], "not an object");
            Eq(-32600, (int?)mcp.Raw("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":7}")["error"]?["code"], "a method that is a number");
            Eq(-32600, (int?)mcp.Raw("{\"jsonrpc\":\"2.0\",\"id\":{\"a\":1},\"method\":\"ping\"}")["error"]?["code"], "an id that is an object");
            var bad = mcp.Raw("{\"jsonrpc\":\"2.0\",\"id\":6,\"method\":\"tools/call\",\"params\":{\"name\":7}}");
            True(bad["error"] is not null, "a tool's name that is a number: an error");
            Eq(-32700, (int?)mcp.Raw("{not json")["error"]?["code"], "not JSON");
            Eq(new JsonObject().ToJsonString(), mcp.Ask("ping")["result"]!.ToJsonString(), "and it goes on");
            Eq(0, mcp.End(), "ended");
        }
        // three refused pairings: the connection ends
        var h = S682Host();
        try
        {
            h.Port.Answer = (_, _) => null;
            var c = S682Wait(AiLinkClient.Connect(h.Pipe, TimeSpan.FromSeconds(5), CancellationToken.None))!;
            False(S682Wait(c.Hello("Spam", null, null, CancellationToken.None)), "not paired");
            for (int i = 0; i < 3; i++)
            {
                Eq(null, S682Wait(c.Pair("Spam", "1234", CancellationToken.None)), "refused " + (i + 1));
                Eq("rejected", c.Refused, "and it is told why");
            }
            bool ended;
            try { ended = S682Wait(c.Pair("Spam", "1234", CancellationToken.None)) is null && !c.Connected; }
            catch (AggregateException e) when (e.InnerException is IOException) { ended = true; }
            True(ended, "the fourth try: the connection is ended");
            c.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5));
            // another Leaf Studio revoked it (the file changed): this one sees it
            var (c2, id, _) = S682Pair(h, "Copilot", NewDir("s682-r"));
            S682Call(c2, "leaf_scope", null, false);
            Thread.Sleep(50);
            new AiLinkStore(h.Folder).Save([]);
            bool cut;
            try { cut = S682Call(c2, "leaf_scope", null, true).Contains("revoked", StringComparison.Ordinal); }
            catch (AggregateException e) when (e.InnerException is IOException) { cut = true; }          // or its connection was ended
            True(cut, "revoked in the other Leaf Studio");
            False(h.Host.Pairings.Any(p => p.Id == id), "and gone here");
        }
        finally { h.Host.Dispose(); }
        string broken = NewDir("s682-broken");
        File.WriteAllText(Path.Combine(broken, "ai-link.json"), "{\"version\":1,\"pairings\":[{\"id\":\"" + Guid.NewGuid() + "\",\"name\":5,\"folders\":[]},{\"id\":\"" + Guid.NewGuid() + "\",\"name\":\"Good\",\"folders\":[3,\"C:\\\\x\"]}]}");
        var loaded = new AiLinkStore(broken).Load();
        Eq(1, loaded.Count, "the pairing with a number for a name is left out, the other stays");
        Eq("Good", loaded[0].Name, "the good one");
        Eq(1, loaded[0].Scope.Folders.Count, "its folder that is a number is left out");
        True(AiPrograms.Forbidden(kit).Contains(kit), "the kit's folder is never given");
    }
}
