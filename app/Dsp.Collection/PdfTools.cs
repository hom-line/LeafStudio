using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Collection;

/// <summary>wm.WmError: <see cref="Code"/> is the engine's or DSP's code, <see cref="Detail"/> the engine's issue codes.
/// The message is the Tk version's (Traditional Chinese); <see cref="Text"/> gives it in either language.</summary>
public sealed class WmException(string code, string detail = "") : Exception(WmMessages.Error(code, detail ?? ""))
{
    public string Code { get; } = code;
    public string Detail { get; } = detail ?? "";
    public string Text(string lang) => WmMessages.Error(Code, Detail, lang);
}

/// <summary>One object that must not become a PDF annotation: page index, object id, wm_plan.REFUSED key.</summary>
public sealed record WmRefusal(int Page, string ObjectId, string Why);

/// <summary>wm.WmRefused: objects that must not become PDF annotations (nothing was written).</summary>
public sealed class WmRefusedException(IReadOnlyList<WmRefusal> refused) : Exception(WmMessages.Refused(refused.Select(r => r.Why)))
{
    public IReadOnlyList<WmRefusal> Refused { get; } = refused;
    public string Text(string lang) => WmMessages.Refused(Refused.Select(r => r.Why), lang);
}

/// <summary>A form field for the fill panel (wm.form_widgets): one row per field; a radio group lists its buttons in
/// <see cref="Widgets"/>; <see cref="Fillable"/> / <see cref="Reason"/> are DSP's pre-check (the engine still checks
/// actions, fonts and values).</summary>
public sealed record FormRow(string Name, string Kind, string Value, int Page, int Index, IReadOnlyList<string> Options,
    IReadOnlyList<FormWidget> Widgets, bool Fillable, string Reason);
public sealed record FormWidget(int Page, int Index, string Export);
/// <summary>wm.form_change: the engine entry that sets field <see cref="Name"/> (widget <see cref="Page"/> /
/// <see cref="Index"/>, which must still read <see cref="Expected"/>) to <see cref="Value"/>.</summary>
public sealed record FormChange(string Name, int Page, int Index, string Expected, string Value);
/// <summary>A text object of a page (wm.text_objects); <see cref="Editable"/>: standard Courier, printable ASCII,
/// not cut at the 256-character preview (DSP's pre-check; the engine decides).</summary>
public sealed record TextObjectRow(int Index, string Text, string Font, IReadOnlyList<double> Bounds, bool Editable);

/// <summary>S4.3b (S4_3B_PDF_TOOLS_SPEC 3): dsp_core.wm, a PDF modified as a NEW file through the engine's WM commands;
/// the original is never written. Every write: the engine works on a copy, the new file is an incremental revision
/// (it starts with the original bytes), it is read back, and the original keeps its SHA-256. Callers write through
/// <see cref="WriteNew"/> (temporary name, renamed only after the read-back passed).
/// Reports (S4_3B 7) keep hashes, paths, counts and field names only, never the values typed into a form or text.
/// app/Collection.Tests W1-W10 compare with tools/s43b_reference.py.</summary>
public sealed class PdfTools(IPdfWmEngine engine)
{
    public const int TextEditMax = 256, TextObjectCap = 2000, FormFillMax = 100, FormValueMax = 1024;
    public const string DefaultAuthor = "DuplexScanPDF";
    /// <summary>The Review states a reply may set (wm.review_reply's docstring; the engine's StateModel "Review").</summary>
    public static readonly IReadOnlySet<string> ReviewStates = new HashSet<string>(StringComparer.Ordinal) { "Accepted", "Rejected", "Cancelled", "Completed", "None" };
    private static readonly Dictionary<int, string> FormKinds = new()
    {
        [1] = "Button", [2] = "CheckBox", [3] = "RadioButton", [4] = "ComboBox", [5] = "ListBox", [6] = "Text", [7] = "Signature",
    };
    private const int FfReadOnly = 1, FfTextRefused = (1 << 13) | (1 << 20) | (1 << 25), FfMulti = 1 << 21;

    public IPdfWmEngine Engine { get; } = engine;

    private T Call<T>(Func<T> f)
    {
        try { return f(); }
        catch (EngineException ex) { throw new WmException(ex.Code, ex.Detail); }
    }

    private static string Sha(string path) => SafeFilesProxy.Sha256(path);

