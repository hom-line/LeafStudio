using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Collection.Tests;

/// <summary>S6.83i2: the new answers of W5-W10, X7-X10 and XP6. The engine repo's fixtures and the Tk answers made from
/// them are gone with the old environment, so the user chose (2026-12-25) to make new test files
/// (<see cref="MakeS83i2"/>) and keep what Leaf does with them now as the answer. The inputs (objects, texts, values,
/// cases) stay the Tk reference's; only what came out is Leaf's. --freeze-s83i2 &lt;folder&gt; writes
/// &lt;folder&gt;/answers.json and &lt;folder&gt;/pdf; the result is kept in tests/fixtures/s83i2.</summary>
internal static partial class Program
{
    private static string _s83 = "";          // tests/fixtures/s83i2 (or the folder being frozen)
    private static JsonObject? _ans83;

    private static void LoadS83i2(string? freeze)
    {
        string root = freeze is not null ? Path.GetFullPath(freeze) : Path.Combine(_repo, "tests", "fixtures", "s83i2");
        if (!Directory.Exists(Path.Combine(root, "src"))) return;
        _s83 = root;
        string answers = Path.Combine(root, "answers.json");
        _ans83 = freeze is not null ? [] : File.Exists(answers) ? JsonNode.Parse(File.ReadAllText(answers))!.AsObject() : null;
    }

    /// <summary>A section of the new answers (S6.83i2), or NOT_RUN when they are not there.</summary>
    private static JsonNode Ans83(string key) =>
        _ans83?[key] ?? throw new OldEnvironment("S6.83i2 answers: tests/fixtures/s83i2/answers.json has no " + key);

    private static string AnswerPdf(string name) => Path.Combine(_s83, "pdf", name);

    private static JsonObject Pick(JsonNode node, params string[] keys) =>
        new(keys.Select(k => new KeyValuePair<string, JsonNode?>(k, node[k]?.DeepClone())));

    private static void FreezeS83i2()
    {
        var a = _ans83!;
        Directory.CreateDirectory(Path.Combine(_s83, "pdf"));
        a["about"] = "S6.83i2 answers: what Leaf did with the S6.83i2 test files on " + DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            + "; inputs from the Tk references s43b / s43c2 (Collection.Tests --freeze-s83i2)";
        a["w5"] = FreezeW5();
        a["w6"] = FreezeW6();
        a["w7"] = FreezeW7();
        a["w8"] = FreezeW8();
        a["w9"] = FreezeW9();
        a["w10"] = FreezeW10();
        a["x7"] = FreezeX7();
        a["x8"] = FreezeX8();
        a["x9"] = FreezeX9();
        a["x10"] = FreezeX10();
        a["perf"] = FreezeXp6();
        File.WriteAllText(Path.Combine(_s83, "answers.json"), a.ToJsonString(new JsonSerializerOptions
        {
            WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }) + "\n");
        Console.WriteLine("S6.83i2 answers written: " + Path.Combine(_s83, "answers.json"));
    }

    private static JsonNode FreezeW5()
    {
        var tk = _json43b["w5"]!;
        string src = Fixture43b("gen-a5-source.pdf");
        string output = Path.Combine(Path.GetDirectoryName(src)!, "out.pdf");
        var rec = new RecordingEngine(_engine);
        var report = PdfTools.WriteNew(src, output, tmp => new PdfTools(rec).SaveAnnotations(src, tmp, ByPage43b(tk["objects"]!), "Tester"));
        File.Copy(output, AnswerPdf("w5.pdf"), true);
        var sent = rec.Sent[0];
        return new JsonObject
        {
            ["fixture"] = "gen-a5-source.pdf", ["sha256"] = FileSha(src), ["objects"] = tk["objects"]!.DeepClone(),
            ["report"] = Pick(report, "annotations", "pictures"),
            ["sent"] = new JsonArray(new JsonObject
            {
                ["command"] = sent.Command, ["payload"] = sent.Payload.DeepClone(),
                ["pictures"] = new JsonObject((sent.Pictures ?? new Dictionary<string, WmPicture>()).Keys.Order().Select(k => new KeyValuePair<string, JsonNode?>(k, new JsonObject()))),
            }),
            ["output"] = "w5.pdf", ["pages"] = _engine.Inspect(output).PageSizes.Count,
        };
    }

