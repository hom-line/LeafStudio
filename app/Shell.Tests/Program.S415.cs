using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.15 T127-T128: the sync core and the Google provider against the Tk version (spec
/// `_handoff/S4_15_ACCOUNT_SYNC_SPEC_zh_TW.md` section 3). The Tk answers come from tools/s415_reference.py, run with
/// APPDATA, LOCALAPPDATA, TEMP and TMP inside its own throw-away folder (it refuses otherwise). Nothing here opens a
/// network connection: the Google side uses a fake HTTP handler that fails on any request it was not given an answer
/// for, and the sign-in's browser is a fake that calls the loopback address itself.</summary>
internal static partial class Program
{
    private static JsonObject? _ref415;
    private static string _dir415 = "";

    // tmp/tk/google_sync.py lines 116-143 and 145-181: raw UTF-8 JSON in google_token.bin,
    // entropy ASCII "DuplexScanPDF-google-sync", flag 0x1 (CRYPTPROTECT_UI_FORBIDDEN),
    // no LOCAL_MACHINE flag (current Windows user scope), no prefix or Base64 encoding.
    private static readonly byte[] TkEntropy415 = Encoding.ASCII.GetBytes("DuplexScanPDF-google-sync");
    private const int TkDpapiFlags415 = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct TkBlob415 { public int Size; public IntPtr Data; }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool CryptProtectData(ref TkBlob415 input, string description, ref TkBlob415 entropy,
        IntPtr reserved, IntPtr prompt, int flags, out TkBlob415 output);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool CryptUnprotectData(ref TkBlob415 input, IntPtr description, ref TkBlob415 entropy,
        IntPtr reserved, IntPtr prompt, int flags, out TkBlob415 output);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr LocalFree(IntPtr memory);

    private static byte[] TkDpapi415(byte[] data, bool protect)
    {
        var inputPin = GCHandle.Alloc(data, GCHandleType.Pinned);
        var entropyPin = GCHandle.Alloc(TkEntropy415, GCHandleType.Pinned);
        try
        {
            var input = new TkBlob415 { Size = data.Length, Data = inputPin.AddrOfPinnedObject() };
            var entropy = new TkBlob415 { Size = TkEntropy415.Length, Data = entropyPin.AddrOfPinnedObject() };
            bool ok = protect
                ? CryptProtectData(ref input, "DuplexScanPDF", ref entropy, IntPtr.Zero, IntPtr.Zero, TkDpapiFlags415, out var output)
                : CryptUnprotectData(ref input, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero, TkDpapiFlags415, out output);
            if (!ok) throw new CryptographicException("Tk-compatible DPAPI failed");
            try
            {
                byte[] result = new byte[output.Size];
                Marshal.Copy(output.Data, result, 0, result.Length);
                return result;
            }
            finally { LocalFree(output.Data); }
        }
        finally { entropyPin.Free(); inputPin.Free(); }
    }

    private static ProcessStartInfo Py415(string root, IEnumerable<string> args)
    {
        string a = Path.Combine(root, "env", "appdata"), l = Path.Combine(root, "env", "local"), t = Path.Combine(root, "env", "temp");
        foreach (string d in new[] { a, l, t }) Directory.CreateDirectory(d);
        var psi = new ProcessStartInfo(Python()) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = TkRoot() };
        foreach (string arg in new[] { "-I", "-X", "utf8", "-W", "ignore" }.Concat(args)) psi.ArgumentList.Add(arg);
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["APPDATA"] = a;
        psi.Environment["LOCALAPPDATA"] = l;
        psi.Environment["TEMP"] = t;
        psi.Environment["TMP"] = t;
        psi.Environment["DS_REAL_APPDATA"] = a;
        return psi;
    }

    private static string RunPy415(ProcessStartInfo psi, string what)
    {
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        string o = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(300_000)) { p.Kill(true); throw new TimeoutException(what); }
        True(p.ExitCode == 0, what + ": " + o.Trim() + err.Result.Trim());
        return o;
    }

    /// <summary>tools/s415_reference.py's answers (made once per run).</summary>
    private static JsonObject Ref415()
    {
        if (_ref415 is not null) return _ref415;
        string root = TkRef("s415", root =>
            RunPy415(Py415(root, [Path.Combine(TkRoot(), "tools", "s415_reference.py"), root]), "tools/s415_reference.py made the reference"));
        string a = Path.Combine(root, "env", "appdata");
        True(!Directory.EnumerateFileSystemEntries(a, "*", SearchOption.AllDirectories).Any(), "the reference wrote nothing into its APPDATA");
        _dir415 = root;
        _ref415 = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "reference.json"), Encoding.UTF8))!.AsObject();
        return _ref415;
    }

    private static void PyEq415(JsonNode? expected, JsonNode? actual, string what)
    {
        if (!SyncCore.PyEquals(expected, actual))
            throw new InvalidOperationException($"{what}: expected <{expected?.ToJsonString()}>, got <{actual?.ToJsonString()}>");
    }

    private static void CopyTree415(string src, string dst)
    {
        Directory.CreateDirectory(dst);
        foreach (string d in Directory.EnumerateDirectories(src, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(dst, Path.GetRelativePath(src, d)));
        foreach (string f in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            string to = Path.Combine(dst, Path.GetRelativePath(src, f));
            File.Copy(f, to);
            File.SetLastWriteTimeUtc(to, File.GetLastWriteTimeUtc(f));
        }
    }

    private static JsonNode? File415(string path) => JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8));

    // ------------------------------------------------------------------ T127
    private static void T127SyncCore()
    {
        var r = Ref415();
        string device = AppStore.Str(r["device_name"]);
        double now = SyncCore.Float(r["now"]);

        // merge and validate, case by case
        foreach (var c in r["merge"]!.AsArray())
        {
            string name = AppStore.Str(c!["name"]);
            var merged = SyncCore.Merge(c["remote"]?.DeepClone() as JsonObject, (JsonObject)c["local"]!.DeepClone());
            PyEq415(c["merged"], merged, "merge " + name);
        }
        foreach (var c in r["validate"]!.AsArray())
        {
            string? code = null;
            try { SyncCore.Validate(c!["payload"]?.DeepClone()); }
            catch (SyncError e) { code = e.Code; }
            Eq(c!["code"] is null ? null : AppStore.Str(c["code"]), code, "validate " + c["payload"]?.ToJsonString());
        }

        // sync_once on the same folders: the files afterwards and the report equal Tk's
        string work = NewDir("t127");
        foreach (var s in r["scenarios"]!.AsArray())
        {
            string name = AppStore.Str(s!["name"]);
            string tk = Path.Combine(_dir415, "scenarios", name);
            string mine = Path.Combine(work, name);
            CopyTree415(Path.Combine(tk, "before"), mine);
            string data = Path.Combine(mine, "appdata", "DuplexScanPDF");   // the frozen Tk scenario's own layout
            string folder = Path.Combine(mine, "remote");
            // the settings name Tk's (deleted) work folder: point them at this copy, keeping the file time
            string sp = Path.Combine(data, "sync_settings.json");
            var stamp = File.GetLastWriteTimeUtc(sp);
            var so = File415(sp)!.AsObject();
            so["folder"] = folder;
            File.WriteAllText(sp, so.ToJsonString(), new UTF8Encoding(false));
            File.SetLastWriteTimeUtc(sp, stamp);

            var core = new SyncCore(data) { DeviceName = device };
            var settings = new SyncSettings(sp);
            var history = new History(Path.Combine(data, "history.json"));
            var stats = new UsageStats(Path.Combine(data, "usage_stats.json"));
            string? error = null;
            SyncReport? report = null;
            try { report = core.SyncOnce(new FolderProvider(settings.Folder), settings, history, stats, now); }
            catch (SyncError e) { error = e.Code; }
            Eq(s["error"] is null ? null : AppStore.Str(s["error"]), error, name + ": error");
            if (report is not null)
            {
                var rep = s["report"]!;
                Eq(string.Join(",", rep["changed"]!.AsArray().Select(x => AppStore.Str(x))), string.Join(",", report.Changed), name + ": changed");
                Eq((int)AppStore.Num(rep["devices"]), report.Devices, name + ": devices");
                Eq((int)AppStore.Num(rep["history_items"]), report.HistoryItems, name + ": history items");
                Eq(AppStore.Truthy(rep["remote_existed"], false), report.RemoteExisted, name + ": remote existed");
            }
            string after = Path.Combine(tk, "after");
            var tkFiles = Directory.EnumerateFiles(after, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(after, f)).OrderBy(x => x, StringComparer.Ordinal).ToList();
            var myFiles = Directory.EnumerateFiles(mine, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(mine, f)).OrderBy(x => x, StringComparer.Ordinal).ToList();
            Eq(string.Join("|", tkFiles), string.Join("|", myFiles), name + ": the files afterwards");
            foreach (string rel in tkFiles)
            {
                string et = File.ReadAllText(Path.Combine(after, rel), Encoding.UTF8);
                JsonNode? expected;
                try { expected = JsonNode.Parse(et); }
                catch (JsonException) { Eq(et, File.ReadAllText(Path.Combine(mine, rel), Encoding.UTF8), name + ": " + rel + " (not JSON, unchanged)"); continue; }
                var actual = File415(Path.Combine(mine, rel));
                if (rel.EndsWith("sync_settings.json", StringComparison.Ordinal)) expected!["folder"] = folder;
                // a statistics file made by the sync itself gets a new random device id on each side
                if (rel.EndsWith("usage_stats.json", StringComparison.Ordinal) && !File.Exists(Path.Combine(tk, "before", rel)))
                    expected!["device_id"] = actual!["device_id"]?.DeepClone();
                PyEq415(expected, actual, name + ": " + rel);
            }
            // the sync file Tk wrote reads in Leaf as the one Leaf wrote
            string tkRemote = Path.Combine(after, "remote");
            if (error is null && File.Exists(Path.Combine(tkRemote, SyncCore.SyncFile)))
                PyEq415(new FolderProvider(tkRemote).Read(), new FolderProvider(folder).Read(), name + ": Tk's sync file read by Leaf");
        }

        // Leaf's sync file is read by the Tk class. The token compatibility uses Tk's DPAPI settings in C#.
        string leafFolder = Path.Combine(work, "remote-newer-settings", "remote");
        string leafToken = Path.Combine(work, "leaf-token", GoogleSync.TokenFile);
        var tkFake = new JsonObject { ["access_token"] = "acc", ["refresh_token"] = "ref", ["expires_at"] = now, ["email"] = "dpapi@example.com" };
        string tkFakePath = Path.Combine(work, "tk-token", GoogleSync.TokenFile);
        Directory.CreateDirectory(Path.GetDirectoryName(tkFakePath)!);
        File.WriteAllBytes(tkFakePath, TkDpapi415(Encoding.UTF8.GetBytes(tkFake.ToJsonString()), protect: true));
        var tkToken = new DpapiTokenStore(tkFakePath).Load();
        True(tkToken is not null, "Tk-format fake token opens in Leaf");
        PyEq415(tkFake, tkToken, "Tk-format fake token equals Leaf-loaded token");
        var leafFake = new JsonObject { ["access_token"] = "a", ["refresh_token"] = "r", ["expires_at"] = 5.0, ["email"] = "leaf@example.com" };
        new DpapiTokenStore(leafToken).Save(leafFake);
        True(!File.ReadAllText(leafToken, Encoding.Latin1).Contains("leaf@example.com", StringComparison.Ordinal), "the token file is encrypted");
        PyEq415(leafFake, JsonNode.Parse(TkDpapi415(File.ReadAllBytes(leafToken), protect: false)), "Leaf token opens with Tk DPAPI settings");
        const string check = "import sys, json\nsys.path.insert(0, sys.argv[1])\nimport sync_core as S, google_sync as G\n"
            + "r = S.FolderProvider(sys.argv[2]).read()\nt = G.TokenStore(sys.argv[3]).load()\n"
            + "print(json.dumps({'remote': r, 'token': t}, ensure_ascii=False))\n";
        if (TkLive)
        {
            string checkRoot = NewDir("t127py");
            var tkRead = JsonNode.Parse(RunPy415(Py415(checkRoot, ["-c", check, TkRoot(), leafFolder, leafToken]), "Tk reads Leaf's files"))!;
            PyEq415(new FolderProvider(leafFolder).Read(), tkRead["remote"], "Leaf's sync file read by Tk's FolderProvider");
            Eq("leaf@example.com", AppStore.Str(tkRead["token"]?["email"]), "Leaf's DPAPI token read by Tk's TokenStore");
            string tkResult = Path.Combine(work, "tk-remote-readback.json");
            File.WriteAllText(tkResult, tkRead["remote"]!.ToJsonString(), new UTF8Encoding(false));
            SaveReadback("T127", ("leaf-sync.json", Path.Combine(leafFolder, SyncCore.SyncFile)), ("tk-remote.json", tkResult));
        }
        else
        {
            SameReadbackBytes("T127", "leaf-sync.json", Path.Combine(leafFolder, SyncCore.SyncFile));
            PyEq415(new FolderProvider(leafFolder).Read(),
                JsonNode.Parse(ReadbackText("T127", "tk-remote.json")),
                "frozen Tk FolderProvider reads Leaf's sync file");
        }

        // Leaf's own language (D196 A): read from and applied to the shell setting as well as Tk's file
        string ldata = NewDir("t127lang");
        File.WriteAllText(Path.Combine(ldata, "community_preferences.json"), "{\"ui_language\": \"zh-TW\"}");
        string? applied = null;
        var leaf = new SyncCore(ldata) { ReadLanguage = () => "en-US", ApplyLanguage = l => applied = l };
        Eq("en-US", AppStore.Str(leaf.ReadLocalSettings()["ui_language"]), "Leaf sends its own language");
        leaf.ApplyLocalSettings(new JsonObject { ["ui_language"] = "zh-TW" });
        Eq("zh-TW", applied, "a language from another computer reaches Leaf's setting");
        leaf.ApplyLocalSettings(new JsonObject { ["ui_language"] = "fr-FR" });
        Eq("zh-TW", applied, "an unknown language is not applied");
        Eq(false, SyncCore.IsLocalUrl(JsonValue.Create("https://example.com/v1")), "a remote engine address is not local");
        Eq(true, SyncCore.IsLocalUrl(JsonValue.Create("http://[::1]:8080/v1")), "::1 is local");

        // a sync thread and the UI change the same files at once: nobody's change is lost (Copilot review, S4.15)
        string race = NewDir("t127race");
        var h = new History(Path.Combine(race, "history.json"));
        var u = new UsageStats(Path.Combine(race, "usage_stats.json"));
        var incoming = new JsonArray(Enumerable.Range(0, 40).Select(i => (JsonNode?)new JsonObject
        {
            ["id"] = "remote" + i, ["path"] = @"C:\other\r" + i + ".pdf", ["kind"] = "export", ["recorded_at"] = 1000.0 + i,
        }).ToArray());
        var jobs = new List<Task>();
        for (int i = 0; i < 40; i++)
        {
            int n = i;
            jobs.Add(Task.Run(() => h.Add("export", Path.Combine(race, "local" + n + ".pdf"), now: 2_000_000_000.0 + n)));
            jobs.Add(Task.Run(() => h.Merge(new JsonArray((JsonNode?)incoming[n]!.DeepClone()))));
            jobs.Add(Task.Run(() => u.RecordExport(1)));
            jobs.Add(Task.Run(() => u.SetOtherDevices(new JsonObject { ["dev" + n] = new JsonObject() })));
        }
        Task.WaitAll(jobs);
        var raced = new History(Path.Combine(race, "history.json"));
        Eq(80, raced.RawItems().Count, "every added and merged history item is kept");
        Eq(40.0, AppStore.Num(new UsageStats(Path.Combine(race, "usage_stats.json")).RawCounters()["exports"]), "every export is counted");
    }

    // ------------------------------------------------------------------ T128
    /// <summary>Answers from a script; records every request; any request beyond the script fails the test (and
    /// nothing ever reaches the network).</summary>
    private sealed class FakeHttp415(IEnumerable<(int Status, string Body)> answers) : HttpMessageHandler
    {
        private readonly Queue<(int Status, string Body)> _answers = new(answers);
        public List<JsonObject> Calls { get; } = [];
        public int Left => _answers.Count;

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var headers = new JsonObject();
            foreach (var h in request.Headers) headers[h.Key.ToLowerInvariant()] = string.Join(",", h.Value);
            string body = "";
            if (request.Content is not null)
            {
                foreach (var h in request.Content.Headers) headers[h.Key.ToLowerInvariant()] = string.Join(",", h.Value);
                using var s = request.Content.ReadAsStream(cancellationToken);
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                body = Encoding.UTF8.GetString(ms.ToArray());
            }
            Calls.Add(new JsonObject { ["method"] = request.Method.Method, ["url"] = request.RequestUri!.OriginalString, ["headers"] = headers, ["body"] = body });
            if (_answers.Count == 0) throw new InvalidOperationException("unexpected request: " + request.RequestUri);
            var (status, answer) = _answers.Dequeue();
            return new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent(Encoding.UTF8.GetBytes(answer)) };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(Send(request, cancellationToken));
    }

    /// <summary>A request body compared by meaning: JSON parsed, a form or multipart split into its parts.</summary>
    private static void Body415(string expected, string actual, string contentType, string what)
    {
        if (contentType.StartsWith("multipart/related", StringComparison.Ordinal))
        {
            string b = contentType[(contentType.IndexOf("boundary=", StringComparison.Ordinal) + 9)..];
            string[] ep = expected.Split("--" + b), ap = actual.Split("--" + b);
            Eq(ep.Length, ap.Length, what + ": multipart parts");
            for (int i = 0; i < ep.Length; i++)
            {
                int ei = ep[i].IndexOf("\r\n\r\n", StringComparison.Ordinal), ai = ap[i].IndexOf("\r\n\r\n", StringComparison.Ordinal);
                Eq(ei < 0, ai < 0, what + ": part " + i);
                if (ei < 0) { Eq(ep[i], ap[i], what + ": part " + i); continue; }
                Eq(ep[i][..ei], ap[i][..ai], what + ": part " + i + " headers");
                PyEq415(JsonNode.Parse(ep[i][(ei + 4)..].TrimEnd('\r', '\n')), JsonNode.Parse(ap[i][(ai + 4)..].TrimEnd('\r', '\n')), what + ": part " + i + " JSON");
            }
        }
        else if (contentType == "application/json") PyEq415(JsonNode.Parse(expected), JsonNode.Parse(actual), what + ": JSON body");
        else Eq(expected, actual, what + ": body");
    }

    private static void T128GoogleProvider()
    {
        var r = Ref415();
        double now = SyncCore.Float(r["now"]);
        var client = new GoogleClient("cid.apps.googleusercontent.com", "csecret");
        foreach (var c in r["google"]!.AsArray())
        {
            string name = AppStore.Str(c!["name"]);
            var fake = new FakeHttp415(c["answers"]!.AsArray().Select(a => ((int)AppStore.Num(a![0]), AppStore.Str(a[1]))));
            using var http = new HttpClient(fake);
            var store = new MemoryTokenStore(c["token"]?.DeepClone() as JsonObject);
            var p = new GoogleDriveProvider(client, store, http, () => now, () => new string('b', 16));
            JsonNode? result = null;
            string? error = null;
            try
            {
                result = name switch
                {
                    "read-none" or "read-one" or "read-bad" or "refresh-then-read" or "no-token" or "http-error" => p.Read(),
                    "write-new" or "write-existing" => Do(() => p.Write(WritePayload(c))),
                    "delete-remote" => Do(p.DeleteRemote),
                    "disconnect-delete" => new JsonArray(p.Disconnect(true).Select(x => (JsonNode?)x).ToArray()),
                    _ => new JsonArray(p.Disconnect(false).Select(x => (JsonNode?)x).ToArray()),
                };
            }
            catch (SyncError e) { error = e.Code; }
            Eq(c["error"] is null ? null : AppStore.Str(c["error"]), error, name + ": error");
            if (name.StartsWith("read", StringComparison.Ordinal) || name.StartsWith("disconnect", StringComparison.Ordinal) || name == "refresh-then-read")
                if (error is null) PyEq415(c["result"], result, name + ": result");
            var calls = c["calls"]!.AsArray();
            Eq(calls.Count, fake.Calls.Count, name + ": requests");
            for (int i = 0; i < calls.Count; i++)
            {
                var e = calls[i]!;
                var a = fake.Calls[i];
                Eq(AppStore.Str(e["method"]), AppStore.Str(a["method"]), name + " #" + i + ": method");
                Eq(AppStore.Str(e["url"]), AppStore.Str(a["url"]), name + " #" + i + ": URL");
                foreach (string h in new[] { "authorization", "content-type" })
                    Eq(e["headers"]?[h] is null ? null : AppStore.Str(e["headers"]![h]), a["headers"]?[h] is null ? null : AppStore.Str(a["headers"]![h]), name + " #" + i + ": " + h);
                Body415(AppStore.Str(e["body"]), AppStore.Str(a["body"]), e["headers"]?["content-type"] is null ? "" : AppStore.Str(e["headers"]!["content-type"]), name + " #" + i);
            }
            PyEq415(c["saved"], new JsonArray(store.Saved.Select(x => (JsonNode?)x).ToArray()), name + ": tokens saved");
            Eq(AppStore.Truthy(c["deleted"], false), store.Deleted, name + ": token deleted");
            Eq(0, fake.Left, name + ": every answer used");
        }

        // the sign-in address, the scopes, the hosts, PKCE, the e-mail claim
        Eq(AppStore.Str(r["auth_url"]), GoogleSync.BuildAuthUrl(client.ClientId, "http://127.0.0.1:5555/", "CHALLENGE", "STATE"), "auth_url");
        Eq(string.Join(" ", r["scopes"]!.AsArray().Select(x => AppStore.Str(x))), string.Join(" ", GoogleSync.Scopes), "scopes (openid email drive.appdata only)");
        Eq(string.Join(" ", r["hosts"]!.AsArray().Select(x => AppStore.Str(x))), string.Join(" ", GoogleSync.AllowedHosts.Order(StringComparer.Ordinal)), "the three hosts");
        var (verifier, challenge) = GoogleSync.PkcePair();
        Eq((int)AppStore.Num(r["pkce"]!["verifier_len"]), verifier.Length, "PKCE verifier length");
        Eq((int)AppStore.Num(r["pkce"]!["challenge_len"]), challenge.Length, "PKCE challenge length");
        Eq(Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_'), challenge, "PKCE S256");
        foreach (var h in r["check_host"]!.AsArray())
        {
            string url = AppStore.Str(h![0]);
            bool ok;
            try { GoogleSync.CheckHost(url); ok = true; }
            catch (SyncError) { ok = false; }
            Eq(AppStore.Truthy(h[1], false), ok, "host check " + url);
        }
        foreach (var e in r["email"]!.AsArray())
            Eq(AppStore.Str(e![1]), GoogleSync.EmailFromIdToken(AppStore.Str(e[0])), "e-mail of " + AppStore.Str(e[0]));
        using (var none = new HttpClient(new FakeHttp415([])))
            Eq("GOOGLE_HTTP", Throws<SyncError>(() => GoogleSync.Request(none, "https://evil.example/"), "another host").Code, "a request to another host is refused before it is sent");

        // the browser sign-in: the loopback address receives the code; the token exchange equals Tk's
        var si = r["sign_in"]!;
        string idToken = Jwt415(new JsonObject { ["email"] = "me@example.com" });
        var exchange = new FakeHttp415([(200, new JsonObject { ["access_token"] = "A", ["refresh_token"] = "R", ["expires_in"] = 3600, ["id_token"] = idToken }.ToJsonString())]);
        Dictionary<string, string> seen = [];
        JsonObject token;
        using (var http = new HttpClient(exchange))
            token = GoogleSync.SignIn(client, http, url => Browser415(url, seen, null), 20, clock: () => now);
        PyEq415(si["token"], token, "sign-in token");
        foreach (var (k, v) in si["auth_query"]!.AsObject())
            Eq(AppStore.Str(v), seen.GetValueOrDefault(k), "sign-in address: " + k);
        True(seen["redirect_uri"].StartsWith("http://127.0.0.1:", StringComparison.Ordinal), "the answer comes to 127.0.0.1");
        Eq(AppStore.Str(si["exchange_url"]), AppStore.Str(exchange.Calls[0]["url"]), "token exchange URL");
        var form = GoogleSync.ParseQuery(AppStore.Str(exchange.Calls[0]["body"]));
        Eq(string.Join(",", si["exchange_form_keys"]!.AsArray().Select(x => AppStore.Str(x))), string.Join(",", form.Keys.Order(StringComparer.Ordinal)), "token exchange fields");
        foreach (var (k, v) in si["exchange_form"]!.AsObject()) Eq(AppStore.Str(v), form[k], "token exchange: " + k);
        Eq(seen["code_challenge"], Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"]))).TrimEnd('=').Replace('+', '-').Replace('/', '_'), "the verifier sent matches the challenge");
        Eq(seen["redirect_uri"], form["redirect_uri"], "the same redirect address");

        // a wrong state, cancelling and an answer without a refresh token are refused (no token exchange for the first two)
        using (var http = new HttpClient(new FakeHttp415([])))
            Eq("GOOGLE_AUTH_FAILED", Throws<SyncError>(() => GoogleSync.SignIn(client, http, url => Browser415(url, [], "WRONG"), 20), "state").Code, "a wrong state is refused");
        using (var cts = new CancellationTokenSource())
        using (var http = new HttpClient(new FakeHttp415([])))
        {
            var sw = Stopwatch.StartNew();
            Eq("GOOGLE_AUTH_FAILED", Throws<SyncError>(() => GoogleSync.SignIn(client, http, _ => { cts.CancelAfter(300); return true; }, 20, cts.Token), "cancel").Code, "cancelled");
            True(sw.Elapsed.TotalSeconds < 5, "cancelling stops the wait at once");
        }
        using (var http = new HttpClient(new FakeHttp415([(200, "{\"access_token\": \"A\", \"expires_in\": 3600}")])))
            Eq("GOOGLE_AUTH_FAILED", Throws<SyncError>(() => GoogleSync.SignIn(client, http, url => Browser415(url, [], null), 20), "no refresh").Code, "no refresh token is refused");

        // the client file: Desktop app type only; DSP_GOOGLE_CLIENT, the settings folder, the program folder
        string cdir = NewDir("t128client");
        string good = Path.Combine(cdir, "good.json"), web = Path.Combine(cdir, "web.json");
        File.WriteAllText(good, "{\"installed\": {\"client_id\": \"x.apps.googleusercontent.com\", \"client_secret\": \"s\"}}");
        File.WriteAllText(web, "{\"web\": {\"client_id\": \"y\"}}");
        Eq("GOOGLE_CLIENT_MISSING", Throws<SyncError>(() => GoogleSync.LoadClient(web), "web client").Code, "a web client is refused");
        string data = Path.Combine(cdir, "data"), prog = Path.Combine(cdir, "prog");
        Directory.CreateDirectory(prog);
        Eq(false, GoogleSync.HasClient(data, prog), "no client anywhere");
        GoogleSync.InstallClient(good, data);
        Eq("x.apps.googleusercontent.com", GoogleSync.FindClient(data, prog).Client.ClientId, "the chosen client is copied into the settings folder");
        Eq(Path.Combine(data, GoogleSync.ClientFile), GoogleSync.FindClient(data, prog).Path, "found in the settings folder");
    }

    private static JsonNode? Do(Action a) { a(); return null; }

    private static JsonObject WritePayload(JsonNode c) =>
        new() { ["schema"] = SyncCore.Schema, ["updated"] = 4, ["devices"] = new JsonObject(), ["settings"] = new JsonObject { ["updated"] = 0, ["values"] = new JsonObject() }, ["history"] = new JsonObject { ["items"] = new JsonArray() } };

    private static string Jwt415(JsonObject claims)
    {
        static string Enc(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return Enc("{\"alg\": \"none\"}") + "." + Enc(claims.ToJsonString()) + ".sig";
    }

    /// <summary>The fake browser: reads the sign-in address and, a moment later, calls the loopback address with a
    /// code and the state (or <paramref name="state"/>), as Google would redirect the real one.</summary>
    private static bool Browser415(string url, Dictionary<string, string> seen, string? state)
    {
        var q = GoogleSync.ParseQuery(new Uri(url).Query.TrimStart('?'));
        foreach (var (k, v) in q) seen[k] = v;
        string target = q["redirect_uri"] + "?code=CODE&state=" + Uri.EscapeDataString(state ?? q["state"]);
        new Thread(() =>
        {
            Thread.Sleep(200);
            try
            {
                using var c = new System.Net.Sockets.TcpClient("127.0.0.1", new Uri(target).Port);
                using var s = c.GetStream();
                s.Write(Encoding.ASCII.GetBytes("GET /favicon.ico HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"));
                s.ReadByte();
            }
            catch (IOException) { }
            catch (System.Net.Sockets.SocketException) { }
            try
            {
                using var c = new System.Net.Sockets.TcpClient("127.0.0.1", new Uri(target).Port);
                using var s = c.GetStream();
                s.Write(Encoding.ASCII.GetBytes("GET " + new Uri(target).PathAndQuery + " HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"));
                using var rd = new StreamReader(s);
                rd.ReadToEnd();
            }
            catch (IOException) { }
            catch (System.Net.Sockets.SocketException) { }
        }) { IsBackground = true }.Start();
        return true;
    }
}
