extern alias leafcore;

using System.Globalization;
using leafcore::Leaf.Agents;
using leafcore::Leaf.Artifacts;
using leafcore::Leaf.Blocks;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Tools;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>What the S6.14 panels are asking (J5, J6, J8 A).</summary>
public enum ExtractAsk { None, Extract, Insert, Export }

/// <summary>A choice of 插入筆記: an existing note of the project, or null = a new note.</summary>
public sealed record InsertChoice(NoteInfo? Note, string Text);

/// <summary>S6.14 (J1-J8 A, ADR-0033): the first end-to-end path on the 專案 page. 擷取文字… on a PDF source starts a
/// run (the local worker does it); the 工作流程 tab shows the run's pages with 全部核准 and 插入筆記…; the note editor
/// has 匯出… and, on a block that came from a source, 來源. Every call runs on a pool thread; the core decides.</summary>
public sealed partial class ProjectsViewModel
{
    /// <summary>Adds tools to the page's catalog when the database is opened (the shell: leaf.ocr, so that an OCR
    /// plan is accepted; the page never runs a tool).</summary>
    public Action<leafcore::Leaf.Tools.ToolCatalog>? MoreTools { get; init; }

    public ExtractAsk ExtractAsking { get; private set; }
    /// <summary>The PDF 擷取文字… was asked for.</summary>
    public SourceRow? ExtractSource { get; private set; }
    /// <summary>The open run's pages, when it is an extraction run (null otherwise).</summary>
    public ExtractionResult? Extract { get; private set; }
    /// <summary>插入筆記: the notes it may go into (first: a new note).</summary>
    public IReadOnlyList<InsertChoice> InsertChoices { get; private set; } = [];
    /// <summary>匯出: the project's read_write folders (none: the button is off and says why).</summary>
    public IReadOnlyList<RootInfo> ExportFolders { get; private set; } = [];
    /// <summary>The export run being waited for, and its file once done.</summary>
    public RunId? ExportRun { get; private set; }
    public NoteExportResult? Exported { get; private set; }
    /// <summary>來源 of a block: the text shown and what 打開 opens (null = nothing shown).</summary>
    public string? ProvenanceText { get; private set; }
    public SourceId? ProvenanceSource { get; private set; }
    public ArtifactId? ProvenanceArtifact { get; private set; }
    /// <summary>S6.15 (K8 A, 開啟證據): the task that made the artifact, and its node's QA report.</summary>
    public ArtifactOrigin? ProvenanceOrigin { get; private set; }

    public bool IsPdf(SourceRow? row) => row?.Source.MediaType == "application/pdf";
    public bool WorkerOnHere => WorkerHere is { Enabled: true };

    // ------------------------------------------------------------------ 擷取文字… (J3, J5 A)

    public void AskExtract(SourceRow? row)
    {
        if (row is null || !IsPdf(row))
        {
            _ = Say("projects.extract.need_pdf");
            return;
        }
        ClearExtractAsk();
        AskingCancelSource = null;
        ExtractSource = row;
        ExtractAsking = ExtractAsk.Extract;
        Notify();
    }

    public void CancelExtractAsk()
    {
        ClearExtractAsk();
        Notify();
    }

    /// <summary>開始擷取: the run is started and opened in the 工作流程 tab. Without the worker on, it says the run waits.</summary>
    public Task ConfirmExtract(ExtractMode mode, int first, int last, string languages) => Working(async () =>
    {
        if (_service is not { } s || ExtractSource is not { } row) return;
        var request = new ExtractRequest(row.Source.Id, mode, first, last, languages);
        ClearExtractAsk();
        var run = await Call(() => s.Extraction.Start(request));
        if (run is null) return;
        SetMessage(_t(WorkerOnHere ? "projects.extract.done.started" : "projects.extract.done.queued"));
        _worker?.Nudge();
        if (Project is { } p)
        {
            var id = p.Id;
            Work = await Call(() => s.Work(id), quiet: true) ?? Work;
        }
        await OpenRunNow(run);
    });

    // ------------------------------------------------------------------ 看結果, 全部核准, 插入筆記 (J6 A)

    /// <summary>The open run's pages when it is an extraction (the 工作流程 tab shows them above the run).</summary>
    private async Task LoadExtract(bool quiet = true)
    {
        Extract = null;
        if (_service is not { } s || Flow is not { } f || !f.Nodes.All(n => n.Id.StartsWith(Extraction.NodePrefix, StringComparison.Ordinal))
            || f.Nodes.Any(n => n.ToolId is StandardTools.NoteExport or StandardTools.ArtifactExport))
            return;
        var run = f.Run.Id;
        Extract = await Call(() => s.Extraction.Results(run), quiet);
    }

