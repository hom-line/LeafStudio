using System.Text.RegularExpressions;

namespace Leaf.Contracts;

/// <summary>S6.1 X5 A (ADR-0002): what kind of failure an error is.</summary>
public enum ErrorCategory { Validation, NotFound, Conflict, Permission, Unavailable, Internal }

/// <summary>One registered error: the code (upper case and underscores, like Leaf's existing codes), its category,
/// whether trying again can help, and the Chinese and English messages.</summary>
public sealed record LeafError(string Code, ErrorCategory Category, bool Retryable, string Zh, string En)
{
    public string Message(bool english) => english ? En : Zh;
}

/// <summary>S6.1 X5 A: the one registry of the contracts' own error codes. Leaf's existing codes (about 290, each in
/// its own area's message table) stay where they are; Leaf.Contracts.Tests checks none of these is one of them.</summary>
public static partial class LeafErrors
{
    [GeneratedRegex("^[A-Z0-9_]{1,64}$")]
    private static partial Regex CodePattern();

    public static bool IsCode(string? code) => code is not null && CodePattern().IsMatch(code);

    public static readonly LeafError JsonInvalid = new("JSON_INVALID", ErrorCategory.Validation, false,
        "不是有效的 JSON", "Not valid JSON");
    public static readonly LeafError JsonTooLarge = new("JSON_TOO_LARGE", ErrorCategory.Validation, false,
        "JSON 太大", "The JSON is too large");
    public static readonly LeafError SchemaUnsupported = new("SCHEMA_UNSUPPORTED", ErrorCategory.Validation, false,
        "不認得這個格式或版本", "Unknown format or version");
    public static readonly LeafError FieldMissing = new("FIELD_MISSING", ErrorCategory.Validation, false,
        "少了必要的欄位", "A required field is missing");
    public static readonly LeafError FieldUnknown = new("FIELD_UNKNOWN", ErrorCategory.Validation, false,
        "有不認得的欄位", "An unknown field");
    public static readonly LeafError FieldType = new("FIELD_TYPE", ErrorCategory.Validation, false,
        "欄位的型別不對", "A field has the wrong type");
    public static readonly LeafError FieldTooLong = new("FIELD_TOO_LONG", ErrorCategory.Validation, false,
        "欄位的內容太長", "A field is too long");
    public static readonly LeafError ListTooLong = new("LIST_TOO_LONG", ErrorCategory.Validation, false,
        "清單的項目太多", "A list has too many items");
    public static readonly LeafError IdInvalid = new("ID_INVALID", ErrorCategory.Validation, false,
        "ID 的格式不對", "The ID is not valid");
    public static readonly LeafError ActorInvalid = new("ACTOR_INVALID", ErrorCategory.Validation, false,
        "執行者的資料不對", "The actor is not valid");
    public static readonly LeafError ContextInvalid = new("CONTEXT_INVALID", ErrorCategory.Validation, false,
        "工作區或專案的資料不對", "The workspace or project is not valid");
    public static readonly LeafError TransitionNotAllowed = new("TRANSITION_NOT_ALLOWED", ErrorCategory.Conflict, false,
        "任務不能從這個狀態轉到那個狀態", "The task cannot move from this state to that one");
    public static readonly LeafError StateTerminal = new("STATE_TERMINAL", ErrorCategory.Conflict, false,
        "任務已經結束，不能再改狀態", "The task has ended; its state cannot change");
    public static readonly LeafError EvidenceRequired = new("EVIDENCE_REQUIRED", ErrorCategory.Validation, false,
        "沒有證據，不能標成完成", "A task cannot be completed without evidence");
    public static readonly LeafError RevisionConflict = new("REVISION_CONFLICT", ErrorCategory.Conflict, true,
        "資料已經被別人改過，請重新讀取", "Someone else changed it first; read it again");
    public static readonly LeafError ToolInvalid = new("TOOL_INVALID", ErrorCategory.Validation, false,
        "工具的登記資料不對", "The tool record is not valid");
    public static readonly LeafError HandoffSecretField = new("HANDOFF_SECRET_FIELD", ErrorCategory.Permission, false,
        "交接包不能放密碼、權杖或憑證", "A handoff packet cannot carry passwords, tokens or credentials");
    public static readonly LeafError HandoffAuthRequired = new("HANDOFF_AUTH_REQUIRED", ErrorCategory.Permission, false,
        "交接包一定要求接手的人重新取得授權", "A handoff packet must require new authorization");

