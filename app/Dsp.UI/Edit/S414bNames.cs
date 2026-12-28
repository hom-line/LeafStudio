namespace DuplexScanPDF.Shell.UI.Edit;

// S4.14b: the control names Shell.Tests T124 - T126 find and click. Contract by Claude: the implementer gives the
// controls these names and changes the list only with Claude. Labels are the Tk version's (ShellText "edit.hw.*",
// "edit.region.*", "edit.formula.auto.*"); D187 A: the same places as Tk; D190 A: the board as today's Tk board.
public static class HandwritingNames
{
    /// <summary>③ toolbar: ✍ 手寫文字 (Tk annotation_editor: the b_hand button next to the text tools).</summary>
    public const string Button = "HandwritingButton";
    /// <summary>The 手寫群組 menu's 開啟手寫文字／GlyphSense（V7.9.3）… (Tk _annot_ink_group_menu): opens the board.</summary>
    public const string GroupOpen = "InkGroupHandwriting";

    /// <summary>The board: an overlay inside the window (a LeafFrame like the group text dialog), Tk's layout from top
    /// to bottom. Its close icon and Esc are 取消（不修改 PDF）.</summary>
    public const string Board = "HandwritingBoard", CloseIcon = "HandwritingCloseIcon";

    /// <summary>The 760 x 245 white writing area (a Control drawing the four guides and the ink, crosshair cursor;
    /// pointer press / move / release go to HandwritingBoardViewModel.Press / Move / Release in board fractions).</summary>
    public const string Pad = "HandwritingPad";
    /// <summary>↶ 復原一筆, ↷ 重做一筆, 清除書寫, 四線格 (CheckBox), 防手抖 (CheckBox), the stroke count (TextBlock).</summary>
    public const string Undo = "HandwritingUndo", Redo = "HandwritingRedo", Clear = "HandwritingClear",
        Guides = "HandwritingGuides", Steady = "HandwritingSteady", Count = "HandwritingCount";

    /// <summary>辨識方式 (ComboBox: GlyphSense（自研實驗）, 僅人工校對), 辨識手寫筆跡, the engine note.</summary>
    public const string Engine = "HandwritingEngine", Recognize = "HandwritingRecognize";
    /// <summary>本機記憶已確認的字形 (CheckBox), 清除本機筆跡記憶…, the memory note (TextBlock).</summary>
    public const string Memory = "HandwritingMemory", MemoryClear = "HandwritingMemoryClear", MemoryNote = "HandwritingMemoryNote";
    /// <summary>書寫類型 (ComboBox, HwOptions.Modes order), GlyphSense 辨識範圍 (ComboBox, HwOptions.Scopes order).</summary>
    public const string Mode = "HandwritingMode", Scope = "HandwritingScope";
    /// <summary>The live row's CheckBoxes: 每筆結束後自動更新候選, V7.9.9 多語排序, V7.9.10 結構, GS-0.1 我的手寫模板,
    /// GS-0.4 模仿字形.</summary>
    public const string Live = "HandwritingLive", V799 = "HandwritingV799", V7910 = "HandwritingV7910",
        Gs01 = "HandwritingGs01", Imitated = "HandwritingImitated";
    /// <summary>The status (TextBlock, at most two lines: HandwritingBoardViewModel.StatusShort) and 詳細… (opens the
    /// full status in a small overlay with 關閉: StatusDetail, StatusDetailClose).</summary>
    public const string Status = "HandwritingStatus", Detail = "HandwritingDetail", StatusDetail = "HandwritingStatusDetail",
        StatusDetailClose = "HandwritingStatusDetailClose";

    /// <summary>辨識候選 (ListBox, three rows high; items are HwCandidate.Display, or DisplayEn in English; the candidate
    /// text itself is never translated). Selecting one copies its text into the entry.</summary>
    public const string Candidates = "HandwritingCandidates";
    /// <summary>The entry (TextBox), 插入字級 (ComboBox 10 12 14 16 18 20 24), 以我的標準字體插入 (CheckBox).</summary>
    public const string Entry = "HandwritingEntry", Size = "HandwritingSize", Handfont = "HandwritingHandfont";
    /// <summary>載入測試筆跡…, 匯出測試筆跡…, 加入模仿字…, 詞語預測….</summary>
    public const string Load = "HandwritingLoad", Export = "HandwritingExport", Imitate = "HandwritingImitate", Predict = "HandwritingPredict";
    /// <summary>校正並記憶（不插入 PDF）, 確認插入可編輯文字, 取消（不修改 PDF）.</summary>
    public const string Remember = "HandwritingRemember", Confirm = "HandwritingConfirm", Cancel = "HandwritingCancel";

    /// <summary>Tk's message boxes and simpledialog, as one strip inside the board (above the buttons): the title, the
    /// message, an optional TextBox (加入模仿字), and 是／否 (a question) or 關閉 (a notice). Nothing else in the board
    /// can be clicked while it shows.</summary>
    public const string Ask = "HandwritingAsk", AskTitle = "HandwritingAskTitle", AskText = "HandwritingAskText",
        AskInput = "HandwritingAskInput", AskYes = "HandwritingAskYes", AskNo = "HandwritingAskNo", AskClose = "HandwritingAskClose";

    /// <summary>詞語預測's list (an overlay in the board): the note, the ListBox (double-click or 選用詞句 takes it),
    /// 選用詞句, 清除詞語記憶… (asks first), 取消.</summary>
    public const string Phrases = "HandwritingPhrases", PhraseList = "HandwritingPhraseList", PhraseUse = "HandwritingPhraseUse",
        PhraseClear = "HandwritingPhraseClear", PhraseCancel = "HandwritingPhraseCancel";
}

public static class RegionNames
{
    /// <summary>The canvas context menu, shown after a marquee drag (EditViewModel.MarqueeArea not null), Tk's
    /// _annot_region_context: the header (disabled: 框選範圍｜n 個物件、0 個 OCR 框), 建立可編輯文字（手寫文字需自行
    /// 校對）, 局部 OCR 辨識（需有 OCR 引擎）…. Items exist from the start; RefreshSmartInkMenus sets them.</summary>
    public const string Header = "RegionHeader", Text = "RegionText", Ocr = "RegionOcr";
    /// <summary>While the region OCR runs: a strip on the page area with the message and 取消辨識.</summary>
    public const string Busy = "RegionBusy", BusyCancel = "RegionBusyCancel";
    /// <summary>The failure notice (title 局部文字辨識, the reason, 關閉).</summary>
    public const string Failed = "RegionFailed", FailedText = "RegionFailedText", FailedClose = "RegionFailedClose";
}

public static class FormulaAutoNames
{
    /// <summary>公式 ▸ 自動辨識… (before 手動輸入…) in the canvas menu's 筆跡校準 ▸ submenu, and the group menu's
    /// 送入公式確認 (S4.14a GroupFormula) now opens the automatic dialog, as Tk.</summary>
    public const string MenuItem = "SmartFormulaAuto";
    /// <summary>In the formula dialog (automatic mode only): the two engine RadioButtons (AI 模型（RapidLaTeXOCR）,
    /// disabled with the reason "edit.formula.auto.ai_missing" when the service has no rapid_latex_ocr, D186; 舊版
    /// Tesseract), the status line, 重新辨識, 加強對比重試, 採用最新候選.</summary>
    public const string Ai = "FormulaAutoAi", Legacy = "FormulaAutoLegacy", Status = "FormulaAutoStatus",
        Retry = "FormulaAutoRetry", Contrast = "FormulaAutoContrast", Take = "FormulaAutoTake";
}
