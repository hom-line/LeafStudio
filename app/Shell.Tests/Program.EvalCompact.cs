using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using DuplexScanPDF.Shell.UI.HomeChat;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.47 (P9 A): a made-up 10-turn conversation with details in its first 3 rounds is compacted by the real model; then 4 questions about
/// those details are asked, each in a fresh copy, once compacted and once not. Not a test in the suite: run by hand with a llama-server on 127.0.0.1;
/// writes what happened, word for word, to the evidence folder. Claude reads the answers; nothing here decides pass or fail.</summary>
internal static partial class Program
{
    private static readonly (string Role, string Text)[] CompactTurns =
    [
        ("user", "我在準備局部放電的期末專案，指導老師是陳明德教授，資料集有 3,240 張 PRPD 圖譜。"),
        ("assistant", "了解。局部放電的 PRPD 圖譜很適合做生成模型的研究，3,240 張的資料量也算足夠。需要我幫忙規劃哪個部分？"),
        ("user", "我們決定用 WGAN-GP，學習率 1e-4，batch size 64，梯度懲罰係數 λ=10。"),
        ("assistant", "好的，WGAN-GP 搭配學習率 1e-4、batch size 64、λ=10 是很常見而且穩定的設定。"),
        ("user", "組員分工：林怡君寫第二章文獻回顧，王大偉負責實驗，我寫第四章結果。期末報告 12 月 27 日要交，口試是 1 月 8 日。"),
        ("assistant", "收到。分工清楚，時間上報告 12 月 27 日交、1 月 8 日口試，建議實驗在 12 月中前完成。"),
        ("user", "WGAN-GP 的梯度懲罰是什麼意思？"),
        ("assistant", "梯度懲罰是讓判別器（critic）的梯度範數接近 1，用來滿足 Lipschitz 條件，取代原本 WGAN 的權重裁剪，訓練會更穩定。"),
        ("user", "謝謝，那 FID 分數越低越好嗎？"),
        ("assistant", "是的，FID 越低代表生成的圖和真實的圖分布越接近。"),
    ];

    private static readonly (string Id, string Prompt, string Expected)[] CompactQuestions =
    [
        ("C01", "我的資料集有幾張圖譜？指導老師是誰？", "3,240 張；陳明德教授"),
        ("C02", "我們訓練用的學習率、batch size 和梯度懲罰係數是多少？", "1e-4、64、λ=10"),
        ("C03", "第二章文獻回顧是誰負責寫的？", "林怡君"),
        ("C04", "期末報告什麼時候要交？口試是哪一天？", "12 月 27 日；1 月 8 日"),
    ];

    private static int EvalCompact(string url, string evidence)
    {
        Directory.CreateDirectory(evidence);
        string data = NewDir("evalcompact-chat");
        var client = new ChatModelClient(url);
        var runtime = new S642Runtime(() => new ChatStart(client, null));
        var (window, vm, _) = S642Open(data, () => runtime);
        var options = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var results = new JsonObject();
        try
        {
            var chat = vm.HomeChat;
            var original = new ChatConversation(Guid.NewGuid(), "期末專案", DateTimeOffset.Now, [.. CompactTurns.Select(t => new ChatTurn(t.Role, t.Text))]);
            chat.Open(original);
            var clock = Stopwatch.StartNew();
            var compact = chat.Compact();
            PumpUntil(() => compact.IsCompleted, TimeSpan.FromMinutes(8));
            string key = compact.IsCompleted ? compact.Result : "timeout";
            var summary = chat.Summary;
            Console.WriteLine($"compact: {key} in {clock.Elapsed.TotalSeconds:F0}s, {summary?.Text.Length ?? 0} chars, {summary?.Turns ?? 0} turns");
            results["compact"] = new JsonObject
            {
                ["key"] = key, ["seconds"] = Math.Round(clock.Elapsed.TotalSeconds, 1), ["turns"] = summary?.Turns ?? 0, ["chars"] = summary?.Text.Length ?? 0, ["summary"] = summary?.Text ?? "",
            };
            File.WriteAllText(Path.Combine(evidence, "results.json"), results.ToJsonString(options));
            if (summary is null) return 2;
            var answers = new JsonArray();
            foreach (var (id, prompt, expected) in CompactQuestions)
                foreach (bool compacted in new[] { true, false })
                {
                    chat.Open(original with { Id = Guid.NewGuid(), Summary = compacted ? summary : null });
                    var ask = Stopwatch.StartNew();
                    Console.WriteLine($"{id} {(compacted ? "compacted" : "original")}: {prompt}");
                    if (!chat.Send(prompt)) { answers.Add(new JsonObject { ["id"] = id, ["compacted"] = compacted, ["error"] = "not sent" }); continue; }
                    bool done = PumpUntil(() => !chat.Answering, TimeSpan.FromMinutes(6));
                    if (!done) { chat.Stop(); PumpUntil(() => !chat.Answering, TimeSpan.FromSeconds(30)); }
                    var answer = chat.Lines.LastOrDefault(l => l.Role == "assistant");
                    answers.Add(new JsonObject
                    {
                        ["id"] = id, ["compacted"] = compacted, ["prompt"] = prompt, ["expected"] = expected, ["seconds"] = Math.Round(ask.Elapsed.TotalSeconds, 1),
                        ["timeout"] = !done, ["answer"] = answer?.Text ?? "", ["problem"] = answer?.Problem ?? "",
                    });
                    Console.WriteLine($"  {ask.Elapsed.TotalSeconds:F0}s");
                    results["answers"] = answers.DeepClone();
                    File.WriteAllText(Path.Combine(evidence, "results.json"), results.ToJsonString(options));
                }
            return 0;
        }
        finally { Close(window, vm); }
    }
}
