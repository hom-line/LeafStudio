using System.Text.Json.Nodes;
using Leaf.Artifacts;
using Leaf.Blocks;
using Leaf.Contracts;
using Leaf.Registry;
using Leaf.Tasks;

namespace Leaf.Tools;

/// <summary>P2 A: the kinds of a parameter in a tool's own small schema. <see cref="NoteRef"/> is a note's ID: the bus
/// resolves it like an input (a task step's input refs can only be artifacts or sources, S6.4).</summary>
public enum ParamType { String, Int, Bool, Enum, NoteRef }

/// <summary>One parameter: its name (lower-case, like a JSON key), type, whether it must be there, the longest text,
/// the allowed values of an enum and the range of an int.</summary>
public sealed record ParamField(string Name, ParamType Type, bool Required = false, int MaxLength = 200,
    IReadOnlyList<string>? Values = null, long Min = long.MinValue, long Max = long.MaxValue);

/// <summary>What a tool reads: how many artifacts (by their input refs; sources are not readable by tools yet) and of
/// which media types (null: any), and its parameters. Anything not listed is refused.</summary>
public sealed record InputSchema(int MinArtifacts, int MaxArtifacts, IReadOnlyList<string>? ArtifactMediaTypes,
    IReadOnlyList<ParamField> Parameters);

/// <summary>What a tool may give back: how many outputs, of which media types, the largest one, and whether a person
/// must review them (an OCR result always: V5.5 section 8.4, NEEDS_REVIEW).</summary>
public sealed record OutputSchema(int MaxOutputs, IReadOnlyList<string> MediaTypes, long MaxBytes, bool ReviewRequired)
{
    public const long Limit = 64L << 20;
}

/// <summary>V5.5 section 8 dataHandlingPolicy. <see cref="LocalOnly"/> is always true (no network, CLAUDE.md 1.5);
/// <see cref="KeepsLog"/>: the tool's log is kept as an artifact (scrubbed first); <see cref="Cacheable"/>: a Safe tool
/// whose result is reused for the same inputs (S6.6 cache keys).</summary>
public sealed record DataHandling(bool LocalOnly = true, bool KeepsLog = true, bool Cacheable = false);

/// <summary>P2 A: everything V5.5 section 8 asks of a tool: the S6.1 descriptor (id, version, risk, permissions,
/// resource class, idempotency, timeout) plus its input and output schemas and data handling.</summary>
public sealed record ToolManifest(ToolDescriptor Descriptor, InputSchema Input, OutputSchema Output, DataHandling Data, string Summary)
{
    public string ToolId => Descriptor.ToolId;
    public string Version => Descriptor.Version;
}

/// <summary>One artifact a tool reads, already checked by the bus (visible, published, hash verified).</summary>
public sealed record ToolInputArtifact(ArtifactInfo Info, byte[] Content);

/// <summary>An export an adapter asks for. The bus does it after the run, after checking the permissions again,
/// with <see cref="ArtifactStore.ExportCopy"/> to a folder registered (read_write) on the task's project.</summary>
public sealed record ExportRequest(ArtifactId Artifact, RootId Root, string? Subfolder, string? FileName);

/// <summary>What an adapter gets: its checked inputs and parameters, a work folder of its own (removed afterwards), a
/// log (at most 64 KiB is kept, scrubbed), the cancellation and the time limit. It touches no database and no project
/// folder: an export is only asked for (<see cref="RequestExport"/>) and done by the bus.</summary>
public sealed class ToolRun
{
    public const int MaxLog = 64 * 1024;
    private readonly System.Text.StringBuilder _log = new();

    internal ToolRun(IReadOnlyList<ToolInputArtifact> artifacts, IReadOnlyDictionary<string, NoteInfo> notes, JsonObject parameters,
        string workFolder, CancellationToken cancel, TimeSpan timeout, IReadOnlyDictionary<Guid, string>? linkTitles = null,
        IReadOnlyDictionary<Guid, string>? audioLabels = null)
    {
        Artifacts = artifacts;
        Notes = notes;
        LinkTitles = linkTitles ?? new Dictionary<Guid, string>();
        AudioLabels = audioLabels ?? new Dictionary<Guid, string>();
        Parameters = parameters;
        WorkFolder = workFolder;
        Cancel = cancel;
        Timeout = timeout;
    }

    public IReadOnlyList<ToolInputArtifact> Artifacts { get; }

    /// <summary>The notes named by NoteRef parameters, by parameter name, at their current revision.</summary>
    public IReadOnlyDictionary<string, NoteInfo> Notes { get; }

    /// <summary>S6.15 (K7 A): the titles of the notes those notes link to (same project, visible); a link to any other
    /// note is not here.</summary>
    public IReadOnlyDictionary<Guid, string> LinkTitles { get; }