    private static JsonNode FreezeW6()
    {
        var tk = _json43b["w6"]!;
        string listed = Fixture43b("gen-review-thread.pdf");
        var tools = new PdfTools(_engine);
        var doc = tools.ReviewAll(listed);
        string[] keys = ["Name", "Page", "Subtype", "Author", "Contents", "Parent", "State", "StateModel"];
        var rows = new JsonArray(doc["Annotations"]!.AsArray().Select(r => (JsonNode)Pick(r!, keys)).ToArray());
        string author = (string)tk["authorFilter"]!;
        string src = Path.Combine(NewDir("w6f-" + Guid.NewGuid().ToString("N")[..8]), "thread.pdf");
        File.Copy(AnswerPdf("w5.pdf"), src);
        string root = (string)tk["root"]!;
        var names = tools.ReviewAll(src)["Annotations"]!.AsArray().Select(r => (string?)r!["Name"]).ToList();
        if (!names.Contains(root)) throw new InvalidOperationException($"W6: {root} is not in the W5 answer ({string.Join(", ", names)})");
        var replies = new JsonArray();
        int i = 0;
        foreach (var r in tk["replies"]!.AsArray())
        {
            var rec = new RecordingEngine(_engine);
            string? state = (string?)r!["state"];
            string output = Path.Combine(Path.GetDirectoryName(src)!, $"reply-{i++}.pdf");
            var report = PdfTools.WriteNew(src, output, tmp => new PdfTools(rec).ReviewReply(src, tmp, root, (int)tk["rootPage"]!, (string)r["text"]!, "Tester", state));
            replies.Add(new JsonObject
            {
                ["text"] = (string)r["text"]!, ["state"] = state, ["report"] = Pick(report, "replies"),
                ["sent"] = new JsonArray(new JsonObject { ["command"] = rec.Sent[0].Command, ["payload"] = rec.Sent[0].Payload.DeepClone() }),
            });
        }
        return new JsonObject
        {
            ["fixture"] = "gen-review-thread.pdf", ["sha256"] = FileSha(listed), ["rows"] = rows, ["total"] = (int?)doc["Total"],
            ["authorFilter"] = author, ["authorFilterTotal"] = (int?)tools.ReviewList(listed, author: author)["Total"],
            ["replySource"] = "w5.pdf", ["root"] = root, ["rootPage"] = (int)tk["rootPage"]!, ["replies"] = replies,
        };
    }

    private static JsonNode FreezeW7()
    {
        var tk = _json43b["w7"]!;
        string src = Fixture43b("gen-a5b-form.pdf", asName: "表單.pdf");
        var rec = new RecordingEngine(_engine);
        var tools = new PdfTools(rec);
        var rows = tools.FormWidgets(src);
        var byName = rows.ToDictionary(r => r.Name);
        var changes = tk["changes"]!.AsArray().Select(c => PdfTools.FormChangeFor(byName[(string)c!["name"]!], (string)c["value"]!)).ToList();
        string output = Path.Combine(Path.GetDirectoryName(src)!, "表單_填寫.pdf");
        var report = PdfTools.WriteNew(src, output, tmp => tools.FormFill(src, tmp, changes));
        return new JsonObject
        {
            ["fixture"] = "gen-a5b-form.pdf", ["sha256"] = FileSha(src), ["rows"] = FormRowsJson(rows),
            ["changes"] = new JsonArray(changes.Select(c => (JsonNode)new JsonObject
            {
                ["name"] = c.Name, ["page"] = c.Page, ["index"] = c.Index, ["expected"] = c.Expected, ["value"] = c.Value,
            }).ToArray()),
            ["sent"] = new JsonArray(new JsonObject { ["command"] = rec.Sent[0].Command, ["payload"] = rec.Sent[0].Payload.DeepClone() }),
            ["after"] = new JsonArray(tools.FormWidgets(output).Select(r => (JsonNode)new JsonObject { ["name"] = r.Name, ["value"] = r.Value }).ToArray()),
            ["report"] = Pick(report, "fields"),
        };
    }

