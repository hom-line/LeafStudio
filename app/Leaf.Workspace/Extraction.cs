using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Leaf.Agents;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Tasks;
using Leaf.Tools;

namespace Leaf.Workspace;

/// <summary>J3 A: how the text is taken out of a PDF. Text layer: the engine's <c>text</c>. OCR: each page rendered by
/// the engine, then read by <c>leaf.ocr</c>. Auto: the text layer, and pages without text are named so the page can
/// suggest OCR (it never switches by itself).</summary>
public enum ExtractMode { Auto, TextLayer, Ocr }

/// <summary>擷取文字 (J3, J5 A): the source version, the mode, the pages (OCR only; at most
/// <see cref="Extraction.MaxOcrPages"/>) and the OCR languages.</summary>
public sealed record ExtractRequest(SourceId Source, ExtractMode Mode, int FirstPage = 1, int LastPage = 1, string Languages = "chi_tra+eng");

/// <summary>One page of a run's result: its text (null while not made), the artifact holding it, its node and status.</summary>
public sealed record ExtractedPage(int Page, string? Text, ArtifactId? Artifact, string NodeId, string Status);

/// <summary>What an extraction run has: its source, the snapshot read, the mode, every page, whether every node is
/// done (approved with its QA report), the pages with no text (Auto: OCR is suggested for them), and the nodes waiting
/// for a review.</summary>
public sealed record ExtractionResult(RunInfo Run, SourceInfo? Source, ArtifactId Snapshot, ExtractMode Mode, IReadOnlyList<ExtractedPage> Pages,
    bool AllApproved, IReadOnlyList<int> EmptyPages, int WaitingReview);

/// <summary>What a note export did: its run, and when done the file written (project folder and path inside it).</summary>
public sealed record NoteExportResult(RunInfo Run, RootId? Root, string? RelativePath, string? FullPath, string? Sha256);

/// <summary>S6.14 (J1-J8 A, ADR-0033): the first end-to-end path on the 專案 page. A PDF source → its snapshot → a
/// workflow run (the local worker does the engine and OCR nodes; every result waits for a person) → 全部核准 → the
/// approved text into a note (one new version, with the source and artifacts as provenance) → the note exported as a
/// new file in a read_write project folder (a second run: note-export, then artifact-export). Like the rest of
/// Leaf.Workspace this never claims a task or runs a tool (WS12): runs are only started and advanced, as the local
/// person who owns them.</summary>
public sealed partial class Extraction
{
    /// <summary>J3 A: OCR pages in one run (two nodes a page; the plan limit is <see cref="Plan.MaxNodes"/>).</summary>
    public const int MaxOcrPages = 20;

    /// <summary>J3 A: the width pages are rendered at for OCR.</summary>
    public const int OcrWidth = 2000;

    /// <summary>J8 A: the note export formats offered.</summary>
    public static readonly IReadOnlyList<string> ExportFormats = ["markdown", "html", "plain", "docx", "xlsx"];   // S6.18 (V1, V8 A): Word, Excel

    /// <summary>Every node of these runs starts with this; only such runs are advanced by <see cref="Continue"/>.</summary>
    public const string NodePrefix = "x-";

    private const string TextNode = "x-text", NoteNode = "x-note", CopyNode = "x-copy";

    private static readonly string[] Languages = ["eng", "chi_tra", "chi_tra+eng"];

    [GeneratedRegex("^--- page ([0-9]{1,6}) ---$", RegexOptions.Multiline)]
    private static partial Regex PageLine();

    [GeneratedRegex("^x-(render|ocr)-([0-9]{1,6})$")]
    private static partial Regex OcrNode();

    [GeneratedRegex(@"\n[ \t]*\n+")]
    private static partial Regex BlankLines();

    private readonly WorkspaceService _s;

    internal Extraction(WorkspaceService service) => _s = service;

    private static ActorContext Me => WorkspaceService.LocalUser;

    /// <summary>S6.36 (K5 A): Leaf Chat. Its runs are its own: it submits their nodes with its own grant and role.</summary>
    public static readonly ActorContext LeafChat = new("leaf-chat", ActorType.Agent);

    /// <summary>S6.83 (H1 A): the start of the actor ID of an AI program outside Leaf Studio; the rest is its pairing.</summary>
    public const string ProgramPrefix = "ai-program-";