    public bool CanApproveAll => !ProjectArchived && Extract is { WaitingReview: > 0 };
    public bool CanInsert => !ProjectArchived && Extract is { AllApproved: true };

    /// <summary>全部核准: every result waiting for a review is approved, then the run goes on (OCR: to the OCR nodes).</summary>
    public Task ApproveAll() => Working(async () =>
    {
        if (Extract is not { } x) return;
        var run = x.Run.Id;
        await FlowAct(s => s.Extraction.ApproveAll(run), "projects.extract.done.approved");
        _worker?.Nudge();
        Decided?.Invoke();
    });

    /// <summary>插入筆記…: asks which note (a new one first).</summary>
    public void AskInsert()
    {
        if (!CanInsert) return;
        ClearExtractAsk();
        var notes = Content?.Notes.Where(n => NoteEditing.LockOf(n) == NoteLock.None).ToList() ?? [];
        InsertChoices = [new InsertChoice(null, _t("projects.extract.insert.new")), .. notes.Select(n => new InsertChoice(n, n.Title))];
        ExtractAsking = ExtractAsk.Insert;
        Notify();
    }

    /// <summary>插入: one new version of the chosen note (or a new temp note), then the note opens in 筆記.</summary>
    public Task ConfirmInsert(InsertChoice? choice, string newTitle) => Working(async () =>
    {
        if (_service is not { } s || Extract is not { } x) return;
        var run = x.Run.Id;
        NoteId? note = choice?.Note?.Id;
        int revision = 0;
        if (choice?.Note is { } chosen)
        {
            var now = await Call(() => s.Notes.Open(chosen.Id));
            if (now is null) return;
            revision = now.Revision;
        }
        string heading = _t("projects.extract.page");
        ClearExtractAsk();
        var made = await Call(() => s.Extraction.InsertIntoNote(run, note, revision, newTitle, heading));
        if (made is null) return;
        SetMessage(_t("projects.extract.done.inserted"));
        if (Project is { } p)
        {
            var id = p.Id;
            Content = await Call(() => s.Content(id), quiet: true) ?? Content;
        }
        Tab = 2;
        await OpenNoteAsync(made);
    });

    // ------------------------------------------------------------------ 匯出… (J8 A)

    /// <summary>匯出…: the open note to a read_write folder of the project (none: says why).</summary>
    /// <summary>S6.18 (V4 A): Excel can be chosen only when the saved note has a table.</summary>
    public bool ExportExcelAllowed => OpenNote is { } n && Extraction.HasTable(n.Document);

    public Task AskExport() => Working(async () =>
    {
        if (_service is not { } s || OpenNote is not { } n) return;
        var id = n.ProjectId;
        ExportFolders = await Call(() => s.Extraction.ExportFolders(id)) ?? [];
        if (ExportFolders.Count == 0)
        {
            SetMessage(_t("projects.export.no_folder"));
            return;
        }
        ClearExtractAsk();
        ExtractAsking = ExtractAsk.Export;
    });

    public Task ConfirmExport(string format, RootInfo? root, string subfolder) => Working(async () =>
    {
        if (_service is not { } s || OpenNote is not { } n || root is null) return;
        if (NoteDirty)
        {
            SetMessage(_t("projects.export.save_first"));
            return;
        }
        var note = n.Id;
        ClearExtractAsk();
        Exported = null;
        var run = await Call(() => s.Extraction.ExportNote(note, format, root.Id, string.IsNullOrWhiteSpace(subfolder) ? null : subfolder.Trim()));
        if (run is null) return;
        ExportRun = run.Id;
        SetMessage(_t(WorkerOnHere ? "projects.export.done.started" : "projects.export.done.queued"));
        _worker?.Nudge();
    });

    /// <summary>The export being waited for: once its file is there, the page says where (打開資料夾).</summary>
    private async Task CheckExport()
    {
        if (_service is not { } s || ExportRun is not { } run) return;
        var r = await Call(() => s.Extraction.ExportResult(run), quiet: true);
        if (r is null) return;
        if (r.FullPath is not null)
        {
            Exported = r;
            ExportRun = null;
            SetMessage(string.Format(CultureInfo.InvariantCulture, _t("projects.export.done.file"), r.FullPath));
        }
        else if (r.Run.State is "failed" or "cancelled" or "blocked")
        {
            ExportRun = null;
            SetMessage(_t("projects.export.failed"));
        }
    }

    public void OpenExportFolder()
    {
        if (Exported?.FullPath is { } path && Path.GetDirectoryName(path) is { } dir) Launch(dir);
    }

    // ------------------------------------------------------------------ 來源 (J7 A)

    /// <summary>Whether block <paramref name="index"/> came from a source or an artifact (its 來源 button).</summary>
    public bool HasProvenance(int index) =>
        index >= 0 && index < NoteBlocks.Count && NoteBlocks[index].Original?.ProvenanceRefs is { Count: > 0 } refs
        && refs.Any(r => r.StartsWith("source:", StringComparison.Ordinal) || r.StartsWith("artifact:", StringComparison.Ordinal));