    private static JsonNode FreezeW8()
    {
        var tools = new PdfTools(_engine);
        var cases = new JsonArray();
        foreach (var c in _json43b["w8"]!.AsArray())
        {
            string fixture = (string)c!["fixture"]!;
            string src = Fixture43b(fixture);
            JsonNode? rowsJson = null;
            string code = WmCode(() =>
            {
                var rows = tools.FormWidgets(src).ToDictionary(r => r.Name);
                rowsJson = FormRowsJson(rows.Values.ToList());
                var changes = c["values"]!.AsObject().Select(kv => PdfTools.FormChangeFor(rows[kv.Key], (string)kv.Value!)).ToList();
                PdfTools.WriteNew(src, Path.Combine(Path.GetDirectoryName(src)!, "out.pdf"), tmp => tools.FormFill(src, tmp, changes));
            });
            var o = new JsonObject { ["fixture"] = fixture, ["sha256"] = FileSha(src), ["values"] = c["values"]!.DeepClone(), ["code"] = code };
            if (rowsJson is not null) o["rows"] = rowsJson;
            cases.Add(o);
        }
        return cases;
    }

    private static JsonNode TextRowsJson(IReadOnlyList<TextObjectRow> rows) => new JsonArray(rows.Select(r => (JsonNode)new JsonObject
    {
        ["index"] = r.Index, ["text"] = r.Text, ["font"] = r.Font,
        ["bounds"] = new JsonArray(r.Bounds.Select(b => (JsonNode)JsonValue.Create(b)!).ToArray()), ["editable"] = r.Editable,
    }).ToArray());

    private static JsonNode FreezeW9()
    {
        var tk = _json43b["w9"]!;
        string src = Fixture43b("gen-a5d-courier.pdf", asName: "原稿.pdf");
        var rec = new RecordingEngine(_engine);
        var tools = new PdfTools(rec);
        var objects = TextRowsJson(tools.TextObjects(src, 0));
        string output = Path.Combine(Path.GetDirectoryName(src)!, "原稿_修改.pdf");
        PdfTools.WriteNew(src, output, tmp => tools.TextEdit(src, tmp, 0, 0, "HELLO COURIER", "HELLO DSP 2026"));
        var refusals = new JsonArray();
        foreach (var c in tk["refusals"]!.AsArray())
        {
            string fixture = (string)c!["fixture"]!;
            string s = Fixture43b(fixture);
            string code = WmCode(() => PdfTools.WriteNew(s, Path.Combine(Path.GetDirectoryName(s)!, "out.pdf"), tmp => tools.TextEdit(s, tmp, 0, 0, (string)c["expected"]!, (string)c["replacement"]!)));
            refusals.Add(new JsonObject { ["fixture"] = fixture, ["sha256"] = FileSha(s), ["expected"] = (string)c["expected"]!, ["replacement"] = (string)c["replacement"]!, ["code"] = code });
        }
        return new JsonObject
        {
            ["fixture"] = "gen-a5d-courier.pdf", ["sha256"] = FileSha(src), ["objects"] = objects,
            ["sent"] = new JsonArray(new JsonObject { ["command"] = rec.Sent[0].Command, ["payload"] = rec.Sent[0].Payload.DeepClone() }),
            ["after"] = TextRowsJson(tools.TextObjects(output, 0)), ["refusals"] = refusals,
        };
    }

    private static JsonNode FreezeW10()
    {
        var tools = new PdfTools(_engine);
        var cases = new JsonArray();
        foreach (var c in _json43b["w10"]!.AsArray())
        {
            string fixture = (string)c!["fixture"]!;
            string src = Fixture43b(fixture);
            string code = "OK", detail = "";
            try
            {
                PdfTools.WriteNew(src, Path.Combine(Path.GetDirectoryName(src)!, "out.pdf"), tmp => tools.SaveAnnotations(src, tmp,
                    new Dictionary<int, IReadOnlyList<PageObject>> { [0] = [new PageObject(Guid.NewGuid().ToString("N"), "p", "shape", "rect", X: .5, Y: .5, W: .1, H: .1)] }));
            }
            catch (WmException ex) { code = ex.Code; detail = ex.Detail; }
            string tkDetail = (string?)c["detail"] ?? "";
            cases.Add(new JsonObject { ["fixture"] = fixture, ["sha256"] = FileSha(src), ["code"] = code, ["detail"] = tkDetail.Length > 0 && detail.Contains(tkDetail, StringComparison.Ordinal) ? tkDetail : "" });
        }
        return cases;
    }

