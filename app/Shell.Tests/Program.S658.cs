using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.UI;
using DuplexScanPDF.Shell.UI;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.58 (spec _handoff/S6_58_55_LANGUAGES_SPEC_zh_TW.md, L1-L7 A): 55 interface languages, English where a
/// language has no words yet, right to left for Arabic, Hebrew, Persian and Urdu, and checks on every translation file.</summary>
internal static partial class Program
{
    // the V10 WebUI list (UI_STRINGS + EXTRA_UI_50), in the order of the spec
    private static readonly string[] V10Languages =
        ("zh-TW zh-CN en ja ko vi th id ms tl my km lo hi ur bn ta te mr gu kn ml pa fr de es pt it nl sv da fi no el ca eu " +
         "ru uk pl cs sk ro hu bg hr sl sr lt lv et ar he fa tr sw").Split(' ');

    // the languages translated in full: S6.58 (L1 A), then S6.59 (M1 A)
    // V1.0.0 (R8 A, the user 2026-12-27 「照 A 改」): every one of the 55 but zh-TW and English has its file now (was the 11 of S6.58/S6.59)
    private static readonly string[] S658Full = [.. UiLanguages.All.Select(l => l.Code).Where(c => c != ShellText.Zh && !c.StartsWith("en", StringComparison.Ordinal))];

    /// <summary>V1.0.0: a language code with no file (none of the 55 is left without one): English shows.</summary>
    private const string S658NoFile = "xx";

    /// <summary>T590: the 55 languages and their V10 codes; the saved and environment choices (en means English);
    /// "follow the system" picks the closest of the 55 (L5 A); the settings page lists all 55, and picking one there
    /// switches and saves the language.</summary>
    private static void T590Languages()
    {
        Eq(55, UiLanguages.All.Count, "55 languages");
        Eq(string.Join(" ", V10Languages), string.Join(" ", UiLanguages.All.Select(l => l.V10Code)), "the V10 codes, in order");
        Eq(55, UiLanguages.All.Select(l => l.Code).Distinct().Count(), "codes are unique");
        Eq("ar fa he ur", string.Join(" ", UiLanguages.All.Where(l => l.Rtl).Select(l => l.Code).Order(StringComparer.Ordinal)), "four right-to-left languages");
        True(UiLanguages.All.All(l => ShellText.Choices.Contains(l.Code)) && ShellText.Choices[0] == ShellText.System, "every language is a choice");
        Eq(ShellText.En, UiLanguages.Normalize("en"), "en is English");
        Eq(null, UiLanguages.Normalize("xx"), "an unknown code");
        string? env = Environment.GetEnvironmentVariable(ShellText.EnvOverride);
        Environment.SetEnvironmentVariable(ShellText.EnvOverride, null);
        try
        {
            Eq("ja", ShellText.Resolve("ja"), "a saved language");
            Eq(ShellText.En, ShellText.Resolve("en"), "a saved V10 code");
            Environment.SetEnvironmentVariable(ShellText.EnvOverride, "en");
            Eq(ShellText.En, ShellText.Resolve("ja"), "DSP_UI_LANGUAGE=en wins and is English");
        }
        finally { Environment.SetEnvironmentVariable(ShellText.EnvOverride, env); }
        // agy #2: "en" in settings.json or from sync is English, and keeps the rest of the file
        string data = NewDir("t590-en");
        var settings = new ShellSettings { DataDirectory = data };
        File.WriteAllText(settings.SettingsPath, "{\"Version\":1,\"UiLanguage\":\"en\",\"Splash\":false}");
        Eq(ShellText.En, settings.LoadLanguageChoice(), "settings.json with en");
        True(!settings.LoadSplash(), "the rest of the file is read");
        settings.SaveLanguageChoice("en");
        Eq(ShellText.En, (string?)System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(settings.SettingsPath))!["UiLanguage"], "saved as en-US");
        settings.SaveLanguageChoice("ko");
        Eq("ko", settings.LoadLanguageChoice(), "a new language is saved");
        string? applied = null;
        var sync = new SyncCore(NewDir("t590-sync")) { ApplyLanguage = l => applied = l };
        sync.ApplyLocalSettings(new System.Text.Json.Nodes.JsonObject { ["ui_language"] = "en" });
        Eq(ShellText.En, applied, "sync: en is English");
        sync.ApplyLocalSettings(new System.Text.Json.Nodes.JsonObject { ["ui_language"] = "th" });
        Eq("th", applied, "sync: one of the 55");
        Eq(ShellText.En, NotesTexts.For("en").Lang, "the notes centre reads en as English");
        True(ShellText.Get(null!, "nav.home").Length > 0 && NotesText.Get(null!, "canvas.save").Length > 0, "no language does not throw (agy #7)");
        Eq(ShellText.En, UiLanguages.ForCulture(CultureInfo.InvariantCulture), "no culture: English");
        foreach (var (culture, want) in new[] { ("zh-TW", "zh-TW"), ("zh-HK", "zh-TW"), ("zh-MO", "zh-TW"), ("zh-CN", "zh-CN"), ("zh-SG", "zh-CN"),
            ("ja-JP", "ja"), ("ko-KR", "ko"), ("pt-BR", "pt"), ("nb-NO", "no"), ("nn-NO", "no"), ("fil-PH", "tl"), ("ar-EG", "ar"),
            ("en-GB", ShellText.En), ("de-CH", "de"), ("is-IS", ShellText.En) })
            Eq(want, UiLanguages.ForCulture(CultureInfo.GetCultureInfo(culture)), "follow the system: " + culture);

