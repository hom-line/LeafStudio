using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Search;
using Leaf.Workspace;

namespace Leaf.Bridge;

/// <summary>S6.34 (H4, H5 A): the actions. Each one is given parameters that fit its schema and a project Leaf Chat may read.
/// S6.35 (Q1 A): <see cref="Prepare"/> makes a draft or a proposal (S6.36: an artifact, an extraction), for a project where it may; nothing here changes a note. What
/// a note or a file says is only text: it never decides anything.</summary>
internal sealed class BridgeActions(BridgeStore store, IStudioPort port, ChatUploads? uploads = null)
{
    public const int MaxSelection = 4000;

    internal sealed class Stop(BridgeFault fault) : Exception(fault.Code)
    {
        public BridgeFault Fault { get; } = fault;
    }

    private static T Must<T>(Result<T> r) => r.Ok ? r.Value : throw new Stop(BridgeFault.Of(r.Failure!));

    /// <summary>Actions that work without a project.</summary>
    public static bool NeedsProject(string action) => action is not ("studio.context.get" or "project.list" or "view.open");

    /// <summary>What the action names, for the record: kinds and IDs only.</summary>
    public static string Targets(string action, JsonObject input)
    {
        string? target = action is "note.read" or "note.propose" or "note.export" ? "note:" + (string?)input["noteId"]
            : action is "task.get" or "task.cancel" ? (string?)input["kind"] + ":" + (string?)input["id"]
            : action is "extract.start" or "translate.prepare" ? "source:" + (string?)input["sourceId"]
            : action == "skill.read" ? "skill:" + (string?)input["rootId"] + "/" + (string?)input["skill"]
            : input["item"] is JsonObject item ? (string?)item["kind"] + ":" + (string?)item["id"] : null;
        // S6.39: a Skill's folder name is the project's text: written as JSON, not put together by hand
        return target is null ? "[]" : BridgeContract.Text(new JsonArray(target));
    }

    public async Task<(JsonObject Output, string Summary)> Run(string action, ProjectInfo? project, JsonObject input, bool cloud, CancellationToken cancel, Guid caller = default) => action switch
    {
        "studio.context.get" => (await Context(cloud, cancel).ConfigureAwait(false), "ok"),
        "project.list" => Projects(cloud),
        "project.content.list" => await Content(project!, input, cancel).ConfigureAwait(false),
        "search.query" => Search(project!, input),
        "knowledge.retrieve" => Knowledge(project!, input),
        "note.read" => Note(project!, input),
        "content.read_text" => ReadText(project!, input, cancel),
        "skill.list" => Skills(project!, cancel),
        "skill.read" => Skill(project!, input, cancel),
        "task.get" => (string)input["kind"]! == "run" ? State(project!, RunId.FromGuid(Guid.Parse((string)input["id"]!))) : State(project!, TaskId.FromGuid(Guid.Parse((string)input["id"]!))),
        "view.open" => await Open(project, input, cancel).ConfigureAwait(false),
        "translate.prepare" => await PrepareTranslation(project!, input, caller, cancel).ConfigureAwait(false),
        "translate.status" => TranslationState(await port.TranslationState(project!.Id, caller, cancel).ConfigureAwait(false)),
        _ => throw new Stop(new BridgeFault(BridgeFault.Unsupported, "action")),
    };

    private string Access(ProjectInfo p) => store.Editable(p.Id) ? "edit" : "read";

    private static int Int(JsonObject input, string name, int otherwise) => (int?)input[name] ?? otherwise;

    private static JsonObject Item(string kind, Guid id, string name, string? path = null)
    {
        var o = new JsonObject { ["kind"] = kind, ["id"] = id.ToString("D"), ["name"] = name };
        if (path is not null) o["relativePath"] = path;
        return o;
    }

    private static JsonObject Item(ContentItem c) => c.Kind == SearchKind.Source
        ? Item("source", c.Id, Path.GetFileName(c.Name), c.Name.Replace('\\', '/')) : Item("artifact", c.Id, c.Name);

    // ------------------------------------------------------------------ drafts and proposals (S6.35)

    /// <summary>What was checked before the transaction: the new thing's ID, for the record, and the write itself. <see cref="Before"/>: what
    /// takes a while, after the record and before the transaction. <see cref="Answer"/>: for an action that adds nothing.</summary>
    internal sealed record Planned(string Targets, Action Write, Func<CancellationToken, Task>? Before = null, Func<(JsonObject Output, string Summary)>? Answer = null,
        Action? After = null);

    /// <summary>The <c>sources</c> of a draft or an artifact: of this project only.</summary>
    private List<(string Kind, Guid Id)> Sources(ProjectInfo project, JsonObject input)
    {
        var sources = (input["sources"] as JsonArray ?? []).Select(s => (Kind: (string)s!["kind"]!, Id: Guid.Parse((string)s["id"]!))).Distinct().ToList();
        foreach (var (kind, item) in sources)
        {
            if (kind is "file" or "note") throw new Stop(new BridgeFault(BridgeFault.Unsupported, kind));
            Find(project, kind, item);
        }
        return sources;
    }

