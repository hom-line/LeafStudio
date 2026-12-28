extern alias leafcore;

using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>S6.14 (J5-J8 A, ADR-0033): the panels of the first end-to-end path. <see cref="ExtractButton"/> goes in
/// the action rail of the sources tab and <see cref="ExtractDialog"/> above it (S6.27); <see cref="Results"/> above the run in the 工作流程 tab (the pages,
/// 全部核准, 插入筆記…); <see cref="Note"/> under the note editor (匯出… and 來源). They show the view model's state
/// and call it; nothing here decides.</summary>
public sealed class ExtractPanels
{
    public static class Names
    {
        public const string Extract = "ProjectsExtract", ExtractPanel = "ProjectsExtractPanel", ExtractTitle = "ProjectsExtractTitle",
            ExtractMode = "ProjectsExtractMode", ExtractFirst = "ProjectsExtractFirst", ExtractLast = "ProjectsExtractLast",
            ExtractLanguages = "ProjectsExtractLanguages", ExtractWorker = "ProjectsExtractWorker", ExtractGo = "ProjectsExtractGo",
            ExtractCancel = "ProjectsExtractCancel", Results = "ProjectsExtractResults", ResultsHead = "ProjectsExtractResultsHead",
            ResultsText = "ProjectsExtractResultsText", ApproveAll = "ProjectsExtractApproveAll", Insert = "ProjectsExtractInsert",
            InsertPanel = "ProjectsExtractInsertPanel", InsertNotes = "ProjectsExtractInsertNotes", InsertTitle = "ProjectsExtractInsertTitle",
            InsertGo = "ProjectsExtractInsertGo", InsertCancel = "ProjectsExtractInsertCancel", Export = "ProjectsExport",
            ExportPanel = "ProjectsExportPanel", ExportFormat = "ProjectsExportFormat", ExportExcelWhy = "ProjectsExportExcelWhy", ExportRoots = "ProjectsExportRoots",
            ExportFolder = "ProjectsExportFolder", ExportGo = "ProjectsExportGo", ExportCancel = "ProjectsExportCancel",
            ExportOpen = "ProjectsExportOpen", Provenance = "ProjectsProvenance", ProvenanceText = "ProjectsProvenanceText",
            ProvenanceSource = "ProjectsProvenanceSource", ProvenanceArtifact = "ProjectsProvenanceArtifact", ProvenanceClose = "ProjectsProvenanceClose",
            ProvenanceQa = "ProjectsProvenanceQa";
    }

    private readonly ProjectsViewModel _vm;
    private readonly Func<string, string> _t;
    private readonly LeafButton _extract, _extractGo, _extractCancel, _approveAll, _insert, _insertGo, _insertCancel, _export, _exportGo, _exportCancel,
        _exportOpen, _provSource, _provArtifact, _provClose, _provQa;
    private readonly ComboBox _mode, _languages, _insertNotes, _format, _roots;
    private readonly List<ComboBoxItem> _formatItems;
    private readonly TextBlock _excelWhy;
    private readonly NumericUpDown _first, _last;
    private readonly TextBox _insertTitle, _exportFolder;
    private readonly TextBlock _extractTitle, _extractWorker, _resultsHead, _resultsText, _provText;
    private readonly Control _extractPanel, _insertPanel, _exportPanel, _provPanel;
    private bool _updating;

    private static readonly ExtractMode[] Modes = [ExtractMode.Auto, ExtractMode.TextLayer, ExtractMode.Ocr];
    private static readonly string[] Languages = ["chi_tra+eng", "chi_tra", "eng"];