    /// <summary>S6.83 (H1 A): the AI program of this pairing, in the projects' database: an agent of its own, with its own grants.</summary>
    public static ActorContext Program(Guid pairing) => new(ProgramPrefix + pairing.ToString("N"), ActorType.Agent);

    /// <summary>The pairing of an AI program's actor ID, or null.</summary>
    public static Guid? ProgramOf(string? actor) =>
        actor is not null && actor.StartsWith(ProgramPrefix, StringComparison.Ordinal) && Guid.TryParseExact(actor[ProgramPrefix.Length..], "N", out var g) ? g : null;

    /// <summary>Made by an AI (Leaf Chat or an AI program), to be decided by the person.</summary>
    public static bool ByAi(string? actor) => actor == LeafChat.ActorId || ProgramOf(actor) is not null;

    /// <summary>The tools an extraction uses.</summary>
    public static readonly IReadOnlyList<string> Tools = [StandardTools.DspEngine, "leaf.ocr"];

    // ------------------------------------------------------------------ start (J2-J5 A)

    /// <summary>擷取文字: the source's snapshot (J2 A; FILE_CHANGED when the file is no longer the registered version),
    /// then a run of the plan for the mode, started and owned by the local person. A source that is not a PDF is
    /// a wrong kind of file; OCR pages out of 1..<see cref="MaxOcrPages"/> in a row, or an unknown language, a wrong field.
    /// When the worker is on in the project its role is refreshed first, so that it lists every tool now known.</summary>
    public Result<RunInfo> Start(ExtractRequest request, CancellationToken cancel = default)
    {
        if (Wrong(request) is { } wrong) return Result<RunInfo>.Fail(wrong);
        var source = _s.Locked(() => _s.Artifacts.GetSource(Me, request.Source));
        if (!source.Ok) return Result<RunInfo>.Fail(source.Failure!);
        if (source.Value.MediaType != "application/pdf") return Result<RunInfo>.Fail(LeafErrors.ArtifactFormat, "not_a_pdf");
        var snapshot = _s.Snapshots.Snapshot(request.Source, cancel);
        if (!snapshot.Ok) return Result<RunInfo>.Fail(snapshot.Failure!);
        return _s.Locked(() =>
        {
            var plan = Plan.Parse(PlanJson(request, snapshot.Value.Id));
            if (!plan.Ok) return Result<RunInfo>.Fail(plan.Failure!);
            if (_s.Worker.IsEnabled(source.Value.ProjectId))
            {
                var refreshed = _s.Worker.Refresh(source.Value.ProjectId);
                if (!refreshed.Ok) return Result<RunInfo>.Fail(refreshed.Failure!);
            }
            return StartRun(source.Value.ProjectId, plan.Value);
        });
    }

    /// <summary>What is wrong with a request, or null.</summary>
    public static Failure? Wrong(ExtractRequest? request)
    {
        if (request is null) return new Failure(LeafErrors.FieldMissing, "request");
        if (!Enum.IsDefined(request.Mode)) return new Failure(LeafErrors.FieldType, "mode");
        if (request.Mode != ExtractMode.Ocr) return null;
        if (request.FirstPage < 1 || request.LastPage < request.FirstPage || (long)request.LastPage - request.FirstPage + 1 > MaxOcrPages)
            return new Failure(LeafErrors.FieldType, "pages");
        return Languages.Contains(request.Languages) ? null : new Failure(LeafErrors.FieldType, "languages");
    }

    /// <summary>S6.36 (K5 A): what Leaf Chat's extraction needs of the person's side: the local worker on in the project
    /// (TOOL_UNAVAILABLE worker_off otherwise; Leaf Chat cannot turn it on) and the PDF's snapshot.</summary>
    public Result<ArtifactInfo> PrepareForChat(ProjectId project, SourceId source, CancellationToken cancel = default)
    {
        var ready = _s.Locked(() =>
        {
            var info = _s.Artifacts.GetSource(Me, source);
            if (!info.Ok) return Result<bool>.Fail(info.Failure!);
            if (info.Value.ProjectId != project) return Result<bool>.Fail(LeafErrors.RegistryNotFound, "source");
            if (info.Value.MediaType != "application/pdf") return Result<bool>.Fail(LeafErrors.ArtifactFormat, "not_a_pdf");
            if (!_s.Worker.IsEnabled(project)) return Result<bool>.Fail(LeafErrors.ToolUnavailable, "worker_off");
            return _s.Worker.Refresh(project) is { Ok: false } r ? Result<bool>.Fail(r.Failure!) : Result<bool>.Success(true);
        });
        return ready.Ok ? _s.Snapshots.Snapshot(source, cancel) : Result<ArtifactInfo>.Fail(ready.Failure!);
    }

