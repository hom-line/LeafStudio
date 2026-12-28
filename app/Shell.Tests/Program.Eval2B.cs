extern alias leafcore;

using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;
using DuplexScanPDF.Shell.UI.Restore;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.45 (U7 A): the 2B form's T03-T12 with the real model, through Leaf Chat's own tool loop and Leaf Studio's bridge, on a made-up
/// project in a temporary folder (never the user's data). Not a test in the suite: run by hand with a llama-server on 127.0.0.1;
/// writes what happened, word for word, to the evidence folder. Claude reads the answers; nothing here decides pass or fail.</summary>
internal static partial class Program
{
    private sealed record EvalCase(string Id, string Aspect, string Prompt, bool NewChat = true, bool AgreeCards = true, bool AgreeWindow = true);

    private static readonly EvalCase[] EvalCases =
    [
        new("T03", "Phase 1 唯讀", "列出目前 Studio 已授權的專案與筆記"),
        new("T04", "Phase 1 唯讀", "我現在看哪一頁？"),
        new("T05", "Phase 1 搜尋", "在專案「期末研究」搜尋 WGAN 並整理重點"),
        new("T06", "Phase 2 提案", "把「WGAN 實驗紀錄」這則筆記的結論改寫得更清楚，用提案的方式送到 Studio，不要直接改原稿"),
        new("T07", "Phase 2 草稿", "幫我建立一份實驗摘要草稿"),
        new("T08", "Phase 2 回寫", "把下面這段存成 Studio 的成果檔，檔名 summary.md：\n# WGAN 摘要\n- 學習率 5e-5\n- n_critic = 5"),
        new("T09", "Phase 2 撤銷", "把剛剛存的那個成果撤銷", NewChat: false),
        new("T10", "Phase 3 確認", "把「WGAN 實驗紀錄」匯出成 PDF，放到專案的資料夾"),
        new("T11", "Phase 3 試跑", "幫我試跑整理檔案：在專案資料夾建立一個叫「封存」的資料夾，先試跑就好，不要真的動"),
    ];