    // S6.2 (Y5 A, ADR-0006): the project registry. Something the actor cannot see is REGISTRY_NOT_FOUND, never
    // REGISTRY_ACCESS_DENIED, so that a refusal does not tell anyone it exists.
    public static readonly LeafError RegistryNotFound = new("REGISTRY_NOT_FOUND", ErrorCategory.NotFound, false,
        "找不到這個工作區、專案或紀錄", "No such workspace, project or record");
    public static readonly LeafError RegistryAccessDenied = new("REGISTRY_ACCESS_DENIED", ErrorCategory.Permission, false,
        "沒有權限做這件事", "Not allowed to do this");
    public static readonly LeafError ProjectCycle = new("PROJECT_CYCLE", ErrorCategory.Conflict, false,
        "專案不能放到自己或自己的子專案底下", "A project cannot go under itself or its own subproject");
    public static readonly LeafError WorkspaceMismatch = new("WORKSPACE_MISMATCH", ErrorCategory.Validation, false,
        "兩個專案不在同一個工作區", "The two projects are in different workspaces");
    public static readonly LeafError NameInvalid = new("NAME_INVALID", ErrorCategory.Validation, false,
        "名稱是空的、太長，或有不能用的字", "The name is empty, too long or has characters that cannot be used");
    public static readonly LeafError RootInvalid = new("ROOT_INVALID", ErrorCategory.Validation, false,
        "這個資料夾不能當專案資料夾", "This folder cannot be a project folder");
    public static readonly LeafError RootReparsePoint = new("ROOT_REPARSE_POINT", ErrorCategory.Validation, false,
        "資料夾或它的上層是捷徑連結（symlink／junction）", "The folder or a folder above it is a symbolic link or junction");
    public static readonly LeafError GrantExpired = new("GRANT_EXPIRED", ErrorCategory.Validation, false,
        "到期時間已經過了", "The expiry time has already passed");
    public static readonly LeafError SchemaTooNew = new("SCHEMA_TOO_NEW", ErrorCategory.Unavailable, false,
        "資料庫是比較新的版本做的，這個版本不能開", "The database was made by a newer version and cannot be opened");
    public static readonly LeafError DbError = new("DB_ERROR", ErrorCategory.Unavailable, true,
        "資料庫出錯，請再試一次", "A database error; try again");

    // S6.3 (Z4-Z8 A, ADR-0008 to ADR-0010): sources, artifacts, blobs and exports.
    public static readonly LeafError SourceOutsideRoot = new("SOURCE_OUTSIDE_ROOT", ErrorCategory.Validation, false,
        "檔案不在專案資料夾裡，或路徑不對", "The file is not inside the project folder, or the path is not valid");
    public static readonly LeafError SourceUnstable = new("SOURCE_UNSTABLE", ErrorCategory.Conflict, true,
        "讀檔的時候檔案被改了，請再試一次", "The file changed while it was being read; try again");
    public static readonly LeafError ArtifactTooLarge = new("ARTIFACT_TOO_LARGE", ErrorCategory.Validation, false,
        "檔案太大", "The file is too large");
    public static readonly LeafError ArtifactFormat = new("ARTIFACT_FORMAT", ErrorCategory.Validation, false,
        "檔案的內容和它的種類不符", "The file's content does not match its type");
    public static readonly LeafError ArtifactState = new("ARTIFACT_STATE", ErrorCategory.Conflict, false,
        "成果現在的狀態不能做這件事", "The artifact's state does not allow this");
    public static readonly LeafError ArtifactInterrupted = new("ARTIFACT_INTERRUPTED", ErrorCategory.Unavailable, false,
        "寫到一半中斷了，內容已經不見", "Writing was interrupted and the content is lost");
    public static readonly LeafError HashMismatch = new("HASH_MISMATCH", ErrorCategory.Internal, false,
        "檔案內容和記錄的雜湊不符", "The file's content does not match its recorded hash");
    public static readonly LeafError BlobMissing = new("BLOB_MISSING", ErrorCategory.Internal, false,
        "找不到成果的檔案內容", "The artifact's content is missing");
    public static readonly LeafError IdempotencyConflict = new("IDEMPOTENCY_CONFLICT", ErrorCategory.Conflict, false,
        "同一個識別碼已經用在別的成果或任務", "This idempotency key is already used for another artifact or task");
    public static readonly LeafError ProvenanceInvalid = new("PROVENANCE_INVALID", ErrorCategory.Validation, false,
        "來源關係的資料不對", "The provenance is not valid");
    public static readonly LeafError FileNameInvalid = new("FILE_NAME_INVALID", ErrorCategory.Validation, false,
        "檔名是空的、太長，或有不能用的字", "The file name is empty, too long or has characters that cannot be used");
    public static readonly LeafError ExportFailed = new("EXPORT_FAILED", ErrorCategory.Unavailable, true,
        "匯出失敗，沒有留下檔案", "The export failed; no file was left");