    /// <summary>The <c>leaf.plan/1</c> for a request (J4 A). Text: one engine <c>text</c> node. OCR: for each page an
    /// engine <c>render</c> node and a <c>leaf.ocr</c> node reading its picture.</summary>
    public static string PlanJson(ExtractRequest request, ArtifactId snapshot)
    {
        string input = "artifact:" + LeafIds.Format(snapshot);
        var nodes = new JsonArray();
        if (request.Mode == ExtractMode.Ocr)
        {
            for (int p = request.FirstPage; p <= request.LastPage; p++)
            {
                string render = "x-render-" + I(p), ocr = "x-ocr-" + I(p);
                nodes.Add(Node(render, StandardTools.DspEngine, "0.9.2", [input], new JsonObject { ["operation"] = "render", ["page"] = p, ["width"] = OcrWidth },
                    [], "image/png"));
                nodes.Add(Node(ocr, "leaf.ocr", "1.0.0", ["node:" + render + ":0"], new JsonObject { ["languages"] = request.Languages }, [render], "text/plain"));
            }
        }
        else nodes.Add(Node(TextNode, StandardTools.DspEngine, "0.9.2", [input], new JsonObject { ["operation"] = "text" }, [], "text/plain"));
        return new JsonObject { ["schema"] = WorkflowPlan.Schema, ["nodes"] = nodes }.ToJsonString();
    }

    private static JsonObject Node(string id, string tool, string version, string[] inputs, JsonObject parameters, string[] dependsOn, string mediaType) => new()
    {
        ["id"] = id,
        ["tool"] = tool,
        ["version"] = version,
        ["inputs"] = new JsonArray([.. inputs.Select(i => (JsonNode?)JsonValue.Create(i))]),
        ["parameters"] = parameters,
        ["depends_on"] = new JsonArray([.. dependsOn.Select(i => (JsonNode?)JsonValue.Create(i))]),
        ["expect"] = new JsonObject { ["outputs"] = 1, ["media_types"] = new JsonArray(mediaType), ["min_bytes"] = 0 },
    };

    // ------------------------------------------------------------------ results and review (J6 A)

    /// <summary>看結果: the run's pages so far. Not an extraction run (its nodes are not this page's): WORKFLOW_STATE.</summary>
    public Result<ExtractionResult> Results(RunId run) => _s.Locked(() =>
    {
        var info = _s.Orch.GetRun(Me, run);
        if (!info.Ok) return Result<ExtractionResult>.Fail(info.Failure!);
        var plan = _s.Orch.GetPlan(Me, run);
        if (!plan.Ok) return Result<ExtractionResult>.Fail(plan.Failure!);
        bool text = plan.Value.Nodes.Count == 1 && plan.Value.Nodes[0].Id == TextNode;
        bool ocr = plan.Value.Nodes.Count > 0 && plan.Value.Nodes.All(n => OcrNode().IsMatch(n.Id));
        if (!text && !ocr) return Result<ExtractionResult>.Fail(LeafErrors.WorkflowState, "not_an_extraction");
        string first = plan.Value.Nodes[0].Inputs.FirstOrDefault() ?? "";
        if (!first.StartsWith("artifact:", StringComparison.Ordinal) || !LeafIds.TryParse<ArtifactId>(first["artifact:".Length..], out var snapshot))
            return Result<ExtractionResult>.Fail(LeafErrors.WorkflowState, "not_an_extraction");
        SourceInfo? source = null;
        if (_s.Artifacts.GetArtifactLineage(Me, snapshot) is { Ok: true } lineage)
            source = lineage.Value.FirstOrDefault(e => e.Depth == 1 && e.Source is not null)?.Source;
        var pages = new List<ExtractedPage>();
        if (text)
        {
            var node = info.Value.Nodes.First(n => n.NodeId == TextNode);
            if (node.Outputs.Count > 0 && ReadText(node.Outputs[0]) is { } all)
                foreach (var (page, body) in SplitPages(all)) pages.Add(new ExtractedPage(page, body, node.Outputs[0], TextNode, node.Status));
            else pages.Add(new ExtractedPage(1, null, null, TextNode, node.Status));
        }
        else
        {
            foreach (var node in info.Value.Nodes.Where(n => n.NodeId.StartsWith("x-ocr-", StringComparison.Ordinal)))
            {
                int page = int.Parse(node.NodeId["x-ocr-".Length..], CultureInfo.InvariantCulture);
                var render = info.Value.Nodes.First(n => n.NodeId == "x-render-" + I(page));
                string status = render.Status != "done" ? render.Status : node.Status;
                string? body = node.Outputs.Count > 0 ? ReadText(node.Outputs[0]) : null;
                pages.Add(new ExtractedPage(page, body, node.Outputs.Count > 0 ? node.Outputs[0] : null, node.NodeId, status));
            }
        }
        bool approved = info.Value.Nodes.All(n => n.Status == "done");
        var empty = pages.Where(p => p.Text is { } t && t.Trim().Length == 0).Select(p => p.Page).ToList();
        int waiting = info.Value.Nodes.Count(n => n.Status == "review");
        return Result<ExtractionResult>.Success(new ExtractionResult(info.Value, source, snapshot, text ? ExtractMode.TextLayer : ExtractMode.Ocr, pages,
            approved, empty, waiting));
    });