        var (window, vm, view) = OpenR1();
        try
        {
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => true);
            var picker = view.CurrentPage!.GetVisualDescendants().OfType<ComboBox>().Single(b => b.Name == "LangPicker");
            // S6.78 (L1-L4 A, user 2026-12-23): the picker lists only the languages translated far enough, by name (was: all 55 with shares)
            Eq(ShellView.ListedLanguages().Count, picker.Items.Count, "the picker lists the translated languages");
            True(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(picker)), "the picker is named");
            True(picker.SelectedItem is null, "zh-TW is picked with the buttons above, not here");
            var zhCn = picker.Items.OfType<ComboBoxItem>().Single(i => (string?)i.Tag == "zh-CN");
            // S6.61 (user 2026-12-20; S6.62, user 2026-12-21: 98% became 96%; S6.63, user 2026-12-21: 96% became 95%; S6.70, user 2026-12-21: 95% became 94%; S6.73, user 2026-12-21: 94% became 92%; S6.74, user 2026-12-22: 92% became 91%; S6.76, user 2026-12-22: 91% became 90%; S6.79, user 2026-12-23: 90% became 89%; S6.80, user 2026-12-23: 89% became 87%; S6.82, user 2026-12-23: 87% became 86%; S6.82b, user 2026-12-24: 86% became 85%; S6.82c, user 2026-12-24: 85% became 84%; S6.83, user 2026-12-24: 84% became 83%; S6.83e, user 2026-12-25: 83% became 82%): while texts of the workbench wait for a translation, the language shows its share; only they may be missing
            var waiting = ShellText.English.Keys.Where(S661ToTranslate).Where(k => !UiLanguages.Section("zh-CN", "shell").ContainsKey(k)).ToList();
            var notesWaiting = NotesWaiting.Where(k => !UiLanguages.Section("zh-CN", "notes").ContainsKey(k)).ToList();          // S6.83j
            Eq(1.0, UiLanguages.Completion("zh-CN", ShellText.English.Where(p => !waiting.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value),
                NotesText.English.Where(p => !notesWaiting.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value)), "nothing else is missing");
            Eq("简体中文", zhCn.Content, "its own name only, no share (S6.78)");
            // the share is no longer shown, but it is still checked (the number the user decides each time)
            int zhShare = (int)Math.Floor(ShellView.LanguageShare("zh-CN") * 100);
            if (waiting.Count == 0 && notesWaiting.Count == 0) Eq(100, zhShare, "zh-CN complete");
            // S6.83h: 81 (the user 2026-12-25: only 繁體中文 and English for now; the other languages are fitted once before packaging)
            // S6.83j: 80 (the user 2026-12-25: 「等翻譯清單也收筆記文字」, the share drops as it really is)
            // S6.LH4: 81 kept (the user 2026-12-27: 「Change it to 81」)
            // S6.83w: 81 (the user 2026-12-28: 「T590 改成 81 可以」; S6.83w's and CHAT_VERSIONS' zh-CN texts together)
            else Eq(81, zhShare, "zh-CN's share while the workbench waits for its translation");
            True(S658Full.All(c => picker.Items.OfType<ComboBoxItem>().Any(i => (string?)i.Tag == c)), "every translated language is listed (V1.0.0: all 53; S6.78: vi, not translated then, was not listed)");
            picker.SelectedItem = zhCn;
            Pump(() => vm.Language == "zh-CN");
            Eq("zh-CN", vm.LanguageChoice, "picked");
            Eq("zh-CN", new ShellSettings { DataDirectory = _r1Shell }.LoadLanguageChoice(), "saved");
            Eq("zh-CN", vm.Prefs.Language, "the notes centre follows");
            Eq("zh-CN", ShellText.Active, "code that only knows Chinese or not reads it");
            Eq(ShellText.Get("zh-CN", "nav.home"), AutomationProperties.GetName(view.NavChips[0]), "the bar in Simplified Chinese");
            Eq("首页", ShellText.Get("zh-CN", "nav.home"), "首页");
            Pump(() => true);
            var again = view.CurrentPage!.GetVisualDescendants().OfType<ComboBox>().Single(b => b.Name == "LangPicker");
            Eq("zh-CN", (again.SelectedItem as ComboBoxItem)?.Tag, "the rebuilt page shows the choice");
            True(view.CurrentPage!.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == ShellText.Get("zh-CN", "settings.language.machine")), "says it is a machine translation");
            vm.SetLanguage(ShellText.Zh);
            Pump(() => true);
            Eq(ShellText.En, ShellText.Active, "back to Chinese: English for the rest");
        }
        finally { vm.SetLanguage(ShellText.Zh); CloseR1(window, vm); }
    }

    private static readonly Regex Holes = new(@"\{(\d+)(?:[:,][^}]*)?\}");

    private static string HoleSet(string text) => string.Join(",", Holes.Matches(text).Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal));

    /// <summary>T591: every translation file: only keys Leaf Studio has, every {n} the same as English (a counted text
    /// against English's other form), no text that is the key itself, and the file says it is a machine translation (L2 A).</summary>
    private static void T591Placeholders()
    {
        int files = 0;
        foreach (var l in UiLanguages.All.Where(l => l.Code is not (ShellText.Zh or ShellText.En)))
        {
            foreach (var (section, english, chinese) in new[] { ("shell", ShellEnglish(), (IReadOnlyDictionary<string, string>)ShellTextChinese()), ("notes", NotesText.English, NotesText.Chinese) })
            {
                var own = UiLanguages.Section(l.Code, section);
                if (own.Count == 0) continue;
                files++;
                var bad = new List<string>();
                foreach (var (key, text) in own)
                {
                    string? source = english.TryGetValue(key, out var e) ? e : english.TryGetValue(key + ".other", out var o) ? o : chinese.TryGetValue(key, out var z) ? z : null;
                    if (source is null) { bad.Add(key + " (no such key)"); continue; }
                    if (HoleSet(source) != HoleSet(text)) bad.Add($"{key}: {{{HoleSet(source)}}} vs {{{HoleSet(text)}}}");
                    else if (Formats(source) && !Formats(text)) bad.Add(key + " (string.Format fails: a stray { or })");
                    if (text == key) bad.Add(key + " (the key itself)");
                }
                Eq("", string.Join("; ", bad.Take(10)), $"{l.Code} {section}: keys and placeholders");
            }
            if (UiLanguages.Section(l.Code, "shell").Count > 0) True(UiLanguages.Machine(l.Code), l.Code + " says it is a machine translation");
        }
        True(files >= 2 * 1, $"{files} translation sections checked");
    }

    private static IReadOnlyDictionary<string, string> ShellTextChinese() => ShellText.ZhTable;

    /// <summary>The first of the language's fonts that this computer has and that has the character is one of them.</summary>
    private static bool InOwnFont(int cp, string[] names, CultureInfo culture, out string found)
    {
        found = "none of " + string.Join(", ", names.Where(n => FontManager.Current.TryGetGlyphTypeface(new Typeface(n), out var g) && g.FamilyName == n));
        foreach (string name in names)
            if (FontManager.Current.TryGetGlyphTypeface(new Typeface(name), out var glyphs) && glyphs.FamilyName == name
                && glyphs.CharacterToGlyphMap.ContainsGlyph(cp))
                return true;
        return false;
    }

    private static bool Formats(string text)
    {
        try { _ = string.Format(CultureInfo.InvariantCulture, text, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10); return true; }
        catch (FormatException) { return false; }
    }

    // the shell's English texts and the mode names (ModeCatalog.Texts, keyed "mode.<id>.title" and so on)
    private static IReadOnlyDictionary<string, string> ShellEnglish() =>
        ShellText.English.Concat(ModeCatalog.Texts().Select(m => KeyValuePair.Create(m.Key, m.En))).ToDictionary();

    /// <summary>T592: English where a language has no words (L3 A): a language with no file, a key a file lacks, the
    /// notes centre's texts, counted texts and Notes.Core messages; never the key, never the Chinese.</summary>
    private static void T592Fallback()
    {
        foreach (string key in new[] { "nav.home", "settings.language", "chat.done.notfound" })
            Eq(ShellText.Get(ShellText.En, key), ShellText.Get(S658NoFile, key), "a language with no file: English for " + key);   // V1.0.0: was vi, now translated (S6.59: was fr)
        Eq(ShellText.Get(ShellText.En, "settings.language.more"), ShellText.Get(S658NoFile, "settings.language.more"), "no file: English");   // V1.0.0: was sw, now translated
        Eq("no.such.key", ShellText.Get(S658NoFile, "no.such.key"), "a key nobody has stays visible");
        Eq(NotesText.Get(ShellText.En, "canvas.save"), NotesText.Get(S658NoFile, "canvas.save"), "notes centre: English for a language with no file");   // V1.0.0: was vi (S6.59: was de)
        Eq(NotesText.Count(ShellText.En, "card.pages", 3), NotesText.Count(S658NoFile, "card.pages", 3), "a counted text in English");
        Eq(NotesText.Count(ShellText.En, "card.pages", 1), NotesText.Count(S658NoFile, "card.pages", 1), "its one form");
        Eq(NotesText.Get("zh-CN", "card.pages").Replace("{0}", "3"), NotesText.Count("zh-CN", "card.pages", 3), "zh-CN has one form, as Chinese");
        var message = DuplexScanPDF.Notes.NoteMessage.Of("core.import.engine_unavailable", "中文的訊息");
        Eq(NotesText.Message(ShellText.En, message), NotesText.Message(S658NoFile, message), "a Notes.Core message in English");   // V1.0.0: was it, now translated
        Eq("中文的訊息", NotesText.Message(ShellText.Zh, message), "zh-TW keeps Notes.Core's words");
        Eq(NotesText.Get("zh-CN", "core.import.engine_unavailable"), NotesText.Message("zh-CN", message), "zh-CN's own words for it");
        True(NotesTexts.For("ja").English && !NotesTexts.For(ShellText.Zh).English, "English base for every language but zh-TW");
        Eq(ShellText.Zh, NotesTexts.For("xx").Lang, "an unknown code reads as zh-TW, as before");
        True(!string.IsNullOrEmpty(NotesText.Time("tl", DateTimeOffset.UtcNow.AddDays(-400), DateTimeOffset.UtcNow)), "a date in any language");
        Eq(ShellText.Zh, ShellText.Lang(false), "Chinese");
    }

    /// <summary>T593: right to left for ar, he, fa and ur (L4 A); left to right for every other language and back.</summary>
    private static void T593RightToLeft()
    {
        var (window, vm, view) = OpenR1();
        try
        {
            Eq(FlowDirection.LeftToRight, view.FlowDirection, "zh-TW is left to right");
            foreach (string code in new[] { "ar", "he", "fa", "ur" })
            {
                vm.SetLanguage(code);
                Pump(() => true);
                Eq(FlowDirection.RightToLeft, view.FlowDirection, code + " is right to left");
                Eq(ShellText.Get(code, "nav.home"), AutomationProperties.GetName(view.NavChips[0]), code + ": the bar's names");
            }
            // pictures, pages and the Leaf mark keep left to right, so they are not drawn mirrored (L4 A)
            vm.Navigate(ShellViewModel.Home);
            Pump(() => true);
            var marks = view.GetVisualDescendants().OfType<DuplexScanPDF.Shell.UI.Branding.LeafMarkView>().ToList();
            True(marks.Count > 0 && marks.All(m => m.FlowDirection == FlowDirection.LeftToRight), $"the Leaf mark is not mirrored ({marks.Count})");
            Eq(15, ShellView.KeepLeftToRight().Count(), "fifteen kinds keep left to right (the page grid and note text set it themselves)");
            // agy #3: these two have another style key, so they set it themselves
            Eq(FlowDirection.LeftToRight, new DuplexScanPDF.Shell.UI.Workspace.PageGrid(null).FlowDirection, "the page grid");
            Eq(FlowDirection.LeftToRight, new DuplexScanPDF.Notes.UI.Controls.WikiLinkTextBox().FlowDirection, "a note's text");
            // agy #4: a dialog follows the language; pictures in it are not mirrored
            var dialog = new Window { Content = new StackPanel { Children = { new Image() } } };
            ShellView.Dress(dialog);
            Eq(FlowDirection.RightToLeft, dialog.FlowDirection, "a dialog is right to left too");
            True(dialog.FontFamily.ToString().EndsWith(DuplexScanPDF.Shell.UI.Design.UiFonts.For(vm.Language), StringComparison.Ordinal), "in the language's font");
            True(dialog.Styles.Count >= 15, "with the left-to-right exceptions");
            string? shots = Environment.GetEnvironmentVariable("LEAF_S658_SHOTS");
            if (!string.IsNullOrEmpty(shots))
            {
                Directory.CreateDirectory(shots);
                foreach (string code in new[] { "ar", "he", "fa", "ur", "fr", "de", "es", "ru", "zh-CN", "ja", "ko", ShellText.En })   // S6.59: and the new languages
                {
                    vm.SetLanguage(code);
                    vm.Navigate(ShellViewModel.SettingsKey);
                    Pump(() => true);
                    using (var frame = window.CaptureRenderedFrame()) frame?.Save(Path.Combine(shots, "settings_" + code + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                    vm.Navigate(ShellViewModel.Home);
                    Pump(() => true);
                    using (var frame = window.CaptureRenderedFrame()) frame?.Save(Path.Combine(shots, "home_" + code + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                }
            }
            foreach (string code in new[] { "ja", ShellText.En, ShellText.Zh })
            {
                vm.SetLanguage(code);
                Pump(() => true);
                Eq(FlowDirection.LeftToRight, view.FlowDirection, code + " is left to right again");
            }
        }
        finally { vm.SetLanguage(ShellText.Zh); CloseR1(window, vm); }
    }

    /// <summary>T594: zh-CN, ja and ko (L1 A), and S6.59's eight (M1 A, M6 A) have every text; a language with no file has only its blank texts.
    /// S6.61 (G6 A, the one exception the user agreed to): texts of the workbench are Chinese and English first; they are listed here until they
    /// are translated, and one that is translated must leave the list.</summary>
    private static bool S661ToTranslate(string key) => S661Waiting.Contains(key);

    /// <summary>S6.83j (the user 2026-12-25: 「等翻譯清單也收筆記文字」): notes centre texts that wait for the
    /// translation before packaging, as <see cref="S661Waiting"/> does for the shell's.</summary>
    // V1.0.0 (R8 A): every text of this list is translated in all 53 languages, so each left the list, as the rule above says
    private static readonly HashSet<string> NotesWaiting = [];

    private static Dictionary<string, string> NotesNotWaiting() => NotesText.English.Where(p => !NotesWaiting.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value);

    // V1.0.0 (R8 A): every text of this list is translated in all 53 languages, so each left the list, as the rule above says
    private static readonly HashSet<string> S661Waiting = [];

    private static void T594Completion()
    {
        var waiting = ShellText.English.Keys.Where(S661ToTranslate).ToList();
        Eq(S661Waiting.Count, waiting.Count, "every text of the list is there");
        var shell = ShellText.English.Where(p => !S661ToTranslate(p.Key)).ToDictionary(p => p.Key, p => p.Value);
        var notes = NotesNotWaiting();          // S6.83j: the notes centre's texts waiting for the translation
        Eq(NotesWaiting.Count, NotesWaiting.Count(NotesText.English.ContainsKey), "every notes text of the list is there");
        foreach (string code in S658Full)
        {
            Eq("", string.Join(", ", NotesWaiting.Where(k => UiLanguages.Section(code, "notes").ContainsKey(k))), code + ": notes text translated, so it must leave the list");
            Eq("", string.Join(", ", waiting.Where(k => UiLanguages.Section(code, "shell").ContainsKey(k))), code + ": translated, so it must leave the list");
            double share = UiLanguages.Completion(code, shell, notes);
            var missing = shell.Keys.Where(k => !string.IsNullOrWhiteSpace(shell[k]) && !UiLanguages.Section(code, "shell").ContainsKey(k)).Take(5)
                .Concat(notes.Keys.Where(k => !string.IsNullOrWhiteSpace(notes[k]) && !UiLanguages.Section(code, "notes").ContainsKey(k)
                    && !(UiLanguages.Counted(k) is { } one && UiLanguages.Section(code, "notes").ContainsKey(one))).Take(5));
            Eq(1.0, share, code + " is complete; missing: " + string.Join(", ", missing));
            var modes = ModeCatalog.Texts().Where(m => !UiLanguages.Section(code, "shell").ContainsKey(m.Key)).Select(m => m.Key);
            Eq("", string.Join(", ", modes), code + " has the mode names");
            True(ModeCatalog.All.All(m => m.TitleFor(code) != m.TitleEn || m.TitleEn == m.Title), code + ": the bar shows its own mode names");
        }
        Eq(1.0, UiLanguages.Completion(ShellText.Zh, ShellText.English, NotesText.English), "zh-TW");
        Eq(1.0, UiLanguages.Completion(ShellText.En, ShellText.English, NotesText.English), "English");
        True(UiLanguages.Completion(S658NoFile, ShellText.English, NotesText.English) < 0.01, "a language with no file");   // V1.0.0: was vi (S6.59: was fr)
    }

    /// <summary>T595: every character of every translation file is in a font this computer has (no boxes), and every
    /// language's own name in the picker too. agy #9: the letters of a translated language are in the font it is shown
    /// in (<c>UiFonts</c>), not only somewhere (symbols, emoji and other languages' names may come from another font).</summary>
    private static void T595Fonts()
    {
        var missing = new List<string>();
        var en = CultureInfo.GetCultureInfo("en-US");
        foreach (var l in UiLanguages.All)
        {
            var seen = new HashSet<int>();
            var texts = new List<(string Key, string Text)> { ("", l.Native) };
            foreach (string section in new[] { "shell", "notes", "phrases" })   // S6.59: and the small tables
                texts.AddRange(UiLanguages.Section(l.Code, section).Select(p => (p.Key, p.Value)));
            string[] names = DuplexScanPDF.Shell.UI.Design.UiFonts.For(l.Code).Split(',', StringSplitOptions.TrimEntries);
            foreach (var (key, all) in texts)
                for (int i = 0; i < all.Length; i += char.IsSurrogatePair(all, i) ? 2 : 1)
                {
                    int cp = char.ConvertToUtf32(all, i);
                    if (cp < 0x80 || char.IsControl(all, i) || cp is 0x200C or 0x200D or 0x200E or 0x200F or 0xFE0F or (>= 0x2066 and <= 0x2069) || !seen.Add(cp)) continue;
                    if (!FontManager.Current.TryMatchCharacter(cp, FontStyle.Normal, FontWeight.Normal, FontStretch.Normal, null, en, out _))
                        missing.Add($"{l.Code} U+{cp:X4}");
                    else if (key.Length > 0 && !key.StartsWith("translate.lang.", StringComparison.Ordinal) && char.IsLetter(all, i)
                        && !InOwnFont(cp, names, en, out string found))
                        missing.Add($"{l.Code} U+{cp:X4} ({key}) not in {names[0]}… but {found}");
                }
        }
        Eq("", string.Join(", ", missing.Take(20)), "every character has a font");
    }
}
