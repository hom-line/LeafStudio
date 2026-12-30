using System.Globalization;
namespace DuplexScanPDF.Dsp;

/// <summary>One third-party component of the 授權與第三方元件 tab: name, licence, what it is used for.</summary>
public sealed record ThirdPartyItem(string Name, string Licence, string Use, string NameEn, string LicenceEn, string UseEn);

/// <summary>S4.13a (spec 2.5, 2.6, 2.8, 2.9): the texts of the help page, the feedback window, the support prompt
/// and the first-launch notice. The Tk texts (community_ui.py) and their English (i18n_en.py, through tr) are copied
/// exactly: T110 compares them with tools/s413_reference.py. The Leaf entries (<see cref="LeafReleaseNotes"/>,
/// <see cref="ThirdParty"/>, D170 A) are Claude's. Contract by Claude; the bodies marked so are the implementing
/// branch's.</summary>
public static class AppInfo
{
    /// <summary>The product version and build shown on the version tab and in diagnostics (the Tk version's
    /// APP_VERSION and APP_BUILD of this release).</summary>
    public const string ProductVersion = "V1.0.0";
    public const int Build = 1000000;

    /// <summary>V1.0.0 (R7 A): Leaf Studio's author and the author of the Leaf Chat model (Leaf-S1), shown on the version tab.</summary>
    public const string Author = "hom-line";
    public const string ModelAuthor = "YuYu2247";
    public const string ModelPage = "https://huggingface.co/YuYu2247/Leaf-S1-2B";

    /// <summary>V1.0.0 (D1-D4 A; the user's links 2026-12-30): the support (打賞) pages, each opened only when its 打開 is pressed on
    /// 設定 → 關於's confirm card. Nothing is sent: the browser only opens the address.</summary>
    public static readonly IReadOnlyList<(string Name, string Url)> DonateLinks =
    [
        ("Ko-fi", "https://ko-fi.com/homline"),
        ("NOWPayments", "https://nowpayments.io/donation/homline"),
    ];

    /// <summary>V1.0.0 (R9 A): where 自動更新 looks for the version list unless the person typed another address.</summary>
    public const string UpdateUrl = "https://github.com/hom-line/LeafStudio/releases/latest/download/updates.json";

    /// <summary>S6.83p (U4 A): the release key the version list's signature is checked with (SubjectPublicKeyInfo of an ECDSA P-256
    /// key, Base64). Empty until the person makes their release key (its private half never in this repository): nothing is
    /// downloaded until then.</summary>
    // V1.0.0 (R9 A): the person's release key, made 2026-12-28 (its private half is theirs only, never in this repository)
    public const string UpdatePublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEgMpMZDnTzfkzc/8NorUBqOUvNAnJpugigwM30/P9tBzupL3cpHIRrGONABCLDEyA9FRKiK/Sj7EhkkVzolfY2Q==";

    /// <summary>Leaf's own release notes, shown above the Tk version's (newest first). Claude's text.</summary>
    public static IReadOnlyList<(string Version, IReadOnlyList<string> Items)> LeafReleaseNotes(bool english) =>
        Paired(LeafNotes(false), LeafNotes(true)).Select(n => (ShellText.Pick(english, n.Version), (IReadOnlyList<string>)n.Items.Select(i => ShellText.Pick(english, i)).ToList())).ToList();

    /// <summary>S6.59: Chinese and English release notes side by side, version by version and item by item.</summary>
    private static IEnumerable<((string Zh, string En) Version, (string Zh, string En)[] Items)> Paired(
        IReadOnlyList<(string Version, IReadOnlyList<string> Items)> zh, IReadOnlyList<(string Version, IReadOnlyList<string> Items)> en) =>
        zh.Zip(en, (z, e) => ((z.Version, e.Version), z.Items.Zip(e.Items, (a, b) => (a, b)).ToArray()));

    private static IReadOnlyList<(string Version, IReadOnlyList<string> Items)> LeafNotes(bool english) => english
        ? [("V1.0.0", ["V1.0.0 released."])]
        : [("V1.0.0", ["V1.0.0 上線。"])];