    /// <summary>全部核准 (J6 A): every node waiting for a review is approved by the local person (with its outputs and
    /// QA report as evidence, through <see cref="WorkspaceService.Review"/>), then the run is advanced (OCR: the
    /// approved pictures go to OCR). Returns the run after.</summary>
    public Result<RunInfo> ApproveAll(RunId run) => _s.Locked(() =>
    {
        var info = _s.Orch.GetRun(Me, run);
        if (!info.Ok) return info;
        if (info.Value.Nodes.Any(n => !n.NodeId.StartsWith(NodePrefix, StringComparison.Ordinal)))
            return Result<RunInfo>.Fail(LeafErrors.WorkflowState, "not_an_extraction");
        foreach (var node in info.Value.Nodes.Where(n => n.Status == "review" && n.Task is not null))
        {
            var r = _s.Review(node.Task!.Value, approve: true);
            if (!r.Ok) return Result<RunInfo>.Fail(r.Failure!);
        }
        return Continue(run);
    });

    /// <summary>The owner (the local person) submits this page's runs' nodes that are ready (J4, J8 A: the page calls it
    /// as it reads the tasks). A run of Leaf Chat goes on as Leaf Chat, while it may still write here (S6.36, K5 A). Other runs are left to 繼續 (S6.12). A run handed over, or not owned, is left as is.</summary>
    public Result<RunInfo> Continue(RunId run) => _s.Locked(() =>
    {
        var info = _s.Orch.GetRun(Me, run);
        if (!info.Ok) return info;
        var r = info.Value;
        var owner = r.Owner == LeafChat.ActorId && r.OwnerType == LeafChat.Type ? LeafChat : Me;
        if (r.Owner != owner.ActorId || r.OwnerType != owner.Type || r.Nodes.Any(n => !n.NodeId.StartsWith(NodePrefix, StringComparison.Ordinal))
            || r.Nodes.All(n => n.Status != "ready"))
            return info;
        var advanced = _s.Orch.Advance(owner, run);
        if (owner == LeafChat && !advanced.Ok) return info;          // its permission ended: the run stays where it is
        return advanced.Ok || advanced.Failure!.Error == LeafErrors.WorkflowState ? (advanced.Ok ? advanced : info) : advanced;
    });

    /// <summary><see cref="Continue"/> for every run of the project (the page's two-second read).</summary>
    public void ContinueAll(ProjectId project) => _s.Locked(() =>
    {
        var runs = _s.Orch.ListRuns(Me, project);
        if (runs.Ok)
            foreach (var r in runs.Value.Where(r => r.State is "running" or "waiting_review"))
                _ = Continue(r.Id);
        return Result<bool>.Success(true);
    });

