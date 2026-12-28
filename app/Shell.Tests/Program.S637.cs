extern alias leafcore;

using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Chat;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Workspace;
using CN = DuplexScanPDF.Shell.UI.Chat.ChatCard.Names;
using RN = DuplexScanPDF.Shell.UI.Chat.ChatRequestView;
using WN = DuplexScanPDF.Shell.UI.Chat.ChatWaitingView;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.37 T504-T506 (spec _handoff/S6_37_CHAT_FILES_SPEC_zh_TW.md, Y1-Y7 A): the person sees every step and agrees, or nothing is done.</summary>
internal static partial class Program
{
    /// <summary>The project's folder, writable (and its local worker on).</summary>
    private static RootId S637Writable(string leaf, ProjectId project, bool worker = false)
    {
        using var s = WorkspaceService.Open(leaf, NewDir("s637-temp")).Value;
        var root = s.Content(project).Value.Roots[0].Id;
        True(s.FileOps.SetRootAccess(root, RootAccess.ReadWrite).Ok, "改成可以寫入");
        if (worker) True(s.Worker.Enable(project).Ok, "the worker");
        return root;
    }

    private static JsonObject S637Op(string op, RootId root, string path, string? newName = null, string? target = null)
    {
        var o = new JsonObject { ["op"] = op, ["rootId"] = root.Value.ToString("D"), ["path"] = path };
        if (newName is not null) o["newName"] = newName;
        if (target is not null) o["targetFolder"] = target;
        return o;
    }

    private static JsonObject S637Organize(S634Chat chat, ProjectId project, params JsonObject[] ops) => chat.Invoke("file.organize", project.Value, new JsonObject { ["operations"] = new JsonArray([.. ops]) });

