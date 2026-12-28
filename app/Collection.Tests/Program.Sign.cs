using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Collection.Tests;

/// <summary>S4.3c2 X6-X11 (S4_3C_WM_SIGN_SPEC 6.1) and XP6 (6.3): signing, the signature list and the trust store,
/// against what tools/s43c2_reference.py recorded from the Tk version's own code (--reference43c2 &lt;folder&gt;).
/// The certificates are the engine repo's TEST-ONLY ones, read in place from DspEngine\tests\fixtures (never copied);
/// their passwords come from its expected_a6.json, as in the Tk tests. Without the fixtures or OpenSSL a test is
/// BLOCKED, not PASS. Written by Claude before the implementation was checked; the thresholds are the spec's and fixed.
/// S6.83i2 (the user 2026-12-25): the old environment is gone; X7-X10 and XP6 now use the TEST-ONLY certificates and
/// signed PDFs of tests/fixtures/s83i2 and Leaf's own answers (Program.S83i2Make.cs, Program.S83i2Freeze.cs).</summary>
internal static partial class Program
{
    private const double SignRectLimit = 0.01;          // X6: points
    private const double SignPixelMeanLimit = 6.0;      // X6: mean difference per channel (0-255)
    private const double SignSlowerLimit = 1.2;         // XP6: at most 1.2 x the Tk version's time
    private const string OpenSsl = @"C:\Program Files\Git\usr\bin\openssl.exe";

    private static string _ref43c2 = "";
    private static JsonObject _json43c2 = [];

    private static readonly HashSet<string> SignTestNames = new(StringComparer.Ordinal)
    {
        "X6-sign-box-and-text-checks", "X7-sign-with-engine", "X8-sign-refusals", "X9-signature-list",
        "X10-trust-store", "X11-nothing-left-on-failure", "XP6-sign-32-pages",
    };

    private static (string Name, Action Body)[] SignTests() =>
    [
        ("X6-sign-box-and-text-checks", X6),
        ("X7-sign-with-engine", X7),
        ("X8-sign-refusals", X8),
        ("X9-signature-list", X9),
        ("X10-trust-store", X10),
        ("X11-nothing-left-on-failure", X11),
        ("XP6-sign-32-pages", XP6),
    ];

    // ------------------------------------------------------------------------------------------------ helpers
    private static string Fixtures43c2()
    {
        if (_s83.Length > 0) return Path.Combine(_s83, "src");          // S6.83i2: the new test files and certificates
        string dir = Environment.GetEnvironmentVariable("DSP_ENGINE_FIXTURES") is { Length: > 0 } env ? env : (string)_json43c2["fixtures"]!;
        if (!File.Exists(Path.Combine(dir, "expected_a6.json"))) throw new OldEnvironment("engine test certificates: " + dir);
        return dir;
    }

    private static string Pfx(string name)
    {
        string p = Path.Combine(Fixtures43c2(), name);
        if (!File.Exists(p)) throw new Blocked("engine test certificate missing: " + name);
        return p;
    }

    private static string Ca() => Path.Combine(Fixtures43c2(), "a2-ca", "ca.pem");

