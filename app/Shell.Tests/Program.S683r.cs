using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Components;
using DuplexScanPDF.Shell.UI.Sync;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83r (spec _handoff/S6_83r_SYNC_SPEC_zh_TW.md, S2, S4, S6, S7 all A, the user 2026-12-26): 訪客模式 named; the first sync
/// asks 合併 / 只用另一邊的 / 只用這台的 when the other side holds data (what is replaced copied to _to_delete first); 刪除雲端上的 Leaf
/// 資料 asks first. A sync folder only (no network); every folder is the test's own; Google's answers would be fake (none are asked).</summary>
internal static partial class Program
{
    private sealed record S683rWorld(Window Window, ShellViewModel Vm, ShellView View, Window Panel, string Tk, string Remote, Shell.UI.Records.AppRecords Records, SyncHooks415 Hooks);

    /// <summary>This computer with one history item; the sync folder holding another computer's two (when <paramref name="otherSide"/>).</summary>
    private static S683rWorld S683rOpen(string tag, bool otherSide)
    {
        string tk = NewDir(tag + "-tk"), remote = NewDir(tag + "-remote");
        if (otherSide)
        {
            string other = NewDir(tag + "-other");
            var theirs = new Shell.UI.Records.AppRecords(other);
            theirs.History.Add("export", Path.Combine(remote, "..", "x.pdf"), 1, 1, "edit", "0.10.0");
            theirs.History.Add("export", Path.Combine(remote, "..", "y.pdf"), 1, 1, "edit", "0.10.0");
            var s = new SyncSettings(Path.Combine(other, "sync_settings.json")) { Provider = "folder", Folder = remote };
            s.Categories["history"] = true;
            s.Save();
            new SyncCore(other).SyncOnce(new FolderProvider(remote), s, theirs.History, theirs.Stats);
        }
        var records = new Shell.UI.Records.AppRecords(tk);
        records.History.Add("export", Path.Combine(remote, "..", "mine.pdf"), 2, 1, "edit", "0.10.0");
        var hooks = new SyncHooks415 { Folder = remote, LeafBase = NewDir(tag + "-leaf"), LeafTemp = NewDir(tag + "-leaftemp") };          // S6.83w
        var (window, vm, view) = Open415(RealEngine(), tk, records, hooks);
        vm.Navigate(ShellViewModel.SettingsKey);
        Pump(() => Find413b<Control>(view.CurrentPage!, ComponentNames.Card) is not null, 10);
        var card = Find413b<Control>(view.CurrentPage!, ComponentNames.Card)!;
        var set = card.GetVisualDescendants().OfType<Control>().First(x => x.Name == ComponentNames.RowPrefix + "sync").GetVisualDescendants().OfType<Button>().First(b => b.Name == ComponentNames.Set);
        set.BringIntoView();
        Pump(() => true);
        MouseClick(window, set);
        return new(window, vm, view, Wait415(window, SyncNames.Window), tk, remote, records, hooks);
    }

    /// <summary>使用同步資料夾… with history ticked, 同意.</summary>
    private static void S683rStart(S683rWorld w)
    {
        Click415(w.Panel, SyncNames.Folder);
        var consent = Wait415(w.Panel, SyncNames.ContentsWindow);
        Need415<CheckBox>(consent, SyncNames.CategoryPrefix + "history").IsChecked = true;
        Click415(consent, SyncNames.Agree);
    }

    private static string S683rFile(S683rWorld w) => Path.Combine(w.Remote, SyncCore.SyncFile);

