using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.68 T664-: Leaf Chat's 5 old problems (spec _handoff/S6_68_NAV_CHAT_FIXES_SPEC_zh_TW.md, F1-F5 A).</summary>
internal static partial class Program
{
    private static ChatConversation S668Saved(string chat, Guid id) => new ChatHistory(chat).Load(id)!;

    /// <summary>Gives a few parts at once (none shown yet: the screen shows a growing answer every 80 ms), then waits to be stopped.</summary>
    private sealed class S668Quick : IChatModel
    {
        public async IAsyncEnumerable<string> Answer(IReadOnlyList<ChatTurn> turns, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancel)
        {
            for (int i = 0; i < 5; i++) yield return "甲" + i;
            await Task.Delay(Timeout.Infinite, cancel);
        }
    }

    /// <summary>T664 (F1-F4): 新對話 while an answer comes keeps the question and what came; the list opens what is on the disk; a regenerated answer
    /// that fails or is stopped gives the old one back; Canvas's long question is asked again whole.</summary>
    private static void T664ChatKept()
    {
        string chat = NewDir("s668-chat");
        var model = new S642Model { Wait = 40 };
        IChatModel current = new S668Quick();
        var runtime = new S642Runtime(() => new ChatStart(current, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar));
            var home = vm.HomeChat;

            // F1: what came but was not shown yet is kept too (review)
            S642Say(view, "零題");
            Pump(() => home.Lines.Count == 2 && home.Lines[1].Latest?.Invoke() == "甲0甲1甲2甲3甲4");
            True(home.Lines[1].Text.Length < "甲0甲1甲2甲3甲4".Length, "not all shown yet: " + home.Lines[1].Text);
            Guid zero = home.Id;
            vm.Actions.Run("home.new");
            Pump(() => !home.Answering && home.Saving.IsCompleted);
            Eq(("零題", "甲0甲1甲2甲3甲4", true), (S668Saved(chat, zero).Turns[0].Text, S668Saved(chat, zero).Turns[1].Text, S668Saved(chat, zero).Turns[1].Stopped), "all that came is kept");
            current = model;

            // F1: 新對話 while it answers
            S642Say(view, "第一題");
            Pump(() => home.Lines.Count == 2 && home.Lines[1].Text.Contains("字2", StringComparison.Ordinal));
            Guid first = home.Id;
            vm.Actions.Run("home.new");
            Pump(() => !home.Answering && File.Exists(Path.Combine(chat, first.ToString("D") + ".json")));
            Pump(() => S668Saved(chat, first) is { Turns.Count: 2 });
            var kept = S668Saved(chat, first);
            Eq(("第一題", true), (kept.Turns[0].Text, kept.Turns[1].Stopped), "the question and the stopped answer are kept");
            True(kept.Turns[1].Text.StartsWith("字0字1字2", StringComparison.Ordinal), "what came is kept: " + kept.Turns[1].Text);

            // F3: a regenerated answer that fails
            model.Wait = 1;
            S642Say(view, "第二題");
            Pump(() => !home.Answering && home.Lines.Count == 2 && home.Lines[1].Text.EndsWith("字19", StringComparison.Ordinal));
            Guid second = home.Id;
            string answer = home.Lines[1].Text;
            Pump(() => S668Saved(chat, second) is { Turns.Count: 2 });
            model.Part = i => throw new InvalidOperationException("模型壞了");
            True(home.Regenerate(), "regenerate");
            Pump(() => !home.Answering);
            Pump(() => true);
            Eq((2, answer), (home.Lines.Count, home.Lines[^1].Text), "the old answer is back after a failure");
            Pump(() => home.Saving.IsCompleted);
            Eq(answer, S668Saved(chat, second).Turns[^1].Text, "and on the disk once written");

            // F3: stopped while it comes
            model.Wait = 60;
            model.Part = i => i < 20 ? "新" + i : null;
            True(home.Regenerate(), "regenerate again");
            Pump(() => home.Answering && home.Lines[^1].Text.Contains("新1", StringComparison.Ordinal));
            home.Stop();
            Pump(() => !home.Answering);
            Pump(() => true);
            // CHAT_VERSIONS V4 A (user 2026-12-27: 「四個都可以改」): stopped with words, the new one stays (stopped); the old one is its first version
            var stoppedLine = home.Lines[^1];
            Eq((2, true, 2, answer), (home.Lines.Count, stoppedLine.Stopped && stoppedLine.Text.StartsWith("新0", StringComparison.Ordinal), stoppedLine.Versions.Count, stoppedLine.Versions[0].Text), "after 停止: the new one stays, the old one is a version");
            Pump(() => home.Saving.IsCompleted);
            Eq(answer, S668Saved(chat, second).Turns[^1].Versions?[0].Text, "and on the disk once written");

            // F3: a good one replaces it
            model.Wait = 1;
            True(home.Regenerate(), "regenerate a third time");
            Pump(() => !home.Answering);
            Eq("新0新1新2新3新4新5新6新7新8新9新10新11新12新13新14新15新16新17新18新19", home.Lines[^1].Text, "a new answer that came replaces it");

            // F1 with 重新產生: 新對話 while the new answer comes keeps the old one
            model.Wait = 60;
            model.Part = i => i < 20 ? "又" + i : null;
            string good = home.Lines[^1].Text;
            True(home.Regenerate(), "regenerate, then 新對話");
            Pump(() => home.Answering && home.Lines[^1].Text.Contains("又1", StringComparison.Ordinal));
            vm.Actions.Run("home.new");
            Pump(() => !home.Answering && home.Saving.IsCompleted);
            // CHAT_VERSIONS V4 A (user 2026-12-27: 「可以改」): what came is kept (stopped), the answer it was to replace is its version
            var left = S668Saved(chat, second).Turns[^1];
            Eq((true, good), (left.Stopped && left.Text.StartsWith("又0", StringComparison.Ordinal), left.Versions is { Count: >= 2 } lv ? lv[^2].Text : ""), "the answer it was to replace is kept as a version");
            good = left.Text;

            // review: blanks are no answer; what the person put ready for the next question stays
            var back = home.OpenLatest(S668Saved(chat, second));          // never .Result on the window's thread
            Pump(() => back.IsCompleted && home.Id == second && home.Lines.Count == 2);
            model.Part = i => i < 3 ? "   " : null;
            home.Pending.Add(new ChatAttachment("下一題.txt", "text", "給下一題的"));
            True(home.Regenerate(), "regenerate into blanks");
            Pump(() => !home.Answering);
            Eq((good, "下一題.txt", "給下一題的"), (home.Lines[^1].Text, home.Pending.Single().Name, home.Pending.Single().Text), "blanks give the old one back; the file for the next question is still there");
            True(model.Asked[^1].All(t => t.Attachments is not { Count: > 0 }), "it was not sent with the question asked again");
            home.Pending.Clear();

            // F4: Canvas's long question asked again whole
            model.Wait = 1;
            model.Part = i => i < 3 ? "答" + i : null;
            string longQuestion = string.Concat(Enumerable.Repeat("長問題的一段文字。", 2000));          // 18,000 characters
            True(longQuestion.Length > HomeChatViewModel.MaxInput && longQuestion.Length < ChatCanvas.MaxAsk, "longer than one typed");
            True(home.Send(longQuestion, ChatCanvas.MaxAsk), "asked from Canvas");
            Pump(() => !home.Answering);
            True(home.Regenerate(), "asked again");
            Pump(() => !home.Answering);
            int asked = model.Asked.Count;
            True(home.Regenerate(), "asked a third time");
            Pump(() => !home.Answering);
            Eq((asked + 1, longQuestion, longQuestion), (model.Asked.Count, model.Asked[^1][^1].Text, home.Lines[^2].Text), "asked again whole, and kept whole");
            // read back from the file (its own limit is not kept there): still asked whole
            Guid canvas = home.Id;
            Pump(() => home.Saving.IsCompleted);
            vm.Actions.Run("home.new");
            var again = home.OpenLatest(S668Saved(chat, canvas));
            Pump(() => again.IsCompleted && home.Id == canvas);
            True(home.Regenerate(), "asked again after it was read back");
            Pump(() => !home.Answering);
            Eq(longQuestion, model.Asked[^1][^1].Text, "asked whole after it was read back");

            // F2: the list opens what is on the disk, not the older copy it shows
            Guid third = home.Id;
            Pump(() => File.Exists(Path.Combine(chat, third.ToString("D") + ".json")));
            var listed = S668Saved(chat, first);
            vm.Actions.Run("home.new");
            True(new ChatHistory(chat).Update(first, d => d with { Turns = [.. d.Turns, new ChatTurn("user", "後來加的"), new ChatTurn("assistant", "後來的回答")] }), "changed on the disk");
            // a write waits (held back here); the list's older copy is picked meanwhile: it opens once the write is done, as written
            var gate = new TaskCompletionSource();
            home.HoldSaves(gate.Task);
            _ = home.Rename(listed, "後來改的名字");
            var picked = home.OpenLatest(listed);
            Pump(() => true);
            True(home.Id != first && !picked.IsCompleted, "not opened while the write waits");
            gate.SetResult();
            Pump(() => picked.IsCompleted);
            True(picked.Result, "opened");
            Eq((first, "後來改的名字", 4, "後來的回答"), (home.Id, home.Title, home.Lines.Count, home.Lines[^1].Text), "what is on the disk is shown");

            // one still being read is not shown after 新對話 (review)
            vm.Actions.Run("home.new");
            Guid fresh = home.Id;
            var gate2 = new TaskCompletionSource();
            home.HoldSaves(gate2.Task);
            var stale = home.OpenLatest(listed);
            vm.Actions.Run("home.new");
            fresh = home.Id;
            gate2.SetResult();
            Pump(() => stale.IsCompleted);
            Eq((false, fresh), (stale.Result, home.Id), "新對話 stays");
        }
        finally { window.Close(); }
    }

    /// <summary>A conversation of <paramref name="questions"/> side-by-side turns (A chosen, B and beam kept).</summary>
    private static ChatConversation S668Sides(int questions) => new(Guid.NewGuid(), "並排", DateTimeOffset.Now,
        [.. Enumerable.Range(0, questions).SelectMany(i => new[]
        {
            new ChatTurn("user", $"第 {i + 1} 題：比較兩個模型？"),
            new ChatTurn("assistant", $"A 的回答 {i + 1}：" + new string('甲', 120), Side: new ChatSide("A", "model-a",
                [new ChatOther("B", "model-b", $"B 的回答 {i + 1}：" + new string('乙', 120)), new ChatOther("beam", "model-a", $"融合 {i + 1}：" + new string('丙', 120))])),
        })]);

    /// <summary>T665 (F5): a long conversation of side-by-side turns opens and scrolls with no pause of 1.5 s.</summary>
    private static void T665SideBySideLong()
    {
        string chat = NewDir("s668-sides");
        var c = S668Sides(200);
        var history = new ChatHistory(chat);
        True(history.Save(c), "saved");
        // branches after a few turns: the markers are counted for every line
        for (int k = 1; k <= 5; k++)
            True(history.Save(new ChatConversation(Guid.NewGuid(), "分支 " + k, DateTimeOffset.Now, [.. c.Turns.Take(k * 40)], From: new ChatBranch(c.Id, k * 40))), "branch saved");
        var (window, vm, view) = S642Open(chat, () => null);
        try
        {
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar));
            var (open, fill, scroll) = S667Through(vm, view, c);
            Eq(800, vm.HomeChat.Lines.Count, "200 questions, 3 answers each");
            Console.WriteLine($"  note: T665 200 side-by-side turns: open {open:0.000}s, drawn {fill:0.000}s, scrolled {scroll:0.000}s");
            Measurements["s668_sides_open_s"] = Math.Round(open, 3);
            Measurements["s668_sides_scroll_s"] = Math.Round(Math.Max(fill, scroll), 3);
            True(open < 1.5 && fill < 1.5 && scroll < 1.5, $"open {open:0.000} s, drawn {fill:0.000} s, scrolled {scroll:0.000} s");
            Pump(() => vm.HomeChat.Branches.Count == 5);
            Pump(() => true);
            True(_maxUiSlice < 1.5, "with its branches shown: " + _maxUiSlice);
            Eq(5, view.GetVisualDescendants().OfType<Button>().Count(b => b.Name?.StartsWith("HomeChatLineBranches", StringComparison.Ordinal) == true), "the branch markers");
            Eq(400, vm.HomeChat.TurnCounts()[^1], "the turns counted at once");
            Eq(vm.HomeChat.TurnCountTo(400), vm.HomeChat.TurnCounts()[400], "the same as one at a time");
        }
        finally { window.Close(); }
    }
}
