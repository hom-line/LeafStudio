using System.Text.Json.Nodes;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.UI.ViewModels;

namespace DuplexScanPDF.Shell.UI.Edit;

/// <summary>Whether a PDF tool can be used now; <see cref="Code"/> / <see cref="Reason"/> say why not (shown as the
/// menu item's tooltip).</summary>
public sealed record PdfToolState(bool Enabled, string Code, string Reason);

/// <summary>One annotation of the review list (wm_ui's columns: page, author, type, reply to, content; plus state).
/// <see cref="Page"/> is 0-based.</summary>
public sealed record ReviewRow(string Name, int Page, string Subtype, string Author, string Contents, string State, string Parent);

/// <summary>The outcome of one write. <see cref="Lines"/>: what the result area shows (wm_ui.result_lines without the
/// values typed into a form or text). <see cref="RefusedIds"/>: objects that cannot become annotations (selected on
/// the canvas). Nothing is written when <see cref="Ok"/> is false.</summary>
public sealed record PdfToolResult(bool Ok, string Tool, string Message, IReadOnlyList<string> Lines, string? Output,
    string? ReportPath, IReadOnlyList<string> RefusedIds)
{
    public static PdfToolResult Fail(string tool, string message, IReadOnlyList<string>? refused = null) =>
        new(false, tool, message, [message], null, null, refused ?? []);
}

/// <summary>S4.3b "PDF tools" of mode ③ (S4_3B_PDF_TOOLS_SPEC 0, 3, 4; P-D2, P-D3): save the document's objects as PDF
/// annotations in a new file, reply to / set the state of a review annotation, fill a form, change a standard-Courier
/// English text. Every write goes through <see cref="PdfTools"/> (engine WM commands on a copy, incremental revision,
/// read back, the original's SHA-256 unchanged) and <see cref="PdfTools.WriteNew"/> (temporary name, never replaces a
/// file); the report (hashes, paths, counts, field names, never values) is saved next to the Tk version's.
/// Engine calls run off the UI thread; <see cref="Cancel"/> stops a write and nothing is left behind.
/// Review, form and text work on the original PDF only (P-D3: the ②③ objects are not put into the new file).
/// Written by Claude (logic over the tested core); the panels (PdfToolsPanel) are the implementing branch's.</summary>
public sealed partial class PdfToolsViewModel : ViewModelBase
{
    public const string Annotate = "annotate", Review = "review", Form = "form", Text = "text";
    public static readonly IReadOnlyList<string> ToolKeys = [Annotate, Review, Form, Text];
    /// <summary>The state choices of a reply: "" (no state) and the five Review states (wm_ui.REVIEW_STATES).</summary>
    public static readonly IReadOnlyList<string> ReviewStateChoices = ["", "Accepted", "Rejected", "Cancelled", "Completed", "None"];

    private readonly Func<string, string> _t;
    private readonly Func<string> _language;
    private readonly Func<IPdfEngine?> _engine;
    private readonly Func<string?> _engineProblem;
    private CancellationTokenSource? _cancel;
    private bool _busy;
    private string _status = "";
    private PdfToolResult? _last;
    private string? _reviewSource, _formSource, _textSource;
    private IReadOnlyList<ReviewRow> _reviewRows = [];
    private IReadOnlyList<FormRow> _formRows = [];
    private IReadOnlyList<TextObjectRow> _textRows = [];
    private int _textPage;

    public PdfToolsViewModel(EditViewModel edit, Func<string, string> text, Func<string> language, Func<IPdfEngine?> engine, Func<string?> engineProblem)
    {
        Edit = edit;
        _t = text;
        _language = language;
        _engine = engine;
        _engineProblem = engineProblem;
    }

    public EditViewModel Edit { get; }
    public DocumentModel Document => Edit.Document;
    /// <summary>Where reports go; null = %APPDATA%\DuplexScanPDF\wm_reports (as the Tk version).</summary>
    public string? ReportFolder { get; set; }

