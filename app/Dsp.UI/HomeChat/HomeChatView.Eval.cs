using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

// S6.LH6 (spec _handoff/S6_LH6_CHAT_EVAL_SPEC_zh_TW.md, E1-E14 all A): the 評測 window (settings' 評測…, /評測 and /eval), what it does
// while it runs, a result, the kept ones and two side by side.
public sealed partial class HomeChatView
{
    public static partial class Names
    {
        public const string EvalSheet = "HomeChatEval", EvalTimes = "HomeChatEvalTimes", EvalStart = "HomeChatEvalStart", EvalStop = "HomeChatEvalStop",
            EvalNow = "HomeChatEvalNow", EvalAll = "HomeChatEvalAll", EvalCompare = "HomeChatEvalCompare", EvalCloudSheet = "HomeChatEvalCloud",
            EvalCloudYes = "HomeChatEvalCloudYes", EvalReport = "HomeChatEvalReport", EvalReportText = "HomeChatEvalReportText", EvalExport = "HomeChatEvalExport",
            EvalBack = "HomeChatEvalBack", EvalNone = "HomeChatEvalNone", SetEval = "HomeChatSetEval", SlashEval = "HomeChatSlashEval";

        public static string EvalCase(string id) => "HomeChatEvalCase_" + id;
        public static string EvalKept(int i) => "HomeChatEvalKept" + N(i);
        public static string EvalPick(int i) => "HomeChatEvalPick" + N(i);
        public static string EvalOpen(int i) => "HomeChatEvalOpen" + N(i);
    }

    private TextBlock? _evalNow;
    private bool _evalHeard;
    private readonly HashSet<string> _evalChosen = [.. ChatEvalCases.Every.Select(c => c.Id)];
    private bool _evalThree;
    private Task? _evalTask;

    /// <summary>E12 A: the cases are asked in 繁中 when Leaf Studio's words are.</summary>
    private bool EvalZh => _host.Language == (DuplexScanPDF.Dsp.UiLanguages.Find("zh-TW")?.Native ?? "zh-TW");

    /// <summary>The 評測 window: the cases, 跑 3 次, 開始評測 (停止 while it runs), the kept results (E1, E2, E7, E10 A).</summary>
    internal void ShowEval()
    {
        if (!_evalHeard)
        {
            _evalHeard = true;
            _vm.Changed += _ => { if (_evalNow is { } t) t.Text = EvalNowWords(); };
        }
        var body = Stack(10, ChatLook.Text(_t("chat.eval.about"), LeafMetrics.Small, "Muted", wrap: true));
        bool running = _vm.EvalRunning;
        var cases = Stack(2);
        foreach (var c in ChatEvalCases.Every)
        {
            var box = new CheckBox
            {
                Name = Names.EvalCase(c.Id), IsChecked = _evalChosen.Contains(c.Id), IsEnabled = !running,
                Content = ChatLook.Text(c.Id + "  " + _t(c.TitleKey), LeafMetrics.Small + 1, "Text", wrap: true),
            };
            AutomationProperties.SetName(box, c.Id + " " + _t(c.TitleKey));
            box.IsCheckedChanged += (_, _) => { if (box.IsChecked == true) _evalChosen.Add(c.Id); else _evalChosen.Remove(c.Id); };
            cases.Children.Add(box);
        }
        var all = Plain(Names.EvalAll, "chat.eval.all", () =>
        {
            if (_evalChosen.Count == ChatEvalCases.Every.Count) _evalChosen.Clear();
            else _evalChosen.UnionWith(ChatEvalCases.Every.Select(c => c.Id));
            ShowEval();
        });
        all.IsEnabled = !running;
        var three = new CheckBox { Name = Names.EvalTimes, IsChecked = _evalThree, IsEnabled = !running, Content = ChatLook.Text(_t("chat.eval.three"), LeafMetrics.Small + 1, "Text", wrap: true) };
        AutomationProperties.SetName(three, _t("chat.eval.three"));
        three.IsCheckedChanged += (_, _) => _evalThree = three.IsChecked == true;
        body.Children.Add(Field(_t("chat.eval.cases"), Stack(6, cases, Row(all))));
        body.Children.Add(Stack(4, three, ChatLook.Text(_t("chat.eval.three.about"), LeafMetrics.Small, "Muted", wrap: true)));
        _evalNow = ChatLook.Text(EvalNowWords(), LeafMetrics.Small + 1, "AccentText", wrap: true);
        _evalNow.Name = Names.EvalNow;
        body.Children.Add(_evalNow);
        body.Children.Add(Row(running ? Plain(Names.EvalStop, "chat.eval.stop", () => _vm.StopEval()) : Primary(Names.EvalStart, "chat.eval.start", StartEval)));
        body.Children.Add(EvalKeptList());
        Window(Names.EvalSheet, _t("chat.eval.title"), body, 640, Primary(Names.LaterOk, "chat.v10.ok", CloseOverlay));
    }

    private string EvalNowWords() => _vm.EvalRunning ? string.Format(CultureInfo.CurrentCulture, _t("chat.eval.now"), _vm.EvalNow) : "";

    /// <summary>開始評測: a cloud model is asked about first (E5 A).</summary>
    private void StartEval()
    {
        var cases = ChatEvalCases.Every.Where(c => _evalChosen.Contains(c.Id)).ToList();
        if (cases.Count == 0) { Say("chat.eval.none"); return; }
        int times = _evalThree ? 3 : 1;
        if (_vm.EvalCloud(cases, times) is { } cloud)
        {
            var text = ChatLook.Text(string.Format(CultureInfo.CurrentCulture, _t("chat.eval.cloud.about"), cloud.Host, cloud.Requests), LeafMetrics.Body, "Text", wrap: true);
            Window(Names.EvalCloudSheet, _t("chat.eval.cloud.title"), text, 520,
                Row(Primary(Names.EvalCloudYes, "chat.eval.cloud.yes", () => RunEvalNow(cases, times, true)), Plain(Names.LaterOk, "chat.home.cancel", ShowEval)));
            return;
        }
        RunEvalNow(cases, times, false);
    }

