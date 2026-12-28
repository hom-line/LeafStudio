using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace LeafStem.UI.Workbench;

/// <summary>S6.82b (E5 A): Leaf Studio.exe --quickedit-selftest &lt;result.json&gt; &lt;file&gt; in a test kit's folders: the real 快速編輯
/// window, driven: ready to edit, typed in, Ctrl+S (the version before kept), a change by another program while not saved, closing
/// with something not saved (取消 keeps it; 不儲存 closes it). The window's thread must never wait 1.5 s. Automated only:
/// AUTOMATED_PASS_ONLY at most.</summary>
public static class QuickEditSelfTest
{
    public static void Start(QuickEditWindow w, string resultPath, string historyFolder)
    {
        var steps = new JsonArray();
        var clock = Stopwatch.StartNew();
        double last = 0, gap = 0;
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Background, (_, _) =>
        {
            double now = clock.Elapsed.TotalSeconds;
            gap = Math.Max(gap, now - last);
            last = now;
        });
        timer.Start();
        void Step(string name, bool pass, string detail = "") => steps.Add(new JsonObject { ["step"] = name, ["pass"] = pass, ["detail"] = detail });
        string error = "";
        bool discarding = false, written = false;
        void Write()
        {
            if (written) return;
            written = true;
            timer.Stop();
            bool ok = error.Length == 0 && steps.All(s => (bool?)s!["pass"] == true) && steps.Count == 8 && gap < 1.5;
            var result = new JsonObject { ["ok"] = ok, ["steps"] = steps, ["max_ui_gap_s"] = Math.Round(gap, 3), ["error"] = error };
            LeafStem.Core.Security.StemFiles.Write(Path.GetDirectoryName(Path.GetFullPath(resultPath))!, Path.GetFullPath(resultPath), result.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        }
        // the program ends when the window closes: the last step and the result are written while it closes
        w.Closed += (_, _) =>
        {
            Step("不儲存 closes it", discarding);
            Write();
        };
        async Task<bool> Until(Func<bool> done, double seconds = 10)
        {
            var limit = Stopwatch.StartNew();
            while (!done())
            {
                if (limit.Elapsed.TotalSeconds > seconds) return false;
                await Task.Delay(50);
            }
            return true;
        }
        w.Opened += async (_, _) =>
        {
            try
            {
                var vm = w.Vm;
                Step("ready to edit", await Until(() => w.Ready.IsCompleted && vm.Working == 0, 20) && vm.Active is { Editing: true });
                var editor = w.Page.Code.Editor;
                editor.Select(0, 0);
                editor.TextArea.PerformTextInput("# quick\n");
                Step("typed: not saved", await Until(() => vm.Active!.Dirty));
                editor.TextArea.Focus();
                await Until(() => editor.TextArea.IsKeyboardFocusWithin, 3);
                var key = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.S, KeyModifiers = KeyModifiers.Control, Source = editor.TextArea };
                editor.TextArea.RaiseEvent(key);
                Step("Ctrl+S saved it", await Until(() => !vm.Active!.Dirty && vm.Working == 0) && File.ReadAllText(w.File).StartsWith("# quick\n", StringComparison.Ordinal));
                var history = new LeafStem.Engine.History.LocalHistoryService(historyFolder);
                Step("the version before kept", history.GetSnapshots(w.File).Count == 1);
                editor.TextArea.PerformTextInput("# again\n");
                await Until(() => vm.Active!.Dirty);
                LeafStem.Core.Security.StemFiles.Write(Path.GetDirectoryName(w.File)!, w.File, "changed by another program\n");          // as another program would
                await vm.CheckFiles();
                Step("another program's change seen", await Until(() => vm.Active!.Outside is not null));
                w.Close();
                Step("closing asks", await Until(() => vm.Asking is not null) && w.IsVisible);
                vm.Asking!.Answer(vm.Asking.Choices.Count - 1);
                Step("取消 keeps it", await Until(() => vm.Asking is null) && w.IsVisible);
                w.Close();
                await Until(() => vm.Asking is not null);
                discarding = vm.Asking is { Choices.Count: 3 };
                vm.Asking!.Answer(1);
                if (!await Until(() => !w.IsVisible)) error = "不儲存 did not close it";
            }
            catch (Exception e)
            {
                error = e.GetType().Name + ": " + e.Message;
            }
            finally
            {
                if (w.IsVisible) w.CloseWithoutAsking();          // something went wrong: Closed writes what there is
            }
        };
    }
}