    // ------------------------------------------------------------------------------------------------ state
    public bool Busy { get => _busy; private set => Set(ref _busy, value); }
    /// <summary>Progress and load messages (one line).</summary>
    public string Status { get => _status; private set => Set(ref _status, value); }
    /// <summary>The last write's result (null until something was written or refused).</summary>
    public PdfToolResult? LastResult { get => _last; private set => Set(ref _last, value); }

    private string Lang => _language();
    /// <summary>The interface language (ShellText.Zh or ShellText.En), for messages the panel formats itself.</summary>
    public string Language => Lang;

    private IPdfWmEngine? WmEngine => _engine() as IPdfWmEngine;

    /// <summary>The single PDF behind the open document (every page from the same PDF file), whatever was edited; null
    /// otherwise. Review, form and text start on it (P-D2), and any other PDF file can be chosen instead.</summary>
    public string? DocumentPdf
    {
        get
        {
            var pages = Document.Pages;
            if (pages.Count == 0 || pages.Any(p => p.Kind != "pdf")) return null;
            string first = Path.GetFullPath(pages[0].Path);
            return pages.All(p => string.Equals(Path.GetFullPath(p.Path), first, StringComparison.OrdinalIgnoreCase)) ? pages[0].Path : null;
        }
    }

    /// <summary>Whether <paramref name="tool"/> can be used now. Every tool needs the engine; saving annotations also
    /// needs an unchanged single PDF (wm.document_source) with objects on it; the others need nothing else, since
    /// their panel can open any PDF file.</summary>
    public PdfToolState State(string tool)
    {
        if (SignToolKeys.Contains(tool)) return SignState();
        if (!ToolKeys.Contains(tool)) throw new CollectionException("BAD_ARGUMENT", "tool");
        if (Busy) return new(false, "BUSY", _t("pdftools.busy"));
        if (WmEngine is null)
        {
            string code = _engineProblem() ?? "ENGINE_NOT_FOUND";
            return new(false, code, _t("pdftools.no_engine") + "（" + code + "）");
        }
        if (tool != Annotate) return new(true, "", "");
        if (PdfTools.DocumentProblem(Document.Pages) is { } problem) return new(false, problem, WmMessages.Error(problem, "", Lang));
        if (!Document.Objects.Any(o => Document.Pages.Any(p => p.Uid == o.PageUid)))
            return new(false, "WM_NOTHING_TO_WRITE", _t("pdftools.no_objects"));
        return new(true, "", "");
    }

    /// <summary>The suffix of a tool's default output name: _註解 / _審閱 / _填寫 / _修改 (English: _annotated ...).</summary>
    public string Suffix(string tool) => _t("pdftools.suffix." + tool);

    /// <summary>A new output path next to <paramref name="original"/> (or in <paramref name="folder"/>):
    /// "&lt;name&gt;_&lt;suffix&gt;.pdf", then " (2)", " (3)" ... while the name is taken.</summary>
    public string DefaultOutput(string original, string tool, string? folder = null)
    {
        folder = string.IsNullOrWhiteSpace(folder) ? Path.GetDirectoryName(Path.GetFullPath(original))! : folder;
        string stem = Path.GetFileNameWithoutExtension(original) + "_" + Suffix(tool);
        string path = Path.Combine(folder, stem + ".pdf");
        for (int n = 2; File.Exists(path) && n < 10_000; n++) path = Path.Combine(folder, $"{stem} ({n}).pdf");
        return path;
    }

    /// <summary>Stops the write in progress; its files are removed (nothing is left).</summary>
    public void Cancel() => _cancel?.Cancel();

    // ------------------------------------------------------------------------------------------------ annotate
    /// <summary>The document's objects by page index (the pages of an unchanged single PDF), as wm_ui._wm_objects_by_page.</summary>
    public IReadOnlyDictionary<int, IReadOnlyList<PageObject>> ObjectsByPage()
    {
        var index = Document.Pages.Select((p, i) => (p.Uid, i)).ToDictionary(x => x.Uid, x => x.i, StringComparer.Ordinal);
        return Document.Objects.Where(o => index.ContainsKey(o.PageUid)).GroupBy(o => index[o.PageUid])
            .ToDictionary(g => g.Key, g => (IReadOnlyList<PageObject>)g.ToList());
    }