    /// <summary>來源: the source's file, version and SHA-256 (first 12), and the artifact, with 打開來源／打開成果.</summary>
    public void ShowProvenance(int index)
    {
        if (!HasProvenance(index)) return;
        var refs = NoteBlocks[index].Original!.ProvenanceRefs!;
        ProvenanceSource = null;
        ProvenanceArtifact = null;
        var lines = new List<string>();
        foreach (string r in refs)
        {
            int colon = r.IndexOf(':');
            if (colon < 0 || !Guid.TryParse(r[(colon + 1)..], out var g)) continue;
            if (r.StartsWith("source:", StringComparison.Ordinal))
            {
                var id = new SourceId(g);
                ProvenanceSource = id;
                var row = Content?.Sources.FirstOrDefault(x => x.Source.Id == id);
                var gone = Content?.Cancelled.FirstOrDefault(x => x.Id == id);
                lines.Add((row?.Source ?? gone) is { } src
                    ? string.Format(CultureInfo.InvariantCulture, _t("projects.prov.source"), src.RelativePath, src.Version, src.Sha256[..12])
                      + (src.Cancelled ? _t("projects.prov.cancelled") : "")
                    : string.Format(CultureInfo.InvariantCulture, _t("projects.prov.source_old"), LeafIds.Format(id)[..8]));
            }
            else if (r.StartsWith("artifact:", StringComparison.Ordinal))
            {
                var id = new ArtifactId(g);
                ProvenanceArtifact = id;
                var a = Content?.Artifacts.FirstOrDefault(x => x.Id == id);
                lines.Add(string.Format(CultureInfo.InvariantCulture, _t("projects.prov.artifact"), a?.FileName ?? LeafIds.Format(id)[..8], a?.Sha256[..12] ?? "—"));
            }
        }
        ProvenanceText = string.Join("\n", lines);
        ProvenanceOrigin = null;
        Notify();
        if (ProvenanceArtifact is { } made) _ = LoadOrigin(made, ProvenanceText);
    }

    /// <summary>Adds which task made the artifact, its state and its QA report to the 來源 panel.</summary>
    private async Task LoadOrigin(ArtifactId artifact, string shown)
    {
        if (_service is not { } s) return;
        var found = await Task.Run(() => s.Extraction.MadeBy(artifact));
        if (found is not { Ok: true, Value: { } origin } || ProvenanceArtifact != artifact || ProvenanceText != shown) return;
        ProvenanceOrigin = origin;
        string task = LeafIds.Format(origin.Task)[..8];
        ProvenanceText = shown + "\n" + string.Format(CultureInfo.InvariantCulture, _t("projects.prov.task"), origin.Node ?? task, task,
            StateText(origin.State))
            + (origin.Qa is { } qa ? "\n" + string.Format(CultureInfo.InvariantCulture, _t("projects.prov.qa"), LeafIds.Format(qa)[..8]) : "");
        Notify();
    }

    public void CloseProvenance()
    {
        ProvenanceText = null;
        ProvenanceSource = null;
        ProvenanceArtifact = null;
        ProvenanceOrigin = null;
        Notify();
    }

    /// <summary>打開 QA 報告 (K8 A): the QA report of the node that made the artifact.</summary>
    public Task OpenProvenanceQa() => Working(async () =>
    {
        if (ProvenanceOrigin?.Qa is { } id) await OpenOrView(id);
    });

    public Task OpenProvenanceSource() => Working(async () =>
    {
        if (_service is not { } s || ProvenanceSource is not { } id) return;
        var path = await Call(() => s.SourcePath(id));
        if (path is not null) LaunchSource(path);
    });

    public Task OpenProvenanceArtifact() => Working(async () =>
    {
        if (ProvenanceArtifact is { } id) await OpenOrView(id);
    });

    // ------------------------------------------------------------------ the two-second read

    /// <summary>On each read of the tasks: this page's runs go on (the owner submits what is ready), the open
    /// extraction's pages and the export being waited for are read again.</summary>
    private async Task PollExtract()
    {
        if (_service is not { } s || Project is not { } p) return;
        var id = p.Id;
        ChangeBusy(+1);
        try { await Task.Run(() => s.Extraction.ContinueAll(id)); }
        finally { ChangeBusy(-1); }
        if (Tab == FlowsTab && Flow is { } f)
        {
            await LoadRun(f.Run.Id, quiet: true);
        }
        await CheckExport();
    }

    private void ClearExtractAsk()
    {
        ExtractAsking = ExtractAsk.None;
        ExtractSource = null;
        InsertChoices = [];
    }
}