    private static JsonNode FreezeX7()
    {
        var tk = _json43c2["x7"]!;
        string original = Path.Combine(NewDir("x7f-src"), "text3.pdf");
        File.Copy(Ref43c2((string)tk["source"]!), original);
        var signing = new Signing(_engine, TestTrust());
        string outDir = NewDir("x7f-out");
        var cases = new JsonArray();
        foreach (var c in tk["cases"]!.AsArray())
        {
            string pfx = (string)c!["pfx"]!, corner = (string?)c["corner"] ?? "";
            var signer = SignSigner.Pfx(Pfx(pfx), Password(pfx));
            var certs = signing.CertList(signer);
            string file = (string)c["file"]!;
            string output = Path.Combine(outDir, Path.GetFileName(file));
            var report = SignNew(signing, original, output, signer, corner.Length > 0 ? corner : null, (string)c["reason"]!, (string)c["location"]!);
            signer.ClearPassword();
            File.Copy(output, AnswerPdf(Path.GetFileName(file)), true);
            cases.Add(new JsonObject
            {
                ["pfx"] = pfx, ["corner"] = c["corner"]?.DeepClone(), ["reason"] = (string)c["reason"]!, ["location"] = (string)c["location"]!, ["file"] = file,
                ["certs"] = new JsonArray(certs.Select(r => (JsonNode)Pick(r, "subject", "issuer", "thumbprint", "sha256", "hasPrivateKey", "notAfter")).ToArray()),
                ["readBack"] = new JsonArray(new JsonObject { ["trust"] = (string?)report["readBack"]![0]!["trust"] }),
                ["signer"] = new JsonObject { ["sha256"] = (string)report["signer"]!["sha256"]! },
                ["rect"] = report["rect"]?.DeepClone(),
            });
        }
        return new JsonObject { ["source"] = (string)tk["source"]!, ["source_sha256"] = FileSha(original), ["cases"] = cases };
    }

    private static JsonNode FreezeX8()
    {
        var signing = new Signing(_engine, TestTrust());
        string big = Path.Combine(NewDir("x8f-big"), "big.pfx");
        File.WriteAllBytes(big, [0x30, .. new byte[64 * 1024]]);
        var cases = new JsonArray();
        foreach (var c in _json43c2["x8"]!.AsArray())
        {
            var s = c!["signer"]!.AsObject();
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
            string original = Path.Combine(NewDir("x8f-" + Guid.NewGuid().ToString("N")[..8]), (string)c["pdf"]!);
            File.Copy(Ref43c2("src/" + (string)c["pdf"]!), original);
            string code = SignCode(() => SignNew(signing, original, Path.Combine(NewDir("x8f-out-" + Guid.NewGuid().ToString("N")[..8]), "signed.pdf"), signer, (string?)c["corner"], (string)c["reason"]!));
            var o = (JsonObject)c.DeepClone();
            o["code"] = code;
            cases.Add(o);
        }
        return cases;
    }

