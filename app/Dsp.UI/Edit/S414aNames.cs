namespace DuplexScanPDF.Shell.UI.Edit;

// S4.14a: the control names Shell.Tests T120 / T121 find and click. Contract by Claude: the implementer gives the
// controls these names and changes the list only with Claude. Labels are the Tk version's (ShellText keys in the
// dispatch); D187 A: the same places as Tk.
public static class SmartInkNames
{
    /// <summary>The brush menu's check items (EditPage's brush area, next to the existing brush controls): 智慧長按校準,
    /// 智慧直線水平／垂直吸附, 吸附初次校準線, 連續筆畫智慧分組.</summary>
    public const string Hold = "SmartHold", AxisSnap = "SmartAxisSnap", ReferenceSnap = "SmartReferenceSnap", AutoGroup = "SmartAutoGroup";
    /// <summary>筆畫間隔（毫秒） (a NumericUpDown 300..5000, step 100).</summary>
    public const string Pause = "SmartGroupPause";

    /// <summary>The toolbar's 筆畫分組 ▾ button and its menu items (Tk _annot_ink_group_menu, in that order).</summary>
    public const string GroupButton = "InkGroupButton";
    public const string GroupHeader = "InkGroupHeader", GroupSelect = "InkGroupSelect", GroupPrevious = "InkGroupPrevious",
        GroupNext = "InkGroupNext", GroupText = "InkGroupText", GroupFormula = "InkGroupFormula", GroupMerge = "InkGroupMerge",
        GroupSplitAt = "InkGroupSplitAt", GroupSplitAll = "InkGroupSplitAll", GroupAuto = "InkGroupAuto";

    /// <summary>The toolbar's ▧ 框選 toggle (a ToggleButton bound to EditViewModel.MarqueeMode; no flyout).</summary>
    public const string Marquee = "SmartMarquee";
    /// <summary>The canvas context menu's 筆跡校準 ▸ submenu, shown when ink is selected: "Calibrate." + kind items,
    /// InkCalibration.StrokeKinds when one ink object is selected (Tk's stroke menu, its labels) and SelectionKinds when
    /// several are (Tk's marquee menu); then its 公式 ▸ 手動輸入… item. Items exist from the start (names fixed);
    /// EditPage.RefreshSmartInkMenus sets which are visible and enabled, and runs when a menu opens.</summary>
    public const string Calibrate = "SmartCalibrate", CalibratePrefix = "Calibrate.", FormulaManual = "SmartFormulaManual";
    /// <summary>A stroke's context menu: 選取所屬筆跡群組, 筆跡群組 → 可編輯文字….</summary>
    public const string StrokeGroupSelect = "StrokeGroupSelect", StrokeGroupText = "StrokeGroupText";
    /// <summary>A formula object's context menu: 編輯公式….</summary>
    public const string FormulaEdit = "FormulaEdit";

    /// <summary>The group → text dialog (an overlay inside the window, like EditPage's text dialog): the stroke
    /// preview (an Image of InkGroups.Preview at 440 x 170), the entry, 以文字取代原筆跡 (off), 確認建立文字, 取消.</summary>
    public const string TextDialog = "GroupTextDialog", TextPreview = "GroupTextPreview", TextEntry = "GroupTextEntry",
        TextReplace = "GroupTextReplace", TextConfirm = "GroupTextConfirm", TextCancel = "GroupTextCancel";

    /// <summary>The split dialog: the count (NumericUpDown 1 .. n-1, default n/2), the two previews (205 x 108), 確認, 取消.</summary>
    public const string SplitDialog = "GroupSplitDialog", SplitCount = "GroupSplitCount", SplitBefore = "GroupSplitBefore",
        SplitAfter = "GroupSplitAfter", SplitConfirm = "GroupSplitConfirm", SplitCancel = "GroupSplitCancel";

    /// <summary>The formula dialog (manual): the entry, the live preview (FormulaOps.Layout drawn), 分數快速修正 (two
    /// entries for top and bottom and 套用), the error line, 確認公式, 取消（保留原筆跡）.</summary>
    public const string FormulaDialog = "FormulaDialog", FormulaEntry = "FormulaEntry", FormulaPreview = "FormulaPreview",
        FractionTop = "FormulaFractionTop", FractionBottom = "FormulaFractionBottom", FractionApply = "FormulaFractionApply",
        FormulaError = "FormulaError", FormulaConfirm = "FormulaConfirm", FormulaCancel = "FormulaCancel";

    /// <summary>On the canvas: the hold preview layer, the dashed group box and the axis hint (a TextBlock: 水平 0° …).</summary>
    public const string HoldPreview = "SmartHoldPreview", GroupHighlight = "InkGroupHighlight", AxisHint = "SmartAxisHint";
}