    public ExtractPanels(ProjectsViewModel vm, Func<string, string> text, UiPrefs? prefs, bool english, Func<SourceRow?> selectedSource)
    {
        _vm = vm;
        _t = text;

        // ---- 擷取文字… (J5 A)
        _extract = Btn(Names.Extract, "projects.extract", LeafButtonKind.Primary, prefs, english, () => { vm.AskExtract(selectedSource()); return Task.CompletedTask; });
        _extractTitle = RecordsUi.Label(Names.ExtractTitle, "", LeafMetrics.Small, wrap: true);
        _extractTitle.FontWeight = FontWeight.SemiBold;
        _mode = new ComboBox { Name = Names.ExtractMode, MinWidth = 160, ItemsSource = Modes.Select(m => T("projects.extract.mode." + m.ToString().ToLowerInvariant())).ToList(), SelectedIndex = 0 };
        AutomationProperties.SetName(_mode, T("projects.extract.mode"));
        _mode.SelectionChanged += (_, _) => { if (!_updating) SyncMode(); };
        _first = Number(Names.ExtractFirst, "projects.extract.first", 1);
        _last = Number(Names.ExtractLast, "projects.extract.last", 1);
        _languages = new ComboBox { Name = Names.ExtractLanguages, MinWidth = 120, ItemsSource = Languages, SelectedIndex = 0 };
        AutomationProperties.SetName(_languages, T("projects.extract.languages"));
        _extractWorker = RecordsUi.Label(Names.ExtractWorker, "", LeafMetrics.Small, wrap: true, token: "Warn");
        _extractGo = Btn(Names.ExtractGo, "projects.extract.go", LeafButtonKind.Primary, prefs, english, () =>
            vm.ConfirmExtract(Modes[Math.Max(0, _mode.SelectedIndex)], (int)(_first.Value ?? 1), (int)(_last.Value ?? 1), _languages.SelectedItem as string ?? Languages[0]));
        _extractCancel = Btn(Names.ExtractCancel, "projects.extract.cancel", LeafButtonKind.Secondary, prefs, english, () => { vm.CancelExtractAsk(); return Task.CompletedTask; });
        _extractPanel = Stack(_extractTitle, RecordsUi.Wrap(_mode, _first, _last, _languages),
            RecordsUi.Label("", T("projects.extract.note"), LeafMetrics.Small, wrap: true, token: "Muted"), _extractWorker, RecordsUi.Wrap(_extractGo, _extractCancel));
        _extractPanel.Name = Names.ExtractPanel;

        // ---- 看結果, 全部核准, 插入筆記… (J6 A)
        _resultsHead = RecordsUi.Label(Names.ResultsHead, "", LeafMetrics.Small, wrap: true);
        _resultsHead.FontWeight = FontWeight.SemiBold;
        _resultsText = RecordsUi.Label(Names.ResultsText, "", LeafMetrics.Small, wrap: true);
        _resultsText.FontFamily = new FontFamily("Consolas, Microsoft JhengHei UI, monospace");
        _resultsText.FlowDirection = Avalonia.Media.FlowDirection.LeftToRight;   // S6.58 (L4 A): code keeps its direction
        _approveAll = Btn(Names.ApproveAll, "projects.extract.approve_all", LeafButtonKind.Primary, prefs, english, () => vm.ApproveAll());
        _insert = Btn(Names.Insert, "projects.extract.insert", LeafButtonKind.Primary, prefs, english, () => { vm.AskInsert(); return Task.CompletedTask; });
        _insertNotes = new ComboBox { Name = Names.InsertNotes, MinWidth = 180, ItemTemplate = new FuncDataTemplate<InsertChoice>((c, _) => new TextBlock { Text = c?.Text ?? "" }) };
        AutomationProperties.SetName(_insertNotes, T("projects.extract.insert.into"));
        _insertNotes.SelectionChanged += (_, _) => { if (!_updating) _insertTitle!.IsVisible = (_insertNotes.SelectedItem as InsertChoice)?.Note is null; };
        _insertTitle = new TextBox { Name = Names.InsertTitle, PlaceholderText = T("projects.extract.insert.title"), MaxLength = 200, MinWidth = 160 };
        AutomationProperties.SetName(_insertTitle, T("projects.extract.insert.title"));
        _insertGo = Btn(Names.InsertGo, "projects.extract.insert.go", LeafButtonKind.Primary, prefs, english, () =>
            vm.ConfirmInsert(_insertNotes.SelectedItem as InsertChoice, _insertTitle.Text ?? ""));
        _insertCancel = Btn(Names.InsertCancel, "projects.extract.cancel", LeafButtonKind.Secondary, prefs, english, () => { vm.CancelExtractAsk(); return Task.CompletedTask; });
        _insertPanel = Stack(RecordsUi.Wrap(_insertNotes, _insertTitle), RecordsUi.Wrap(_insertGo, _insertCancel));
        _insertPanel.Name = Names.InsertPanel;
        var results = Stack(_resultsHead, new ScrollViewer { Content = _resultsText, MaxHeight = 180 }, RecordsUi.Wrap(_approveAll, _insert), _insertPanel);
        results.Name = Names.Results;
        Results = results;

        // ---- 匯出… and 來源 (J7, J8 A)
        _export = Btn(Names.Export, "projects.export", LeafButtonKind.Secondary, prefs, english, () => vm.AskExport());
        // S6.18 (V8 A): Word and Excel too; Excel cannot be chosen for a note without a table (the reason is shown)
        _formatItems = Extraction.ExportFormats.Select(f => new ComboBoxItem { Content = T("projects.export.format." + f), Tag = f, Name = Names.ExportFormat + "_" + f }).ToList();
        _format = new ComboBox { Name = Names.ExportFormat, MinWidth = 110, ItemsSource = _formatItems, SelectedIndex = 0 };
        _excelWhy = RecordsUi.Label(Names.ExportExcelWhy, T("projects.export.no_tables"), LeafMetrics.Small, wrap: true, token: "Muted");
        AutomationProperties.SetName(_format, T("projects.export.format"));
        _roots = new ComboBox { Name = Names.ExportRoots, MinWidth = 200, ItemTemplate = new FuncDataTemplate<RootInfo>((r, _) => new TextBlock { Text = r?.Path ?? "" }) };
        AutomationProperties.SetName(_roots, T("projects.export.folder"));
        _exportFolder = new TextBox { Name = Names.ExportFolder, PlaceholderText = T("projects.export.subfolder"), MaxLength = 200, MinWidth = 140 };
        AutomationProperties.SetName(_exportFolder, T("projects.export.subfolder"));
        _exportGo = Btn(Names.ExportGo, "projects.export.go", LeafButtonKind.Primary, prefs, english, () =>
            vm.ConfirmExport(Extraction.ExportFormats[Math.Max(0, _format.SelectedIndex)], _roots.SelectedItem as RootInfo, _exportFolder.Text ?? ""));
        _exportCancel = Btn(Names.ExportCancel, "projects.extract.cancel", LeafButtonKind.Secondary, prefs, english, () => { vm.CancelExtractAsk(); return Task.CompletedTask; });
        _exportOpen = Btn(Names.ExportOpen, "projects.export.open", LeafButtonKind.Secondary, prefs, english, () => { vm.OpenExportFolder(); return Task.CompletedTask; });
        _exportPanel = Stack(RecordsUi.Wrap(_format, _roots, _exportFolder), _excelWhy, RecordsUi.Label("", T("projects.export.note"), LeafMetrics.Small, wrap: true, token: "Muted"),
            RecordsUi.Wrap(_exportGo, _exportCancel));
        _exportPanel.Name = Names.ExportPanel;
        _provText = RecordsUi.Label(Names.ProvenanceText, "", LeafMetrics.Small, wrap: true);
        _provSource = Btn(Names.ProvenanceSource, "projects.prov.open_source", LeafButtonKind.Secondary, prefs, english, () => vm.OpenProvenanceSource());
        _provArtifact = Btn(Names.ProvenanceArtifact, "projects.prov.open_artifact", LeafButtonKind.Secondary, prefs, english, () => vm.OpenProvenanceArtifact());
        _provQa = Btn(Names.ProvenanceQa, "projects.prov.open_qa", LeafButtonKind.Secondary, prefs, english, () => vm.OpenProvenanceQa());
        _provClose = Btn(Names.ProvenanceClose, "projects.prov.close", LeafButtonKind.Secondary, prefs, english, () => { vm.CloseProvenance(); return Task.CompletedTask; });
        _provPanel = Stack(RecordsUi.Label("", T("projects.prov.heading"), LeafMetrics.Small, token: "Muted"), _provText, RecordsUi.Wrap(_provSource, _provArtifact, _provQa, _provClose));
        _provPanel.Name = Names.Provenance;
        Note = Stack(RecordsUi.Wrap(_export, _exportOpen), _exportPanel, _provPanel);
        Sync();
    }

