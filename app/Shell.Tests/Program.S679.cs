using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using LeafStem.Core.Models;
using LeafStem.Engine.Notebook;
using LeafStem.Engine.Processes;
using LeafStem.Engine.Python;
using LeafStem.UI.Workbench;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.79 T715-T719 (spec _handoff/S6_79_PHASE4_SPEC_zh_TW.md §5, N2-N6 A; the Pythons of the computer, user 2026-12-23): the notebook of
/// the 工作台. Real python.exe of the PATH; matplotlib is a fake package in the folder; the conda folders are made up.</summary>
internal static partial class Program
{
    private static string S679Notebook(params (string Kind, string Source)[] cells)
    {
        var model = new NotebookDocument();
        foreach (var (kind, source) in cells)
            model.Cells.Add(new NotebookCell { CellKind = kind == "md" ? NotebookCellKind.Markdown : NotebookCellKind.Code, Source = source });
        return new NotebookDocumentService().Serialize(model);
    }

    private static S662Bench S679Open(string root, string name, bool allowed = true)
    {
        var b = S672Open(root, allowed);
        S661Do(b.W, b.W.OpenFile(b.Path(name)));
        S679Shown(b);
        return b;
    }

    /// <summary>Waits until the notebook of the tab shown is read and all its cells are drawn.</summary>
    private static NotebookState S679Shown(S662Bench b)
    {
        Pump(() => b.W.Active is { } tab && b.W.Notebook(tab) is { } s && (s.Model is not null || s.Bad) && b.Page.Notebook.Built, 20);
        Pump(() => true);
        var shown = b.W.Notebook(b.W.Active!)!;
        if (shown.Model is null && !shown.Bad) throw new InvalidOperationException($"not read: reading {shown.Reading}, same document {ReferenceEquals(shown.From, b.W.Active!.Document)}, built {b.Page.Notebook.Built}, file {b.W.Active!.File?.Look}");
        return shown;
    }

    private static NotebookCellBox S679Box(S662Bench b, int at)
    {
        var state = b.W.Notebook(b.W.Active ?? throw new InvalidOperationException("no tab")) ?? throw new InvalidOperationException("no notebook");
        var model = state.Model ?? throw new InvalidOperationException($"no model: bad {state.Bad}, reading {state.Reading}");
        var page = (WorkbenchPage)b.View.CurrentPage!;
        return page.Notebook.BoxOf(model.Cells[at]) ?? throw new InvalidOperationException("no box for cell " + at);
    }

    private static void S679Press(S662Bench b, Control at, PhysicalKey key, RawInputModifiers mods)
    {
        at.Focus();
        Pump(() => at.IsKeyboardFocusWithin);
        b.Window.KeyPressQwerty(key, mods);
        b.Window.KeyReleaseQwerty(key, mods);
        Pump(() => true);
    }

    /// <summary>Waits for a cell's run; the first in a folder answers the card.</summary>
    private static string? S679Run(S662Bench b, Task<string?> run, bool first = false)
    {
        if (first)
        {
            Pump(() => b.W.Asking is not null || run.IsCompleted, 20);
            if (b.W.Asking is not null) S662Answer(b, 0);
        }
        string? why = S672Wait(run);
        Pump(() => b.W.Active is not { } tab || b.W.Notebook(tab) is not { Busy: true }, 60);
        Pump(() => true);
        return why;
    }

    private static string S679Out(NotebookCell cell) => string.Join("|", cell.Outputs.Select(o => o.Kind switch
    {
        NotebookOutputKind.Stream => o.StreamName + ":" + o.Text.TrimEnd('\n'),
        NotebookOutputKind.ExecuteResult => "=" + o.Text,
        NotebookOutputKind.Error => "!" + o.ErrorName,
        _ => o.ImagePngBase64 is { Length: > 0 } ? "png" : "data",
    }));

    // ------------------------------------------------------------------ T715 the file (N3 A)

