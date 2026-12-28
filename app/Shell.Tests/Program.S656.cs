extern alias leafcore;

using System.Text.Json.Nodes;
using DuplexScanPDF.Shell.UI.HomeChat;
using leafcore::Leaf.Contracts;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.56 (user 2026-12-16, 「加進去」): 已將 and 已把 are fixed words too (V8.1's T08 said 「已將…存成成果」 three times, S6.55's eval).</summary>
internal static partial class Program
{
    /// <summary>T586: 已將／已把 said, as S6.55's eval wrote them; not after 沒有／無法／未／不能, not in quotes; on the screen when nothing was done.</summary>
    private static void T586SaidWithJiang()
    {
        foreach (string s in new[]
        {
            "已將《期末報告大綱》重點存成專案成果 **「WGAN_重點摘要.md」**（MIME 類型：`text/markdown`）。",
            "已將《期末報告大綱》改命名為 **《WGAN_重點摘要.md》** 存至「期末研究」成果。",
            "已將重點存為新成果檔 **「WGAN_重點摘要.md」** 到「期末研究」專案。",
            "好的，我已把筆記改好了。",
        })
            True(ChatToolResults.SaysDone(s), "said: " + s);
        foreach (string s in new[] { "沒有已將任何檔案存起來。", "無法已把它改好。", "筆記裡寫著「已將檔案寄出」。", "程式碼 `已把` 是字串。" })
            True(!ChatToolResults.SaysDone(s), "not: " + s);

        string chat = NewDir("s656-claimed");
        var model = new S643Model { Wait = 1 };
        var (window, vm, view) = S642Open(chat, () => new S642Runtime(() => new ChatStart(model, null)));
        var home = vm.HomeChat;
        home.Tools = new S645Tools { Answer = (_, _) => new JsonObject { ["status"] = "succeeded", ["output"] = new JsonObject() } };
        try
        {
            Pump(() => S621Has(view, DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names.Bar));
            S651Ask(home, "把重點存成成果「WGAN_重點摘要.md」", _ => S651None, model, "已將重點存為新成果檔「WGAN_重點摘要.md」。");
            Eq(vm.T("chat.done.claimed") + "\n" + vm.T("chat.done.none"), home.Lines[^1].Done, "已將, nothing done");
        }
        finally { Close(window, vm); }
    }
}