    /// <summary>Saves the document's objects as PDF annotations into the new file <paramref name="output"/>. When some
    /// objects cannot become annotations nothing is written; they are listed in <see cref="PdfToolResult.RefusedIds"/>
    /// and the first one is selected.</summary>
    public async Task<PdfToolResult> SaveAnnotations(string output)
    {
        var state = State(Annotate);
        if (!state.Enabled) return Finish(PdfToolResult.Fail(Annotate, state.Reason));
        string original = PdfTools.DocumentSource(Document.Pages);
        var byPage = ObjectsByPage();
        int count = Document.Pages.Count;
        var result = await Run(Annotate, "pdftools.writing", (tools, cancel) => PdfTools.WriteNew(original, output, temp =>
        {
            var r = tools.SaveAnnotations(original, temp, byPage, PdfTools.DefaultAuthor, count, cancel);
            cancel.ThrowIfCancellationRequested();
            return r;
        }));
        if (result.RefusedIds.Count > 0) Edit.Repair.SelectObject(result.RefusedIds[0]);
        return result;
    }

    // ------------------------------------------------------------------------------------------------ review
    public string? ReviewSource { get => _reviewSource; private set => Set(ref _reviewSource, value); }
    /// <summary>The annotations of <see cref="ReviewSource"/> that have a name (only those can be replied to).</summary>
    public IReadOnlyList<ReviewRow> ReviewRows { get => _reviewRows; private set => Set(ref _reviewRows, value); }
    /// <summary>The authors in <see cref="ReviewRows"/> (sorted, for the author filter).</summary>
    public IReadOnlyList<string> ReviewAuthors => ReviewRows.Select(r => r.Author).Where(a => a.Length > 0).Distinct().Order(StringComparer.CurrentCulture).ToList();

    /// <summary>Lists the review annotations of <paramref name="pdf"/> (review-inspect, 100 at a time, at most 2,000).</summary>
    public async Task<bool> LoadReview(string pdf)
    {
        var rows = await Load(tools => tools.ReviewAll(pdf));
        ReviewSource = rows is null ? null : pdf;
        ReviewRows = rows is null ? [] : (rows["Annotations"] as JsonArray ?? []).OfType<JsonObject>()
            .Where(a => (string?)a["Name"] is { Length: > 0 })
            .Select(a => new ReviewRow((string)a["Name"]!, (int?)a["Page"] ?? 0, (string?)a["Subtype"] ?? "", (string?)a["Author"] ?? "",
                (string?)a["Contents"] ?? "", (string?)a["State"] ?? "", (string?)a["Parent"] ?? "")).ToList();
        Raise(nameof(ReviewAuthors));
        if (rows is not null) Status = ReviewRows.Count == 0 ? _t("pdftools.review.none") : string.Format(_t("pdftools.review.count"), ReviewRows.Count);
        return rows is not null;
    }

    /// <summary><see cref="ReviewRows"/> whose author is <paramref name="author"/> (null or "" = any) and whose
    /// content, author or type contains <paramref name="search"/> (case-insensitive).</summary>
    public IReadOnlyList<ReviewRow> FilterReview(string? search, string? author) => ReviewRows
        .Where(r => string.IsNullOrEmpty(author) || r.Author == author)
        .Where(r => string.IsNullOrWhiteSpace(search) || new[] { r.Contents, r.Author, r.Subtype }.Any(s => s.Contains(search.Trim(), StringComparison.CurrentCultureIgnoreCase)))
        .ToList();