    private static int S683rRemoteItems(S683rWorld w) =>
        (System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(S683rFile(w)))?["history"]?["items"] as System.Text.Json.Nodes.JsonArray)?.Count ?? -1;

    private static string S683rProvider(S683rWorld w) => new SyncSettings(Path.Combine(w.Tk, "sync_settings.json")).Provider;

    /// <summary>T837 (S2 A): the panel names 訪客模式 at the top with how to sync, 刪除雲端上的 Leaf 資料 grey; nothing went out. Once a
    /// sync folder is used (nothing on the other side: the first sync just runs) it names that, the hint gone.</summary>
    private static void T837SyncGuest()
    {
        var w = S683rOpen("t837", otherSide: false);
        try
        {
            Eq("目前：訪客模式，資料只在這台電腦。", Need415<TextBlock>(w.Panel, SyncNames.Mode).Text, "訪客模式");
            True(Need415<TextBlock>(w.Panel, SyncNames.ModeHint).IsVisible, "how to sync");
            False(Need415<Button>(w.Panel, SyncNames.Delete).IsEnabled, "nothing to delete");
            S683rStart(w);
            Eq("同步完成：1 台電腦，1 筆歷史紀錄。", Message415(w.Panel), "nothing on the other side: no question");
            Pump(() => Need415<TextBlock>(w.Panel, SyncNames.Mode).Text == "目前：用同步資料夾同步（" + w.Remote + "）", 5);
            False(Need415<TextBlock>(w.Panel, SyncNames.ModeHint).IsVisible, "no hint once on");
            True(Need415<Button>(w.Panel, SyncNames.Delete).IsEnabled, "刪除 can be pressed");
            Eq(0, w.Hooks.Http.Calls.Count, "nothing went to the network");
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T838 (S4 A): the other side holds data: asked with how much each side has; 取消 goes back to 訪客模式 with both sides as
    /// they were; 合併 keeps both.</summary>
    private static void T838SyncFirstMerge()
    {
        var w = S683rOpen("t838", otherSide: true);
        try
        {
            string before = File.ReadAllText(S683rFile(w));
            S683rStart(w);
            var ask = Wait415(w.Panel, SyncNames.StartWindow);
            string text = Need415<TextBlock>(ask, SyncNames.StartText).Text ?? "";
            True(text.StartsWith("另一邊：2 筆歷史紀錄", StringComparison.Ordinal) && text.EndsWith("這台電腦：1 筆歷史紀錄。", StringComparison.Ordinal), "how much each side has: " + text);
            Click415(ask, SyncNames.StartCancel);
            Pump(() => S683rProvider(w) == "none", 10);
            Pump(() => Need415<TextBlock>(w.Panel, SyncNames.Mode).Text == "目前：訪客模式，資料只在這台電腦。", 5);
            Eq(before, File.ReadAllText(S683rFile(w)), "取消: the other side untouched");
            Eq(1, w.Records.History.Items.Count, "and this computer's too");

            S683rStart(w);
            ask = Wait415(w.Panel, SyncNames.StartWindow);
            Click415(ask, SyncNames.StartMerge);
            True(Message415(w.Panel).EndsWith("3 筆歷史紀錄。", StringComparison.Ordinal), "both kept");
            w.Records.History.Reload();
            Eq(3, w.Records.History.Items.Count, "this computer has all three");
            Eq(3, S683rRemoteItems(w), "and so has the other side");
            False(Directory.Exists(Path.Combine(w.Tk, "_to_delete")), "合併 replaces nothing");
            Eq(0, w.Hooks.Http.Calls.Count, "no network");
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T839 (S4 A): 只用另一邊的: this computer's history is copied to _to_delete first, then it has only the other side's.</summary>
    private static void T839SyncFirstCloud()
    {
        var w = S683rOpen("t839", otherSide: true);
        try
        {
            S683rStart(w);
            Click415(Wait415(w.Panel, SyncNames.StartWindow), SyncNames.StartCloud);
            string said = Message415(w.Panel);
            True(said.Contains("換掉的資料已經先存到：" + Path.Combine(w.Tk, "_to_delete", "sync-"), StringComparison.Ordinal), "where the old data went: " + said);
            w.Records.History.Reload();
            Eq("x.pdf|y.pdf", string.Join("|", w.Records.History.Items.Select(i => Path.GetFileName(i.Path)).Order(StringComparer.Ordinal)), "only the other side's");
            Eq(2, S683rRemoteItems(w), "the other side as it was");
            string backup = Directory.GetDirectories(Path.Combine(w.Tk, "_to_delete")).Single();
            True(File.ReadAllText(Path.Combine(backup, "history.json")).Contains("mine.pdf", StringComparison.Ordinal), "this computer's history kept in _to_delete");
            Eq("folder", S683rProvider(w), "syncing from now on");
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T840 (S4 A): 只用這台的: the other side's data is saved to _to_delete first, then it has only this computer's.</summary>
    private static void T840SyncFirstThis()
    {
        var w = S683rOpen("t840", otherSide: true);
        try
        {
            S683rStart(w);
            Click415(Wait415(w.Panel, SyncNames.StartWindow), SyncNames.StartThis);
            True(Message415(w.Panel).Contains("換掉的資料已經先存到：", StringComparison.Ordinal), "where the other side's went");
            Eq(1, S683rRemoteItems(w), "the other side has only this computer's");
            w.Records.History.Reload();
            Eq(1, w.Records.History.Items.Count, "this computer as it was");
            string backup = Directory.GetDirectories(Path.Combine(w.Tk, "_to_delete")).Single();
            True(File.ReadAllText(Path.Combine(backup, "cloud-before.json")).Contains("y.pdf", StringComparison.Ordinal), "the other side's data kept in _to_delete");
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T841 (S7 A): 刪除雲端上的 Leaf 資料 asks first (取消 the default: nothing deleted); 刪除 deletes the other side's sync file,
    /// back to 訪客模式, this computer's data kept.</summary>
    private static void T841SyncDeleteRemote()
    {
        var w = S683rOpen("t841", otherSide: false);
        try
        {
            S683rStart(w);
            Message415(w.Panel);
            True(File.Exists(S683rFile(w)), "synced");
            Click415(w.Panel, SyncNames.Delete);
            var ask = Wait415(w.Panel, SyncNames.DeleteWindow);
            True(ask.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("不能復原", StringComparison.Ordinal) == true && t.Text.Contains(w.Remote, StringComparison.Ordinal)), "says where and that it cannot be undone");
            True(Need415<Button>(ask, SyncNames.DeleteCancel).IsDefault, "取消 is the default");
            Click415(ask, SyncNames.DeleteCancel);
            Pump(() => true);
            True(File.Exists(S683rFile(w)) && S683rProvider(w) == "folder", "取消: nothing deleted, still syncing");
            Click415(w.Panel, SyncNames.Delete);
            var sure = Wait415(w.Panel, SyncNames.DeleteWindow);
            Pump(() => Need415<Button>(sure, SyncNames.DeleteYes).IsEnabled, 10); // S6.83u: 刪除 waits for the count
            Click415(sure, SyncNames.DeleteYes);
            try { Pump(() => !File.Exists(S683rFile(w)) && S683rProvider(w) == "none", 10); }
            catch (TimeoutException) { throw new InvalidOperationException($"delete yes: file {File.Exists(S683rFile(w))}, provider {S683rProvider(w)}, messages [{Texts415(w.Panel)}]"); }
            Pump(() => Need415<TextBlock>(w.Panel, SyncNames.Mode).Text == "目前：訪客模式，資料只在這台電腦。", 5);
            w.Records.History.Reload();
            Eq(1, w.Records.History.Items.Count, "this computer's data kept");
        }
        finally { Close(w.Window, w.Vm); }
    }
}
