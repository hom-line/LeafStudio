using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Avalonia.Automation;
using Avalonia.Controls;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;
using DuplexScanPDF.Translate;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>CHAT_VERSIONS T991-: 重新回答 keeps the answer it replaces as a version (spec _handoff/CHAT_VERSIONS_SPEC_zh_TW.md, V1-V14 A,
/// the user 2026-12-27).</summary>
internal static partial class Program
{
    /// <summary>A model whose answers are counted (S6.LH3's grey suggestions not), which can break off after the parts of one answer.</summary>
    private sealed class CVModel : IChatModel
    {
        public readonly List<ChatAsk> Asks = [];
        /// <summary>(answer number from 1, part number) → the part; null ends the answer.</summary>
        public Func<int, int, ChatPart?> Part = (n, i) => i == 0 ? new ChatPart("答" + n, false) : null;
        public int Wait = 1;
        public int BreakAt = -1;
        private int _answers;

        public async IAsyncEnumerable<string> Answer(IReadOnlyList<ChatTurn> turns, [EnumeratorCancellation] CancellationToken cancel)
        {
            await foreach (var p in Stream(new ChatAsk(turns), cancel)) if (!p.Thought) yield return p.Text;
        }

        public async IAsyncEnumerable<ChatPart> Stream(ChatAsk ask, [EnumeratorCancellation] CancellationToken cancel)
        {
            if (SLH3Model.Ghost(ask)) yield break;
            int n;
            lock (Asks)
            {
                Asks.Add(ask);
                n = ++_answers;
            }
            for (int i = 0; Part(n, i) is { } part; i++)
            {
                await Task.Delay(Wait, cancel);
                yield return part;
            }
            if (n == BreakAt) throw new ModelEngineException("ENGINE_CUT", "the answer ended before [DONE]");
        }
    }

    private static HomeChatViewModel CVVm(CVModel model, ChatHistory history, string chat, S645Tools? tools = null) =>
        new(() => new S642Runtime(() => new ChatStart(model, null)), history, chat) { Tools = tools };

    private static void CVAsk(HomeChatViewModel vm, string text)
    {
        True(vm.Send(text), "asked: " + text);
        Pump(() => !vm.Answering);
    }

    private static void CVAgain(HomeChatViewModel vm, string what)
    {
        True(vm.Regenerate(), "重新回答: " + what);
        Pump(() => !vm.Answering);
    }

    private static JsonNode CVTurn(string chat, Guid id, int turn)
    {
        string file = Path.Combine(chat, id.ToString("D") + ".json");
        JsonNode? t = null;
        Pump(() => (t = S643Json(file)?["turns"] is JsonArray a && a.Count > turn ? a[turn] : null) is not null);
        return t!;
    }

    /// <summary>T991 (V1-V3, V9 A): 重新回答 twice: three versions, oldest first, the newest shown; in the file with the model and the time, the
    /// turn's text the one shown; at most 10 (the oldest goes).</summary>
    private static void T991VersionsKept()
    {
        string chat = NewDir("cv-kept");
        var history = new ChatHistory(chat);
        var model = new CVModel();
        var vm = CVVm(model, history, chat);
        try
        {
            CVAsk(vm, "問題");
            Eq(0, vm.Lines[^1].Versions.Count, "answered once: no versions");
            CVAgain(vm, "1");
            CVAgain(vm, "2");
            var a = vm.Lines[^1];
            Eq((3, 2, "答3"), (a.Versions.Count, a.Shown, a.Text), "answered again twice: three versions, the newest shown");
            Eq("答1|答2|答3", string.Join('|', a.Versions.Select(v => v.Text)), "oldest first");
            Pump(() => vm.Saving.IsCompleted);
            var t = CVTurn(chat, vm.Id, 1);
            Pump(() => (t = CVTurn(chat, vm.Id, 1))["versions"] is JsonArray { Count: 3 });
            Eq((3, 2, "答3"), (((JsonArray)t["versions"]!).Count, (int)t["shown"]!, (string?)t["text"]), "in the file: the versions, the one shown, its text the turn's");
            string label = vm.ModelLabel(vm.Prefs.Model);
            True(label.Length > 0 && (string?)t["versions"]![0]!["model"] == label && t["versions"]![0]!["at"] is not null, "with the model and the time: " + t["versions"]![0]!.ToJsonString());
            for (int k = 0; k < 9; k++) CVAgain(vm, "more " + k);
            a = vm.Lines[^1];
            Eq((ChatVersion.Max, ChatVersion.Max - 1, "答12"), (a.Versions.Count, a.Shown, a.Text), "at most 10, the newest shown");
            Eq("答3", a.Versions[0].Text, "the oldest went first");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T992 (V6 A): ‹ shows another version; it is saved so, opened again so, and asked on (the one not shown is not sent); none past
    /// the ends, none while an answer comes.</summary>
    private static void T992VersionsShown()
    {
        string chat = NewDir("cv-shown");
        var history = new ChatHistory(chat);
        var model = new CVModel();
        var vm = CVVm(model, history, chat);
        try
        {
            CVAsk(vm, "問題");
            CVAgain(vm, "1");
            var a = vm.Lines[^1];
            True(!vm.ShowVersion(a, +1), "none after the newest");
            True(vm.ShowVersion(a, -1), "‹");
            Eq(("答1", 0), (a.Text, a.Shown), "the first one shown");
            True(!vm.ShowVersion(a, -1), "none before the first");
            Pump(() => vm.Saving.IsCompleted);
            Pump(() => history.Load(vm.Id) is { } c && c.Turns[1].Shown == 0);
            var saved = history.Load(vm.Id)!;
            Eq(("答1", 0, 2), (saved.Turns[1].Text, saved.Turns[1].Shown, saved.Turns[1].Versions!.Count), "saved as shown");
            vm.Dispose();

            vm = CVVm(model, history, chat);
            True(vm.Open(saved), "opened again");
            var b = vm.Lines[^1];
            Eq(("答1", 0, 2, "答2"), (b.Text, b.Shown, b.Versions.Count, b.Versions[1].Text), "as it was shown");
            CVAsk(vm, "下一題");
            var asked = model.Asks[^1].Turns;
            True(asked.Any(x => x.Text == "答1") && !asked.Any(x => x.Text == "答2"), "asked on with the one shown: " + string.Join('|', asked.Select(x => x.Text)));

            model.Wait = 200;
            model.Part = (_, i) => i < 20 ? new ChatPart("慢" + i, false) : null;
            True(vm.Send("第三題"), "asked");
            Pump(() => vm.Answering);
            True(!vm.ShowVersion(b, +1), "not while an answer comes");
            vm.Stop();
            Pump(() => !vm.Answering);
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T993 (V4 A): a new answer stopped with words is a version too (marked stopped, shown; nothing put back); one with nothing gives
    /// the old one back (the note says so) and the versions stay as they were.</summary>
    private static void T993VersionsStopped()
    {
        string chat = NewDir("cv-stopped");
        var history = new ChatHistory(chat);
        var model = new CVModel { Part = (n, i) => n == 1 ? i == 0 ? new ChatPart("舊答", false) : null : i < 40 ? new ChatPart("新" + i, false) : null };
        var vm = CVVm(model, history, chat);
        try
        {
            CVAsk(vm, "問題");
            model.Wait = 60;
            True(vm.Regenerate(), "重新回答");
            Pump(() => vm.Lines[^1].Text.Contains("新1", StringComparison.Ordinal));
            vm.Stop();
            Pump(() => !vm.Answering);
            Pump(() => true);
            var a = vm.Lines[^1];
            Eq((2, 1, true, false), (a.Versions.Count, a.Shown, a.Stopped, vm.OldBack), "stopped with words: kept as a version, marked stopped");
            Eq(("舊答", false, true), (a.Versions[0].Text, a.Versions[0].Stopped, a.Versions[1].Stopped), "the old one is the first version");
            Pump(() => CVTurn(chat, vm.Id, 1)["versions"] is JsonArray { Count: 2 });
            Eq(true, (bool?)CVTurn(chat, vm.Id, 1)["versions"]![1]!["stopped"], "marked stopped in the file");

            model.Wait = 1;
            model.Part = (_, _) => null;
            string shown = a.Text;
            CVAgain(vm, "nothing comes");
            Pump(() => true);
            var b = vm.Lines[^1];
            Eq((true, shown, 2, 1), (vm.OldBack, b.Text, b.Versions.Count, b.Shown), "nothing came: the old one back, its versions as they were");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T994 (V5 A): the new answer's tool did something, then the answer broke off: it stays as a version marked so, the old one is
    /// the other version, nothing is kept aside.</summary>
    private static void T994VersionsBroke()
    {
        string chat = NewDir("cv-broke");
        var history = new ChatHistory(chat);
        const string call = "{\"sourceId\":\"0193a1b2-0000-7000-8000-0000000000bb\",\"projectId\":\"0193a1b2-0000-7000-8000-000000000002\"}";
        var model = new CVModel
        {
            Part = (n, i) => n == 1 ? i == 0 ? new ChatPart("舊答", false) : null
                : n == 2 ? i == 0 ? S645Call(("image_remove_background", call)) : null
                : i < 3 ? new ChatPart("新" + i, false) : null,
            BreakAt = 3,
        };
        var tools = new S645Tools();
        var vm = CVVm(model, history, chat, tools);
        try
        {
            CVAsk(vm, "把貓的圖片去背");
            True(vm.Regenerate(), "重新回答");
            Pump(() => vm.Lines.Any(l => l.Role == "tool" && l.ToolState == "asking"));
            True(vm.Decide(vm.Lines.Last(l => l.Role == "tool"), true), "同意");
            Pump(() => !vm.Answering);
            Pump(() => vm.Saving.IsCompleted);
            Pump(() => true);
            var a = vm.Lines[^1];
            Eq(1, tools.Calls.Count, "the tool was done");
            True(a.Broke && a.Text.StartsWith("新0", StringComparison.Ordinal), "the new answer stays, broken off: " + a.Text);
            Eq((2, 1, false, true), (a.Versions.Count, a.Shown, a.Versions[0].Broke, a.Versions[1].Broke), "the old one the first version, the new one marked");
            Eq(("", false), (vm.Aside, vm.OldBack), "nothing kept aside, nothing put back");
            Eq(true, (bool?)CVTurn(chat, vm.Id, 1)["versions"]![1]!["broke"], "marked in the file");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T995 (V7, V8 A): a branch takes only the version shown; 匯出 has only the one shown.</summary>
    private static void T995VersionsBranchExport()
    {
        string chat = NewDir("cv-branch");
        var history = new ChatHistory(chat);
        var vm = CVVm(new CVModel(), history, chat);
        try
        {
            CVAsk(vm, "問題");
            CVAgain(vm, "1");
            True(vm.ShowVersion(vm.Lines[^1], -1), "‹");
            Guid parent = vm.Id;
            var branched = vm.Branch(vm.Lines[^1]);
            Pump(() => branched.IsCompleted);
            Guid child = branched.Result ?? Guid.Empty;
            True(child != Guid.Empty && child != parent, "branched");
            var c = history.Load(child)!;
            Eq(("答1", null as IReadOnlyList<ChatVersion>), (c.Turns[^1].Text, c.Turns[^1].Versions), "the branch has the one shown only");
            True(CVTurn(chat, child, 1)["versions"] is null, "no versions in its file");
            Pump(() => history.Load(parent) is { } p && p.Turns[1].Shown == 0);
            string md = HomeChatViewModel.ConversationMarkdown("t", history.Load(parent)!.Turns, k => k);
            True(md.Contains("答1", StringComparison.Ordinal) && !md.Contains("答2", StringComparison.Ordinal), "匯出: the one shown: " + md);
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T996 (V9 A): a file of before (no versions) reads and is written as it was; versions read: the last 10, the one shown kept in
    /// range, none for a question or for one alone; the turn's own text is the one shown.</summary>
    private static void T996VersionsFiles()
    {
        string chat = NewDir("cv-files");
        var history = new ChatHistory(chat);
        var id = Guid.NewGuid();
        var before = new ChatConversation(id, "t", DateTimeOffset.Now, [new ChatTurn("user", "q"), new ChatTurn("assistant", "a")]);
        True(history.Save(before), "saved");
        True(CVTurn(chat, id, 1)["versions"] is null && CVTurn(chat, id, 1)["shown"] is null, "a file of before: nothing new in it");
        Eq((null as IReadOnlyList<ChatVersion>, 0), (history.Load(id)!.Turns[1].Versions, history.Load(id)!.Turns[1].Shown), "read: no versions");

        var twelve = Enumerable.Range(0, 12).Select(k => new ChatVersion("版" + k, Model: "m")).ToList();
        var odd = before with
        {
            Turns = [new ChatTurn("user", "q", Versions: [new ChatVersion("x"), new ChatVersion("y")], Shown: 1), new ChatTurn("assistant", "版11", Versions: twelve, Shown: 11),
                new ChatTurn("user", "q2"), new ChatTurn("assistant", "alone", Versions: [new ChatVersion("alone")])],
        };
        True(history.Save(odd), "saved");
        var back = history.Load(id)!;
        Eq((null as IReadOnlyList<ChatVersion>, 0), (back.Turns[0].Versions, back.Turns[0].Shown), "a question has none");
        Eq((10, 9, "版2", "版11"), (back.Turns[1].Versions!.Count, back.Turns[1].Shown, back.Turns[1].Versions![0].Text, back.Turns[1].Versions![9].Text), "the last 10, the one shown in range");
        Eq(null as IReadOnlyList<ChatVersion>, back.Turns[3].Versions, "one alone is no versions");

        var differs = before with { Turns = [new ChatTurn("user", "q"), new ChatTurn("assistant", "外面", Versions: [new ChatVersion("甲"), new ChatVersion("乙")], Shown: 1)] };
        var vm = new HomeChatViewModel(() => null, history, chat);
        try
        {
            True(vm.Open(differs), "opened");
            Eq(("外面", "外面", "甲"), (vm.Lines[^1].Text, vm.Lines[^1].Versions[1].Text, vm.Lines[^1].Versions[0].Text), "the turn's own text is the one shown");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T997 (V14 A): each version keeps its own to-do list; the card above the answer changes with it (and goes for one without).</summary>
    private static void T997VersionsTodos()
    {
        string chat = NewDir("cv-todos");
        var history = new ChatHistory(chat);
        // each answer writes its list once (S6.LH3 may ask again to remind: then words)
        string? list = SLH3Todos(("1", "讀", "pending"));
        var model = new CVModel();
        model.Part = (n, i) =>
        {
            if (i != 0) return null;
            if (list is { } l) { list = null; return S645Call(("todo_write", l)); }
            return new ChatPart("好" + n, false);
        };
        var vm = CVVm(model, history, chat, new S645Tools());
        try
        {
            int Cards() => vm.Lines.Count(l => l.Role == ChatTodos.Role);
            ChatLine Card() => vm.Lines.Single(l => l.Role == ChatTodos.Role);
            CVAsk(vm, "做事");
            Eq((1, 1), (Cards(), vm.Lines[^1].Todos?.Count ?? 0), "the first answer's list");
            list = SLH3Todos(("1", "讀", "completed"), ("2", "寫", "pending"));
            CVAgain(vm, "with a longer list");
            var a = vm.Lines[^1];
            Eq((2, 1, 2), (a.Versions.Count, Cards(), Card().Todos?.Count ?? 0), "the new list shown");
            CVAgain(vm, "without a list");
            a = vm.Lines[^1];
            Eq((3, 0), (a.Versions.Count, Cards()), "no list: no card");
            Eq((1, 2), (a.Versions[0].Todos?.Count ?? 0, a.Versions[1].Todos?.Count ?? 0), "each version its own list");
            True(vm.ShowVersion(a, -1), "‹");
            Eq((1, 2, 2), (Cards(), Card().Todos?.Count ?? 0, a.Todos?.Count ?? 0), "its list comes with it");
            True(vm.ShowVersion(a, -1), "‹ again");
            Eq((1, 1), (Cards(), Card().Todos?.Count ?? 0), "the first list");
            True(vm.ShowVersion(a, +1) && vm.ShowVersion(a, +1), "› ›");
            Eq(0, Cards(), "the one without a list: the card goes");
            Pump(() => vm.Saving.IsCompleted);
            Pump(() => CVTurn(chat, vm.Id, 1)["shown"] is JsonValue s && (int)s == 2);
            True(CVTurn(chat, vm.Id, 1)["versions"]![1]!["todos"] is JsonArray { Count: 2 } && CVTurn(chat, vm.Id, 1)["todos"] is null, "in the file: with its version");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T998 (V11 A): under an answer answered again: ‹ 2 / 2 › with the model and the time; ‹ shows the first; the ends cannot be
    /// pressed; none under an answer answered once.</summary>
    private static void T998VersionsShownInWindow()
    {
        string chat = NewDir("cv-window");
        var model = new CVModel();
        var (window, vm, view) = S642Open(chat, () => new S642Runtime(() => new ChatStart(model, null)));
        try
        {
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar));
            var home = vm.HomeChat;
            S642Say(view, "問題");
            Pump(() => !home.Answering && S621Has(view, HN.Regenerate));
            True(!S621Has(view, HN.VersionLabel(1)), "answered once: no ‹ ›");
            S621Click(view, HN.Regenerate);
            Pump(() => !home.Answering && home.Lines[^1].Versions.Count == 2);
            Pump(() => S621Has(view, HN.VersionLabel(1)));
            TextBlock Label() => Named<TextBlock>(view, HN.VersionLabel(1));
            Eq("2 / 2", Label().Text, "‹ 2 / 2 ›");
            Eq(string.Format(CultureInfo.CurrentCulture, vm.T("chat.version.of"), 2, 2), AutomationProperties.GetName(Label()), "its name for a screen reader");
            True(Named<Button>(view, HN.VersionPrev(1)).IsEnabled && !Named<Button>(view, HN.VersionNext(1)).IsEnabled, "only ‹ can be pressed");
            string info = Named<TextBlock>(view, HN.VersionInfo(1)).Text ?? "";
            True(info.StartsWith(home.ModelLabel(home.Prefs.Model) + " · ", StringComparison.Ordinal) && info.Length > 12, "the model and the time: " + info);
            S621Click(view, HN.VersionPrev(1));
            Pump(() => S621Has(view, HN.VersionLabel(1)) && Label().Text == "1 / 2");
            Eq("答1", AutomationProperties.GetName(Named<Border>(view, HN.Line(1))), "the first one shown");
            True(!Named<Button>(view, HN.VersionPrev(1)).IsEnabled && Named<Button>(view, HN.VersionNext(1)).IsEnabled, "now only ›");
        }
        finally { Close(window, vm); }
    }
}
