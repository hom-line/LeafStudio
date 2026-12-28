namespace DuplexScanPDF.Dsp;

/// <summary>One of the five DuplexScanPDF modes, as modes_core.MODES (Chinese) and i18n_en.EN (English).
/// Shell.Tests T2 / T3 compare this list with a snapshot the Python side writes (tools/export_modes_snapshot.py).
/// <see cref="ShellOnly"/>: a mode only the new shell has (S4.8a R-D3: ⑥ restore), not in the Tk version.
/// <see cref="ShellPreview"/>: the mode's page in the new shell is not manually accepted yet (D71: ① collection until
/// M7 passed; D74: ② repair until M8 passed; both on 2026-11-17; ③ edit passed M9 before it was merged (D80, 2026-11-18); none now), so the shell shows the preview badge although the Tk mode itself is "ready" (Status stays as in Tk).
/// <see cref="ShellAccepted"/>: the opposite case: the Tk mode is a preview (Status stays as in Tk), but the new shell's
/// page passed its manual acceptance, so the shell shows no badge (④ translate: M20 passed, user decision A, 2026-11-20;
/// ⑤ report: M21 passed, D165 A, 2026-11-20).</summary>
public sealed record ShellMode(string Id, string Title, string Detail, string Symbol, string Status, string TitleEn, string DetailEn,
    bool ShellOnly = false, bool ShellPreview = false, bool ShellAccepted = false)
{
    public bool IsPreview => Status == ModeCatalog.Preview && !ShellAccepted || ShellPreview;
    // S6.58: another language's words are "mode.<id>.title" / "mode.<id>.detail" in its file, else English
    public string TitleFor(string lang) => lang == ShellText.Zh ? Title : ModeCatalog.Own(lang, "mode." + Id + ".title") ?? TitleEn;
    public string DetailFor(string lang) => lang == ShellText.Zh ? Detail : ModeCatalog.Own(lang, "mode." + Id + ".detail") ?? DetailEn;
}

public static class ModeCatalog
{
    public const string Ready = "ready", Preview = "preview";
    public const string PreviewLabel = "預覽版", PreviewLabelEn = "Preview";

    public static readonly IReadOnlyList<ShellMode> Modes =
    [
        new("collection", "合集轉 PDF", "合併圖片／PDF、重新排序與辨識文字", "▤", Ready,
            "Collection → PDF", "Merge images / PDFs, reorder and recognize text"),
        new("repair", "補缺與編輯", "插入缺頁、拖曳頁序、加入圖片與圖形", "✚", Ready,
            "Fill gaps and edit", "Insert missing pages, drag the page order, add images and shapes"),
        new("edit", "內容編輯", "旋轉／鏡像頁面、畫筆、馬賽克與文字修訂", "✎", Ready,
            "Content editing", "Rotate / mirror pages, pen, mosaic and text corrections"),
        new("translate", "全文翻譯", "逐頁原文對照譯文，匯出雙語工作稿（不改原 PDF）", "文", Preview,
            "Full-text translation", "Original and translation page by page; export a bilingual draft (the PDF is not changed)", ShellAccepted: true),
        new("report", "報告／書寫", "全螢幕講解與暫時畫筆（不寫入 PDF）", "✒", Preview,
            "Report / writing", "Full-screen presenting with a temporary pen (not written into the PDF)", ShellAccepted: true),
    ];

    /// <summary>S4.8a: modes the Tk version does not have (checked on their own by T2 / T3).
    /// D66: restore was a preview until the manual acceptance M6 passed (2026-11-17).</summary>
    public static readonly IReadOnlyList<ShellMode> ShellOnlyModes =
    [
        new("restore", "修復調整", "照片轉正、一次框出多份文件、修復光線與陰影", "⊞", Ready,
            "Restore and adjust", "Straighten photos, find several documents at once, fix light and shadows", ShellOnly: true),
    ];

    /// <summary>What the navigation bar and the home page show: the five Tk modes, then the shell-only ones.</summary>
    public static readonly IReadOnlyList<ShellMode> All = [.. Modes, .. ShellOnlyModes];

    public static string PreviewLabelFor(string lang) => lang == ShellText.Zh ? PreviewLabel : Own(lang, "mode.preview") ?? PreviewLabelEn;

    /// <summary>S6.58: the mode texts by key, as <c>tools\s658_export_texts</c> writes them for translating.</summary>
    public static IEnumerable<(string Key, string Zh, string En)> Texts() =>
        All.SelectMany(m => new[] { ("mode." + m.Id + ".title", m.Title, m.TitleEn), ("mode." + m.Id + ".detail", m.Detail, m.DetailEn) })
            .Append(("mode.preview", PreviewLabel, PreviewLabelEn));

    internal static string? Own(string lang, string key) =>
        lang != ShellText.En && UiLanguages.Section(lang, "shell").TryGetValue(key, out string? s) ? s : null;
}