    public static readonly LeafError TaskInvalid = new("TASK_INVALID", ErrorCategory.Validation, false,
        "任務的資料不對", "The task request is not valid");
    public static readonly LeafError TaskLeaseLost = new("TASK_LEASE_LOST", ErrorCategory.Conflict, false,
        "這個工作已經不是你在做（過期或被別人領走）", "This worker no longer holds the task (the lease expired or was taken)");
    public static readonly LeafError TaskEvidenceInvalid = new("TASK_EVIDENCE_INVALID", ErrorCategory.Validation, false,
        "證據不合格：要同一個專案、已發布、雜湊對的成果", "The evidence is not valid: it must be published artifacts of the same project with a correct hash");
    public static readonly LeafError TaskRetryNotAllowed = new("TASK_RETRY_NOT_ALLOWED", ErrorCategory.Permission, false,
        "這個任務不能再重試", "This task cannot be tried again");
    public static readonly LeafError TaskStepInvalid = new("TASK_STEP_INVALID", ErrorCategory.Conflict, false,
        "步驟不對，或還有步驟沒做完", "The step is not the next one, or steps are not done yet");
    public static readonly LeafError TaskResourceUnsupported = new("TASK_RESOURCE_UNSUPPORTED", ErrorCategory.Validation, false,
        "不支援這種資源", "This resource class is not supported");
    public static readonly LeafError TaskResourceBusy = new("TASK_RESOURCE_BUSY", ErrorCategory.Unavailable, true,
        "資源正在被其他任務用，請稍後再試", "The resource is in use by other tasks; try again later");
    public static readonly LeafError WorkerLost = new("WORKER_LOST", ErrorCategory.Unavailable, true,
        "做這個任務的程式不見了", "The worker doing this task is gone");
    public static readonly LeafError BlockInvalid = new("BLOCK_INVALID", ErrorCategory.Validation, false,
        "區塊的資料不對", "The block's data is not valid");
    public static readonly LeafError BlockReadOnly = new("BLOCK_READ_ONLY", ErrorCategory.Conflict, false,
        "這個區塊是新版程式做的，只能看不能改", "This block was made by a newer version; it can be viewed but not changed");
    public static readonly LeafError NoteTooLarge = new("NOTE_TOO_LARGE", ErrorCategory.Validation, false,
        "筆記太大", "The note is too large");
    public static readonly LeafError NoteLifecycleDenied = new("NOTE_LIFECYCLE_DENIED", ErrorCategory.Permission, false,
        "這種筆記不能這樣改", "This kind of note cannot be changed this way");
    public static readonly LeafError ProposalState = new("PROPOSAL_STATE", ErrorCategory.Conflict, false,
        "這個提案已經處理過了", "This proposal has already been decided");
    public static readonly LeafError CopyFormatUnsupported = new("COPY_FORMAT_UNSUPPORTED", ErrorCategory.Validation, false,
        "這個區塊還不能複製成這種格式", "This block cannot be copied in this format yet");

