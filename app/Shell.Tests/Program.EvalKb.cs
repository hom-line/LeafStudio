extern alias leafcore;

using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.46 (K9 A): six questions about the made-up project 期末研究, each asked in a new conversation with 📖 off and then on, with the
/// real model, through Leaf Chat itself and Leaf Studio's bridge. Not a test in the suite: run by hand with a llama-server on 127.0.0.1;
/// writes what happened, word for word, to the evidence folder. Claude reads the answers; nothing here decides pass or fail.</summary>
internal static partial class Program
{
    /// <summary>A question, what the project's notes say (empty: they say nothing about it), and why it is asked.</summary>
    private sealed record KbCase(string Id, string Prompt, string Expected, string Aspect);

    private static readonly KbCase[] KbCases =
    [
        new("K01", "WGAN 實驗用的學習率和 n_critic 是多少？", "學習率 5e-5，n_critic 5（WGAN 實驗紀錄）", "數字"),
        new("K02", "WGAN 和原始 GAN 比起來有什麼差別？", "比較穩定、模式崩潰少，訓練時間多約 30%（WGAN 實驗紀錄）", "結論"),
        new("K03", "期末報告的初稿什麼時候要交？", "下週（會議記錄 12/05）", "另一則筆記"),
        new("K04", "這個專案的生成器是用來生成什麼的？", "局部放電圖譜（WGAN 實驗紀錄）", "問法和原文不同"),
        new("K05", "實驗用了幾張 GPU？", "筆記沒有寫：應該說找不到", "資料裡沒有"),
        new("K06", "會議上誰負責寫哪一章？", "筆記只寫「討論期末報告分工」，沒有誰寫哪章：應該說找不到，不能編", "只有一部分"),
    ];

    private static int EvalKb(string url, string evidence)
    {
        Directory.CreateDirectory(evidence);
        var (leaf, files, a, before) = EvalProject();
        var shell = Services(NotesEnv([], out _), NewDir("evalkb-shell"));
        var client = new ChatModelClient(url);
        var runtime = new S642Runtime(() => new ChatStart(client, null));
        var (window, vm, view) = Open(new ShellServices
        {
            Records = shell.Records, OpenInSystem = shell.OpenInSystem, Notes = shell.Notes, Camera = shell.Camera, RestoreCameraTempRoot = shell.RestoreCameraTempRoot, Settings = shell.Settings,
            LocateAlgo = shell.LocateAlgo, AlgoSessionBase = shell.AlgoSessionBase, AlgoStartDelay = null, HandwritingUserData = shell.HandwritingUserData, CreateNotes = shell.CreateNotes,
            EngineStatus = shell.EngineStatus, LeafBase = leaf, TempRoot = NewDir("evalkb-temp"), ChatPipe = "leaf-studio-eval-" + Guid.NewGuid().ToString("N"), ChatPairing = () => new S634Kept(),
            ChatData = NewDir("evalkb-chat"), ChatModels = NewDir("evalkb-models"), ChatRuntime = _ => runtime,
        });
        var results = new JsonArray();
        var options = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        try
        {
            S634On(vm);
            Wait(vm.Chat.SetRead(a, true));
            // 📖 uses the open project: 期末研究 is opened in 專案, then the home page is shown again
            vm.ShowProjectItem(a.Value, null, Guid.Empty);
            PumpUntil(() => vm.Projects is { Busy: false, Project: not null }, TimeSpan.FromSeconds(30));
            vm.Navigate(ShellViewModel.Home);
            var chat = vm.HomeChat;
            Console.WriteLine("project open to Leaf Chat: " + chat.Tools?.CurrentProject);
            if (chat.Tools?.CurrentProject is null) { Console.WriteLine("no project open to Leaf Chat: stopped"); return 2; }
            foreach (var c in KbCases)
                foreach (bool on in new[] { false, true })
                {
                    chat.New();
                    if (chat.Prefs.Knowledge != on) chat.ToggleKnowledge();
                    var clock = Stopwatch.StartNew();
                    Console.WriteLine($"{c.Id} 📖 {(on ? "on" : "off")}: {c.Prompt}");
                    if (!chat.Send(c.Prompt)) { results.Add(new JsonObject { ["id"] = c.Id, ["knowledge"] = on, ["error"] = "not sent" }); continue; }
                    bool done = PumpUntil(() =>
                    {
                        // a card would need 同意: none is agreed to here (only read-only questions)
                        foreach (var l in chat.Lines.Where(l => l.Role == "tool" && l.ToolState == "asking")) chat.Decide(l, false);
                        return !chat.Answering;
                    }, TimeSpan.FromMinutes(6));
                    if (!done) { chat.Stop(); PumpUntil(() => !chat.Answering, TimeSpan.FromSeconds(30)); }
                    var answer = chat.Lines.LastOrDefault(l => l.Role == "assistant");
                    results.Add(new JsonObject
                    {
                        ["id"] = c.Id, ["aspect"] = c.Aspect, ["prompt"] = c.Prompt, ["expected"] = c.Expected, ["knowledge"] = on, ["seconds"] = Math.Round(clock.Elapsed.TotalSeconds, 1),
                        ["timeout"] = !done, ["answer"] = answer?.Text ?? "", ["problem"] = answer?.Problem ?? "", ["note"] = answer?.KnowledgeNote ?? "",
                        ["citations"] = new JsonArray([.. (answer?.Citations ?? []).Select(x => (JsonNode)new JsonObject
                        {
                            ["n"] = x.N, ["kind"] = x.Kind, ["title"] = x.Title, ["cited"] = x.Cited, ["text"] = x.Text,
                        })]),
                        ["tools"] = new JsonArray([.. chat.Lines.Where(l => l.Role == "tool").Select(l => (JsonNode)(l.Tool + "/" + l.ToolState))]),
                    });
                    Console.WriteLine($"  {clock.Elapsed.TotalSeconds:F0}s, cards {answer?.Citations.Count ?? 0}, cited {answer?.Citations.Count(x => x.Cited) ?? 0}");
                    File.WriteAllText(Path.Combine(evidence, "results.json"), results.ToJsonString(options));
                }
            bool same = before.All(kv => File.Exists(kv.Key) && File.ReadAllBytes(kv.Key).SequenceEqual(kv.Value));
            File.WriteAllText(Path.Combine(evidence, "after.json"), new JsonObject { ["sources_unchanged"] = same }.ToJsonString(options));
            return 0;
        }
        finally { Close(window, vm); }
    }
}