    /// <summary>T504 (Y4, Y5 A): the label, every step, 同意, the results, 復原; 100 steps without a long stop.</summary>
    private static void T504ChatOrganize()
    {
        var (leaf, a, _, _, files) = S634World();
        for (int i = 0; i < 100; i++) File.WriteAllText(Path.Combine(files, "n" + i + ".dat"), "n" + i);
        var root = S637Writable(leaf, a);
        var (window, vm, view, pipe, _) = S634Open(leaf);
        try
        {
            S634On(vm);
            Pump(() => S621Has(view, CN.Pair));
            using var chat = S634Paired(vm, view, pipe);
            S635Allow(vm, a);
            Eq(LeafErrors.SourceInUse.Code, S634Error(S637Organize(chat, a, S637Op("rename", root, "清單.txt", "新.txt"))), "a registered source");
            var names = chat.Invoke("project.content.list", a.Value, new JsonObject { ["kinds"] = new JsonArray("file"), ["rootId"] = root.Value.ToString("D"), ["limit"] = 100 })["output"]!;
            Eq(103, (int)names["total"]!, "the names in the folder");
            vm.Navigate(ShellViewModel.Home);
            Eq("awaiting_confirmation", (string?)S637Organize(chat, a, S637Op("create_folder", root, "新的"), S637Op("move", root, "n0.dat", target: "新的"), S637Op("rename", root, "n1.dat", "甲.dat"),
                S637Op("copy", root, "n2.dat", target: "新的"), S637Op("rename", root, "n3.dat", "n4.dat"))["status"], "it waits");
            Pump(() => vm.Chat.Pending is not null);
            True(vm.CurrentKey == ShellViewModel.Home && window.OwnedWindows.Count == 0, "nothing opened by itself");
            Eq(vm.T("chat.mark.files"), Named<Button>(view, CN.Mark).Content, "the label says so");
            Eq("BRIDGE_BUSY", S634Error(chat.Invoke("view.open", null, new JsonObject { ["page"] = "help" })), "no page is opened meanwhile");
            S634Press(view, CN.Mark);
            Pump(() => S621Has(view, RN.Agree));
            string Step(int i) => Named<TextBlock>(view, RN.Step(i)).Text!;
            True(Step(1).Contains(Path.Combine(files, "n0.dat"), StringComparison.Ordinal) && Step(1).Contains(Path.Combine(files, "新的", "n0.dat"), StringComparison.Ordinal) && S621Has(view, RN.Step(4)), "every step with its whole path: " + Step(1));
            True(!Directory.Exists(Path.Combine(files, "新的")) && !S621Has(view, RN.Undo), "nothing done yet");
            S634Press(view, RN.Agree);
            Pump(() => vm.Chat.Tasks is [{ State: ChatTaskState.Done }] && S621Has(view, RN.Undo));
            True(File.Exists(Path.Combine(files, "新的", "n0.dat")) && File.Exists(Path.Combine(files, "甲.dat")) && File.Exists(Path.Combine(files, "新的", "n2.dat")) && File.ReadAllText(Path.Combine(files, "n4.dat")) == "n4"
                 && File.Exists(Path.Combine(files, "n3.dat")), "done; the taken name was skipped");
            S634Press(view, RN.Undo);
            Pump(() => vm.Chat.Tasks[0] is { PuttingBack: false, Back: not null } && !S621Has(view, RN.Undo));
            True(File.Exists(Path.Combine(files, "n0.dat")) && File.Exists(Path.Combine(files, "n1.dat")) && File.Exists(Path.Combine(files, "新的", "n2.dat")), "復原: the moved and the renamed one");

            Eq("awaiting_confirmation", (string?)S637Organize(chat, a, [.. Enumerable.Range(0, 100).Select(i => S637Op("rename", root, "n" + i + ".dat", "m" + i + ".dat"))])["status"], "100");
            Pump(() => vm.Chat.Pending is not null);
            var sw = Stopwatch.StartNew();
            S634Press(view, CN.Mark);
            Pump(() => S621Has(view, RN.Step(99)));
            True(sw.Elapsed.TotalSeconds < 1.5, "all 100 are there at once: " + sw.Elapsed.TotalSeconds);
            S634Press(view, RN.Refuse);
            Pump(() => vm.Chat.Pending is null && !S621Has(view, RN.Refuse));
            True(Enumerable.Range(0, 100).All(i => File.Exists(Path.Combine(files, "n" + i + ".dat"))), "不同意: all as they were");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T505 (Y4 A): the program leaves, another request comes, 停止: an old page does not answer the new request, and nothing is done.</summary>
    private static void T505ChatNotAgreed()
    {
        var (leaf, a, _, _, files) = S634World();
        File.WriteAllText(Path.Combine(files, "x.dat"), "x");
        var root = S637Writable(leaf, a);
        var (window, vm, view, pipe, _) = S634Open(leaf);
        try
        {
            S634On(vm);
            Pump(() => S621Has(view, CN.Pair));
            using var chat = S634Paired(vm, view, pipe);
            S635Allow(vm, a);
            S637Organize(chat, a, S637Op("create_folder", root, "一"));
            Pump(() => vm.Chat.Pending is not null);
            var old = vm.Chat.Pending!;
            S634Press(view, CN.Mark);
            Pump(() => S621Has(view, RN.Agree));
            var agree = Named<Button>(view, RN.Agree);
            var cancel = chat.Call("action.cancel", new JsonObject { ["invocationId"] = old.Request.Invocation.ToString("D") });
            True((bool)cancel!["result"]!["accepted"]!, "taken back");
            Pump(() => vm.Chat.Pending is null && !S621Has(view, RN.Agree));
            Eq(vm.T("chat.request.state.cancelled"), Named<TextBlock>(view, RN.Status).Text, "the page says so");
            S637Organize(chat, a, S637Op("rename", root, "x.dat", "y.dat"));
            Pump(() => vm.Chat.Pending is not null);
            agree.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            True(vm.Chat.Pending is { State: ChatTaskState.Waiting } && !S621Has(view, RN.Agree), "the old page's button does not answer the new request");
            S634Press(view, RN.Back);
            Pump(() => S621Has(view, WN.Request(0)));
            var off = vm.Chat.SetOn(false);
            Pump(() => off.IsCompleted && vm.Chat.Pending is null);
            True(!Directory.Exists(Path.Combine(files, "一")) && File.Exists(Path.Combine(files, "x.dat")) && !S621Has(view, WN.Request(0)), "停止: nothing was done");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T506: a note is written as a new file after 同意, by the local worker; the same name gets (2).</summary>
    private static void T506ChatExport()
    {
        var (leaf, a, _, note, files) = S634World();
        var root = S637Writable(leaf, a, worker: true);
        File.WriteAllText(Path.Combine(files, "會議.md"), "the person's");
        var (window, vm, view, pipe, _) = S634Open(leaf, worker: S614Worker(false));
        try
        {
            S634On(vm);
            Pump(() => S621Has(view, CN.Pair));
            using var chat = S634Paired(vm, view, pipe);
            S635Allow(vm, a);
            var r = chat.Invoke("note.export", a.Value, new JsonObject { ["noteId"] = note.Value.ToString("D"), ["format"] = "markdown", ["rootId"] = root.Value.ToString("D") });
            Eq("awaiting_confirmation", (string?)r["status"], "it waits: " + r.ToJsonString());
            Pump(() => vm.Chat.Pending is not null);
            Eq(vm.T("chat.mark.export"), Named<Button>(view, CN.Mark).Content, "the label says so");
            S634Press(view, CN.Mark);
            Pump(() => S621Has(view, RN.Agree));
            True(Named<TextBlock>(view, RN.Step(0)).Text!.Contains(Path.Combine(files, "會議.md"), StringComparison.Ordinal), "where");
            S634Press(view, RN.Agree);
            Pump(() => vm.Chat.Tasks is [{ State: not ChatTaskState.Working }]);
            Eq(ChatTaskState.Done, vm.Chat.Tasks[0].State, "done " + vm.Chat.Tasks[0].Error);
            True(File.ReadAllText(Path.Combine(files, "會議.md")) == "the person's" && File.ReadAllText(Path.Combine(files, "會議 (2).md")).Contains("三月五日", StringComparison.Ordinal), "a new file");
        }
        finally { Close(window, vm); }
    }
}