    private void RunEvalNow(IReadOnlyList<ChatEvalCase> cases, int times, bool agreed)
    {
        var run = _vm.RunEval(cases, times, EvalZh, agreed);
        if (run.IsCompleted && run.Result.Problem is { } early) { Say(early); ShowEval(); return; }
        ShowEval();
        _evalTask = Done();
        async Task Done()
        {
            var (report, path, problem) = await run;
            if (problem is not null) { Say(problem); return; }
            if (report is not null) ShowEvalReport(report, path);
        }
    }

    /// <summary>E10 A: the kept results, newest first; two picked: 比較.</summary>
    private Control EvalKeptList()
    {
        var kept = ChatEvalReport.List(_vm.ChatFolder).Take(20).ToList();
        if (kept.Count == 0)
        {
            var none = ChatLook.Text(_t("chat.eval.kept.none"), LeafMetrics.Small, "Muted", wrap: true);
            none.Name = Names.EvalNone;
            return Field(_t("chat.eval.kept"), none);
        }
        var picked = new List<ChatEvalReport>();
        var compare = Plain(Names.EvalCompare, "chat.eval.compare", () =>
        {
            if (picked.Count == 2) ShowEvalText(ChatEvalReport.Compare(picked[1], picked[0], _t), _t("chat.eval.compare.title"), "compare");
        });
        compare.IsEnabled = false;
        var list = Stack(4);
        for (int i = 0; i < kept.Count; i++)
        {
            var (path, r) = kept[i];
            var pick = new CheckBox { Name = Names.EvalPick(i), VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(pick, _t("chat.eval.pick") + " " + N(i));
            pick.IsCheckedChanged += (_, _) =>
            {
                if (pick.IsChecked == true) picked.Add(r); else picked.Remove(r);
                compare.IsEnabled = picked.Count == 2;
            };
            string line = r.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture) + " · " + r.Model + " · "
                + string.Format(CultureInfo.CurrentCulture, _t("chat.eval.kept.rate"), r.Passed, r.Counted, r.Rate);
            var text = ChatLook.Text(line, LeafMetrics.Small + 1, "Text", wrap: true);
            text.Name = Names.EvalKept(i);
            list.Children.Add(Row(pick, text, Plain(Names.EvalOpen(i), "chat.eval.open", () => ShowEvalReport(r, path))));
        }
        return Field(_t("chat.eval.kept"), Stack(6, list, Row(compare)));
    }

    /// <summary>A result: each case, why, and the totals (E9 A).</summary>
    private void ShowEvalReport(ChatEvalReport report, string? path) => ShowEvalText(report.Markdown(_t), _t("chat.eval.report"), report.Model, path is null ? "chat.eval.notsaved" : null);

    private void ShowEvalText(string markdown, string title, string name, string? note = null)
    {
        var text = new TextBox
        {
            Name = Names.EvalReportText, Text = markdown, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            Height = 360, FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"), FontSize = LeafMetrics.Small,
        };
        AutomationProperties.SetName(text, title);
        var body = Stack(8, text);
        if (note is not null) body.Children.Add(ChatLook.Text(_t(note), LeafMetrics.Small, "Muted", wrap: true));
        Window(Names.EvalReport, title, body, 760, Row(Plain(Names.EvalExport, "chat.eval.export", () => _ = ExportEval(markdown, name)),
            Plain(Names.EvalBack, "chat.eval.back", ShowEval), Primary(Names.LaterOk, "chat.v10.ok", CloseOverlay)));
    }

    /// <summary>匯出 Markdown: where the person picks.</summary>
    private async Task ExportEval(string markdown, string name)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage) { Say("chat.eval.export.failed"); return; }
        string safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        try
        {
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = _t("chat.eval.export"), SuggestedFileName = "eval_" + safe + ".md", DefaultExtension = "md",
                FileTypeChoices = [new FilePickerFileType("Markdown") { Patterns = ["*.md"] }],
            });
            if (file is null) return;
            await using var stream = await file.OpenWriteAsync();
            await using var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false));
            await writer.WriteAsync(markdown);
            Say("chat.eval.export.done");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Say("chat.eval.export.failed"); }
    }

    /// <summary>/評測 or /eval opens the window. True when it was one.</summary>
    private bool EvalCommand(string typed)
    {
        if (typed.Trim().ToLowerInvariant() is not ("/評測" or "/eval")) return false;
        _input.Text = "";
        _slash.IsVisible = false;
        ShowEval();
        return true;
    }

    /// <summary>/評測 in the list of commands when what is typed begins it.</summary>
    private void EvalSlash(string typed)
    {
        if (!typed.StartsWith('/') || typed.Any(char.IsWhiteSpace)) return;
        string w = typed[1..].ToLowerInvariant();
        if (!("評測".StartsWith(w, StringComparison.Ordinal) || "eval".StartsWith(w, StringComparison.Ordinal))) return;
        _slash.Children.Add(ChatLook.Button(Names.SlashEval, _t("chat.eval.cmd"), new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10,
            Children = { ChatLook.Text("/評測", LeafMetrics.Small + 1, "AccentText", FontWeight.SemiBold), ChatLook.Text(_t("chat.eval.cmd"), LeafMetrics.Small + 1) },
        }, "row", () => { _input.Text = ""; _slash.IsVisible = false; ShowEval(); }));
    }

}
