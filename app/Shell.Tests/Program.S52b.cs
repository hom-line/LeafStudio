using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Dsp.Handwriting;
using DuplexScanPDF.Shell.UI.Components;
using P = (double X, double Y);

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    // The Tk test's three checks, applied to Leaf's existing settings helper and notice constant.
    private static void T223PrepareTestSettings()
    {
        string script = Path.Combine(_repo, "tools", "prepare_test_settings.py");
        string source = File.ReadAllText(Path.Combine(_repo, "app", "Dsp.Core", "AppStore.cs"));
        Match match = Regex.Match(source, "public const string NoticeVersion = \"([^\"]+)\";");
        True(match.Success, "Leaf notice version exists");
        string version = match.Groups[1].Value;
        string root = NewDir("t223-settings");
        string disposable = Path.Combine(root, "disposable");
        string real = Path.Combine(root, "real");
        int RunHelper(string target)
        {
            var start = new ProcessStartInfo(Python())
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            start.ArgumentList.Add("-B");
            start.ArgumentList.Add(script);
            start.ArgumentList.Add(target);
            start.Environment["DS_REAL_APPDATA"] = real;
            start.Environment["APPDATA"] = disposable;
            start.Environment["LOCALAPPDATA"] = Path.Combine(root, "local");
            start.Environment["TEMP"] = Path.Combine(root, "temp");
            start.Environment["TMP"] = Path.Combine(root, "temp");
            start.Environment["PYTHONDONTWRITEBYTECODE"] = "1";
            using var process = Process.Start(start)!;
            string output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
            True(process.WaitForExit(30000), "settings helper finished: " + output);
            return process.ExitCode;
        }
        Eq(0, RunHelper(disposable), "temporary settings accepted");
        var data = JsonNode.Parse(File.ReadAllText(Path.Combine(disposable, DataFolders.Name, "community_preferences.json")))!;
        Eq(version, (string?)data["accepted_notice_version"], "acceptance matches AppStore.NoticeVersion");
        Eq(2, RunHelper(real), "real settings path refused");
        True(!Directory.Exists(Path.Combine(real, DataFolders.Name)), "refusal creates no settings folder");
    }

    private static void T224TranslationCatalogue()
    {
        var token = new Regex(@"%%|%\([^)]+\)[-#0 +]*\d*(?:\.\d+)?[sdifgeExXr]|%[-#0 +]*\d*(?:\.\d+)?[sdifgeExXr]|\{\{|\}\}|\{[^{}]*\}");
        var chinese = new Regex(@"[\u3400-\u9fff]");
        string[] examples = ["繁體中文", "日本語", "牛河玩", "我是誰", "我是", "局部放電", "版面測試文字"];
        foreach (var (key, zh) in ShellText.ZhTable)
        {
            if (!ShellText.EnTable.TryGetValue(key, out string? en))
                throw new InvalidOperationException("Chinese interface key without English: " + key);
            string[] Tokens(string value) => token.Matches(value).Select(m => m.Value)
                .Where(t => t is not ("%%" or "{{" or "}}")) .ToArray();
            if (!Regex.IsMatch(en, @"\{\d+\}"))
                Eq(Tokens(zh).Length, Tokens(en).Length, "placeholder count " + key);
            foreach (string example in examples) en = en.Replace(example, "", StringComparison.Ordinal);
            True(!chinese.IsMatch(en), "Chinese left in English " + key);
        }
    }

    private static GlyphRecognizer S52bRecognizer() => new(null, "gs01", null, null);

    private static IReadOnlyList<IReadOnlyList<P>> S52bPaths(P[][] paths) =>
        paths.Select(s => (IReadOnlyList<P>)s).ToArray();

    private static List<GlyphCandidate> S52bRecognize(GlyphRecognizer rec, P[][] paths, string mode, int limit = 5) =>
        rec.Recognize(S52bPaths(paths), mode, limit, useMemory: false, canvas: null, placement: null);

    private static void T225LowercasePrototypes()
    {
        var rec = S52bRecognizer();
        var glyphs = GlyphTemplates.Get.GlyphOf;
        foreach (char c in "abcdefghijklmnopqrstuvwxyz")
        {
            var result = S52bRecognize(rec, glyphs[c.ToString()], "lowercase");
            Eq(c.ToString(), result[0].Text, "lowercase prototype " + c);
            True(result.All(x => x.Text.Length == 1 && x.Text[0] is >= 'a' and <= 'z'), "lowercase only " + c);
        }
    }

    private static void T226LowercaseVariants()
    {
        var rec = S52bRecognizer();
        foreach (var (letter, variants) in GlyphTemplates.Get.LowercaseVariants)
            for (int i = 0; i < variants.Length; i++)
                Eq(letter, S52bRecognize(rec, variants[i], "lowercase")[0].Text, $"lowercase variant {letter}/{i}");
    }

    private static void T227UppercaseAndLetters()
    {
        var rec = S52bRecognizer();
        var glyphs = GlyphTemplates.Get.GlyphOf;
        foreach (char c in "ABCDHE")
            Eq(c.ToString(), S52bRecognize(rec, glyphs[c.ToString()], "uppercase")[0].Text, "uppercase " + c);
        var letters = S52bRecognize(rec, glyphs["a"], "letters", 8);
        Eq("a", letters[0].Text, "mixed letters a");
        True(letters.All(x => x.Text.Length == 1 && char.IsAsciiLetter(x.Text[0])), "letters only");
    }

    private static void T228DigitScope()
    {
        var rec = S52bRecognizer();
        var glyphs = GlyphTemplates.Get.GlyphOf;
        var two = S52bRecognize(rec, glyphs["2"], "digits", 10);
        Eq("2", two[0].Text, "digit 2");
        True(two.All(x => x.Text.Length == 1 && char.IsAsciiDigit(x.Text[0])), "digits only");
        foreach (char c in "0123456789")
            Eq(c.ToString(), S52bRecognize(rec, glyphs[c.ToString()], "digits")[0].Text, "digit " + c);
    }

    private static void T229ConfidenceRange()
    {
        var result = S52bRecognize(S52bRecognizer(), GlyphTemplates.Get.GlyphOf["c"], "letters");
        True(result.Count > 0, "recognition candidates");
        True(result.All(x => x.Score is >= 0 and <= 1), "scores in 0..1");
        True(!result[0].Source.Contains("機率", StringComparison.Ordinal), "no probability claim");
    }

    private static void T230IntentFilter()
    {
        var rec = S52bRecognizer();
        P[][] paths = GlyphTemplates.Get.GlyphOf["2"];
        var digits = S52bRecognize(rec, paths, "digits", 10);
        Eq("2", digits[0].Text, "2 remains first with digit intent");
        True(digits.All(x => x.Text.Length == 1 && char.IsAsciiDigit(x.Text[0])), "digit candidates only");
        var letters = S52bRecognize(rec, paths, "letters", 20);
        True(letters.All(x => x.Text.Length == 1 && char.IsAsciiLetter(x.Text[0])), "letter candidates only");
    }

    private static void T231DigitVariants()
    {
        var rec = S52bRecognizer();
        foreach (var (digit, variants) in GlyphTemplates.Get.DigitVariants)
            for (int i = 0; i < variants.Length; i++)
                Eq(digit, S52bRecognize(rec, variants[i], "digits")[0].Text, $"digit variant {digit}/{i}");
    }

    private static P[][] S52bDensify(P[][] strokes, int steps = 25) =>
        strokes.Select(path => path.Zip(path.Skip(1), (a, b) =>
            Enumerable.Range(1, steps).Select(i =>
                (a.X + (b.X - a.X) * i / steps, a.Y + (b.Y - a.Y) * i / steps)))
            .SelectMany(x => x).Prepend(path[0]).ToArray()).ToArray();

    private static P[][] S52bReverse(P[][] strokes) =>
        strokes.Reverse().Select(path => path.Reverse().ToArray()).ToArray();

    private static void T232DescriptorInvariance()
    {
        P[][] paths = GlyphTemplates.Get.GlyphOf["H"];
        P[][] refined = S52bDensify(paths);
        var a = Discrimination795.Describe(S52bPaths(paths));
        var b = Discrimination795.Describe(S52bPaths(refined));
        var c = Discrimination795.Describe(S52bPaths(S52bReverse(refined)));
        True(Discrimination795.Similarity(a, b) > .985, "sampling similarity > .985");
        True(Discrimination795.Similarity(a, c) > .985, "reverse/order similarity > .985");
    }

    private static void T233OpensAndClosures()
    {
        var glyphs = GlyphTemplates.Get.GlyphOf;
        double similarity = Discrimination795.Similarity(
            Discrimination795.Describe(S52bPaths(glyphs["C"])),
            Discrimination795.Describe(S52bPaths(glyphs["O"])));
        True(similarity < .95, "C and O descriptor similarity < .95");
    }

    private static void T234CurveInvariance()
    {
        P[][] paths = GlyphTemplates.Get.GlyphOf["2"];
        var a = Curve796.CurveSignature(S52bPaths(paths));
        var b = Curve796.CurveSignature(S52bPaths(S52bDensify(paths, 20)));
        var c = Curve796.CurveSignature(S52bPaths(S52bReverse(paths)));
        True(Curve796.Similarity(a, b) > .98, "sampling curve similarity > .98");
        True(Curve796.Similarity(a, c) > .98, "reverse curve similarity > .98");
    }

    private static void T235AuthorBankData()
    {
        string path = Path.Combine(_repo, "glyphsense_data", "author_templates_gs01.json");
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        JsonElement bank = document.RootElement;
        Eq(ComponentCenter.GlyphBankSchema, bank.GetProperty("schema").GetString(), "author bank schema");
        Eq("author-owned", bank.GetProperty("license").GetString(), "author-owned license");
        JsonElement items = bank.GetProperty("items");
        Eq(bank.GetProperty("count").GetInt32(), items.GetArrayLength(), "bank count");
        var styles = new Dictionary<(string Category, string Char), HashSet<string>>();
        foreach (JsonElement item in items.EnumerateArray())
        {
            var key = (item.GetProperty("category").GetString()!, item.GetProperty("char").GetString()!);
            if (!styles.TryGetValue(key, out var variants)) styles[key] = variants = new HashSet<string>(StringComparer.Ordinal);
            variants.Add(item.GetProperty("variant").GetString()!);
            foreach (JsonElement stroke in item.GetProperty("strokes").EnumerateArray())
                foreach (JsonElement point in stroke.EnumerateArray())
                {
                    double x = point[0].GetDouble(), y = point[1].GetDouble();
                    True(x is >= 0 and <= 1 && y is >= 0 and <= 1, "author bank coordinates in unit square");
                }
        }
        Eq(586, styles.Count, "author bank character/category count");
        True(styles.Values.All(v => v.SetEquals(["standard", "natural", "fast"])), "three author styles");
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(items.GetRawText()))).ToLowerInvariant();
        Eq(bank.GetProperty("items_sha256").GetString(), hash, "author bank item SHA-256");
    }

    private static void T236RejectForeignBank()
    {
        string path = Path.Combine(NewDir("t236-bank"), "bank.json");
        var loader = typeof(AuthorBank).GetMethod("BaseItems", BindingFlags.Static | BindingFlags.NonPublic)!;
        foreach (string body in new[]
        {
            "{\"schema\":\"x\",\"license\":\"author-owned\"}",
            "{\"schema\":\"duplexscanpdf.glyphsense.author-bank.gs01\",\"license\":\"unknown\"}",
        })
        {
            File.WriteAllText(path, body);
            try { loader.Invoke(null, [path]); throw new InvalidOperationException("foreign bank accepted"); }
            catch (TargetInvocationException error) when (error.InnerException is InvalidDataException) { }
        }
    }

    private static (string Exe, string Data) S52bNotesFixture(string tag)
    {
        string root = NewDir(tag), app = Path.Combine(root, "app"), data = Path.Combine(root, "data");
        Directory.CreateDirectory(app);
        Directory.CreateDirectory(data);
        string exe = Path.Combine(app, "test_notes.exe");
        File.WriteAllBytes(exe, "MZ test_notes.exe"u8.ToArray());
        File.WriteAllBytes(Path.Combine(app, "test_notes.dll"), "MZ test_notes.dll"u8.ToArray());
        File.WriteAllText(Path.Combine(app, "test_notes.runtimeconfig.json"),
            "{\"runtimeOptions\":{\"frameworks\":[{\"name\":\"Microsoft.WindowsDesktop.App\",\"version\":\"10.0.0\"}]}}");
        new NotesBridge(data).SaveConfig(exe: exe);
        return (exe, data);
    }

    private static JsonObject S52bCapabilities() => new()
    {
        ["schema"] = "dsp.capabilities/1", ["app"] = "test_notes", ["version"] = "V0.5 R5-K",
        ["accepts"] = new JsonObject { ["dsp.handoff/1"] = new JsonArray("import_pdf") },
        ["emits"] = new JsonObject { ["dsp.handoff/1"] = new JsonArray("present_pdf") },
        ["limits"] = new JsonObject { ["max_pdf_bytes"] = 16777216, ["max_pages"] = 100, ["max_page_wpf_units"] = 4096 },
    };

    private static void T237InvalidCapabilities()
    {
        var (exe, data) = S52bNotesFixture("t237-notes");
        string cap = Path.Combine(Path.GetDirectoryName(exe)!, "bridge.capabilities.json");
        var valid = S52bCapabilities();
        var cases = new List<string> { "{not json" };
        foreach (Action<JsonObject> change in new Action<JsonObject>[]
        {
            o => o["schema"] = "dsp.capabilities/2",
            o => o["app"] = "other",
            o => o["limits"] = new JsonObject { ["max_pages"] = 0 },
            o => o["limits"] = new JsonObject { ["max_pages"] = true },
            o => o["accepts"] = new JsonArray(),
        })
        {
            var changed = (JsonObject)valid.DeepClone();
            change(changed);
            cases.Add(changed.ToJsonString());
        }
        foreach (string text in cases)
        {
            File.WriteAllText(cap, text);
            var st = new ComponentCenter(Env413b(data, new Runs413b())).Cheap("test_notes");
            Eq("INCOMPATIBLE", st.Level, "invalid capabilities level");
            Eq("partial", st.Light, "invalid capabilities light");
        }
    }

    private static void T238DeclaredCapabilities()
    {
        var (exe, data) = S52bNotesFixture("t238-notes");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(exe)!, "bridge.capabilities.json"), S52bCapabilities().ToJsonString());
        var st = new ComponentCenter(Env413b(data, new Runs413b())).Cheap("test_notes");
        Eq("CAPABILITIES_DECLARED", st.Level, "declared level");
        Eq("ok", st.Light, "declared light");
        Eq("V0.5 R5-K", st.Version, "declared version");
        True(st.Details.Contains("limits: max_page_wpf_units=4096, max_pages=100, max_pdf_bytes=16777216"), "declared limits");
    }

    private static void T239GlyphBankStates()
    {
        string data = NewDir("t239-glyph");
        string missing = Path.Combine(data, "none.json");
        var noBank = new ComponentCenter(Env413b(data, new Runs413b(), glyph: missing)).Cheap("glyphsense");
        Eq("BANK_MISSING", noBank.Level, "missing bank level");
        Eq("off", noBank.Light, "missing bank light");
        string bad = Path.Combine(data, "bad.json");
        File.WriteAllText(bad, "{\"schema\":\"other\"}");
        var invalid = new ComponentCenter(Env413b(data, new Runs413b(), glyph: bad));
        Eq("BANK_FOUND", invalid.Cheap("glyphsense").Level, "present bank found before validation");
        Eq("BANK_INVALID", invalid.Full("glyphsense").Level, "invalid bank rejected");
        string path = AuthorBank.BankPath() ?? throw new InvalidOperationException("bundled author bank missing");
        var bundled = new ComponentCenter(Env413b(data, new Runs413b(), glyph: path)).Full("glyphsense");
        Eq("BANK_READY", bundled.Level, "bundled bank level");
        Eq("ok", bundled.Light, "bundled bank light");
        Eq("GS-0.7", bundled.Version, "bundled bank version");
        True(int.Parse(bundled.Details[^1].Split(": ")[1]) > 1000, "bundled templates > 1000");
    }

    private static P[][] S52bNeaten(P[][] strokes) => (P[][])typeof(HandFont)
        .GetMethod("Neaten", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [strokes])!;

    private static void T240NeatenAxis()
    {
        P[][] wobbly =
        [
            [(0, 0), (.3, .01), (.6, -.01), (1, .02)],
            [(.5, -.5), (.51, 0), (.49, .5), (.52, 1)],
        ];
        P[][] output = S52bNeaten(wobbly);
        Eq(1, output[0].Select(p => p.Y).Distinct().Count(), "horizontal stroke straight");
        Eq(1, output[1].Select(p => p.X).Distinct().Count(), "vertical stroke straight");
    }

    private static void T241NeatenSlant()
    {
        P[][] pie = [[(1, 0), (.5, .5), (0, 1)]];
        P[] output = S52bNeaten(pie)[0];
        True(Math.Abs(output[0].X - 1) <= 1e-7 && Math.Abs(output[^1].Y - 1) <= 1e-7, "slant endpoints");
        True(output[0].X != output[^1].X && output[0].Y != output[^1].Y, "slant remains slanted");
    }

    private static void T242TwinOrder()
    {
        var ranked = new List<GlyphCandidate>
        {
            new("-", .99, "a"), new("A", .95, "b"), new("一", .90, "c"), new("−", .80, "d"),
        };
        var output = AuthorBank.OrderTwins(ranked, new Dictionary<string, double> { ["−"] = .7, ["一"] = .7 });
        Eq("一,A,−,-", string.Join(',', output.Select(c => c.Text)), "twin order keeps slots");
        Eq(output[0].Score, output[2].Score, "twin tie keeps score");
        Eq(ranked[1], output[1], "non-twin unchanged");
        True(AuthorBank.OrderTwins(ranked, []).SequenceEqual(ranked), "no built-in scores leaves order alone");
    }

    private static void T243AuthorLanguageFilter()
    {
        var bank = AuthorBank.Shared() ?? throw new InvalidOperationException("author bank missing");
        var rec = new GlyphRecognizer(null, "gs01", null, bank);
        P[][] paths = GlyphTemplates.Get.GlyphOf["好"];
        foreach (var (mode, allowed) in new[]
        {
            ("zh-TW", new[] { "zh-TW" }), ("bilingual", new[] { "zh-TW", "en" }), ("en", new[] { "en" }),
        })
        {
            var output = S52bRecognize(rec, paths, mode, 12);
            True(output.Count > 0, "nonempty candidates " + mode);
            True(output.All(c => allowed.Contains(GlyphTemplates.Get.LanguageOf.TryGetValue(c.Text, out string? language)
                ? language : bank.LanguageOf.GetValueOrDefault(c.Text))), "language filter " + mode);
        }
    }

    private static void T244LegacyRecognizer()
    {
        var bank = AuthorBank.Shared() ?? throw new InvalidOperationException("author bank missing");
        P[][] paths = GlyphTemplates.Get.GlyphOf["A"];
        foreach (string engine in new[] { "v798", "v799", "v7910" })
        {
            var withBank = S52bRecognize(new GlyphRecognizer(null, engine, null, bank), paths, "auto");
            var withoutBank = S52bRecognize(new GlyphRecognizer(null, engine, null, null), paths, "auto");
            True(withBank.SequenceEqual(withoutBank), "legacy engine ignores author bank " + engine);
        }
    }

    private static void T245InvalidCachedBank()
    {
        string path = AuthorBank.BankPath() ?? throw new InvalidOperationException("author bank missing");
        var field = typeof(AuthorBank).GetField("_shared", BindingFlags.Static | BindingFlags.NonPublic)!;
        var cache = (IDictionary<string, AuthorBank?>)field.GetValue(null)!;
        AuthorBank.ClearShared();
        try
        {
            cache[path + "\u0001invalid"] = null;
            True(!AuthorBank.AvailableNoWait(), "built invalid bank reported unavailable");
        }
        finally { AuthorBank.ClearShared(); }
    }

    private static void T246LanguagePreference()
    {
        string data = NewDir("t246-language");
        var settings = new ShellSettings { DataDirectory = data };
        Eq(ShellText.System, settings.LoadLanguageChoice(), "default follows system");
        settings.SaveLanguageChoice(ShellText.En);
        Eq(ShellText.En, settings.LoadLanguageChoice(), "saved English");
        File.WriteAllText(settings.SettingsPath, "{\"Version\":1,\"UiLanguage\":\"xx\"}");
        Eq(ShellText.System, settings.LoadLanguageChoice(), "unknown saved language follows system");
        Environment.SetEnvironmentVariable(ShellText.EnvOverride, ShellText.Zh);
        try { Eq(ShellText.Zh, ShellText.Resolve(settings.LoadLanguageChoice()), "environment wins"); }
        finally { Environment.SetEnvironmentVariable(ShellText.EnvOverride, null); }
        Eq(ShellText.Zh, ShellText.Resolve(ShellText.Zh), "explicit Chinese choice");
    }

    private static Dictionary<string, P[][]> S52bBoardSamples()
    {
        var raw = new Dictionary<string, P[][]>
        {
            ["2"] = [[(196,197),(201,185),(215,173),(232,169),(252,174),(265,186),(272,200),
                       (269,214),(260,228),(241,242),(218,256),(187,276),(222,276),(260,278),(297,280)]],
            ["+"] = [[(168,239),(312,250)],[(236,183),(240,304)]],
            ["H"] = [[(222,299),(223,223),(223,179)],[(291,179),(291,292)],[(223,226),(290,221)]],
            ["A"] = [[(196,286),(218,248),(244,163),(266,222),(305,296)],[(217,254),(276,254)]],
            ["−"] = [[(166,231),(367,232)]],
            ["="] = [[(220,219),(397,222)],[(214,261),(397,255)]],
        };
        return raw.ToDictionary(kv => kv.Key,
            kv => kv.Value.Select(path => path.Select(p => ((p.X - 18) / 760, (p.Y - 110) / 245)).ToArray()).ToArray());
    }

    private static List<GlyphCandidate> S52bBoardRecognize(GlyphRecognizer rec, P[][] paths) =>
        rec.Recognize(S52bPaths(paths), "auto", 5, useMemory: false, canvas: (760, 245), placement: null);

    private static void T247SixGlyphRegression()
    {
        var rec = S52bRecognizer();
        foreach (var (expected, paths) in S52bBoardSamples())
            Eq(expected, S52bBoardRecognize(rec, paths)[0].Text, "Windows-like board glyph " + expected);
    }

    private static void T248AuthorTwinOrder()
    {
        var samples = S52bBoardSamples();
        var bank = AuthorBank.Shared(synthetic: 0) ?? throw new InvalidOperationException("author bank missing");
        foreach (string label in new[] { "=", "−" })
        {
            string reference = S52bBoardRecognize(new GlyphRecognizer(null, "v7910", null, null), samples[label])[0].Text;
            var actual = S52bBoardRecognize(new GlyphRecognizer(null, "gs01", null, bank), samples[label]);
            Eq(reference, actual[0].Text, "author bank preserves shape twin " + label);
        }
    }

    private static void T249NoPartsOutput()
    {
        var bank = AuthorBank.Shared(synthetic: 0) ?? throw new InvalidOperationException("author bank missing");
        var rec = new GlyphRecognizer(null, "gs01", null, bank);
        var output = bank.Items.Where(i => i.Category is "upper" or "lower" or "digit" or "math" or "punct" or "hanzi")
            .Select(i => i.Char).ToHashSet(StringComparer.Ordinal);
        var parts = bank.Items.Where(i => i.Category is "part" or "stroke").Select(i => i.Char)
            .Where(ch => !output.Contains(ch)).ToHashSet(StringComparer.Ordinal);
        foreach (var item in bank.Items.Where(i => i.Category == "part").Take(10))
        {
            var candidates = rec.Recognize(S52bPaths(item.Strokes), "auto", 5, false, (400, 400), null);
            True(candidates.All(c => !parts.Contains(c.Text)), "no parts/strokes output for " + item.Char);
        }
    }

    private static void T250AuthorDigitMode()
    {
        var bank = AuthorBank.Shared(synthetic: 0) ?? throw new InvalidOperationException("author bank missing");
        var rec = new GlyphRecognizer(null, "gs01", null, bank);
        foreach (var item in bank.Items.Where(i => i.Variant == "natural" && i.Category is "upper" or "lower" or "digit").Take(6))
        {
            var candidates = rec.Recognize(S52bPaths(item.Strokes), "digits", 5, false, (400, 400), null);
            True(candidates.All(c => c.Text.Length == 1 && char.IsAsciiDigit(c.Text[0])), "author digit mode " + item.Char);
        }
    }

    private static AuthorBank S52bBankWithoutNatural()
    {
        var full = AuthorBank.Shared(synthetic: 0) ?? throw new InvalidOperationException("author bank missing");
        var items = full.Items.Where(i => i.Variant != "natural").ToList();
        var ctor = typeof(AuthorBank).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
            null, [typeof(List<BankItem>), typeof(int)], null)!;
        return (AuthorBank)ctor.Invoke([items, 0]);
    }

    private static void T251SameWriterTransfer()
    {
        var full = AuthorBank.Shared(synthetic: 0) ?? throw new InvalidOperationException("author bank missing");
        var gs = new GlyphRecognizer(null, "gs01", null, S52bBankWithoutNatural());
        var old = new GlyphRecognizer(null, "v7910", null, null);
        var twinField = typeof(AuthorBank).GetField("TwinOf", BindingFlags.Static | BindingFlags.NonPublic)!;
        var twins = (Dictionary<string, int>)twinField.GetValue(null)!;
        bool Match(string got, string want) => got == want || twins.GetValueOrDefault(got, 0) == twins.GetValueOrDefault(want, 1);
        int current = 0, previous = 0;
        foreach (var item in full.Items.Where(i => i.Variant == "natural" && i.Category is "upper" or "lower" or "digit"))
        {
            current += Match(gs.Recognize(S52bPaths(item.Strokes), "auto", 5, false, (400, 400), null)[0].Text, item.Char) ? 1 : 0;
            previous += Match(old.Recognize(S52bPaths(item.Strokes), "auto", 5, false, (400, 400), null)[0].Text, item.Char) ? 1 : 0;
        }
        True(current >= previous + 5, $"same writer improvement >=5 ({current}/{previous})");
        True(current >= 50, $"same writer correct >=50 ({current})");
    }

    private static void T252MissingBankFallback()
    {
        string path = AuthorBank.BankPath() ?? throw new InvalidOperationException("author bank missing");
        var cache = (IDictionary<string, AuthorBank?>)typeof(AuthorBank)
            .GetField("_shared", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        AuthorBank.ClearShared();
        try
        {
            cache[path + "\u00012\u0001\u0001\u0000"] = null;
            var ink = S52bPaths(GlyphTemplates.Get.GlyphOf["H"]);
            var store = new HandwritingMemoryStore(NewDir("t252-memory"));
            var result = HandwritingNative.Recognize(store, null, ink, (760, 245), new HwOptions());
            Eq("v7910", result.Engine, "missing author bank falls back to v7910");
            var direct = new GlyphRecognizer(null, "gs01", null, null).Recognize(ink, "auto", 5, false, null, null);
            Eq("H", direct[0].Text, "missing author bank still recognizes H");
            True(direct.All(c => c.Source != AuthorBank.SourceLabel), "author candidates disabled");
        }
        finally { AuthorBank.ClearShared(); }
    }

    private static void T253TemplateCacheSeparation()
    {
        var memory = new HandwritingMemoryStore(NewDir("t253-memory"));
        var personal = new GlyphRecognizer(memory, "gs01", null, null);
        var shared = new GlyphRecognizer(null, "gs01", null, null);
        var memoryField = typeof(GlyphRecognizer).GetField("_memory", BindingFlags.Instance | BindingFlags.NonPublic)!;
        True(ReferenceEquals(memory, memoryField.GetValue(personal)), "personal memory stays on its recognizer");
        True(memoryField.GetValue(shared) is null, "second recognizer has no personal memory");
        var bankField = typeof(GlyphRecognizer).GetField("_banks", BindingFlags.Static | BindingFlags.NonPublic)!;
        object lazy = bankField.GetValue(null)!;
        object banks = lazy.GetType().GetProperty("Value")!.GetValue(lazy)!;
        var baseField = banks.GetType().GetField("Base")!;
        var lowerField = banks.GetType().GetField("Lower")!;
        object geometry = baseField.GetValue(banks)!, variants = lowerField.GetValue(banks)!;
        S52bRecognize(personal, GlyphTemplates.Get.GlyphOf["a"], "lowercase");
        S52bRecognize(shared, GlyphTemplates.Get.GlyphOf["a"], "lowercase");
        object again = lazy.GetType().GetProperty("Value")!.GetValue(lazy)!;
        True(ReferenceEquals(geometry, baseField.GetValue(again)), "same geometry cache for both recognizers");
        True(ReferenceEquals(variants, lowerField.GetValue(again)), "same lower-variant cache for both recognizers");
    }

    private static void T254BankErrorFallback()
    {
        var bad = new BankItem
        {
            Char = "X", Category = "upper", Variant = "standard", Box = [0, 0, 1, 1],
            Strokes = [[(double.NaN, .5)]],
        };
        var ctor = typeof(AuthorBank).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
            null, [typeof(List<BankItem>), typeof(int)], null)!;
        var broken = (AuthorBank)ctor.Invoke([new List<BankItem> { bad }, 0]);
        var result = S52bRecognize(new GlyphRecognizer(null, "gs01", null, broken), GlyphTemplates.Get.GlyphOf["H"], "auto");
        Eq("H", result[0].Text, "bad author bank falls back to built-in recognition");
        True(result.All(c => c.Source != AuthorBank.SourceLabel), "bad author bank adds no candidates");
    }
}
