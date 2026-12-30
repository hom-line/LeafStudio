using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI;
using LeafStem.Engine.Processes;
using LeafStem.UI.Workbench;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.72 T674-T678 (spec _handoff/S6_72_PHASE3_DEVTOOLS_SPEC_zh_TW.md, K1-K3, K9 A): the 終端機 of the 工作台, F5 runs the file
/// shown, places in the output open the file at the line, and one switch 允許執行程式 for Leaf Chat and the 工作台.</summary>
internal static partial class Program
{
    /// <summary>The 工作台 on <paramref name="root"/>, with a chat folder of its own (the switch is saved there).</summary>
    private static S662Bench S672Open(string root, bool allowed, string? chat = null)
    {
        string stem = Path.Combine(NewDir("s672-data"), "stem");
        var (window, vm, view) = S661Shell(stem, chat: chat ?? NewDir("s672-chat"));
        var page = S661Page(vm, view);
        var w = vm.Workbench!;
        S661Do(w, w.OpenFolder(root));
        var b = new S662Bench(window, vm, view, page, w, root, stem);
        if (allowed) True(S672Wait(b.Vm.RunSwitch.Set(true)), "the switch was saved");
        Pump(() => StemProcess.Allowed == allowed, 10);
        return b;
    }

    /// <summary>Waits for <paramref name="task"/> while the interface goes on (what it waits for may need the interface).</summary>
    private static T S672Wait<T>(Task<T> task)
    {
        Pump(() => task.IsCompleted, 60);
        return task.GetAwaiter().GetResult();
    }

