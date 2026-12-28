namespace DuplexScanPDF.Shell.UI.Components;

// S4.13b: the control names Shell.Tests T114 / T115 / T116 / T117 find and click. Contract by Claude: the
// implementer gives the controls these names and changes the list only with Claude.

/// <summary>文件資訊 (spec 2.1, D174 A).</summary>
public static class DocInfoNames
{
    /// <summary>The ⓘ button in the ①②③ tool capsule (one per page: prefixed by the page's key, e.g.
    /// "collection.DocInfoButton") and in ⑤'s presenting toolbar ("report.DocInfoButton").</summary>
    public const string Button = "DocInfoButton";
    /// <summary>The slide-over panel on ①②③ (over the canvas; the canvas keeps its width).</summary>
    public const string Panel = "DocInfoPanel";
    /// <summary>The panel's lines (one TextBlock per DocInfoText.Lines entry, in order).</summary>
    public const string Lines = "DocInfoLines";
    /// <summary>The four buttons: 註解, 審閱回覆, 表單欄位, 簽章（唯讀）. ⑤'s window has only Review and Form.</summary>
    public const string Annotations = "DocInfoAnnotations", Review = "DocInfoReview", Form = "DocInfoForm", Signatures = "DocInfoSignatures";
    /// <summary>The reason under the greyed buttons when there is no engine, and its 元件… link (scrolls 設定 to the
    /// components card).</summary>
    public const string Reason = "DocInfoReason", ComponentsLink = "DocInfoComponents";
    /// <summary>⑤'s small window.</summary>
    public const string Window = "DocInfoWindow";
    /// <summary>A thumbnail's mark icons: "DocMark.encrypted", "DocMark.signatures", "DocMark.form",
    /// "DocMark.annotations" (DocInfoText.MarkKeys).</summary>
    public const string MarkPrefix = "DocMark.";
}

/// <summary>The components card in 設定 (spec 2.2, D175 A) and the OCR settings (2.3, D176 A).</summary>
public static class ComponentNames
{
    public const string Card = "ComponentsCard";
    /// <summary>One row per ComponentCenter.Keys entry: "Component.engine" …; inside each row the light
    /// ("ComponentLight"), the reason text ("ComponentReason", says 測試中… while the test runs) and the buttons.</summary>
    public const string RowPrefix = "Component.";
    public const string Light = "ComponentLight", Reason = "ComponentReason", Set = "ComponentSet", Test = "ComponentTest", Clear = "ComponentClear";
    /// <summary>清除 asks inside the row first (no system dialog): the question and its two buttons.</summary>
    public const string ClearConfirm = "ComponentClearConfirm", ClearYes = "ComponentClearYes", ClearNo = "ComponentClearNo";
    /// <summary>The OCR language choice (a ComboBox of the 17 presets; the ones Leaf cannot run are greyed with
    /// their reason) and the line that names the missing language packs.</summary>
    public const string OcrPreset = "OcrPreset", OcrMissing = "OcrMissing";
}

/// <summary>Hand-off (spec 2.4, D177 A).</summary>
public static class HandoffNames
{
    /// <summary>The 交給筆記 button of each 最近 PDF (next to HomeRecentOpen and HomeRecentReport).</summary>
    public const string RecentGiveToNotes = "HomeRecentNotes";
    /// <summary>In the test_notes row: 交給 test_notes (picks a PDF), 開啟交接資料夾, and the result line.</summary>
    public const string GiveToTestNotes = "HandoffTestNotes", OpenFolder = "HandoffOpenFolder", Message = "HandoffMessage";
}
