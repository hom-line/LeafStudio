using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>S6.58: the interface font for each language. Chinese, Japanese and Korean share characters drawn
/// differently, so each takes its own Windows font first; every other language starts with Segoe UI (which Windows
/// backs with Nirmala UI, Leelawadee UI, Myanmar Text and the like) and keeps the Chinese font for any Chinese text.</summary>
public static class UiFonts
{
    private static volatile string _current = ShellText.Zh;

    /// <summary>The interface language now (set by the shell when it starts and when the language changes), for
    /// windows and dialogs that are not inside the main window.</summary>
    public static string Current { get => _current; set => _current = value; }

    private const string Rest = "PingFang TC, Noto Sans CJK TC, sans-serif";

    // S6.59: other languages' names in their own letters (the OCR language menu: "Arabic العربية", "Thai ไทย", "Korean 한국어",
    // "Vietnamese Tiếng Việt") come from these, after the language's own fonts, so they never depend on Windows' own fallback
    private const string Others = "Segoe UI, Leelawadee UI, Malgun Gothic, ";

    public static string For(string? lang) => lang switch
    {
        ShellText.Zh or null => "Microsoft JhengHei UI, Microsoft JhengHei, " + Others + Rest,
        "zh-CN" => "Microsoft YaHei UI, Microsoft YaHei, Microsoft JhengHei UI, " + Others + Rest,
        // Segoe UI first: the Japanese and Korean fonts draw \ as ¥ and ₩, which would break paths; kana, kanji and
        // Hangul are not in Segoe UI, so they still come from the language's own font
        "ja" => "Segoe UI, Yu Gothic UI, Meiryo UI, Microsoft JhengHei UI, Leelawadee UI, Malgun Gothic, " + Rest,
        "ko" => "Segoe UI, Malgun Gothic, Microsoft JhengHei UI, Leelawadee UI, " + Rest,
        // V1.0.0 (R8 A): the Indian scripts (Nirmala UI) and Burmese (Myanmar Text) named too, as Thai, Lao and Khmer (Leelawadee UI) are
        _ => "Segoe UI, Microsoft JhengHei UI, Microsoft JhengHei, Leelawadee UI, Nirmala UI, Myanmar Text, Malgun Gothic, " + Rest,
    };
}