    /// <summary>T715: written as Jupyter writes it (one space, Chinese as it is, a line end at the end); what Leaf does not know stays (metadata,
    /// HTML output); a notebook that cannot be read is shown as text and says so; 500 cells are drawn a few at a time.</summary>
    private static void T715NotebookFile()
    {
        const string source = """
            {"cells":[{"cell_type":"markdown","id":"m1","metadata":{"tags":["葉"]},"source":["# 標題\n","說明"]},
             {"cell_type":"code","execution_count":3,"id":"c1","metadata":{},"outputs":[{"output_type":"display_data","data":{"text/html":["<b>x</b>"],"text/plain":["x"]},"metadata":{}}],"source":["print('葉')"]}],
             "metadata":{"kernelspec":{"name":"python3","display_name":"Python 3"},"custom":{"teacher":"王"}},"nbformat":4,"nbformat_minor":5}
            """;
        var service = new NotebookDocumentService();
        string json = service.Serialize(service.Parse(source));
        True(json.Contains("葉", StringComparison.Ordinal) && !json.Contains("\\u", StringComparison.Ordinal), "Chinese as it is: " + json[..Math.Min(200, json.Length)]);
        True(json.StartsWith("{\n \"cells\": [\n", StringComparison.Ordinal), "one space, as Jupyter");
        True(json.EndsWith("}\n", StringComparison.Ordinal), "a line end at the end");
        using (var doc = JsonDocument.Parse(json))
        {
            var root = doc.RootElement;
            Eq("王", root.GetProperty("metadata").GetProperty("custom").GetProperty("teacher").GetString(), "metadata stays");
            Eq("葉", root.GetProperty("cells")[0].GetProperty("metadata").GetProperty("tags")[0].GetString(), "a cell's metadata stays");
            True(root.GetProperty("cells")[1].GetProperty("outputs")[0].GetProperty("data").TryGetProperty("text/html", out _), "the HTML output stays");
            Eq(3, root.GetProperty("cells")[1].GetProperty("execution_count").GetInt32(), "[3] stays");
        }
        // codex679 #10: a 說明 cell's pictures and an output of a kind not known stay as they were
        const string odd = """
            {"cells":[{"cell_type":"markdown","attachments":{"a.png":{"image/png":"iVBOR"}},"metadata":{},"source":["![a](attachment:a.png)"]},
             {"cell_type":"code","execution_count":null,"metadata":{},"outputs":[{"output_type":"future_kind","payload":{"k":1}}],"source":["x"]}],
             "metadata":{},"nbformat":4,"nbformat_minor":5}
            """;
        using (var doc = JsonDocument.Parse(service.Serialize(service.Parse(odd))))
        {
            var cells = doc.RootElement.GetProperty("cells");
            Eq("iVBOR", cells[0].GetProperty("attachments").GetProperty("a.png").GetProperty("image/png").GetString(), "attachments stay");
            Eq("future_kind", cells[1].GetProperty("outputs")[0].GetProperty("output_type").GetString(), "an unknown output stays");
            Eq(1, cells[1].GetProperty("outputs")[0].GetProperty("payload").GetProperty("k").GetInt32(), "with all it has");
        }
        // codex679 #9: a lone \r in 說明 does not become code
        var lone = new NotebookDocument();
        lone.Cells.Add(new NotebookCell { CellKind = NotebookCellKind.Markdown, Source = "lesson\rprint(42)" });
        Eq("# %% [markdown]\n# lesson\n# print(42)\n", WorkbenchViewModel.ToPython(lone), "every line a comment");

        string dir = NewDir("s679-file");
        File.WriteAllText(Path.Combine(dir, "bad.ipynb"), "{\"cells\": [oops", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(dir, "kept.ipynb"), source, new UTF8Encoding(false));
        var many = Enumerable.Range(0, 500).Select(i => ("code", "x" + i + " = " + i + "\nprint(x" + i + ")")).ToArray();
        // codex679 #11: a picture on one line longer than other files may have: it opens as cells
        string picture = new('A', WorkbenchFile.LineLimit + 10);
        File.WriteAllText(Path.Combine(dir, "wide.ipynb"), "{\"cells\":[{\"cell_type\":\"code\",\"execution_count\":1,\"metadata\":{},\"outputs\":[{\"output_type\":\"display_data\",\"data\":{\"image/png\":\"" + picture + "\"},\"metadata\":{}}],\"source\":[\"plot()\"]}],\"metadata\":{},\"nbformat\":4,\"nbformat_minor\":5}", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(dir, "many.ipynb"), S679Notebook(many), new UTF8Encoding(false));
        var b = S679Open(dir, "bad.ipynb", allowed: false);
        try
        {
            True(b.W.Notebook(b.W.Active!) is { Bad: true }, "it cannot be read");
            True(b.Page.Code.IsVisible && !b.Page.Notebook.IsVisible, "shown as text");
            True(S662Notice(b).Contains(b.W.T("workbench.nb.bad"), StringComparison.Ordinal), "and said: " + S662Notice(b));

            S661Do(b.W, b.W.OpenFile(b.Path("kept.ipynb")));
            var state = S679Shown(b);
            True(b.Page.Notebook.IsVisible && !b.Page.Code.IsVisible, "the cells are shown");
            Eq(2, b.Page.Notebook.Count, "two cells");
            var keptTab = b.W.Active!;

            S661Do(b.W, b.W.OpenFile(b.Path("wide.ipynb")));
            True(S679Shown(b).Model!.Cells.Count == 1 && b.Page.Notebook.IsVisible, "the notebook with a long picture line opens as cells");
            S661Do(b.W, b.W.OpenFile(b.Path("kept.ipynb")));
            True(ReferenceEquals(b.W.Active, keptTab), "back to it");
            S679Shown(b);
            var html = S679Box(b, 1).Outputs.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ToList();
            True(html.Contains("x") && !html.Any(t => t?.Contains("<b>", StringComparison.Ordinal) == true), "HTML is shown as its text, never run: " + string.Join("/", html));
            Eq("[3]", S679Box(b, 1).Prompt.Text, "[3]");

            S661Do(b.W, b.W.OpenFile(b.Path("many.ipynb")));
            state = S679Shown(b);
            Eq(500, state.Model!.Cells.Count, "500 cells read");
            Eq(500, b.Page.Notebook.Count, "and listed");
            True(b.Page.Notebook.Drawn is > 0 and < 100, "only the cells that can be seen are drawn: " + b.Page.Notebook.Drawn);
            b.Page.Notebook.FocusCell(state.Model.Cells[499]);
            Pump(() => b.Page.Notebook.BoxOf(state.Model.Cells[499]) is not null, 10);
            True(b.Page.Notebook.BoxOf(state.Model.Cells[499]) is not null, "the last one is drawn when it is gone to");
            True(!b.W.Active!.Dirty, "reading changes nothing");
        }
        finally { S672Close(b); }
    }

