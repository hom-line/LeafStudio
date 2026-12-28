using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.HomeChat;
using DuplexScanPDF.Shell.UI.Sync;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>CHAT_RISKS part 2, T999, T1000, T1017-T1021 (spec _handoff/CHAT_RISKS_R3_SPEC_zh_TW.md, R3 A, Q1-Q6 all A, the user 2026-12-27):
/// the conversation Leaf Chat shows is brought up to date by a sync. Two fake computers (their own chat folders) share one throw-away sync
/// folder (S6.83t's way); nothing reaches the network or a real folder. LH4 uses T1001-T1016.</summary>
internal static partial class Program
{
    /// <summary>A computer whose Leaf Chat shows <paramref name="c"/>: the sync asks Leaf Chat what it may do with it (as the window does).</summary>
    private static (S683tPc Pc, HomeChatViewModel Vm, CVModel Model) R3Shows(string tag, ChatConversation c, int minutesAgo)
    {
        var pc = S683tComputer(tag);
        S683tSay(pc, c, minutesAgo);
        var model = new CVModel();
        var vm = CVVm(model, pc.History, pc.Chat);
        True(vm.Open(pc.History.Load(c.Id)!), "shown");
        pc.Sync.Open = p => string.Equals(Path.GetFullPath(p), Path.GetFullPath(pc.File(vm.Id)), StringComparison.OrdinalIgnoreCase) ? vm.SyncState() : NoteOpen.Closed;
        return (pc, vm, model);
    }

    /// <summary>After a sync, as the window does: the list, and the conversation shown read again (or the note of a copy).
    /// R3 check fix: only when the report says a file here was written, as <c>AccountSync</c> does.</summary>
    private static void R3Arrived(HomeChatViewModel vm, NotesReport r) { if (r.Wrote) vm.Arrived(r.ConflictFrom ?? []); }

    /// <summary>T999 (Q1 A): shown and idle: written, then read again (<see cref="NoteOpen.Shown"/>); answering: the next sync; a side-by-side
    /// turn last with 並排比較 on: never written over.</summary>
    private static void T999R3State()
    {
        var c = S683tNew("看著的", "一", "二");
        var (_, vm, model) = R3Shows("t999", c, 5);
        Eq(NoteOpen.Shown, vm.SyncState(), "idle: brought up to date");
        model.Wait = 60;
        model.Part = (n, i) => i < 20 ? new ChatPart("字" + i, false) : null;
        True(vm.Send("三"), "asked");
        Pump(() => vm.Answering);
        Eq(NoteOpen.Unsaved, vm.SyncState(), "answering: the next sync");
        vm.Stop();
        Pump(() => !vm.Answering && vm.Saving.IsCompleted);
        Eq(NoteOpen.Shown, vm.SyncState(), "answered and written: brought up to date");
        var side = c with { Turns = [c.Turns[0], c.Turns[1] with { Side = new ChatSide("A", "a", [new ChatOther("B", "b", "乙")]) }] };
        True(vm.Open(side), "a side-by-side turn last");
        Eq(NoteOpen.Shown, vm.SyncState(), "並排比較 off: brought up to date");
        True(vm.SetCompare("other-model"), "並排比較 on");
        Eq(NoteOpen.Open, vm.SyncState(), "並排比較 on with a side-by-side turn last: never written over");
        vm.Dispose();
    }

    /// <summary>T1000 (R3 A, Q2 A): the other computer went on with the conversation shown here: one conversation (no copy), the screen
    /// shows the new turns, the note says so once; the files put ready stay. Nothing changed: not read again.</summary>
    private static void T1000R3Update()
    {
        var files = new FolderProvider(NewDir("t1000-remote"));
        var a = S683tComputer("t1000a");
        var c = S683tSay(a, S683tNew("一起看的", "一", "二"), 30);
        a.Run(files);
        var (b, vm, _) = R3Shows("t1000b", c, 30);
        b.Run(files);
        vm.Pending.Add(new ChatAttachment("下一題.txt", "text", "給下一題的"));
        R3Arrived(vm, b.Run(files));
        Pump(() => true);
        False(vm.Updated, "nothing changed: not read again");
        S683tSay(a, S683tMore(c, "三", "四"), 5);
        a.Run(files);
        var r = b.Run(files);
        Eq((1, 0), (r.Downloaded, r.Conflicts), "written here, no copy");
        R3Arrived(vm, r);
        Pump(() => vm.Updated);
        Eq((4, "四"), (vm.Lines.Count, vm.Lines[^1].Text), "the screen shows the new turns");
        Eq("下一題.txt", vm.Pending.Single().Name, "the file put ready stays");
        Eq(1, b.History.All().Count, "one conversation");
        True(vm.Send("五"), "asked on");
        Pump(() => !vm.Answering);
        False(vm.Updated, "the note goes once something else happens");
        vm.Dispose();
    }

