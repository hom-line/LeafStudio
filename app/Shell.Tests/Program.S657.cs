extern alias leafcore;

using System.Text.Json.Nodes;
using DuplexScanPDF.Shell.UI.HomeChat;
using leafcore::Leaf.Contracts;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.57 (spec _handoff/S6_57_MADE_UP_NAMES_SPEC_zh_TW.md, U1-U5 A): names and ids Leaf Studio did not find; fewer false 說做了; ~~~ and >
/// quotes keep calls written as text; translate_status says how to find the project id.</summary>
internal static partial class Program
{
    /// <summary>T587 (U1 A): file names in 「」《》`**, 《》 names and ids that no tool answer nor the user has: listed (at most 3), on the screen, never
    /// sent to a model; the user's own names, what the tools found, other words and Leaf Chat without tools: nothing.</summary>
    private static void T587NotFound()
    {
        const string heard = "{\"projects\":[{\"id\":\"01A27C2D-FCDD-72A6-9098-1FBD189DFC3F\",\"name\":\"期末研究\"}],\"items\":[{\"name\":\"WGAN 實驗紀錄\"},{\"name\":\"參考論文.pdf\"}]}";
        Eq("實驗數據_20231026.xlsx|背景資料_摘要.pdf|概念草稿", string.Join("|", ChatToolResults.NotFound(
            "內容有：`實驗數據_20231026.xlsx`、**背景資料_摘要.pdf**、《概念草稿》、《WGAN實驗紀錄》、「參考論文.pdf」，id 01b22222-2d9c-4d8c-9c2e-5a1b22222222。", heard)), "three, in order");
        Eq("01b22222-2d9c-4d8c-9c2e-5a1b22222222", string.Join("|", ChatToolResults.NotFound("專案 ID 為 `01b22222-2d9c-4d8c-9c2e-5a1b22222222`，期末研究 01a27c2d-fcdd-72a6-9098-1fbd189dfc3f。", heard)), "ids, any case");
        Eq("", string.Join("|", ChatToolResults.NotFound("「期末研究」裡的《WGAN 實驗紀錄》和 `note_export`、**重點**。", heard)), "found names and other words");
        Eq("a.pdf", string.Join("|", ChatToolResults.NotFound("「a.pdf」和 `a.pdf`、《a.pdf》", heard)), "once");
        Eq("", string.Join("|", ChatToolResults.NotFound("", heard)), "no answer");
        // agy #7: a file name after words or a number is the name; an extension alone is none; a bold sentence does not hide a 「」 inside it
        Eq("", string.Join("|", ChatToolResults.NotFound("**1. 參考論文.pdf**、**來源：參考論文.pdf**；支援「.pdf」、`.docx`、**.xlsx**。", heard)), "words before, extensions alone");
        Eq("x.xlsx", string.Join("|", ChatToolResults.NotFound("**已讀取「x.xlsx」的內容**", heard)), "inside bold");
        // agy #9: data.pdf does not make a.pdf found; 《》 names once however spaced
        Eq("a.pdf", string.Join("|", ChatToolResults.NotFound("「a.pdf」", "{\"name\":\"data.pdf\"}")), "a whole name");
        Eq("概念 草稿", string.Join("|", ChatToolResults.NotFound("《概念 草稿》和《概念草稿》", heard)), "once");
        // eval S6.57 (run 3 T15): a Markdown escape is the mark itself; a name still not found is shown without the backslash
        Eq("", string.Join("|", ChatToolResults.NotFound("保存為「生成樣本\\_去背.png」", "{\"fileName\":\"生成樣本_去背.png\"}")), "\\_ is _");
        Eq("新_圖.png", string.Join("|", ChatToolResults.NotFound("保存為「新\\_圖.png」", "{\"fileName\":\"舊_圖.png\"}")), "shown without \\");
        // agy #3: the words as they are, not as JSON escapes them (and a note as blocks inside a string)
        var words = new System.Text.StringBuilder();
        ChatToolResults.Words(JsonNode.Parse("{\"name\":\"關於 \\\"WGAN\\\" 實驗\",\"content\":\"{\\\"text\\\":\\\"\\\\u8CB3\\\\u6A23.png\\\"}\"}"), words);
        Eq("", string.Join("|", ChatToolResults.NotFound("《關於 \"WGAN\" 實驗》和「貳樣.png」", words.ToString())), "unescaped: " + words);

        string chat = NewDir("s657-notfound");
        var model = new S643Model { Wait = 1 };
        var (window, vm, view) = S642Open(chat, () => new S642Runtime(() => new ChatStart(model, null)));
        var home = vm.HomeChat;
        var tools = new S645Tools
        {
            Answer = (action, _) => new JsonObject
            {
                ["status"] = "succeeded", ["summary"] = "ok",
                ["output"] = action == "project.list" ? new JsonObject { ["projects"] = new JsonArray(new JsonObject { ["id"] = S645Project.ToString("D"), ["name"] = "期末報告" }) } : new JsonObject(),
            },
        };
        home.Tools = tools;
        try
        {
            Pump(() => S621Has(view, DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names.Bar));
            string T(string key) => vm.T(key);
            string Said(params string[] names) => string.Format(T("chat.done.notfound"), string.Join(T("chat.done.notfound.and"), names.Select(n => string.Format(T("chat.done.notfound.name"), n))));

            // made up after a look-up
            S651Ask(home, "列出專案的內容", c => c == 1 ? new(("project_list", "{}")) : S651None, model, "「期末報告」裡有《概念草稿》和「實驗數據.xlsx」。");
            True(home.Lines[^1].Done.StartsWith(Said("概念草稿", "實驗數據.xlsx") + "\n", StringComparison.Ordinal), "made up: " + home.Lines[^1].Done);
            // no tool called (T08): an id nothing gave
            S651Ask(home, "存成成果", _ => S651None, model, "專案 ID 為 `01b22222-2d9c-4d8c-9c2e-5a1b22222222`。");
            True(home.Lines[^1].Done.Contains(Said("01b22222-2d9c-4d8c-9c2e-5a1b22222222"), StringComparison.Ordinal), "an id: " + home.Lines[^1].Done);
            // the user's own name, and the project id a tool gave earlier in this conversation
            S651Ask(home, "把重點存成「WGAN_重點摘要.md」", _ => S651None, model, "要存成「WGAN_重點摘要.md」嗎？專案 id " + S645Project.ToString("D") + "。");
            True(!home.Lines[^1].Done.Contains(T("chat.done.notfound").Split('{')[0], StringComparison.Ordinal), "the user's and the tools': " + home.Lines[^1].Done);
            // agy #10: on the screen
            S651Ask(home, "列出專案的內容", c => c == 1 ? new(("project_list", "{}")) : S651None, model, "有「實驗數據.xlsx」。");
            Pump(() => S621Has(view, DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names.Done(home.Lines.Count - 1)));
            True(Named<Avalonia.Controls.TextBlock>(view, DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names.Done(home.Lines.Count - 1)).Text!.StartsWith(Said("實驗數據.xlsx"), StringComparison.Ordinal), "on the screen");
            // agy #1: a call that failed does not make its own input found
            var answer = tools.Answer;
            tools.Answer = (action, input) => action == "note.read" ? new JsonObject { ["status"] = "denied", ["error"] = new JsonObject { ["code"] = LeafErrors.RegistryNotFound.Code, ["detail"] = "note" } } : answer(action, input);
            S651Ask(home, "讀筆記", c => c == 1 ? new(("note_read", "{\"projectId\":\"" + S645Project.ToString("D") + "\",\"noteId\":\"01b22222-2d9c-4d8c-9c2e-5a1b33333333\"}")) : S651None, model, "筆記 01b22222-2d9c-4d8c-9c2e-5a1b33333333 讀不到。");
            True(home.Lines[^1].Done.Contains(Said("01b22222-2d9c-4d8c-9c2e-5a1b33333333"), StringComparison.Ordinal), "a failed call's input: " + home.Lines[^1].Done);
            tools.Answer = answer;
            // never sent to the model
            S651Ask(home, "接著", _ => S651None, model);
            True(!ChatModelClient.Request(model.Asks[0]).ToJsonString(ChatToolResults.Plain).Contains("Leaf Studio 沒有查到", StringComparison.Ordinal), "never sent");
            // Leaf Chat without tools: nothing
            tools.Ready = false;
            S651Ask(home, "推薦一本書", _ => S651None, model, "推薦《概念草稿》。");
            True(!home.Lines[^1].Done.Contains("概念草稿", StringComparison.Ordinal), "no tools: " + home.Lines[^1].Done);
        }
        finally { Close(window, vm); }
    }