    /// <summary>S6.19 (A8 A): for each audio artifact those notes' audio blocks name (same project, visible): its file
    /// name and length, as <see cref="AudioText.Label"/> writes them. Read from the stored file's header only.</summary>
    public IReadOnlyDictionary<Guid, string> AudioLabels { get; }

    public JsonObject Parameters { get; }
    public string WorkFolder { get; }
    public CancellationToken Cancel { get; }
    public TimeSpan Timeout { get; }
    internal List<ExportRequest> Exports { get; } = [];

    public void Log(string line)
    {
        lock (_log)
            if (_log.Length < MaxLog) _log.Append(line.Length > MaxLog - _log.Length ? line[..(MaxLog - _log.Length)] : line).Append('\n');
    }

    internal string LogText { get { lock (_log) return _log.ToString(); } }

    /// <summary>Asks the bus to copy one of this run's input artifacts to a registered folder. False when the
    /// artifact is not an input (nothing is asked for then).</summary>
    public bool RequestExport(ArtifactId artifact, RootId root, string? subfolder = null, string? fileName = null)
    {
        if (!Artifacts.Any(a => a.Info.Id == artifact)) return false;
        lock (Exports) Exports.Add(new ExportRequest(artifact, root, subfolder, fileName));
        return true;
    }
}

/// <summary>One file a tool gives back; the bus checks it against the output schema and stores it as an artifact.</summary>
public sealed record ToolOutput(string FileName, string MediaType, byte[] Content);

/// <summary>What an adapter answers: its outputs, or a failure (an error of the tool's own, an exit code and the
/// steps to repeat it: V5.5 section 8.4).</summary>
public sealed record ToolOutcome(IReadOnlyList<ToolOutput> Outputs, Failure? Failure = null, int? ExitCode = null, string? ReproSteps = null)
{
    public static ToolOutcome Done(params ToolOutput[] outputs) => new(outputs);
    public static ToolOutcome Fail(LeafError error, string detail, int? exitCode = null, string? repro = null) =>
        new([], new Failure(error, detail), exitCode, repro);
}

/// <summary>An adapter runs one tool in this process. It never gets a path of the project's folders, only its checked
/// inputs and its own work folder, and gives its outputs back as bytes (P7 A).</summary>
public interface IToolAdapter
{
    ToolOutcome Run(ToolRun run);
}

/// <summary>One call to check (P3): the project it works in, the tool and the version asked for, the artifact input
/// refs ("artifact:&lt;id&gt;") and the parameters (a JSON object).</summary>
public sealed record ToolCall(ProjectId Project, string ToolId, string ToolVersion, IReadOnlyList<string>? Inputs = null,
    string? ParametersJson = null);

/// <summary>What <see cref="ToolBus.Check"/> answers: allowed or not, why not, and the record it wrote.</summary>
public sealed record ToolDecision(Guid CallId, bool Allowed, Failure? Denied, IReadOnlyList<string> Grants, Guid? Approval);

/// <summary>One step of a task submitted through the bus (D2): the tool, its artifact input refs and its parameters.</summary>
public sealed record ToolStep(string ToolId, string ToolVersion, IReadOnlyList<string>? Inputs = null, string? ParametersJson = null);

/// <summary>A task for the bus: as S6.4's <see cref="TaskRequest"/>, with tool steps.</summary>
public sealed record ToolTaskRequest(string TaskType, IReadOnlyList<ToolStep> Steps, string ResourceClass = "cpu", int Priority = 0,
    string? ExclusivityKey = null, string? IdempotencyKey = null, int MaxAttempts = 3);

/// <summary>A person's yes to one call (P4 A).</summary>
public sealed record ApprovalInfo(Guid Id, ProjectId Project, string ToolId, string ToolVersion, string CallSha256, string ApprovedBy,
    DateTimeOffset ExpiresAt, DateTimeOffset? UsedAt);

/// <summary>What <see cref="ToolBus.RunStep"/> did: the record, the outcome, the artifacts made (or reused from the
/// cache), the task after it and the failure if any.</summary>
public sealed record StepRun(Guid CallId, string Outcome, IReadOnlyList<ArtifactId> Outputs, TaskInfo? Task, Failure? Failure);

/// <summary>One tool call record (P8 A). Parameters themselves are never kept, only their hash.</summary>
public sealed record ToolCallRecord(Guid Id, ProjectId Project, TaskId? Task, int? Step, string ToolId, string ToolVersion,
    string ActorId, ActorType ActorType, string? WorkerId, IReadOnlyList<ToolPermission> Operations, bool Allowed, string? DenyCode,
    string? DenyDetail, IReadOnlyList<string> Grants, Guid? Approval, string InputsJson, string? ParamsSha256, string? CacheKey,
    DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, string? Outcome, string? OutputsJson, string? ErrorCode, string? ErrorCategory,
    int? ExitCode, ArtifactId? LogRef, string? ReproSteps, string? Retryability, string? Hypothesis, string? VerifiedRootCause);