    /// <summary>community_ui.RELEASE_NOTES (newest first), each item in the interface language.</summary>
    public static IReadOnlyList<(string Version, IReadOnlyList<string> Items)> ReleaseNotes(bool english) =>
        TkTexts.ReleaseNotes.Select(n => (n.Version, (IReadOnlyList<string>)n.Zh.Zip(n.En, (z, e) => ShellText.Pick(english, z, e)).ToList())).ToList();

    /// <summary>community_ui.USAGE_NOTICE, in the interface language (the text the notice version stands for; not
    /// changed here, D171 A).</summary>
    /// <summary>V1.0.0 (R2 A, the user 2026-12-28 「全部照這樣修」): the notice of the released program (MIT, the private engine).</summary>
    public static string UsageNotice(bool english) => ShellText.Pick(english, UsageNoticeZh, UsageNoticeEn);

    /// <summary>The Tk version's notice (the draft), kept as it was for T110's comparison with the frozen Tk answers; no longer shown.</summary>
    public static string TkUsageNotice(bool english) => ShellText.Pick(english, TkTexts.UsageNoticeZh, TkTexts.UsageNoticeEn);

    public const string UsageNoticeZh = "Leaf Studio　使用須知與授權聲明\n\n一、Leaf Studio 免費分享。Leaf Studio 自己的程式碼以 MIT 授權開放原始碼，放在 https://github.com/hom-line/LeafStudio。\n二、PDF 引擎 DspEngine 不開放原始碼，只隨發行版一起提供。第三方元件各有自己的授權，列在說明頁的「授權與第三方元件」和程式資料夾的 licenses 資料夾。Leaf Chat 的模型 Leaf-S1 由 YuYu2247 製作，授權請看模型頁面。\n三、只有 GitHub 上 hom-line/LeafStudio 發布的版本是官方版本。第三方自行修改、重新打包或收費，不代表作者背書。請警惕假冒官方收費、釣魚網站或要求交出帳號密碼的行為。\n四、MIT 授權允許他人在條款內修改、轉發甚至商業使用；第三方行為的責任依授權條款及適用法律判斷。\n五、OCR、翻譯、影像修補與 PDF 編輯可能出現誤差。重要文件應保留原始檔，重新檢查匯出結果；馬賽克與視覺覆蓋不能當成安全的敏感資料遮蔽。\n六、文件預設在這台電腦上處理。只有你自己按下時才會上網，例如下載模型或使用雲端模型；自動更新和帳號同步要你打開並同意後才會在背景進行。意見回饋只能由你自己儲存或複製，不會自動傳送文件、OCR 文字、使用紀錄或其他私人資料。\n七、在右側「說明」頁的「授權與第三方元件」可隨時再次閱讀本內容。\n\n若您同意上述使用須知，請勾選後選擇「同意並開始」；拒絕則結束程式。\n";
    public const string UsageNoticeEn = "Leaf Studio   Terms of use and licence notice\n\n1. Leaf Studio is shared for free. Leaf Studio's own code is open source under the MIT licence, at https://github.com/hom-line/LeafStudio.\n2. The PDF engine DspEngine is not open source; it comes only with the released program. Third-party components have their own licences, listed under \"Licences and third-party components\" on the help page and in the licenses folder of the program folder. Leaf Chat's model Leaf-S1 is made by YuYu2247; see the model page for its licence.\n3. Only the versions released at hom-line/LeafStudio on GitHub are official. Third parties who modify, repackage or charge for it are not endorsed by the author. Beware of fake official charges, phishing sites, or anyone asking for your account or password.\n4. The MIT licence allows others to modify, redistribute and even sell it within its terms; responsibility for third-party actions follows the licence terms and applicable law.\n5. OCR, translation, image repair and PDF editing can make mistakes. Keep the originals of important documents and check the exported result again; mosaics and visual covers are not a secure way to hide sensitive data.\n6. Documents are processed on this computer by default. Leaf goes online only when you press for it, for example to download a model or use a cloud model; automatic updates and account sync run in the background only after you turn them on and agree. Feedback can only be saved or copied by you; documents, OCR text, usage records or other private data are never sent automatically.\n7. You can read this again at any time under \"Licences and third-party components\" on the help page on the right.\n\nIf you agree to these terms, tick the box and choose \"Agree and start\"; if you refuse, the program closes.\n";

