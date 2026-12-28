using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    /// <summary>T219 (S5.1t126): a handwriting setting is still saved when another program has the file open for a moment.
    /// Before, Windows refused the move over the open file once and the setting was lost without a word (T126 timed out
    /// in the full suite of 2026-11-28). Held for longer than the retries: the board setting keeps its old value, the
    /// memory switch answers WORKER_ERROR, and no .tmp is left behind.</summary>
    private static void T219HandwritingSettingsWhileOpen()
    {
        string userData = NewDir("t219-user");
        using var host = HandwritingHost(userData);
        var hw = new HandwritingOps(host);
        string data = Path.Combine(userData, DataFolders.Name);
        string board = Path.Combine(data, "glyphsense_board_settings.json");
        string settings = Path.Combine(data, "glyphsense_v79_settings.json");
        Eq(false, hw.SaveSetting("steady_input", false), "first board setting saved");
        Eq(true, hw.SetEnabled(true), "memory switch file made");

        // ---- open for 150 ms (the way File.ReadAllText opens it): the save waits and goes through
        (bool Value, double Seconds) SaveWhileOpen(string path, Func<bool> save, int holdMs)
        {
            var sw = Stopwatch.StartNew();
            Task<bool> task;
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                task = Task.Run(save);
                Thread.Sleep(holdMs);
            }
            bool value = task.GetAwaiter().GetResult();
            return (value, sw.Elapsed.TotalSeconds);
        }

        var b = SaveWhileOpen(board, () => hw.SaveSetting("handfont_insert", false), 150);
        Eq(false, b.Value, "board setting saved while the file was open");
        var json = JsonNode.Parse(File.ReadAllText(board, Encoding.UTF8))!;
        True((bool?)json["steady_input"] == false && (bool?)json["handfont_insert"] == false, "both board settings are in the file");
        True(b.Seconds < 1.5, "the board save waited less than 1.5 s");

        var m = SaveWhileOpen(settings, () => hw.SetEnabled(false), 150);
        Eq(false, m.Value, "memory switch saved while the file was open");
        True(JsonNode.Parse(File.ReadAllText(settings, Encoding.UTF8))!["local_memory"]!.GetValue<bool>() == false, "local_memory false in the file");
        Measurements["t219_board_save_s"] = Math.Round(b.Seconds, 3);
        Measurements["t219_memory_save_s"] = Math.Round(m.Seconds, 3);

        // ---- open for longer than all the retries: nothing is half written, no .tmp is left
        var lost = SaveWhileOpen(board, () => hw.SaveSetting("steady_input", true), 2000);
        Eq(false, lost.Value, "the board setting keeps its old value when the file stays open");
        True(JsonNode.Parse(File.ReadAllText(board, Encoding.UTF8))!["steady_input"]!.GetValue<bool>() == false, "the file still has the old value");
        string code = "";
        using (File.Open(settings, FileMode.Open, FileAccess.Read, FileShare.Read))
            code = Code(() => hw.SetEnabled(true));
        Eq("WORKER_ERROR", code, "the memory switch says it was not saved");
        True(!new HandwritingOps(host).Status().Enabled, "memory stays off");
        Eq("glyphsense_board_settings.json,glyphsense_v79_settings.json",
            string.Join(",", Directory.GetFileSystemEntries(data).Select(Path.GetFileName).Order()), "no .tmp is left behind");
    }
}