    // ------------------------------------------------------------------ into a note (J6 A)

    /// <summary>插入筆記: only when every node of the run is done (EVIDENCE_REQUIRED not_approved otherwise). Each page
    /// becomes a heading (<paramref name="pageHeading"/>, {0} = the page) and its paragraphs (split at empty lines);
    /// every block carries the source and the artifact it came from. Into <paramref name="note"/> (at the end, one new
    /// version from <paramref name="baseRevision"/>: REVISION_CONFLICT when it changed) or, without one, a new temp
    /// note titled <paramref name="newTitle"/>. Each artifact's hash is checked first (HASH_MISMATCH).</summary>
    public Result<NoteInfo> InsertIntoNote(RunId run, NoteId? note, int baseRevision, string? newTitle, string pageHeading = "第 {0} 頁") => _s.Locked(() =>
    {
        var result = Results(run);
        if (!result.Ok) return Result<NoteInfo>.Fail(result.Failure!);
        var x = result.Value;
        if (!x.AllApproved) return Result<NoteInfo>.Fail(LeafErrors.EvidenceRequired, "not_approved");
        foreach (var a in x.Pages.Select(p => p.Artifact).OfType<ArtifactId>().Distinct())
        {
            var verified = _s.Artifacts.VerifyArtifactHash(Me, a);
            if (!verified.Ok) return Result<NoteInfo>.Fail(verified.Failure!);
            if (verified.Value.Stale) return Result<NoteInfo>.Fail(LeafErrors.ArtifactState, "stale");
        }
        var blocks = Blocks(x, pageHeading);
        if (note is { } id)
        {
            var open = _s.Notes.Open(id);
            if (!open.Ok) return open;
            if (open.Value.ProjectId != x.Run.Project) return Result<NoteInfo>.Fail(LeafErrors.WorkspaceMismatch, "other_project");
            if (NoteEditing.LockOf(open.Value) != NoteLock.None) return Result<NoteInfo>.Fail(LeafErrors.NoteLifecycleDenied, "note");
            return _s.Notes.Save(id, baseRevision, [.. open.Value.Document.Blocks, .. blocks], "insert extraction " + LeafIds.Format(run));
        }
        string title = string.IsNullOrWhiteSpace(newTitle) ? Path.GetFileNameWithoutExtension(x.Source?.RelativePath ?? "") : newTitle.Trim();
        if (title.Length == 0) title = "PDF";
        return _s.Notes.Create(x.Run.Project, title, blocks);
    });