    /// <summary>Adds a reply (<paramref name="text"/>) and / or a Review state to <paramref name="parent"/>, as the
    /// new file <paramref name="output"/>.</summary>
    public async Task<PdfToolResult> Reply(ReviewRow parent, string? text, string author, string state, string output)
    {
        if (ReviewSource is not { } source) return Finish(PdfToolResult.Fail(Review, _t("pdftools.review.pick")));
        text = (text ?? "").Trim();
        state ??= "";
        if (!ReviewStateChoices.Contains(state)) return Finish(PdfToolResult.Fail(Review, WmMessages.Error("BAD_ARGUMENT", "state", Lang)));
        if (text.Length == 0 && state.Length == 0) return Finish(PdfToolResult.Fail(Review, _t("pdftools.review.empty")));
        if (string.IsNullOrWhiteSpace(author)) return Finish(PdfToolResult.Fail(Review, WmMessages.Message("REVIEW_AUTHOR_REQUIRED", Lang)));
        return await Run(Review, "pdftools.writing", (tools, cancel) => PdfTools.WriteNew(source, output, temp =>
        {
            var r = tools.ReviewReply(source, temp, parent.Name, parent.Page, text, author.Trim(), state.Length == 0 ? null : state, null, cancel);
            cancel.ThrowIfCancellationRequested();
            return r;
        }));
    }

    // ------------------------------------------------------------------------------------------------ form
    public string? FormSource { get => _formSource; private set => Set(ref _formSource, value); }
    /// <summary>The fields of <see cref="FormSource"/>, one row per field (wm.form_widgets).</summary>
    public IReadOnlyList<FormRow> FormRows { get => _formRows; private set => Set(ref _formRows, value); }

    public async Task<bool> LoadForm(string pdf)
    {
        var rows = await Load(tools => tools.FormWidgets(pdf));
        FormSource = rows is null ? null : pdf;
        FormRows = rows ?? [];
        if (rows is not null) Status = FormRows.Count == 0 ? _t("pdftools.form.none") : string.Format(_t("pdftools.form.count"), FormRows.Count, FormRows.Count(r => r.Fillable));
        return rows is not null;
    }

    /// <summary>The value a check box takes when ticked: its export value (usually "Yes").</summary>
    public static string CheckedValue(FormRow row) => row.Widgets.Select(w => w.Export).FirstOrDefault(e => e.Length > 0 && e != "Off") ?? "Yes";

    /// <summary>Fills the fields in <paramref name="values"/> (field name → new value; a check box takes
    /// <see cref="CheckedValue"/> or "Off", a radio group one of its export values) whose value changed, as the new
    /// file <paramref name="output"/>. Values are checked first (no control characters, at most 1,024 characters,
    /// at most 100 fields).</summary>
    public async Task<PdfToolResult> FillForm(IReadOnlyDictionary<string, string> values, string output)
    {
        if (FormSource is not { } source) return Finish(PdfToolResult.Fail(Form, _t("pdftools.form.pick")));
        var changes = new List<FormChange>();
        foreach (var row in FormRows)
        {
            if (!values.TryGetValue(row.Name, out var value) || value == row.Value) continue;
            if (!row.Fillable) return Finish(PdfToolResult.Fail(Form, WmMessages.Error(row.Reason, "", Lang) + " " + row.Name));
            if (!PdfTools.FormValueOk(value))
                return Finish(PdfToolResult.Fail(Form, WmMessages.Error(value.Length > PdfTools.FormValueMax ? "FORM_VALUE_TOO_LONG" : "FORM_VALUE_INVALID", "", Lang) + " " + row.Name));
            try { changes.Add(PdfTools.FormChangeFor(row, value)); }
            catch (WmException ex) { return Finish(PdfToolResult.Fail(Form, ex.Text(Lang) + " " + row.Name)); }
        }
        if (changes.Count == 0) return Finish(PdfToolResult.Fail(Form, WmMessages.Message("FORM_NOTHING_CHANGED", Lang)));
        if (changes.Count > PdfTools.FormFillMax) return Finish(PdfToolResult.Fail(Form, WmMessages.Message("FORM_FILL_COUNT", Lang)));
        return await Run(Form, "pdftools.writing", (tools, cancel) => PdfTools.WriteNew(source, output, temp =>
        {
            var r = tools.FormFill(source, temp, changes, cancel);
            cancel.ThrowIfCancellationRequested();
            return r;
        }));
    }

    // ------------------------------------------------------------------------------------------------ text
    public string? TextSource { get => _textSource; private set => Set(ref _textSource, value); }
    /// <summary>0-based page of <see cref="TextRows"/>.</summary>
    public int TextPage { get => _textPage; private set => Set(ref _textPage, value); }
    public IReadOnlyList<TextObjectRow> TextRows { get => _textRows; private set => Set(ref _textRows, value); }

