using System.Globalization;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Notes.UI;

/// <summary>S4.10 R6 (D145 A): the notes centre's own texts in zh-TW and English (S6.58: other languages in <see cref="UiLanguages"/>), used the same way as the
/// shell's <see cref="ShellText"/>. Keys are "screen.thing" (for example <c>canvas.tool.undo</c>,
/// <c>import.verdict.ok</c>); the messages Notes.Core returns use their <see cref="NoteMessage.Key"/> ("core.…").
/// The Chinese table (<c>NotesText.Zh.cs</c>) holds the exact words the screens had before R6; the English table
/// (<c>NotesText.En.cs</c>) is written by Claude (D148 A). A key missing from English falls back to Chinese, and T94
/// fails on it. Placeholders are <c>{0}</c>, <c>{1}</c>, the same in both tables. Counted texts have ".one" and
/// ".other" keys in English (one table entry in Chinese, without the suffix).</summary>
public static partial class NotesText
{
    /// <summary>The text for <paramref name="key"/> in <paramref name="lang"/> (Chinese when English lacks it; the key
    /// itself when both lack it, so a missing text is visible instead of blank).</summary>
    /// S6.58 (L3 A): a language other than zh-TW and English reads its own file first (<see cref="UiLanguages"/>), then English.
    public static string Get(string lang, string key)
    {
        if (lang == ShellText.Zh) return ZhTable.TryGetValue(key, out string? z) ? z : key;
        if (lang != ShellText.En && UiLanguages.Section(lang, "notes").TryGetValue(key, out string? own)) return own;
        return EnTable.TryGetValue(key, out string? s) ? s : ZhTable.TryGetValue(key, out string? z2) ? z2 : key;
    }

    /// <summary><see cref="Get"/> with <c>{0}</c>, <c>{1}</c>… filled in.</summary>
    public static string Format(string lang, string key, params object?[] args) =>
        string.Format(CultureInfo.InvariantCulture, Get(lang, key), args);

    /// <summary>A counted text: English picks <paramref name="key"/>.one for 1 and <paramref name="key"/>.other
    /// otherwise; Chinese has one form. <c>{0}</c> is the number.</summary>
    public static string Count(string lang, string key, long n, params object?[] more)
    {
        string k = key;
        if (lang != ShellText.Zh)
        {
            string form = key + (n == 1 ? ".one" : ".other");
            var own = UiLanguages.Section(lang, "notes");
            // S6.58: a language's own form, else its one-form text (as Chinese), else English's form
            if (lang != ShellText.En && own.ContainsKey(form)) k = form;
            else if (lang != ShellText.En && own.ContainsKey(key)) k = key;
            else if (EnTable.ContainsKey(form)) k = form;   // a counted text written in one form keeps the key
        }
        return string.Format(CultureInfo.InvariantCulture, Get(lang, k), [n, .. more]);
    }

    /// <summary>A message from Notes.Core: Chinese shows Notes.Core's own words unchanged; English looks up the key
    /// and fills in the arguments. <paramref name="fallback"/> is used when there is no message object (old callers,
    /// exception text).</summary>
    public static string Message(string lang, NoteMessage? message, string fallback = "")
    {
        if (message is null) return fallback;
        if (lang == ShellText.Zh) return message.Zh;
        // S6.58: the language's own words, else English, else Notes.Core's Chinese
        if (!(lang != ShellText.En && UiLanguages.Section(lang, "notes").TryGetValue(message.Key, out string? text))
            && !EnTable.TryGetValue(message.Key, out text)) return message.Zh;
        return string.Format(CultureInfo.InvariantCulture, text, message.Args.Cast<object?>().ToArray());
    }

    /// <summary>A note's modified time on cards and lists: today as 24-hour time; this year as "11月20日" /
    /// "Nov 20"; older as "2026年11月20日" / "Nov 20, 2026".</summary>
    /// <summary>S6.58: the culture for dates in a language (en-US when Windows does not know it).</summary>
    public static CultureInfo Culture(string lang)
    {
        try { return CultureInfo.GetCultureInfo(lang); }
        catch (CultureNotFoundException) { return CultureInfo.GetCultureInfo("en-US"); }
    }

    public static string Time(string lang, DateTimeOffset? utc, DateTimeOffset now)
    {
        if (utc is null) return "";
        var local = utc.Value.ToLocalTime();
        var today = now.ToLocalTime();
        if (local.Date == today.Date) return local.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (lang == ShellText.En)
            return local.ToString(local.Year == today.Year ? "MMM d" : "MMM d, yyyy", CultureInfo.GetCultureInfo("en-US"));
        if (lang is not (ShellText.Zh or "zh-CN" or "ja"))   // S6.58: the language's own month-day and short date
        {
            CultureInfo culture;
            culture = Culture(lang);
            return local.ToString(local.Year == today.Year ? culture.DateTimeFormat.MonthDayPattern : culture.DateTimeFormat.ShortDatePattern, culture);
        }
        if (local.Year == today.Year) return $"{local.Month}月{local.Day}日";
        return $"{local.Year}年{local.Month}月{local.Day}日";
    }

    /// <summary>All keys of both tables (T94).</summary>
    public static IReadOnlyDictionary<string, string> Chinese => ZhTable;
    public static IReadOnlyDictionary<string, string> English => EnTable;
}

/// <summary>S4.10 R6: a view model's texts for XAML bindings: <c>{Binding T[canvas.save]}</c>. A new instance per
/// language, so a language change (the view model raises PropertyChanged for <c>T</c>, or for all properties)
/// re-reads every bound text.</summary>
public sealed class NotesTexts
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, NotesTexts> Made = new(StringComparer.Ordinal);
    private NotesTexts(string lang) => Lang = lang;

    /// <summary>One instance per language (S6.58: any of the 55; an unknown code reads as zh-TW, as before).</summary>
    public static NotesTexts For(string lang) => Made.GetOrAdd(UiLanguages.Normalize(lang) ?? ShellText.Zh, l => new NotesTexts(l));
    public string Lang { get; }
    public bool English => ShellText.EnglishBase(Lang);
    public string this[string key] => NotesText.Get(Lang, key);
}
