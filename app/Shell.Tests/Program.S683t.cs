using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;
using DuplexScanPDF.Shell.UI.Sync;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83t (spec _handoff/S6_83t_CHAT_SYNC_SPEC_zh_TW.md, C1–C7 all A, the user 2026-12-26): Leaf Chat's conversations travel. Two fake
/// computers (their own chat folders) share one throw-away sync folder; nothing reaches the network or a real folder.</summary>
internal static partial class Program
{
    private sealed class S683tPc
    {
        public required NotesSync Sync;
        public required string Chat, Data;
        public Dictionary<string, NoteOpen> Open = new(StringComparer.OrdinalIgnoreCase);
        public ChatHistory History => new(Chat);
        public NotesReport Run(ISyncFiles files, SyncStart how = SyncStart.Merge) => Sync.Sync(files, Path.Combine(Data, "_to_delete", "sync-" + Guid.NewGuid().ToString("N")[..6]), how);
        public string File(Guid id) => Path.Combine(Chat, id.ToString("D") + ".json");
    }

    private static S683tPc S683tComputer(string tag)
    {
        string top = NewDir(tag);
        var pc = new S683tPc { Chat = Path.Combine(top, "chat"), Data = Path.Combine(top, "data"), Sync = null! };
        Directory.CreateDirectory(pc.Chat);
        pc.Sync = ChatSync.Create(pc.Data, pc.Chat, date => "（另一台電腦的版本 " + date + "）");
        pc.Sync.Open = p => pc.Open.TryGetValue(p, out var o) ? o : NoteOpen.Closed;
        var st = pc.Sync.Load();
        st.On = true;
        pc.Sync.Save(st);
        return pc;
    }

    private static ChatConversation S683tSay(S683tPc pc, ChatConversation c, int minutesAgo)
    {
        True(pc.History.Save(c), "saved");
        System.IO.File.SetLastWriteTimeUtc(pc.File(c.Id), DateTime.UtcNow.AddMinutes(-minutesAgo));
        return c;
    }

    private static ChatConversation S683tNew(string title, params string[] said) =>
        new(Guid.NewGuid(), title, DateTimeOffset.Now, [.. said.Select((t, i) => new ChatTurn(i % 2 == 0 ? "user" : "assistant", t))]);

    private static ChatConversation S683tMore(ChatConversation c, params string[] said) =>
        c with { Turns = [.. c.Turns, .. said.Select((t, i) => new ChatTurn((c.Turns.Count + i) % 2 == 0 ? "user" : "assistant", t))], Updated = DateTimeOffset.Now };

    /// <summary>T850 (C1, C6 A): a conversation goes to the other computer as it was (turns, folder, the 送到外部服務 mark); other files of the
    /// chat folder (a stand-in keys file) never go; only what changed is sent again.</summary>
    private static void T850ChatsTravel()
    {
        var files = new S683sFiles(new FolderProvider(NewDir("t850-remote")));
        var a = S683tComputer("t850a");
        var b = S683tComputer("t850b");
        var c = S683tSay(a, S683tNew("旅行計畫", "去哪裡好？", "去花蓮。") with { Folder = "生活", Cloud = new ChatCloud("Example", "api.example.com") }, 30);
        System.IO.File.WriteAllText(Path.Combine(a.Chat, "keys.json"), "{\"key\": \"sk-not-to-travel\"}");
        Eq(1, a.Run(files).Uploaded, "one conversation");
        Eq(1, b.Run(files).Downloaded, "it arrived");
        var got = b.History.Load(c.Id) ?? throw new InvalidOperationException("not on b");
        Eq("旅行計畫|生活|2|Example|api.example.com", $"{got.Title}|{got.Folder}|{got.Turns.Count}|{got.Cloud?.Name}|{got.Cloud?.Host}", "as it was, the mark too");
        False(System.IO.File.Exists(Path.Combine(b.Chat, "keys.json")), "other files never go");
        files.Puts.Clear();
        Eq(0, a.Run(files).Uploaded + b.Run(files).Uploaded, "nothing changed: nothing sent");
        Eq(0, files.Puts.Count, "nothing written");
    }