    /// <summary>The page the text panel starts on: the current page when the document is the PDF, else 0.</summary>
    public int StartTextPage(string pdf) =>
        Edit.CurrentPage is { Kind: "pdf" } p && string.Equals(Path.GetFullPath(p.Path), Path.GetFullPath(pdf), StringComparison.OrdinalIgnoreCase) ? p.PdfPage : 0;

    /// <summary>Lists the text objects of page <paramref name="page"/> (0-based) of <paramref name="pdf"/>.</summary>
    public async Task<bool> LoadText(string pdf, int page)
    {
        var rows = await Load(tools =>
        {
            int pages = tools.Engine.Inspect(pdf).Pages;
            if (page < 0 || page >= pages) throw new WmException("ANNOT_PAGE_INDEX");
            return tools.TextObjects(pdf, page);
        });
        TextSource = rows is null ? null : pdf;
        TextPage = page;
        TextRows = rows ?? [];
        if (rows is not null) Status = TextRows.Any(r => r.Editable) ? string.Format(_t("pdftools.text.count"), TextRows.Count, TextRows.Count(r => r.Editable)) : _t("pdftools.text.none");
        return rows is not null;
    }

    /// <summary>Replaces the text of <paramref name="row"/> with <paramref name="replacement"/> (1-256 printable ASCII
    /// characters), as the new file <paramref name="output"/>.</summary>
    public async Task<PdfToolResult> EditText(TextObjectRow row, string replacement, string output)
    {
        if (TextSource is not { } source) return Finish(PdfToolResult.Fail(Text, _t("pdftools.text.pick")));
        if (!row.Editable) return Finish(PdfToolResult.Fail(Text, WmMessages.Message("TEXT_EDIT_COURIER_ONLY", Lang)));
        if (!PdfTools.PrintableAscii(replacement)) return Finish(PdfToolResult.Fail(Text, WmMessages.Message("B1_REQUIRES_BOUNDED_PRINTABLE_ASCII", Lang)));
        if (replacement == row.Text) return Finish(PdfToolResult.Fail(Text, WmMessages.Message("TEXT_UNCHANGED", Lang)));
        int page = TextPage;
        return await Run(Text, "pdftools.writing", (tools, cancel) => PdfTools.WriteNew(source, output, temp =>
        {
            var r = tools.TextEdit(source, temp, page, row.Index, row.Text, replacement, cancel);
            cancel.ThrowIfCancellationRequested();
            return r;
        }));
    }

    // ------------------------------------------------------------------------------------------------ running
    private async Task<T?> Load<T>(Func<PdfTools, T> read) where T : class
    {
        if (WmEngine is not { } engine)
        {
            Status = State(Review).Reason;
            return null;
        }
        Busy = true;
        Status = _t("pdftools.reading");
        try { return await Task.Run(() => read(new PdfTools(engine))); }
        catch (WmException ex) { Status = ex.Text(Lang); return null; }
        catch (TrustStoreException ex) { Status = ex.Text(Lang); return null; }
        catch (EngineException ex) { Status = WmMessages.Error(ex.Code, ex.Detail, Lang); return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Record(ex);
            Status = _t("error.read");
            return null;
        }
        finally { Busy = false; }
    }

