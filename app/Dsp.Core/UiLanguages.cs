using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;

namespace DuplexScanPDF.Dsp;

/// <summary>S6.58 (L1–L7 A): one of the 55 interface languages. <see cref="Code"/> is what Leaf Studio saves and
/// passes around (English stays <c>en-US</c>, as before S6.58); <see cref="V10Code"/> is the code of the V10 WebUI
/// list it comes from; <see cref="Native"/> is the language's own name in the language picker.</summary>
public sealed record UiLanguage(string Code, string V10Code, string Native, bool Rtl);

/// <summary>S6.58: the 55 interface languages (the V10 WebUI list, <c>UI_STRINGS</c> + <c>EXTRA_UI_50</c>) and their
/// translations. zh-TW and English live in <see cref="ShellText"/> and the notes centre's own tables; every other
/// language is an embedded <c>Languages\&lt;code&gt;.json</c> (<c>{"_meta":…, "shell":{key:text}, "notes":{key:text}}</c>).
/// A key a language does not have falls back to English (L3 A).</summary>
public static partial class UiLanguages
{
    public static readonly IReadOnlyList<UiLanguage> All =
    [
        new("zh-TW", "zh-TW", "繁體中文（台灣）", false),
        new("zh-CN", "zh-CN", "简体中文", false),
        new("en-US", "en", "English", false),
        new("ja", "ja", "日本語", false),
        new("ko", "ko", "한국어", false),
        new("vi", "vi", "Tiếng Việt", false),
        new("th", "th", "ไทย", false),
        new("id", "id", "Bahasa Indonesia", false),
        new("ms", "ms", "Bahasa Melayu", false),
        new("tl", "tl", "Tagalog", false),
        new("my", "my", "မြန်မာ", false),
        new("km", "km", "ខ្មែរ", false),
        new("lo", "lo", "ລາວ", false),
        new("hi", "hi", "हिन्दी", false),
        new("ur", "ur", "اردو", true),
        new("bn", "bn", "বাংলা", false),
        new("ta", "ta", "தமிழ்", false),
        new("te", "te", "తెలుగు", false),
        new("mr", "mr", "मराठी", false),
        new("gu", "gu", "ગુજરાતી", false),
        new("kn", "kn", "ಕನ್ನಡ", false),
        new("ml", "ml", "മലയാളം", false),
        new("pa", "pa", "ਪੰਜਾਬੀ", false),
        new("fr", "fr", "Français", false),
        new("de", "de", "Deutsch", false),
        new("es", "es", "Español", false),
        new("pt", "pt", "Português", false),
        new("it", "it", "Italiano", false),
        new("nl", "nl", "Nederlands", false),
        new("sv", "sv", "Svenska", false),
        new("da", "da", "Dansk", false),
        new("fi", "fi", "Suomi", false),
        new("no", "no", "Norsk", false),
        new("el", "el", "Ελληνικά", false),
        new("ca", "ca", "Català", false),
        new("eu", "eu", "Euskara", false),
        new("ru", "ru", "Русский", false),
        new("uk", "uk", "Українська", false),
        new("pl", "pl", "Polski", false),
        new("cs", "cs", "Čeština", false),
        new("sk", "sk", "Slovenčina", false),
        new("ro", "ro", "Română", false),
        new("hu", "hu", "Magyar", false),
        new("bg", "bg", "Български", false),
        new("hr", "hr", "Hrvatski", false),
        new("sl", "sl", "Slovenščina", false),
        new("sr", "sr", "Српски", false),
        new("lt", "lt", "Lietuvių", false),
        new("lv", "lv", "Latviešu", false),
        new("et", "et", "Eesti", false),
        new("ar", "ar", "العربية", true),
        new("he", "he", "עברית", true),
        new("fa", "fa", "فارسی", true),
        new("tr", "tr", "Türkçe", false),
        new("sw", "sw", "Kiswahili", false),
    ];

    private static readonly Dictionary<string, UiLanguage> ByCode = All.ToDictionary(l => l.Code, StringComparer.Ordinal);

    public static UiLanguage? Find(string? code) => code is not null && ByCode.TryGetValue(code, out var l) ? l : null;

    public static bool IsRtl(string? code) => Find(code)?.Rtl == true;

    /// <summary>The saved or environment value as a language code: the 55 codes, plus <c>en</c> (the V10 code) for English.</summary>
    public static string? Normalize(string? value) => value switch
    {
        null => null,
        "en" => ShellText.En,
        _ => ByCode.ContainsKey(value) ? value : null,
    };

