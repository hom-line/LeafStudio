extern alias leafcore;

using DuplexScanPDF.Shell.UI.HomeChat;
using leafcore::Leaf.Bridge;
using LeafStem.UI.Workbench;

namespace DuplexScanPDF.Shell.UI.Chat;

/// <summary>S6.LH5 (G1, G2 A): Leaf Chat's 工作台 in Leaf Studio: the main 工作台's folder, and the AI programs' list of proposals, where
/// its changes wait as theirs do. 同意 and 還原 go through the 工作台 (Local History first, a file open and not saved is never written).</summary>
internal sealed class ShellChatWorkbench(ShellViewModel vm) : IChatWorkbench
{
    public string? Root => vm.Workbench?.Root;

    public IReadOnlyList<string> Forbidden => vm.Ai?.ForbiddenFolders ?? AiPrograms.AiPrograms.Forbidden(null);

    public AiFileProposalStore? Store => vm.Ai?.Files;

    private AiProposal? Of(Guid id) => Store?.All().FirstOrDefault(p => p.Id == id) is { } p ? new AiProposal(p.Id, p.Program, p.Path, p.BaseStamp, p.Why, p.Made) : null;

    public async Task<string?> Accept(Guid id)
    {
        if (vm.Workbench is not { } w) return "chat.turn.nowb";
        if (Of(id) is not { } p) return "chat.turn.gone";
        if (w.AcceptProblem(p) is { } problem) return problem;
        return await w.Accept(p) ? null : "chat.turn.notwritten";
    }

    public void Refuse(Guid id)
    {
        if (vm.Workbench is { } w && Of(id) is { } p) w.Refuse(p);
        else if (Store is { } store) store.Decide(id, AiProposalState.Refused, null, DateTimeOffset.UtcNow);
    }

    public bool Show(Guid id)
    {
        if (vm.Workbench is null) return false;
        vm.Navigate(ShellViewModel.WorkbenchKey);
        return vm.Workbench.ShowProposal(id);
    }

    public async Task<string?> Undo(string path, string? before, string written)
    {
        if (vm.Workbench is not { } w) return "chat.turn.nowb";
        return Said(await w.UndoChatChange(path, before, written));
    }

    public Task<int> KeepBefore(IReadOnlyList<string> paths) => vm.Workbench is { } w ? w.KeepBeforeCommand(paths) : Task.FromResult(0);

    public async Task<string?> UndoCommand(string path, string? before, string? after)
    {
        if (vm.Workbench is not { } w) return "chat.turn.nowb";
        return Said(await w.UndoCommandChange(path, before, after));
    }

    private static string? Said(WorkbenchViewModel.UndoResult result) => result switch
        {
            WorkbenchViewModel.UndoResult.Done => null,
            WorkbenchViewModel.UndoResult.Unsaved => "chat.turn.undo.unsaved",
            WorkbenchViewModel.UndoResult.Changed => "chat.turn.undo.changed",
            WorkbenchViewModel.UndoResult.NoHistory => "chat.turn.undo.nohistory",
            WorkbenchViewModel.UndoResult.Outside => "chat.turn.undo.outside",
            _ => "chat.turn.undo.failed",
        };

    public async Task<ChatTestRun> RunTests(IReadOnlyList<string> paths)
    {
        if (vm.Workbench is not { } w) return new("chat.turn.nowb", 0, 0, 0, "");
        vm.Navigate(ShellViewModel.WorkbenchKey);
        var run = await w.RunTestsFor(paths);
        return new(run.Problem, run.Found, run.Passed, run.Failed, ChatTurnTests.Failures(run.Failures.Select(t => (t.FullyQualifiedName, t.ErrorMessage))));
    }
}
