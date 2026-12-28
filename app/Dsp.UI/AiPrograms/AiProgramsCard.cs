extern alias leafcore;

using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;
using leafcore::Leaf.Bridge;

namespace DuplexScanPDF.Shell.UI.AiPrograms;

/// <summary>S6.82 (K5 A), S6.82c (F5 A): 設定 → AI 程式: the switch and what it means, whether a program may ask while it is off, the
/// programs never asked about again, the AI task manager's switch and its button. The paired programs, the ones on this computer, the
/// dock and the record are in the AI task manager (<see cref="AiManagerWindow"/>).</summary>
internal sealed class AiProgramsCard : UserControl
{
    public static class Names
    {
        public const string Card = "AiCard", On = "Ai_on", Off = "Ai_off", State = "AiState", Error = "AiError", How = "AiHow", Bell = "AiBell", Never = "AiNever",
            ManagerOn = "AiManager_on", ManagerOff = "AiManager_off", OpenManager = "AiOpenManager";
        public static string AskAgain(int i) => "AiAskAgain" + i.ToString(CultureInfo.InvariantCulture);
    }

    private readonly AiPrograms _ai;
    private readonly Func<string, string> _t;
    private readonly UiPrefs _prefs;
    private readonly bool _english;
    private readonly string _exe;
    private readonly Action _open;
    private readonly StackPanel _top = new() { Spacing = 8 }, _manager = new() { Spacing = 8 };
    private readonly TextBlock _error;
    private object? _shown;

    public AiProgramsCard(AiPrograms ai, Func<string, string> text, UiPrefs prefs, bool english, string exe, Action openManager)
    {
        (_ai, _t, _prefs, _english, _exe, _open) = (ai, text, prefs, english, exe, openManager);
        _error = RecordsUi.Label(Names.Error, "", wrap: true, token: "Warn");
        _error.IsVisible = false;
        Content = new StackPanel
        {
            Spacing = 12, Children = { RecordsUi.Label("", text("ai.about"), LeafMetrics.Small, wrap: true, token: "Muted"), _top, _error, _manager },
        };
        Build();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _ai.Changed += Build;
        _ai.CouldNotSave += NotSaved;
        Build();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _ai.Changed -= Build;
        _ai.CouldNotSave -= NotSaved;
        base.OnDetachedFromVisualTree(e);
    }

    private string F(string key, params object?[] values) => string.Format(CultureInfo.InvariantCulture, _t(key), values);

    private void NotSaved()
    {
        _error.Text = _t("error.write");
        _error.IsVisible = true;
        _shown = null;
    }

    /// <summary>Only what changed is built again, so that the focus stays. After 取消 the switch goes back to what holds.</summary>
    public void Build()
    {
        int paired = _ai.Pairings.Count, connected = _ai.Connected.Count;
        var never = _ai.NeverAsk;
        object now = (_ai.On, _ai.State, paired, connected, _ai.BellOn, _ai.ManagerOn, string.Join("|", never));
        if (now.Equals(_shown) && Shows(Names.On, _ai.On) && Shows(Names.ManagerOn, _ai.ManagerOn)) return;
        _shown = now;
        _top.Children.Clear();
        _top.Children.Add(RecordsUi.Label("", _t("ai.switch"), wrap: true));
        _top.Children.Add(Switch("ai", Names.On, Names.Off, _ai.On, on =>
        {
            if (on) _ = _ai.TurnOn();
            else _ai.TurnOff();
        }));
        string state = !_ai.On ? _t("ai.state.off") : _ai.State is BridgeState.InUse or BridgeState.Failed ? _t("ai.state.failed") : F("ai.state.on", paired, connected);
        _top.Children.Add(RecordsUi.Label(Names.State, state, wrap: true));
        var how = new SelectableTextBlock { Name = Names.How, Text = F("ai.howto", "\"" + _exe + "\""), FontSize = LeafMetrics.Small, TextWrapping = TextWrapping.Wrap };
        how[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        _top.Children.Add(how);
        var bell = RecordsUi.Check(Names.Bell, _t("ai.bell"));
        bell.IsChecked = _ai.BellOn;
        bell.IsCheckedChanged += (_, _) => _ai.SetBell(bell.IsChecked == true);
        ToolTip.SetTip(bell, _t("ai.bell.tip"));
        _top.Children.Add(bell);
        if (never.Count > 0)
        {
            var list = new StackPanel { Name = Names.Never, Spacing = 4, Children = { RecordsUi.Label("", _t("ai.never"), LeafMetrics.Small, wrap: true, token: "Muted") } };
            for (int i = 0; i < never.Count; i++)
            {
                string name = never[i];
                list.Children.Add(RecordsUi.Wrap(RecordsUi.Label("", name), RecordsUi.Button(Names.AskAgain(i), _t("ai.never.again"), LeafButtonKind.Secondary, _prefs, _english, () => _ai.AskAgain(name))));
            }
            _top.Children.Add(list);
        }
        _manager.Children.Clear();
        _manager.Children.Add(RecordsUi.Label("", _t("ai.mgr.title"), wrap: true));
        _manager.Children.Add(RecordsUi.Label("", _t("ai.mgr.about"), LeafMetrics.Small, wrap: true, token: "Muted"));
        _manager.Children.Add(Switch("ai-manager", Names.ManagerOn, Names.ManagerOff, _ai.ManagerOn, on =>
        {
            if (on) _ = _ai.TurnManagerOn();
            else _ai.SetManager(false);
        }));
        _manager.Children.Add(RecordsUi.Wrap(RecordsUi.Button(Names.OpenManager, _t("ai.mgr.show"), LeafButtonKind.Secondary, _prefs, _english, _open)));
    }

    private readonly Dictionary<string, RadioButton> _switches = [];

    private bool Shows(string name, bool on) => _switches.TryGetValue(name, out var b) && b.IsChecked == on;

    private WrapPanel Switch(string group, string onName, string offName, bool isOn, Action<bool> set)
    {
        var on = new RadioButton { Name = onName, GroupName = group, Content = _t("settings.on"), IsChecked = isOn };
        var off = new RadioButton { Name = offName, GroupName = group, Content = _t("settings.off"), IsChecked = !isOn };
        on.IsCheckedChanged += (_, _) => { if (on.IsChecked == true) set(true); };
        off.IsCheckedChanged += (_, _) => { if (off.IsChecked == true) set(false); };
        _switches[onName] = on;
        return RecordsUi.Wrap(on, off);
    }
}
