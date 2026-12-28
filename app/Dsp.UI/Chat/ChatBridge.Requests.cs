extern alias leafcore;

using System.Globalization;
using Avalonia.Threading;
using leafcore::Leaf.Artifacts;
using leafcore::Leaf.Bridge;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Chat;

public enum ChatTaskState { Waiting, Working, Done, Failed, Refused, Expired, Cancelled }

/// <summary>S6.37 (Y4, Y5 A): one request of Leaf Chat and what became of it. Kept until the program ends.</summary>
public sealed class ChatTask(ChatRequest request)
{
    internal TaskCompletionSource<bool> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ChatRequest Request { get; } = request;
    public DateTimeOffset At { get; } = DateTimeOffset.UtcNow;
    public ChatTaskState State { get; internal set; }
    public string? Error { get; internal set; }
    /// <summary>What was done, one for each step; null: not yet.</summary>
    public ChatCarried? Carried { get; internal set; }
    /// <summary>復原, one for each step; null where nothing was put back.</summary>
    public IReadOnlyList<ItemResult?>? Back { get; internal set; }
    public bool PuttingBack { get; internal set; }

    private bool CanPutBack(int i) => ChatFiles.CanPutBack(Request.Steps![i], Carried!.Items[i]) && Back?[i] is not { Outcome: ItemOutcome.Done };
    public bool HasToPutBack => State is ChatTaskState.Done or ChatTaskState.Failed && Request.Steps is { } steps && Carried is not null && Enumerable.Range(0, steps.Count).Any(CanPutBack);

    /// <summary>The results without those that are back already.</summary>
    internal IReadOnlyList<ItemResult> Left => [.. Carried!.Items.Select((r, i) => CanPutBack(i) ? r : r with { Outcome = ItemOutcome.Skipped })];
}

public sealed partial class ChatBridge
{
    private const int MaxTasks = 20;
    private static readonly TimeSpan ExportTime = TimeSpan.FromMinutes(5);
    private readonly List<ChatTask> _tasks = [];

    /// <summary>The request that waits for 同意 or 不同意.</summary>
    public ChatTask? Pending => _tasks.FirstOrDefault(t => t.State == ChatTaskState.Waiting);
    /// <summary>The request that waits, and those that were agreed to; the newest first.</summary>
    public IReadOnlyList<ChatTask> Tasks => [.. _tasks.Where(t => t.State is ChatTaskState.Waiting or ChatTaskState.Working or ChatTaskState.Done or ChatTaskState.Failed)];

    /// <summary>The person's answer to exactly this request.</summary>
    public void Decide(ChatTask task, bool agree)
    {
        if (task.State != ChatTaskState.Waiting || !task.Answer.TrySetResult(agree)) return;
        task.State = agree ? ChatTaskState.Working : ChatTaskState.Refused;
        Raise();
    }

    private async Task<bool> Confirm(ChatRequest request, CancellationToken cancel)
    {
        var task = new ChatTask(request);
        // no window is opened and nothing is moved: only the label changes
        Post(() =>
        {
            if (task.Answer.Task.IsCompleted) return;
            _tasks.Insert(0, task);
            if (_tasks.Count > MaxTasks) _tasks.RemoveAt(MaxTasks);
            Raise();
        });
        using var stop = cancel.Register(() => task.Answer.TrySetCanceled(cancel));
        return await task.Answer.Task.ConfigureAwait(false);
    }

    private void RequestEnded(ChatRequest request, string status, string? error)
    {
        if (_tasks.FirstOrDefault(t => ReferenceEquals(t.Request, request)) is not { } task) return;
        bool agreed = task.State == ChatTaskState.Working;
        (task.Error, task.State) = (error, status switch
        {
            "succeeded" => ChatTaskState.Done,
            "denied" => ChatTaskState.Refused,
            "cancelled" => error == BridgeFault.Expired ? ChatTaskState.Expired : ChatTaskState.Cancelled,
            _ => ChatTaskState.Failed,
        });
        if (agreed) _vm.Say(Summary(task));
        Raise();
    }