    /// <summary>Like Pump, but false when the time is up.</summary>
    private static bool S672Until(Func<bool> done, double seconds)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            if (clock.Elapsed.TotalSeconds > seconds) return false;
            Pump(() => true);
            Thread.Sleep(20);
        }
        return true;
    }

    private static void S672Close(S662Bench b)
    {
        try { S662Close(b); }
        finally
        {
            StemProcess.Allowed = false;          // the next test starts as the program does
            Pump(() => StemProcess.Running.Count == 0, 10);
        }
    }

    /// <summary>Runs a command from the panel's box (Enter) and waits until it ended.</summary>
    private static void S672Run(S662Bench b, string command)
    {
        var box = b.Page.TerminalOf.Box;
        box.Text = command;
        S621Key(box, Avalonia.Input.Key.Enter);
        Pump(() => b.W.Running, 15);
        Pump(() => !b.W.Running && b.W.TerminalSettled, 60);          // ended, and all it said is in the list
        Pump(() => true);
    }

    private static string S672Text(WorkbenchViewModel w) => string.Join("\n", w.Terminal.Select(l => (l.IsError ? "! " : "") + l.Text));

    private static List<Button> S672Links(S662Bench b) => b.Page.TerminalOf.GetVisualDescendants().OfType<Button>().Where(x => x.Name == TerminalPanel.LinkName).ToList();

    // ------------------------------------------------------------------ T674 one switch (K2 A)

    /// <summary>T674: off at first: nothing runs and the panel says so; 允許執行程式 asks first and, chosen, turns Leaf Chat's 允許執行命令和 MCP
    /// 伺服器 and LeafStem's programs on and is saved; turned off in Leaf Chat, the 工作台 follows; saved on, StemProcess follows from the
    /// start, before the 工作台 is made. The model has no way to the 終端機.</summary>
    private static void T674Switch()
    {
        string root = NewDir("s672-switch"), chat = NewDir("s672-switch-chat");
        var b = S672Open(root, allowed: false, chat);
        try
        {
            True(!b.W.RunAllowed && !b.Vm.HomeChat.Commands.Allowed && !StemProcess.Allowed, "off at first");
            S621Key(b.Page, Avalonia.Input.Key.J, KeyModifiers.Control);
            Pump(() => b.Page.TerminalOf.IsVisible);
            True(b.W.TerminalOpen && Named<Control>(b.Page, TerminalPanel.OffName).IsVisible, "Ctrl+J opens it; it says that nothing runs");

            // the command asks; 取消: nothing runs, the command stays in the box
            var box = b.Page.TerminalOf.Box;
            box.Text = "Write-Output 'never'";
            S621Key(box, Avalonia.Input.Key.Enter);
            string asked = S662Answer(b, 1);
            True(asked.Contains(b.Vm.T("chat.cmd.allow")) && asked.Contains("AI"), "the question names the shared switch and the AI: " + asked);
            Pump(() => true);
            True(!b.W.RunAllowed && !StemProcess.Allowed && b.W.Terminal.Count == 0 && box.Text == "Write-Output 'never'", "取消: nothing ran");

            // 允許執行程式: both switches are on, and it is saved
            Click(Named<Button>(b.Page, TerminalPanel.AllowName));
            S662Answer(b, 0);
            Pump(() => b.W.RunAllowed && StemProcess.Allowed);
            True(b.Vm.HomeChat.Commands.Allowed, "Leaf Chat's switch is on");
            Pump(() => !Named<Control>(b.Page, TerminalPanel.OffName).IsVisible);
            string file = DuplexScanPDF.Shell.UI.HomeChat.ChatCommands.PathIn(chat);
            bool Saved() => File.Exists(file) && System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(file))?["allowed"]?.GetValue<bool>() == true;
            Pump(Saved, 10);          // it was saved

            // off in Leaf Chat: the 工作台 follows
            S672Wait(b.Vm.HomeChat.AllowCommands(false));
            Pump(() => Named<Control>(b.Page, TerminalPanel.OffName).IsVisible && !StemProcess.Allowed);
            True(!b.W.RunAllowed, "turned off in Leaf Chat: off here too");
            S672Wait(b.Vm.RunSwitch.Set(true));

            // the model: no tool, no word of the 終端機 in what Leaf Chat can call (Leaf Chat's own 命令 run apart, each one approved there)
            string chatCode = string.Join("\n", Directory.EnumerateFiles(Path.Combine(_repo, "app", "Dsp.UI"), "*.cs", SearchOption.AllDirectories)
                .Where(f => f.Contains("\\HomeChat\\") || f.Contains("\\Chat\\")).Select(File.ReadAllText));
            // S6.LH5 (user 2026-12-28:「T622、T674 照建議改」): only a way to the 終端機 is refused; the word Workbench is not (LH5 gives Leaf Chat
            // the 工作台's files, G1-G13 A). Before: no "Workbench" anywhere in Leaf Chat's code.
            True(!chatCode.Contains("TerminalPanel") && !chatCode.Contains("RunSwitch") && !chatCode.Contains("RunActive") && !chatCode.Contains("SendLine(")
                && !chatCode.Contains("StemProcess"), "Leaf Chat cannot reach the 終端機");
        }
        finally { S672Close(b); }

        // saved on, a new start: StemProcess follows Leaf Chat before the 工作台 is made
        var (window, vm, _) = S661Shell(null, chat: chat);
        try
        {
            True(vm.Workbench is null, "the 工作台 is not made yet");
            True(vm.HomeChat.Commands.Allowed, "read again: on");
            Pump(() => StemProcess.Allowed, 10);
            S672Wait(vm.HomeChat.AllowCommands(false));
            Pump(() => !StemProcess.Allowed, 10);
        }
        finally { Close(window, vm); StemProcess.Allowed = false; }
    }

    // ------------------------------------------------------------------ T675 a real command (K3 A)

    /// <summary>T675: PowerShell runs in the open folder: output and errors (marked), the code it ended with, one line for a program that
    /// reads, and 停止 for one that does not end; nothing of it is left.</summary>
    private static void T675Commands()
    {
        string root = NewDir("s672-run");
        var b = S672Open(root, allowed: true);
        try
        {
            S621Key(b.Page, Avalonia.Input.Key.J, KeyModifiers.Control);
            S672Run(b, "Write-Output ('here ' + (Split-Path -Leaf (Get-Location))); [Console]::Error.WriteLine('不好')");
            string text = S672Text(b.W);
            True(text.Contains("> Write-Output") && text.Contains("here " + Path.GetFileName(root)) && text.Contains("! 不好"), "output, errors and Chinese: " + text);
            Eq("workbench.run.done", b.W.RunState, "it ended well");
            Pump(() => Named<TextBlock>(b.Page, TerminalPanel.StateName).Text == b.Vm.T("workbench.run.done"), 10);          // the state is shown

            S672Run(b, "exit 3");
            Eq("workbench.run.failed|3", b.W.RunState, "the code it ended with");
            Pump(() => Named<TextBlock>(b.Page, TerminalPanel.StateName).Text!.Contains('3'), 10);          // and it is shown

            // a program that reads one line; the box keeps the line until the program can take it
            var box = b.Page.TerminalOf.Box;
            box.Text = "$x = [Console]::In.ReadLine(); Write-Output ('got ' + $x)";
            S621Key(box, Avalonia.Input.Key.Enter);
            Pump(() => b.W.Running && StemProcess.Running.Count == 1, 15);
            Pump(() => true);
            Eq(b.Vm.T("workbench.terminal.send"), Named<Button>(b.Page, TerminalPanel.RunName).Content as string, "while it runs the button sends the line");
            box.Text = "葉子";
            True(S672Until(() =>
            {
                if (box.Text!.Length > 0) S621Key(box, Avalonia.Input.Key.Enter);
                return box.Text.Length == 0;
            }, 15), "the line was taken");
            Pump(() => !b.W.Running && b.W.TerminalSettled, 30);
            Pump(() => true);
            True(S672Text(b.W).Contains("got 葉子"), "the line reached it: [" + b.W.RunState + " allowed=" + b.W.RunAllowed + "] " + S672Text(b.W));

            // 停止
            box.Text = "Start-Sleep -Seconds 60";
            S621Key(box, Avalonia.Input.Key.Enter);
            Pump(() => b.W.Running && StemProcess.Running.Count == 1, 15);
            True(Named<Button>(b.Page, TerminalPanel.StopName).IsVisible, "停止 is there");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Click(Named<Button>(b.Page, TerminalPanel.StopName));
            Pump(() => !b.W.Running && StemProcess.Running.Count == 0, 15);
            True(clock.Elapsed < TimeSpan.FromSeconds(10), "it stopped soon: " + clock.Elapsed);
            Eq("workbench.run.stopped", b.W.RunState, "stopped");

            // much output: shown in batches, never more than the panel keeps; what could not wait is counted; a long line is cut
            S672Run(b, "1..12000 | ForEach-Object { \"line $_\" }; Write-Output ('x' * 70000)");
            True(b.W.Terminal.Count <= WorkbenchViewModel.MaxTerminalLines, "at most the lines kept: " + b.W.Terminal.Count);
            True(b.W.Terminal.All(l => l.Text.Length <= WorkbenchViewModel.MaxShownLine + 2), "long lines are cut");
            string dropped = b.Vm.T("workbench.run.dropped").Split('{')[0];
            True(b.W.Terminal.Any(l => l.Text.StartsWith(new string('x', 100), StringComparison.Ordinal) && l.Text.EndsWith(" …", StringComparison.Ordinal))
                || b.W.Terminal.Any(l => l.Text.StartsWith(dropped, StringComparison.Ordinal)), "the last line, cut, or the count of what was left out");
            Pump(() => b.Page.TerminalOf.Lines.ItemCount is > 0 and <= TerminalPanel.Shown, 10);

            // 清除 right after the program ends: what was still waiting does not come back
            box.Text = "1..3000 | ForEach-Object { \"z $_\" }";
            S621Key(box, Avalonia.Input.Key.Enter);
            Pump(() => b.W.Running, 15);
            Pump(() => !b.W.Running && b.W.TerminalSettled, 60);
            b.W.ClearTerminal();
            Pump(() => b.W.TerminalSettled, 30);
            Pump(() => true);
            True(!b.W.Terminal.Any(l => l.Text.StartsWith("z ", StringComparison.Ordinal)), "nothing from before 清除: " + b.W.Terminal.Count);

            // the button said 送出這一行 and the program ended just then: the line is neither sent nor run
            box.Text = "$x = [Console]::In.ReadLine()";
            S621Key(box, Avalonia.Input.Key.Enter);
            Pump(() => b.W.Running && StemProcess.Running.Count == 1, 15);
            Pump(() => Named<Button>(b.Page, TerminalPanel.RunName).Content as string == b.Vm.T("workbench.terminal.send"), 10);
            b.W.StopRun();          // it ends; the panel has not been drawn again yet
            box.Text = "Write-Output 'should not run'";
            S621Key(box, Avalonia.Input.Key.Enter);
            Pump(() => StemProcess.Running.Count == 0, 15);
            Pump(() => true);
            True(box.Text == "Write-Output 'should not run'" && !S672Text(b.W).Contains("> Write-Output 'should not run'"), "kept in the box, not run");

            // too long; 清除
            Eq("workbench.run.long", S672Wait(b.W.RunCommand(new string('x', WorkbenchViewModel.MaxTerminalCommand + 1))), "too long");
            Click(Named<Button>(b.Page, TerminalPanel.ClearName));
            True(b.W.Terminal.Count == 0 && b.W.RunState == "", "清除");
        }
        finally { S672Close(b); }
    }

    // ------------------------------------------------------------------ T676 F5 and the keys (K9 A)

    /// <summary>T676: F5 runs the file shown (saved; what is not saved is said), and nothing in the file's name is run; Ctrl+R reads the
    /// folder again, Ctrl+J opens and closes the panel; no key of the 工作台 is twice; a kind with no way of running says so.</summary>
    private static void T676RunFile()
    {
        string root = NewDir("s672-f5");
        File.WriteAllText(Path.Combine(root, "hello.ps1"), "Write-Output ('ran ' + (Split-Path -Leaf $PSCommandPath))\n");
        // (a ` in the name of a .ps1 is PowerShell's wildcard escape: such a file does not start, and nothing in its name runs either)
        const string odd = "it's ’$(Set-Content pwned.txt 1) $HOME.ps1";
        File.WriteAllText(Path.Combine(root, odd), "Write-Output ('odd ran ' + (Split-Path -Leaf $PSCommandPath))\n");
        File.WriteAllText(Path.Combine(root, "notes.txt"), "n");
        var b = S672Open(root, allowed: true);
        try
        {
            var actions = WorkbenchPage.Actions(b.Vm.T, "workbench", "g", () => b.Page).ToDictionary(a => a.Id, a => a.Keys);
            Eq("F5", string.Join(",", actions["workbench.run"]), "F5 runs");
            Eq("Ctrl+R", string.Join(",", actions["workbench.refresh"]), "Ctrl+R reads the folder again");
            Eq("Ctrl+J", string.Join(",", actions["workbench.terminal"]), "Ctrl+J: the 終端機");
            var keys = actions.Values.SelectMany(k => k).ToList();
            Eq(keys.Count, keys.Distinct(StringComparer.OrdinalIgnoreCase).Count(), "no key twice");

            S662Edit(b, "hello.ps1");
            S662Type(b, "# not saved\n", 0);
            True(!b.W.TerminalOpen, "the panel is closed");
            S662Press(b, PhysicalKey.F5);
            Pump(() => b.W.Running, 15);
            Pump(() => !b.W.Running && b.W.TerminalSettled, 60);
            Pump(() => true);
            string text = S672Text(b.W);
            True(b.W.TerminalOpen && text.Contains("ran hello.ps1") && text.Contains(b.Vm.T("workbench.run.unsaved")), "F5 opens the panel and runs the file on disk: [" + b.W.RunState + " allowed=" + b.W.RunAllowed + "] " + text);
            Eq("workbench.run.done", b.W.RunState, "it ended well");
            True(b.W.Active!.Dirty, "what was typed is still there");

            // a name with quotes, $( ), ` and $env: is a name, nothing more
            S661Do(b.W, b.W.OpenFile(b.Path(odd)));
            Eq("python 'a''b’’c.py'", WorkbenchViewModel.RunLine("a'b’c.py"), "quotes doubled");
            Eq(null, S672Wait(b.W.RunActive()), "it runs");
            Pump(() => !b.W.Running && b.W.TerminalSettled, 60);
            True(S672Text(b.W).Contains("odd ran " + odd), "the file with the odd name ran: [" + b.W.RunState + " allowed=" + b.W.RunAllowed + "] " + S672Text(b.W));
            True(!File.Exists(Path.Combine(root, "pwned.txt")), "nothing in its name was run");

            // a kind with no way of running that needs nothing from the network
            S661Do(b.W, b.W.OpenFile(b.Path("notes.txt")));
            Eq("workbench.run.kind", S672Wait(b.W.RunActive()), "a text file is not run");
            foreach (string kind in new[] { "a.cs", "a.ts", "a.go", "a.rs", "a.bat", "a.cmd" }) Eq(null, WorkbenchViewModel.RunLine(kind), kind + ": nothing that may download");

            // Ctrl+R: a new file is seen
            File.WriteAllText(Path.Combine(root, "new.txt"), "n");
            S661Do(b.W, b.W.OpenFile(b.Path("hello.ps1")));
            S662Press(b, PhysicalKey.R, RawInputModifiers.Control);
            Pump(() => S661Rows(b.W).Contains("new.txt"), 15);

            // Ctrl+J in the panel closes it; again opens it with the cursor in its box
            b.Page.TerminalOf.Box.Focus();
            Pump(() => b.Page.TerminalOf.Box.IsFocused);
            S621Key(b.Page.TerminalOf.Box, Avalonia.Input.Key.J, KeyModifiers.Control);
            Pump(() => !b.Page.TerminalOf.IsVisible);
            S662Press(b, PhysicalKey.J, RawInputModifiers.Control);
            Pump(() => b.Page.TerminalOf.IsVisible && b.Page.TerminalOf.Box.IsFocused);

            // nothing open: F5 says so
            foreach (var tab in b.W.Tabs.ToList())
            {
                var closing = b.W.Close(tab);
                if (tab.Dirty) S662Answer(b, 1);          // 不儲存
                S661Do(b.W, closing);
            }
            Eq("workbench.run.nofile", S672Wait(b.W.RunActive()), "no file: nothing runs");
        }
        finally { S672Close(b); }
    }

    // ------------------------------------------------------------------ T677 places in the output

    /// <summary>T677: a Python traceback and an MSBuild error become buttons that open the file at the line (and column); a place that is
    /// no file of this computer, or on the network, is not offered (and not looked at).</summary>
    private static void T677Links()
    {
        string root = NewDir("s672-links");
        Directory.CreateDirectory(Path.Combine(root, "src"));
        File.WriteAllText(Path.Combine(root, "err.py"), "a = 1\nb = c\n");
        File.WriteAllText(Path.Combine(root, "src", "B.cs"), "class B\n{\n    int x = 1\n}\n");
        string share = @"\\127.0.0.1\" + root[0] + "$" + Path.Combine(root, "err.py")[2..];
        True(!WorkbenchViewModel.Local(share) && !WorkbenchViewModel.Local("//host/x.py") && WorkbenchViewModel.Local(Path.Combine(root, "err.py")), "network places are not local");
        var b = S672Open(root, allowed: true);
        try
        {
            S621Key(b.Page, Avalonia.Input.Key.J, KeyModifiers.Control);
            S672Run(b, "Write-Output ('  File \"' + (Join-Path (Get-Location) 'err.py') + '\", line 2, in <module>'); "
                + "Write-Output 'src\\B.cs(3,14): error CS1002: ; expected'; Write-Output '  File \"C:\\nowhere\\gone.py\", line 4'; "
                + "Write-Output '  File \"" + share.Replace("'", "''") + "\", line 1'");
            var links = b.W.Terminal.SelectMany(l => l.Links).ToList();
            Eq(2, links.Count, "two places: " + string.Join(", ", links.Select(l => l.ResolvedPath)));
            True(links[0].ResolvedPath.EndsWith("err.py", StringComparison.OrdinalIgnoreCase) && links[0].LineNumber == 2 && WorkbenchViewModel.Local(links[0].ResolvedPath), "the traceback");
            True(links[1].ResolvedPath.EndsWith(Path.Combine("src", "B.cs"), StringComparison.OrdinalIgnoreCase) && (links[1].LineNumber, links[1].ColumnNumber) == (3, 14), "the build error");

            Pump(() => S672Links(b).Count == 2, 10);
            var buttons = S672Links(b);
            Click(buttons[1]);
            Pump(() => b.W.Active?.FileName == "B.cs" && b.Page.Code.Editor.TextArea.Caret.Line == 3, 15);
            Eq(14, b.Page.Code.Editor.TextArea.Caret.Column, "the column too");
            Click(buttons[0]);
            Pump(() => b.W.Active?.FileName == "err.py" && b.Page.Code.Editor.TextArea.Caret.Line == 2, 15);
        }
        finally { S672Close(b); }
    }

    // ------------------------------------------------------------------ T678 nothing is left running

    /// <summary>The helper of T678: a long PowerShell through StemProcess (as the 終端機 runs it); its number is written, then this program
    /// ends at once, as if it crashed, without cleaning up.</summary>
    private static int S672Crash(string file)
    {
        StemProcess.Allowed = true;
        using var runner = new LeafStem.Engine.Terminal.LocalProcessRunnerService();
        _ = runner.RunCommandAsync(Path.GetDirectoryName(file)!, "Start-Sleep -Seconds 120", CancellationToken.None);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (StemProcess.Running.Count == 0 && clock.Elapsed < TimeSpan.FromSeconds(20)) Thread.Sleep(50);
        if (StemProcess.Running.Count == 0) return 4;
        File.WriteAllText(file, StemProcess.Running[0].Process.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        System.Diagnostics.Process.GetCurrentProcess().Kill();          // no finally, no Dispose: like a crash
        return 5;
    }

    /// <summary>T678, part: the program dies; what it ran through StemProcess dies with it (the job object).</summary>
    private static void S672CrashEnds()
    {
        string folder = NewDir("s672-crash"), file = Path.Combine(folder, "child.txt");
        string appHost = Path.ChangeExtension(typeof(Program).Assembly.Location, ".exe");
        using var helper = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(appHost) { ArgumentList = { "--s672-crash", file }, UseShellExecute = false, CreateNoWindow = true })!;
        True(helper.WaitForExit(60_000), "the helper ended");
        True(File.Exists(file), "the helper started the program, exit " + helper.ExitCode);
        int child = int.Parse(File.ReadAllText(file), System.Globalization.CultureInfo.InvariantCulture);
        bool Gone()
        {
            try { using var p = System.Diagnostics.Process.GetProcessById(child); return p.HasExited || !p.ProcessName.Equals("powershell", StringComparison.OrdinalIgnoreCase); }
            catch (ArgumentException) { return true; }
        }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!Gone() && clock.Elapsed < TimeSpan.FromSeconds(10)) Thread.Sleep(100);
        True(Gone(), "the program it ran is gone too (" + child + ")");
    }

    /// <summary>T678: what runs ends when another folder is opened (also after none), the folder is closed, the switch is turned off, the
    /// 工作台 closes and the program crashes; a command waiting for the question does not start after 停止.</summary>
    private static void T678Ends()
    {
        string root = NewDir("s672-ends"), other = NewDir("s672-ends-other");
        File.WriteAllText(Path.Combine(other, "wait.ps1"), "Start-Sleep -Seconds 120\n");
        var b = S672Open(root, allowed: true);
        bool closed = false;
        try
        {
            void Long()
            {
                _ = b.W.RunCommand("Start-Sleep -Seconds 120", b.W.Root ?? other);
                Pump(() => b.W.Running && StemProcess.Running.Count == 1, 15);
            }
            void None(string why) => Pump(() => !b.W.Running && StemProcess.Running.Count == 0, 15);

            Long();
            S661Do(b.W, b.W.OpenFolder(other));
            None("another folder");

            Long();
            S661Do(b.W, b.W.CloseFolder());
            None("folder closed");

            // no folder: a file alone runs in its folder; a folder opened then ends it
            S661Do(b.W, b.W.OpenFile(Path.Combine(other, "wait.ps1")));
            _ = b.W.RunActive();
            Pump(() => b.W.Running && StemProcess.Running.Count == 1, 15);
            S661Do(b.W, b.W.OpenFolder(root));
            None("a folder after none");

            Long();
            S672Wait(b.Vm.HomeChat.AllowCommands(false));
            None("switch off");
            Pump(() => !StemProcess.Allowed);

            // asked, then 停止 before the answer: it does not start
            var waiting = b.W.RunCommand("Write-Output late");
            Pump(() => b.W.Asking is not null);
            b.W.StopRun();
            S662Answer(b, 0);
            Eq("workbench.run.changed", S672Wait(waiting), "stopped while it asked");
            True(!b.W.Running && !S672Text(b.W).Contains("late"), "it did not run");
            Pump(() => StemProcess.Allowed);

            // two windows: each its own program; the second one closes, the first one's program goes on
            Long();
            True(b.Vm.Actions.Run("workbench.window"), "a second window");
            Pump(() => b.View.SecondWindow is { IsVisible: true });
            var second = b.View.SecondWindow!;
            S661Do(second.Vm, second.Vm.OpenFolder(other));
            _ = second.Vm.RunCommand("Start-Sleep -Seconds 120");
            Pump(() => second.Vm.Running && StemProcess.Running.Count == 2, 15);
            second.CloseNow();
            Pump(() => StemProcess.Running.Count == 1, 15);
            True(b.W.Running, "the first window's program goes on");
            b.W.StopRun();
            Pump(() => StemProcess.Running.Count == 0, 15);

            // the 工作台 closes: checked before anything else turns programs off
            Long();
            S662Close(b);
            closed = true;
            True(StemProcess.Allowed, "the switch is still on");
            Pump(() => StemProcess.Running.Count == 0, 15);
        }
        finally
        {
            if (!closed) S662Close(b);
            StemProcess.Allowed = false;
            Pump(() => StemProcess.Running.Count == 0, 10);
        }
        S672CrashEnds();
    }

    private static void S672Shots(string dir)
    {
        string root = NewDir("s672-shots");
        S621Write(Path.Combine(root, "main.py"), "def run(name):\n    print(\"你好\", name)\n    return nam\n\nrun(\"葉\")\n");
        var b = S672Open(root, allowed: true);
        try
        {
            void Shot(string name)
            {
                for (int i = 0; i < 6; i++)
                {
                    Pump(() => true);
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                }
                using var frame = b.Window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                frame.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            (b.Window.Width, b.Window.Height) = (1280, 800);
            S661Do(b.W, b.W.OpenFile(b.Path("main.py")));
            S621Key(b.Page, Avalonia.Input.Key.J, KeyModifiers.Control);
            S672Run(b, "Write-Output 'python main.py'; Write-Output '你好 葉'; [Console]::Error.WriteLine('Traceback (most recent call last):'); "
                + "[Console]::Error.WriteLine('  File \"' + (Join-Path (Get-Location) 'main.py') + '\", line 3, in run'); [Console]::Error.WriteLine(\"NameError: name 'nam' is not defined\"); exit 1");
            foreach (var (theme, variant) in new[] { ("light", Avalonia.Styling.ThemeVariant.Light), ("dark", Avalonia.Styling.ThemeVariant.Dark) })
            {
                b.Window.RequestedThemeVariant = variant;
                foreach (string language in new[] { DuplexScanPDF.Dsp.ShellText.Zh, "en", "ar" })
                {
                    b.Vm.SetLanguage(language);
                    Pump(() => b.View.CurrentPage is WorkbenchPage { IsArrangeValid: true } page && page.TerminalOf.IsVisible);
                    Shot($"{theme}-{(language == DuplexScanPDF.Dsp.ShellText.Zh ? "zh" : language)}");
                }
            }
            b.Vm.SetLanguage(DuplexScanPDF.Dsp.ShellText.Zh);
            S672Wait(b.Vm.HomeChat.AllowCommands(false));
            b.Window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
            Pump(() => b.View.CurrentPage is WorkbenchPage page && Named<Control>(page, TerminalPanel.OffName).IsVisible);
            Shot("light-zh-off");
            var page = (WorkbenchPage)b.View.CurrentPage!;
            page.TerminalOf.Box.Text = "dir";
            S621Key(page.TerminalOf.Box, Avalonia.Input.Key.Enter);
            Pump(() => b.W.Asking is not null);
            Shot("light-zh-ask");
            S662Answer(b, 1);
        }
        finally { S672Close(b); }
    }
}