    private static void RemovedOnFailure(string output, Action body)
    {
        try { body(); }
        catch
        {
            try { File.Delete(output); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            throw;
        }
    }

    // ------------------------------------------------------------------------------------------------ document
    /// <summary>wm.document_source: the single, unchanged PDF behind the open document, else WmException
    /// (WM_NO_DOCUMENT, WM_NOT_SINGLE_PDF, WM_PAGES_CHANGED, WM_PAGES_TRANSFORMED). Deleted pages at the end are
    /// caught later by the page count (expectedPages). Unlike the Tk version (which tests page_rotation % 4 on degrees
    /// and so lets a page turned by 180 degrees through), any page rotation is refused (S4_3B acceptance report).</summary>
    public static string DocumentSource(IReadOnlyList<PageItem> pages)
    {
        if (pages.Count == 0) throw new WmException("WM_NO_DOCUMENT");
        if (pages.Any(p => p.Kind != "pdf") || pages.Select(p => Path.GetFullPath(p.Path)).Distinct(StringComparer.OrdinalIgnoreCase).Count() != 1)
            throw new WmException("WM_NOT_SINGLE_PDF");
        if (!pages.Select(p => p.PdfPage).SequenceEqual(Enumerable.Range(0, pages.Count))) throw new WmException("WM_PAGES_CHANGED");
        if (pages.Any(p => p.PageRotation % 360 != 0 || p.MirrorH || p.MirrorV)) throw new WmException("WM_PAGES_TRANSFORMED");
        return pages[0].Path;
    }

    /// <summary>The code <see cref="DocumentSource"/> would throw, or null when the document can be used.</summary>
    public static string? DocumentProblem(IReadOnlyList<PageItem> pages)
    {
        try { DocumentSource(pages); return null; }
        catch (WmException ex) { return ex.Code; }
    }

    /// <summary>wm.write_new: <paramref name="write"/> writes to a temporary name in the output's folder and returns its
    /// report; the file is renamed to <paramref name="output"/> only afterwards and never replaces a file. On any failure
    /// neither the temporary file nor <paramref name="output"/> is left. The report gets output / outputSha256.</summary>
    public static JsonObject WriteNew(string original, string output, Func<string, JsonObject> write)
    {
        string src = Path.GetFullPath(original), dst = Path.GetFullPath(output);
        if (!string.Equals(Path.GetExtension(dst), ".pdf", StringComparison.OrdinalIgnoreCase)) throw new WmException("WM_OUTPUT_NOT_PDF");
        if (string.Equals(src, dst, StringComparison.OrdinalIgnoreCase)) throw new WmException("WM_OUTPUT_IS_ORIGINAL");
        if (File.Exists(dst)) throw new WmException("DESTINATION_EXISTS");
        string stem = Path.GetFileNameWithoutExtension(dst);
        string temp = Path.Combine(Path.GetDirectoryName(dst)!, "." + (stem.Length > 80 ? stem[..80] : stem) + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp.pdf");
        try
        {
            var report = write(temp);
            string digest = Sha(temp);
            if ((string?)report["outputSha256"] is { Length: > 0 } said && said != digest) throw new WmException("OUTPUT_CHANGED");
            try { File.Move(temp, dst, overwrite: false); }
            catch (IOException) when (File.Exists(dst)) { throw new WmException("DESTINATION_EXISTS"); }
            report["output"] = dst;
            report["outputSha256"] = digest;
            return report;
        }
        finally
        {
            if (File.Exists(temp)) try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>wm.save_report: the report as JSON in <paramref name="folder"/> (default %APPDATA%\DuplexScanPDF\wm_reports),
    /// a new file named by the time; returns its path.</summary>
    public static string SaveReport(JsonObject report, string? folder = null)
    {
        folder ??= Path.Combine(DataFolders.Roaming(DataFolders.AppData()), "wm_reports");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, DateTime.Now.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6] + ".json");
        bool ok = false;
        try
        {
            using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(f, report, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            ok = true;
            return path;
        }
        finally
        {
            // a half-written report (created by this call: CreateNew) is not left behind
            if (!ok && File.Exists(path)) try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    private JsonObject Apply(string command, string original, string output, JsonObject payload,
        IReadOnlyDictionary<string, WmPicture>? pictures, CancellationToken cancel) =>
        Call(() => Engine.WmApply(command, original, output, payload, pictures, cancel));

    private static JsonObject Report(string command, string original, string before, string after, string output, JsonObject reply) => new()
    {
        ["command"] = command, ["original"] = original, ["originalSha256Before"] = before, ["originalSha256After"] = after,
        ["output"] = output, ["outputSha256"] = ((string?)reply["sha256"] ?? "").ToUpperInvariant(),
    };

    // ------------------------------------------------------------------------------------------------ annotations
    /// <summary>wm.plan_annotations: -> (changes, pictures, page sizes). Raises WmRefusedException when any object must
    /// not become an annotation (nothing is written then).</summary>
    public (JsonArray Changes, Dictionary<string, WmPicture> Pictures, PdfFacts Facts) PlanAnnotations(string original,
        IReadOnlyDictionary<int, IReadOnlyList<PageObject>> objectsByPage, string author = DefaultAuthor, int? expectedPages = null)
    {
        var facts = Call(() => Engine.Inspect(original));
        if (facts.NeedsPassword) throw new WmException("PDF_LOAD_ERROR_4");
        if (facts.Encrypted) throw new WmException("SOURCE_ENCRYPTED");
        var sizes = facts.PageSizes;
        if (expectedPages is { } n && n != sizes.Count) throw new WmException("WM_PAGES_CHANGED");
        var changes = new JsonArray();
        var pictures = new Dictionary<string, WmPicture>(StringComparer.Ordinal);
        var refused = new List<WmRefusal>();
        foreach (var (page, objects) in objectsByPage.OrderBy(kv => kv.Key))
        {
            if (objects.Count == 0) continue;
            if (page < 0 || page >= sizes.Count) throw new WmException("ANNOT_PAGE_INDEX");
            // DocumentModel already refuses these; a caller passing objects of its own gets the same check (NaN passes Math.Clamp)
            if (objects.Any(o => !o.HasFiniteNumbers())) throw new WmException("BAD_ARGUMENT", "object");
            var size = sizes[page];
            if (!WmPlan.PageSupported(size)) { refused.AddRange(objects.Select(a => new WmRefusal(page, a.Id, "rotated-page"))); continue; }
            var made = WmPlan.AnnotationChanges(objects, page, size.Width, size.Height, author);
            foreach (var c in made.Changes) changes.Add(c!.DeepClone());
            foreach (var (k, v) in made.Pictures) pictures[k] = v;
            refused.AddRange(made.Refused.Select(r => new WmRefusal(page, r.Id, r.Why)));
        }
        if (refused.Count > 0) throw new WmRefusedException(refused);
        return (changes, pictures, facts);
    }

    /// <summary>wm.save_annotations: DSP objects into the new PDF <paramref name="output"/> (must not exist) as real PDF
    /// annotations (review-apply), read back with ann-inspect (same id, type and content, owned by DSP, with a hash).</summary>
    public JsonObject SaveAnnotations(string original, string output, IReadOnlyDictionary<int, IReadOnlyList<PageObject>> objectsByPage,
        string author = DefaultAuthor, int? expectedPages = null, CancellationToken cancel = default)
    {
        string before = Sha(original);
        var (changes, pictures, _) = PlanAnnotations(original, objectsByPage, author, expectedPages);
        if (changes.Count == 0) throw new WmException("WM_NOTHING_TO_WRITE");
        var reply = Apply("review-apply", original, output, new JsonObject { ["Review"] = new JsonObject { ["Action"] = "Apply", ["Changes"] = changes } }, pictures, cancel);
        JsonArray rows = [];
        RemovedOnFailure(output, () => { cancel.ThrowIfCancellationRequested(); rows = ReadbackAnnotations(output, changes); });
        string after = Sha(original);
        if (after != before) throw new WmException("SOURCE_CHANGED");
        var report = Report("review-apply", original, before, after, output, reply);
        report["annotations"] = changes.Count;
        report["pictures"] = pictures.Count;
        report["readBack"] = rows;
        return report;
    }

    private JsonArray ReadbackAnnotations(string output, JsonArray changes)
    {
        var want = new SortedDictionary<int, Dictionary<string, JsonObject>>();
        foreach (var c in changes)
        {
            var s = c!["Spec"]!.AsObject();
            int page = (int)s["Page"]!;
            if (!want.TryGetValue(page, out var d)) want[page] = d = new(StringComparer.Ordinal);
            d[(string)s["Id"]!] = s;
        }
        var rows = new JsonArray();
        foreach (var (page, specs) in want)
        {
            var found = new Dictionary<string, JsonObject>(StringComparer.Ordinal);
            int offset = 0;
            while (true)
            {
                var ins = Call(() => Engine.AnnotationPage(output, page, offset));
                var entries = ins["Entries"] as JsonArray ?? [];
                foreach (var e in entries.OfType<JsonObject>())
                    if ((string?)e["Definition"]?["Id"] is { } id && specs.ContainsKey(id)) found[id] = e;
                offset += entries.Count;
                if (entries.Count == 0 || offset >= ((int?)ins["Total"] ?? 0)) break;
            }
            foreach (var (sid, s) in specs)
            {
                found.TryGetValue(sid, out var e);
                bool ok = e is not null && (string?)e["Status"] == "OWNED_CONTROLLED_EDIT" && (string?)e["Subtype"] == (string?)s["Subtype"]
                    && ((string?)e["Content"] ?? "") == (string?)s["Content"] && !string.IsNullOrEmpty((string?)e["Hash"]);
                rows.Add(new JsonObject { ["page"] = page, ["id"] = sid, ["subtype"] = (string?)s["Subtype"], ["ok"] = ok, ["status"] = e is null ? "MISSING" : (string?)e["Status"] });
            }
        }
        var bad = rows.Where(r => (bool?)r!["ok"] != true).Select(r => ((string)r!["id"]!)[..8] + ":" + (string?)r["status"]).ToList();
        if (bad.Count > 0) throw new WmException("WM_READBACK_FAILED", string.Join(", ", bad));
        return rows;
    }

    // ------------------------------------------------------------------------------------------------ review
    /// <summary>engine_client.review_list: one page (at most 100 rows) of the review list, filtered by text and author.</summary>
    public JsonObject ReviewList(string path, int offset = 0, string? search = null, string? author = null, int page = -1)
    {
        var job = new JsonObject { ["Action"] = "Inspect", ["Page"] = page, ["Offset"] = Math.Max(0, offset), ["Limit"] = 100, ["Replies"] = "All", ["Sort"] = "Page" };
        if (search is not null) job["Search"] = search;
        if (author is not null) job["Author"] = author;
        return Call(() => Engine.ReviewInspect(path, job));
    }

    /// <summary>wm.review_all: the whole review list (pages of 100), at most <paramref name="cap"/> rows.</summary>
    public JsonObject ReviewAll(string path, int cap = WmPlan.ReviewReadCap, string? search = null, string? author = null)
    {
        var rows = new JsonArray();
        JsonArray? states = null;
        int offset = 0, total;
        while (true)
        {
            var doc = ReviewList(path, offset, search, author);
            var part = doc["Annotations"] as JsonArray ?? [];
            foreach (var a in part) rows.Add(a?.DeepClone());
            states ??= (doc["States"] as JsonArray)?.DeepClone().AsArray() ?? [];
            total = (int?)doc["Total"] ?? rows.Count;
            offset += part.Count;
            if (part.Count == 0 || offset >= total || offset >= cap) break;
        }
        return new JsonObject { ["Annotations"] = rows, ["States"] = states, ["Total"] = total };
    }

    /// <summary>wm.review_reply: a reply and / or a Review state (Accepted, Rejected, Cancelled, Completed, None) on the
    /// thread whose root annotation is <paramref name="parentName"/> (its /NM). Read back with review-inspect.</summary>
    public JsonObject ReviewReply(string original, string output, string parentName, int page, string? text, string author,
        string? state = null, double[]? rect = null, CancellationToken cancel = default)
    {
        string before = Sha(original);
        text = WmPlan.PyStrip(text ?? "");
        if (text.Length == 0 && string.IsNullOrEmpty(state)) throw new WmException("WM_NOTHING_TO_WRITE");
        if (!string.IsNullOrEmpty(state) && !ReviewStates.Contains(state)) throw new WmException("BAD_ARGUMENT", "state");
        if (string.IsNullOrEmpty(author)) throw new WmException("REVIEW_AUTHOR_REQUIRED");
        rect ??= [10.0, 10.0, 20.0, 20.0];
        JsonObject Base() => new()
        {
            ["Subtype"] = "Text", ["Page"] = page,
            ["Rect"] = new JsonObject { ["X"] = rect[0], ["Y"] = rect[1], ["Width"] = rect[2], ["Height"] = rect[3] },
            ["Author"] = WmPlan.Cut(author, 128), ["Color"] = "FFC107", ["Opacity"] = 1.0, ["Border"] = 2.0, ["FontSize"] = 12.0,
            ["ParentName"] = parentName, ["ReplyType"] = "R",
        };
        var changes = new JsonArray();
        if (text.Length > 0)
        {
            var s = Base();
            s["Id"] = Guid.NewGuid().ToString("N"); s["Content"] = WmPlan.Cut(text, WmPlan.MaxContent); s["Flags"] = 4;
            changes.Add(new JsonObject { ["Action"] = "Upsert", ["Spec"] = s });
        }
        if (!string.IsNullOrEmpty(state))
        {
            var s = Base();
            s["Id"] = Guid.NewGuid().ToString("N"); s["Content"] = state; s["Flags"] = 34; s["State"] = state; s["StateModel"] = "Review";
            changes.Add(new JsonObject { ["Action"] = "Upsert", ["Spec"] = s });
        }
        var reply = Apply("review-apply", original, output, new JsonObject { ["Review"] = new JsonObject { ["Action"] = "Apply", ["Changes"] = changes.DeepClone() } }, null, cancel);
        var readBack = new JsonArray();
        RemovedOnFailure(output, () =>
        {
            var doc = ReviewAll(output);
            var want = changes.Select(c => c!["Spec"]!.AsObject()).ToDictionary(s => "PDFStudio-" + (string)s["Id"]!, StringComparer.Ordinal);
            var rows = (doc["Annotations"] as JsonArray ?? []).OfType<JsonObject>().Where(a => (string?)a["Name"] is { } n && want.ContainsKey(n)).ToList();
            var bad = rows.Where(r => (string?)r["Parent"] != parentName || ((string?)r["Contents"] ?? "") != (string?)want[(string)r["Name"]!]["Content"]
                || ((string?)r["State"] is { Length: > 0 } st ? st : null) != (string?)want[(string)r["Name"]!]["State"]).Select(r => (string)r["Name"]!).ToList();
            if (rows.Count != changes.Count || bad.Count > 0) throw new WmException("WM_READBACK_FAILED", "review:" + string.Join(",", bad.Select(b => b.Length > 8 ? b[^8..] : b)));
            foreach (var r in rows) readBack.Add(new JsonObject { ["name"] = (string?)r["Name"], ["parent"] = (string?)r["Parent"], ["state"] = (string?)r["State"] });
        });
        string after = Sha(original);
        if (after != before) throw new WmException("SOURCE_CHANGED");
        var report = Report("review-apply", original, before, after, output, reply);
        report["replies"] = changes.Count;
        report["readBack"] = readBack;
        return report;
    }

    // ------------------------------------------------------------------------------------------------ text edit (A5d)
    public static bool PrintableAscii(string? text) => !string.IsNullOrEmpty(text) && text.Length <= TextEditMax && text.All(c => c is >= ' ' and <= '~');

    /// <summary>wm.text_objects: the text objects of one page (batches of the engine's page-objects), at most <paramref name="cap"/>.</summary>
    public IReadOnlyList<TextObjectRow> TextObjects(string path, int page, int cap = TextObjectCap)
    {
        var rows = new List<TextObjectRow>();
        int offset = 0;
        while (rows.Count < cap)
        {
            var batch = Call(() => Engine.PageObjectBatch(path, page, offset));
            foreach (var o in (batch["Objects"] as JsonArray ?? []).OfType<JsonObject>())
            {
                if ((string?)o["Kind"] != "TEXT") continue;
                string text = (string?)o["TextPreview"] ?? "", font = (string?)o["Font"] ?? "";
                rows.Add(new TextObjectRow((int?)o["Index"] ?? -1, text, font,
                    (o["Bounds"] as JsonArray ?? []).Select(b => (double?)b ?? 0).ToList(),
                    font == "Courier" && PrintableAscii(text) && text.Length < TextEditMax));
            }
            int next = (int?)batch["NextOffset"] ?? 0;
            if ((bool?)batch["HasMore"] != true || next <= offset) break;
            offset = next;
        }
        return rows;
    }

    /// <summary>wm.text_edit: replace the text of text object <paramref name="index"/> on <paramref name="page"/> (it must still
    /// read <paramref name="expected"/>) with 1-256 printable ASCII characters. Read back: only that object changed.</summary>
    public JsonObject TextEdit(string original, string output, int page, int index, string expected, string replacement, CancellationToken cancel = default)
    {
        // only standard-Courier printable-ASCII objects are editable (TextObjectRow.Editable), so the text they must
        // still read is printable ASCII too
        if (!PrintableAscii(replacement) || !PrintableAscii(expected)) throw new WmException("B1_REQUIRES_BOUNDED_PRINTABLE_ASCII");
        if (replacement == expected) throw new WmException("TEXT_UNCHANGED");
        string before = Sha(original);
        var old = TextObjects(original, page).ToDictionary(r => r.Index, r => r.Text);
        var reply = Apply("text-edit", original, output, new JsonObject
        {
            ["Edit"] = new JsonObject { ["Page"] = page, ["ObjectIndex"] = index, ["ExpectedText"] = expected, ["Replacement"] = replacement },
        }, null, cancel);
        RemovedOnFailure(output, () =>
        {
            var now = TextObjects(output, page).ToDictionary(r => r.Index, r => r.Text);
            var bad = old.Keys.Where(i => !now.TryGetValue(i, out var t) || t != (i == index ? replacement : old[i])).ToList();
            // stricter than wm.text_edit: the edited object must be in the read-back (two empty lists would agree)
            if (!now.TryGetValue(index, out var edited) || edited != replacement) bad.Insert(0, index);
            if (!now.Keys.ToHashSet().SetEquals(old.Keys) || bad.Count > 0) throw new WmException("WM_READBACK_FAILED", "text:" + string.Join(",", bad.Distinct().Take(8)));
        });
        string after = Sha(original);
        if (after != before) throw new WmException("SOURCE_CHANGED");
        var receipt = reply["receipt"] as JsonObject;
        var report = Report("text-edit", original, before, after, output, reply);
        report["edits"] = 1;
        report["page"] = page;
        report["changedPixels"] = (int?)receipt?["ChangedPixels"] ?? 0;
        report["readBack"] = new JsonArray { new JsonObject { ["index"] = index, ["ok"] = true }, new JsonObject { ["unchangedObjects"] = old.Count - 1, ["ok"] = true } };
        return report;
    }

    // ------------------------------------------------------------------------------------------------ forms (A5b)
    /// <summary>wm.form_value_ok: no control characters and at most 1,024 characters.</summary>
    public static bool FormValueOk(string value) => value.Length <= FormValueMax && !value.Any(c => c < 0x20 || (c >= 0x7F && c <= 0x9F));

    private List<JsonObject> FormRows(string path)
    {
        int pages = Call(() => Engine.Inspect(path)).Pages;
        return Call(() => Engine.FormFields(path, pages)).ToList();
    }

    /// <summary>wm.form_widgets: the fields of the PDF, one row per field (first widget's page / index and value).</summary>
    public IReadOnlyList<FormRow> FormWidgets(string path)
    {
        var order = new List<string>();
        var rows = new Dictionary<string, (FormRow Row, List<FormWidget> Widgets)>(StringComparer.Ordinal);
        foreach (var r in FormRows(path))
        {
            string name = (string?)r["Name"] ?? "";
            int page = (int?)r["Page"] ?? 0, index = (int?)r["AnnotationIndex"] ?? 0;
            if (!rows.TryGetValue(name, out var entry))
            {
                string kind = FormKinds.GetValueOrDefault((int?)r["FieldType"] ?? 0, "Unknown");
                int flags = (int?)r["Flags"] ?? 0;
                string reason = "";
                if (kind is "Button" or "Signature" or "Unknown") reason = "FORM_FIELD_UNSUPPORTED";
                else if ((flags & FfReadOnly) != 0) reason = "FORM_FIELD_READ_ONLY";
                else if ((kind == "Text" && (flags & FfTextRefused) != 0) || (kind == "ListBox" && (flags & FfMulti) != 0)) reason = "FORM_FIELD_UNSUPPORTED";
                var widgets = new List<FormWidget>();
                entry = (new FormRow(name, kind, (string?)r["Value"] ?? "", page, index,
                    (r["Options"] as JsonArray ?? []).Select(o => (string?)o ?? "").ToList(), widgets, reason.Length == 0, reason), widgets);
                rows[name] = entry;
                order.Add(name);
            }
            entry.Widgets.Add(new FormWidget(page, index, (string?)r["Export"] ?? ""));
        }
        return order.Select(n => rows[n].Row).ToList();
    }

    /// <summary>wm.form_change: a radio button targets the button whose export value is <paramref name="value"/>.</summary>
    public static FormChange FormChangeFor(FormRow row, string value)
    {
        int page = row.Page, index = row.Index;
        if (row.Kind == "RadioButton")
        {
            var match = row.Widgets.FirstOrDefault(w => w.Export == value) ?? throw new WmException("FORM_OPTION_UNKNOWN");
            (page, index) = (match.Page, match.Index);
        }
        return new FormChange(row.Name, page, index, row.Value, value);
    }

    /// <summary>wm.form_fill: form-apply; read back with form-fields: the filled fields carry the new values and every
    /// other widget keeps its value.</summary>
    public JsonObject FormFill(string original, string output, IReadOnlyList<FormChange> changes, CancellationToken cancel = default)
    {
        if (changes.Count == 0) throw new WmException("FORM_NOTHING_CHANGED");
        if (changes.Count > FormFillMax) throw new WmException("FORM_FILL_COUNT");
        if (changes.Select(c => c.Name).Distinct(StringComparer.Ordinal).Count() != changes.Count) throw new WmException("FORM_FIELD_DUPLICATE");
        foreach (var c in changes)
        {
            if (!FormValueOk(c.Value)) throw new WmException(c.Value.Length > FormValueMax ? "FORM_VALUE_TOO_LONG" : "FORM_VALUE_INVALID", c.Name);
            if (c.Value == c.Expected) throw new WmException("FORM_VALUE_UNCHANGED", c.Name);
        }
        string before = Sha(original);
        static Dictionary<(int, int), (string Name, string Value)> Map(List<JsonObject> rows) =>
            rows.GroupBy(r => ((int?)r["Page"] ?? 0, (int?)r["AnnotationIndex"] ?? 0))
                .ToDictionary(g => g.Key, g => ((string?)g.Last()["Name"] ?? "", (string?)g.Last()["Value"] ?? ""));
        var old = Map(FormRows(original));
        var reply = Apply("form-apply", original, output, new JsonObject
        {
            ["Fill"] = new JsonObject
            {
                ["Fields"] = new JsonArray(changes.Select(c => (JsonNode)new JsonObject
                {
                    ["Page"] = c.Page, ["AnnotationIndex"] = c.Index, ["Name"] = c.Name, ["Expected"] = c.Expected, ["Value"] = c.Value,
                }).ToArray()),
            },
        }, null, cancel);
        var filled = changes.ToDictionary(c => c.Name, c => c.Value, StringComparer.Ordinal);
        int unchanged = 0;
        RemovedOnFailure(output, () =>
        {
            var now = Map(FormRows(output));
            var bad = now.Where(kv => !old.TryGetValue(kv.Key, out var o) || o.Name != kv.Value.Name
                || kv.Value.Value != filled.GetValueOrDefault(kv.Value.Name, o.Value)).Select(kv => kv.Value.Name).ToList();
            // stricter than wm.form_fill: every filled field must be in the read-back (two empty lists would agree)
            var seen = now.Values.Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
            bad.InsertRange(0, filled.Keys.Where(n => !seen.Contains(n)));
            if (!now.Keys.ToHashSet().SetEquals(old.Keys) || bad.Count > 0) throw new WmException("WM_READBACK_FAILED", "form:" + string.Join(",", bad.Take(8)));
            unchanged = now.Values.Count(v => !filled.ContainsKey(v.Name));
        });
        string after = Sha(original);
        if (after != before) throw new WmException("SOURCE_CHANGED");
        var receipt = reply["receipt"] as JsonObject;
        var report = Report("form-apply", original, before, after, output, reply);
        report["fields"] = changes.Count;
        report["appearanceFonts"] = (receipt?["appearanceFonts"] as JsonArray)?.DeepClone() ?? new JsonArray();
        var rb = new JsonArray();
        foreach (var c in changes) rb.Add(new JsonObject { ["name"] = c.Name, ["ok"] = true });   // S4_3B 7: no values in the report
        rb.Add(new JsonObject { ["unchangedWidgets"] = unchanged, ["ok"] = true });
        report["readBack"] = rb;
        return report;
    }
}

/// <summary>SHA-256 of a file (upper-case hex), as wm._sha.</summary>
internal static class SafeFilesProxy
{
    public static string Sha256(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f));
    }
}
