using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Controls.Primitives;
using Avalonia.VisualTree;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI;

namespace DuplexScanPDF.Shell.Desktop;

internal static partial class Program
{
    /// <summary>
    /// Leaf Studio.exe (S6.20 R3 A; DuplexScanPDF.exe until S6.19; S4.0 shell: one window, D57). Options:
    ///   --smoke &lt;seconds&gt; &lt;result.json&gt; --scenario shell-tour
    ///       open the window, visit home, every mode page, notes (until the notes are loaded), settings, home;
    ///       wait for the algorithm service's ping; close. Records the longest UI-thread gap (CLAUDE.md rule 6).
    ///   --smoke &lt;seconds&gt; &lt;result.json&gt; --scenario project-canvas --folder &lt;folder&gt;
    ///       VW2a: a project with that folder, its 專案畫布: 全部顯示, zoom, pan, 縮略圖, search (SmokeCanvas).
    ///   --canvas-selftest &lt;result.json&gt; &lt;data folder&gt; &lt;port&gt;
    ///       S6.49: the Canvas preview (WebView2) in a window of its own (CanvasSelfTest).
    ///   --media-selftest &lt;result.json&gt; &lt;work folder&gt; &lt;port&gt;
    ///       S6.81: the 工作台's player (WebView2) plays a WAV it makes, in a window of its own (MediaSelfTest).
    ///   --dictation-selftest &lt;result.json&gt; &lt;work folder&gt;
    ///       S6.50: the real Windows recognizer listens to a sound file Windows' voice made (DictationSelfTest).
    ///   --mcp-stdio [--name &lt;program&gt;]
    ///       S6.82: MCP over standard input and output for an AI program; reads only through the open Leaf Studio (McpStdio).
    ///   --quick-edit &lt;file&gt;
    ///       S6.82b (K7 A, E2 A): only the 快速編輯 window with that file (the right-click menu's 「用 Leaf Studio 快速編輯」).
    ///   --quickedit-selftest &lt;result.json&gt; &lt;file&gt;
    ///       S6.82b (E5 A): the 快速編輯 window driven by itself (only when DSP_SHELL_DATA points at a test kit).
    ///   --aimanager-selftest &lt;result.json&gt;
    ///       S6.82c: the shell with the AI task manager driven by itself (only when DSP_SHELL_DATA points at a test kit).
    ///   --open-in-workbench &lt;file&gt;
    ///       S6.82b: the shell, then the 工作台 with that file (快速編輯's 「在 Leaf 工作台打開」).
    ///   --update-check &lt;answer.json&gt;
    ///       S6.83q (Q9 A): LeafUpdate's first check of a new version: loads the libraries, no window, no data folder (UpdateCheck).
    ///   --style-gallery
    ///       S4.10 R0 (D107 A): open the style gallery of Leaf design language v1 instead of the shell.
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // S6.83q (Q9 A): LeafUpdate's check of a version just put in place, before anything else (no data folder, no window)
        int updateCheck = Array.IndexOf(args, "--update-check");
        if (updateCheck >= 0 && updateCheck + 1 < args.Length) return UpdateCheck.Run(args[updateCheck + 1]);
        // S6.49: the Canvas preview's self-test, before any data folder of Leaf Studio is opened (its own folder and server)
        int selfTest = Array.IndexOf(args, "--canvas-selftest");
        if (selfTest >= 0 && selfTest + 3 < args.Length)
            return CanvasSelfTest.Run(args[selfTest + 1], args[selfTest + 2], int.Parse(args[selfTest + 3], System.Globalization.CultureInfo.InvariantCulture));
        // S6.50 (V6 A): the recognizer's self-test, before any data folder of Leaf Studio is opened (its own folder; no microphone)
        int mediaTest = Array.IndexOf(args, "--media-selftest");          // S6.81
        if (mediaTest >= 0 && mediaTest + 3 < args.Length && OperatingSystem.IsWindows())
            return MediaSelfTest.Run(args[mediaTest + 1], args[mediaTest + 2], int.Parse(args[mediaTest + 3], System.Globalization.CultureInfo.InvariantCulture));
        int dockTest = Array.IndexOf(args, "--dock-selftest");          // S6.82 (K8 A)
        if (dockTest >= 0 && dockTest + 1 < args.Length && OperatingSystem.IsWindows()) return DockSelfTest.Run(args[dockTest + 1]);
        int dictationTest = Array.IndexOf(args, "--dictation-selftest");
        if (dictationTest >= 0 && dictationTest + 2 < args.Length && OperatingSystem.IsWindows())
            return DictationSelfTest.Run(args[dictationTest + 1], args[dictationTest + 2]);
        // S6.71 (I2 A): a test folder variable that is not a full path: do not start (it used the person's own folders)
        if (DuplexScanPDF.Dsp.DataFolders.RelativeFolderVariables() is { Count: > 0 } relative)
            return RefuseRelative(relative);
        // S6.82 (K4, K5 A): an AI program's MCP server: no window, no data folder opened; every call goes to the open Leaf Studio
        if (args.Contains("--mcp-stdio") && OperatingSystem.IsWindows()) return McpStdio.Run(args);
        // S6.82b (E5 A): the 快速編輯 window's self-test, only in a test kit's folders (before anything is opened)
        int quickTest = Array.IndexOf(args, "--quickedit-selftest");
        if (quickTest >= 0 && quickTest + 2 < args.Length && DuplexScanPDF.Dsp.DataFolders.Kit() is null) return 2;
        if (args.Contains("--aimanager-selftest") && DuplexScanPDF.Dsp.DataFolders.Kit() is null) return 2;          // S6.82c
        // S6.83q (spec 5, Q9 A): wait while LeafUpdate works; a new version that did not start twice goes back to the previous one
        if (UI.Update.UpdateInstaller.BeforeWindow(UI.ShellServices.UpdateFolder(), AppContext.BaseDirectory, DuplexScanPDF.Dsp.AppInfo.ProductVersion,
                watch: !args.Any(a => a is "--quick-edit" or "--smoke" or "--quickedit-selftest" or "--aimanager-selftest" or "--style-gallery"))) return 0;
        // S6.20 (R5 A): copy the old data folders to the Leaf Studio ones before anything opens them
        var migration = DuplexScanPDF.Dsp.DataMigration.RunForProgram();
        var services = ShellServices.Default(AnimationsOff, Path.Combine(AppContext.BaseDirectory, "Assets", "leaf.ico"), migration);
        ShellApp.Services = services;
        // S6.49 (W1 A): Canvas previews in WebView2, its data beside the conversations (emptied once per start)
        if (services.ChatData is { } chatData && Path.GetDirectoryName(chatData) is { } beside)
        {
            UI.HomeChat.CanvasPreview.Factory = () => WebView2Preview.TryCreate(Path.Combine(beside, "canvas"));
            // S6.81 (M1 A): the 工作台's sound and video files, its data beside the Canvas preview's (emptied once per start)
            UI.FilePlayers.Factory = file => WebView2Media.TryCreate(Path.Combine(beside, "media"), file);
        }
        ShellApp.StyleGallery = args.Contains("--style-gallery");
        ShellApp.QuickEdit = ShellApp.After(args, "--quick-edit");          // S6.82b
        if (quickTest >= 0 && quickTest + 2 < args.Length) (ShellApp.QuickSelfTest, ShellApp.QuickEdit) = (args[quickTest + 1], args[quickTest + 2]);
        ShellApp.AiManagerSelfTest = ShellApp.After(args, "--aimanager-selftest");
        ShellApp.OpenOnStart = ShellApp.After(args, "--open-in-workbench");
        ShellApp.PresentRequest = ShellApp.ParsePresent(args);
        try
        {
            var builder = BuildAvaloniaApp();
            int smoke = Array.IndexOf(args, "--smoke");
            if (smoke >= 0 && smoke + 2 < args.Length)
            {
                int sc = Array.IndexOf(args, "--scenario");
                string scenario = sc >= 0 && sc + 1 < args.Length ? args[sc + 1] : "shell-tour";
                if (scenario == "project-canvas")
                {
                    int fo = Array.IndexOf(args, "--folder");
                    if (fo < 0 || fo + 1 >= args.Length) { Console.Error.WriteLine("--folder is needed"); return 2; }
                    return SmokeCanvas(builder, double.Parse(args[smoke + 1], System.Globalization.CultureInfo.InvariantCulture), args[smoke + 2], args[fo + 1]);
                }
                if (scenario != "shell-tour") { Console.Error.WriteLine("unknown scenario: " + scenario); return 2; }
                return Smoke(builder, double.Parse(args[smoke + 1], System.Globalization.CultureInfo.InvariantCulture), args[smoke + 2]);
            }
            return builder.StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            ShellApp.Shell?.Dispose();
            services.Notes.Engine.Dispose();
        }
    }

    /// <summary>Exit code when a folder variable is not a full path (S6.71, I2 A).</summary>
    internal const int RelativeFolderExit = 3;

    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode)]
    private static extern int MessageBox(IntPtr owner, string text, string caption, uint type);

    /// <summary>S6.71 (I2 A): says which variables are not full paths, on the error stream and (when a person started it
    /// and nothing reads that stream) in a message box; nothing is opened, nothing is written.</summary>
    private static int RefuseRelative(IReadOnlyList<string> names)
    {
        string list = string.Join("、", names.Select(n => n + "=" + Environment.GetEnvironmentVariable(n)));
        string text = "測試資料夾的路徑不是完整路徑：" + list + "\n為了保護你的資料，Leaf Studio 不啟動。\n"
            + "Test folder paths are not full paths. To protect your data, Leaf Studio does not start.";
        using (var error = new StreamWriter(Console.OpenStandardError(), new System.Text.UTF8Encoding(false)))
            error.WriteLine(text);   // UTF-8 whatever the console's code page
        if (OperatingSystem.IsWindows() && Environment.UserInteractive && !Console.IsErrorRedirected)
            MessageBox(IntPtr.Zero, text, "Leaf Studio", 0x10);
        return RelativeFolderExit;
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfo(uint action, uint param, [MarshalAs(UnmanagedType.Bool)] out bool value, uint winIni);

    /// <summary>S4.0b: Windows' "animation effects" switch (SPI_GETCLIENTAREAANIMATION) is off.</summary>
    private static bool AnimationsOff() =>
        OperatingSystem.IsWindows() && SystemParametersInfo(0x1042, 0, out bool on, 0) && !on;

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<ShellApp>().UsePlatformDetect().LogToTrace();

    private static int Smoke(AppBuilder builder, double seconds, string resultPath)
    {
        var started = Stopwatch.StartNew();
        double firstTick = -1, maxGap = 0, last = -1, notesLoaded = -1, algoReady = -1, tourDone = -1;
        int ticks = 0, stage = 0, entries = -1, pdfMenuItems = -1;
        FlyoutBase? pdfMenu = null;
        var visited = new List<string>();
        string error = "";
        double stageAt = 0;
        string gapAfter = "start";
        builder.AfterSetup(_ =>
        {
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Background, (_, _) =>
            {
                double now = started.Elapsed.TotalSeconds;
                if (firstTick < 0) firstTick = now;
                if (last >= 0 && now - last > maxGap)
                {
                    maxGap = now - last;
                    gapAfter = visited.Count > 0 ? visited[^1] : "start";
                }
                last = now;
                ticks++;
                var vm = ShellApp.Shell;
                try
                {
                    if (vm is not null && now > 1.0 && tourDone < 0 && now - stageAt > 0.4)
                    {
                        var order = vm.Nav.Select(n => n.Key).Where(k => k != ShellViewModel.Home && k != ShellViewModel.SettingsKey).ToList();
                        order.Add(ShellViewModel.SettingsKey);
                        order.Add(ShellViewModel.Home);
                        if (stage < order.Count)
                        {
                            if (vm.CurrentKey == ShellViewModel.NotesKey && vm.Notes is { } n && (n.IsLoading || notesLoaded < 0))
                            {
                                if (n.IsLoading) return;
                                notesLoaded = now;
                                entries = n.Entries.Count;
                            }
                            // S4.3b spec 6.2: on ③ the "PDF tools" menu is opened once (and closed when moving on)
                            if (vm.CurrentKey == ShellViewModel.EditKey && pdfMenuItems < 0 && OpenPdfToolsMenu() is { } shown)
                            {
                                pdfMenu = shown.Menu;
                                pdfMenuItems = shown.Items;
                                stageAt = now;
                                return;
                            }
                            pdfMenu?.Hide();
                            pdfMenu = null;
                            vm.Navigate(order[stage]);
                            visited.Add(order[stage]);
                            stage++;
                            stageAt = now;
                        }
                        else tourDone = now;
                    }
                    if (vm is { Algo: { } } && algoReady < 0 && vm.AlgoStatus == vm.T("about.algo.builtin"))
                        algoReady = now;
                }
                catch (Exception ex) { error = ex.GetType().Name + ": " + ex.Message; tourDone = now; }
                bool finished = now > seconds || (tourDone >= 0 && algoReady >= 0 && now > Math.Max(tourDone, algoReady) + 0.5);
                if (finished && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d) d.Shutdown();
            });
            timer.Start();
        });
        int code = builder.StartWithClassicDesktopLifetime([]);
        var final = ShellApp.Shell;
        File.WriteAllText(resultPath, System.Text.Json.JsonSerializer.Serialize(new
        {
            avalonia = typeof(AppBuilder).Assembly.GetName().Version?.ToString(),
            scenario = "shell-tour",
            ok = error.Length == 0 && tourDone >= 0 && algoReady >= 0,
            pdf_tools_menu_items = pdfMenuItems,
            error,
            first_tick_s = Math.Round(firstTick, 3),
            max_ui_gap_s = Math.Round(maxGap, 3),
            // S4.11: the last page opened before the longest gap ("start" = before the tour), to find a slow page
            max_ui_gap_after = gapAfter,
            ticks,
            seconds,
            visited,
            notes_entries = entries,
            notes_loaded_s = Math.Round(notesLoaded, 3),
            tour_done_s = Math.Round(tourDone, 3),
            algo_state = "BuiltIn",
            python_launches = Environment.GetEnvironmentVariable("LEAF_PYTHON_MARKER") is { Length: > 0 } marker && File.Exists(marker)
                ? File.ReadAllLines(marker).Length : 0,
            algo_status = final?.AlgoStatus,
            engine_status = final?.EngineStatus,
            splash_shown = final?.ShowSplashAtStart,
            splash_ms = final?.SplashShownMs is { } sm ? Math.Round(sm) : (double?)null,
        }));
        return code;
    }

    /// <summary>Shows ③'s "PDF tools" menu; null while ③ is not on screen yet.</summary>
    private static (FlyoutBase Menu, int Items)? OpenPdfToolsMenu()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } window }) return null;
        var button = window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == Shell.UI.Edit.EditPage.Names.PdfTools);
        if (button?.Flyout is not MenuFlyout menu) return null;
        menu.ShowAt(button);
        return (menu, menu.Items.Count);
    }
}
