using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Design;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.UI;

/// <summary>ACCOUNT_MENU segment 2 (spec _handoff/ACCOUNT_MENU_S2_SPEC_zh_TW.md, B1-B8 all A, the user 2026-12-29): Leaf Chat's
/// 系統設定 window is now three cards on the 設定 page after the 模型 card (B1 A): 一般, 硬體與效能, 取樣. Every change is saved at
/// once, as on the rest of the page; the system message when the box is left (B2 A). 外觀 is only in 外觀, Context and threads only
/// on the 模型 card, the language only in 語言 (B3 A). Choices of a few values are pills, numbers that are typed stay number boxes
/// drawn like the page's (B5 A). A button that opens one of Leaf Chat's own windows goes back to Leaf Chat and opens it there.</summary>
public sealed partial class ShellView
{
    /// <summary>The Leaf Chat cards on the 設定 page, by the tab of the old window ("" the 模型 card).</summary>
    private readonly Dictionary<string, Border> _chatCards = [];

    internal static class ChatCardNames
    {
        public const string Model = "ChatSettingsCard", General = "ChatCardGeneral", Hardware = "ChatCardHardware", Sampling = "ChatCardSampling";
        public static string HwConsent(bool full) => HN.SetHwConsent + (full ? "_full" : "_none");
    }