    /// <summary>L5 A: the closest of the 55 for a Windows UI language (zh-HK and zh-MO are Traditional, zh-SG Simplified,
    /// nb and nn Norwegian, fil Tagalog); English when none is close.</summary>
    public static string ForCulture(CultureInfo culture)
    {
        for (var c = culture; !string.IsNullOrEmpty(c.Name); c = c.Parent)
        {
            string name = c.Name;
            if (name.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
            {   // Simplified: zh-Hans*, zh-CHS, zh-CN, zh-SG; Traditional: zh-Hant*, zh-CHT, zh-TW, zh-HK, zh-MO and plain zh
                string[] simplified = ["Hans", "CHS", "zh-CN", "zh-SG"], traditional = ["Hant", "CHT", "zh-TW", "zh-HK", "zh-MO"];
                if (simplified.Any(s => name.Contains(s, StringComparison.OrdinalIgnoreCase))) return "zh-CN";
                if (traditional.Any(t => name.Contains(t, StringComparison.OrdinalIgnoreCase)) || c.Parent.Name.Length == 0 || c.Parent == c) return ShellText.Zh;
                continue;   // e.g. zh-Latn-x: look at the parent
            }
            string two = c.TwoLetterISOLanguageName;
            string code = two switch { "nb" or "nn" => "no", "fil" => "tl", "en" => ShellText.En, _ => two };
            if (ByCode.ContainsKey(code)) return code;
            if (c.Parent == c) break;
        }
        return ShellText.En;
    }

    private sealed record Pack(IReadOnlyDictionary<string, string> Shell, IReadOnlyDictionary<string, string> Notes,
        IReadOnlyDictionary<string, string> Phrases, bool Machine);

    private static readonly Pack Empty = new(new Dictionary<string, string>(), new Dictionary<string, string>(), new Dictionary<string, string>(), false);
    private static readonly ConcurrentDictionary<string, Pack> Packs = new(StringComparer.Ordinal);

    private static Pack Load(string? code) =>
        code is null or ShellText.Zh or ShellText.En || !ByCode.ContainsKey(code) ? Empty : Packs.GetOrAdd(code, c =>
    {
        using var stream = typeof(UiLanguages).Assembly.GetManifestResourceStream("Leaf.Languages." + c + ".json");
        if (stream is null) return Empty;
        using var doc = JsonDocument.Parse(stream);
        bool rtl = ByCode[c].Rtl;
        Dictionary<string, string> Section(string name)
        {
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            if (doc.RootElement.TryGetProperty(name, out var s) && s.ValueKind == JsonValueKind.Object)
                foreach (var p in s.EnumerateObject())
                    if (p.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(p.Value.GetString()))
                        d[p.Name] = rtl ? Isolate(p.Value.GetString()!) : p.Value.GetString()!;   // a blank text is not a translation: English shows instead
            return d;
        }
        bool machine = doc.RootElement.TryGetProperty("_meta", out var meta) && meta.TryGetProperty("machine", out var m) && m.ValueKind == JsonValueKind.True;
        return new Pack(Section("shell"), Section("notes"), Section("phrases"), machine);
    });

    /// <summary>S6.59 (M5 A): in a right-to-left language, what the program puts into a text (<c>{0}</c>, <c>{1:N0}</c>,
    /// <c>%s</c>, <c>%g</c>: file names, paths, numbers) is wrapped in FIRST STRONG ISOLATE … POP DIRECTIONAL ISOLATE, so
    /// it keeps its own direction and does not reorder the words around it.</summary>
    /// <remarks>agy659 #5: an escaped <c>{{</c> or <c>}}</c> is left alone, so <c>{{0}}</c> stays literal text; #9: a text with no
    /// <c>{</c> or <c>%</c> is returned as it is, without the regex.</remarks>
    public static string Isolate(string text) => text.AsSpan().IndexOfAny('{', '%') < 0 ? text
        : Holes().Replace(text, m => m.Groups[1].Success ? FirstStrongIsolate + m.Value + PopIsolate : m.Value);

    public const char FirstStrongIsolate = '\u2068', PopIsolate = '\u2069';

    [System.Text.RegularExpressions.GeneratedRegex(@"\{\{|\}\}|(\{\d+(?:,-?\d+)?(?::[^{}]*)?\}|%[sg])")]
    private static partial System.Text.RegularExpressions.Regex Holes();

    /// <summary>A language's own words for one section ("shell", "notes" or "phrases"); empty for zh-TW, English and a language
    /// that has no file yet.</summary>
    public static IReadOnlyDictionary<string, string> Section(string? lang, string section) =>
        section switch { "notes" => Load(lang).Notes, "phrases" => Load(lang).Phrases, _ => Load(lang).Shell };

    /// <summary>S6.59 (M3 A): a small table's text in <paramref name="lang"/>, keyed by its English; the English when the
    /// language has none.</summary>
    public static string Phrase(string? lang, string english) =>
        Load(lang).Phrases.TryGetValue(english, out var own) ? own : english;

    /// <summary>The language's file says it is a machine translation nobody has checked (L2 A).</summary>
    public static bool Machine(string? lang) => Load(lang).Machine;

    /// <summary>L3 A: how much of the interface a language has, 0–1. zh-TW and English are complete. Counts the shell's
    /// texts, the mode names (<see cref="ModeCatalog.Texts"/>) and the notes centre's. A text that is blank in English
    /// is there. In the notes centre a counted text (<c>x.one</c>/<c>x.other</c>) is there when the language has the
    /// form itself or the one-form key <c>x</c>, and <c>x</c> is there when the language has a counted form.</summary>
    public static double Completion(string lang, IReadOnlyDictionary<string, string> shellEnglish, IReadOnlyDictionary<string, string> notesEnglish)
    {
        if (lang is ShellText.Zh or ShellText.En) return 1;
        var shell = shellEnglish.Concat(ModeCatalog.Texts().Where(m => !shellEnglish.ContainsKey(m.Key)).Select(m => KeyValuePair.Create(m.Key, m.En)));
        int need = 0, have = 0;
        foreach (var (english, section) in new[] { (shell, "shell"), (notesEnglish.AsEnumerable(), "notes") })
        {
            var own = Section(lang, section);
            foreach (var (key, text) in english)
            {
                need++;
                bool there = own.ContainsKey(key) || string.IsNullOrWhiteSpace(text)
                    || section == "notes" && (Counted(key) is { } one && own.ContainsKey(one) || own.ContainsKey(key + ".one") || own.ContainsKey(key + ".other"));
                if (there) have++;
            }
        }
        return need == 0 ? 1 : (double)have / need;
    }

    /// <summary>"x" for "x.one" and "x.other"; null for any other key.</summary>
    public static string? Counted(string key) =>
        key.EndsWith(".one", StringComparison.Ordinal) ? key[..^4] : key.EndsWith(".other", StringComparison.Ordinal) ? key[..^6] : null;
}
