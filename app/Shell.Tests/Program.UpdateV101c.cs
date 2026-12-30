using System.Runtime.InteropServices;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Update;
using DuplexScanPDF.Update;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>V1.0.1 update screens, part 3 (spec _handoff/UPDATE_V101_SPEC_zh_TW.md, U7 A, the user 2026-12-28): LeafUpdate's window in
/// Leaf Studio's look, drawn with Windows' own GDI. Nothing goes out; every folder is the test's own; the fake host records what the
/// window would show; T1180 opens the real window for a moment.</summary>
internal static partial class Program
{
    /// <summary>LeafUpdate's texts as Leaf gives them, in its language.</summary>
    private static Dictionary<string, string> V101Texts(string language = ShellText.Zh)
    {
        var w = S683qOpen();
        try
        {
            w.Vm.SetLanguage(language);
            return w.Vm.Installer!.Texts();
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T1178 (U7 A): what the window shows while installing: the title, 「V1.0.0 → V1.0.1」, the five steps one after the other
    /// (確認更新包 → 等 Leaf 關閉 → 備份上一版 → 換檔案 → 重新開啟), the percent going up to 100, the last line; a failure says, at the step that failed,
    /// 「更新沒有完成，還是原本的版本 V1.0.0。」 and then why (each once); going back has its own three steps; 取消 says only that nothing changed.</summary>
    private static void T1178UpdateWindowSteps()
    {
        var texts = V101Texts();
        string[] install = ["確認更新包", "等 Leaf 關閉", "備份上一版", "換檔案", "重新開啟"];
        var w = S683qNew();
        var r = Installer.Run(S683qInstall(w.App, w.State, S683qZip(w.Root, "V1.0.1"), "V1.0.1", w.Key, restart: true) with { Texts = texts }, w.Host);
        Eq(UpdateResult.Installed, r.Kind, "installed: " + r.Reason);
        var s = w.Host.Screens;
        True(s.Count >= 5, "a screen for each step: " + s.Count);
        True(s.All(x => x.Title == "Leaf Studio 更新" && x.Versions == "V1.0.0 \u2192 V1.0.1" && !x.Rtl), "title and versions");
        Eq(string.Join("|", install), string.Join("|", s[0].Steps), "the steps");
        Eq("0 1 2 3 4", string.Join(" ", s.Where(x => !x.Ended).Select(x => x.At).Distinct()), "one after the other");
        True(s.Zip(s.Skip(1)).All(p => p.First.Percent <= p.Second.Percent), "the percent only goes up");
        Eq("0 20 40 60 80 100", string.Join(" ", s.Select(x => x.Percent).Distinct()), "by step");
        Eq(texts["working"], s[0].Line, "what it does first");
        var last = s[^1];
        True(last.Ended && !last.Failed && Enumerable.Range(0, 5).All(i => last.StateOf(i) < 0), "every step done");
        Eq(string.Format(texts["done"], "V1.0.1"), last.Line, "the last line");
        Eq("V1.0.1 \u2192 V1.0.0", Installer.Run(new UpdateRequest { Mode = UpdateRequest.RollbackMode, App = w.App, State = w.State, Restart = true, Texts = texts }, w.Host) is { Kind: UpdateResult.RolledBack }
            ? w.Host.Screens[^1].Versions : "", "going back: from the new to the previous");
        Eq("等 Leaf 關閉|換回上一版|重新開啟", string.Join("|", w.Host.Screens[^1].Steps), "its three steps");

        var f = S683qNew();
        f.Host.Check = _ => false;
        Eq(UpdateResult.Failed, Installer.Run(S683qInstall(f.App, f.State, S683qZip(f.Root, "V1.0.1"), "V1.0.1", f.Key) with { Texts = texts }, f.Host).Kind, "the check fails");
        var bad = f.Host.Screens[^1];
        True(bad.Ended && bad.Failed, "a failure");
        Eq(3, bad.At, "at 換檔案");
        Eq(60, bad.Percent, "where it stopped");
        Eq("完成", bad.Steps[^1], "not started again: 完成");
        Eq("更新沒有完成，還是原本的版本 V1.0.0。\n新版本開不起來。", bad.Line, "that it did not finish and the version you still have, then why");

        var c = S683qNew();
        c.Host.LeafEnds = false;
        Eq(UpdateResult.Cancelled, Installer.Run(S683qInstall(c.App, c.State, S683qZip(c.Root, "V1.0.1"), "V1.0.1", c.Key) with { WaitPid = 1, Texts = texts }, c.Host).Kind, "取消");
        var cancelled = c.Host.Screens[^1];
        Eq((1, texts["cancelled"]), (cancelled.At, cancelled.Line), "at 等 Leaf 關閉: nothing changed, said once");
    }

    /// <summary>T1179 (U7 A): Leaf gives LeafUpdate the window's texts in its language (and says when it is right to left); without them
    /// (the automatic going back before the settings are read) LeafUpdate has its own two-language ones.</summary>
    private static void T1179UpdateWindowTexts()
    {
        var zh = V101Texts();
        Eq("Leaf Studio 更新|確認更新包|等 Leaf 關閉|備份上一版|換檔案|重新開啟|完成|換回上一版|更新沒有完成，還是原本的版本 {0}。",
            string.Join("|", UpdateInstaller.WindowTexts.Select(k => zh[k])), "繁體中文");
        False(zh.ContainsKey("dir"), "left to right");
        var en = V101Texts(ShellText.En);
        Eq("Leaf Studio update", en["title"], "English");
        var ar = V101Texts("ar");
        Eq("rtl", ar["dir"], "Arabic: right to left");
        Eq("تحديث Leaf Studio", ar["title"], "in Arabic");
        True(new UpdateRequest { Mode = UpdateRequest.InstallMode, App = "a", State = "s", Texts = ar }.Rtl, "the request says so");
        var none = new UpdateRequest { Mode = UpdateRequest.RollbackMode, App = "a", State = "s" };
        False(none.Rtl, "no texts: left to right");
        Eq("Leaf Studio 更新 / Update", none.Text("title"), "its own title");
        True(UpdateInstaller.WindowTexts.All(k => !none.Text(k).StartsWith("step.", StringComparison.Ordinal) && none.Text(k) != k), "its own texts for each");
    }

    /// <summary>T1180 (U7 A): the real window opens (Windows' own, no Avalonia) with the title in its title bar, has no close button,
    /// stays when Alt+F4 would close it, and closes when LeafUpdate closes it.</summary>
    private static void T1180UpdateWindowReal()
    {
        if (!OperatingSystem.IsWindows()) return;
        var window = new UpdateWindow();
        try
        {
            window.Show(new UpdateScreen("Leaf Studio 更新", "1.0.0", "1.0.1", ["確認更新包", "等 Leaf 關閉"], 1, 50, "正在更新 Leaf Studio…", false, false, false));
            var until = DateTime.UtcNow.AddSeconds(5);
            while (window.Handle == IntPtr.Zero && DateTime.UtcNow < until) Thread.Sleep(20);
            IntPtr h = window.Handle;
            True(h != IntPtr.Zero && V101IsWindow(h), "it opened");
            Thread.Sleep(200);
            var title = new char[64];
            Eq("Leaf Studio 更新", new string(title, 0, V101GetWindowText(h, title, title.Length)), "its title bar");
            long style = V101GetWindowLong(h, -16);
            True((style & 0x00C00000) == 0x00C00000 && (style & 0x00080000) == 0, "a title bar, no close button");
            V101SendMessage(h, 0x0010, IntPtr.Zero, IntPtr.Zero);          // WM_CLOSE, as Alt+F4
            True(V101IsWindow(h), "Alt+F4 does not close it");
            window.Close();
            until = DateTime.UtcNow.AddSeconds(5);
            while (V101IsWindow(h) && DateTime.UtcNow < until) Thread.Sleep(20);
            False(V101IsWindow(h), "LeafUpdate closes it");
        }
        finally { window.Close(); }
    }

    [DllImport("user32.dll", EntryPoint = "IsWindow")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool V101IsWindow(IntPtr h);
    [DllImport("user32.dll", EntryPoint = "GetWindowTextW", CharSet = CharSet.Unicode)] private static extern int V101GetWindowText(IntPtr h, char[] text, int max);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern long V101GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr V101SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
}