    /// <summary>T1017 (Q1, Q2 A): answering here: this sync waits. Then both went on differently (a real conflict): the screen as it is, the
    /// other computer's a new conversation in the list, the note says so.</summary>
    private static void T1017R3Conflict()
    {
        var files = new FolderProvider(NewDir("t1017-remote"));
        var a = S683tComputer("t1017a");
        var c = S683tSay(a, S683tNew("各說各的", "一", "二"), 30);
        a.Run(files);
        var (b, vm, model) = R3Shows("t1017b", c, 30);
        b.Run(files);
        S683tSay(a, S683tMore(c, "a 問的", "a 答的"), 20);
        a.Run(files);
        model.Wait = 60;
        model.Part = (n, i) => i < 20 ? new ChatPart("b" + i, false) : null;
        True(vm.Send("b 問的"), "asked here");
        Pump(() => vm.Answering);
        Eq(1, b.Run(files).Skipped, "answering: waits");
        Pump(() => !vm.Answering && vm.Saving.IsCompleted);
        var r = b.Run(files);
        Eq(1, r.Conflicts, "a real conflict: a copy");
        R3Arrived(vm, r);
        Pump(() => vm.Copied);
        Eq((4, "b 問的"), (vm.Lines.Count, vm.Lines[2].Text), "the screen as it is");
        var copy = b.History.All().Single(x => x.Id != c.Id);
        Eq("a 答的", copy.Turns[^1].Text, "the other computer's turns in the copy");
        vm.Dispose();
    }

    private static ChatConversation R3Again(ChatConversation c, params (string Text, int MinutesAgo)[] answers)
    {
        var first = new ChatVersion(c.Turns[^1].Text);
        var all = new List<ChatVersion> { first };
        all.AddRange(answers.Select(x => new ChatVersion(x.Text, Model: "m", At: DateTimeOffset.Now.AddMinutes(-x.MinutesAgo))));
        var v = all[^1];
        return c with { Turns = [.. c.Turns.SkipLast(1), c.Turns[^1] with { Text = v.Text, Versions = all, Shown = all.Count - 1 }], Updated = DateTimeOffset.Now };
    }

    /// <summary>T1018 (Q3 A): both computers answered the last answer again: one conversation, the versions of both (the first one once, by
    /// time, the newest shown), no copy; at most 10.</summary>
    private static void T1018R3BothAgain()
    {
        var files = new FolderProvider(NewDir("t1018-remote"));
        var a = S683tComputer("t1018a");
        var b = S683tComputer("t1018b");
        var c = S683tSay(a, S683tNew("都重新回答", "問", "原本的"), 60);
        a.Run(files);
        b.Run(files);
        S683tSay(a, R3Again(c, ("a 的", 30)), 30);
        S683tSay(b, R3Again(c, ("b 的", 10)), 10);
        a.Run(files);
        Eq(0, b.Run(files).Conflicts, "no copy");
        a.Run(files);
        foreach (var (pc, name) in new[] { (a, "a"), (b, "b") })
        {
            var got = pc.History.All().Single();
            var last = got.Turns[^1];
            Eq(("原本的|a 的|b 的", 2, "b 的"), (string.Join("|", last.Versions!.Select(v => v.Text)), last.Shown, last.Text), name + ": both sides' versions, the newest shown");
        }
        // at most 10: the oldest go
        var d = S683tSay(a, S683tNew("很多次", "問", "原本的"), 120);
        a.Run(files);
        b.Run(files);
        S683tSay(a, R3Again(d, [.. Enumerable.Range(0, 6).Select(i => ("a" + i, 100 - i * 2))]), 50);
        S683tSay(b, R3Again(d, [.. Enumerable.Range(0, 6).Select(i => ("b" + i, 99 - i * 2))]), 40);
        a.Run(files);
        b.Run(files);
        var many = b.History.Load(d.Id)!.Turns[^1];
        Eq((10, "a1", "b5"), (many.Versions!.Count, many.Versions[0].Text, many.Text), "at most 10, the oldest gone");
    }

