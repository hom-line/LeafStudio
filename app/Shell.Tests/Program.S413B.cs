using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Shell.UI.Components;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.13b T113-T118: document information, components, OCR settings and the test_notes hand-off (spec
/// `_handoff/S4_13B_DOCINFO_COMPONENTS_SPEC_zh_TW.md`, dispatch `_handoff/S4_13B_CODEX_DISPATCH_zh_TW.md`). Written by
/// Claude before the implementation (contract: app/Dsp.Core/DocInfo.cs, OcrSettings.cs, NotesHandoff.cs,
/// app/Dsp.Collection/DocInfoCache.cs, app/Dsp.UI/Components). The implementing branch does not change this file.
/// The Tk answers come from tools/s413b_reference.py, run with APPDATA, LOCALAPPDATA, TEMP and TMP inside its own
/// throw-away folder (it refuses otherwise); every C# store and folder below is a throw-away folder too, so nothing
/// here touches the user's real %APPDATA%\DuplexScanPDF. The real-engine samples are app/Shell.Tests/Samples/s413b
/// (synthetic, tools/make_s413b_samples.py).</summary>
internal static partial class Program
{
    private static JsonObject? _ref413b;
    private static string _dir413b = "";

    /// <summary>tools/s413b_reference.py's answers (made once per run, with the real engine on the samples).</summary>
    private static JsonObject Ref413b()
    {
        if (_ref413b is not null) return _ref413b;
        string root = TkRef("s413b", root =>
        {
        string a = Path.Combine(root, "env", "appdata"), l = Path.Combine(root, "env", "local"), t = Path.Combine(root, "env", "temp");
        foreach (string d in new[] { a, l, t }) Directory.CreateDirectory(d);
        var psi = new ProcessStartInfo(Python()) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = TkRoot() };
        foreach (string arg in Py413b([Path.Combine(TkRoot(), "tools", "s413b_reference.py"), root,
                     "--samples", Path.Combine(_repo, "app", "Shell.Tests", "Samples", "s413b")]))
            psi.ArgumentList.Add(arg);
        Isolate413b(psi);
        psi.Environment["APPDATA"] = a;
        psi.Environment["LOCALAPPDATA"] = l;
        psi.Environment["TEMP"] = t;
        psi.Environment["TMP"] = t;
        psi.Environment["DS_REAL_APPDATA"] = a;
        using var p = Process.Start(psi)!;
        string o = p.StandardOutput.ReadToEndAsync().Result + p.StandardError.ReadToEnd();
        if (!p.WaitForExit(300_000)) { p.Kill(true); throw new TimeoutException("s413b_reference.py"); }
        True(p.ExitCode == 0, "tools/s413b_reference.py made the reference: " + o.Trim());
        });
        string a = Path.Combine(root, "env", "appdata");
        _dir413b = root;
        _ref413b = JsonNode.Parse(File.ReadAllText(Path.Combine(root, "reference.json"), Encoding.UTF8))!.AsObject();
        string data = (string)_ref413b["data_dir"]!;
        True(Path.GetFullPath(data).StartsWith(Path.GetFullPath(a), StringComparison.OrdinalIgnoreCase), "the reference's Tk data folder is inside its APPDATA: " + data);
        return _ref413b;
    }

    /// <summary>The Tk modules S4.13b's reference imports need Pillow, a package the user installed (user site), which
    /// <c>-I</c> hides and which follows %APPDATA% (moved into the throw-away folder here). So: <c>-P</c> (no script or
    /// current folder on sys.path), UTF-8, and the user's real package folder named through PYTHONUSERBASE
    /// (<see cref="Isolate413b"/>); APPDATA, LOCALAPPDATA, TEMP and TMP stay inside the throw-away folder.</summary>
    private static string[] Py413b(string[] args) => ["-P", "-X", "utf8", "-W", "ignore", .. args];

    private static void Isolate413b(ProcessStartInfo psi)
    {
        foreach (string v in new[] { "PYTHONPATH", "PYTHONHOME", "PYTHONSTARTUP", "PYTHONSAFEPATH", "PYTHONNOUSERSITE" }) psi.Environment.Remove(v);
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUSERBASE"] = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Python");
    }

    /// <summary>A file of the reference's fixture folder.</summary>
    private static string Fix413b(string relative) => Path.Combine(_dir413b, "fixture", relative);

    private static string Sample413b(string name, string dir)
    {
        string src = Path.Combine(_repo, "app", "Shell.Tests", "Samples", "s413b", name);
        if (!File.Exists(src)) throw new InvalidOperationException("sample missing: " + src);
        string dst = Path.Combine(dir, name);
        File.Copy(src, dst);
        return dst;
    }

    // ------------------------------------------------------------------ JSON of the C# answers (Tk keys)
    private static JsonObject Dec413b(GateDecision d) => new()
    {
        ["operation"] = d.Operation, ["capability"] = d.Capability, ["allow"] = d.Allow, ["code"] = d.Code,
        ["reasons"] = Strings413b(d.Reasons), ["warnings"] = Strings413b(d.Warnings),
    };

    private static JsonObject Sec413b(SourceSecurity s) => new()
    {
        ["path"] = s.Path, ["kind"] = s.Kind, ["encrypted"] = s.Encrypted, ["needs_password"] = s.NeedsPassword,
        ["permissions"] = s.Permissions, ["signatures"] = s.Signatures, ["form_type"] = s.FormType, ["pages"] = s.Pages, ["error"] = s.Error,
    };

    private static SourceSecurity SecFrom413b(JsonNode n) => new((string)n["path"]!, (string)n["kind"]!, (bool)n["encrypted"]!,
        (bool)n["needs_password"]!, (int)n["permissions"]!, (int)n["signatures"]!, (int)n["form_type"]!, (int)n["pages"]!, (string)n["error"]!);

    private static JsonArray Outline413b(IEnumerable<PdfBookmark> b) =>
        new(b.Select(x => (JsonNode?)new JsonArray(x.Level, x.Title, x.Page)).ToArray());

    private static JsonObject Facts413b(DocFacts f) => new()
    {
        ["pages"] = f.Pages, ["needs_password"] = f.NeedsPassword, ["encrypted"] = f.Encrypted, ["permissions"] = f.Permissions,
        ["signatures"] = f.Signatures, ["form_type"] = f.FormType, ["annotations"] = f.Annotations, ["outline"] = Outline413b(f.Outline),
    };

    private static JsonArray Strings413b(IEnumerable<string> s) => new(s.Select(x => (JsonNode?)x).ToArray());

    private static JsonObject Dict413b<T>(IReadOnlyDictionary<string, T> d)
    {
        var o = new JsonObject();
        foreach (var (k, v) in d) o[k] = JsonValue.Create(v);
        return o;
    }

    private static (int, int)? Sig413b(JsonNode? n) => n is JsonArray a ? ((int)a[0]!, (int)a[1]!) : null;

    /// <summary>The reference's DocInfo for one fake inspect reply (as the script builds it).</summary>
    private static DocInfo DocInfoOf413b(string key, JsonNode factsCase)
    {
        var facts = DocFactsRules.FromInspect(factsCase["inspect"]!.AsObject(), DocFactsRules.Outline(factsCase["outline"]));
        string path = $@"C:\docs\{key}.pdf";
        return new DocInfo(path, new string('0', 64), DocFactsRules.Security(path, facts), facts.Annotations && !facts.NeedsPassword,
            facts.NeedsPassword ? [] : facts.Outline);
    }

    /// <summary>An engine that changes the user's file while it is being inspected (SOURCE_CHANGED).</summary>
    private sealed class ChangingEngine413b(IPdfEngine inner) : IPdfEngine
    {
        public PdfFacts Inspect(string pdfPath) => inner.Inspect(pdfPath);
        public RenderedPage Render(string pdfPath, int page, int width, int height) => inner.Render(pdfPath, page, width, height);
        public JsonObject InspectReply(string pdfPath)
        {
            var r = inner.InspectReply(pdfPath);
            File.AppendAllText(pdfPath, "\n% changed while read\n");
            return r;
        }
        public JsonObject Outline(string pdfPath) => inner.Outline(pdfPath);
    }

    // ------------------------------------------------------------------ T113
    /// <summary>T113: 文件資訊 against the Tk version's own code: pdf_security_gate.check (every operation, 13 source sets),
    /// pdf_backend.facts' rules on 13 fake inspect replies, docinfo_ui's lines / marks / signature text in Chinese and
    /// English (13 × 3 modes × 3 signature states), signature_summary; then the real engine on the 7 samples (facts,
    /// lines, marks, export decision, signature summary equal to the Tk version's on the same files), the cache (once per
    /// SHA-256 whatever the name, the limit, Invalidate), SOURCE_CHANGED, no engine, and the files never change.</summary>
    private static void T113DocInfoMatchesTk()
    {
        var r = Ref413b();
        var gate = r["gate"]!;
        Same411(gate["capability"], Dict413b(SecurityGate.Capability), "CAPABILITY");
        Same411(gate["messages"], Dict413b(SecurityGate.Messages), "MESSAGES");
        var sources = gate["sources"]!.AsObject().ToDictionary(kv => kv.Key, kv => SecFrom413b(kv.Value!));
        int n = 0;
        foreach (var c in gate["cases"]!.AsArray())
        {
            string op = (string)c!["operation"]!;
            var names = c["sources"]!.AsArray().Select(x => (string)x!).ToList();
            Same411(c["decision"], Dec413b(SecurityGate.Check(op, names.Select(x => sources[x]).ToList())), $"check({op}, [{string.Join(",", names)}])");
            n++;
        }
        True(n >= 100, "gate cases compared: " + n);

        var factsCases = new Dictionary<string, JsonNode>();
        foreach (var f in r["facts"]!.AsArray())
        {
            string key = (string)f!["key"]!;
            factsCases[key] = f;
            var outline = DocFactsRules.Outline(f["outline"]);
            var facts = DocFactsRules.FromInspect(f["inspect"]!.AsObject(), outline);
            Same411(f["facts"], Facts413b(facts), "facts " + key);
            Same411(f["security"], Sec413b(DocFactsRules.Security($@"C:\docs\{key}.pdf", facts)), "security " + key);
        }
        Eq(0, DocFactsRules.Outline(new JsonObject()).Count, "an outline reply without items: no bookmarks");
        Eq(0, DocFactsRules.Outline(null).Count, "no outline reply: no bookmarks");

        var di = r["docinfo"]!;
        Same411(di["mark_keys"], Strings413b(DocInfoText.MarkKeys), "MARKS order");
        foreach (var key in factsCases.Keys)
        {
            var info = DocInfoOf413b(key, factsCases[key]);
            Same411(di["flags"]![key], Dict413b(DocInfoText.Flags(info)), "flags " + key);
            Same411(di["marks"]![key], Strings413b(DocInfoText.Marks(info)), "marks " + key);
            Same411(di["export"]![key], Dec413b(info.Export), "export " + key);
        }
        var image = new SourceSecurity(@"C:\docs\scan.png", "image", Pages: 1);
        Eq(0, DocInfoText.Marks(new DocInfo(image.Path, new string('0', 64), image, false, [])).Count, "an image has no marks");
        Eq(0, DocInfoText.Marks(null).Count, "no information: no marks");
        Eq("", (string)di["image_marks"]!, "(reference: '' for an image)");
        foreach (var c in di["cases"]!.AsArray())
        {
            string key = (string)c!["key"]!, mode = (string)c["mode"]!;
            var sig = Sig413b(c["sig"]);
            var info = DocInfoOf413b(key, factsCases[key]);
            string where = $"{key} mode '{mode}' sig {c["sig"]?.ToJsonString() ?? "null"}";
            Same411(c["lines"]!["zh"], Strings413b(DocInfoText.Lines(info, mode, sig, english: false)), "lines zh " + where);
            Same411(c["lines"]!["en"], Strings413b(DocInfoText.Lines(info, mode, sig, english: true)), "lines en " + where);
            Eq((string)c["signature_text"]!["zh"]!, DocInfoText.SignatureText(info, sig, english: false), "signature text zh " + where);
            Eq((string)c["signature_text"]!["en"]!, DocInfoText.SignatureText(info, sig, english: true), "signature text en " + where);
        }
        foreach (var s in r["signature_summary"]!.AsArray())
        {
            var (count, valid) = DocInfoText.SignatureSummary(s!["input"]!.AsObject());
            Same411(s["answer"], new JsonArray(count, valid), "signature_summary " + s["input"]!.ToJsonString());
        }

        // the engine's outline command (read only) is allowed; nothing else was added
        True(DspEngineWorker.Commands.Contains("outline"), "the engine client may send outline");

        // the real engine on the samples
        var engine = RealEngine();
        string dir = NewDir("t113-samples");
        string trustDir = NewDir("t113-trust");
        var cache = new DocInfoCache(() => engine.Get(), () => new TrustStore(trustDir));
        var paths = new Dictionary<string, string>();
        foreach (var s in r["samples"]!.AsArray())
        {
            string name = (string)s!["name"]!;
            string pdf = Sample413b(name, dir);
            paths[name] = pdf;
            string before = Sha(pdf);
            var info = cache.Summary(pdf);
            Eq((string)s["sha256"]!, info.Sha256, name + ": SHA-256 of the file");
            Eq(pdf, info.Path, name + ": the path asked for");
            var exp = s["security"]!.DeepClone();
            exp["path"] = pdf;
            Same411(exp, Sec413b(info.Security), name + ": security record");
            Same411(s["facts"]!["outline"], Outline413b(info.Bookmarks), name + ": bookmarks");
            Same411(s["flags"], Dict413b(DocInfoText.Flags(info)), name + ": flags");
            Same411(s["marks"], Strings413b(DocInfoText.Marks(info)), name + ": marks");
            Same411(s["export"], Dec413b(info.Export), name + ": export decision");
            var sig = cache.SignatureSummary(pdf, info);
            if (s["sig"] is JsonArray want) Same411(want, sig is { } g ? new JsonArray(g.Signatures, g.Valid) : null, name + ": signature summary");
            else Eq<(int, int)?>(null, sig, name + ": no signature summary");
            foreach (string mode in new[] { "", "collection" })
            {
                var lines = s["lines_" + (mode.Length == 0 ? "none" : mode)]!;
                Same411(lines["zh"], Strings413b(DocInfoText.Lines(info, mode, sig, english: false)), name + ": lines zh " + mode);
                Same411(lines["en"], Strings413b(DocInfoText.Lines(info, mode, sig, english: true)), name + ": lines en " + mode);
            }
            Eq(before, Sha(pdf), name + ": unchanged by 文件資訊");
        }
        Eq(r["samples"]!.AsArray().Count, cache.Checks, "one check per sample");

        // once per content, whatever the name
        string renamed = Path.Combine(dir, "same content.pdf");
        File.Copy(paths["s413b-plain.pdf"], renamed);
        int checks = cache.Checks;
        var again = cache.Summary(renamed);
        Eq(checks, cache.Checks, "the same content under another name is not inspected again");
        Eq(renamed, again.Path, "…but answers with the new name");
        cache.Invalidate(again.Sha256);
        cache.Summary(renamed);
        Eq(checks + 1, cache.Checks, "Invalidate(sha) forgets it");
        cache.Invalidate();
        cache.Summary(paths["s413b-form.pdf"]);
        Eq(checks + 2, cache.Checks, "Invalidate() forgets everything");

        // the limit: the oldest is dropped first
        var small = new DocInfoCache(() => engine.Get(), () => new TrustStore(trustDir), limit: 2);
        small.Summary(paths["s413b-plain.pdf"]);
        small.Summary(paths["s413b-form.pdf"]);
        small.Summary(paths["s413b-annotated.pdf"]);
        small.Summary(paths["s413b-annotated.pdf"]);
        Eq(3, small.Checks, "three PDFs, one asked twice");
        small.Summary(paths["s413b-plain.pdf"]);
        Eq(4, small.Checks, "the oldest of three was dropped (limit 2)");

        // the same PDF from two threads at once: one check
        var twice = new DocInfoCache(() => engine.Get(), () => new TrustStore(trustDir));
        Parallel.For(0, 4, _ => twice.Summary(paths["s413b-bookmarks.pdf"]));
        Eq(1, twice.Checks, "four callers at once caused one check");

        // changed while read
        string changing = Sample413b("s413b-plain.pdf", NewDir("t113-changing"));
        var moving = new DocInfoCache(() => new ChangingEngine413b(engine.Get()!), () => new TrustStore(trustDir));
        try { moving.Summary(changing); True(false, "a file changed while read must fail"); }
        catch (DocInfoException ex) { Eq("SOURCE_CHANGED", ex.Code, "changed while read"); }

        // no engine
        try { new DocInfoCache(() => null).Summary(paths["s413b-plain.pdf"]); True(false, "no engine must fail"); }
        catch (DocInfoException ex) { Eq("ENGINE_UNAVAILABLE", ex.Code, "no engine"); }
    }

    // ------------------------------------------------------------------ T116
    /// <summary>T116: OCR settings. The 17 presets (labels, English, backend, languages) are the Tk version's; only the
    /// Tesseract ones run in Leaf; _saved_tesseract_paths and tesseract_candidates give the same list for 6 settings
    /// files × 2 environments × PATH or not × Windows or not; locate, --list-langs parsing (fake runs) and the missing
    /// packs; the location is saved into settings_v0_6.json keeping the other keys and the Tk version reads it back; a
    /// broken file is never overwritten; the preset is saved in Leaf's settings and reaches ①'s export options.</summary>
    private static void T116OcrSettings()
    {
        var r = Ref413b();
        var ocr = r["ocr"]!;
        Eq((string)ocr["default"]!, OcrSettings.DefaultPreset, "DEFAULT_PRESET");
        var presets = ocr["presets"]!.AsArray();
        Eq(presets.Count, OcrSettings.Presets.Count, "17 presets");
        for (int i = 0; i < presets.Count; i++)
        {
            var p = OcrSettings.Presets[i];
            Eq((string)presets[i]!["label"]!, p.Label, $"preset {i} label");
            Eq((string)presets[i]!["en"]!, p.LabelEn, $"preset {i} English (the Tk tr)");
            Eq((string)presets[i]!["backend"]!, p.Backend, $"preset {i} backend");
            Eq((string?)presets[i]!["languages"], p.Languages, $"preset {i} languages");
            Eq(p.Backend == "tesseract", OcrSettings.RunsInLeaf(p), $"preset {i}: only Tesseract presets run in Leaf");
            Eq(p, OcrSettings.Find(p.Label), $"Find({p.Label})");
        }
        Eq<OcrPreset?>(null, OcrSettings.Find("nothing"), "Find(unknown)");
        True(OcrSettings.Find(OcrSettings.LeafDefaultPreset) is { Backend: "tesseract", Languages: "chi_tra+eng" }, "Leaf's default is 繁體中文＋英文");

        // saved paths and candidates
        string data = NewDir("t116-data");
        var envs = ocr["env"]!.AsObject();
        foreach (var c in ocr["saved"]!.AsArray())
        {
            string name = (string)c!["name"]!;
            foreach (var (file, key) in new[] { ("settings_v0_6.json", "settings"), ("handwriting_ocr.json", "handwriting") })
            {
                string p = Path.Combine(data, file);
                if (File.Exists(p)) File.Delete(p);
                if (c[key] is JsonValue v && v.TryGetValue(out string? raw)) File.WriteAllText(p, raw, new UTF8Encoding(false));
                else if (c[key] is JsonObject o) File.WriteAllText(p, o.ToJsonString(), new UTF8Encoding(false));
            }
            Same411(c["saved"], Strings413b(OcrSettings.SavedTesseractPaths(data)), "saved paths " + name);
            foreach (var k in c["candidates"]!.AsArray())
            {
                var env = envs[(string)k!["env"]!]!.AsObject();
                string? which = (string?)k["which"];
                bool windows = (bool)k["windows"]!;
                var got = OcrSettings.TesseractCandidates(data, v => env[v] is { } x ? (string)x! : null, _ => which, windows);
                Same411(k["answer"], Strings413b(got), $"candidates {name} env {k["env"]} which {which ?? "-"} windows {windows}");
            }
        }

        // locate: an existing explicit path first, else the first candidate that is a file
        string exe = Path.Combine(NewDir("t116-tess"), "tesseract.exe");
        File.WriteAllBytes(exe, "MZ"u8.ToArray());
        ReadbackPlaceholder("T116_TESS", exe);   // S5.2a: the per-run path in the frozen readback files
        foreach (string f in new[] { "settings_v0_6.json", "handwriting_ocr.json" }) File.Delete(Path.Combine(data, f));
        Eq(exe, OcrSettings.LocateTesseract(exe, data, _ => null, _ => null), "explicit path");
        Eq(exe, OcrSettings.LocateTesseract(exe + ".gone", data, v => v == "TESSERACT_CMD" ? exe : null, _ => null), "a missing explicit path falls back");
        Eq<string?>(null, OcrSettings.LocateTesseract("", data, _ => null, _ => @"C:\nowhere\tesseract.exe", windows: false), "nothing found");

        // --list-langs
        foreach (var c in ocr["list_langs"]!.AsArray())
        {
            int code = (int)c!["exit"]!;
            string output = (string)c["stdout"]! + "\n" + (string)c["stderr"]!;
            var calls = new List<string>();
            try
            {
                var langs = OcrSettings.ListLanguages("tesseract.exe", TimeSpan.FromSeconds(12), (e, a, t) => { calls.Add(e + " " + string.Join(" ", a)); return (code, output); });
                Same411(c["languages"], Strings413b(langs.Order(StringComparer.Ordinal)), "languages of " + c.ToJsonString());
            }
            catch (InvalidOperationException) { Eq<JsonNode?>(null, c["languages"], "a failed run: " + c.ToJsonString()); }
            Eq("tesseract.exe --list-langs", calls.Single(), "one run with --list-langs");
        }
        var installed = new HashSet<string>(StringComparer.Ordinal) { "eng", "osd" };
        Same411(new JsonArray("chi_tra"), Strings413b(OcrSettings.MissingLanguages("chi_tra+eng", installed)), "missing chi_tra");
        Eq(0, OcrSettings.MissingLanguages("eng", installed).Count, "nothing missing");

        // saving the location: other keys kept, the Tk version reads it back
        string settings = Path.Combine(data, "settings_v0_6.json");
        File.WriteAllText(settings, "{\"output_folder\": \"D:\\\\out\", \"tesseract_path\": \"old\", \"nested\": {\"a\": [1, 2]}}", new UTF8Encoding(false));
        OcrSettings.SaveTesseractPath(data, exe);
        var saved = JsonNode.Parse(File.ReadAllText(settings))!.AsObject();
        Eq(exe, (string)saved["tesseract_path"]!, "tesseract_path saved");
        Eq(@"D:\out", (string)saved["output_folder"]!, "other keys kept");
        Same411(JsonNode.Parse("{\"a\": [1, 2]}"), saved["nested"], "nested values kept");
        Eq(0, Directory.EnumerateFiles(data, "*.tmp").Count(), "no temporary file left");
        if (TkLivePart("T116: the Tk version's _saved_tesseract_paths reads the C# file"))
        {
            string tkValue = TkSavedTesseract413b(data);
            Eq(exe, tkValue, "the Tk version's _saved_tesseract_paths reads the C# file");
            string result = Path.Combine(NewDir("t116-readback"), "tk-readback.txt");
            File.WriteAllText(result, tkValue, new UTF8Encoding(false));
            SaveReadback("T116", ("leaf-settings.json", settings), ("tk-readback.txt", result));
        }
        else
        {
            // S5.2a: Leaf's file is the frozen one byte for byte, so the Tk version reads it as it did then
            SameReadbackBytes("T116", "leaf-settings.json", settings);
            Eq(exe, ReadbackText("T116", "tk-readback.txt"), "the Tk version's _saved_tesseract_paths read the C# file (frozen)");
        }
        string fresh = NewDir("t116-fresh");
        OcrSettings.SaveTesseractPath(fresh, exe);
        Eq(exe, (string)JsonNode.Parse(File.ReadAllText(Path.Combine(fresh, "settings_v0_6.json")))!["tesseract_path"]!, "a missing file is created");
        File.WriteAllText(settings, "{broken", new UTF8Encoding(false));
        try { OcrSettings.SaveTesseractPath(data, exe); True(false, "a broken file must not be overwritten"); }
        catch (IOException) { }
        Eq("{broken", File.ReadAllText(settings), "the broken file is unchanged");

        // the preset in Leaf's settings
        var shell = new ShellSettings { DataDirectory = NewDir("t116-shell") };
        Eq(OcrSettings.LeafDefaultPreset, shell.LoadOcrPreset(), "nothing saved: Leaf's default");
        shell.SaveShowLabels(true);
        shell.SaveOcrPreset("日文 日本語");
        Eq("日文 日本語", shell.LoadOcrPreset(), "saved preset");
        True(shell.LoadShowLabels(), "other fields kept");
        foreach (string bad in new[] { "繁體中文（快速／RapidOCR）", "自動分析文字系統（實驗／Tesseract）", "nothing" })
        {
            try { shell.SaveOcrPreset(bad); True(false, "must refuse " + bad); }
            catch (ArgumentException) { }
        }
        File.WriteAllText(shell.SettingsPath, "{\"Version\":1,\"UiLanguage\":\"system\",\"Splash\":true,\"OcrPreset\":\"繁體中文（快速／RapidOCR）\"}");
        Eq(OcrSettings.LeafDefaultPreset, shell.LoadOcrPreset(), "a saved preset Leaf cannot run reads as the default");

        // ①: the export options carry the preset's languages to the recogniser
        var fake = new LanguagesOcr413b();
        var engine = RealEngine();
        string dir = NewDir("t116-export");
        string page = BlankPdf412(engine, dir, "blank.pdf", 1);
        var built = new PlanBuilder(engine.Get()!, null, fake).Build(
            [new PageItem("p1", "pdf", page, 0)], new ExportOptions(SearchableOcr: true, OcrLanguages: "jpn"));
        True(fake.Languages.Count > 0 && fake.Languages.All(l => l == "jpn"), "PlanBuilder passed the languages: " + string.Join(",", fake.Languages));
        _ = built;
    }

    private sealed class LanguagesOcr413b : IOcrEngine
    {
        public List<string> Languages { get; } = [];
        public OcrResult Recognize(byte[] png, string languages)
        {
            lock (Languages) Languages.Add(languages);
            return new OcrResult(10, 10, []);
        }
    }

    /// <summary>ocr_multilang._saved_tesseract_paths()[0] with the Tk data folder pointed at <paramref name="data"/>
    /// (APPDATA = a throw-away parent; the folder is copied there first).</summary>
    private static string TkSavedTesseract413b(string data)
    {
        string root = NewDir("t116-tk");
        string appdata = Path.Combine(root, "appdata"), local = Path.Combine(root, "local"), temp = Path.Combine(root, "temp");
        foreach (string d in new[] { appdata, local, temp }) Directory.CreateDirectory(d);
        string tkData = Path.Combine(appdata, DataFolders.Name);
        Directory.CreateDirectory(tkData);
        File.Copy(Path.Combine(data, "settings_v0_6.json"), Path.Combine(tkData, "settings_v0_6.json"));
        var psi = new ProcessStartInfo(Python()) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, WorkingDirectory = _repo };
        foreach (string a in Py413b(["-c", "import sys; sys.path.insert(0, sys.argv[1]); import ocr_multilang as O; print(O._saved_tesseract_paths()[0])", TkRoot()]))
            psi.ArgumentList.Add(a);
        Isolate413b(psi);
        psi.Environment["APPDATA"] = appdata;
        psi.Environment["LOCALAPPDATA"] = local;
        psi.Environment["TEMP"] = temp;
        psi.Environment["TMP"] = temp;
        psi.Environment["DS_REAL_APPDATA"] = appdata;
        using var p = Process.Start(psi)!;
        string o = p.StandardOutput.ReadToEndAsync().Result;
        string e = p.StandardError.ReadToEnd();
        p.WaitForExit(60_000);
        True(p.ExitCode == 0, "the Tk reader ran: " + e);
        return o.Trim();
    }

    // ------------------------------------------------------------------ T115 (logic half; the card is in Program.S413BUi.cs)
    /// <summary>Process starts made through the components' environment.</summary>
    private sealed class Runs413b
    {
        public int Count;
        public Func<string, IReadOnlyList<string>, TimeSpan, (int, string)> Answer = (_, _, _) => (0, "chi_tra\neng\n");
        public (int Exit, string Output) Run(string exe, IReadOnlyList<string> args, TimeSpan timeout)
        {
            Interlocked.Increment(ref Count);
            return Answer(exe, args, timeout);
        }
    }

    private static ComponentEnvironment Env413b(string data, Runs413b runs, string? glyph = null, IReadOnlyList<string>? google = null) => new()
    {
        DataDir = data, RunProcess = runs.Run, Env = _ => null, Which = _ => null, Windows = false, GlyphBankPath = glyph,
        GoogleClientPaths = google ?? [],
    };

    /// <summary>T115 (logic): the six rows and no PDF Studio; names, reasons and next steps are the Tk texts; the cheap
    /// checks start no process; test_notes (12 detection cases), GlyphSense (12 bank files), sync (11 settings files)
    /// and OCR (3 runs) give the Tk level, light, fingerprint and texts; 清除 changes only the location setting.</summary>
    private static void T115ComponentsMatchTk()
    {
        var r = Ref413b();
        var comps = r["components"]!;
        Same411(Strings413b(["engine", "algo", "ocr", "glyphsense", "test_notes", "sync"]), Strings413b(ComponentCenter.Keys), "rows, in order");
        True(!ComponentCenter.Keys.Contains("pdfstudio"), "no PDF Studio row (D152)");
        foreach (string key in new[] { "ocr", "glyphsense", "test_notes", "sync" })
        {
            foreach (var (level, text) in comps[key]!["reasons"]!.AsObject())
                Eq((string)text!, ComponentCenter.Reasons[key][level], $"reason {key} {level}");
            foreach (var (level, text) in comps[key]!["next"]!.AsObject())
                Eq((string)text!, ComponentCenter.NextSteps[key][level], $"next step {key} {level}");
        }
        foreach (var (level, text) in comps["engine"]!["reasons"]!.AsObject())
            Eq((string)text!, ComponentCenter.Reasons["engine"][level], "engine reason " + level);
        foreach (var (level, text) in comps["engine"]!["messages"]!.AsObject())
            if (level != "ENGINE_VERIFIED") Eq((string)text!, ComponentCenter.Reasons["engine"][level], "engine reason " + level);
        foreach (var (level, text) in comps["engine"]!["next"]!.AsObject())
            Eq((string)text!, ComponentCenter.NextSteps["engine"][level], "engine next " + level);
        Eq((string)comps["glyphsense"]!["version"]!, ComponentCenter.GlyphSenseVersion, "GlyphSense version");
        Eq(ComponentCenter.Actions("test_notes"), new ComponentActions(true, true, true), "test_notes: set, test, clear");
        Eq(ComponentCenter.Actions("ocr"), new ComponentActions(true, true, false), "ocr: set, test");
        Eq(ComponentCenter.Actions("sync"), new ComponentActions(true, false, false), "sync: set (帳號與同步, S4.15 D197 A)");
        foreach (string key in new[] { "engine", "algo" }) Eq(ComponentCenter.Actions(key), new ComponentActions(false, true, false), key + ": test only");
        // S4.14b (D187 A, D190 A): the GlyphSense row's 設定 opens the handwriting board's memory settings
        Eq(ComponentCenter.Actions("glyphsense"), new ComponentActions(true, true, false), "glyphsense: set (the board), test");

        // cheap checks start nothing
        var runs = new Runs413b();
        string data = NewDir("t115-data");
        var center = new ComponentCenter(Env413b(data, runs));
        var rows = center.CheapAll();
        Same411(Strings413b(ComponentCenter.Keys), Strings413b(rows.Select(x => x.Key)), "CheapAll in order");
        Eq(0, runs.Count, "the cheap checks started no process");
        True(rows.All(x => ComponentCenter.Names[x.Key] == x.Name), "names");
        True(rows.All(x => x.Light is "ok" or "partial" or "off"), "lights");

        // test_notes
        foreach (var c in r["bridge"]!["detect"]!.AsArray())
        {
            string name = (string)c!["name"]!;
            var bridge = new NotesBridge(data);
            bridge.SaveConfig(exe: (string)c["exe"]!);
            var st = center.Cheap("test_notes");
            var want = c["status"]!;
            Eq((string)want["level"]!, st.Level, "test_notes level " + name);
            Eq((string)want["light"]!, st.Light, "test_notes light " + name);
            Eq((string)want["fingerprint"]!, st.Fingerprint, "test_notes fingerprint " + name);
            Eq((string)want["reason"]!, st.Reason, "test_notes reason " + name);
            Eq((string)want["next_step"]!, st.NextStep, "test_notes next step " + name);
            if ((string)want["level"]! == "CAPABILITIES_DECLARED") Eq((string)want["version"]!, st.Version, "test_notes version " + name);
            Eq((string)want["level"]!, center.Full("test_notes").Level, "test_notes 測試 re-reads " + name);
        }
        Eq(0, runs.Count, "test_notes is never started");
        // 清除: only the location setting
        string tnDir = Fix413b(Path.Combine((string)r["bridge"]!["test_notes_dir"]!, "caps_ok"));
        new NotesBridge(data).SaveConfig(exe: Path.Combine(tnDir, "test_notes.exe"), handoffDir: @"D:\handoff");
        center.Clear("test_notes");
        var cfg = new NotesBridge(data).LoadConfig();
        Eq("", cfg.Exe, "清除 cleared the location");
        Eq(@"D:\handoff", cfg.HandoffDir, "…and kept the hand-off folder");
        True(File.Exists(Path.Combine(tnDir, "test_notes.exe")) && File.Exists(Path.Combine(tnDir, "bridge.capabilities.json")), "test_notes' own files untouched");
        foreach (string key in new[] { "engine", "algo", "ocr", "glyphsense", "sync" })
        {
            try { center.Clear(key); True(false, "清除 " + key + " must refuse"); }
            catch (InvalidOperationException) { }
        }

        // GlyphSense
        foreach (var c in comps["glyphsense_cases"]!.AsArray())
        {
            string name = (string)c!["name"]!;
            var g = new ComponentCenter(Env413b(data, runs, glyph: Fix413b((string)c["path"]!)));
            var cheap = g.Cheap("glyphsense");
            Eq((string)c["cheap"]!["level"]!, cheap.Level, "GlyphSense cheap " + name);
            Eq((string)c["cheap"]!["light"]!, cheap.Light, "GlyphSense cheap light " + name);
            Eq((string)c["cheap"]!["fingerprint"]!, cheap.Fingerprint, "GlyphSense fingerprint " + name);
            var full = g.Full("glyphsense");
            Eq((string)c["full"]!["level"]!, full.Level, "GlyphSense 測試 " + name);
            Eq((string)c["full"]!["light"]!, full.Light, "GlyphSense 測試 light " + name);
            if (name == "good") True(full.Details.Contains("templates: 4"), "templates counted: " + string.Join(" | ", full.Details));
        }
        Eq("BANK_MISSING", new ComponentCenter(Env413b(data, runs, glyph: null)).Cheap("glyphsense").Level, "no bank shipped");

        // sync
        string client = Path.Combine(NewDir("t115-client"), "google_oauth_client.json");
        File.WriteAllText(client, "{\"installed\": {\"client_id\": \"synthetic-test.apps.googleusercontent.com\"}}");
        foreach (var c in comps["sync_cases"]!.AsArray())
        {
            string name = (string)c!["name"]!;
            string settingsFile = Path.Combine(data, "sync_settings.json");
            if (File.Exists(settingsFile)) File.Delete(settingsFile);
            string src = Fix413b((string)c["path"]!);
            if (File.Exists(src)) File.Copy(src, settingsFile);
            var s = new ComponentCenter(Env413b(data, runs, google: (bool)c["has_client"]! ? [client] : [Path.Combine(data, "none.json")])).Cheap("sync");
            var want = c["status"]!;
            Eq((string)want["level"]!, s.Level, "sync level " + name);
            Eq((string)want["light"]!, s.Light, "sync light " + name);
            Eq((string)want["reason"]!, s.Reason, "sync reason " + name);
            Eq((string)want["next_step"]!, s.NextStep, "sync next " + name);
            Same411(want["details"], Strings413b(s.Details), "sync details " + name);
        }

        // OCR
        foreach (var c in comps["ocr_cases"]!.AsArray())
        {
            string name = (string)c!["name"]!;
            string ocrData = NewDir("t115-ocr");
            File.WriteAllText(Path.Combine(ocrData, "settings_v0_6.json"), new JsonObject { ["tesseract_path"] = Fix413b((string)c["explicit"]!) }.ToJsonString());
            var run = c["run"]!;
            var ocrRuns = new Runs413b { Answer = (_, _, _) => ((int)run["exit"]!, (string)run["stdout"]! + "\n" + (string)run["stderr"]!) };
            var o = new ComponentCenter(Env413b(ocrData, ocrRuns));
            var cheap = o.Cheap("ocr");
            Eq((string)c["cheap"]!["level"]!, cheap.Level, "OCR cheap " + name);
            Eq((string)c["cheap"]!["fingerprint"]!, cheap.Fingerprint, "OCR fingerprint " + name);
            Eq(0, ocrRuns.Count, "OCR cheap started nothing");
            var full = o.Full("ocr");
            Eq((string)c["full"]!["level"]!, full.Level, "OCR 測試 " + name);
            Eq((string)c["full"]!["light"]!, full.Light, "OCR 測試 light " + name);
            Eq(1, ocrRuns.Count, "OCR 測試 ran tesseract once");
            if (name != "failed") Same411(c["full"]!["details"], Strings413b(full.Details.Where(d => d.StartsWith("languages: ", StringComparison.Ordinal))), "languages line " + name);
        }
        Eq("NOT_FOUND", new ComponentCenter(Env413b(NewDir("t115-none"), new Runs413b())).Cheap("ocr").Level, "no tesseract.exe anywhere");
    }

    // ------------------------------------------------------------------ T117 (logic half; the screens are in Program.S413BUi.cs)
    private static DateTimeOffset Iso413b(string s) => DateTimeOffset.ParseExact(s, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);

    private static HandoffPdf Pdf413b(JsonNode engine) => new((bool?)engine["needs_password"] ?? false, (int)engine["pages"]!,
        engine["sizes"]!.AsArray().Select(s => ((double)s![0]!, (double)s[1]!)).ToList());

    /// <summary>T117 (logic): notes_handoff and notes_bridge against the Tk version: constants and messages, names,
    /// requests and results field by field, the six validation steps (28 requests), results read back, the exact bytes
    /// written and never overwriting, the pre-check (10 cases, banker's rounding), detection and capability files (12),
    /// the location file, staging names and refusals, flow A (bridge / clipboard / refused / unavailable / not set up)
    /// and polling with a fixed clock.</summary>
    private static void T117HandoffMatchesTk()
    {
        var r = Ref413b();
        var h = r["handoff"]!;
        Eq((string)h["schema"]!, NotesHandoff.Schema, "schema");
        Eq((string)h["result_schema"]!, NotesHandoff.ResultSchema, "result schema");
        Same411(h["messages"], Dict413b(NotesHandoff.Messages), "MESSAGES_ZH");
        Same411(h["default_limits"], Dict413b(NotesHandoff.DefaultLimits), "DEFAULT_LIMITS");
        Same411(h["statuses"], Strings413b(NotesHandoff.Statuses), "STATUSES");
        Same411(h["limit_codes"], Strings413b(NotesHandoff.LimitCodes), "LIMIT_CODES");
        var now = Iso413b((string)h["now"]!);
        Eq((string)h["iso"]!, NotesHandoff.Iso(now), "iso");
        Eq((string)h["iso_local"]!, NotesHandoff.Iso(now.ToOffset(TimeSpan.FromHours(8))), "iso of a local time");
        foreach (var c in h["pure_pdf_name"]!.AsArray())
            if (c!["name"] is null || c["name"] is JsonValue v && v.TryGetValue(out string? _))
                Eq((bool)c["answer"]!, NotesHandoff.PurePdfName((string?)c["name"]), "pure_pdf_name " + c["name"]?.ToJsonString());
        const string hid = "0123456789abcdef0123456789abcdef";
        Same411(h["request"], NotesHandoff.MakeRequest("import_pdf", "paper_20261121_163015.pdf", 12345, string.Concat(Enumerable.Repeat("ab", 32)), 7,
            new string('x', 250), "0.10.0", now, hid), "make_request");
        Same411(h["request_short"], NotesHandoff.MakeRequest("present_pdf", "p.pdf", 0, string.Concat(Enumerable.Repeat("CD", 32)), 1, "報告.pdf", "", now, hid), "make_request (short)");
        Same411(h["result"], NotesHandoff.MakeResult(hid, "SUCCESS", "OK", new string('d', 300), "0.10.0", now), "make_result");

        string inbox = Fix413b((string)h["inbox"]!);
        foreach (var c in h["validate"]!.AsArray())
        {
            string name = (string)c!["name"]!;
            var actions = c["actions"]!.AsArray().Select(a => (string)a!).ToHashSet(StringComparer.Ordinal);
            var limits = c["limits"] is JsonObject lo ? lo.ToDictionary(kv => kv.Key, kv => (long)kv.Value!) : null;
            var got = NotesHandoff.ValidateRequest(inbox, Fix413b((string)c["request"]!), actions, limits, Iso413b((string)c["now"]!));
            Eq((string)c["status"]!, got.Status, "validate status " + name);
            Eq((string)c["code"]!, got.Code, "validate code " + name);
            Eq((string)c["detail"]!, got.Detail, "validate detail " + name);
            Eq((bool)c["has_request"]!, got.Request is not null, "validate request read " + name);
        }

        foreach (var c in h["read_result"]!.AsArray())
            Same411(c!["answer"], NotesHandoff.ReadResult(Fix413b((string)c["folder"]!), "00000000000000000000000000000001"), "read_result " + c["name"]);

        string w = NewDir("t117-written");
        string target = Path.Combine(w, "request.json");
        NotesHandoff.WriteJsonAtomic(target, h["request"]!.DeepClone().AsObject());
        Eq(Sha(Fix413b((string)h["written"]!)), Sha(target), "write_json_atomic: the same bytes as the Tk version");
        try { NotesHandoff.WriteJsonAtomic(target, new JsonObject()); True(false, "must not overwrite"); }
        catch (IOException) { }
        try { NotesHandoff.WriteJsonAtomic(Path.Combine(w, "big.json"), new JsonObject { ["x"] = new string('y', NotesHandoff.MaxJsonBytes) }); True(false, "over 64 KiB must fail"); }
        catch (InvalidOperationException) { }
        Eq(1, Directory.GetFiles(w).Length, "nothing else written, no .tmp left");

        var pre = h["preflight"]!;
        string prePdf = Fix413b((string)pre["pdf"]!);
        foreach (var c in pre["cases"]!.AsArray())
        {
            string name = (string)c!["name"]!;
            var limits = c["limits"] is JsonObject lo ? lo.ToDictionary(kv => kv.Key, kv => (long)kv.Value!) : null;
            int asked = 0;
            var (code, facts) = NotesHandoff.Preflight(prePdf, limits, _ =>
            {
                asked++;
                return c["engine"] is JsonObject e ? Pdf413b(e) : throw new EngineException("PDF_LOAD_ERROR_FORMAT");
            });
            Eq((string?)c["code"], code, "preflight code " + name);
            var f = c["facts"]!;
            Eq((long)f["bytes"]!, facts.Bytes, "preflight bytes " + name);
            Eq((int)f["pages"]!, facts.Pages, "preflight pages " + name);
            Eq((int)f["max_wpf"]!, facts.MaxWpf, "preflight max_wpf " + name);
            Same411(f["limits"], Dict413b(facts.Limits), "preflight limits " + name);
            if (name == "size") Eq(0, asked, "the size is checked before the engine is asked");
        }

        // notes_bridge
        var b = r["bridge"]!;
        Same411(b["messages"], Dict413b(NotesBridge.Messages), "notes_bridge MESSAGES_ZH");
        string data = NewDir("t117-data");
        var bridge = new NotesBridge(data);
        foreach (var c in b["detect"]!.AsArray())
        {
            string name = (string)c!["name"]!;
            var det = bridge.Detect((string)c["exe"]!);
            Eq((bool)c["detect"]!["ok"]!, det.Ok, "detect ok " + name);
            Eq((string)c["detect"]!["code"]!, det.Code, "detect code " + name);
            Eq((string)c["detect"]!["exe"]!, det.Exe, "detect exe " + name);
            Eq((string)c["detect"]!["framework"]!, det.Framework, "detect framework " + name);
            if (c["capabilities"] is JsonObject caps)
            {
                var got = NotesBridge.ReadCapabilities(det.Exe);
                Eq((string)caps["level"]!, got.Level, "capabilities " + name);
                Eq((bool)caps["declared"]!, got.Data is not null, "capabilities data " + name);
            }
            var (level, data2) = bridge.BridgeCapabilities(det);
            Eq((string)c["bridge"]!["level"]!, level, "bridge_capabilities " + name);
            Eq((bool)c["bridge"]!["declared"]!, data2 is not null, "bridge_capabilities data " + name);
        }
        string cfg = Path.Combine(data, NotesBridge.SettingsName);
        Eq(("", ""), bridge.LoadConfig(), "no config");
        File.WriteAllText(cfg, "{\"exe\": 5, \"handoff_dir\": null, \"x\": 1}");
        Eq(((string)b["config_odd"]!["exe"]!, (string)b["config_odd"]!["handoff_dir"]!), bridge.LoadConfig(), "odd config");
        File.WriteAllText(cfg, "[1]");
        Eq(("", ""), bridge.LoadConfig(), "a list is no config");
        File.Delete(cfg);
        bridge.SaveConfig(exe: @"C:\TN\test_notes.exe");
        bridge.SaveConfig(handoffDir: @"D:\handoff");
        Eq((string)b["config_saved"]!, File.ReadAllText(cfg), "save_config writes the Tk bytes");
        Eq(@"D:\handoff", bridge.HandoffDir(), "custom hand-off folder");
        bridge.SaveConfig(exe: "", handoffDir: "");
        Eq(Path.Combine(data, "to_test_notes"), bridge.HandoffDir(), "default hand-off folder");
        Eq((string)b["config_cleared"]!, File.ReadAllText(cfg), "cleared config bytes");

        // staging
        var st = b["stage"]!;
        var t0 = DateTimeOffset.FromUnixTimeMilliseconds((long)((double)st["now"]! * 1000));
        string srcDir = NewDir("t117-stage-src"), outDir = NewDir("t117-stage-out");
        foreach (string f in Directory.GetFiles(Fix413b(Path.Combine("stage", "src")))) File.Copy(f, Path.Combine(srcDir, Path.GetFileName(f)));
        foreach (var c in st["cases"]!.AsArray())
        {
            string name = (string)c!["name"]!;
            string src = Path.Combine(srcDir, (string)c["source"]!);
            if (c["error"] is { } err)
            {
                try { bridge.StagePdf(src, outDir, t0); True(false, "must refuse " + name); }
                catch (NotesHandoffException ex) { Eq((string)err!, ex.Code, "stage refusal " + name); }
                continue;
            }
            string before = Sha(src);
            var item = bridge.StagePdf(src, outDir, t0);
            Eq((string)c["copy"]!, Path.GetFileName(item.Copy), "stage name " + name);
            Eq((string)c["sha256"]!, item.Sha256, "stage sha " + name);
            Eq((long)c["bytes"]!, item.Bytes, "stage bytes " + name);
            Eq(before, Sha(src), "the original is unchanged " + name);
        }
        Eq((int)st["log_lines"]!, File.ReadAllLines(Path.Combine(outDir, NotesHandoff.LogName)).Length, "one log line per copy");

        // flow A
        var imp = b["import"]!;
        string pdf = Path.Combine(NewDir("t117-import"), "paper.pdf");
        File.Copy(Fix413b((string)imp["pdf"]!), pdf);
        string tnRoot = Fix413b((string)b["test_notes_dir"]!);
        foreach (var c in imp["cases"]!.AsArray())
        {
            string name = (string)c!["name"]!;
            string flowData = NewDir("t117-flow");
            var flow = new NotesBridge(flowData);
            string exe = (string)c["exe"]! is { Length: > 0 } e ? Path.Combine(tnRoot, Path.GetFileName(Path.GetDirectoryName(e)!), "test_notes.exe") : "";
            flow.SaveConfig(exe: exe);
            var launches = new List<(string Exe, List<string> Args)>();
            Action<string, IReadOnlyList<string>> launch = name == "unavailable"
                ? (_, _) => throw new System.ComponentModel.Win32Exception(2)
                : (x, a) => launches.Add((x, a.ToList()));
            var engine = c["engine"]!;
            if (c["error"] is { } err)
            {
                try { flow.StartImport(pdf, "0.10.0", _ => Pdf413b(engine), launch, now, hid); True(false, "must refuse " + name); }
                catch (NotesHandoffException ex) { Eq((string)err!, ex.Code, "flow A refusal " + name); }
                continue;
            }
            var got = flow.StartImport(pdf, "0.10.0", _ => Pdf413b(engine), launch, now, hid);
            Eq((string)c["mode"]!, got.Mode, "flow A mode " + name);
            Eq((string)c["code"]!, got.Code, "flow A code " + name);
            Eq((string)c["capabilities"]!, got.Capabilities, "flow A capabilities " + name);
            Eq((long)c["facts"]!["bytes"]!, got.Facts.Bytes, "flow A bytes " + name);
            Eq((int)c["facts"]!["pages"]!, got.Facts.Pages, "flow A pages " + name);
            Same411(c["facts"]!["limits"], Dict413b(got.Facts.Limits), "flow A limits " + name);
            True(c["copy"] is null ? got.Item is null : got.Item is { } it && Path.GetFileName(it.Copy).StartsWith("paper_", StringComparison.Ordinal)
                 && Path.GetFileName(it.Copy).Length == "paper_".Length + 15 + ".pdf".Length, "flow A copy " + name + ": " + got.Item?.Copy);
            string request = NotesHandoff.RequestPath(NotesHandoff.ToDir(flowData), hid);
            if (c["request"] is JsonObject wantReq)
            {
                var gotReq = JsonNode.Parse(File.ReadAllText(request))!.AsObject();
                var expReq = wantReq.DeepClone().AsObject();
                expReq["file"]!["name"] = Path.GetFileName(got.Item!.Copy);
                Same411(expReq, gotReq, "flow A request " + name);
                Eq(NotesHandoff.ToDir(flowData), Path.GetDirectoryName(got.Item.Copy), "the bridge copy is in to_test_notes");
            }
            else True(!File.Exists(request), "no request written " + name);
            int wantLaunch = c["launch"]!.AsArray().Count;
            Eq(wantLaunch, launches.Count, "test_notes started " + name);
            if (wantLaunch == 1)
            {
                Eq(exe, launches[0].Exe, "started the detected test_notes.exe");
                Same411(Strings413b(["--dsp-handoff", request]), Strings413b(launches[0].Args), "with --dsp-handoff <request> only");
            }
            string log = Path.Combine(NotesHandoff.ToDir(flowData), NotesHandoff.LogName);
            var events = File.Exists(log) ? File.ReadAllLines(log).Select(l => (string?)JsonNode.Parse(l)!["event"]).ToList() : [];
            if ((string)c["mode"]! is "bridge" or "unavailable") Same411(c["log_events"], new JsonArray(events.Select(x => (JsonNode?)x).ToArray()), "hand-off log " + name);
            if ((string)c["mode"]! == "clipboard") Eq(flow.HandoffDir(), Path.GetDirectoryName(got.Item!.Copy), "the clipboard copy is in the hand-off folder");
        }
        try
        {
            new NotesBridge(NewDir("t117-noengine")).StartImport(pdf, "0.10.0", _ => throw new NotesHandoffException("ENGINE_UNAVAILABLE"), (_, _) => { }, now, hid);
            True(false, "no engine must fail");
        }
        catch (NotesHandoffException ex) { Eq("ENGINE_UNAVAILABLE", ex.Code, "no engine: ENGINE_UNAVAILABLE"); }

        // polling with a fixed clock
        foreach (var c in b["poll"]!.AsArray())
        {
            string name = (string)c!["name"]!;
            string folder = NewDir("t117-poll");
            var at = (int?)c["write_after_sleeps"];
            double t = 0;
            int sleeps = 0;
            var res = NotesBridge.PollResult(new HandoffImport("bridge", "", new HandoffFacts(0, 0, 0, NotesHandoff.DefaultLimits), null, hid, folder, ""),
                TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(0.5), () => TimeSpan.FromSeconds(t), s =>
                {
                    sleeps++;
                    t += s.TotalSeconds;
                    if (at == sleeps)
                        File.WriteAllText(NotesHandoff.ResultPath(folder, hid), new JsonObject
                        { ["schema"] = NotesHandoff.ResultSchema, ["handoff_id"] = hid, ["status"] = "SUCCESS", ["code"] = "OK" }.ToJsonString());
                }, () => now);
            Same411(c["answer"], res, "poll answer " + name);
            Eq((int)c["sleeps"]!, sleeps, "poll sleeps " + name);
            var lines = File.ReadAllLines(Path.Combine(folder, NotesHandoff.LogName)).Select(l => JsonNode.Parse(l)!.AsObject()).ToList();
            foreach (var l in lines) { True(l.ContainsKey("time_utc"), "log line has time_utc"); l.Remove("time_utc"); }
            Same411(c["log"], new JsonArray(lines.Select(x => (JsonNode?)x).ToArray()), "poll log " + name);
            True(!File.Exists(NotesHandoff.ResultPath(folder, hid)) || at is not null, "a time-out never writes a result file");
        }
    }
}