    // ------------------------------------------------------------------ T716 the cells (N2 A)

    /// <summary>T716: 程式 and 說明 cells, [ ]; 說明 laid out until it is edited; in 唯讀 nothing can be changed; with 編輯: add, type, move, switch,
    /// delete; the ● after the change; 看原始文字 and back.</summary>
    private static void T716NotebookCells()
    {
        string dir = NewDir("s679-cells");
        File.WriteAllText(Path.Combine(dir, "lesson.ipynb"), S679Notebook(("code", "x = 1"), ("md", "# 標題\n說明文字")), new UTF8Encoding(false));
        var b = S679Open(dir, "lesson.ipynb", allowed: false);
        try
        {
            var tab = b.W.Active!;
            var state = b.W.Notebook(tab)!;
            Eq("[ ]", S679Box(b, 0).Prompt.Text, "not run yet");
            True(S679Box(b, 0).Source.IsReadOnly, "唯讀: the code cannot be typed in");
            True(S679Box(b, 1).Rendered.IsVisible && !S679Box(b, 1).Source.IsVisible, "說明 is laid out");
            True(!Named<Button>(b.Page, NotebookView.AddCodeName).IsEnabled, "唯讀: no new cells");
            Eq(null, b.W.AddCell(tab, 0, NotebookCellKind.Code), "and the view model refuses too");
            Eq(b.W.T("workbench.nb.readonly"), b.W.Message, "it says why");
            Eq(2, state.Model!.Cells.Count, "nothing changed");

            S661Do(b.W, b.W.SetEditing(tab, true));
            Pump(() => true);
            True(!S679Box(b, 0).Source.IsReadOnly, "編輯: it can be typed in");
            S679Box(b, 0).Source.Focus();
            Pump(() => true);
            Click(Named<Button>(b.Page, NotebookView.AddCodeName));
            Pump(() => b.Page.Notebook.Count == 3);
            Eq(3, state.Model.Cells.Count, "a cell after the one with the cursor");
            Eq(NotebookCellKind.Code, state.Model.Cells[1].CellKind, "a code cell, second");
            var made = state.Model.Cells[1];
            Pump(() => S679Box(b, 1).Source.IsKeyboardFocusWithin, 5);
            S679Box(b, 1).Source.Text = "y = 2";
            Pump(() => made.Source == "y = 2");
            S672Until(() => tab.Document!.Text.Contains("y = 2", StringComparison.Ordinal), 3);          // a while after the last key
            True(tab.Dirty, "● after the change");
            True(tab.Document!.Text.Contains("y = 2", StringComparison.Ordinal), "written into the text");

            Click(Named<Button>(S679Box(b, 1), NotebookCellBox.UpName));
            Pump(() => true);
            Eq(made, state.Model.Cells[0], "moved up");
            Click(Named<Button>(S679Box(b, 0), NotebookCellBox.KindName));
            Pump(() => true);
            Eq(NotebookCellKind.Markdown, made.CellKind, "now 說明");
            Click(Named<Button>(S679Box(b, 0), NotebookCellBox.DeleteName));
            Pump(() => b.Page.Notebook.Count == 2);
            True(!state.Model.Cells.Contains(made), "deleted");
            Eq("x = 1", state.Model.Cells[0].Source, "the others stay");

            // 說明: edited by a double click, laid out again after it
            var text = S679Box(b, 1);
            text.Rendered.RaiseEvent(new Avalonia.Input.TappedEventArgs(InputElement.DoubleTappedEvent, null!));
            Pump(() => text.Source.IsVisible);
            True(text.Source.IsVisible && !text.Rendered.IsVisible, "說明 is edited as text");

            b.Page.TogglePreview(tab);
            Pump(() => true);
            True(b.Page.Code.IsVisible && !b.Page.Notebook.IsVisible, "看原始文字");
            True(!tab.Document.Text.Contains("y = 2", StringComparison.Ordinal) && tab.Document.Text.Contains("說明文字", StringComparison.Ordinal), "the text is what the cells are");
            b.Page.TogglePreview(tab);
            S679Shown(b);
            True(b.Page.Notebook.IsVisible, "看筆記本");
        }
        finally { S672Close(b); }
    }

