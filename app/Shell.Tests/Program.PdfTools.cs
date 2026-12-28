using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Collection;
using DuplexScanPDF.Shell.UI.Edit;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S4.3b T39-T46 (S4_3B_PDF_TOOLS_SPEC 6.2, 6.3): ③'s "PDF tools" menu and its panel (save annotations, review,
/// form, text) with the real engine on the synthetic PDFs of app/Shell.Tests/Samples/s43b (tools/make_s43b_samples.py;
/// never the engine's own test PDFs), and D81. Each test copies the samples it needs into its own folder first.
/// Written by Claude before the panel; the implementing branch does not change these.</summary>
internal static partial class Program
{
    private static string Sample43b(string name, string dir)
    {
        string src = Path.Combine(_repo, "app", "Shell.Tests", "Samples", "s43b", name);
        if (!File.Exists(src)) throw new InvalidOperationException("sample missing: " + src);
        string dst = Path.Combine(dir, name);
        File.Copy(src, dst);
        return dst;
    }

    /// <summary>③ on a folder holding one sample PDF (direct order): the document is that PDF.</summary>
    private static (Window Window, ShellViewModel Vm, EditPage Page, PdfToolsViewModel Tools, PdfToolsPanel Panel, string Pdf) OpenPdfTools(
        EngineHost engine, string dir, string sample)
    {
        string pdf = Sample43b(sample, dir);
        var (window, vm, _, page) = OpenEdit(engine, NewDir(Path.GetFileName(dir) + "-shell"));
        var e = page.ViewModel;
        var tools = e.PdfTools ?? throw new InvalidOperationException("the shell made no PdfToolsViewModel");
        tools.ReportFolder = NewDir(Path.GetFileName(dir) + "-reports");
        Wait(e.Shared.SetFolder(dir));
        Wait(e.Shared.SetOrder(CollectionOrder.Direct));
        Pump(() => e.Document.Pages.Count > 0, 20);
        var panel = page.GetVisualDescendants().OfType<PdfToolsPanel>().SingleOrDefault() ?? throw new InvalidOperationException("no PdfToolsPanel in ③");
        return (window, vm, page, tools, panel, pdf);
    }

