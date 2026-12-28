using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Workspace;

namespace Leaf.Bridge;

/// <summary>What the person gave an AI program in one project (S6.83 spec 4): nothing, reading, or reading and proposing.</summary>
public enum AiProjectAccess { None, Read, Edit }

/// <summary>S6.83 (H1-H4, H7 A; spec _handoff/S6_83_AI_IDENTITY_PROJECTS_SPEC_zh_TW.md): the Leaf projects for the AI programs outside Leaf
/// Studio. Each pairing is an agent of its own (<see cref="Extraction.Program"/>) with its own grants in the projects' database, checked
/// and written down the same way as Leaf Chat's (<see cref="BridgeStore"/>, <see cref="BridgeActions"/>). Five tools read, three add a
/// draft, a proposal or an artifact for the person to decide; nothing here changes, deletes or moves anything of the person's.</summary>
public sealed class AiProjectDesk : IDisposable
{
    public const int MaxWritesPerMinute = 20;
    /// <summary>What an artifact of an AI program may be: text only, nothing a program would run.</summary>
    public static readonly IReadOnlyList<string> ArtifactTypes = ["text/markdown", "text/plain", "text/csv", "application/json"];

    /// <summary>Each tool and the action of Leaf Chat it is (spec 5).</summary>
    public static readonly IReadOnlyDictionary<string, string> Actions = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["leaf_projects"] = "project.list",
        ["leaf_project_items"] = "project.content.list",
        ["leaf_project_search"] = "search.query",
        ["leaf_note_read"] = "note.read",
        ["leaf_item_read"] = "content.read_text",
        ["leaf_note_draft"] = "note.create_draft",
        ["leaf_note_propose"] = "note.propose",
        ["leaf_artifact_save"] = "artifact.save",
    };

    private readonly BridgeStore _store;
    private readonly IStudioPort _port;
    private readonly byte[] _key = RandomNumberGenerator.GetBytes(32);
    private readonly Dictionary<Guid, Queue<DateTimeOffset>> _writes = [];
    private readonly TimeProvider _clock;

    /// <summary><paramref name="store"/> is the desk's own: it is closed with the desk. <paramref name="read"/>: the words of a file of a
    /// project, as Leaf Studio's search reads them (null: files are not read).</summary>
    public AiProjectDesk(BridgeStore store, Func<ContentItem, CancellationToken, FileText?>? read = null, Func<Leaf.Search.TextCache?>? texts = null, TimeProvider? clock = null)
    {
        (_store, _clock) = (store, clock ?? TimeProvider.System);
        _port = new Reader(read, texts);
    }

    /// <summary>A draft, a proposal or an artifact was added: the 專案 page looks again.</summary>
    public event Action? Wrote;

    private BridgeStore Of(Guid pairing) => _store.As(Extraction.Program(pairing));

    // ------------------------------------------------------------------ the program's side

    /// <summary>One tool call of the paired program <paramref name="pairing"/> (its name <paramref name="name"/>, for the record).
    /// <paramref name="current"/>: whether the pairing still holds, asked again just before something is added.</summary>
    public async Task<(string Text, bool Error)> Call(Guid pairing, string name, string tool, JsonObject args, Func<bool> current, CancellationToken cancel)
    {
        if (!Actions.TryGetValue(tool, out var action)) return ("Unknown tool: " + tool, true);
        var store = Of(pairing);
        var actions = new BridgeActions(store, _port);
        var input = (JsonObject)args.DeepClone();
        string? projectText = (string?)(input["projectId"] as JsonValue);
        input.Remove("projectId");
        if (action == "artifact.save" && !ArtifactTypes.Contains((string?)(input["mediaType"] as JsonValue) ?? ""))
            return ("mediaType must be one of: " + string.Join(", ", ArtifactTypes) + ".", true);
        string? bad = BridgeContract.CheckInput(action, input);
        string hmac = Convert.ToHexStringLower(HMACSHA256.HashData(_key, Encoding.UTF8.GetBytes(pairing.ToString("D") + "\n" + action + "\n" + projectText + "\n" + BridgeContract.Text(input))));
        var start = new BridgeStore.ActionStart(Guid.CreateVersion7(), pairing, Guid.TryParse(projectText, out var pg) ? LeafIds.Format(ProjectId.FromGuid(pg)) : null, action, hmac,
            bad is null ? BridgeActions.Targets(action, input) : "[]", new string([.. name.Where(c => !char.IsControl(c))]), Cloud: true, ByUser: false, Outside: true);
        (string, bool) Denied(BridgeFault f) => (store.Begin(start, f.Code).Ok ? Say(f) : "Leaf Studio could not write its record; nothing was done.", true);

        if (bad is not null) return Denied(new BridgeFault(BridgeFault.Schema, bad));
        if (BridgeActions.NeedsProject(action) && start.Project is null) return Denied(new BridgeFault(BridgeFault.Schema, "projectId"));
        ProjectInfo? project = null;
        if (start.Project is not null)
        {
            (project, var fault) = store.Project(ProjectId.FromGuid(pg), cloud: false);
            if (fault is not null) return Denied(fault);
        }
        if (BridgeContract.Writes(action))
        {
            BridgeActions.Planned plan;
            try
            {
                if (!store.Editable(project!.Id)) return Denied(BridgeStore.NoWrite);
                if (!Rate(pairing)) return Denied(new BridgeFault(BridgeFault.RateLimit, "writes", true));
                plan = actions.Prepare(action, project, input, pairing);
            }
            catch (BridgeActions.Stop s) { return Denied(s.Fault); }
            catch (Exception e) when (e is not OperationCanceledException) { return Denied(new BridgeFault(BridgeFault.Failed)); }
            start = start with { Targets = plan.Targets };
            var row = store.Begin(start);
            if (!row.Ok) return ("Leaf Studio could not write its record; nothing was done.", true);
            try
            {
                cancel.ThrowIfCancellationRequested();
                store.Commit(row.Value, start, project.Id, adds: plan.Answer is null, current, plan.Write);
            }
            catch (BridgeActions.Stop s)
            {
                store.End(row.Value, "denied", s.Fault.Code);
                return (Say(s.Fault), true);
            }
            catch (OperationCanceledException)
            {
                store.End(row.Value, "cancelled", BridgeFault.Cancelled);
                return ("Cancelled; nothing was added.", true);
            }
            catch (Exception)
            {
                store.End(row.Value, "failed", BridgeFault.Failed);
                return ("Leaf Studio could not add it.", true);
            }
            Wrote?.Invoke();
            var (written, _) = BridgeActions.Written(action, plan.Targets);
            return (BridgeContract.Text(written) + "\nNothing of the person's was changed: the person decides on it in Leaf Studio's 專案 page.", false);
        }
        var begun = store.Begin(start);
        if (!begun.Ok) return ("Leaf Studio could not write its record; nothing was read.", true);
        try
        {
            var (output, _) = await actions.Run(action, project, input, false, cancel, pairing).ConfigureAwait(false);
            // reading can take a while: what was taken back meanwhile does not leave
            if (!current()) throw new BridgeActions.Stop(new BridgeFault(BridgeFault.Revoked));
            if (project is not null && store.Project(project.Id, false).Fault is { } gone) throw new BridgeActions.Stop(gone);
            store.End(begun.Value, "succeeded", null);
            return (BridgeContract.Text(output), false);
        }
        catch (BridgeActions.Stop s)
        {
            store.End(begun.Value, "denied", s.Fault.Code);
            return (Say(s.Fault), true);
        }
        catch (OperationCanceledException)
        {
            store.End(begun.Value, "cancelled", BridgeFault.Cancelled);
            return ("Cancelled.", true);
        }
        catch (Exception)
        {
            store.End(begun.Value, "failed", BridgeFault.Failed);
            return ("Leaf Studio could not read it.", true);
        }
    }

    private bool Rate(Guid pairing)
    {
        var now = _clock.GetUtcNow();
        lock (_writes)
        {
            if (!_writes.TryGetValue(pairing, out var q)) _writes[pairing] = q = new Queue<DateTimeOffset>();
            while (q.Count > 0 && now - q.Peek() >= TimeSpan.FromMinutes(1)) q.Dequeue();
            if (q.Count >= MaxWritesPerMinute) return false;
            q.Enqueue(now);
            return true;
        }
    }

    /// <summary>What the program is told: plain words, never a path or what a note says.</summary>
    internal static string Say(BridgeFault f) => f.Code switch
    {
        var c when c == LeafErrors.RegistryNotFound.Code => "The person has not given you this project in Leaf Studio (or it does not exist). Ask the person, or call leaf_request_project with its name.",
        var c when c == LeafErrors.RegistryAccessDenied.Code && f.Detail == "edit" => "You may only read this project. To propose changes, call leaf_request_project with access \"edit\"; the person decides.",
        var c when c == LeafErrors.RegistryAccessDenied.Code => "The person has not given you this project in Leaf Studio. Ask the person, or call leaf_request_project with its name.",
        BridgeFault.Full => "Too much already waits for the person in this project (at most " + BridgeStore.MaxWaiting + "). Wait until the person has decided.",
        BridgeFault.RateLimit => "Too many at once. Wait a little.",
        BridgeFault.Revoked => "What the person gave you was taken back meanwhile.",
        _ => "Refused (" + f.Code + "): " + (LeafErrors.Find(f.Code)?.En ?? f.Code) + (f.Detail.Length > 0 ? " [" + f.Detail + "]" : ""),
    };

    // ------------------------------------------------------------------ the person's side

    /// <summary>Every project of the person, with what this program may do in each (and until when).</summary>
    public Result<IReadOnlyList<BridgeProject>> Projects(Guid pairing) => Of(pairing).Projects();

    /// <summary>What the program may do in the project, by its own grant or one above it.</summary>
    public static AiProjectAccess AccessOf(BridgeProject p) => p.Write || p.WriteInherited ? AiProjectAccess.Edit : p.Readable ? AiProjectAccess.Read : AiProjectAccess.None;

    /// <summary>不給／唯讀／可以提修改, for 30 days from now on the project and those below it (H2 A); choosing it again is 延長.</summary>
    public Result<bool> Set(Guid pairing, ProjectId project, AiProjectAccess access)
    {
        var store = Of(pairing);
        if (access == AiProjectAccess.None) return store.SetRead(project, false);
        var read = store.SetRead(project, true);
        if (!read.Ok) return read;
        return store.SetWrite(project, access == AiProjectAccess.Edit);
    }

    /// <summary>撤銷配對: every grant of the program ends now.</summary>
    public Result<bool> RevokeAll(Guid pairing) => Of(pairing).RevokeAll();

    /// <summary>What the program added and the person has not decided yet.</summary>
    public int Waiting(Guid pairing) => Of(pairing).Waiting() is { Ok: true } w ? w.Value.Count(x => !x.Archived) : 0;

    /// <summary>The person's projects of this name (case ignored), for leaf_request_project.</summary>
    public IReadOnlyList<BridgeProject> Named(Guid pairing, string name) =>
        Projects(pairing) is { Ok: true } all ? [.. all.Value.Where(p => string.Equals(p.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase))] : [];

    public void Dispose() => _store.Dispose();

    /// <summary>The studio's side, for reading only: no page is opened, nothing is asked or carried out.</summary>
    private sealed class Reader(Func<ContentItem, CancellationToken, FileText?>? read, Func<Leaf.Search.TextCache?>? texts) : IStudioPort
    {
        private static Exception No() => new BridgeActions.Stop(new BridgeFault(BridgeFault.Unsupported, "ai_program"));
        public Task<StudioView> View(CancellationToken cancel) => throw No();
        public Task<bool> Open(string page, Guid? project, string? kind, Guid item, string name, CancellationToken cancel) => throw No();
        public FileText? Read(ContentItem file, CancellationToken cancel) => read?.Invoke(file, cancel);
        public Leaf.Search.TextCache? Texts => texts?.Invoke();
        public Task<Result<ArtifactId>> Snapshot(ProjectId project, SourceId source, CancellationToken cancel) => throw No();
        public Task<Result<FolderListing>> Files(ProjectId project, RootId root, string folder, CancellationToken cancel) => throw No();
        public Task<Result<IReadOnlyList<ChatFileStep>>> Plan(ProjectId project, IReadOnlyList<ChatFileAsk> asks, CancellationToken cancel) => throw No();
        public Task<Result<ChatExport>> PlanExport(ProjectId project, NoteId note, string format, RootId root, string subfolder, CancellationToken cancel) => throw No();
        public Task<bool> Confirm(ChatRequest request, CancellationToken cancel) => throw No();
        public Task<Result<ChatCarried>> Carry(ChatRequest request, Func<bool> still) => throw No();
        public Task<bool> Ask(ClientInfo client, CancellationToken cancel) => Task.FromResult(false);
    }

    internal static string Day(DateTimeOffset t) => t.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