    // ------------------------------------------------------------------ T717 running (N4, N5 A)

    /// <summary>T717: a cell runs in the notebook's own Python (variables stay there, not in another notebook); value, print, stderr, the error once;
    /// % and ! are not run; 全部執行 asks once and stops at an error; Shift+Enter goes on; in 唯讀 a run is not unsaved, 編輯 then takes it;
    /// 重新開始 ends it; closing the tab ends it; pictures of a (fake) matplotlib.</summary>
    private static void T717NotebookRun()
    {
        string dir = NewDir("s679-run");
        string mpl = Path.Combine(dir, "matplotlib");
        Directory.CreateDirectory(mpl);
        File.WriteAllText(Path.Combine(mpl, "__init__.py"), "");
        File.WriteAllText(Path.Combine(mpl, "backend.py"), "");
        // S6.79b: pyplot reads another part of matplotlib before its own show(), as the real one does
        File.WriteAllText(Path.Combine(mpl, "pyplot.py"), """
            import matplotlib.backend
            import struct, zlib
            _figs = []
            def _png():
                def chunk(kind, data):
                    return struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data) & 0xffffffff)
                return b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', struct.pack('>IIBBBBB', 1, 1, 8, 2, 0, 0, 0)) + chunk(b'IDAT', zlib.compress(b'\x00\x00\x80\x00')) + chunk(b'IEND', b'')
            class _Fig:
                def savefig(self, buf, **kw):
                    buf.write(_png())
            def figure(num=None):
                _figs.append(_Fig())
                return _figs[-1]
            def get_fignums():
                return list(range(1, len(_figs) + 1))
            def close(which=None):
                _figs.clear()
            def show():
                import sys
                print('the real show', file=sys.stderr)
            """.Replace("\r\n", "\n"));
        File.WriteAllText(Path.Combine(dir, "one.ipynb"), S679Notebook(("code", "a = 21"), ("code", "a * 2"), ("code", "print('葉')\nimport sys\nprint('err', file=sys.stderr)"),
            ("code", "1/0"), ("code", "%matplotlib inline"), ("code", "after = 1"), ("code", "import leaf_no_such_module")), new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(dir, "two.ipynb"), S679Notebook(("code", "a"), ("code", "import matplotlib.pyplot as plt\nplt.figure()\nprint('drawn')\nplt.show()")), new UTF8Encoding(false));
        var b = S679Open(dir, "one.ipynb");
        try
        {
            var one = b.W.Active!;
            var cells = b.W.Notebook(one)!.Model!.Cells;
            Eq(null, S679Run(b, b.W.RunCell(one, cells[0]), first: true), "ran");
            Eq(1, cells[0].ExecutionCount, "[1]");
            Eq(null, S679Run(b, b.W.RunCell(one, cells[1])), "ran");
            Eq("=42", S679Out(cells[1]), "the value, the variable stayed");
            Eq(2, cells[1].ExecutionCount, "[2]");
            Eq("[2]", S679Box(b, 1).Prompt.Text, "shown");
            Eq(null, S679Run(b, b.W.RunCell(one, cells[2])), "ran");
            Eq("stdout:葉|stderr:err", S679Out(cells[2]), "print and stderr (Chinese)");
            Eq("workbench.nb.failed", S679Run(b, b.W.RunCell(one, cells[3])), "it failed");
            Eq("!ZeroDivisionError", S679Out(cells[3]), "the error, once (not also as stderr)");
            True(cells[3].Outputs[0].Traceback.Count > 0, "with its lines");
            Eq("workbench.nb.magic", S679Run(b, b.W.RunCell(one, cells[4])), "% is Jupyter's own");
            Eq(null, cells[4].ExecutionCount, "not run");
            Eq("workbench.nb.magic", b.W.Notebook(one)!.NoteOf(cells[4]), "and it says so");
            True(!one.Dirty && b.W.Notebook(one)!.Changed, "唯讀: run, but nothing unsaved");
            int? first = b.W.NotebookProcess(one);
            True(first is not null, "its Python runs");

            // another notebook: its own Python and variables
            S661Do(b.W, b.W.OpenFile(b.Path("two.ipynb")));
            S679Shown(b);
            var two = b.W.Active!;
            var cells2 = b.W.Notebook(two)!.Model!.Cells;
            Eq("workbench.nb.failed", S679Run(b, b.W.RunCell(two, cells2[0])), "a is not there");
            Eq("!NameError", S679Out(cells2[0]), "its own variables");
            int? p2 = b.W.NotebookProcess(two);
            True(p2 is not null && p2 != first, "its own Python");
            Eq(null, S679Run(b, b.W.RunCell(two, cells2[1])), "drawn");
            Eq("stdout:drawn|png", S679Out(cells2[1]), "the picture under the cell; plt.show() is Leaf's (S6.79b: not pyplot's own, which warned)");
            Pump(() => S679Box(b, 1).Outputs.GetVisualDescendants().OfType<Image>().Any(i => i.Name == NotebookCellBox.PlotName), 5);
            S661Do(b.W, b.W.Close(two));
            Pump(() => S676Gone(p2!.Value), 15);
            True(S676Gone(p2!.Value), "closing the tab ends its Python");

            // 全部執行: asked once, stops at the error
            S661Do(b.W, b.W.OpenFile(b.Path("one.ipynb")));
            S679Shown(b);
            var all = b.W.RunAll(one);
            Pump(() => b.W.Asking is not null, 10);
            True(S662Answer(b, 1).Contains("one.ipynb", StringComparison.Ordinal), "it names the file");
            Eq("workbench.python.cancelled", S672Wait(all), "declined: nothing runs");
            all = b.W.RunAll(one);
            Pump(() => b.W.Asking is not null, 10);
            S662Answer(b, 0);
            Eq("workbench.nb.failed", S679Run(b, all), "stopped at 1/0");
            Eq(null, cells[5].ExecutionCount, "the cells after it did not run");
            Eq(7, cells[2].ExecutionCount, "the others ran again, [n] goes on");
            all = b.W.RunAll(one);
            Pump(() => b.W.Asking is not null || all.IsCompleted, 10);
            True(b.W.Asking is null, "asked only once");
            S679Run(b, all);

            // Shift+Enter: runs and goes to the next cell
            int before = cells[0].ExecutionCount ?? 0;
            S679Press(b, S679Box(b, 0).Source, PhysicalKey.Enter, RawInputModifiers.Shift);
            Pump(() => (cells[0].ExecutionCount ?? 0) > before && !b.W.Notebook(one)!.Busy, 20);
            True(cells[0].ExecutionCount > before, "Shift+Enter ran it");
            Pump(() => S679Box(b, 1).Source.IsKeyboardFocusWithin, 5);
            True(S679Box(b, 1).Source.IsKeyboardFocusWithin, "and went to the next");

            // 編輯 takes what was run in 唯讀
            S661Do(b.W, b.W.SetEditing(one, true));
            True(one.Dirty && one.Document!.Text.Contains("42", StringComparison.Ordinal), "the outputs go into the file with 編輯");

            var restart = b.W.RestartNotebook(one);
            Pump(() => b.W.Asking is not null || restart.IsCompleted, 10);
            if (b.W.Asking is not null) S662Answer(b, 0);
            S672Wait(restart);
            Pump(() => S676Gone(first!.Value), 15);
            True(S676Gone(first!.Value) && b.W.NotebookProcess(one) is null, "重新開始 ends it");
            Eq(null, S679Run(b, b.W.RunCell(one, cells[0])), "ran again");
            Eq(1, cells[0].ExecutionCount, "[1] again");

            // S6.79b: the error shows the person's lines only, not Leaf's own (its import hook)
            Eq("workbench.nb.failed", S679Run(b, b.W.RunCell(one, cells[6])), "no such module");
            Eq("!ModuleNotFoundError", S679Out(cells[6]), "the error");
            True(!cells[6].Outputs[0].Traceback.Any(l => l.Contains("leaf_persistent_kernel_worker", StringComparison.Ordinal) || l.Contains("_hooked_import", StringComparison.Ordinal)),
                "no line of Leaf's worker: " + string.Join(" / ", cells[6].Outputs[0].Traceback));
            True(cells[6].Outputs[0].Traceback.Any(l => l.Contains("leaf_no_such_module", StringComparison.Ordinal)), "the person's line is there");

            // S6.79b: another Python: [n] begins at 1 again
            Eq(2, cells[6].ExecutionCount, "[2] before");
            S672Wait(b.W.ChoosePython(S676Python()).ContinueWith(_ => true, TaskScheduler.Default));
            True(b.W.NotebookProcess(one) is null, "its Python ended");
            Eq(null, S679Run(b, b.W.RunCell(one, cells[0]), first: true), "ran with the chosen one");
            Eq(1, cells[0].ExecutionCount, "[1] with the new Python");
            S672Wait(b.W.ChoosePython(null).ContinueWith(_ => true, TaskScheduler.Default));
        }
        finally { S672Close(b); }
        Pump(() => StemProcess.Running.Count == 0, 10);
    }