    private static JsonObject A6Expected() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(Fixtures43c2(), "expected_a6.json")))!["pfx"]!.AsObject();

    private static string Password(string pfx) => (string)A6Expected()[pfx]!["password"]!;

    private static IEnumerable<string> AllPasswords() => A6Expected().Select(kv => (string)kv.Value!["password"]!);

    private static string Ref43c2(string relative)
    {
        // S6.83i2: the new test files and answers first (src/..., pdf/...), then the Tk reference's own files
        if (_s83.Length > 0 && Path.Combine(_s83, relative.Replace('/', Path.DirectorySeparatorChar)) is var mine && Path.Exists(mine)) return mine;
        string path = Path.Combine(_ref43c2, relative.Replace('/', Path.DirectorySeparatorChar));
        // S6.83i (I1): the files copied from the engine's test fixtures are left out when the old environment is gone
        if (!Path.Exists(path)) Fixtures43c2();
        return path;
    }

    /// <summary>A trust store in this run's temp folder holding the test CA (as the reference's X7 / X9).</summary>
    private static TrustStore TestTrust()
    {
        var store = new TrustStore(Path.Combine(NewDir("trust-" + Guid.NewGuid().ToString("N")[..8]), "trust"));
        store.Import(Ca());
        return store;
    }

    private static string SignCode(Action action)
    {
        try { action(); return "OK"; }
        catch (WmException ex) { return ex.Code; }
        catch (TrustStoreException ex) { return ex.Code; }
        catch (EngineException ex) { return ex.Code; }
    }

    /// <summary>Sign through PdfTools.WriteNew (temporary name, renamed after the read-back), as the shell does.</summary>
    private static JsonObject SignNew(Signing signing, string original, string output, SignSigner signer, string? corner,
        string reason = "", string location = "", CancellationToken cancel = default) =>
        PdfTools.WriteNew(original, output, tmp => signing.SignDocument(original, tmp, signer, 0, reason, location, "", corner, cancel: cancel));

    private static void NoPassword(string text, string what)
    {
        foreach (var pw in AllPasswords().Append("not-the-password"))
            True(!text.Contains(pw, StringComparison.Ordinal), what + " holds a certificate password");
    }

    /// <summary>tests/test_engine_parity_a6.openssl_verify: OpenSSL's own CMS check of the signed /ByteRange bytes.</summary>
    private static string OpenSslVerify(string pdf, string ca)
    {
        if (!File.Exists(OpenSsl)) throw new Blocked("OpenSSL not found: " + OpenSsl);
        byte[] data = File.ReadAllBytes(pdf);
        string latin = System.Text.Encoding.Latin1.GetString(data);
        int i = latin.LastIndexOf("/ByteRange [", StringComparison.Ordinal);
        if (i < 0) return "no /ByteRange";
        var br = latin[(i + 12)..latin.IndexOf(']', i)].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(long.Parse).ToArray();
        if (br[0] != 0 || br[2] + br[3] != data.Length) return "ByteRange does not cover the whole file";
        byte[] raw = Convert.FromHexString(latin[(int)(br[1] + 1)..(int)(br[2] - 1)]);
        if (raw.Length < 2 || raw[0] != 0x30) return "CMS does not start with a DER SEQUENCE";
        long total;
        if (raw[1] < 0x80) total = 2 + raw[1];
        else
        {
            int n = raw[1] & 0x7F;
            total = 2 + n;
            long len = 0;
            for (int k = 0; k < n; k++) len = (len << 8) | raw[2 + k];
            total += len;
        }
        if (total > raw.Length || raw.Skip((int)total).Any(b => b != 0)) return "CMS length does not match /Contents";
        string work = NewDir("openssl-" + Guid.NewGuid().ToString("N")[..8]);
        File.WriteAllBytes(Path.Combine(work, "content.bin"), data[..(int)br[1]].Concat(data[(int)br[2]..]).ToArray());
        File.WriteAllBytes(Path.Combine(work, "sig.der"), raw[..(int)total]);
        var psi = new System.Diagnostics.ProcessStartInfo(OpenSsl)
        {
            RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var a in new[] { "cms", "-verify", "-binary", "-inform", "DER", "-in", Path.Combine(work, "sig.der"),
                     "-content", Path.Combine(work, "content.bin"), "-CAfile", ca, "-purpose", "any", "-out", Path.Combine(work, "out.bin") })
            psi.ArgumentList.Add(a);
        using var p = System.Diagnostics.Process.Start(psi)!;
        string err = p.StandardError.ReadToEnd();
        p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode == 0 && err.Contains("Verification successful", StringComparison.Ordinal) ? "OK" : (err.Trim() is { Length: > 0 } e ? e[..Math.Min(200, e.Length)] : "failed");
    }

    private static bool SameRect(JsonNode? expected, double[]? actual)
    {
        if (expected is null) return actual is null;
        var e = expected.AsArray().Select(v => Num(v!)).ToArray();
        return actual is not null && e.Length == actual.Length && e.Zip(actual).All(p => Math.Abs(p.First - p.Second) <= SignRectLimit);
    }

    private static string RectText(double[]? r) => r is null ? "null" : "[" + string.Join(", ", r.Select(v => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture))) + "]";

    // ------------------------------------------------------------------------------------------------ X6
    /// <summary>X6: sign_rect for four corners (and an unknown one) on five page sizes, page_supported, signature_picture
    /// for five line sets in two box sizes (pixel size equal, mean difference at most 6), sign_text_ok.</summary>
    private static void X6()
    {
        var x6 = _json43c2["x6"]!.AsObject();
        foreach (var c in x6["rects"]!.AsArray())
        {
            var size = c!["size"]!;
            double w = Num(size["width"]!), h = Num(size["height"]!);
            string corner = (string)c["corner"]!;
            var got = Signing.SignRect(w, h, corner);
            True(SameRect(c["rect"], got), $"sign_rect {w}x{h} {corner}: Tk {c["rect"]?.ToJsonString() ?? "null"}, got {RectText(got)}");
            Eq((bool)c["supported"]!, Signing.PageSupported((int)size["rotation"]!), $"page_supported rotation {size["rotation"]}");
        }
        double worst = 0;
        foreach (var p in x6["pictures"]!.AsArray())
        {
            var lines = Strings(p!["lines"]).ToList();
            var pic = Signing.SignaturePicture(lines, Num(p["w"]!), Num(p["h"]!));
            var (rgba, pw, ph) = Png(Ref43c2((string)p["file"]!));
            Eq(pw, pic.Width, $"{p["file"]} width");
            Eq(ph, pic.Height, $"{p["file"]} height");
            var mine = new byte[pic.Bgra.Length];
            for (int i = 0; i < mine.Length; i += 4)
            {
                mine[i] = pic.Bgra[i + 2]; mine[i + 1] = pic.Bgra[i + 1]; mine[i + 2] = pic.Bgra[i]; mine[i + 3] = pic.Bgra[i + 3];
            }
            double diff = MeanDiff(rgba, mine);
            if (Environment.GetEnvironmentVariable("DSP_X6_DUMP") is { Length: > 0 } dump)
            {
                // debugging aid: the picture as raw RGBA next to the reference's PNG name
                Directory.CreateDirectory(dump);
                File.WriteAllBytes(Path.Combine(dump, Path.GetFileNameWithoutExtension((string)p["file"]!) + $"_{pic.Width}x{pic.Height}.rgba"), mine);
            }
            worst = Math.Max(worst, diff);
            True(diff <= SignPixelMeanLimit, $"{p["file"]} ({string.Join(" | ", lines)[..Math.Min(40, string.Join(" | ", lines).Length)]}): mean difference {diff:0.00} > {SignPixelMeanLimit}");
        }
        Measurements["x6_picture_mean_diff_max"] = Math.Round(worst, 3);
        foreach (var t in x6["text_ok"]!.AsArray())
            Eq((bool)t!["ok"]!, Signing.TextOk((string)t["text"]!), $"sign_text_ok({JsonSerializer.Serialize((string)t["text"]!)})");
        // Python's len counts code points: 200 emoji (400 UTF-16 units) pass, 201 do not (Copilot review)
        Eq(true, Signing.TextOk(string.Concat(Enumerable.Repeat("\U0001F600", 200))), "sign_text_ok(200 emoji)");
        Eq(false, Signing.TextOk(string.Concat(Enumerable.Repeat("\U0001F600", 201))), "sign_text_ok(201 emoji)");
    }

    // ------------------------------------------------------------------------------------------------ X7
    /// <summary>X7: the engine signs text3.pdf with RSA and ECDSA, invisible and with a text box: one INTACT, TRUSTED
    /// signature by the chosen certificate; OpenSSL verifies it; the original keeps its SHA-256 and the new file starts
    /// with all of it; the box is where the Tk version put it; cert-list reads as the Tk version's; no password in the
    /// report.</summary>
    private static void X7()
    {
        var x7 = Ans83("x7").AsObject();          // S6.83i2: Leaf's own answer with the new certificates
        string original = Path.Combine(NewDir("x7-src"), "text3.pdf");
        File.Copy(Ref43c2((string)x7["source"]!), original);
        Eq((string)x7["source_sha256"]!, FileSha(original), "text3.pdf is the reference's");
        var signing = new Signing(_engine, TestTrust());
        string outDir = NewDir("x7-out");
        var expected = A6Expected();
        foreach (var c in x7["cases"]!.AsArray())
        {
            string pfx = (string)c!["pfx"]!, corner = (string?)c["corner"] ?? "", what = $"{pfx} {(corner.Length > 0 ? corner : "invisible")}";
            var signer = SignSigner.Pfx(Pfx(pfx), Password(pfx));
            var certs = signing.CertList(signer);
            var tkCerts = c["certs"]!.AsArray();
            Eq(tkCerts.Count, certs.Count, what + " cert-list rows");
            for (int i = 0; i < certs.Count; i++)
                foreach (var key in new[] { "subject", "issuer", "thumbprint", "sha256", "hasPrivateKey", "notAfter" })
                    Eq(tkCerts[i]![key]?.ToJsonString(), certs[i][key]?.ToJsonString(), $"{what} cert-list row {i} {key}");
            string output = Path.Combine(outDir, Path.GetFileName((string)c["file"]!));
            var report = SignNew(signing, original, output, signer, corner.Length > 0 ? corner : null, (string)c["reason"]!, (string)c["location"]!);
            signer.ClearPassword();
            True(File.Exists(output), what + ": no output");
            Eq((string)x7["source_sha256"]!, FileSha(original), what + ": the original changed");
            Eq((string)report["originalSha256Before"]!, (string)report["originalSha256After"]!, what + ": report before / after");
            True(StartsWithFile(output, original), what + ": the new file does not start with the original");
            var rb = report["readBack"]!.AsArray()[0]!;
            Eq("INTACT", (string)rb["integrity"]!, what + " read back integrity");
            Eq((string)c["readBack"]![0]!["trust"]!, (string?)rb["trust"], what + " read back trust");
            Eq(true, (bool)rb["coversWholeFile"]!, what + " covers the whole file");
            Eq(((string)expected[pfx]!["sha256"]!).ToUpperInvariant(), ((string)report["signer"]!["sha256"]!).ToUpperInvariant(), what + " signer");
            Eq((string)c["signer"]!["sha256"]!, (string)report["signer"]!["sha256"]!, what + " signer as the answer's");
            True(SameRect(c["rect"], report["rect"] is JsonArray r ? r.Select(v => Num(v!)).ToArray() : null),
                $"{what} rect: Tk {c["rect"]?.ToJsonString() ?? "null"}, got {report["rect"]?.ToJsonString() ?? "null"}");
            Eq(corner.Length > 0, (bool)report["visible"]!, what + " visible");
            Eq(corner.Length > 0 ? ((string)c["reason"]! != "" ? 3 : 2) : 0, report["appearanceText"]!.AsArray().Count, what + " text box lines");
            Eq("OK", OpenSslVerify(output, Ca()), what + " OpenSSL");
            NoPassword(report.ToJsonString(), what + " report");
            var listed = _engine.SigInspect(output, signing.Trust.Job());
            Eq(1, Signatures.Summary(listed).Total, what + " signatures in the new file");
        }
        foreach (var name in _engine.SentCommands.Distinct()) NoPassword(name, "the engine's command log");
    }

    // ------------------------------------------------------------------------------------------------ X8
    /// <summary>X8: expired, key usage without digital signature, no private key (invisible and text box), wrong password
    /// (both), already signed, over 64 KB, no file, store without thumbprint, unknown source, bad reason, too long, a page
    /// too small for the box: the Tk version's codes, nothing left, no password in a message. ("Not yet valid" has no
    /// test certificate in the engine's fixtures, as in the Tk tests.)</summary>
    private static void X8()
    {
        var signing = new Signing(_engine, TestTrust());
        string big = Path.Combine(NewDir("x8-big"), "big.pfx");
        File.WriteAllBytes(big, [0x30, .. new byte[64 * 1024]]);
        foreach (var c in Ans83("x8").AsArray())
        {
            string what = (string)c!["case"]!, pdfName = (string)c["pdf"]!;
            var s = c["signer"]!.AsObject();
            string? pfxName = (string?)s["pfx"];
            string? pfx = string.IsNullOrEmpty(pfxName) ? pfxName : pfxName == "big.pfx" ? big : Pfx(pfxName);
            string password = (string)c["password"]! switch { "fixture" => Password(pfxName!), "wrong" => "not-the-password", _ => "" };
            var signer = (string?)s["source"] switch
            {
                "pfx" => SignSigner.Pfx(pfx, password),
                "store" => SignSigner.Store((string?)s["thumbprint"]),
                var other => new SignSigner { Source = other ?? "", PfxPath = null },
            };
            if ((string?)s["source"] == "pfx" && signer.PfxPath is null) signer = SignSigner.Pfx("", password);
            string dir = NewDir("x8-" + Guid.NewGuid().ToString("N")[..8]);
            string original = Path.Combine(dir, pdfName);
            File.Copy(Ref43c2("src/" + pdfName), original);
            string before = FileSha(original);
            string outDir = NewDir("x8-out-" + Guid.NewGuid().ToString("N")[..8]);
            string code = "OK", message = "";
            try { SignNew(signing, original, Path.Combine(outDir, "signed.pdf"), signer, (string?)c["corner"], (string)c["reason"]!); }
            catch (WmException ex) { code = ex.Code; message = ex.Message + " " + ex.Text(DuplexScanPDF.Dsp.ShellText.En) + " " + ex.Detail; }
            Eq((string)c["code"]!, code, what);
            Eq(0, Directory.GetFiles(outDir).Length, what + ": files left in the output folder");
            Eq(before, FileSha(original), what + ": the original changed");
            NoPassword(message, what + " message");
        }
    }

    // ------------------------------------------------------------------------------------------------ X9
    /// <summary>X9: the signature list of the engine's signed test PDFs and two X7 files (Tk-signed): rows, detail lines,
    /// counts and blank signature fields as the Tk version's.</summary>
    private static void X9()
    {
        var trust = TestTrust();
        foreach (var f in Ans83("x9").AsArray())
        {
            string file = (string)f!["file"]!;
            var result = _engine.SigInspect(Ref43c2(file), trust.Job());
            var rows = Signatures.Rows(result);
            var tkRows = f["rows"]!.AsArray();
            Eq(tkRows.Count, rows.Count, file + " rows");
            for (int i = 0; i < rows.Count; i++)
            {
                var r = rows[i];
                var t = tkRows[i]!.AsArray();
                string[] mine = [r.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), r.Field, r.Signer, r.Time, r.Integrity, r.Trust, r.Revocation, r.Timestamp];
                for (int k = 0; k < mine.Length; k++) Eq(t[k]!.ToString(), mine[k], $"{file} row {i} column {k}");
            }
            var sigs = (result["signatures"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            var tkDetails = f["details"]!.AsArray();
            Eq(tkDetails.Count, sigs.Count, file + " details");
            for (int i = 0; i < sigs.Count; i++)
            {
                var mine = Signatures.Detail(sigs[i]);
                var tk = Strings(tkDetails[i]).ToList();
                Eq(tk.Count, mine.Count, $"{file} detail {i} lines");
                for (int k = 0; k < mine.Count; k++) Eq(tk[k], mine[k], $"{file} detail {i} line {k}");
            }
            var (total, valid) = Signatures.Summary(result);
            Eq((int)f["total"]!, total, file + " signatures");
            Eq((int)f["valid"]!, valid, file + " valid");
            Eq((int)f["unsignedFields"]!, (int?)result["unsignedFields"] ?? 0, file + " blank signature fields");
            // the English rows are the i18n_en words (one spot check of the translation)
            if (rows.Count > 0) True(Signatures.Rows(result, DuplexScanPDF.Dsp.ShellText.En)[0].Revocation == "Not checked", file + " English revocation");
        }
    }

    // ------------------------------------------------------------------------------------------------ X10
    /// <summary>X10: the trust store's steps of the reference (PEM with two certificates, the same again, DER, the same as
    /// .cer, not a certificate by type / by content / too large, remove, remove again, remove a file outside, the Windows
    /// switch on and off): codes, stored names, folder contents, the switch and the job's roots as the Tk version's;
    /// trust-inspect describes the same roots.</summary>
    private static void X10()
    {
        var x10 = Ans83("x10").AsObject();
        string Src(string name) => Ref43c2("src/" + name);          // S6.83i2: the new certificates, the Tk reference's other files
        var store = new TrustStore(Path.Combine(NewDir("x10"), "trust"));
        string outside = Path.Combine(NewDir("x10-outside"), "outside.pem");
        File.Copy(Src("outside.pem"), outside);
        string selfName = (string)x10["self_der"]!;
        var actions = new Dictionary<string, Func<object>>(StringComparer.Ordinal)
        {
            ["import two.pem (two certificates)"] = () => store.Import(Src("two.pem")),
            ["import ca.pem again (already stored)"] = () => store.Import(Ca()),
            ["import self.der"] = () => store.Import(Src("self.der")),
            ["import self.cer (same certificate)"] = () => store.Import(Src("self.cer")),
            ["import note.txt"] = () => store.Import(Src("note.txt")),
            ["import fake.pem"] = () => store.Import(Src("fake.pem")),
            ["import huge.pem"] = () => store.Import(Src("huge.pem")),
            ["remove self"] = () => store.Remove(Path.Combine(store.Folder, selfName)),
            ["remove self again"] = () => store.Remove(Path.Combine(store.Folder, selfName)),
            ["remove a file outside"] = () => store.Remove(outside),
            ["windows on"] = () => { store.UseWindowsRoots = true; return true; },
            ["windows off"] = () => { store.UseWindowsRoots = false; return true; },
        };
        string Strip(string name) => name.Length > 16 && name[8] == '_' && name[15] == '_' ? name[16..] : name;
        List<string> Listing() => Directory.Exists(store.Folder)
            ? Directory.GetFiles(store.Folder, "*", SearchOption.AllDirectories)
                .Select(p => Path.GetRelativePath(store.Folder, p).Replace('\\', '/'))
                .Select(n => n.StartsWith("_removed/", StringComparison.Ordinal) ? "_removed/" + Strip(n["_removed/".Length..]) : n)
                .Order(StringComparer.Ordinal).ToList()
            : [];
        foreach (var step in x10["steps"]!.AsArray())
        {
            string what = (string)step!["step"]!;
            object? result = null;
            string code = SignCode(() => result = actions[what]());
            Eq((string)step["code"]!, code, what);
            if (step["stored"] is JsonArray stored)
            {
                var mine = ((IReadOnlyList<string>)result!).Select(Path.GetFileName).ToList();
                Eq(string.Join(",", Strings(stored)), string.Join(",", mine), what + " stored");
            }
            else if (step["stored"] is JsonValue one)
                Eq(Strip((string)one!), Strip(Path.GetFileName((string)result!)), what + " moved to");
            Eq(string.Join(",", Strings(step["files"])), string.Join(",", Listing()), what + " folder");
            Eq((bool)step["windows"]!, store.UseWindowsRoots, what + " Windows switch");
            Eq((int)step["job_roots"]!, store.Job()["Roots"]!.AsArray().Count, what + " job roots");
        }
        True(File.Exists(outside), "the file outside the store was moved");
        var info = _engine.TrustInspect(store.Job());
        var tk = x10["trust_info"]!["roots"]!.AsArray();
        var mineRoots = info["roots"]!.AsArray();
        Eq(tk.Count, mineRoots.Count, "trust-inspect roots");
        for (int i = 0; i < tk.Count; i++)
            foreach (var key in new[] { "sha256", "subject", "isCa", "selfSigned" })
                Eq(tk[i]![key]?.ToJsonString(), mineRoots[i]![key]?.ToJsonString(), $"trust-inspect root {i} {key}");
        Eq(0, (int)info["windowsRoots"]!, "Windows roots with the switch off");
    }

    // ------------------------------------------------------------------------------------------------ X11
    /// <summary>An engine that passes everything to the real one and lets X11 break the read-back, change the original
    /// after the signing, cancel during the read-back, and keep what was sent.</summary>
    private sealed class SignStandIn(IPdfWmEngine inner) : IPdfWmEngine
    {
        public Func<JsonObject, JsonObject>? BreakReadBack;
        public Action<JsonObject>? BreakReply;
        public Action<string>? AfterApply;
        public Action? DuringReadBack;
        public JsonObject? SentSign;
        public PdfFacts Inspect(string pdfPath) => inner.Inspect(pdfPath);
        public RenderedPage Render(string pdfPath, int page, int width, int height) => inner.Render(pdfPath, page, width, height);
        public JsonObject AnnotationPage(string pdfPath, int page, int offset = 0, int limit = 100) => inner.AnnotationPage(pdfPath, page, offset, limit);
        public JsonObject PageObjectBatch(string pdfPath, int page, int offset = 0, int limit = 100) => inner.PageObjectBatch(pdfPath, page, offset, limit);
        public IReadOnlyList<JsonObject> FormFields(string pdfPath, int pages) => inner.FormFields(pdfPath, pages);
        public JsonObject ReviewInspect(string pdfPath, JsonObject job) => inner.ReviewInspect(pdfPath, job);
        public JsonArray CertList(JsonObject sign) => inner.CertList(sign);
        public JsonObject TrustInspect(JsonObject? trust) => inner.TrustInspect(trust);
        public JsonObject SigInspect(string pdfPath, JsonObject? trust)
        {
            var r = inner.SigInspect(pdfPath, trust);
            DuringReadBack?.Invoke();
            return BreakReadBack is null ? r : BreakReadBack((JsonObject)r.DeepClone());
        }
        public JsonObject WmApply(string command, string original, string output, JsonObject payload,
            IReadOnlyDictionary<string, WmPicture>? pictures = null, CancellationToken cancel = default)
        {
            SentSign = payload["Sign"] as JsonObject;
            var r = inner.WmApply(command, original, output, payload, pictures, cancel);
            AfterApply?.Invoke(original);
            BreakReply?.Invoke(r);
            return r;
        }
    }

    /// <summary>X11: an output that exists, a cancel before and during the signing, a read-back with no / two signatures,
    /// MODIFIED_AFTER or another signer, an original changed after the engine wrote: the code, no output and no
    /// temporary file left, the original's SHA-256 unchanged (except where the test changed it). The password sent is
    /// cleared once the signing returns.</summary>
    private static void X11()
    {
        string pfx = Pfx("a6-rsa.pfx");
        string source = Ref43c2("src/text3.pdf");
        JsonObject Edit(JsonObject r, Action<JsonArray> change) { change(r["signatures"]!.AsArray()); return r; }
        var cases = new (string What, Func<JsonObject, JsonObject>? Break, bool Exists, bool CancelBefore, bool CancelDuring, bool Touch, string Code)[]
        {
            ("output exists", null, true, false, false, false, "DESTINATION_EXISTS"),
            ("cancel before", null, false, true, false, false, "CANCELLED"),
            ("cancel during the read-back", null, false, false, true, false, "CANCELLED"),
            ("read back: no signature", r => Edit(r, a => a.Clear()), false, false, false, false, "SIGN_NOT_SIGNED"),
            ("read back: two signatures", r => Edit(r, a => a.Add(a[0]!.DeepClone())), false, false, false, false, "SIGN_NOT_SIGNED"),
            ("read back: MODIFIED_AFTER", r => Edit(r, a => a[0]!["integrity"] = "MODIFIED_AFTER"), false, false, false, false, "SIGN_VERIFY_FAILED"),
            ("read back: BROKEN", r => Edit(r, a => a[0]!["integrity"] = "BROKEN"), false, false, false, false, "SIGN_VERIFY_FAILED"),
            ("read back: another signer", r => Edit(r, a => a[0]!["signer"]!["sha256"] = new string('0', 64)), false, false, false, false, "SIGN_VERIFY_FAILED"),
            ("original changed after the engine wrote", null, false, false, false, true, "SOURCE_CHANGED"),
        };
        foreach (var c in cases)
        {
            foreach (var corner in new string?[] { null, "bottom-right" })
            {
                string what = c.What + (corner is null ? " (invisible)" : " (text box)");
                string dir = NewDir("x11-" + Guid.NewGuid().ToString("N")[..8]);
                string original = Path.Combine(dir, "text3.pdf");
                File.Copy(source, original);
                string before = FileSha(original);
                string outDir = NewDir("x11-out-" + Guid.NewGuid().ToString("N")[..8]);
                string output = Path.Combine(outDir, "signed.pdf");
                if (c.Exists) File.WriteAllText(output, "already here");
                using var cts = new CancellationTokenSource();
                if (c.CancelBefore) cts.Cancel();
                var engine = new SignStandIn(_engine) { BreakReadBack = c.Break };
                if (c.CancelDuring) engine.DuringReadBack = cts.Cancel;
                if (c.Touch) engine.AfterApply = path => File.AppendAllText(path, "\n% changed\n");
                var signing = new Signing(engine, TestTrust());
                var signer = SignSigner.Pfx(pfx, Password("a6-rsa.pfx"));
                string code = "OK";
                try { SignNew(signing, original, output, signer, corner, "x11", cancel: cts.Token); }
                catch (WmException ex) { code = ex.Code; }
                catch (OperationCanceledException) { code = "CANCELLED"; }
                Eq(c.Code, code, what);
                var left = Directory.GetFiles(outDir).Select(Path.GetFileName).ToList();
                Eq(c.Exists ? "signed.pdf" : "", string.Join(",", left), what + ": files in the output folder");
                if (c.Exists) Eq("already here", File.ReadAllText(output), what + ": the existing file was changed");
                if (!c.Touch) Eq(before, FileSha(original), what + ": the original changed");
                if (engine.SentSign is not null) Eq(0, engine.SentSign.Count, what + ": the Sign payload (password) was not cleared");
            }
        }
        // stricter than the Tk version: a receipt and a read-back that both lack the signer's SHA-256 are not a match
        {
            string dir = NewDir("x11-nosha-" + Guid.NewGuid().ToString("N")[..8]);
            string original = Path.Combine(dir, "text3.pdf");
            File.Copy(source, original);
            string outDir = NewDir("x11-nosha-out-" + Guid.NewGuid().ToString("N")[..8]);
            var engine = new SignStandIn(_engine)
            {
                BreakReply = r => (r["receipt"]?["signer"] as JsonObject)?.Remove("sha256"),
                BreakReadBack = r => Edit(r, a => (a[0]!["signer"] as JsonObject)?.Remove("sha256")),
            };
            string code = SignCode(() => SignNew(new Signing(engine, TestTrust()), original, Path.Combine(outDir, "signed.pdf"),
                SignSigner.Pfx(pfx, Password("a6-rsa.pfx")), null));
            Eq("SIGN_VERIFY_FAILED", code, "no signer SHA-256 in the receipt or the read-back");
            Eq(0, Directory.GetFiles(outDir).Length, "no signer SHA-256: files left");
        }
    }

    // ------------------------------------------------------------------------------------------------ XP6
    /// <summary>XP6 (spec 6.3): sign a 32-page PDF with a text box and read it back, median of 5 after one warm-up run:
    /// at most 1.2 x the Tk version's median (same computer, same engine).</summary>
    private static void XP6()
    {
        var perf = Ans83("perf").AsObject();
        string original = Path.Combine(NewDir("xp6"), "perf32.pdf");
        File.Copy(Ref43c2((string)perf["pdf"]!), original);
        var signing = new Signing(_engine, TestTrust());
        string outDir = NewDir("xp6-out");
        var times = new List<double>();
        for (int n = 0; n <= 5; n++)
        {
            var signer = SignSigner.Pfx(Pfx("a6-rsa.pfx"), Password("a6-rsa.pfx"));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            SignNew(signing, original, Path.Combine(outDir, $"{n}.pdf"), signer, "bottom-right", "perf");
            if (n > 0) times.Add(sw.Elapsed.TotalSeconds);
        }
        double median = times.Order().ElementAt(times.Count / 2), tk = Num(perf["leaf_median_s"]!);          // S6.83i2: Leaf's own time on this computer
        Measurements["xp6_sign_32_pages_median_s"] = Math.Round(median, 4);
        Measurements["xp6_tk_median_s"] = Math.Round(tk, 4);
        True(tk > 0, "the answer's time is not positive; measure again");
        True(median <= tk * SignSlowerLimit, $"signing 32 pages takes {median:0.000} s; the answer {tk:0.000} s (limit x{SignSlowerLimit})");
    }
}