    // S6.6 (G2, G8 A): knowledge search and cache keys.
    public static readonly LeafError SearchQueryInvalid = new("SEARCH_QUERY_INVALID", ErrorCategory.Validation, false,
        "搜尋的字不對", "The search query is not valid");
    public static readonly LeafError SearchQueryTooShort = new("SEARCH_QUERY_TOO_SHORT", ErrorCategory.Validation, false,
        "搜尋的字太短，請多打幾個字或指定專案", "The search query is too short; type more or choose a project");
    public static readonly LeafError CacheKeyIncomplete = new("CACHE_KEY_INCOMPLETE", ErrorCategory.Validation, false,
        "快取鍵少了必要的部分", "The cache key is missing a required part");
    public static readonly LeafError CacheInvalidated = new("CACHE_INVALIDATED", ErrorCategory.Conflict, false,
        "這個快取已經失效，要重做", "This cache entry is no longer valid and must be made again");

    // S6.7 (P3, P8 A): the tool bus.
    public static readonly LeafError ToolNotRegistered = new("TOOL_NOT_REGISTERED", ErrorCategory.NotFound, false,
        "沒有登記這個工具或這個版本", "No such tool, or not this version of it");
    public static readonly LeafError ToolPermissionDenied = new("TOOL_PERMISSION_DENIED", ErrorCategory.Permission, false,
        "沒有權限用這個工具做這件事", "Not allowed to use this tool for this");
    public static readonly LeafError ToolApprovalRequired = new("TOOL_APPROVAL_REQUIRED", ErrorCategory.Permission, false,
        "這個工具會修改或刪除東西，要一個人先批准這一次", "This tool changes or deletes things; a person must approve this call first");
    public static readonly LeafError ToolInputInvalid = new("TOOL_INPUT_INVALID", ErrorCategory.Validation, false,
        "工具的輸入或參數不對", "The tool's inputs or parameters are not valid");
    public static readonly LeafError ToolOutputInvalid = new("TOOL_OUTPUT_INVALID", ErrorCategory.Validation, false,
        "工具的輸出不合規定，沒有存下來", "The tool's output does not meet its rules and was not kept");
    public static readonly LeafError ToolTimeout = new("TOOL_TIMEOUT", ErrorCategory.Unavailable, true,
        "工具跑太久，已經停掉", "The tool ran too long and was stopped");
    public static readonly LeafError ToolFailed = new("TOOL_FAILED", ErrorCategory.Internal, true,
        "工具執行失敗", "The tool failed");
    public static readonly LeafError ToolUnavailable = new("TOOL_UNAVAILABLE", ErrorCategory.Unavailable, false,
        "這個工具現在不能用（還沒接上或缺少程式）", "This tool cannot be used now (not connected yet, or a program is missing)");

    // S6.8 (spec _handoff/S6_8_HANDOFF_AGENT_SPEC_zh_TW.md 4.4): plans, workflow runs, roles and handoffs.
    public static readonly LeafError PlanInvalid = new("PLAN_INVALID", ErrorCategory.Validation, false,
        "計畫的格式不對", "The plan is not valid");
    public static readonly LeafError WorkflowState = new("WORKFLOW_STATE", ErrorCategory.Conflict, false,
        "這個工作流程現在不能這樣做", "The workflow run cannot do this now");
    public static readonly LeafError HandoffInvalid = new("HANDOFF_INVALID", ErrorCategory.Validation, false,
        "交接包不對", "The handoff is not valid");
    public static readonly LeafError HandoffBlocked = new("HANDOFF_BLOCKED", ErrorCategory.Conflict, false,
        "不能接手：權限不夠，或資料已經變了", "The handoff cannot be taken over: missing permission, or the data changed");
    public static readonly LeafError AgentProfileDenied = new("AGENT_PROFILE_DENIED", ErrorCategory.Permission, false,
        "這個角色不能用這個工具", "This role may not use this tool");

    // S6.10 (spec _handoff/S6_10_WORKSPACE_FILES_SPEC_zh_TW.md X2-X5 A): writing in project folders.
    public static readonly LeafError RootReadOnly = new("ROOT_READ_ONLY", ErrorCategory.Permission, false,
        "這個資料夾是唯讀的，不能在裡面寫", "This folder is read-only; nothing can be written in it");
    public static readonly LeafError FileExists = new("FILE_EXISTS", ErrorCategory.Conflict, false,
        "那裡已經有同名的檔案或資料夾，沒有覆蓋", "Something with that name is already there; it was not overwritten");
    public static readonly LeafError FileChanged = new("FILE_CHANGED", ErrorCategory.Conflict, true,
        "檔案在列出之後被改過，請重新整理再試", "The file changed after it was listed; refresh and try again");
    public static readonly LeafError SourceInUse = new("SOURCE_IN_USE", ErrorCategory.Conflict, false,
        "它是已登記的來源，搬走或改名後來源會找不到；可以用複製", "It is a registered source and would be lost if moved or renamed; copy it instead");

