using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.65 (spec _handoff/S6_65_MODEL_DOWNLOAD_SPEC_zh_TW.md): "Leaf 官方模型" at the top of 模型管理: what each is for, 下載, how far, 暫停,
/// 繼續, 清除未完成的檔案, 更新清單.</summary>
public sealed partial class HomeChatView
{
    public static partial class Names
    {
        public const string Official = "HomeChatOfficial", OfficialRefresh = "HomeChatOfficialRefresh", OfficialDate = "HomeChatOfficialDate",
            OfficialSure = "HomeChatOfficialSure", OfficialSureOk = "HomeChatOfficialSureOk";
        public static string OfficialRow(int i) => "HomeChatOfficialRow" + N(i);
        public static string OfficialGet(int i) => "HomeChatOfficialGet" + N(i);
        public static string OfficialPause(int i) => "HomeChatOfficialPause" + N(i);
        public static string OfficialClean(int i) => "HomeChatOfficialClean" + N(i);
        public static string OfficialUse(int i) => "HomeChatOfficialUse" + N(i);
        public static string OfficialCheck(int i) => "HomeChatOfficialCheck" + N(i);
        public static string OfficialState(int i) => "HomeChatOfficialState" + N(i);
        public static string GetModel(int i) => "HomeChatGetModel" + N(i);
    }

    private StackPanel? _official;
    private TextBlock? _officialDate;
    /// <summary>The downloads drawn as going on: their words and bars are changed in place (a button is not taken away under the pointer).</summary>
    private readonly Dictionary<int, (TextBlock Words, ProgressBar Bar)> _officialLive = [];
    private int _officialTurn;
    /// <summary>Which downloads, in which state, the rows were drawn from.</summary>
    private string _officialFrom = "";

    private string OfficialStates() => string.Join(' ', _vm.Downloads.All.Where(d => d.Model is not null).Select(d => d.Id + d.State));

    /// <summary>Reads the models below again (a download is finished).</summary>
    private Func<Task>? _modelsAgain;

    private bool ModelsOpen => _windowPanel?.Name == Names.ModelsSheet && _official is not null;