    /// <summary>T1022 (R3 check fix, Q3 A): the computer that joins both answers again while showing the conversation: the report says a
    /// file here was written (<see cref="NotesReport.Wrote"/>), so the screen shows the joined versions and the note, as on the other one.</summary>
    private static void T1022R3JoinedShown()
    {
        var files = new FolderProvider(NewDir("t1022-remote"));
        var a = S683tComputer("t1022a");
        var c = S683tSay(a, S683tNew("合併的這台", "問", "原本的"), 60);
        a.Run(files);
        var (b, vm, _) = R3Shows("t1022b", c, 60);
        b.Run(files);
        S683tSay(a, R3Again(c, ("a 的", 10)), 10);
        a.Run(files);
        S683tSay(b, R3Again(c, ("b 的", 30)), 30);
        True(vm.Open(b.History.Load(c.Id)!), "b shows its own again");
        Eq(2, vm.Lines[^1].Versions!.Count, "b: its two versions");
        var r = b.Run(files);
        Eq((0, 0, 1), (r.Downloaded, r.Conflicts, r.Joined), "joined here and sent: not a download, no copy");
        True(r.Wrote, "the report says a file here was written");
        R3Arrived(vm, r);
        Pump(() => vm.Updated);
        Eq(("原本的|b 的|a 的", "a 的"), (string.Join("|", vm.Lines[^1].Versions!.Select(v => v.Text)), vm.Lines[^1].Text), "the screen: both sides' versions, the newest shown");
        var none = b.Run(files);
        False(none.Wrote, "nothing new: nothing written");
        vm.Dispose();
    }

    /// <summary>T1019 (Q4 A): one computer showed another version, the other asked on: joined (the other's, longer), no copy. As long, only the
    /// version shown differs: the newer.</summary>
    private static void T1019R3ShownOnly()
    {
        var files = new FolderProvider(NewDir("t1019-remote"));
        var a = S683tComputer("t1019a");
        var b = S683tComputer("t1019b");
        var c = S683tSay(a, R3Again(S683tNew("換版本", "問", "原本的"), ("新的", 90)), 60);
        a.Run(files);
        b.Run(files);
        var last = c.Turns[^1];
        S683tSay(a, c with { Turns = [c.Turns[0], last with { Text = "原本的", Shown = 0 }] }, 30);
        S683tSay(b, S683tMore(c, "再問", "再答"), 10);
        a.Run(files);
        Eq(0, b.Run(files).Conflicts, "no copy");
        a.Run(files);
        Eq((4, "再答"), (a.History.Load(c.Id)!.Turns.Count, a.History.Load(c.Id)!.Turns[^1].Text), "joined: the one asked on");
        Eq(1, a.History.All().Count, "one conversation");
        // as long: the newer
        byte[] Of(ChatConversation x) => System.Text.Encoding.UTF8.GetBytes(ChatHistory.ToJson(x).ToJsonString());
        var shown0 = c with { Turns = [c.Turns[0], last with { Text = "原本的", Shown = 0 }] };
        var joined = ChatSync.Join(Of(shown0), 200, Of(c), 100);
        True(joined is not null, "only the version shown differs: joined");
        Eq(0, ChatHistory.FromJson(c.Id, System.Text.Json.Nodes.JsonNode.Parse(joined!)!.AsObject())!.Turns[^1].Shown, "the newer's version shown");
    }

    /// <summary>T1020 (Q3 A): what is not merged: another question before the answers, or a side-by-side turn last: a conflict as before.</summary>
    private static void T1020R3NotMerged()
    {
        byte[] Of(ChatConversation x) => System.Text.Encoding.UTF8.GetBytes(ChatHistory.ToJson(x).ToJsonString());
        var c = S683tNew("不合併", "問", "原本的");
        var mine = R3Again(c, ("a 的", 30));
        var other = R3Again(c with { Turns = [new ChatTurn("user", "別的問題"), c.Turns[1]] }, ("b 的", 10));
        Eq(null, ChatSync.Join(Of(mine), 1, Of(other), 2), "another question: a conflict");
        var side = c with { Turns = [c.Turns[0], c.Turns[1] with { Text = "b 的", Side = new ChatSide("A", "a", [new ChatOther("B", "b", "乙")]) }] };
        Eq(null, ChatSync.Join(Of(mine), 1, Of(side), 2), "a side-by-side turn: a conflict");
        Eq(null, ChatSync.Join(Of(S683tMore(c, "a 問")), 1, Of(S683tMore(c, "b 問")), 2), "different questions after: a conflict, as before");
    }

    /// <summary>T1021 (Q2 A): deleted on the other computer while shown here: it stays (and goes back), as before R3.</summary>
    private static void T1021R3DeletedShown()
    {
        var files = new FolderProvider(NewDir("t1021-remote"));
        var a = S683tComputer("t1021a");
        var c = S683tSay(a, S683tNew("刪掉的", "一", "二"), 30);
        a.Run(files);
        var (b, vm, _) = R3Shows("t1021b", c, 30);
        b.Run(files);
        True(a.History.Delete(c.Id), "deleted on a");
        a.Run(files);
        b.Run(files);
        True(System.IO.File.Exists(b.File(c.Id)), "shown here: it stays");
        Eq(2, vm.Lines.Count, "the screen as it is");
        vm.Dispose();
    }
}