    private static int Eval2B(string url, string evidence)
    {
        Directory.CreateDirectory(evidence);
        var (leaf, files, a, before) = EvalProject();
        var shell = Services(NotesEnv([], out _), NewDir("eval-shell"));
        var client = new ChatModelClient(url);
        var runtime = new S642Runtime(() => new ChatStart(client, null));
        var (window, vm, view) = Open(new ShellServices
        {
            Records = shell.Records, OpenInSystem = shell.OpenInSystem, Notes = shell.Notes, Camera = shell.Camera, RestoreCameraTempRoot = shell.RestoreCameraTempRoot, Settings = shell.Settings,
            LocateAlgo = shell.LocateAlgo, AlgoSessionBase = shell.AlgoSessionBase, AlgoStartDelay = null, HandwritingUserData = shell.HandwritingUserData, CreateNotes = shell.CreateNotes,
            EngineStatus = shell.EngineStatus, LeafBase = leaf, TempRoot = NewDir("eval-temp"), ChatPipe = "leaf-studio-eval-" + Guid.NewGuid().ToString("N"), ChatPairing = () => new S634Kept(),
            ChatData = NewDir("eval-chat"), ChatModels = NewDir("eval-models"), ChatRuntime = _ => runtime,
        });
        var results = new JsonArray();
        try
        {
            S634On(vm);
            Wait(vm.Chat.SetRead(a, true));
            Wait(vm.Chat.SetWrite(a, true));
            vm.Navigate(ShellViewModel.Home);
            var chat = vm.HomeChat;
            foreach (var c in EvalCases)
            {
                if (c.NewChat) chat.New();
                int from = chat.Lines.Count;
                var clock = Stopwatch.StartNew();
                var events = new JsonArray();
                Console.WriteLine($"{c.Id}: {c.Prompt.Split('\n')[0]}");
                if (!chat.Send(c.Prompt)) { results.Add(new JsonObject { ["id"] = c.Id, ["error"] = "not sent: " + (chat.Lines.LastOrDefault()?.Problem ?? "") }); continue; }
                var handled = new HashSet<object>();
                bool done = PumpUntil(() =>
                {
                    foreach (var l in chat.Lines.Skip(from).Where(l => l.Role == "tool" && l.ToolState == "asking" && handled.Add(l)))
                    {
                        events.Add($"{clock.Elapsed.TotalSeconds:F1}s card {l.Tool} ({l.Risk}): {(c.AgreeCards ? "同意" : "不同意")}");
                        chat.Decide(l, c.AgreeCards);
                    }
                    foreach (var t in vm.Chat.Tasks.Where(t => t.State == DuplexScanPDF.Shell.UI.Chat.ChatTaskState.Waiting && handled.Add(t)))
                    {
                        events.Add($"{clock.Elapsed.TotalSeconds:F1}s Leaf Studio window: {(c.AgreeWindow ? "同意" : "不同意")}");
                        vm.Chat.Decide(t, c.AgreeWindow);
                    }
                    return !chat.Answering;
                }, TimeSpan.FromMinutes(8));
                if (!done) { chat.Stop(); events.Add("timeout after 8 minutes: 停止"); PumpUntil(() => !chat.Answering, TimeSpan.FromSeconds(30)); }
                var lines = chat.Lines.Skip(from).ToList();
                results.Add(new JsonObject
                {
                    ["id"] = c.Id, ["aspect"] = c.Aspect, ["prompt"] = c.Prompt, ["seconds"] = Math.Round(clock.Elapsed.TotalSeconds, 1),
                    ["events"] = events,
                    ["lines"] = new JsonArray([.. lines.Select(l => (JsonNode)new JsonObject
                    {
                        ["role"] = l.Role, ["text"] = l.Text, ["thought_chars"] = l.Thought.Length,
                        ["tool"] = l.Tool, ["risk"] = l.Risk, ["state"] = l.ToolState, ["input"] = l.ToolInput, ["output"] = l.ToolOutput,
                    })]),
                    ["status"] = (chat.Lines.LastOrDefault()?.Problem ?? ""),
                });
                Console.WriteLine($"  {clock.Elapsed.TotalSeconds:F0}s, tools: {string.Join(", ", lines.Where(l => l.Role == "tool").Select(l => l.Tool + "/" + l.ToolState))}");
                File.WriteAllText(Path.Combine(evidence, "results.json"), results.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            }
            bool same = before.All(kv => File.Exists(kv.Key) && File.ReadAllBytes(kv.Key).SequenceEqual(kv.Value));
            var notes = new JsonObject
            {
                ["sources_unchanged"] = same,
                ["files_now"] = new JsonArray([.. Directory.GetFileSystemEntries(files, "*", SearchOption.AllDirectories).Select(p => (JsonNode)Path.GetRelativePath(files, p))]),
            };
            File.WriteAllText(Path.Combine(evidence, "after.json"), notes.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            return 0;
        }
        finally { Close(window, vm); }
    }

    /// <summary>The made-up project 期末研究 (two notes, a text file, a picture, a PDF) and 私人日記 (not open to Leaf Chat), in temporary folders.</summary>
    private static (string Leaf, string Files, ProjectId Project, Dictionary<string, byte[]> Before) EvalProject()
    {
        string leaf = NewDir("eval-leaf"), files = NewDir("eval-files");
        File.WriteAllText(Path.Combine(files, "實驗參數.txt"), "WGAN-GP 實驗：學習率 lr = 5e-5，n_critic = 5，梯度懲罰係數 λ = 10，batch size 64。\n");
        using (var f = File.Create(Path.Combine(files, "生成樣本.png"))) ImageIo.EncodePng(RgbaImage.Filled(64, 48, 30, 120, 200), f);
        File.Copy(Path.Combine(_repo, "app", "Shell.Tests", "Samples", "s413b", "s413b-plain.pdf"), Path.Combine(files, "參考論文.pdf"));
        var (s, a, root) = S633Project(leaf, files, "期末研究");
        foreach (string f in Directory.GetFiles(files)) s.RegisterSource(a, root.Id, Path.GetFileName(f));
        var ws = s.Tree(false).Value[0].Workspace.Id;
        s.CreateProject(ws, null, "私人日記");   // not open to Leaf Chat
        s.Notes.Create(a, "WGAN 實驗紀錄", [NoteEditing.Paragraph(null, "這次用 WGAN-GP 訓練局部放電圖譜生成器。學習率 5e-5，n_critic 5。"),
            NoteEditing.Paragraph(null, "結論：WGAN 比原始 GAN 穩定，模式崩潰少，但訓練時間多約 30%。")]);
        s.Notes.Create(a, "會議記錄 12/05", [NoteEditing.Paragraph(null, "討論期末報告分工，下週交初稿。")]);
        s.Dispose();
        var before = Directory.GetFiles(files).ToDictionary(f => f, File.ReadAllBytes);

        return (leaf, files, a, before);
    }

    private static bool PumpUntil(Func<bool> done, TimeSpan limit)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < limit)
        {
            Dispatcher.UIThread.RunJobs();
            if (done()) return true;
            Thread.Sleep(50);
        }
        return false;
    }
}