    /// <summary>T851 (C2, C3 A): one side went on talking, the other renamed it: the two as one (all turns, the newer title), no copy. Both
    /// went on differently: the newer stays, the other is a new conversation titled 「…（另一台電腦的版本 日期）」, both contents kept.</summary>
    private static void T851ChatsJoin()
    {
        var files = new FolderProvider(NewDir("t851-remote"));
        var a = S683tComputer("t851a");
        var b = S683tComputer("t851b");
        var c = S683tSay(a, S683tNew("問題", "第一句", "第一個回答"), 60);
        a.Run(files);
        b.Run(files);
        S683tSay(a, S683tMore(c, "第二句", "第二個回答"), 30);
        S683tSay(b, c with { Title = "改過的標題", Named = true }, 10);
        a.Run(files);
        var r = b.Run(files);
        Eq(0, r.Conflicts, "one goes on from the other: no conflict");
        var joined = b.History.Load(c.Id)!;
        Eq("改過的標題|4", $"{joined.Title}|{joined.Turns.Count}", "all turns, the newer title");
        a.Run(files);
        Eq("改過的標題|4", $"{a.History.Load(c.Id)!.Title}|{a.History.Load(c.Id)!.Turns.Count}", "on a too");
        Eq(1, Directory.GetFiles(a.Chat, "*.json").Length, "one conversation");

        var now = a.History.Load(c.Id)!;
        S683tSay(a, S683tMore(now, "a 說的", "a 的回答"), 5);
        S683tSay(b, S683tMore(now, "b 說的", "b 的回答"), 20);
        a.Run(files);
        r = b.Run(files);
        Eq(1, r.Conflicts, "different turns: a conflict");
        Eq("a 說的", b.History.Load(c.Id)!.Turns[4].Text, "the newer stays");
        var copy = b.History.All().Single(x => x.Id != c.Id);
        True(copy.Title.StartsWith("改過的標題（另一台電腦的版本 ", StringComparison.Ordinal), "a new conversation, titled: " + copy.Title);
        Eq("b 說的", copy.Turns[4].Text, "the other's turns kept");
        a.Run(files);
        Eq(2, a.History.All().Count, "the copy reached a");
    }

    /// <summary>T852 (C5 A): deleted on one computer, moved to the chat folder's _to_delete on the other.</summary>
    private static void T852ChatsDelete()
    {
        var files = new FolderProvider(NewDir("t852-remote"));
        var a = S683tComputer("t852a");
        var b = S683tComputer("t852b");
        var c = S683tSay(a, S683tNew("要刪的", "嗨"), 30);
        a.Run(files);
        b.Run(files);
        True(a.History.Delete(c.Id), "deleted on a (to a's _to_delete)");
        Eq(1, a.Run(files).Removed, "marked");
        Eq(1, b.Run(files).Removed, "b moves it");
        Eq(null, b.History.Load(c.Id), "gone from b's list");
        True(System.IO.File.Exists(Path.Combine(b.Chat, ChatHistory.ToDelete, c.Id.ToString("D") + ".json")), "in b's chat\\_to_delete");
    }

    /// <summary>T853 (C4 A): a conversation being answered waits; the one shown is never written over (what came is a new conversation);
    /// once not shown it arrives.</summary>
    private static void T853ChatsOpen()
    {
        var files = new FolderProvider(NewDir("t853-remote"));
        var a = S683tComputer("t853a");
        var b = S683tComputer("t853b");
        var c = S683tSay(a, S683tNew("開著的", "一"), 30);
        a.Run(files);
        b.Run(files);
        S683tSay(a, S683tMore(c, "二"), 5);
        a.Open[a.File(c.Id)] = NoteOpen.Unsaved;
        Eq(1, a.Run(files).Skipped, "answering: waits");
        a.Open.Clear();
        Eq(1, a.Run(files).Uploaded, "then sent");
        b.Open[b.File(c.Id)] = NoteOpen.Open;
        Eq(1, b.Run(files).Conflicts, "shown: what came is beside it");
        Eq(1, b.History.Load(c.Id)!.Turns.Count, "the shown one as it was");
        Eq(0, b.Run(files).Conflicts, "not again");
        b.Open.Clear();
        b.Run(files);
        Eq(2, b.History.Load(c.Id)!.Turns.Count, "not shown: it arrives");
    }