    /// <summary>D170 A: Leaf's own list (Claude's): the packages of the projects' packages.lock.json (licences read
    /// from each package's nuspec / licence file), the Python background service's components, and the private engine.</summary>
    public static IReadOnlyList<ThirdPartyItem> ThirdParty { get; } =
    [
        new(".NET 10", "MIT", "執行環境", ".NET 10", "MIT", "Runtime"),
        new("Avalonia 12.1.4（含 Desktop、Win32、Skia、Fluent 佈景主題、HarfBuzz）", "MIT", "視窗介面",
            "Avalonia 12.1.4 (with Desktop, Win32, Skia, Fluent theme, HarfBuzz)", "MIT", "User interface"),
        new("AvaloniaEdit 12.0.0", "MIT", "工作台的程式碼畫面", "AvaloniaEdit 12.0.0", "MIT", "The code view of the workbench"),
        new("SkiaSharp 3.119.4", "MIT", "繪圖", "SkiaSharp 3.119.4", "MIT", "Drawing"),
        new("HarfBuzzSharp 8.3.1.3", "MIT", "文字排版", "HarfBuzzSharp 8.3.1.3", "MIT", "Text shaping"),
        new("ANGLE（Avalonia.Angle.Windows.Natives）", "BSD-3-Clause", "圖形加速", "ANGLE (Avalonia.Angle.Windows.Natives)", "BSD-3-Clause", "Graphics acceleration"),
        new("Inter 字型（Avalonia.Fonts.Inter）", "SIL OFL 1.1（字型）、MIT（套件）", "介面字型", "Inter font (Avalonia.Fonts.Inter)", "SIL OFL 1.1 (font), MIT (package)", "Interface font"),
        new("MicroCom.Runtime、Tmds.DBus.Protocol", "MIT", "Avalonia 附帶的元件", "MicroCom.Runtime, Tmds.DBus.Protocol", "MIT", "Parts that come with Avalonia"),
        new("Leaf Studio 引擎（私有）", "作者所有", "PDF 讀寫與轉圖", "Leaf Studio engine (private)", "Owned by the author", "Reading, writing and rendering PDF"),
        new("Pillow", "MIT-CMU（HPND）", "影像處理", "Pillow", "MIT-CMU (HPND)", "Image processing"),
        new("NumPy", "BSD-3-Clause", "數值運算", "NumPy", "BSD-3-Clause", "Numerics"),
        new("RapidOCR（rapidocr_onnxruntime）", "Apache-2.0", "文字辨識", "RapidOCR (rapidocr_onnxruntime)", "Apache-2.0", "Text recognition"),
        new("ONNX Runtime", "MIT", "辨識模型執行", "ONNX Runtime", "MIT", "Running recognition models"),
        new("Tesseract OCR（另外安裝，可選）", "Apache-2.0", "多語文字辨識", "Tesseract OCR (installed separately, optional)", "Apache-2.0", "Multilingual text recognition"),
    ];

    /// <summary>The note under the list (Claude's; replaces the Tk note about PyMuPDF, which Leaf does not use).</summary>
    public static string ThirdPartyNote(bool english) => ShellText.Pick(english, ThirdPartyNoteText);

    private static readonly (string Zh, string En) ThirdPartyNoteText =
        ("各元件以其官方授權檔為準；這份清單只是摘要，不是法律意見。舊版介面（Tk）的元件清單在舊版的說明視窗裡。",
         "Each component's own licence file is what counts; this list is a summary, not legal advice. The old interface (Tk) keeps its own list in its help window.");

    /// <summary>community_ui.SUPPORT_WAYS in the interface language.</summary>
    public static string SupportWays(bool english) => ShellText.Pick(english, TkTexts.SupportWaysZh, TkTexts.SupportWaysEn);

    /// <summary>S4.13a, D64 A: the texts above keep the Tk wording (compared with the Tk reference); on screen the
    /// product is called Leaf Studio, like the window title (T13; S6.20 R4 A).</summary>
    public static string OnScreen(string text, bool english) =>
        text.Replace("DuplexScanPDF", "Leaf Studio", StringComparison.Ordinal);

    /// <summary>community_ui.SUPPORT_REASONS[reason] ("long_document" for an unknown reason).</summary>
    public static string SupportReason(string reason, bool english)
    {
        var r = TkTexts.SupportReasons.TryGetValue(reason, out var v) ? v : TkTexts.SupportReasons["long_document"];
        return ShellText.Pick(english, r);
    }