    private static MenuItem PdfToolsItem(EditPage page, string tool)
    {
        var button = page.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == EditPage.Names.PdfTools)
            ?? throw new InvalidOperationException("no PDF tools button");
        var menu = button.Flyout as MenuFlyout ?? throw new InvalidOperationException("the PDF tools button has no MenuFlyout");
        return menu.Items.OfType<MenuItem>().SingleOrDefault(i => i.Name == EditPage.Names.PdfToolsItem(tool))
            ?? throw new InvalidOperationException("no menu item " + tool);
    }

    private static T Named<T>(Control root, string name) where T : Control =>
        root.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name) ?? throw new InvalidOperationException($"no {typeof(T).Name} {name}");

    private static void SetText(Control root, string name, string value)
    {
        // the panel reads its text boxes when it saves and follows TextChanged (filters); no focus events needed
        Named<TextBox>(root, name).Text = value;
        Pump(() => true);
    }

    /// <summary>Click a panel button and wait for what it started.</summary>
    private static void ClickAndWait(PdfToolsPanel panel, string name)
    {
        Click(panel, name);
        Wait(panel.Pending);
        Pump(() => !panel.ViewModel.Busy, 120);
    }

    private static List<string> PdfsIn(string dir) => Directory.GetFiles(dir).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList()!;

    private static PdfTools Core(EngineHost engine) => new((IPdfWmEngine)(engine.Get() ?? throw new InvalidOperationException(engine.Problem)));

    private static ObjectPoint[] Wave(int n) => Enumerable.Range(0, n).Select(i => new ObjectPoint(i / (n - 1.0), 0.5 + 0.4 * Math.Sin(i), 0.8, i * 16L)).ToArray();

    /// <summary>T39: the PDF tools menu has the four items; saving annotations is greyed out with the reason and its
    /// message while the document has no objects or a page is turned, and usable otherwise; review, form and text are
    /// usable whenever the engine is there; an item opens its panel (with the P-D3 notice for review, form and text)
    /// and Close closes it; without the engine every item is greyed out.</summary>
    private static void T39PdfToolsMenu()
    {
        string dir = NewDir("pdf39");
        var engine = RealEngine();
        var (window, vm, page, tools, panel, pdf) = OpenPdfTools(engine, dir, "s43b-plain.pdf");
        try
        {
            var e = page.ViewModel;
            Eq(2, e.Document.Pages.Count, "the plain sample has two pages");
            Eq(pdf, tools.DocumentPdf, "the document is the sample PDF");
            var items = PdfToolsViewModel.ToolKeys.ToDictionary(t => t, t => PdfToolsItem(page, t));
            Eq(4, items.Count, "four items");
            foreach (var (t, item) in items) Eq(Ui("pdftools.item." + t), item.Header as string, "item text " + t);

            True(!items["annotate"].IsEnabled, "save annotations is greyed out without objects");
            True((ToolTip.GetTip(items["annotate"]) as string ?? "").Contains(Ui("pdftools.no_objects"), StringComparison.Ordinal), "tooltip says why: " + ToolTip.GetTip(items["annotate"]));
            foreach (string t in new[] { "review", "form", "text" }) True(items[t].IsEnabled, t + " is usable");

            string rect = e.Repair.AddShape("rect", 0.3, 0.3, 0.2, 0.1) ?? throw new InvalidOperationException("no shape: " + e.Repair.Status);
            Pump(() => items["annotate"].IsEnabled, 5);
            e.SelectPages([e.Document.Pages[0].Uid]);
            Eq(1, e.TurnPages(90), "page turned");
            Pump(() => !items["annotate"].IsEnabled, 5);
            string turned = WmMessages.Error("WM_PAGES_TRANSFORMED", "", ShellText.Zh);
            True((ToolTip.GetTip(items["annotate"]) as string ?? "").Contains(turned, StringComparison.Ordinal), "tooltip says the page is turned: " + ToolTip.GetTip(items["annotate"]));
            Eq("WM_PAGES_TRANSFORMED", tools.State("annotate").Code, "code");
            e.Undo();
            Pump(() => items["annotate"].IsEnabled, 5);
            True(e.Document.Objects.Any(o => o.Id == rect), "the rectangle is still there");

            True(panel.Tool is null && !panel.IsVisible, "the panel starts closed");
            items["review"].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => panel.Tool == "review" && panel.IsVisible, 20);
            Wait(panel.Pending);
            var notice = Named<TextBlock>(panel, PdfToolsPanel.Names.Notice);
            True(notice.IsEffectivelyVisible && notice.Text == Ui("pdftools.notice_original"), "P-D3 notice shown for review");
            True(Named<TextBlock>(panel, PdfToolsPanel.Names.Source).Text?.Contains(Path.GetFileName(pdf), StringComparison.Ordinal) == true, "the panel names the PDF");
            Click(panel, PdfToolsPanel.Names.Close);
            Pump(() => panel.Tool is null && !panel.IsVisible, 5);
            items["annotate"].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump(() => panel.Tool == "annotate" && panel.IsVisible, 20);
            True(!Named<TextBlock>(panel, PdfToolsPanel.Names.Notice).IsEffectivelyVisible, "no P-D3 notice when saving annotations (the objects are the content)");
            panel.Close();
        }
        finally { Close(window, vm); engine.Dispose(); }

        var none = new EngineHost(null, null, null);
        var (window2, vm2, _, page2) = OpenEdit(none, NewDir("pdf39-noengine"));
        try
        {
            foreach (string t in PdfToolsViewModel.ToolKeys)
            {
                var item = PdfToolsItem(page2, t);
                True(!item.IsEnabled, t + " greyed out without the engine");
                True((ToolTip.GetTip(item) as string ?? "").Contains(Ui("pdftools.no_engine"), StringComparison.Ordinal), t + " tooltip names the engine");
            }
        }
        finally { Close(window2, vm2); none.Dispose(); }
    }

    private static string Ui(string key) => ShellText.Get(ShellText.Zh, key);

    /// <summary>T40: ink, a text and a rectangle drawn in ③ are saved as PDF annotations into a new file named
    /// "&lt;name&gt;_註解.pdf" next to the PDF (the next one gets " (2)"); the engine reads back three annotations; the
    /// original is unchanged; the result says so and a report is saved. With a mosaic nothing is written, the result
    /// names the refused kind and the mosaic is selected on the canvas.</summary>
    private static void T40SaveAnnotations()
    {
        string dir = NewDir("pdf40");
        var engine = RealEngine();
        var (window, vm, page, tools, panel, pdf) = OpenPdfTools(engine, dir, "s43b-plain.pdf");
        try
        {
            var e = page.ViewModel;
            string sha = Sha(pdf);
            string uid = e.Document.Pages[0].Uid;
            e.SelectPages([uid]);
            e.Repair.AddShape("rect", 0.2, 0.2, 0.25, 0.1);
            e.AddText("Hello PDF", "Arial", 20, "#d00000", false);
            e.Document.AddObjects([new PageObject(Guid.NewGuid().ToString("N"), uid, "ink", X: 0.3, Y: 0.6, W: 0.3, H: 0.1,
                Brush: "pen", Stroke: "#000000", StrokeWidth: 3, Points: Wave(16))]);
            Eq(3, e.Document.Objects.Count, "three objects");

            Wait(panel.Open("annotate"));
            Eq(dir, Named<TextBox>(panel, PdfToolsPanel.Names.OutputFolder).Text, "default folder: the PDF's");
            Eq("s43b-plain_註解.pdf", Named<TextBox>(panel, PdfToolsPanel.Names.OutputName).Text, "default name");
            ClickAndWait(panel, PdfToolsPanel.Names.Save);
            var r = tools.LastResult ?? throw new InvalidOperationException("no result");
            True(r.Ok, "saved: " + r.Message);
            string output = Path.Combine(dir, "s43b-plain_註解.pdf");
            Eq(output, r.Output, "output path");
            True(File.Exists(output), "the new file exists");
            Eq(sha, Sha(pdf), "the original is unchanged");
            string shown = Named<TextBlock>(panel, PdfToolsPanel.Names.Result).Text ?? "";
            True(shown.Contains(Ui("pdftools.result.unchanged"), StringComparison.Ordinal), "the result says the original is unchanged: " + shown);
            True(shown.Contains(string.Format(Ui("pdftools.result.annotations"), 3, 0, 3), StringComparison.Ordinal), "three written, three read back: " + shown);
            True(r.ReportPath is { } rp && File.Exists(rp), "report saved");
            var listed = (Core(engine).ReviewAll(output)["Annotations"] as JsonArray ?? []).OfType<JsonObject>().Select(a => (string?)a["Subtype"]).Order().ToList();
            Eq("FreeText,Ink,Square", string.Join(",", listed), "the engine reads the three annotations back");

            Wait(panel.Open("annotate"));
            Eq("s43b-plain_註解 (2).pdf", Named<TextBox>(panel, PdfToolsPanel.Names.OutputName).Text, "the next default name gets (2)");

            var before = PdfsIn(dir);
            string mosaic = Guid.NewGuid().ToString("N");
            e.Document.AddObjects([new PageObject(mosaic, uid, "mosaic", X: 0.5, Y: 0.4, W: 0.2, H: 0.1, Brush: "mosaic", StrokeWidth: 12, Points: Wave(8))]);
            ClickAndWait(panel, PdfToolsPanel.Names.Save);
            var bad = tools.LastResult!;
            True(!bad.Ok, "a mosaic is refused");
            True(bad.RefusedIds.Contains(mosaic), "the mosaic is listed");
            Eq(mosaic, e.Repair.SelectedObject, "the mosaic is selected on the canvas");
            True((Named<TextBlock>(panel, PdfToolsPanel.Names.Result).Text ?? "").Contains(WmMessages.RefusedName("mosaic", ShellText.Zh), StringComparison.Ordinal), "the result names the refused kind");
            Eq(string.Join("|", before), string.Join("|", PdfsIn(dir)), "nothing was written");
            Eq(sha, Sha(pdf), "the original is still unchanged");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    /// <summary>T41: the review list of a PDF with annotations by two authors (made with the engine from the plain
    /// sample, as the Tk version's threads are); filter by author and search; a reply with the state Accepted to
    /// Bob's annotation is saved as "&lt;name&gt;_審閱.pdf" and read back under that annotation.</summary>
    private static void T41Review()
    {
        string dir = NewDir("pdf41");
        var engine = RealEngine();
        var (window, vm, page, tools, panel, pdf) = OpenPdfTools(engine, dir, "s43b-plain.pdf");
        try
        {
            var core = Core(engine);
            string work = NewDir("pdf41-threads");
            string a1 = Path.Combine(work, "alice.pdf"), a2 = Path.Combine(work, "threads.pdf");
            PageObject Box(double x) => new(Guid.NewGuid().ToString("N"), "p", "shape", "rect", X: x, Y: 0.3, W: 0.15, H: 0.1, Stroke: "#1976d2", StrokeWidth: 2);
            PdfTools.WriteNew(pdf, a1, t => core.SaveAnnotations(pdf, t, new Dictionary<int, IReadOnlyList<PageObject>> { [0] = [Box(0.3)] }, "Alice"));
            PdfTools.WriteNew(a1, a2, t => core.SaveAnnotations(a1, t, new Dictionary<int, IReadOnlyList<PageObject>> { [1] = [Box(0.6)] }, "Bob"));
            string sha = Sha(a2);

            Wait(panel.Open("review", a2));
            True(Named<TextBlock>(panel, PdfToolsPanel.Names.Notice).IsEffectivelyVisible, "P-D3 notice");
            var list = Named<ListBox>(panel, PdfToolsPanel.Names.ReviewList);
            Pump(() => list.ItemCount == 2, 10);
            Eq("Alice,Bob", string.Join(",", tools.ReviewAuthors), "authors");
            var filter = Named<ComboBox>(panel, PdfToolsPanel.Names.ReviewAuthorFilter);
            filter.SelectedItem = "Bob";
            Pump(() => list.ItemCount == 1, 5);
            var bob = list.Items.OfType<ReviewRow>().Single();
            Eq("Bob", bob.Author, "filtered to Bob");
            SetText(panel, PdfToolsPanel.Names.ReviewSearch, "no such words");
            Pump(() => list.ItemCount == 0, 5);
            SetText(panel, PdfToolsPanel.Names.ReviewSearch, "");
            Pump(() => list.ItemCount == 1, 5);

            list.SelectedItem = list.Items.OfType<ReviewRow>().Single();
            SetText(panel, PdfToolsPanel.Names.ReviewReply, "Looks right");
            SetText(panel, PdfToolsPanel.Names.ReviewAuthor, "Tester");
            Named<ComboBox>(panel, PdfToolsPanel.Names.ReviewState).SelectedItem = "Accepted";
            Pump(() => true);
            Eq("threads_審閱.pdf", Named<TextBox>(panel, PdfToolsPanel.Names.OutputName).Text, "default name");
            ClickAndWait(panel, PdfToolsPanel.Names.Save);
            var r = tools.LastResult!;
            True(r.Ok, "reply saved: " + r.Message);
            Eq(sha, Sha(a2), "the original is unchanged");
            var rows = (core.ReviewAll(r.Output!)["Annotations"] as JsonArray ?? []).OfType<JsonObject>().Where(a => (string?)a["Parent"] == bob.Name).ToList();
            True(rows.Any(a => (string?)a["Contents"] == "Looks right" && (string?)a["Author"] == "Tester"), "the reply is under Bob's annotation");
            True(rows.Any(a => (string?)a["State"] == "Accepted"), "the state Accepted is under Bob's annotation");
            True((Named<TextBlock>(panel, PdfToolsPanel.Names.Result).Text ?? "").Contains(string.Format(Ui("pdftools.result.replies"), 2, 2), StringComparison.Ordinal), "result counts");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    /// <summary>T42: the form's fields with an editor each (text box, check box, radio export values, combo and list
    /// options); the read-only field shows why it cannot be filled; filled and saved as "&lt;name&gt;_填寫.pdf", the
    /// engine reads the new values back and the read-only field kept its value; the report keeps no typed value; a
    /// control character is refused before anything is written.</summary>
    private static void T42Form()
    {
        string dir = NewDir("pdf42");
        var engine = RealEngine();
        var (window, vm, page, tools, panel, pdf) = OpenPdfTools(engine, dir, "s43b-plain.pdf");
        try
        {
            string form = Sample43b("s43b-form.pdf", NewDir("pdf42-form"));
            string sha = Sha(form);
            Wait(panel.Open("form", form));
            True(Named<TextBlock>(panel, PdfToolsPanel.Names.Notice).IsEffectivelyVisible, "P-D3 notice");
            string V(string field) => PdfToolsPanel.Names.FormValuePrefix + field;
            var name = Named<TextBox>(panel, V("name"));
            var agree = Named<CheckBox>(panel, V("agree"));
            var grade = Named<ComboBox>(panel, V("grade"));
            var city = Named<ComboBox>(panel, V("city"));
            var colour = Named<ComboBox>(panel, V("colour"));
            Eq("A,B,C", string.Join(",", grade.Items.OfType<string>()), "radio export values");
            Eq("Taipei,Tainan,Taichung", string.Join(",", city.Items.OfType<string>()), "combo options");
            Eq("Red,Green,Blue", string.Join(",", colour.Items.OfType<string>()), "list options");
            var reason = Named<TextBlock>(panel, PdfToolsPanel.Names.FormReasonPrefix + "fixed");
            True((reason.Text ?? "").Contains(WmMessages.Message("FORM_FIELD_READ_ONLY", ShellText.Zh), StringComparison.Ordinal), "the read-only field says why: " + reason.Text);
            True(!panel.GetVisualDescendants().OfType<Control>().Any(c => c.Name == V("fixed")), "no editor for the read-only field");

            string formDir = Path.GetDirectoryName(form)!;
            name.Text = "Lin\u0001";
            Pump(() => true);
            var before = PdfsIn(formDir);
            ClickAndWait(panel, PdfToolsPanel.Names.Save);
            True(!tools.LastResult!.Ok, "a control character is refused");
            True(tools.LastResult.Message.Contains(WmMessages.Message("FORM_VALUE_INVALID", ShellText.Zh), StringComparison.Ordinal), "message: " + tools.LastResult.Message);
            Eq(string.Join("|", before), string.Join("|", PdfsIn(formDir)), "nothing written");

            SetText(panel, V("name"), "Lin");
            agree.IsChecked = true;
            grade.SelectedItem = "B";
            city.SelectedItem = "Tainan";
            colour.SelectedItem = "Blue";
            Pump(() => true);
            Eq("s43b-form_填寫.pdf", Named<TextBox>(panel, PdfToolsPanel.Names.OutputName).Text, "default name");
            ClickAndWait(panel, PdfToolsPanel.Names.Save);
            var r = tools.LastResult!;
            True(r.Ok, "form saved: " + r.Message);
            Eq(sha, Sha(form), "the original is unchanged");
            var values = Core(engine).FormWidgets(r.Output!).ToDictionary(f => f.Name, f => f.Value);
            Eq("Lin|Yes|B|Tainan|Blue|read only", string.Join("|", new[] { "name", "agree", "grade", "city", "colour", "fixed" }.Select(f => values[f])), "values read back");
            True((Named<TextBlock>(panel, PdfToolsPanel.Names.Result).Text ?? "").Contains(string.Format(Ui("pdftools.result.form"), 5, 1), StringComparison.Ordinal),
                "result: five fields filled, the one other widget (read-only) unchanged: " + Named<TextBlock>(panel, PdfToolsPanel.Names.Result).Text);
            string report = File.ReadAllText(r.ReportPath!);
            foreach (string typed in new[] { "Lin", "Tainan", "Blue" }) True(!report.Contains(typed, StringComparison.Ordinal), "the report keeps no typed value: " + typed);
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    /// <summary>T43: the text objects of a page; on the Courier sample all three can be changed, on the plain sample
    /// (Helvetica) none can (Save stays greyed out); "HELLO COURIER" becomes "HELLO DSP" in "&lt;name&gt;_修改.pdf",
    /// read back with the other objects unchanged; Chinese text is refused before anything is written.</summary>
    private static void T43TextEdit()
    {
        string dir = NewDir("pdf43");
        var engine = RealEngine();
        var (window, vm, page, tools, panel, pdf) = OpenPdfTools(engine, dir, "s43b-plain.pdf");
        try
        {
            Wait(panel.Open("text"));
            var list = Named<ListBox>(panel, PdfToolsPanel.Names.TextList);
            Pump(() => list.ItemCount > 0, 10);
            True(tools.TextRows.All(r => !r.Editable), "Helvetica text cannot be changed");
            list.SelectedIndex = 0;
            Pump(() => true);
            True(!Named<Button>(panel, PdfToolsPanel.Names.Save).IsEffectivelyEnabled, "Save is greyed out for a text that cannot be changed");

            string courier = Sample43b("s43b-courier.pdf", NewDir("pdf43-courier"));
            string sha = Sha(courier);
            Wait(panel.Open("text", courier));
            Pump(() => list.ItemCount == 3, 10);
            Eq("HELLO COURIER|SECOND LINE 2026|KEEP THIS LINE", string.Join("|", list.Items.OfType<TextObjectRow>().Select(r => r.Text)), "rows");
            True(tools.TextRows.All(r => r.Editable), "all Courier lines can be changed");
            list.SelectedItem = list.Items.OfType<TextObjectRow>().First();
            Pump(() => true);
            Eq("HELLO COURIER", Named<TextBox>(panel, PdfToolsPanel.Names.TextReplacement).Text, "picking a row puts its text in the box");

            SetText(panel, PdfToolsPanel.Names.TextReplacement, "HELLO 中文");
            ClickAndWait(panel, PdfToolsPanel.Names.Save);
            True(!tools.LastResult!.Ok && tools.LastResult.Message.Contains(WmMessages.Message("B1_REQUIRES_BOUNDED_PRINTABLE_ASCII", ShellText.Zh), StringComparison.Ordinal),
                "Chinese refused: " + tools.LastResult.Message);
            True(!File.Exists(Path.Combine(Path.GetDirectoryName(courier)!, "s43b-courier_修改.pdf")), "nothing written");

            SetText(panel, PdfToolsPanel.Names.TextReplacement, "HELLO DSP");
            Eq("s43b-courier_修改.pdf", Named<TextBox>(panel, PdfToolsPanel.Names.OutputName).Text, "default name");
            ClickAndWait(panel, PdfToolsPanel.Names.Save);
            var r = tools.LastResult!;
            True(r.Ok, "text changed: " + r.Message);
            Eq(sha, Sha(courier), "the original is unchanged");
            Eq("HELLO DSP|SECOND LINE 2026|KEEP THIS LINE", string.Join("|", Core(engine).TextObjects(r.Output!, 0).Select(t => t.Text)), "read back");
            True(!File.ReadAllText(r.ReportPath!).Contains("HELLO DSP", StringComparison.Ordinal), "the report keeps no typed text");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    /// <summary>T44 (D81): with edits that can be undone, changing the order in ① asks first. Cancel keeps the order,
    /// the objects and the undo history (Cancel is the default button); Continue reloads the document (objects gone,
    /// nothing to undo). With nothing to undo, changing the order does not ask.</summary>
    private static void T44RebuildConfirm()
    {
        string dir = NewDir("pdf44");
        var engine = RealEngine();
        CollectionSources(dir, engine, pictures: 3, pdf: false, width: 600, height: 800);
        var (window, vm, _, page) = OpenCollection(engine, NewDir("pdf44-shell"));
        try
        {
            var c = page.ViewModel;
            Wait(c.SetFolder(dir));
            Wait(c.SetOrder(CollectionOrder.Direct));
            Pump(() => c.Document.Pages.Count == 3, 10);
            Window? Dialog() => window.OwnedWindows.FirstOrDefault(w => w.IsVisible);

            // nothing to undo: no question
            True(!c.Document.CanUndo, "fresh document");
            Named<RadioButton>(page, CollectionPage.Names.OrderDuplex).IsChecked = true;
            Pump(() => c.Order == CollectionOrder.Duplex, 10);
            True(Dialog() is null, "no question without edits");
            Named<RadioButton>(page, CollectionPage.Names.OrderDirect).IsChecked = true;
            Pump(() => c.Order == CollectionOrder.Direct, 10);
            Pump(() => c.Document.Pages.Count == 3, 10);

            // an edit: the question appears
            string uid = c.Document.Pages[0].Uid;
            c.Document.AddObjects([new PageObject(Guid.NewGuid().ToString("N"), uid, "shape", "rect", X: 0.4, Y: 0.4, W: 0.2, H: 0.1)]);
            True(c.Document.CanUndo, "one step to undo");
            Named<RadioButton>(page, CollectionPage.Names.OrderDuplex).IsChecked = true;
            Pump(() => Dialog() is not null, 10);
            var dialog = Dialog()!;
            True(AllText(dialog).Contains(Ui("collection.confirm.discard"), StringComparison.Ordinal), "the question names what is lost");
            var buttons = dialog.GetVisualDescendants().OfType<Button>().ToList();
            Eq(Ui("collection.confirm.yes"), buttons.Single(b => b.Name == "CollectionConfirmYes").Content as string, "Continue");
            var no = buttons.Single(b => b.Name == "CollectionConfirmNo");
            Eq(Ui("collection.confirm.no"), no.Content as string, "Cancel");
            True(no.IsDefault && buttons.Where(b => b != no).All(b => !b.IsDefault), "Cancel is the default");
            no.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => Dialog() is null, 10);
            Pump(() => Named<RadioButton>(page, CollectionPage.Names.OrderDirect).IsChecked == true, 5);
            Eq(CollectionOrder.Direct, c.Order, "the order stayed");
            Eq(1, c.Document.Objects.Count, "the object stayed");
            True(c.Document.CanUndo, "the undo history stayed");

            Named<RadioButton>(page, CollectionPage.Names.OrderDuplex).IsChecked = true;
            Pump(() => Dialog() is not null, 10);
            Dialog()!.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CollectionConfirmYes").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => Dialog() is null && c.Order == CollectionOrder.Duplex, 10);
            Pump(() => c.Document.Pages.Count == 3, 10);
            Eq(0, c.Document.Objects.Count, "reloaded: the objects are gone");
            True(!c.Document.CanUndo, "reloaded: nothing to undo");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    /// <summary>T45: saving 640 annotations (20 on each of 32 pages) runs off the UI thread: no UI-thread slice of
    /// 0.1 s or more while it writes; cancelling right after starting leaves no file (no output, no temporary file)
    /// and a cancel at any later moment leaves either nothing or the whole checked file.</summary>
    private static void T45PdfToolsResponsive()
    {
        string dir = NewDir("pdf45");
        var engine = RealEngine();
        var (window, vm, page, tools, panel, pdf) = OpenPdfTools(engine, dir, "s43b-pages-32.pdf");
        try
        {
            var e = page.ViewModel;
            Eq(32, e.Document.Pages.Count, "32 pages");
            var objects = new List<PageObject>();
            foreach (var p in e.Document.Pages)
                for (int i = 0; i < 20; i++)
                    objects.Add(i % 2 == 0
                        ? new PageObject(Guid.NewGuid().ToString("N"), p.Uid, "shape", "rect", X: 0.1 + 0.04 * i, Y: 0.2, W: 0.03, H: 0.05, StrokeWidth: 2)
                        : new PageObject(Guid.NewGuid().ToString("N"), p.Uid, "ink", X: 0.1 + 0.04 * i, Y: 0.5, W: 0.03, H: 0.05, Brush: "pen", Stroke: "#000000", StrokeWidth: 2, Points: Wave(10)));
            e.Document.AddObjects(objects);
            string sha = Sha(pdf);

            // cancel at once: nothing is left
            var start = PdfsIn(dir);
            var cancelled = tools.SaveAnnotations(tools.DefaultOutput(pdf, "annotate"));
            tools.Cancel();
            Wait(cancelled, 120);
            True(!cancelled.Result.Ok, "cancelled at once");
            Eq(Ui("pdftools.cancelled"), cancelled.Result.Message, "says cancelled");
            Eq(string.Join("|", start), string.Join("|", PdfsIn(dir)), "no file left (no output, no temporary file)");

            // the whole write, watching the UI thread
            double old = _maxUiSlice;
            _maxUiSlice = 0;
            var sw = Stopwatch.StartNew();
            var full = tools.SaveAnnotations(tools.DefaultOutput(pdf, "annotate"));
            Wait(full, 300);
            double seconds = sw.Elapsed.TotalSeconds, slice = _maxUiSlice;
            _maxUiSlice = Math.Max(old, slice);
            True(full.Result.Ok, "640 annotations saved: " + full.Result.Message);
            Measurements["t45_save_640_annotations_s"] = Math.Round(seconds, 3);
            Measurements["t45_max_ui_slice_s"] = Math.Round(slice, 3);
            True(slice < 0.1, $"longest UI slice while writing {slice:0.000}s (< 0.1 s)");
            Eq(sha, Sha(pdf), "the original is unchanged");

            // cancel part-way: nothing, or the whole file
            var mid = tools.SaveAnnotations(tools.DefaultOutput(pdf, "annotate"));
            string target = Path.Combine(dir, "s43b-pages-32_註解 (2).pdf");
            Pump(() => true);
            Thread.Sleep(150);
            tools.Cancel();
            Wait(mid, 300);
            if (mid.Result.Ok) True(File.Exists(target) && mid.Result.Output == target, "finished before the cancel: the whole file");
            else True(!File.Exists(target), "cancelled: no output");
            True(!Directory.GetFiles(dir).Any(f => Path.GetFileName(f).StartsWith('.') && f.EndsWith(".tmp.pdf", StringComparison.Ordinal)), "no temporary file");
            Measurements["t45_cancel_midway_outcome"] = mid.Result.Ok ? "finished" : "cancelled";
        }
        finally { Close(window, vm); engine.Dispose(); }
    }

    /// <summary>T46 (spec 6.3): the review list of a PDF with 2,000 annotations (s43b-review-2000.pdf, written by hand;
    /// the engine itself stops at 1,000) is shown within 1 s, median of 5: from opening the review tool on it to the
    /// list holding all 2,000 rows after a render pass; also both authors are offered and the UI thread is not blocked
    /// for 1.5 s or more.</summary>
    private static void T46Review2000()
    {
        string dir = NewDir("pdf46");
        var engine = RealEngine();
        var (window, vm, page, tools, panel, _) = OpenPdfTools(engine, dir, "s43b-plain.pdf");
        try
        {
            string review = Sample43b("s43b-review-2000.pdf", NewDir("pdf46-review"));
            double old = _maxUiSlice;
            _maxUiSlice = 0;
            var times = new List<double>();
            for (int i = 0; i < 5; i++)
            {
                panel.Close();
                Pump(() => true);
                var sw = Stopwatch.StartNew();
                Wait(panel.Open("review", review), 60);
                var list = Named<ListBox>(panel, PdfToolsPanel.Names.ReviewList);
                Pump(() => list.ItemCount == 2000, 60);
                times.Add(sw.Elapsed.TotalSeconds);
            }
            double slice = _maxUiSlice;
            _maxUiSlice = Math.Max(old, slice);
            Eq("Alice,Bob", string.Join(",", tools.ReviewAuthors), "authors");
            times.Sort();
            double median = times[2];
            Measurements["t46_review_2000_s"] = Math.Round(median, 3);
            Measurements["t46_review_2000_runs_s"] = string.Join(",", times.Select(s => s.ToString("0.000")));
            Measurements["t46_max_ui_slice_s"] = Math.Round(slice, 3);
            True(median <= 1.0, $"2,000 review rows shown in {median:0.000} s (<= 1 s)");
            True(slice < 1.5, $"longest UI slice {slice:0.000} s (< 1.5 s)");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }
}