    // ------------------------------------------------------------------ T718 saving, 匯出成 .py (N3, N6 A)

    /// <summary>T718: 存檔 writes the cells and their outputs as Jupyter reads them (an older version kept); a change not written yet is asked for
    /// when the tab closes; 匯出成 .py makes a new file each time, never over one.</summary>
    private static void T718NotebookSave()
    {
        string dir = NewDir("s679-save");
        string path = Path.Combine(dir, "課.ipynb");
        File.WriteAllText(path, S679Notebook(("md", "# 第一課\n說明"), ("code", "n = 6\nn * 7")), new UTF8Encoding(false));
        var b = S679Open(dir, "課.ipynb");
        try
        {
            var tab = b.W.Active!;
            S661Do(b.W, b.W.SetEditing(tab, true));
            var cells = b.W.Notebook(tab)!.Model!.Cells;
            Eq(null, S679Run(b, b.W.RunCell(tab, cells[1]), first: true), "ran");
            True(tab.Dirty, "unsaved");
            True(S672Wait(b.W.Save(tab)), "saved");
            True(!tab.Dirty, "nothing unsaved");
            string written = File.ReadAllText(path, Encoding.UTF8);
            var read = new NotebookDocumentService().Parse(written);
            Eq("=42", S679Out(read.Cells[1]), "the output is in the file");
            Eq(1, read.Cells[1].ExecutionCount, "and [1]");
            True(written.Contains("第一課", StringComparison.Ordinal), "Chinese as it is");
            True(S672Wait(b.W.Versions(tab)).Count >= 1, "an older version was kept");

            // typed, closed at once: asked (the cells are written into the text first)
            S679Box(b, 1).Source.Text = "n = 7";
            Pump(() => cells[1].Source == "n = 7");
            True(tab.Dirty && Named<Control>(b.Page, WorkbenchPage.Names.Save).IsEnabled, "codex679 #1, #2: unsaved at once, 存檔 can be pressed before it is written in");
            var closing = b.W.Close(tab);
            Pump(() => b.W.Asking is not null || closing.IsCompleted, 10);
            True(b.W.Asking is not null, "the change is asked for");
            S662Answer(b, 2);
            Pump(() => closing.IsCompleted, 10);
            True(b.W.Tabs.Contains(tab) && tab.Dirty, "kept: cancelled");

            Eq(null, S672Wait(b.W.ExportPython(tab)), "exported");
            string py = Path.Combine(dir, "課.py");
            True(File.Exists(py), "beside it");
            Eq("# %% [markdown]\n# # 第一課\n# 說明\n\n# %%\nn = 7\n", File.ReadAllText(py, Encoding.UTF8), "# %% between the cells, 說明 as comments");
            Eq(null, S672Wait(b.W.ExportPython(tab)), "again");
            True(File.Exists(Path.Combine(dir, "課 (2).py")), "a new name, the first one stays");
            Eq("# %% [markdown]\n# # 第一課\n# 說明\n\n# %%\nn = 7\n", File.ReadAllText(py, Encoding.UTF8), "not written over");
            // codex679 #3: typed and 唯讀 at once: the change is asked for, not lost
            S679Box(b, 1).Source.Text = "n = 8";
            Pump(() => cells[1].Source == "n = 8");
            var off = b.W.SetEditing(tab, false);
            Pump(() => b.W.Asking is not null || off.IsCompleted, 10);
            True(b.W.Asking is not null, "唯讀 right after typing asks");
            S662Answer(b, 1);
            Pump(() => off.IsCompleted, 10);
            True(!tab.Dirty && !tab.Editing, "discarded");
        }
        finally { S672Close(b); }
    }