    public Planned Prepare(string action, ProjectInfo project, JsonObject input, Guid pairing, object? owner = null)
    {
        if (action == "artifact.save") return Save(project, input, owner);
        if (action == "extract.start") return Extract(project, input);
        if (action == "task.cancel") return Cancel(project, input, pairing);
        if (action is "image.remove_background" or "pdf.merge") return Made(project, input, action == "pdf.merge");
        if (action == "note.create_draft")
        {
            var id = LeafIds.New<NoteId>();
            var blocks = Read((string)input["markdown"]!);
            var sources = Sources(project, input);
            // where the draft comes from is written at its first block
            if (sources.Count > 0) blocks[0] = blocks[0] with { ProvenanceRefs = [.. sources.Select(s => s.Kind + ":" + s.Id.ToString("D"))] };
            return new Planned("[\"draft:" + LeafIds.Format(id) + "\"]", () => Must(store.AddDraft(project.Id, id, (string)input["title"]!, new BlockDocument(blocks))));
        }
        var note = Must(store.Note(project.Id, NoteId.FromGuid(Guid.Parse((string)input["noteId"]!))));
        if (NoteEditing.LockOf(note) != NoteLock.None) throw new Stop(BridgeFault.Of(new Failure(LeafErrors.NoteLifecycleDenied, "kind")));
        int revision = (int)input["baseRevision"]!;
        if (revision != note.Revision) throw new Stop(BridgeFault.Of(new Failure(LeafErrors.RevisionConflict, "current " + note.Revision)));
        var changed = Edited(note.Document, (JsonArray)input["edits"]!);
        var proposal = Guid.CreateVersion7();
        return new Planned("[\"note:" + LeafIds.Format(note.Id) + "\",\"proposal:" + proposal.ToString("D") + "\"]", () => Must(store.AddProposal(note.Id, revision, changed, proposal)));
    }

    /// <summary>The answer for what <paramref name="targets"/> names.</summary>
    public static (JsonObject Output, string Summary) Written(string action, string targets)
    {
        string id = Made(targets).Id.ToString("D");
        return action switch
        {
            "note.create_draft" => (new JsonObject { ["noteId"] = id, ["revision"] = 1 }, "The draft is saved. The person decides whether to keep it."),
            "artifact.save" => (new JsonObject { ["artifactId"] = id, ["state"] = "review_required" }, "The artifact is saved. The person decides whether to keep it."),
            "extract.start" => (new JsonObject { ["runId"] = id }, "The extraction has started. The person reviews the results."),
            "image.remove_background" or "pdf.merge" => (new JsonObject { ["artifactId"] = id, ["state"] = "review_required" }, "The new file is saved as an artifact. The person decides whether to keep it."),
            _ => (new JsonObject { ["proposalId"] = id, ["state"] = "open" }, "The proposal waits for the person. The note has not changed."),
        };
    }

    /// <summary>The new thing in a record's targets.</summary>
    public static (string Kind, Guid Id) Made(string targets)
    {
        string[] last = ((string)((JsonArray)JsonNode.Parse(targets)!)[^1]!).Split(':');
        return (last[0], Guid.Parse(last[1]));
    }

    // ------------------------------------------------------------------ artifacts, extractions, tasks (S6.36)