    /// <summary>T854 (C7 A): the first chat sync with conversations on both sides is asked; 只用另一邊的 moves this computer's to _to_delete,
    /// 只用這台的 keeps the other side's copy there; only one side has any: not asked.</summary>
    private static void T854ChatsFirst()
    {
        foreach (var how in new[] { SyncStart.Cloud, SyncStart.This })
        {
            var files = new FolderProvider(NewDir("t854-remote"));
            var a = S683tComputer("t854a");
            var b = S683tComputer("t854b");
            var ca = S683tSay(a, S683tNew("a 的", "嗨"), 30);
            a.Run(files);
            var cb = S683tSay(b, S683tNew("b 的", "哈囉"), 20);
            var peek = b.Sync.Peek(files);
            True(NotesSync.NeedsAsk(peek) && peek.Remote == 1 && peek.Local == 1, how + ": asked");
            string backup = Path.Combine(b.Data, "_to_delete", "first");
            b.Sync.Sync(files, backup, how);
            if (how == SyncStart.Cloud)
            {
                Eq(ca.Id.ToString(), string.Join("|", b.History.All().Select(x => x.Id)), "只用另一邊的: only a's");
                True(System.IO.File.Exists(Path.Combine(b.Chat, ChatHistory.ToDelete, cb.Id.ToString("D") + ".json")), "b's own in chat\\_to_delete");
            }
            else
            {
                Eq(cb.Id.ToString(), string.Join("|", b.History.All().Select(x => x.Id)), "只用這台的: b's as it was");
                True(System.IO.File.Exists(Path.Combine(backup, "cloud", ChatSync.Root, ca.Id.ToString("D") + ".json")), "the other side's kept in _to_delete");
            }
        }
        var only = S683tComputer("t854c");
        False(NotesSync.NeedsAsk(only.Sync.Peek(new FolderProvider(NewDir("t854-empty")))), "nothing on the other side: not asked");
    }

    /// <summary>T855 (C1, C7 A, screen): 同步內容 has Leaf Chat 對話, off by default; ticked, a first sync with conversations on both sides says
    /// how many, 合併 keeps both, the message says what the chat sync did; Leaf Chat reads its list again.</summary>
    private static void T855ChatsScreen()
    {
        string remote = NewDir("t855-remote");
        var other = S683tComputer("t855other");
        S683tSay(other, S683tNew("別台的", "嗨"), 30);
        other.Run(new FolderProvider(remote));
        string tk = NewDir("t855-tk");
        string chat = NewDir("t855-chat");
        var hooks = new SyncHooks415 { Folder = remote, Chat = chat };
        var mine = S683tNew("這台的", "哈囉");
        True(new ChatHistory(chat).Save(mine), "this computer has one");
        var (window, vm, view) = Open415(RealEngine(), tk, new Shell.UI.Records.AppRecords(tk), hooks);
        try
        {
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => Find413b<Control>(view.CurrentPage!, UI.Components.ComponentNames.Card) is not null, 10);
            var card = Find413b<Control>(view.CurrentPage!, UI.Components.ComponentNames.Card)!;
            var set = card.GetVisualDescendants().OfType<Control>().First(x => x.Name == UI.Components.ComponentNames.RowPrefix + "sync").GetVisualDescendants().OfType<Button>().First(b => b.Name == UI.Components.ComponentNames.Set);
            set.BringIntoView();
            Pump(() => true);
            MouseClick(window, set);
            var panel = Wait415(window, SyncNames.Window);
            Click415(panel, SyncNames.Folder);
            var consent = Wait415(panel, SyncNames.ContentsWindow);
            var chats = Need415<CheckBox>(consent, SyncNames.Chats);
            Eq(false, chats.IsChecked, "Leaf Chat 對話 off by default");
            chats.IsChecked = true;
            Click415(consent, SyncNames.Agree);
            var ask = Wait415(panel, SyncNames.StartWindow);
            string text = Need415<TextBlock>(ask, SyncNames.StartText).Text ?? "";
            True(text.EndsWith("Leaf Chat 對話：另一邊 1 個，這台電腦 1 個。", StringComparison.Ordinal), "the counts: " + text);
            Click415(ask, SyncNames.StartMerge);
            string said = Message415(panel);
            True(said.Contains("Leaf Chat 對話：上傳 1 個、下載 1 個、衝突副本 0 個、刪除 0 個", StringComparison.Ordinal), "what the chat sync did: " + said);
            Eq(2, new ChatHistory(chat).All().Count, "both conversations here");
            Eq(0, hooks.Http.Calls.Count, "no network");
        }
        finally { Close(window, vm); }
    }
}
