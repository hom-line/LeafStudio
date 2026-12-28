using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Collection;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.59 (spec _handoff/S6_59_LANGUAGES_BATCH2_SPEC_zh_TW.md, M1-M6 A): eight more languages, the small tables
/// in the language files, direction marks around what the program puts into a right-to-left text, and ④'s progress and
/// the built-in preset names in the interface language.</summary>
internal static partial class Program
{
    private static readonly Regex Printf = new(@"%[sg]");

    /// <summary>T596 (M3 A): every translated language has every small-table text (<see cref="UiPhrases"/>), each with the
    /// same {n} and the same %s / %g in the same order as the English; a phrase the tables do not have is an error;
    /// <see cref="ShellText.Pick(string?, string, string)"/> gives the Chinese, the English or the language's own.</summary>
    private static void T596Phrases()
    {
        var all = UiPhrases.All();
        True(all.Count >= 300, $"{all.Count} small-table texts");
        var english = all.Select(p => p.En).ToHashSet(StringComparer.Ordinal);
        foreach (string code in S658Full)
        {
            var own = UiLanguages.Section(code, "phrases");
            var bad = new List<string>();
            foreach (var (zh, en) in all)
            {
                if (!own.TryGetValue(en, out var text)) { bad.Add("missing: " + Short(en)); continue; }
                if (HoleSet(en) != HoleSet(text)) bad.Add($"{Short(en)}: {{{HoleSet(en)}}} vs {{{HoleSet(text)}}}");
                if (string.Join("", Printf.Matches(en).Select(m => m.Value)) != string.Join("", Printf.Matches(text).Select(m => m.Value)))
                    bad.Add(Short(en) + ": %s / %g differ");
                if (Formats(en) && !Formats(text)) bad.Add(Short(en) + " (string.Format fails)");
            }
            bad.AddRange(own.Keys.Where(k => !english.Contains(k)).Select(k => "no such text: " + Short(k)));
            Eq("", string.Join("; ", bad.Take(10)), code + " phrases");
        }
        var (z, e) = all.First(p => p.En == "Trusted");
        Eq(z, ShellText.Pick(ShellText.Zh, z, e), "zh-TW keeps the Chinese");
        Eq(e, ShellText.Pick(ShellText.En, z, e), "English keeps the English");
        Eq(UiLanguages.Section("de", "phrases")[e], ShellText.Pick("de", z, e), "German has its own");
        Eq(e, ShellText.Pick(S658NoFile, z, e), "a language with no file shows the English");   // V1.0.0: was vi, now translated
        // the tables themselves: the same words through their own functions
        Eq(UiLanguages.Section("fr", "phrases")["Trusted"], Collection.Signatures.TrustText("TRUSTED", "fr"), "the signature list in French");
        Eq("可信任", Collection.Signatures.TrustText("TRUSTED", ShellText.Zh), "and in Chinese, as before");
        string ocr = OcrSettings.Presets[3].Shown(true);
        string was = ShellText.Active;   // agy659 #10: put back what it found
        try
        {
            ShellText.Active = "es";
            Eq(UiLanguages.Section("es", "phrases")[OcrSettings.Presets[3].LabelEn], OcrSettings.Presets[3].Shown(true), "an OCR choice in Spanish");
            Eq(string.Format(CultureInfo.InvariantCulture, UiLanguages.Section("es", "phrases")["{0} h {1} min"], 2, 5), AppStore.FormatDuration(7500, true), "a duration in Spanish");
        }
        finally { ShellText.Active = was; }
        Eq("Traditional Chinese + English", ocr, "English while English is the language");
        Eq("2 小時 5 分", AppStore.FormatDuration(7500), "Chinese durations as before");
        Eq("2 h 5 min", AppStore.FormatDuration(7500, true), "English durations as before");
        // agy659 #3: the zh-CN texts made from zh-TW keep no Traditional characters the conversion table lacked
        const string traditional = "潤鏈費釣魚覺訴軟擠優橋運歐個這檔資頁選會開讀設內連";
        var left = UiLanguages.Section("zh-CN", "phrases").Concat(UiLanguages.Section("zh-CN", "shell").Where(p => p.Key.StartsWith("chat.preset", StringComparison.Ordinal)))
            .Where(p => p.Value.Replace("日本語", "", StringComparison.Ordinal).Any(c => traditional.Contains(c))).Select(p => Short(p.Key) + " = " + Short(p.Value));
        Eq("", string.Join("; ", left.Take(5)), "zh-CN has no Traditional characters left");
        Eq("日文 日本語", UiLanguages.Section("zh-CN", "phrases")["Japanese 日本語"], "Japanese keeps its own name");
        Eq("润稿", ShellText.Get("zh-CN", "chat.preset.polish"), "a built-in preset in Simplified Chinese");
    }