    /// <summary>The blocks for a result (J6 A): per page a level-2 heading and its paragraphs, a paragraph longer than
    /// <see cref="BlockKinds.MaxText"/> cut into pieces. Provenance: the source (when known) and the artifact.</summary>
    internal static List<NoteBlock> Blocks(ExtractionResult x, string pageHeading)
    {
        var list = new List<NoteBlock>();
        foreach (var p in x.Pages.OrderBy(p => p.Page))
        {
            var refs = new List<string>();
            if (x.Source is { } s) refs.Add("source:" + s.Id.Value.ToString("D"));
            if (p.Artifact is { } a) refs.Add("artifact:" + a.Value.ToString("D"));
            list.Add(NoteEditing.Heading(null, string.Format(CultureInfo.InvariantCulture, pageHeading, p.Page), 2) with { ProvenanceRefs = refs });
            string body = (p.Text ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Trim();
            if (body.Length == 0) continue;
            foreach (string para in BlankLines().Split(body))
            {
                string t = para.Trim('\n');
                for (int at = 0; at < t.Length; at += BlockKinds.MaxText)
                    list.Add(NoteEditing.Paragraph(null, t.Substring(at, Math.Min(BlockKinds.MaxText, t.Length - at))) with { ProvenanceRefs = refs });
            }
        }
        return list;
    }

    // ------------------------------------------------------------------ export (J8 A)

    /// <summary>The project folders a note can be exported to: registered read_write (J8 A: none, and the button is off).</summary>
    public Result<IReadOnlyList<RootInfo>> ExportFolders(ProjectId project) => _s.Locked(() =>
    {
        var roots = _s.Reg.ListRoots(Me, project);
        return roots.Ok ? Result<IReadOnlyList<RootInfo>>.Success([.. roots.Value.Where(r => r.Access == RootAccess.ReadWrite)]) : roots;
    });

    /// <summary>匯出…: a run of two nodes, <c>leaf.note-export</c> (the note's current version in
    /// <paramref name="format"/>) then <c>leaf.artifact-export</c> (that text to a new file in <paramref name="root"/>,
    /// under <paramref name="subfolder"/>; the same name gets " (2)"...). The worker does both. A folder that is not
    /// read_write is refused (root_read_only) before anything is recorded.</summary>
    public Result<RunInfo> ExportNote(NoteId note, string format, RootId root, string? subfolder = null) => _s.Locked(() =>
    {
        if (!ExportFormats.Contains(format)) return Result<RunInfo>.Fail(LeafErrors.FieldType, "format");
        var n = _s.NoteStore.GetNote(Me, note);
        if (!n.Ok) return Result<RunInfo>.Fail(n.Failure!);
        var folder = _s.Reg.ResolveRoot(Me, root);
        if (!folder.Ok) return Result<RunInfo>.Fail(folder.Failure!);
        if (folder.Value.ProjectId != n.Value.ProjectId) return Result<RunInfo>.Fail(LeafErrors.WorkspaceMismatch, "other_project");
        if (folder.Value.Access != RootAccess.ReadWrite) return Result<RunInfo>.Fail(LeafErrors.RootReadOnly, "root_read_only");
        // S6.18 (V4 A): Excel needs a table; (V5 A) Word gets the note's pictures as the tool's inputs
        if (format == "xlsx" && !HasTable(n.Value.Document)) return Result<RunInfo>.Fail(LeafErrors.ArtifactFormat, "no_tables");
        var copy = new JsonObject { ["root"] = LeafIds.Format(root), ["file_name"] = FileName(n.Value.Title, format) };
        if (!string.IsNullOrWhiteSpace(subfolder)) copy["subfolder"] = subfolder.Trim();
        var json = new JsonObject
        {
            ["schema"] = WorkflowPlan.Schema,
            ["nodes"] = new JsonArray(
                RenderNode(n.Value, format),
                new JsonObject
                {
                    ["id"] = CopyNode, ["tool"] = StandardTools.ArtifactExport, ["version"] = "1.0.0", ["inputs"] = new JsonArray("node:" + NoteNode + ":0"),
                    ["parameters"] = copy, ["depends_on"] = new JsonArray(NoteNode), ["expect"] = new JsonObject { ["outputs"] = 0, ["min_bytes"] = 0 },
                }),
        };
        return StartExport(n.Value.ProjectId, json);
    });

    /// <summary>The note's current version in <paramref name="format"/>, with the pictures Word needs.</summary>
    private JsonObject RenderNode(NoteInfo note, string format)
    {
        var pictures = new JsonArray();
        if (format == "docx")
            foreach (var id in PictureArtifacts(note.Document)) pictures.Add("artifact:" + LeafIds.Format(id));
        return new JsonObject
        {
            ["id"] = NoteNode, ["tool"] = StandardTools.NoteExport, ["version"] = NoteExportTool.Version, ["inputs"] = pictures,
            ["parameters"] = new JsonObject { ["note"] = LeafIds.Format(note.Id), ["format"] = format }, ["depends_on"] = new JsonArray(),
            ["expect"] = new JsonObject { ["outputs"] = 1, ["min_bytes"] = 0 },
        };
    }

    private Result<RunInfo> StartExport(ProjectId project, JsonObject json)
    {
        var plan = Plan.Parse(json.ToJsonString());
        if (!plan.Ok) return Result<RunInfo>.Fail(plan.Failure!);
        if (_s.Worker.IsEnabled(project))
        {
            var refreshed = _s.Worker.Refresh(project);
            if (!refreshed.Ok) return Result<RunInfo>.Fail(refreshed.Failure!);
        }
        return StartRun(project, plan.Value);
    }

    /// <summary>S6.37: only the note as an artifact, without the copy into a folder (<see cref="ChatFiles.FinishExport"/> does that after
    /// looking at the version).</summary>
    internal Result<RunInfo> RenderNote(NoteInfo note, string format) =>
        StartExport(note.ProjectId, new JsonObject { ["schema"] = WorkflowPlan.Schema, ["nodes"] = new JsonArray(RenderNode(note, format)) });

    /// <summary>S6.18 (V4 A): whether Excel has something to write (a table block).</summary>
    public static bool HasTable(BlockDocument document) => document.Blocks.Any(b => b.Kind == "table" && !b.IsUnknown);

    /// <summary>S6.18 (V5 A): the picture blocks' artifacts Word can embed: ready or approved, not stale, PNG, JPEG,
    /// GIF or BMP, each once, at most 100. The others are written as text by the tool.</summary>
    private IEnumerable<ArtifactId> PictureArtifacts(BlockDocument document)
    {
        var seen = new HashSet<ArtifactId>();
        foreach (var b in document.Blocks.Where(b => b.Kind == "image" && !b.IsUnknown))
        {
            if (seen.Count == 100) yield break;
            if (NoteEditing.Text(b, "artifact_ref") is not { Length: > 9 } r || !LeafIds.TryParse<ArtifactId>(r["artifact:".Length..], out var id) || !seen.Add(id)) continue;
            if (_s.Artifacts.GetArtifact(Me, id) is { Ok: true } a && a.Value is { Stale: false, State: ArtifactState.Ready or ArtifactState.Approved }
                && NoteExportTool.PictureTypes.Contains(a.Value.MediaType))
                yield return id;
            else seen.Remove(id);
        }
    }

    /// <summary>An export run's file once its copy node is done: the export recorded on the note-export artifact (ART-03:
    /// the file's SHA-256 must still be the artifact's; HASH_MISMATCH otherwise).</summary>
    public Result<NoteExportResult> ExportResult(RunId run) => _s.Locked(() =>
    {
        var info = _s.Orch.GetRun(Me, run);
        if (!info.Ok) return Result<NoteExportResult>.Fail(info.Failure!);
        var note = info.Value.Nodes.FirstOrDefault(n => n.NodeId == NoteNode);
        var copy = info.Value.Nodes.FirstOrDefault(n => n.NodeId == CopyNode);
        if (note is null || copy is null || info.Value.Nodes.Count != 2) return Result<NoteExportResult>.Fail(LeafErrors.WorkflowState, "not_an_export");
        if (copy.Status != "done" || note.Outputs.Count == 0) return Result<NoteExportResult>.Success(new NoteExportResult(info.Value, null, null, null, null));
        var artifact = _s.Artifacts.GetArtifact(Me, note.Outputs[0]);
        if (!artifact.Ok) return Result<NoteExportResult>.Fail(artifact.Failure!);
        var rows = _s.Reg.Reading(() => Result<List<string?[]>>.Success(_s.Reg.Connection.Query(
            "SELECT detail FROM artifact_events WHERE artifact_id = ? AND kind = 'exported' ORDER BY rowid DESC LIMIT 1", LeafIds.Format(note.Outputs[0]))));
        if (!rows.Ok) return Result<NoteExportResult>.Fail(rows.Failure!);
        string detail = rows.Value.Count > 0 ? rows.Value[0][0] ?? "" : "";
        int bar = detail.IndexOf('|');
        if (bar < 0 || !LeafIds.TryParse<RootId>(detail[..bar], out var root))
            return Result<NoteExportResult>.Fail(LeafErrors.WorkflowState, "no_export");
        string relative = detail[(bar + 1)..];
        var folder = _s.Reg.ResolveRoot(Me, root);
        if (!folder.Ok) return Result<NoteExportResult>.Fail(folder.Failure!);
        Result<string> full;
        try { full = Names.Inside(folder.Value.Path, relative); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<NoteExportResult>.Fail(LeafErrors.SourceUnstable, "cannot_read"); }
        if (!full.Ok) return Result<NoteExportResult>.Fail(full.Failure!);
        string sha;
        try { sha = Names.HashFile(full.Value).Sha; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<NoteExportResult>.Fail(LeafErrors.SourceUnstable, "cannot_read"); }
        if (sha != artifact.Value.Sha256) return Result<NoteExportResult>.Fail(LeafErrors.HashMismatch, "export");
        return Result<NoteExportResult>.Success(new NoteExportResult(info.Value, root, relative, full.Value, sha));
    });

    /// <summary>S6.15 (K8 A, 開啟證據): the task whose step made <paramref name="artifact"/>, and when it was a workflow
    /// node, the run, the node and the node's QA report. Null when no task made it (a snapshot, a picture put in by hand).</summary>
    public Result<ArtifactOrigin?> MadeBy(ArtifactId artifact) => _s.Locked(() =>
    {
        var a = _s.Artifacts.GetArtifact(Me, artifact);
        if (!a.Ok) return Result<ArtifactOrigin?>.Fail(a.Failure!);
        string id = LeafIds.Format(artifact);
        var candidates = _s.Reg.Reading(() => Result<List<string?[]>>.Success(_s.Reg.Connection.Query(
            "SELECT DISTINCT s.task_id FROM task_steps s JOIN tasks t ON t.id = s.task_id WHERE t.project_id = ? AND instr(s.output_refs, ?) > 0",
            LeafIds.Format(a.Value.ProjectId), id)));
        if (!candidates.Ok) return Result<ArtifactOrigin?>.Fail(candidates.Failure!);
        foreach (var row in candidates.Value)
        {
            if (!LeafIds.TryParse<TaskId>(row[0], out var task)) continue;
            var steps = _s.Tasks.GetSteps(Me, task);
            if (!steps.Ok || !steps.Value.Any(s => s.Outputs.Contains(artifact))) continue;
            var info = _s.Tasks.GetTask(Me, task);
            if (!info.Ok) continue;
            var node = _s.Reg.Reading(() => Result<List<string?[]>>.Success(_s.Reg.Connection.Query(
                "SELECT run_id, node_id FROM workflow_node_tasks WHERE task_id = ?", LeafIds.Format(task))));
            RunId? run = null;
            string? nodeId = null;
            ArtifactId? qa = null;
            if (node.Ok && node.Value.Count > 0 && LeafIds.TryParse<RunId>(node.Value[0][0], out var r))
            {
                run = r;
                nodeId = node.Value[0][1];
                if (_s.Orch.GetRun(Me, r) is { Ok: true } detail)
                    qa = detail.Value.Nodes.FirstOrDefault(n => n.Task == task)?.Qa;
            }
            return Result<ArtifactOrigin?>.Success(new ArtifactOrigin(artifact, task, info.Value.State, run, nodeId, qa));
        }
        return Result<ArtifactOrigin?>.Success(null);
    });

    /// <summary>The exported file's name: the note's title without characters a file name cannot have, and the format's
    /// extension. S6.15 (K7 A): the same name a link to the note points at (<see cref="BlockCopy.LinkFileName"/>), so
    /// notes exported into one folder link to each other.</summary>
    internal static string FileName(string title, string format) => BlockCopy.LinkFileName(title) + NoteExportTool.Extension(format);

    // ------------------------------------------------------------------ helpers

    /// <summary>The one place this page starts a run (WS12): the orchestrator checks the plan again and submits its
    /// first nodes as the local person.</summary>
    private Result<RunInfo> StartRun(ProjectId project, WorkflowPlan plan) => _s.Orch.Start(Me, project, plan);

    /// <summary>A text artifact's content (null when it cannot be read: the page shows the node's state instead).</summary>
    private string? ReadText(ArtifactId id)
    {
        var open = _s.Artifacts.OpenRead(Me, id);
        if (!open.Ok) return null;
        using var stream = open.Value;
        using var reader = new StreamReader(stream, new UTF8Encoding(false, false));
        return reader.ReadToEnd();
    }

    /// <summary>The engine's text output split at its <c>--- page N ---</c> lines (text before the first is page 1).</summary>
    internal static List<(int Page, string Text)> SplitPages(string all)
    {
        var list = new List<(int, string)>();
        var marks = PageLine().Matches(all.Replace("\r\n", "\n", StringComparison.Ordinal));
        string text = all.Replace("\r\n", "\n", StringComparison.Ordinal);
        if (marks.Count == 0) return [(1, text)];
        for (int i = 0; i < marks.Count; i++)
        {
            int start = marks[i].Index + marks[i].Length, end = i + 1 < marks.Count ? marks[i + 1].Index : text.Length;
            list.Add((int.Parse(marks[i].Groups[1].Value, CultureInfo.InvariantCulture), text[start..end].Trim('\n')));
        }
        return list;
    }

    private static string I(int n) => n.ToString(CultureInfo.InvariantCulture);
}