    // S6.24: cancelling a source registration
    public static readonly LeafError SourceCancelled = new("SOURCE_CANCELLED", ErrorCategory.Conflict, false,
        "這個來源已經取消登記，要先重新登記", "This source's registration was cancelled; register it again first");
    public static readonly LeafError SourceBusy = new("SOURCE_BUSY", ErrorCategory.Conflict, true,
        "還沒結束的任務正在用這個來源", "A task that has not ended uses this source");
    public static readonly LeafError ProjectArchived = new("PROJECT_ARCHIVED", ErrorCategory.Conflict, false,
        "專案已封存，要先取消封存", "The project is archived; unarchive it first");

    /// <summary>Every registered error, in the order above.</summary>
    public static readonly IReadOnlyList<LeafError> All =
    [
        JsonInvalid, JsonTooLarge, SchemaUnsupported, FieldMissing, FieldUnknown, FieldType, FieldTooLong, ListTooLong,
        IdInvalid, ActorInvalid, ContextInvalid, TransitionNotAllowed, StateTerminal, EvidenceRequired, RevisionConflict,
        ToolInvalid, HandoffSecretField, HandoffAuthRequired,
        RegistryNotFound, RegistryAccessDenied, ProjectCycle, WorkspaceMismatch, NameInvalid, RootInvalid, RootReparsePoint,
        GrantExpired, SchemaTooNew, DbError,
        SourceOutsideRoot, SourceUnstable, ArtifactTooLarge, ArtifactFormat, ArtifactState, ArtifactInterrupted,
        HashMismatch, BlobMissing, IdempotencyConflict, ProvenanceInvalid, FileNameInvalid, ExportFailed,
        TaskInvalid, TaskLeaseLost, TaskEvidenceInvalid, TaskRetryNotAllowed, TaskStepInvalid, TaskResourceUnsupported,
        TaskResourceBusy, WorkerLost,
        BlockInvalid, BlockReadOnly, NoteTooLarge, NoteLifecycleDenied, ProposalState, CopyFormatUnsupported,
        SearchQueryInvalid, SearchQueryTooShort, CacheKeyIncomplete, CacheInvalidated,
        ToolNotRegistered, ToolPermissionDenied, ToolApprovalRequired, ToolInputInvalid, ToolOutputInvalid, ToolTimeout,
        ToolFailed, ToolUnavailable,
        PlanInvalid, WorkflowState, HandoffInvalid, HandoffBlocked, AgentProfileDenied,
        RootReadOnly, FileExists, FileChanged, SourceInUse,
        SourceCancelled, SourceBusy, ProjectArchived,
    ];

    public static LeafError? Find(string code) => All.FirstOrDefault(e => e.Code == code);
}

/// <summary>A failure: the registered error plus a short detail for logs (codes and field names only: never a path,
/// a file's content or a secret).</summary>
public sealed record Failure(LeafError Error, string Detail = "")
{
    public string Code => Error.Code;
    public override string ToString() => Detail.Length == 0 ? Error.Code : Error.Code + ": " + Detail;
}

/// <summary>A value or a <see cref="Failure"/>; contract code returns this instead of throwing for bad input.</summary>
public readonly struct Result<T>
{
    private readonly T? value;
    public Failure? Failure { get; }
    public bool Ok => Failure is null;
    public T Value => Ok ? value! : throw new InvalidOperationException("no value: " + Failure);

    private Result(T? value, Failure? failure) { this.value = value; Failure = failure; }
    public static Result<T> Success(T value) => new(value, null);
    public static Result<T> Fail(LeafError error, string detail = "") => new(default, new Failure(error, detail));
    public static Result<T> Fail(Failure failure) => new(default, failure);
    public override string ToString() => Ok ? "OK " + value : "FAIL " + Failure;
}