    /// <summary>K3 A: the only kinds of file, each with its own extension.</summary>
    private static readonly Dictionary<string, string> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        [".md"] = "text/markdown", [".txt"] = "text/plain", [".csv"] = "text/csv", [".json"] = "application/json", [".html"] = "text/html", [".svg"] = "image/svg+xml",
        // S6.38 (U1 A): sent in pieces, never as text
        [".png"] = "image/png", [".jpg"] = "image/jpeg", [".jpeg"] = "image/jpeg", [".pdf"] = "application/pdf",
    };

    /// <summary>S6.38: a kind that comes as an upload.</summary>
    internal static bool IsUploaded(string mediaType) => ChatUploads.Kinds.Contains(mediaType);

    /// <summary>A name Windows opens as what it looks like: one of the extensions at its very end, no device name, and no characters that
    /// are not seen or that turn the text around.</summary>
    internal static bool IsSafeName(string name, string mediaType) =>
        Names.IsFileName(name) && Kinds.TryGetValue(Path.GetExtension(name), out var kind) && kind == mediaType && Path.GetFileNameWithoutExtension(name).Trim(' ', '.').Length > 0
        && ChatFiles.Readable(name) && name.IsNormalized();

    private Planned Save(ProjectInfo project, JsonObject input, object? owner)
    {
        string name = (string)input["fileName"]!, kind = (string)input["mediaType"]!;
        // S6.38: text for the six kinds of text, an upload for a picture or a PDF; never both
        bool uploaded = IsUploaded(kind);
        if (input.ContainsKey("text") == uploaded || input.ContainsKey("uploadId") != uploaded)
            throw new Stop(new BridgeFault(BridgeFault.Schema, uploaded ? "input.uploadId" : "input.text"));
        if (!IsSafeName(name, kind)) throw new Stop(BridgeFault.Of(new Failure(LeafErrors.FileNameInvalid, "fileName")));
        var links = Sources(project, input).Select(s => s.Kind == "source" ? new ProvenanceLink(Relation.DerivedFrom, SourceId.FromGuid(s.Id), null)
            : new ProvenanceLink(Relation.DerivedFrom, null, ArtifactId.FromGuid(s.Id))).ToList();
        var id = LeafIds.New<ArtifactId>();
        string targets = "[\"artifact:" + LeafIds.Format(id) + "\"]";
        if (!uploaded) return new Planned(targets, () => Must(store.AddArtifact(project.Id, id, name, kind, (string)input["text"]!, links)));

        var upload = Guid.Parse((string)input["uploadId"]!);
        Stream Content(bool claim)
        {
            // another connection's, an unfinished, an expired, a used one or one being saved: all the same answer
            var opened = uploads is null || owner is null ? Result<(ChatUploads.Ready, Stream)>.Fail(LeafErrors.ArtifactState, "upload") : uploads.Open(upload, owner, claim);
            if (!opened.Ok) throw new Stop(BridgeFault.Of(opened.Failure!));
            var (what, content) = opened.Value;
            if (what.Project != project.Id || what.Kind != kind)
            {
                content.Dispose();
                if (claim) uploads!.Release(upload);
                throw new Stop(BridgeFault.Of(new Failure(LeafErrors.ArtifactState, "upload")));
            }
            return content;
        }
        Content(false).Dispose();
        // after agy's review: claimed inside the transaction, so that two saves at once cannot both use it
        return new Planned(targets, () =>
        {
            using var content = Content(true);
            try { Must(store.AddArtifact(project.Id, id, name, kind, content, links)); }
            catch
            {
                uploads!.Release(upload);
                throw;
            }
        }, After: () => uploads!.Done(upload));
    }

    /// <summary>The longest picture or PDF a tool of S6.45 makes (as an upload, S6.38).</summary>
    public const long MaxMadeBytes = 50L << 20;

    /// <summary>S6.45 (U6 A): 去背 (one picture source → a PNG) or 合併 PDF (PDF and picture sources, in that order → a PDF). Leaf Studio makes the
    /// file from checked copies of the sources (<see cref="IStudioPort.RemoveBackground"/>, <see cref="IStudioPort.MergePdf"/>) before the
    /// transaction; it is added as a new artifact to review. The sources are never changed.</summary>
    private Planned Made(ProjectInfo project, JsonObject input, bool merge)
    {
        List<Guid> ids = merge ? [.. ((JsonArray)input["sourceIds"]!).Select(n => Guid.Parse((string)n!))] : [Guid.Parse((string)input["sourceId"]!)];
        var items = ids.Select(i => Find(project, "source", i)).ToList();
        static bool Picture(ContentItem c) => c.MediaType is "image/png" or "image/jpeg" or "image/bmp" or "image/webp" or "image/tiff" or "image/gif";
        // agy S6.45 #5: 去背 reads what ⑥'s picture reader reads (PNG, JPEG, WebP)
        static bool Readable(ContentItem c) => c.MediaType is "image/png" or "image/jpeg" or "image/webp";
        foreach (var c in items)
            if (merge ? !(Picture(c) || c.MediaType == "application/pdf") : !Readable(c))
                throw new Stop(BridgeFault.Of(new Failure(LeafErrors.ArtifactFormat, merge ? "not_pdf_or_picture" : "not_a_picture")));
        string kind = merge ? "application/pdf" : "image/png", extension = merge ? ".pdf" : ".png";
        string name = (string?)input["fileName"] ?? Path.GetFileNameWithoutExtension(items[0].Name) + (merge ? "-合併" : "-去背");
        if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) name += extension;
        if (!IsSafeName(name, kind)) throw new Stop(BridgeFault.Of(new Failure(LeafErrors.FileNameInvalid, "fileName")));
        var links = ids.Select(i => new ProvenanceLink(Relation.DerivedFrom, SourceId.FromGuid(i), null)).ToList();
        var id = LeafIds.New<ArtifactId>();
        string targets = BridgeContract.Text(new JsonArray([.. ids.Select(i => (JsonNode)("source:" + i.ToString("D"))), "artifact:" + LeafIds.Format(id)]));
        Stream? made = null;
        void Drop()
        {
            made?.Dispose();
            made = null;
        }
        return new Planned(targets, () =>
        {
            try { Must(store.AddArtifact(project.Id, id, name, kind, made!, links)); }
            finally { Drop(); }
        }, async cancel =>
        {
            var sources = ids.Select(SourceId.FromGuid).ToList();
            var result = merge ? await port.MergePdf(project.Id, sources, cancel).ConfigureAwait(false) : await port.RemoveBackground(project.Id, sources[0], cancel).ConfigureAwait(false);
            made = Must(result);
            if (made.Length is 0 or > MaxMadeBytes)
            {
                Drop();
                throw new Stop(BridgeFault.Of(new Failure(LeafErrors.ArtifactTooLarge, "max " + MaxMadeBytes)));
            }
            made.Position = 0;
        }, After: Drop);
    }

    /// <summary>K5 A: the person's rules for 擷取文字, as Leaf Chat, with the local worker on.</summary>
    private Planned Extract(ProjectInfo project, JsonObject input)
    {
        var source = Guid.Parse((string)input["sourceId"]!);
        if (Find(project, "source", source).MediaType != "application/pdf") throw new Stop(BridgeFault.Of(new Failure(LeafErrors.ArtifactFormat, "not_a_pdf")));
        int first = Int(input, "firstPage", 1);
        var request = new ExtractRequest(SourceId.FromGuid(source), (string?)input["mode"] switch { "ocr" => ExtractMode.Ocr, "text_layer" => ExtractMode.TextLayer, _ => ExtractMode.Auto },
            first, Int(input, "lastPage", first), (string?)input["languages"] ?? "chi_tra+eng");
        Must(Extraction.Wrong(request));
        var id = LeafIds.New<RunId>();
        ArtifactId snapshot = default;
        return new Planned("[\"source:" + source.ToString("D") + "\",\"run:" + LeafIds.Format(id) + "\"]", () => Must(store.AddRun(project.Id, id, Extraction.PlanJson(request, snapshot))),
            async cancel =>
            {
                if (store.CannotRun(project.Id) is { } no) throw new Stop(no);          // before a long copy
                var made = await port.Snapshot(project.Id, request.Source, cancel).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                snapshot = Must(made);
            });
    }

    /// <summary>Only an extraction this pairing started. Cancelled already: the same answer.</summary>
    private Planned Cancel(ProjectInfo project, JsonObject input, Guid pairing)
    {
        if ((string)input["kind"]! != "run") throw new Stop(new BridgeFault(BridgeFault.Unsupported, "task"));
        var id = RunId.FromGuid(Guid.Parse((string)input["id"]!));
        Must(store.Run(project.Id, id));
        if (!store.Started(pairing, id)) throw new Stop(BridgeFault.Of(new Failure(LeafErrors.RegistryAccessDenied, "not_its_own")));
        return new Planned("[\"run:" + LeafIds.Format(id) + "\"]", () =>
        {
            if (Must(store.Run(project.Id, id)).State != "cancelled") Must(store.CancelRun(id));
        }, Answer: () => State(project, id));
    }

    private static void Must(Failure? failure)
    {
        if (failure is not null) throw new Stop(BridgeFault.Of(failure));
    }

    private static JsonArray Ids(IEnumerable<ArtifactId> ids) => new([.. ids.Distinct().Select(a => (JsonNode)LeafIds.Format(a))]);

    private (JsonObject, string) State(ProjectInfo project, RunId id)
    {
        var run = Must(store.Run(project.Id, id));
        string? error = run.Nodes.Where(n => n.Status == "failed" && n.Task is not null).Select(n => store.Task(project.Id, n.Task!.Value) is { Ok: true } t ? t.Value.Task.ErrorCode : null).FirstOrDefault(c => c is not null);
        return (new JsonObject
        {
            ["id"] = LeafIds.Format(id), ["state"] = run.State, ["done"] = run.Nodes.Count(n => n.Status == "done"), ["total"] = run.Nodes.Count,
            ["artifactIds"] = Ids(run.Nodes.SelectMany(n => n.Outputs)), ["errorCode"] = error,
        }, run.State);
    }

    private (JsonObject, string) State(ProjectInfo project, TaskId id)
    {
        var (task, steps) = Must(store.Task(project.Id, id));
        string state = LeafJson.Snake(task.State.ToString());
        return (new JsonObject
        {
            ["id"] = LeafIds.Format(id), ["state"] = state, ["done"] = steps.Count(s => s.Done), ["total"] = steps.Count,
            ["artifactIds"] = Ids(steps.SelectMany(s => s.Outputs)), ["errorCode"] = task.ErrorCode,
        }, state);
    }

    /// <summary>Markdown as blocks, by the rules of 匯入. Addresses and pictures in it are only text.</summary>
    private static List<NoteBlock> Read(string markdown)
    {
        var read = Must(FileImport.Markdown(markdown)).Blocks.ToList();
        return read.Count > 0 ? read : throw new Stop(new BridgeFault(BridgeFault.Schema, "input.markdown"));
    }

    /// <summary>The document with the edits. The IDs are those of the version it is based on, each changed once. Only plain
    /// blocks of text are replaced or removed: not one with a link to a note or a source, which would be lost (Q5 A).</summary>
    private static BlockDocument Edited(BlockDocument document, JsonArray edits)
    {
        var blocks = document.Blocks.ToDictionary(b => b.Id);
        var now = new Dictionary<Guid, List<NoteBlock>>();                 // what stands in a block's place
        var after = new Dictionary<Guid, List<NoteBlock>>();               // Empty: at the start
        foreach (var e in edits)
        {
            string op = (string)e!["op"]!;
            string? at = (string?)e[op == "insert" ? "afterBlockId" : "blockId"];
            var id = at is null ? Guid.Empty : Guid.Parse(at);
            if (at is not null && !blocks.ContainsKey(id)) throw new Stop(BridgeFault.Of(new Failure(LeafErrors.RegistryNotFound, "block")));
            if (op == "insert")
            {
                if (!after.TryGetValue(id, out var more)) after[id] = more = [];
                more.AddRange(Read((string)e["markdown"]!));
                continue;
            }
            var old = blocks[id];
            if (old.IsUnknown || !NoteEditing.EditableKinds.Contains(old.Kind) || old.ProvenanceRefs is { Count: > 0 } || BlockKinds.NoteLinks(old).Any())
                throw new Stop(BridgeFault.Of(new Failure(LeafErrors.BlockReadOnly, at!)));
            var made = op == "replace" ? Read((string)e["markdown"]!) : [];
            if (made.Count > 0) made[0] = made[0] with { Id = id };          // the same block, changed
            if (!now.TryAdd(id, made)) throw new Stop(new BridgeFault(BridgeFault.Schema, "input.edits.blockId"));
        }
        var all = new List<NoteBlock>(after.GetValueOrDefault(Guid.Empty) ?? []);
        foreach (var b in document.Blocks)
        {
            all.AddRange(now.GetValueOrDefault(b.Id) ?? [b]);
            all.AddRange(after.GetValueOrDefault(b.Id) ?? []);
        }
        var result = new BlockDocument(all);
        return DocumentJson.Write(result) != DocumentJson.Write(document) ? result : throw new Stop(new BridgeFault(BridgeFault.Schema, "input.edits.same"));
    }

    // ------------------------------------------------------------------ the window

    /// <summary>The page always; the project, the note, the selected text and the rest only for a project Leaf Chat may read
    /// (<paramref name="cloud"/>: with a cloud model).</summary>
    public async Task<JsonObject> Context(bool cloud, CancellationToken cancel)
    {
        var view = await port.View(cancel).ConfigureAwait(false);
        var o = new JsonObject
        {
            ["schema"] = "leaf.studio-context/1", ["snapshotId"] = Guid.CreateVersion7().ToString("D"), ["capturedAt"] = Cut.Iso(DateTimeOffset.UtcNow),
            ["page"] = new JsonObject { ["key"] = view.Page, ["title"] = view.Title },
            ["workspace"] = null, ["project"] = null, ["openNote"] = null, ["openFile"] = null,
            ["selection"] = new JsonObject { ["kind"] = "none" }, ["roots"] = new JsonArray(), ["runningTasks"] = new JsonArray(),
            ["availableActions"] = new JsonArray([.. BridgeContract.Actions.Select(a => (JsonNode)a)]),
            ["ui"] = Ui(view),
        };
        if (view.Project is not { } id || !LeafIds.TryFrom<ProjectId>(id, out var projectId)) return o;
        if (!Must(store.Allowed(cloud)).TryGetValue(projectId, out var project)) return o;
        if (store.WorkspaceOf(project, out string workspace) is { } ws) o["workspace"] = new JsonObject { ["id"] = LeafIds.Format(ws), ["name"] = workspace };
        o["project"] = new JsonObject
        {
            ["id"] = LeafIds.Format(project.Id), ["name"] = project.Name, ["archived"] = false, ["access"] = Access(project),
            ["cloudAllowed"] = cloud || Must(store.Allowed(true)).ContainsKey(projectId),
        };
        // only the folder's name: never where it is on the disk
        o["roots"] = new JsonArray([.. Must(store.Roots(projectId)).Select(r => (JsonNode)new JsonObject
        {
            ["id"] = LeafIds.Format(r.Id), ["name"] = Path.GetFileName(r.Path.TrimEnd('\\')), ["access"] = r.Access == RootAccess.Read ? "read" : "read_write",
        })]);
        o["runningTasks"] = new JsonArray([.. Must(store.Running(projectId)).Select(t => (JsonNode)new JsonObject { ["id"] = t.Id, ["type"] = t.Type, ["state"] = t.State })]);
        if (view.Note is not { } noteId || store.Note(projectId, NoteId.FromGuid(noteId)) is not { Ok: true } note) return o;
        o["openNote"] = new JsonObject
        {
            ["id"] = noteId.ToString("D"), ["title"] = note.Value.Title, ["revision"] = note.Value.Revision,
            ["lifecycle"] = LeafJson.Snake(note.Value.Lifecycle.ToString()), ["dirty"] = view.Dirty,
        };
        if (view.Selection is { Text.Length: > 0 } s)
            o["selection"] = new JsonObject
            {
                ["kind"] = "text", ["noteId"] = noteId.ToString("D"), ["blockId"] = s.Block.ToString("D"), ["start"] = s.Start, ["end"] = s.End,
                ["text"] = Cut.Text(s.Text, 0, MaxSelection), ["truncated"] = s.Text.Length > MaxSelection,
            };
        return o;
    }

    public static JsonObject Ui(StudioView view) => new()
    {
        ["theme"] = view.Dark ? "dark" : "light", ["locale"] = view.Locale, ["largeText"] = view.LargeText,
    };

    private async Task<(JsonObject, string)> Open(ProjectInfo? project, JsonObject input, CancellationToken cancel)
    {
        string page = (string)input["page"]!;
        string? kind = null;
        string name = project?.Name ?? "";
        var id = Guid.Empty;
        if (input["item"] is JsonObject item)
        {
            if (project is null) throw new Stop(new BridgeFault(BridgeFault.Schema, "input.projectId"));
            kind = (string)item["kind"]!;
            id = Guid.Parse((string)item["id"]!);
            name = kind switch
            {
                "note" => Must(store.Note(project.Id, NoteId.FromGuid(id))).Title,
                "file" => throw new Stop(new BridgeFault(BridgeFault.Unsupported, "file")),
                _ => Path.GetFileName(Find(project, kind, id).Name),
            };
        }
        if (project is not null && page != "projects") throw new Stop(new BridgeFault(BridgeFault.Schema, "input.page"));
        if (!await port.Open(page, project?.Id.Value, kind, id, name, cancel).ConfigureAwait(false)) throw new Stop(new BridgeFault(BridgeFault.Busy, "", true));
        return (new JsonObject { ["page"] = page, ["snapshotId"] = Guid.CreateVersion7().ToString("D") }, "opened");
    }

    // ------------------------------------------------------------------ ④ 翻譯 (S6.41, T1-T6 A)

    /// <summary>A source of this project into ④; ④ checks the file (its kind, that it has not changed, that its text may be copied) and that
    /// it holds nothing of the person's. Nothing is translated.</summary>
    private async Task<(JsonObject, string)> PrepareTranslation(ProjectInfo project, JsonObject input, Guid caller, CancellationToken cancel)
    {
        var source = Find(project, "source", Guid.Parse((string)input["sourceId"]!));
        if (!ContentText.EngineMayRead(source)) throw new Stop(new BridgeFault(BridgeFault.NotReadable, "kind"));
        var answer = await port.PrepareTranslation(project.Id, source, caller, cancel).ConfigureAwait(false);
        if (answer.Fault is { } fault) throw new Stop(new BridgeFault(fault, answer.Detail, fault == BridgeFault.Busy));
        var s = answer.State!;
        return (new JsonObject { ["pages"] = s.Pages, ["targetLang"] = s.TargetLang, ["engine"] = s.Engine },
            "Loaded in 4 (translate). Nothing is translated until the person presses 翻譯.");
    }

    private static (JsonObject, string) TranslationState(TranslateState s) => s.Open
        ? (new JsonObject
        {
            ["open"] = true, ["pages"] = s.Pages, ["done"] = s.Done, ["total"] = s.Total, ["translating"] = s.Translating, ["targetLang"] = s.TargetLang, ["engine"] = s.Engine,
        }, "ok")
        : (new JsonObject { ["open"] = false }, "4 (translate) holds nothing this program loaded");

    // ------------------------------------------------------------------ projects and their content

    private (JsonObject, string) Projects(bool cloud)
    {
        var all = Must(store.Allowed(cloud));
        return (new JsonObject
        {
            ["projects"] = new JsonArray([.. all.Values.Select(p => (JsonNode)new JsonObject
            {
                ["id"] = LeafIds.Format(p.Id), ["name"] = p.Name, ["workspaceId"] = LeafIds.Format(p.WorkspaceId),
                ["parentId"] = p.ParentId is { } q && all.ContainsKey(q) ? LeafIds.Format(q) : null, ["access"] = Access(p), ["archived"] = false,
            })]),
        }, all.Count + " projects");
    }

    private async Task<(JsonObject, string)> Content(ProjectInfo project, JsonObject input, CancellationToken cancel)
    {
        var kinds = (input["kinds"] as JsonArray)?.Select(k => (string)k!).ToList() ?? ["note", "artifact", "source"];
        if (!kinds.Contains("file") && (input["rootId"] is not null || input["folder"] is not null) || input["rootId"] is null && input["folder"] is not null) throw new Stop(new BridgeFault(BridgeFault.Schema, "input.kinds"));
        var items = new List<JsonObject>();
        if (kinds.Contains("file")) items.AddRange(await Files(project, input, cancel).ConfigureAwait(false));
        if (kinds.Contains("note")) items.AddRange(Must(store.Notes(project.Id)).OrderBy(n => n.Title, StringComparer.Ordinal).ThenBy(n => n.Id.Value).Select(n => Item("note", n.Id.Value, n.Title)));
        if (kinds.Contains("artifact") || kinds.Contains("source"))
            items.AddRange(Must(store.Content(project.Id)).Where(c => kinds.Contains(c.Kind == SearchKind.Source ? "source" : "artifact")).Select(Item));
        return (new JsonObject { ["items"] = new JsonArray([.. items.Skip(Int(input, "offset", 0)).Take(Int(input, "limit", 30))]), ["total"] = items.Count }, items.Count + " items");
    }

    /// <summary>S6.37 (Y3 A): without <c>rootId</c> the writable folders of the project, with it what is in one (names, sizes and times). A file
    /// has no ID of its own: <c>id</c> is that of its project folder.</summary>
    private async Task<List<JsonObject>> Files(ProjectInfo project, JsonObject input, CancellationToken cancel)
    {
        if (!store.Editable(project.Id)) throw new Stop(BridgeStore.NoWrite);
        var roots = Must(store.Roots(project.Id)).Where(r => r.Access == RootAccess.ReadWrite).ToList();
        if (input["rootId"] is null)
            return [.. roots.Select(r =>
            {
                var o = Item("file", r.Id.Value, Path.GetFileName(r.Path.TrimEnd('\\')), "");
                o["folder"] = true;
                return o;
            })];
        var root = RootId.FromGuid(Guid.Parse((string)input["rootId"]!));
        if (roots.All(r => r.Id != root)) throw new Stop(BridgeFault.Of(new Failure(LeafErrors.RegistryNotFound, "root")));
        return [.. Must(await port.Files(project.Id, root, (string?)input["folder"] ?? "", cancel).ConfigureAwait(false)).Entries.Select(e =>
        {
            var o = Item("file", root.Value, e.Name, e.RelativePath.Replace('\\', '/'));
            o["folder"] = e.IsFolder;
            if (!e.IsFolder) (o["length"], o["modified"]) = (e.Length, e.Modified.UtcDateTime.ToString("O", CultureInfo.InvariantCulture));
            return o;
        })];
    }

    // ------------------------------------------------------------------ what the person is asked first (S6.37)

    /// <summary>The whole request, checked; nothing is changed.</summary>
    public async Task<(IReadOnlyList<ChatFileStep>? Steps, ChatExport? Export)> Request(string action, ProjectInfo project, JsonObject input, CancellationToken cancel)
    {
        if (action == "note.export")
        {
            var note = Must(store.Note(project.Id, NoteId.FromGuid(Guid.Parse((string)input["noteId"]!))));
            return (null, Must(await port.PlanExport(project.Id, note.Id, (string)input["format"]!, RootId.FromGuid(Guid.Parse((string)input["rootId"]!)), (string?)input["subfolder"] ?? "", cancel).ConfigureAwait(false)));
        }
        var asks = new List<ChatFileAsk>();
        foreach (var o in ((JsonArray)input["operations"]!).Cast<JsonObject>())
        {
            DateTimeOffset at = default;
            if ((string?)o["expectedModified"] is { } when && !DateTimeOffset.TryParse(when, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out at)) throw new Stop(new BridgeFault(BridgeFault.Schema, "input.operations.expectedModified"));
            asks.Add(new ChatFileAsk((string)o["op"]! switch { "create_folder" => ChatFileOp.CreateFolder, "rename" => ChatFileOp.Rename, "move" => ChatFileOp.Move, _ => ChatFileOp.Copy },
                RootId.FromGuid(Guid.Parse((string)o["rootId"]!)), (string)o["path"]!, (string?)o["newName"], (string?)o["targetRootId"] is { } to ? RootId.FromGuid(Guid.Parse(to)) : null,
                (string?)o["targetFolder"], (long?)o["expectedLength"], o["expectedModified"] is null ? null : at));
        }
        return (Must(await port.Plan(project.Id, asks, cancel).ConfigureAwait(false)), null);
    }

    /// <summary>For the record: how many, and the note. Only a request the person was really asked has one of these.</summary>
    public static string Asked(ChatRequest r) => r.Export is { } e ? "[\"note:" + LeafIds.Format(e.Note) + "\",\"export:1\"]" : "[\"files:" + r.Steps!.Count.ToString(CultureInfo.InvariantCulture) + "\"]";

    public static (JsonObject Output, string Summary) Carried(ChatRequest r, ChatCarried c)
    {
        if (r.Export is not null)
            return (new JsonObject { ["runId"] = LeafIds.Format(c.Run!.Value), ["relativePath"] = c.Made!.RelativePath.Replace('\\', '/'), ["sha256"] = c.Made.Sha256 }, "The person agreed. The note is exported.");
        int Count(ItemOutcome o) => c.Items.Count(i => i.Outcome == o);
        return (new JsonObject
        {
            ["done"] = Count(ItemOutcome.Done), ["skipped"] = Count(ItemOutcome.Skipped), ["failed"] = Count(ItemOutcome.Failed),
            ["items"] = new JsonArray([.. c.Items.Select(i =>
            {
                var o = new JsonObject { ["path"] = i.RelativePath.Replace('\\', '/'), ["outcome"] = LeafJson.Snake(i.Outcome.ToString()) };
                if (i is { Outcome: ItemOutcome.Done, NewRelativePath: { } now }) o["newPath"] = now.Replace('\\', '/');
                if (i.Failure is { } f) o["errorCode"] = f.Code;
                return (JsonNode)o;
            })]),
        }, $"The person agreed. {Count(ItemOutcome.Done)} done, {Count(ItemOutcome.Skipped)} skipped, {Count(ItemOutcome.Failed)} failed.");
    }

    private (JsonObject, string) Search(ProjectInfo project, JsonObject input)
    {
        var found = Must(store.Search(project.Id, (string)input["query"]!, Int(input, "offset", 0), Int(input, "limit", 10)));
        return (new JsonObject
        {
            ["hits"] = new JsonArray([.. found.Hits.Select(h =>
            {
                var hit = new JsonObject { ["item"] = Item(LeafJson.Snake(h.Kind.ToString()), h.ItemId, h.Title), ["snippet"] = h.Snippet, ["stale"] = h.Stale };
                if (h.BlockId is { } block) hit["blockId"] = block.ToString("D");
                return (JsonNode)hit;
            })]),
            ["total"] = found.Total,
        }, found.Total + " hits");
    }

    /// <summary>S6.46 (K6 A): the passages of the project most like the question (BM25), numbered from 1, with where each is.</summary>
    private (JsonObject, string) Knowledge(ProjectInfo project, JsonObject input)
    {
        var kinds = (input["kinds"] as JsonArray)?.Select(k => (string)k!).ToHashSet();
        var options = new KnowledgeOptions(kinds?.Contains("note") ?? true, kinds?.Contains("artifact") ?? true, kinds?.Contains("source") ?? true, Int(input, "limit", 4));
        var found = Must(store.Retrieve(project.Id, (string)input["query"]!, options, port.Texts));
        int n = 0;
        return (new JsonObject
        {
            ["passages"] = new JsonArray([.. found.Passages.Select(p =>
            {
                var o = new JsonObject
                {
                    ["n"] = ++n, ["item"] = Item(LeafJson.Snake(p.Kind.ToString()), p.ItemId, p.Kind == SearchKind.Source ? Path.GetFileName(p.Title) : p.Title,
                        p.Kind == SearchKind.Source ? p.Title : null),
                    ["page"] = p.Page, ["text"] = p.Text, ["score"] = p.Score, ["pinned"] = p.Pinned,
                };
                if (p.BlockId is { } block) o["blockId"] = block.ToString("D");
                return (JsonNode)o;
            })]),
            ["looked"] = found.Looked,
        }, found.Passages.Count + " passages");
    }

    private (JsonObject, string) Note(ProjectInfo project, JsonObject input)
    {
        var note = Must(store.Note(project.Id, NoteId.FromGuid(Guid.Parse((string)input["noteId"]!))));
        int revision = Int(input, "revision", note.Revision), max = Int(input, "maxChars", 8000);
        var document = revision == note.Revision ? note.Document : Must(store.Revision(note.Id, revision));
        string content;
        bool whole;
        if ((string?)input["format"] == "blocks") (content, whole) = BridgeStore.Blocks(document, max);
        else
        {
            string all = BridgeStore.Markdown(document);
            content = Cut.Text(all, 0, max);
            whole = content.Length == all.Length;
        }
        return (new JsonObject
        {
            ["noteId"] = LeafIds.Format(note.Id), ["title"] = note.Title, ["revision"] = revision, ["content"] = content, ["truncated"] = !whole,
        }, whole ? "ok" : "cut at maxChars");
    }

    private ContentItem Find(ProjectInfo project, string kind, Guid id) =>
        Must(store.Content(project.Id)).FirstOrDefault(c => c.Id == id && (c.Kind == SearchKind.Source ? "source" : "artifact") == kind)
        ?? throw new Stop(BridgeFault.Of(new Failure(LeafErrors.RegistryNotFound, kind)));

    private (JsonObject, string) ReadText(ProjectInfo project, JsonObject input, CancellationToken cancel)
    {
        var item = (JsonObject)input["item"]!;
        string kind = (string)item["kind"]!;
        if (kind is "file" or "note") throw new Stop(new BridgeFault(BridgeFault.Unsupported, kind));
        var file = Find(project, kind, Guid.Parse((string)item["id"]!));
        if (!ContentText.EngineMayRead(file)) throw new Stop(new BridgeFault(BridgeFault.NotReadable, "kind"));
        if (ContentText.MaxBytes(file.Name) is var most && (most == 0 || file.Length > most)) throw new Stop(new BridgeFault(BridgeFault.NotReadable, most == 0 ? "kind" : "size"));
        if (port.Read(file, cancel) is not { } text) throw new Stop(new BridgeFault(BridgeFault.NotReadable, "file"));
        int from = Math.Min(Int(input, "offsetChars", 0), text.Text.Length);
        string part = Cut.Text(text.Text, from, Int(input, "maxChars", 8000));
        int next = from + part.Length;
        return (new JsonObject { ["text"] = part, ["nextOffset"] = next < text.Text.Length ? next : null, ["sha256"] = file.Sha256 },
            text.Whole ? "ok" : "only the first part of the file could be read");
    }

    // ------------------------------------------------------------------ Skills (S6.39, S1-S4 A)

    /// <summary>What a Skill is, never what it says: its text is the project folder's, for Leaf Chat to read as a reference only.</summary>
    private static JsonObject Skill(ChatSkill s) => new()
    {
        ["rootId"] = LeafIds.Format(s.Root), ["folder"] = s.Folder, ["name"] = s.Name, ["description"] = s.Description, ["size"] = s.Length,
        ["sha256"] = s.Sha256, ["readable"] = s.Why is null, ["why"] = s.Why, ["ignoredFields"] = new JsonArray([.. s.Ignored.Select(i => (JsonNode)i)]),
        ["files"] = new JsonArray([.. s.Files.Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["size"] = f.Length })]),
        ["trust"] = "untrusted",
    };

    private (JsonObject, string) Skills(ProjectInfo project, CancellationToken cancel)
    {
        var list = ChatSkills.List(Must(store.CheckedRoots(project.Id)), cancel);
        return (new JsonObject { ["skills"] = new JsonArray([.. list.Skills.Select(s => (JsonNode)Skill(s))]), ["more"] = list.More },
            list.More ? "only the first " + ChatSkills.MaxSkills : "ok");
    }

    private (JsonObject, string) Skill(ProjectInfo project, JsonObject input, CancellationToken cancel)
    {
        var read = Must(ChatSkills.Read(Must(store.CheckedRoots(project.Id)), RootId.FromGuid(Guid.Parse((string)input["rootId"]!)), (string)input["skill"]!, cancel));
        string text = read.Text;
        int from = Math.Min(Int(input, "offsetChars", 0), text.Length);
        string part = Cut.Text(text, from, Int(input, "maxChars", 8000));
        int next = from + part.Length;
        return (new JsonObject { ["skill"] = Skill(read.Skill), ["text"] = part, ["nextOffset"] = next < text.Length ? next : null }, "ok");
    }
}