    /// <summary>community_ui.companion_parts: (text, tag) pieces, tag "h", "item", "muted" or null, each piece
    /// already in the interface language (exactly the Tk version's tr of each piece).</summary>
    public static IReadOnlyList<(string Text, string? Tag)> CompanionParts(Companion c, bool english)
    {
        string L((string Zh, string En) t) => ShellText.Pick(english, t);
        string F((string Zh, string En) t, params object[] args) => string.Format(CultureInfo.InvariantCulture, L(t), args);
        var parts = new List<(string, string?)> { (L(TkTexts.Thanks), "h") };
        if (c.FirstUsed == 0)
        {
            parts.Add((L(TkTexts.NoRecord), null));
        }
        else
        {
            string first = AppStore.Iso(c.FirstUsed)[..10];
            parts.Add((F(Companion1, c.Days, first), null));
            string time = AppStore.FormatDuration(c.ActiveSeconds, english);
            var lines = new List<string>
            {
                F(Companion2, c.Launches, time),
                F(Companion3, c.Documents, c.Exports, c.Pages),
            };
            if (c.Translations != 0)
                lines.Add(F(Companion4, c.Translations));
            if (c.Computers > 1)
                lines.Add(F(Companion5, c.Computers));
            foreach (string line in lines)
            {
                parts.Add((line, "item"));
                parts.Add(("\n", "item"));
            }
            parts.Add(("\n", null));
        }
        if (!c.Enabled) parts.Add((L(TkTexts.StatsOff), "muted"));
        parts.Add((SupportWays(english), null));
        return parts;
    }

    /// <summary>The feedback window's categories (功能建議 … 其他) in the interface language; the first is the default.</summary>
    public static IReadOnlyList<string> FeedbackCategories(bool english) =>
        TkTexts.FeedbackZh.Zip(TkTexts.FeedbackEn, (z, e) => ShellText.Pick(english, z, e)).ToList();

    private static readonly (string Zh, string En) Companion1 = ("到今天，DuplexScanPDF 已經陪伴你 {0} 天（第一次使用：{1}）。\n", "DuplexScanPDF has been with you for {0} days (first used: {1}).\n");
    private static readonly (string Zh, string En) Companion2 = ("・開啟程式 {0} 次，一起工作了 {1}", "• opened {0} times, worked together for {1}");
    private static readonly (string Zh, string En) Companion3 = ("・處理 {0} 份文件，匯出 {1} 個 PDF、共 {2} 頁", "• {0} documents handled, {1} PDFs exported, {2} pages in total");
    private static readonly (string Zh, string En) Companion4 = ("・完成 {0} 次翻譯匯出", "• {0} translation exports");
    private static readonly (string Zh, string En) Companion5 = ("・在 {0} 台電腦上使用（同步）", "• used on {0} computers (synced)");

    /// <summary>S6.59 (M3 A): every (Chinese, English) text of the help page, the support prompt and the notice, for the
    /// language files.</summary>
    public static IEnumerable<(string Zh, string En)> Phrases()
    {
        foreach (var (version, items) in Paired(LeafNotes(false), LeafNotes(true)))
        {
            yield return version;
            foreach (var item in items) yield return item;
        }
        foreach (var n in TkTexts.ReleaseNotes)
            foreach (var item in n.Zh.Zip(n.En)) yield return item;
        yield return (UsageNoticeZh, UsageNoticeEn);
        yield return (TkTexts.SupportWaysZh, TkTexts.SupportWaysEn);
        foreach (var r in TkTexts.SupportReasons.Values) yield return r;
        foreach (var f in TkTexts.FeedbackZh.Zip(TkTexts.FeedbackEn)) yield return f;
        yield return TkTexts.Thanks;
        yield return TkTexts.NoRecord;
        yield return TkTexts.StatsOff;
        yield return ThirdPartyNoteText;
        foreach (var c in new[] { Companion1, Companion2, Companion3, Companion4, Companion5 }) yield return c;
        foreach (var t in ThirdParty)
        {
            yield return (t.Name, t.NameEn);
            yield return (t.Licence, t.LicenceEn);
            yield return (t.Use, t.UseEn);
        }
    }
}