    private async Task<PdfToolResult> Run(string tool, string progressKey, Func<PdfTools, CancellationToken, JsonObject> write)
    {
        if (Busy) return Finish(PdfToolResult.Fail(tool, _t("pdftools.busy")));
        if (WmEngine is not { } engine) return Finish(PdfToolResult.Fail(tool, State(tool).Reason));
        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        Busy = true;
        Status = _t(progressKey);
        try
        {
            var report = await Task.Run(() => write(new PdfTools(engine), cancel.Token), cancel.Token);
            string? saved = null;
            try { saved = PdfTools.SaveReport(report, ReportFolder); }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
            var lines = ResultLines(report);
            if (saved is not null) lines.Add(string.Format(_t("pdftools.result.report"), saved));
            return Finish(new PdfToolResult(true, tool, _t("pdftools.done"), lines, (string?)report["output"], saved, []));
        }
        catch (OperationCanceledException) { return Finish(PdfToolResult.Fail(tool, _t("pdftools.cancelled"))); }
        catch (WmRefusedException ex) { return Finish(PdfToolResult.Fail(tool, ex.Text(Lang), ex.Refused.Select(r => r.ObjectId).Distinct().ToList())); }
        catch (WmException ex) { return Finish(PdfToolResult.Fail(tool, ex.Text(Lang))); }
        catch (EngineException ex) { return Finish(PdfToolResult.Fail(tool, WmMessages.Error(ex.Code, ex.Detail, Lang))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Diagnostics.Record(ex);
            return Finish(PdfToolResult.Fail(tool, _t("error.write")));
        }
        finally
        {
            _cancel = null;
            Busy = false;
        }
    }

    private PdfToolResult Finish(PdfToolResult result)
    {
        LastResult = result;
        Status = result.Message;
        return result;
    }

    /// <summary>wm_ui.result_lines, without the values typed into a form or text (S4_3B 5, 7).</summary>
    public List<string> ResultLines(JsonObject report)
    {
        string before = (string?)report["originalSha256Before"] ?? "", after = (string?)report["originalSha256After"] ?? "";
        var lines = new List<string>
        {
            string.Format(_t("pdftools.result.before"), before),
            string.Format(_t("pdftools.result.after"), after),
            before.Length > 0 && before == after ? _t("pdftools.result.unchanged") : _t("pdftools.result.changed"),
            string.Format(_t("pdftools.result.output"), (string?)report["output"] ?? ""),
            string.Format(_t("pdftools.result.output_sha"), (string?)report["outputSha256"] ?? ""),
        };
        var rows = (report["readBack"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        switch ((string?)report["command"])
        {
            case "form-apply":
                lines.Add(string.Format(_t("pdftools.result.form"), (int?)report["fields"] ?? 0, rows.Count > 0 ? (int?)rows[^1]["unchangedWidgets"] ?? 0 : 0));
                break;
            case "text-edit":
                lines.Add(string.Format(_t("pdftools.result.text"), rows.Count > 1 ? (int?)rows[1]["unchangedObjects"] ?? 0 : 0));
                break;
            case "sign-apply":
            {
                // S4.3c2 (spec 4): signer, this computer's time without a timestamp, where the box is, the read-back
                var signer = report["signer"] as JsonObject;
                string name = (string?)signer?["commonName"] is { Length: > 0 } cn ? cn : (string?)signer?["subject"] ?? "";
                lines.Add(string.Format(_t("pdftools.result.signer"), name, (string?)signer?["issuer"] ?? "", (string?)signer?["notAfter"] ?? ""));
                lines.Add(string.Format(_t("pdftools.result.signtime"), (string?)report["signingTime"] ?? ""));
                lines.Add((bool?)report["visible"] == true
                    ? string.Format(_t("pdftools.result.signbox"), ((int?)report["page"] ?? 0) + 1, _t("sign.corner." + ((string?)report["corner"] ?? "")))
                    : _t("pdftools.result.invisible"));
                var back = rows.FirstOrDefault();
                lines.Add(string.Format(_t("pdftools.result.signcheck"),
                    Signatures.Tr(Signatures.IntegrityText.TryGetValue((string?)back?["integrity"] ?? "", out var i) ? i : (string?)back?["integrity"] ?? "", Lang),
                    Signatures.TrustText((string?)back?["trust"], Lang)));
                break;
            }
            default:
                if (report["annotations"] is not null)
                    lines.Add(string.Format(_t("pdftools.result.annotations"), (int?)report["annotations"] ?? 0, (int?)report["pictures"] ?? 0, rows.Count(r => (bool?)r["ok"] == true)));
                else
                    lines.Add(string.Format(_t("pdftools.result.replies"), (int?)report["replies"] ?? 0, rows.Count));
                break;
        }
        return lines;
    }
}