    private static JsonNode FreezeX9()
    {
        var trust = TestTrust();
        var files = new JsonArray();
        foreach (var f in _json43c2["x9"]!.AsArray())
        {
            string file = (string)f!["file"]!;
            var result = _engine.SigInspect(Ref43c2(file), trust.Job());
            var rows = Signatures.Rows(result);
            var sigs = (result["signatures"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            var (total, valid) = Signatures.Summary(result);
            files.Add(new JsonObject
            {
                ["file"] = file,
                ["rows"] = new JsonArray(rows.Select(r => (JsonNode)new JsonArray(
                    new[] { r.Number.ToString(System.Globalization.CultureInfo.InvariantCulture), r.Field, r.Signer, r.Time, r.Integrity, r.Trust, r.Revocation, r.Timestamp }
                        .Select(v => (JsonNode)JsonValue.Create(v)!).ToArray())).ToArray()),
                ["details"] = new JsonArray(sigs.Select(s => (JsonNode)new JsonArray(Signatures.Detail(s).Select(v => (JsonNode)JsonValue.Create(v)!).ToArray())).ToArray()),
                ["total"] = total, ["valid"] = valid, ["unsignedFields"] = (int?)result["unsignedFields"] ?? 0,
            });
        }
        return files;
    }

    private static JsonNode FreezeX10()
    {
        var tk = _json43c2["x10"]!;
        string Src(string name) => Ref43c2("src/" + name);
        var store = new TrustStore(Path.Combine(NewDir("x10f"), "trust"));
        string outside = Path.Combine(NewDir("x10f-outside"), "outside.pem");
        File.Copy(Src("outside.pem"), outside);
        string? selfName = null;
        var steps = new JsonArray();
        foreach (var step in tk["steps"]!.AsArray())
        {
            string what = (string)step!["step"]!;
            object? result = null;
            Func<object> act = what switch
            {
                "import two.pem (two certificates)" => () => store.Import(Src("two.pem")),
                "import ca.pem again (already stored)" => () => store.Import(Ca()),
                "import self.der" => () => store.Import(Src("self.der")),
                "import self.cer (same certificate)" => () => store.Import(Src("self.cer")),
                "import note.txt" => () => store.Import(Src("note.txt")),
                "import fake.pem" => () => store.Import(Src("fake.pem")),
                "import huge.pem" => () => store.Import(Src("huge.pem")),
                "remove self" or "remove self again" => () => store.Remove(Path.Combine(store.Folder, selfName!)),
                "remove a file outside" => () => store.Remove(outside),
                "windows on" => () => { store.UseWindowsRoots = true; return true; },
                "windows off" => () => { store.UseWindowsRoots = false; return true; },
                _ => throw new InvalidOperationException("X10 step " + what),
            };
            string code = SignCode(() => result = act());
            var o = new JsonObject { ["step"] = what, ["code"] = code };
            if (what == "import self.der" && result is IReadOnlyList<string> stored1) selfName = Path.GetFileName(stored1[0]);
            if (result is IReadOnlyList<string> stored) o["stored"] = new JsonArray(stored.Select(p => (JsonNode)JsonValue.Create(Path.GetFileName(p))!).ToArray());
            else if (result is string moved) o["stored"] = Path.GetFileName(moved);
            o["files"] = new JsonArray(X10Listing(store).Select(n => (JsonNode)JsonValue.Create(n)!).ToArray());
            o["windows"] = store.UseWindowsRoots;
            o["job_roots"] = store.Job()["Roots"]!.AsArray().Count;
            steps.Add(o);
        }
        var info = _engine.TrustInspect(store.Job());
        return new JsonObject
        {
            ["self_der"] = selfName, ["steps"] = steps,
            ["trust_info"] = new JsonObject { ["roots"] = new JsonArray(info["roots"]!.AsArray().Select(r => (JsonNode)Pick(r!, "sha256", "subject", "isCa", "selfSigned")).ToArray()) },
        };
    }

    private static string X10Strip(string name) => name.Length > 16 && name[8] == '_' && name[15] == '_' ? name[16..] : name;

    private static List<string> X10Listing(TrustStore store) => Directory.Exists(store.Folder)
        ? Directory.GetFiles(store.Folder, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(store.Folder, p).Replace('\\', '/'))
            .Select(n => n.StartsWith("_removed/", StringComparison.Ordinal) ? "_removed/" + X10Strip(n["_removed/".Length..]) : n)
            .Order(StringComparer.Ordinal).ToList()
        : [];

    private static JsonNode FreezeXp6()
    {
        var tk = _json43c2["perf"]!;
        string original = Path.Combine(NewDir("xp6f"), "perf32.pdf");
        File.Copy(Ref43c2((string)tk["pdf"]!), original);
        var signing = new Signing(_engine, TestTrust());
        string outDir = NewDir("xp6f-out");
        var times = new List<double>();
        for (int n = 0; n <= 5; n++)
        {
            var signer = SignSigner.Pfx(Pfx("a6-rsa.pfx"), Password("a6-rsa.pfx"));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            SignNew(signing, original, Path.Combine(outDir, $"{n}.pdf"), signer, "bottom-right", "perf");
            if (n > 0) times.Add(Math.Round(sw.Elapsed.TotalSeconds, 4));
        }
        return new JsonObject
        {
            ["pdf"] = (string)tk["pdf"]!, ["runs"] = new JsonArray(times.Select(t => (JsonNode)JsonValue.Create(t)!).ToArray()),
            ["leaf_median_s"] = times.Order().ElementAt(times.Count / 2),
        };
    }
}