    /// <summary>T597 (M5 A): in Arabic, Hebrew, Persian and Urdu what the program puts into a text ({0}, %s) is between
    /// FIRST STRONG ISOLATE and POP DIRECTIONAL ISOLATE; in the other languages it is not; the files themselves have no
    /// direction marks (the program adds them).</summary>
    private static void T597Isolates()
    {
        const char fsi = UiLanguages.FirstStrongIsolate, pdi = UiLanguages.PopIsolate;
        Eq($"a {fsi}{{0}}{pdi} b {fsi}{{1:N0}}{pdi} {fsi}%s{pdi}", UiLanguages.Isolate("a {0} b {1:N0} %s"), "Isolate wraps every hole");
        // agy659 #5: an escaped brace is text, not a hole; string.Format still works on the result
        Eq($"{{{{0}}}} {fsi}{{1}}{pdi}", UiLanguages.Isolate("{{0}} {1}"), "{{0}} is not wrapped");
        Eq($"{{0}} {fsi}x{pdi}", string.Format(CultureInfo.InvariantCulture, UiLanguages.Isolate("{{0}} {1}"), "-", "x"), "and string.Format still reads it");
        Eq("no holes here", UiLanguages.Isolate("no holes here"), "a text with no hole comes back as it is");
        // agy659 #5: read the embedded files themselves: no direction marks in any of them; what is loaded is the file, plus isolates
        // in a right-to-left language only
        foreach (string name in typeof(UiLanguages).Assembly.GetManifestResourceNames().Where(n => n.StartsWith("Leaf.Languages.", StringComparison.Ordinal)))
        {
            string code = name["Leaf.Languages.".Length..^".json".Length];
            using var stream = typeof(UiLanguages).Assembly.GetManifestResourceStream(name)!;
            using var doc = System.Text.Json.JsonDocument.Parse(stream);
            bool rtl = UiLanguages.All.Single(l => l.Code == code).Rtl;
            foreach (string section in new[] { "shell", "notes", "phrases" })
                if (doc.RootElement.TryGetProperty(section, out var texts))
                    foreach (var t in texts.EnumerateObject())
                    {
                        string raw = t.Value.GetString() ?? "";
                        if (raw.Any(c => c is '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')))
                            throw new InvalidOperationException($"{code} {section} {t.Name}: a direction mark in the file");
                        if (string.IsNullOrWhiteSpace(raw)) continue;
                        string want = rtl ? UiLanguages.Isolate(raw) : raw;
                        if (UiLanguages.Section(code, section).GetValueOrDefault(t.Name) != want)
                            throw new InvalidOperationException($"{code} {section} {t.Name}: loaded differently from the file");
                        if (rtl && (Holes.Matches(raw).Count + Printf.Matches(raw).Count) != want.Count(c => c == fsi))
                            throw new InvalidOperationException($"{code} {section} {t.Name}: not every hole isolated");
                    }
        }
        foreach (var l in UiLanguages.All.Where(l => UiLanguages.Section(l.Code, "shell").Count > 0))
        {
            foreach (string section in new[] { "shell", "notes", "phrases" })
                foreach (var (key, text) in UiLanguages.Section(l.Code, section))
                {
                    string bare = text.Replace(fsi.ToString(), "", StringComparison.Ordinal).Replace(pdi.ToString(), "", StringComparison.Ordinal);
                    if (bare.Any(c => c is '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069')))
                        throw new InvalidOperationException($"{l.Code} {section} {key}: a direction mark in the file");
                    bool holes = Holes.IsMatch(bare) || Printf.IsMatch(bare);
                    bool wrapped = text.Contains(fsi) && text.Contains(pdi);
                    if (l.Rtl && holes && !wrapped) throw new InvalidOperationException($"{l.Code} {section} {key}: a hole without isolates");
                    if (!l.Rtl && wrapped) throw new InvalidOperationException($"{l.Code} {section} {key}: isolates in a left-to-right language");
                }
        }
        // a path in an Arabic sentence stays in one piece, between the isolates
        string path = @"C:\Users\me\論文.pdf";
        var shown = ShellText.Get("ar", "chat.progress");
        True(shown.Contains(fsi + "{0}" + pdi, StringComparison.Ordinal), "Arabic chat.progress has {0} isolated: " + shown);
        string filled = string.Format(CultureInfo.InvariantCulture, shown, path);
        True(filled.Contains(fsi + path + pdi, StringComparison.Ordinal), "the path sits between the isolates");
        Eq(ShellText.Get(ShellText.En, "chat.progress"), "Translation progress: {0}", "English is not touched");
        True(!ShellText.Get("de", "chat.progress").Contains(fsi), "German is not touched");
    }

    /// <summary>T598 (M4 A): ④'s progress under a Leaf Chat answer and the built-in preset names follow the interface
    /// language; in zh-TW they read exactly as before.</summary>
    private static void T598ProgressAndPresets()
    {
        var state = new JsonObject { ["open"] = true, ["translating"] = false, ["pages"] = 2, ["done"] = 10, ["total"] = 30 };
        string Said(string lang) => ChatToolResults.ProgressShown(state, k => ShellText.Get(lang, k));
        Eq("共 2 頁，翻好 10／30 段，現在沒有在翻譯。", Said(ShellText.Zh), "zh-TW as S6.55");
        Eq("2 pages, 10 of 30 paragraphs translated; not translating now.", Said(ShellText.En), "English");
        foreach (string code in new[] { "ja", "de", "ar" })
        {
            string s = Said(code);
            True(!Regex.IsMatch(s, @"\p{IsCJKUnifiedIdeographs}") || code == "ja", code + " has no Chinese: " + s);
            True(s.Contains("30", StringComparison.Ordinal) && s != Said(ShellText.En), code + " has its own words: " + s);
        }
        // agy659 #10: the other branches, each in the language's own words
        foreach (var (name, other) in new[]
        {
            ("empty", new JsonObject { ["open"] = true, ["translating"] = false, ["pages"] = 2, ["done"] = 0, ["total"] = 0 }),
            ("all", new JsonObject { ["open"] = true, ["translating"] = false, ["pages"] = 2, ["done"] = 30, ["total"] = 30 }),
            ("on", new JsonObject { ["open"] = true, ["translating"] = true, ["pages"] = 2, ["done"] = 10, ["total"] = 30 }),
        })
        {
            string de = ChatToolResults.ProgressShown(other, k => ShellText.Get("de", k)), en = ChatToolResults.ProgressShown(other, k => ShellText.Get(ShellText.En, k));
            True(de.Length > 0 && de != en && !Regex.IsMatch(de, @"\p{IsCJKUnifiedIdeographs}"), name + " in German: " + de);
            True(ChatToolResults.ProgressShown(other, k => ShellText.Get(ShellText.Zh, k)) is var zh && Regex.IsMatch(zh, @"\p{IsCJKUnifiedIdeographs}"), name + " in zh-TW");
        }
        string forModel = ChatToolResults.Progress(state);
        True(forModel.Contains("翻好 10／30 段", StringComparison.Ordinal), "what the model reads stays Chinese: " + forModel);
        var none = new JsonObject { ["open"] = false };
        Eq(ShellText.Get("fr", "chat.progress.none"), ChatToolResults.ProgressShown(none, k => ShellText.Get("fr", k)), "nothing loaded, in French");
        var general = ChatPrefs.BuiltInPresets[0];
        Eq("一般", general.ShownName(k => ShellText.Get(ShellText.Zh, k)), "zh-TW: 一般");
        Eq("平衡", general.ShownTag(k => ShellText.Get(ShellText.Zh, k)), "zh-TW: 平衡");
        Eq("General", general.ShownName(k => ShellText.Get(ShellText.En, k)), "English: General");
        Eq("Balanced", general.ShownTag(k => ShellText.Get(ShellText.En, k)), "English: Balanced");
        foreach (var p in ChatPrefs.BuiltInPresets)
            True(p.ShownName(k => ShellText.Get("ru", k)) is { Length: > 0 } n && !Regex.IsMatch(n, @"\p{IsCJKUnifiedIdeographs}"), "Russian name of " + p.Id);
        var own = new ChatPreset("mine", "我的設定", "", 0.5, ChatThinking.Low, false, "自己");
        Eq("我的設定", own.ShownName(k => ShellText.Get("ru", k)), "a person's own preset keeps its name");
        Eq("自己", own.ShownTag(k => ShellText.Get("ru", k)), "and its tag");

        // agy659 #2 and #1: the preset sheet's boxes and the header / footer panel's six places, on screen, in German
        string chat = NewDir("s659-screens");
        var (window, vm, view) = S642Open(chat, () => null);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            vm.SetLanguage("de");
            Pump(() => ShellText.Active == "de");
            var home = S644Home(view);
            home.ShowPresets(0);
            Pump(() => S621Has(view, HN.PresetName));
            Eq(general.ShownName(k => ShellText.Get("de", k)), Named<TextBox>(view, HN.PresetName).Text, "the preset sheet's name box in German");
            Eq(general.ShownTag(k => ShellText.Get("de", k)), Named<TextBox>(view, HN.PresetTag).Text, "and its tag box");
            vm.Navigate(ShellViewModel.CollectionKey);
            Pump(() => view.CurrentPage!.GetVisualDescendants().OfType<HeaderFooterPanel>().Any());
            var footer = view.CurrentPage!.GetVisualDescendants().OfType<HeaderFooterPanel>().Single();
            Wait(footer.Open());
            foreach (string place in Collection.HeaderFooter.Positions)
            {
                string zh = Collection.HeaderFooter.PositionLabels[place];
                Eq(UiLanguages.Section("de", "phrases")[Collection.HeaderFooter.English[zh]],
                    AutomationProperties.GetName(Named<TextBox>(footer, HeaderFooterPanel.Names.TextPrefix + place)), "header / footer " + place + " in German");
            }
            footer.Close();
        }
        finally { Close(window, vm); }
    }

    private static string Short(string s) => s.Length > 40 ? s[..40] + "…" : s;
}