    /// <summary>擷取文字… (in the page's action rail, S6.27).</summary>
    public LeafButton ExtractButton => _extract;
    /// <summary>Its small dialog (above the rail).</summary>
    public Control ExtractDialog => _extractPanel;
    /// <summary>Above the run in the 工作流程 tab.</summary>
    public Control Results { get; }
    /// <summary>Under the note editor.</summary>
    public Control Note { get; }

    public void Sync()
    {
        _updating = true;
        try
        {
            var vm = _vm;
            var ask = vm.ExtractAsking;
            // 擷取文字…
            _extract.IsEnabled = vm.Project is not null && !vm.ProjectArchived;
            _extractPanel.IsVisible = ask == ExtractAsk.Extract;
            if (vm.ExtractSource is { } src)
                _extractTitle.Text = string.Format(CultureInfo.InvariantCulture, T("projects.extract.title"), src.Source.RelativePath);
            _extractWorker.Text = vm.WorkerOnHere ? "" : T("projects.extract.worker_off");
            _extractWorker.IsVisible = ask == ExtractAsk.Extract && !vm.WorkerOnHere;
            SyncMode();

            // the run's pages
            var x = vm.Extract;
            Results.IsVisible = x is not null && vm.Tab == ProjectsViewModel.FlowsTab;
            if (x is not null)
            {
                string done = x.AllApproved ? T("projects.extract.state.approved")
                    : x.WaitingReview > 0 ? string.Format(CultureInfo.InvariantCulture, T("projects.extract.state.review"), x.WaitingReview)
                    : T("projects.extract.state.working");
                _resultsHead.Text = string.Format(CultureInfo.InvariantCulture, T("projects.extract.head"), x.Source?.RelativePath ?? "PDF", x.Pages.Count) + "  ·  " + done
                                    + (x.EmptyPages.Count > 0 ? "\n" + string.Format(CultureInfo.InvariantCulture, T("projects.extract.suggest_ocr"),
                                        string.Join(", ", x.EmptyPages.Select(p => p.ToString(CultureInfo.InvariantCulture)))) : "");
                _resultsText.Text = string.Join("\n\n", x.Pages.Select(p => string.Format(CultureInfo.InvariantCulture, T("projects.extract.page_line"), p.Page)
                    + "\n" + (p.Text is { } t ? (t.Trim().Length == 0 ? T("projects.extract.page_empty") : Cut(t)) : T("projects.extract.page_waiting"))));
            }
            _approveAll.IsVisible = vm.CanApproveAll;
            _insert.IsVisible = vm.CanInsert;
            _insertPanel.IsVisible = ask == ExtractAsk.Insert;
            if (ask == ExtractAsk.Insert && !ReferenceEquals(_insertNotes.ItemsSource, vm.InsertChoices))
            {
                _insertNotes.ItemsSource = vm.InsertChoices;
                _insertNotes.SelectedIndex = 0;
                _insertTitle.Text = Path.GetFileNameWithoutExtension(x?.Source?.RelativePath ?? "");
            }
            _insertTitle.IsVisible = (_insertNotes.SelectedItem as InsertChoice)?.Note is null;

            // 匯出… and 來源
            Note.IsVisible = vm.OpenNote is not null;
            _export.IsEnabled = vm.OpenNote is not null && !vm.ProjectArchived;
            _exportPanel.IsVisible = ask == ExtractAsk.Export;
            if (ask == ExtractAsk.Export)
            {
                bool excel = vm.ExportExcelAllowed;
                _formatItems.First(i => (string)i.Tag! == "xlsx").IsEnabled = excel;
                _excelWhy.IsVisible = !excel;
                if (!excel && (_format.SelectedItem as ComboBoxItem)?.Tag as string == "xlsx") _format.SelectedIndex = 0;
            }
            if (ask == ExtractAsk.Export && !ReferenceEquals(_roots.ItemsSource, vm.ExportFolders))
            {
                _roots.ItemsSource = vm.ExportFolders;
                _roots.SelectedIndex = vm.ExportFolders.Count > 0 ? 0 : -1;
            }
            _exportOpen.IsVisible = vm.Exported is not null;
            _provPanel.IsVisible = vm.ProvenanceText is not null;
            _provText.Text = vm.ProvenanceText ?? "";
            _provSource.IsVisible = vm.ProvenanceSource is not null;
            _provArtifact.IsVisible = vm.ProvenanceArtifact is not null;
            _provQa.IsVisible = vm.ProvenanceOrigin?.Qa is not null;
        }
        finally { _updating = false; }
    }

    private void SyncMode()
    {
        bool ocr = _mode.SelectedIndex == Array.IndexOf(Modes, ExtractMode.Ocr);
        _first.IsVisible = _last.IsVisible = _languages.IsVisible = ocr;
    }

    /// <summary>A page's text in the list: at most 2000 characters (the note gets all of it).</summary>
    private static string Cut(string text) => text.Length <= 2000 ? text : text[..2000] + "…";

    private NumericUpDown Number(string name, string key, int value)
    {
        var n = new NumericUpDown { Name = name, Minimum = 1, Maximum = 100000, Value = value, Increment = 1, FormatString = "0", MinWidth = 110 };
        AutomationProperties.SetName(n, T(key));
        ToolTip.SetTip(n, T(key));
        return n;
    }

    private static StackPanel Stack(params Control[] children)
    {
        var s = new StackPanel { Spacing = 6 };
        foreach (var c in children) s.Children.Add(c);
        return s;
    }

    private LeafButton Btn(string name, string key, LeafButtonKind kind, UiPrefs? prefs, bool english, Func<Task> action) =>
        RecordsUi.Button(name, T(key), kind, prefs, english, () => _ = action());

    private string T(string key) => _t(key);
}