    /// <summary>How it stands, in one line.</summary>
    public string Summary(ChatTask task)
    {
        string F(string key, params object[] values) => string.Format(CultureInfo.InvariantCulture, T(key), values);
        if (task.Carried is { Made: { } file }) return F("chat.request.exported", file.FullPath);
        if (task.Carried is { Items: var items } && task.State != ChatTaskState.Working)
            return F("chat.request.done", items.Count(i => i.Outcome == ItemOutcome.Done), items.Count(i => i.Outcome == ItemOutcome.Skipped), items.Count(i => i.Outcome == ItemOutcome.Failed));
        return task.State == ChatTaskState.Failed ? F("chat.request.failed", task.Error ?? "") : T("chat.request.state." + task.State.ToString().ToLowerInvariant());
    }

    /// <summary>The 專案 page's database, opened when it was not yet.</summary>
    private Task<WorkspaceService?> Service() => Dispatcher.UIThread.InvokeAsync(() => _disposed ? Task.FromResult<WorkspaceService?>(null) : _vm.OpenProjects());

    private async Task<Result<T>> Ask<T>(Func<WorkspaceService, Result<T>> call) =>
        await Service().ConfigureAwait(false) is { } s ? await Try(() => call(s)).ConfigureAwait(false) : Result<T>.Fail(LeafErrors.ToolUnavailable, "closed");

    private async Task<Result<ChatCarried>> Carry(ChatRequest request, Func<bool> still)
    {
        var done = request.Export is { } export ? await Export(export, still).ConfigureAwait(false) : await Ask(s => Result<ChatCarried>.Success(new ChatCarried(s.ChatFiles.Carry(request.Steps!, still)))).ConfigureAwait(false);
        if (done.Ok)
            Post(() =>
            {
                if (_tasks.FirstOrDefault(t => ReferenceEquals(t.Request, request)) is { } task) task.Carried = done.Value;
            });
        return done;
    }

    /// <summary>The worker makes the note's text, then it is written as a new file, if that is still allowed.</summary>
    private async Task<Result<ChatCarried>> Export(ChatExport export, Func<bool> still)
    {
        var run = await Ask(s => s.ChatFiles.StartExport(export)).ConfigureAwait(false);
        if (!run.Ok) return Result<ChatCarried>.Fail(run.Failure!);
        Post(() => _ = _vm.Projects?.ChatWrote());            // the worker looks at once
        long until = Environment.TickCount64 + (long)ExportTime.TotalMilliseconds;
        while (true)
        {
            bool go = still();
            if (!go || Environment.TickCount64 > until)
            {
                _ = await Ask(s => s.Workflows.CancelRun(run.Value.Id)).ConfigureAwait(false);
                return Result<ChatCarried>.Fail(go ? LeafErrors.ToolUnavailable : LeafErrors.RegistryAccessDenied, go ? "worker_time" : "stopped");
            }
            var made = await Ask(s => s.ChatFiles.FinishExport(export, run.Value.Id)).ConfigureAwait(false);
            if (!made.Ok)
            {
                _ = await Ask(s => s.Workflows.CancelRun(run.Value.Id)).ConfigureAwait(false);       // refused when it is over already
                return Result<ChatCarried>.Fail(made.Failure!);
            }
            if (made.Value is { } file) return Result<ChatCarried>.Success(new ChatCarried([], run.Value.Id, file));
            await Task.Delay(300).ConfigureAwait(false);
        }
    }

    /// <summary>復原: only the person, also while the bridge is off.</summary>
    public async Task PutBack(ChatTask task)
    {
        if (task.PuttingBack || !task.HasToPutBack) return;
        task.PuttingBack = true;
        Raise();
        var left = task.Left;
        Result<IReadOnlyList<ItemResult?>> back;
        try { back = await Ask(s => Result<IReadOnlyList<ItemResult?>>.Success(s.ChatFiles.PutBack(task.Request.Steps!, left))); }
        catch (OperationCanceledException) { return; }           // the program is closing
        finally { task.PuttingBack = false; }
        if (back.Ok)
        {
            task.Back = [.. back.Value.Select((r, i) => r ?? task.Back?[i])];
            _vm.Say(string.Format(CultureInfo.InvariantCulture, T("chat.request.back"), back.Value.Count(r => r is { Outcome: ItemOutcome.Done }), back.Value.Count(r => r is not null and not { Outcome: ItemOutcome.Done })));
        }
        else _vm.Say(string.Format(CultureInfo.InvariantCulture, T("chat.request.failed"), back.Failure!.Code));
        Raise();
    }
}