    /// <summary>T588 (U2, U3 A): a clause that asks or supposes does not say done; ~~~ blocks and > quotes keep a call written as text.</summary>
    private static void T588AsksAndFences()
    {
        foreach (string s in new[] { "請先確認筆記內容已儲存或稍後再試。", "已取消新增「舊資料」資料夾的請求。", "如果已存好就告訴我。", "若已完成就告訴我。", "確認已建立後再看。" })
            True(!ChatToolResults.SaysDone(s), "asks: " + s);
        foreach (string s in new[] { "已存成新成果，等你決定。", "已建立草稿。請到專案頁看。", "已將重點存成成果，你可以撤銷。" })
            True(ChatToolResults.SaysDone(s), "said: " + s);
        // agy #2: quoted words end no clause and are not read (a file name's ".", a 「請」 in a name)
        foreach (string s in new[] { "請確認「WGAN_重點摘要.md」已儲存。", "如果「期末報告」已建立就告訴我。", "已取消新增「舊資料.txt」的請求。" })
            True(!ChatToolResults.SaysDone(s), "asks, with quotes: " + s);
        foreach (string s in new[] { "已建立筆記「請假單草稿」。", "已存成「確認清單.md」。" })
            True(ChatToolResults.SaysDone(s), "said, a quoted 請: " + s);

        const string call = "<tool_call>{\"name\":\"project_list\",\"arguments\":{}}</tool_call>";
        Eq("答案", ChatToolResults.WithoutCalls("答案\n" + call), "a call: cut");
        Eq("例子：\n~~~\n" + call + "\n~~~", ChatToolResults.WithoutCalls("例子：\n~~~\n" + call + "\n~~~"), "~~~: kept");
        Eq("例子：\n```\n" + call + "\n```", ChatToolResults.WithoutCalls("例子：\n```\n" + call + "\n```"), "```: kept");
        Eq("引用：\n> " + call, ChatToolResults.WithoutCalls("引用：\n> " + call), "> quote: kept");
        Eq("例子：\n~~~\nx\n~~~", ChatToolResults.WithoutCalls("例子：\n~~~\nx\n~~~\n" + call), "after a closed ~~~: cut");
        Eq("> 引用\n答案", ChatToolResults.WithoutCalls("> 引用\n答案\n" + call), "after a quote: cut");
        // agy #8: one kind of fence at a time; four marks close only with four or more
        Eq("```markdown\n~~~\n```", ChatToolResults.WithoutCalls("```markdown\n~~~\n```\n" + call), "~~~ inside ```: words");
        Eq("````markdown\n```\n" + call + "\n```\n````", ChatToolResults.WithoutCalls("````markdown\n```\n" + call + "\n```\n````"), "```` holds ```");
    }

    /// <summary>T589 (U4 A): translate_status tells the model to find the project id with project_list; the other tools' words as before.</summary>
    private static void T589StatusHint()
    {
        string words = ChatToolCatalog.Tools(["translate.status"]).ToJsonString(ChatToolResults.Plain);
        True(words.Contains("查 ④ 翻譯的進度。沒有打開專案時，先用 project_list 查到專案 id 再填 projectId。", StringComparison.Ordinal), words);
        string prepare = ChatToolCatalog.Tools(["translate.prepare"]).ToJsonString(ChatToolResults.Plain);
        True(prepare.Contains("打開 ④ 翻譯並載入一個 PDF 或圖片來源（不會自動開始翻譯）。", StringComparison.Ordinal) && !prepare.Contains("project_list 查到專案 id", StringComparison.Ordinal), prepare);
    }
}