    /// <summary>B4 A: 設定 at Leaf Chat's cards; the card of <paramref name="tab"/> is brought into view and gets the focus.</summary>
    internal void OpenChatSettings(string tab)
    {
        _vm.Navigate(ShellViewModel.SettingsKey);
        string key = tab is "general" or "hardware" or "sampling" ? tab : "";
        Dispatcher.UIThread.Post(() =>
        {
            if (!_chatCards.TryGetValue(key, out var card)) return;
            card.BringIntoView(new Rect(0, 0, card.Bounds.Width, Math.Min(card.Bounds.Height, 300)));
            card.GetVisualDescendants().OfType<InputElement>().FirstOrDefault(c => c.Focusable && c.IsEffectivelyEnabled && c.IsEffectivelyVisible)?.Focus(NavigationMethod.Tab);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Back to Leaf Chat, which opens <paramref name="what"/> there (<see cref="HomeChat.HomeChatView.OpenAsked"/>).</summary>
    private void AskChat(string what)
    {
        _vm.HomeChat.Asked = what;
        _vm.Navigate(ShellViewModel.Home);
        // the page is kept between visits: the one shown opens it (a page made new opens it itself)
        if (CurrentPage is HomeChat.HomeChatView chat)
            Dispatcher.UIThread.Post(() =>
            {
                if (_vm.HomeChat.Asked is not { } asked || !ReferenceEquals(CurrentPage, chat)) return;
                _vm.HomeChat.Asked = null;
                chat.OpenAsked(asked);
            }, DispatcherPriority.Loaded);
    }

    /// <summary>The 設定 page is kept between visits: Leaf Chat's three cards are made again from what is saved now.</summary>
    private void RefreshChatCards()
    {
        if (!_chatCards.TryGetValue("general", out var first) || first.Parent is not Panel body) return;
        int at = body.Children.IndexOf(first);
        foreach (string k in new[] { "general", "hardware", "sampling" })
            if (_chatCards.TryGetValue(k, out var old)) body.Children.Remove(old);
        body.Children.InsertRange(at, ChatCards());
    }

    private IEnumerable<Control> ChatCards()
    {
        var chat = _vm.HomeChat;
        var p = chat.Prefs;
        var problem = Muted(_vm.T("settings.chat.savefailed"), LeafMetrics.Small);
        problem.IsVisible = false;
        void Save() => _ = Saved();
        async Task Saved()
        {
            bool ok;
            try { ok = await chat.SavePrefs(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { ok = false; }
            problem.IsVisible = !ok;
        }
        bool english = ShellText.EnglishBase(_vm.Language);
        Control Field(string label, params Control[] parts)
        {
            var s = new StackPanel { Spacing = 6 };
            s.Children.Add(new TextBlock { Text = label, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Body) });
            s.Children.AddRange(parts);
            return s;
        }
        CheckBox Check(string name, string key, bool on, Action<bool> set)
        {
            var c = new CheckBox { Name = name, IsChecked = on, Content = new TextBlock { Text = _vm.T(key), TextWrapping = TextWrapping.Wrap } };
            AutomationProperties.SetName(c, _vm.T(key));
            c.IsCheckedChanged += (_, _) => set(c.IsChecked == true);
            return c;
        }
        NumericUpDown Number(string name, string key, decimal min, decimal max, decimal step, decimal value, string format, Action<decimal> set)
        {
            var n = new NumericUpDown
            {
                Name = name, Minimum = min, Maximum = max, Increment = step, Value = value, FormatString = format, Width = 180, HorizontalAlignment = HorizontalAlignment.Left,
                CornerRadius = new CornerRadius(LeafMetrics.ButtonRadius), [!TemplatedControl.FontSizeProperty] = LeafType.Of(LeafMetrics.Body),
            };
            AutomationProperties.SetName(n, _vm.T(key));
            n.ValueChanged += (_, e) => { if (e.NewValue is { } v) set(Math.Clamp(v, min, max)); };
            return n;
        }
        LeafButton Push(string name, string text, Action act)
        {
            var b = new LeafButton(LeafButtonKind.Secondary, text, prefs: _vm.Prefs, english: english) { Name = name, HorizontalAlignment = HorizontalAlignment.Left };
            b.Click += (_, _) => act();
            return b;
        }
        StackPanel Line(params Control[] parts)
        {
            var s = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 8 };
            s.Children.AddRange(parts);
            return new StackPanel { Children = { s } };
        }
        Border Card(string key, string name, string title)
        {
            var c = SettingsCard(_vm.T("settings.chat") + " · " + title);
            c.Card.Name = name;
            _chatCards[key] = c.Card;
            return c.Card;
        }
        StackPanel BodyOf(Border card) => (StackPanel)card.Child!;

        // ---- 一般 (the old window's 一般, without 外觀)
        var general = Card("general", ChatCardNames.General, _vm.T("chat.v10.set.tab.general"));
        var g = BodyOf(general);
        g.Children.Add(Field(_vm.T("chat.v10.set.history"),
            Number(HN.SetHistory, "chat.v10.set.history", 0, HomeChat.ChatPrefs.MaxHistoryTurns, 1, p.HistoryTurns, "0", v => { p.HistoryTurns = (int)v; Save(); })));
        g.Children.Add(Field(_vm.T("chat.context.auto.title"), Check(HN.SetAutoCompact, "chat.context.auto", p.AutoCompact, on => { p.AutoCompact = on; Save(); }),
            Muted(_vm.T("chat.context.auto.about"), LeafMetrics.Small)));
        g.Children.Add(Field(_vm.T("chat.ghost.title"), Check(HN.SetGhost, "chat.ghost.on", p.Ghost, on => { p.Ghost = on; Save(); }),
            Muted(_vm.T("chat.ghost.about"), LeafMetrics.Small)));
        g.Children.Add(Field(_vm.T("chat.wb.title"), ChatBenchCheck(p, Check, Save),
            Muted(_vm.T("chat.wb.about"), LeafMetrics.Small)));
        var system = new TextBox
        {
            Name = HN.SetSystem, Text = p.SystemMessage, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxLength = HomeChat.ChatPrefs.MaxSystem,
            MinHeight = 90, MaxHeight = 220, CornerRadius = new CornerRadius(LeafMetrics.ButtonRadius), PlaceholderText = _vm.T("chat.v10.set.system.hint"),
        };
        AutomationProperties.SetName(system, _vm.T("chat.v10.set.system"));
        // B2 A: written when the box is left (not at every key)
        system.LostFocus += (_, _) =>
        {
            string s = system.Text ?? "";
            if (s.Length > HomeChat.ChatPrefs.MaxSystem) s = s[..HomeChat.ChatPrefs.MaxSystem];
            if (s == p.SystemMessage) return;
            p.SystemMessage = s;
            Save();
        };
        g.Children.Add(Field(_vm.T("chat.v10.set.system"), system));
        g.Children.Add(Field(_vm.T("chat.v10.set.chunk"), Muted(string.Format(CultureInfo.CurrentCulture, _vm.T("chat.v10.set.later"), "S6.45"), LeafMetrics.Small)));
        g.Children.Add(Field(_vm.T("chat.mem.set"), Muted(_vm.T("chat.mem.set.about"), LeafMetrics.Small), Line(Push(HN.SetMemory, _vm.T("chat.mem.set.open"), () => AskChat("memory")))));
        g.Children.Add(Field(_vm.T("chat.eval.set"), Muted(_vm.T("chat.eval.set.about"), LeafMetrics.Small), Line(Push(HN.SetEval, _vm.T("chat.eval.set.open"), () => AskChat("eval")))));
        var network = Check(HN.SetNetwork, "chat.net.allow", chat.Network.Allowed, on => _ = Allowed(chat.AllowNetwork(on)));
        g.Children.Add(Field(_vm.T("chat.net.title"), network, Muted(_vm.T("chat.net.about"), LeafMetrics.Small)));
        var commands = Check(HN.SetCommands, "chat.cmd.allow", chat.Commands.Allowed, on => { if (on != chat.Commands.Allowed) _ = Allowed(chat.AllowCommands(on)); });
        // S6.72: the 工作台 can turn it on too (允許執行程式): the box follows
        void Follow(bool _) { if (commands.IsChecked != chat.Commands.Allowed) commands.IsChecked = chat.Commands.Allowed; }
        commands.AttachedToVisualTree += (_, _) => { chat.Changed -= Follow; chat.Changed += Follow; Follow(false); };
        commands.DetachedFromVisualTree += (_, _) => chat.Changed -= Follow;
        g.Children.Add(Field(_vm.T("chat.cmd.title"), commands, Muted(_vm.T("chat.cmd.about"), LeafMetrics.Small)));
        var engine = Muted(_vm.T("chat.voice.engine.finding"), LeafMetrics.Small);
        engine.Name = HN.SetVoice;
        _ = FindVoice();
        async Task FindVoice()
        {
            var found = await chat.FindDictation();
            engine.Text = found is null ? _vm.T("chat.voice.engine.none") : string.Format(CultureInfo.CurrentCulture, _vm.T("chat.voice.engine"), found.Name);
        }
        g.Children.Add(Field(_vm.T("chat.voice.title"), Muted(_vm.T("chat.voice.about"), LeafMetrics.Small), Muted(_vm.T("chat.talk.about"), LeafMetrics.Small), engine));
        g.Children.Add(Field(_vm.T("chat.v10.set.backup"), Muted(_vm.T("chat.backup.about"), LeafMetrics.Small),
            Line(Push(HN.BackupExport, _vm.T("chat.backup.export"), () => AskChat("backup.export")), Push(HN.BackupImport, _vm.T("chat.backup.import"), () => AskChat("backup.import")))));
        async Task Allowed(Task<bool> saving) { if (!await saving) problem.IsVisible = true; }

        // ---- 硬體與效能 (Context and threads are on the 模型 card)
        var hardware = Card("hardware", ChatCardNames.Hardware, _vm.T("chat.v10.set.tab.hardware"));
        var h = BodyOf(hardware);
        var gpu = new Slider { Name = HN.SetGpu, Minimum = -1, Maximum = 99, TickFrequency = 1, IsSnapToTickEnabled = true, Value = p.GpuLayers, MaxWidth = 420, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(gpu, _vm.T("chat.v10.set.gpu"));
        var gpuLabel = new TextBlock { FontWeight = FontWeight.SemiBold, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Body) };
        gpuLabel[!TextBlock.ForegroundProperty] = Res("NcAccent");
        void GpuText() => gpuLabel.Text = (int)gpu.Value switch
        {
            -1 => _vm.T("chat.v10.set.gpu.auto"), 0 => _vm.T("chat.v10.set.gpu.cpu"),
            var n => string.Format(CultureInfo.CurrentCulture, _vm.T("chat.v10.set.gpu.n"), n),
        };
        GpuText();
        gpu.ValueChanged += (_, _) =>
        {
            GpuText();
            int layers = Math.Clamp((int)gpu.Value, -1, 99);
            if (layers == p.GpuLayers) return;
            p.GpuLayers = layers;
            Save();
        };
        h.Children.Add(Field(_vm.T("chat.v10.set.gpu"), gpuLabel, gpu, Muted(_vm.T("chat.v10.set.gpu.note"), LeafMetrics.Small)));
        h.Children.Add(Field(_vm.T("chat.v10.set.maxtokens"),
            Number(HN.SetMaxTokens, "chat.v10.set.maxtokens", 0, HomeChat.ChatPrefs.MaxMaxTokens, 128, p.MaxTokens, "0", v => { p.MaxTokens = (int)v; Save(); }),
            Muted(_vm.T("chat.v10.set.maxtokens.note"), LeafMetrics.Small)));
        // B5 A: two pills instead of the drop-down; not asked yet stays not asked (neither pill) until one is chosen
        h.Children.Add(Field(_vm.T("chat.v10.set.hw"), Choice(null, "lc-hw", [
            (ChatCardNames.HwConsent(true), _vm.T("chat.v10.set.hw.full"), p.HardwareConsent == true, (Action)(() => { p.HardwareConsent = true; Save(); })),
            (ChatCardNames.HwConsent(false), _vm.T("chat.v10.set.hw.none"), p.HardwareConsent == false, () => { p.HardwareConsent = false; Save(); })])));
        var fields = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 12 };
        foreach (string f in HomeChat.ChatPrefs.HardwareFields)
        {
            string field = f;
            var c = Check(HN.SetHw(f), "chat.v10.hw.field." + f, p.HardwareShown.Contains(f), on => { if (on) p.HardwareShown.Add(field); else p.HardwareShown.Remove(field); Save(); });
            AutomationProperties.SetName(c, _vm.T("chat.v10.hw.field." + f) + " " + _vm.T("chat.v10.set.hw.show"));
            fields.Children.Add(c);
        }
        h.Children.Add(Field(_vm.T("chat.v10.set.hw.fields"), fields));
        h.Children.Add(Muted(_vm.T("chat.v10.set.restart"), LeafMetrics.Small));

        // ---- 取樣
        var sampling = Card("sampling", ChatCardNames.Sampling, _vm.T("chat.v10.set.tab.sampling"));
        var sp = BodyOf(sampling);
        var follow = Check(HN.SetTempPreset, "chat.v10.set.temp.preset", p.Temperature is null, _ => { });
        var temp = Number(HN.SetTemp, "chat.v10.set.temp", 0, 2, 0.05m, (decimal)p.TemperatureNow, "0.00", v =>
        {
            if (follow.IsChecked == true) return;
            p.Temperature = (double)v;
            Save();
        });
        temp.IsEnabled = follow.IsChecked != true;
        follow.IsCheckedChanged += (_, _) =>
        {
            temp.IsEnabled = follow.IsChecked != true;
            p.Temperature = follow.IsChecked == true ? null : (double)Math.Clamp(temp.Value ?? 0.6m, 0, 2);
            Save();
        };
        var quick = new List<Control>();
        decimal[] values = [0.10m, 0.20m, 0.55m];
        for (int i = 0; i < values.Length; i++)
        {
            decimal v = values[i];
            quick.Add(Push(HN.SetQuick(i), _vm.T("chat.v10.set.quick." + i.ToString(CultureInfo.InvariantCulture)), () =>
            {
                follow.IsChecked = false;
                temp.Value = v;
            }));
        }
        sp.Children.Add(Field(_vm.T("chat.v10.set.quick"), Line([.. quick])));
        sp.Children.Add(Field(_vm.T("chat.v10.set.temp"), follow, temp));
        sp.Children.Add(Field(_vm.T("chat.v10.set.repeat"),
            Number(HN.SetRepeat, "chat.v10.set.repeat", (decimal)HomeChat.ChatPrefs.MinRepeat, (decimal)HomeChat.ChatPrefs.MaxRepeat, 0.01m, (decimal)p.RepeatPenalty, "0.00",
                v => { p.RepeatPenalty = (double)v; Save(); }),
            Muted(_vm.T("chat.v10.set.repeat.note"), LeafMetrics.Small)));
        var clouds = new StackPanel { Name = HN.CloudRow, Spacing = 6 };
        void Clouds()
        {
            clouds.Children.Clear();
            for (int i = 0; i < chat.Network.Clouds.Count; i++)
            {
                var c = chat.Network.Clouds[i];
                var edit = Push(HN.CloudItem(i), c.Name + " · " + c.Host + " · " + c.Model, () => AskChat("cloud:" + c.Id));
                var remove = Push(HN.CloudRemove(i), _vm.T("chat.cloud.remove"), () => _ = Remove(c.Id));
                AutomationProperties.SetName(remove, _vm.T("chat.cloud.remove") + " " + c.Name);
                clouds.Children.Add(Line(edit, remove));
            }
            var add = Push(HN.CloudAdd, _vm.T("chat.cloud.add"), () => AskChat("cloud.add"));
            add.IsEnabled = chat.Network.Clouds.Count < HomeChat.ChatNetwork.MaxClouds;
            clouds.Children.Add(add);
        }
        async Task Remove(string id)
        {
            if (!await chat.RemoveCloud(id)) problem.IsVisible = true;
            Clouds();
        }
        Clouds();
        sp.Children.Add(Field(_vm.T("chat.v10.set.cloud"), Muted(_vm.T("chat.cloud.about"), LeafMetrics.Small), clouds));
        sp.Children.Add(problem);
        return [general, hardware, sampling];
    }
}