    // ------------------------------------------------------------------ T719 the Pythons of the computer (user 2026-12-23)

    /// <summary>T719: conda's base and environments, a folder's .venv are found by their files (made up here), named in the menu; nothing is run to
    /// find them (the switch is off); the one chosen is kept for the folder; a conda environment gets conda's PATH.</summary>
    private static void T719Pythons()
    {
        string home = NewDir("s679-home");
        string conda = Path.Combine(home, "anaconda3");
        Directory.CreateDirectory(Path.Combine(conda, "conda-meta"));
        Directory.CreateDirectory(Path.Combine(conda, "Scripts"));
        File.WriteAllText(Path.Combine(conda, "python.exe"), "");
        File.WriteAllText(Path.Combine(conda, "Scripts", "conda.exe"), "");
        File.WriteAllText(Path.Combine(conda, "conda-meta", "python-3.11.4-h1.json"), "{}");
        string env = Path.Combine(home, ".conda", "envs", "teach");
        Directory.CreateDirectory(Path.Combine(env, "conda-meta"));
        File.WriteAllText(Path.Combine(env, "python.exe"), "");
        File.WriteAllText(Path.Combine(env, "conda-meta", "python-3.10.13-h2.json"), "{}");
        File.WriteAllText(Path.Combine(home, ".conda", "environments.txt"), env + "\n");
        string root = NewDir("s679-folder");
        Directory.CreateDirectory(Path.Combine(root, ".venv", "Scripts"));
        File.WriteAllText(Path.Combine(root, ".venv", "Scripts", "python.exe"), "");
        File.WriteAllText(Path.Combine(root, ".venv", "pyvenv.cfg"), "home = C:\\Python312\nversion = 3.12.1\n");
        WorkbenchViewModel.PythonScanForTests = new PythonDiscoveryScanOptions(UserProfileOverride: home, LocalAppDataOverride: Path.Combine(home, "local"),
            AppDataOverride: Path.Combine(home, "roaming"), ScanWindowsRegistry: false);
        var b = S672Open(root, allowed: false);
        try
        {
            S672Wait(b.W.FindPythons().ContinueWith(_ => true));
            Pump(() => b.W.PythonEnvironments.Count > 0, 10);
            True(!StemProcess.Allowed && StemProcess.Running.Count == 0, "nothing was run to find them (the switch is off)");
            var labels = b.W.PythonEnvironments.ToDictionary(e => Path.GetFullPath(e.PythonExecutablePath), b.W.PythonLabel, StringComparer.OrdinalIgnoreCase);
            string all = string.Join(" / ", labels.Values);
            Eq("Anaconda base（3.11）", labels.GetValueOrDefault(Path.Combine(conda, "python.exe")), "conda's base: " + all);
            Eq("Anaconda：teach（3.10）", labels.GetValueOrDefault(Path.Combine(env, "python.exe")), "a conda environment: " + all);
            Eq("虛擬環境：.venv（3.12）", labels.GetValueOrDefault(Path.Combine(root, ".venv", "Scripts", "python.exe")), "the folder's .venv: " + all);

            S672Wait(b.W.ChoosePython(Path.Combine(env, "python.exe")).ContinueWith(_ => true));
            Eq(Path.GetFullPath(Path.Combine(env, "python.exe")), b.W.PythonChosen(root), "kept for the folder");
            Eq(Path.GetFullPath(Path.Combine(env, "python.exe")), b.W.PythonFor(root), "and used");

            var info = PythonEnvironmentDiscoveryService.BuildEnvironmentFromExecutable(Path.Combine(env, "python.exe"), PythonEnvKind.SystemPython, null, "Leaf")!;
            Eq(PythonEnvKind.CondaEnv, info.Kind, "known as a conda environment");
            var vars = PythonEnvironmentActivator.BuildActivatedEnvironmentVariables(info, new Dictionary<string, string> { ["PATH"] = @"C:\elsewhere" }, checkDirectoryExists: false);
            string pathVar = vars["PATH"];
            True(pathVar.StartsWith(env, StringComparison.OrdinalIgnoreCase) && pathVar.Contains(Path.Combine(env, "Library", "bin"), StringComparison.OrdinalIgnoreCase), "conda's PATH: " + pathVar);
            Eq(env, vars["CONDA_PREFIX"], "CONDA_PREFIX");
            S672Wait(b.W.ChoosePython(null).ContinueWith(_ => true));
            Eq(null, b.W.PythonChosen(root), "the PATH's again");
        }
        finally
        {
            WorkbenchViewModel.PythonScanForTests = null;
            S672Close(b);
        }
    }
}