    private Control OfficialSection()
    {
        _official = new StackPanel { Name = Names.Official, Spacing = 8 };
        _officialDate = ChatLook.Text("", LeafMetrics.Small, "Muted");
        _officialDate.Name = Names.OfficialDate;
        var refresh = Plain(Names.OfficialRefresh, "chat.official.refresh", () => Explain("model", () => Run(RefreshOfficial)));
        var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 10 };
        _officialDate.VerticalAlignment = VerticalAlignment.Center;
        head.Children.AddRange([ChatLook.Text(_t("chat.official.title"), LeafMetrics.Small + 1, "Text", FontWeight.SemiBold), Col(_officialDate, 1), Col(refresh, 2)]);
        Run(DrawOfficial);
        return Stack(8, head, _official, ChatLook.Rule());
    }

    private async Task RefreshOfficial()
    {
        if (!ModelsOpen) await ShowModelsNow("all");
        try
        {
            var list = await _vm.RefreshModels();
            if (list.Skipped > 0) Say("chat.official.skipped", list.Skipped);
            else Say("chat.official.refreshed");
        }
        catch (OperationCanceledException) { return; }
        catch (WebProblem p) { Say(Told(p.Key) ?? p.Key); return; }
        await DrawOfficial();
    }

    /// <summary>The connection's own words, as they fit here.</summary>
    private static string? Told(string key) => key is "chat.web.unreachable" or "chat.web.timeout" ? "chat.official.offline" : key == "chat.web.bad" ? "chat.official.badlist" : null;

    private async Task DrawOfficial()
    {
        if (_official is not { } list) return;
        int turn = ++_officialTurn;
        IReadOnlyList<OfficialModel> models;
        string from;
        // one that ended while the files were looked at: looked at again
        do
        {
            from = OfficialStates();
            models = await _vm.Official();
            if (turn != _officialTurn || !ReferenceEquals(list, _official)) return;
        }
        while (from != OfficialStates());
        _officialFrom = from;
        if (_officialDate is { } date)
            date.Text = string.Format(CultureInfo.CurrentCulture, _t("chat.official.date"), _vm.MoreModels is { Updated.Length: > 0 } more ? more.Updated : ModelCatalog.BuiltIn.Updated);
        list.Children.Clear();
        _officialLive.Clear();
        var downloads = _vm.Downloads.All;
        for (int i = 0; i < models.Count; i++)
            list.Children.Add(OfficialRow(i, models[i], downloads.FirstOrDefault(d => d.Model is not null && string.Equals(d.Path, models[i].Path, StringComparison.OrdinalIgnoreCase))));
    }

    private static Button Left(Button b)
    {
        b.HorizontalAlignment = HorizontalAlignment.Left;
        return b;
    }

    private static string Gb(long bytes) => (bytes / 1e9).ToString("0.00", CultureInfo.InvariantCulture);

    private static string Time(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Min(seconds, 359_999));
        return t.TotalHours >= 1 ? ((int)t.TotalHours).ToString(CultureInfo.InvariantCulture) + t.ToString(@"\:mm\:ss", CultureInfo.InvariantCulture)
            : t.ToString(@"m\:ss", CultureInfo.InvariantCulture);
    }

    private string F(string key, params object[] args) => string.Format(CultureInfo.CurrentCulture, _t(key), args);

    /// <summary>How a model's download stands, in words (also in the list of downloads).</summary>
    private string ModelWords(ChatDownload d)
    {
        long size = d.Model!.SizeBytes;
        static string Percent(long done, long all) => Math.Floor(100.0 * done / all).ToString(CultureInfo.InvariantCulture);
        return d.State switch
        {
            "running" => F("chat.official.progress", Percent(d.Done, size), Gb(d.Done), Gb(size), (d.Speed / 1e6).ToString("0.0", CultureInfo.InvariantCulture))
                + (d.Speed > 1000 ? " · " + F("chat.official.left", Time((size - d.Done) / d.Speed)) : ""),
            "verifying" => F("chat.official.verifying", Percent(d.Checked, size)),
            "paused" => F("chat.official.paused", Gb(d.Done), Gb(size)),
            "failed" => F(d.Problem ?? "chat.official.write", d.Detail),
            _ => _t("chat.official.ready"),
        };
    }

    private Control OfficialRow(int i, OfficialModel o, ChatDownload? d)
    {
        var m = o.Model;
        // the file that was not the model is gone
        if (d is { State: "failed", Problem: "chat.official.other" } && !o.Ready && !o.Other) d = null;
        string name = m.DisplayName + " " + m.Quantization;
        bool current = _vm.Prefs.Model == (m.BuiltIn ? m.Filename : o.Path), active = d is { Active: true };
        var title = Row(ChatLook.Text(name, LeafMetrics.Body, "Text", FontWeight.SemiBold));
        string badge = !m.BuiltIn ? "extra" : m.IsRecommended ? "best" : m.DownloadUrl is null ? "old" : "small";
        title.Children.Add(ChatLook.Tag(_t("chat.official." + badge), m.IsRecommended ? "AccentSoft" : "Hover", m.IsRecommended ? "AccentText" : "Muted"));
        if (!m.BuiltIn && m.BadgeText.Length > 0) title.Children.Add(ChatLook.Tag(m.BadgeText, "Hover", "Muted"));
        if (current && o.Ready) title.Children.Add(ChatLook.Tag(_t("chat.v10.model.inuse"), "AccentSoft", "AccentText"));
        string notes = m.BuiltIn ? _t("chat.official.note." + m.Id) : m.Notes;
        var words = Stack(2, title);
        if (notes.Length > 0) words.Children.Add(ChatLook.Text(notes, LeafMetrics.Small, "Muted", wrap: true));
        words.Children.Add(ChatLook.Text(F("chat.official.line", Gb(m.SizeBytes), m.RecommendedRamGb), LeafMetrics.Small, "Muted", wrap: true));

        // a file of that name that is not the model (its size, or it was read and is not)
        bool other = !active && (o.Other || o.Ready && d is { State: "failed", Problem: "chat.official.other" });
        bool ready = o.Ready && !other && !active;
        string state = d is not null && (active || d.State is "failed" || d.State == "paused" && o.Part > 0) ? ModelWords(d)
            : other ? _t("chat.official.other") : ready ? _t("chat.official.ready")
            : o.Part > 0 ? F("chat.official.paused", Gb(Math.Min(o.Part, m.SizeBytes)), Gb(m.SizeBytes)) : "";
        var said = ChatLook.Text(state, LeafMetrics.Small, d is { State: "failed" } || other ? "Red" : ready ? "AccentText" : "Text", wrap: true);
        said.Name = Names.OfficialState(i);
        said.IsVisible = state.Length > 0;
        var bar = new ProgressBar { Minimum = 0, Maximum = 1, Height = 4, IsVisible = active };
        AutomationProperties.SetName(bar, name);
        words.Children.Add(said);
        words.Children.Add(bar);

        var actions = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6 };
        Button Action(string id, string key, Action act, bool main = false)
        {
            var b = main ? Primary(id, key, act) : Plain(id, key, act);
            AutomationProperties.SetName(b, _t(key) + " " + name);
            actions.Children.Add(b);
            return b;
        }
        if (active)
        {
            int id = d!.Id;
            Action(Names.OfficialPause(i), "chat.official.pause", () => _vm.Downloads.Cancel(id));
            _officialLive[id] = (said, bar);
            Progress(d, said, bar);
        }
        else
        {
            if (ready && !current && o.Usable) Action(Names.OfficialUse(i), "chat.official.use", () => Run(() => UseOfficial(o)), main: true);
            if (ready) Action(Names.OfficialCheck(i), "chat.official.check", () => Run(() => Get(m, check: true)), main: !o.Usable);
            else if (m.DownloadUrl is not null)
            {
                if (other) Action(Names.OfficialGet(i), "chat.official.again", () => Sure("chat.official.again", F("chat.official.again.sure", m.Filename), () => Explain("model", () => Run(() => Get(m, replace: true)))));
                else Action(Names.OfficialGet(i), o.Part > 0 ? "chat.official.resume" : "chat.official.get", () =>
                {
                    // all there already: only read, no connection
                    if (o.Part == m.SizeBytes) Run(() => Get(m));
                    else Explain("model", () => Run(() => Get(m)));
                }, main: m.IsRecommended || o.Part > 0);
            }
            if (o.Part > 0) Action(Names.OfficialClean(i), "chat.official.clean", () => Sure("chat.official.clean", F("chat.official.clean.sure", name), () => Run(async () =>
            {
                if (!await _vm.ClearModelPart(m)) Say("chat.official.write");
                await ShowModelsNow("all");
            })));
        }
        if (actions.Children.Count > 0) words.Children.Add(actions);
        var panel = ChatLook.Panel(words, 14, "Side");
        panel.Padding = new Avalonia.Thickness(14, 10);
        panel.Name = Names.OfficialRow(i);
        return panel;
    }

    private void Progress(ChatDownload d, TextBlock words, ProgressBar bar)
    {
        words.Text = ModelWords(d);
        words.IsVisible = true;
        bar.Value = (double)(d.State == "verifying" ? d.Checked : d.Done) / d.Model!.SizeBytes;
    }

    /// <summary>Asks before something goes; 取消 goes back to the models.</summary>
    private void Sure(string title, string words, Action go) =>
        Window(Names.OfficialSure, _t(title), ChatLook.Text(words, LeafMetrics.Body, "Text", wrap: true), 500,
            Row(Plain(Names.LaterOk, "chat.v10.cancel", () => ShowModels()), Primary(Names.OfficialSureOk, title, go)));

    private async Task Get(CatalogModel m, bool check = false, bool replace = false)
    {
        if (await _vm.GetModel(m, check, replace) is { } problem) Say(problem);
        if (ModelsOpen) await DrawOfficial(); else await ShowModelsNow("all");
    }

    private async Task UseOfficial(OfficialModel o)
    {
        if (!await _vm.UseOfficial(o)) Say("settings.chat.savefailed");
        else SayUsed(o.Model.Filename, o.Model.DisplayName + " " + o.Model.Quantization);
        ShowCounts();
        await DrawOfficial();
        if (_modelsAgain is { } again) await again();
    }

    /// <summary>The model is chosen; one that is weak at tools says so (only words: nothing is turned off).</summary>
    internal void SayUsed(string file, string name) =>
        Say(ModelCatalog.BuiltIn.Models.Any(m => m.Filename == file && !m.Capabilities.Contains("tool_calling")) ? "chat.official.weak" : "chat.v10.model.chosen", name);

    /// <summary>A download went on or ended (on the window's thread).</summary>
    private void OfficialChanged()
    {
        if (!ModelsOpen) return;
        if (_officialFrom == OfficialStates())
        {
            foreach (var d in _vm.Downloads.All.Where(d => d.Active))
                if (_officialLive.TryGetValue(d.Id, out var live)) Progress(d, live.Words, live.Bar);
            return;
        }
        Run(async () =>
        {
            await DrawOfficial();
            if (_modelsAgain is { } again) await again();
            await CountModels();
        });
    }
}
