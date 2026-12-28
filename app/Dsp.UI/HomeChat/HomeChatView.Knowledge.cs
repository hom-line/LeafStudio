using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.46: 📖 知識庫 on the chat bar (K7 A), the cards under an answer (K5 A) and the 知識庫 panel (K8 A).</summary>
public sealed partial class HomeChatView
{
    public static partial class Names
    {
        public const string KbSheet = "HomeChatKbSheet", KbOn = "HomeChatKbOn", KbNotes = "HomeChatKbNotes", KbArtifacts = "HomeChatKbArtifacts",
            KbSources = "HomeChatKbSources", KbRebuild = "HomeChatKbRebuild", KbTryBox = "HomeChatKbTryBox", KbTry = "HomeChatKbTry", KbTryList = "HomeChatKbTryList",
            KbCount = "HomeChatKbCount", KbProject = "HomeChatKbProject";
        public static string Cites(int line) => "HomeChatCites" + N(line);
        public static string Cite(int line, int n) => "HomeChatCite" + N(line) + "_" + N(n);
        public static string CiteRef(int line, int n) => "HomeChatCiteRef" + N(line) + "_" + N(n);
        public static string CiteMore(int line) => "HomeChatCiteMore" + N(line);
        public static string KbNote(int line) => "HomeChatKbNote" + N(line);
        // S6.LH2
        public static string LongNote(int line) => "HomeChatLongNote" + N(line);
        public static string LongCompact(int line) => "HomeChatLongCompact" + N(line);
        public static string KbTried(int n) => "HomeChatKbTried" + N(n);
    }

    private (int Notes, int Artifacts, int Sources)? _kbCount;
    private DateTime _kbAsked = DateTime.MinValue;
    private bool _kbCounting;

    /// <summary>📖 as it is: lit when on and it can give passages; grey (K2 A) when there is no project open to Leaf Chat; its name says why.</summary>
    private void ShowKb()
    {
        bool on = _vm.Prefs.Knowledge;
        string? blocked = _vm.KnowledgeBlocked;
        bool lit = on && blocked is null;
        _kbButton.Content = ChatIcons.Of("book", 17, lit ? "Accent" : "Muted");
        if (lit) _kbButton[!Avalonia.Controls.Primitives.TemplatedControl.BackgroundProperty] = ChatLook.Res("AccentSoft");
        else _kbButton.Background = Brushes.Transparent;
        _kbButton.Opacity = blocked is null ? 1 : 0.6;
        string name = _t(on ? "chat.kb.toggle.on" : "chat.kb.toggle.off") + (on && blocked is not null ? " " + _t(blocked) : "");
        AutomationProperties.SetName(_kbButton, name);
        ToolTip.SetTip(_kbButton, name);
        // agy S6.46 #9: no project open to Leaf Chat: no count
        if (blocked is not null) _kbCount = null;
        _footKb.Text = _kbCount is { } c ? (c.Notes + c.Artifacts + c.Sources).ToString(CultureInfo.InvariantCulture) : "—";
        if (blocked is null && DateTime.UtcNow - _kbAsked > TimeSpan.FromSeconds(3)) Run(() => CountKb());
    }

    private Task _kbTask = Task.CompletedTask;

    /// <summary>The count of the open project's knowledge base for the side bar (asked at most every 3 seconds by ShowKb, one at a time);
    /// <paramref name="fresh"/>: after the one going on, once more (the panel, 重建索引).</summary>
    private async Task CountKb(bool fresh = false)
    {
        if (_kbCounting)
        {
            if (!fresh) return;
            await _kbTask;
        }
        _kbTask = Count();
        await _kbTask;

        async Task Count()
        {
            _kbCounting = true;
            _kbAsked = DateTime.UtcNow;
            try
            {
                var count = _vm.Tools is { Ready: true } tools && _vm.KnowledgeBlocked is null ? await tools.KnowledgeCount(CancellationToken.None) : null;
                _kbCount = count;
                _footKb.Text = count is { } c ? (c.Notes + c.Artifacts + c.Sources).ToString(CultureInfo.InvariantCulture) : "—";
            }
            finally { _kbCounting = false; }
        }
    }

    /// <summary>K5 A: under an answer: why 📖 gave nothing, the cards it cites (by number), and the others folded.</summary>
    private Control Cites(int i, ChatLine line)
    {
        var panel = new StackPanel { Name = Names.Cites(i), Spacing = 6 };
        // S6.LH2 (C2, C5, C8 A): the conversation is long: what was not sent or done, and 壓縮 (it asks first, as /compact does)
        if (line.ContextNote.Length > 0 && !line.Streaming)
        {
            var note = ChatLook.Text(line.ContextNote, LeafMetrics.Small, "Muted", wrap: true);
            note.Name = Names.LongNote(i);
            panel.Children.Add(note);
            if (line.ContextCompact && i == _vm.Lines.Count - 1)
            {
                var compact = Plain(Names.LongCompact(i), "chat.compact.go", ShowCompact);
                compact.HorizontalAlignment = HorizontalAlignment.Left;
                compact.IsEnabled = !_vm.Answering;
                panel.Children.Add(compact);
            }
        }
        if (line.KnowledgeNote.Length > 0)
        {
            var note = ChatLook.Text(line.KnowledgeNote, LeafMetrics.Small, "Muted", wrap: true);
            note.Name = Names.KbNote(i);
            panel.Children.Add(note);
        }
        if (line.Citations.Count == 0) return panel;
        var cited = line.Streaming ? [] : line.Citations.Where(c => c.Cited).ToList();
        var other = line.Citations.Where(c => !cited.Contains(c)).ToList();
        if (cited.Count > 0)
        {
            panel.Children.Add(ChatLook.IconText("book", _t("chat.kb.cited"), LeafMetrics.Small, "Muted"));
            foreach (var c in cited) panel.Children.Add(Card(i, line, c));
        }
        if (other.Count > 0)
        {
            var list = new StackPanel { Spacing = 6 };
            foreach (var c in other) list.Children.Add(Card(i, line, c));
            panel.Children.Add(new Expander
            {
                Name = Names.CiteMore(i), IsExpanded = false, HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(12), Content = list,
                Header = string.Format(CultureInfo.CurrentCulture, _t(cited.Count > 0 ? "chat.kb.more" : "chat.kb.found"), other.Count),
            });
        }
        return panel;
    }

    private Control Card(int i, ChatLine line, ChatCitation c)
    {
        string kind = _t("chat.kb.kind." + c.Kind) + (c.Page > 0 ? "・" + string.Format(CultureInfo.CurrentCulture, _t("chat.kb.page"), c.Page) : "");
        var head = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6 };
        head.Children.Add(ChatLook.Tag("[" + c.N.ToString(CultureInfo.InvariantCulture) + "]", "AccentSoft", "AccentText"));
        head.Children.Add(ChatLook.Text(c.Title.Length > 0 ? c.Title : kind, LeafMetrics.Body, "Text", FontWeight.SemiBold));
        head.Children.Add(ChatLook.Text(kind, LeafMetrics.Small, "Muted"));
        if (c.Cited && !line.Streaming) head.Children.Add(ChatLook.Tag(_t("chat.kb.cited.tag"), "Hover", "Muted"));
        if (c.State.Length > 0) head.Children.Add(ChatLook.Tag(_t("chat.kb.state." + c.State), "Hover", "Red"));
        string snippet = c.Text.ReplaceLineEndings(" ");
        if (snippet.Length > 160) snippet = snippet[..(char.IsHighSurrogate(snippet[159]) ? 159 : 160)] + "…";
        var words = ChatLook.Text(snippet, LeafMetrics.Small, "Muted", wrap: true);
        var card = ChatLook.Button(Names.Cite(i, c.N), "[" + c.N.ToString(CultureInfo.InvariantCulture) + "] " + c.Title + "（" + kind + "）" +
            (c.State.Length > 0 ? " " + _t("chat.kb.state." + c.State) : ""), Stack(4, head, words), "row", () => Run(async () =>
            {
                if (!await _vm.OpenCitation(line, c)) Say("chat.kb.open.failed");
            }));
        card.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        card.Padding = new Thickness(12, 8);
        card.CornerRadius = new CornerRadius(12);
        card[!Avalonia.Controls.Primitives.TemplatedControl.BorderBrushProperty] = ChatLook.Res("Line");
        if (c.State.Length > 0) card.Opacity = 0.6;
        card.IsEnabled = c.State != "gone";
        return card;
    }

    /// <summary>[n] in an answer: its card (unfolded when it was folded) is scrolled to.</summary>
    private void ShowCite(int i, int n)
    {
        if (this.GetVisualDescendants().OfType<Expander>().FirstOrDefault(e => e.Name == Names.CiteMore(i)) is { } more
            && more.Content is Panel list && list.Children.Any(c => c.Name == Names.Cite(i, n)))
            more.IsExpanded = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (this.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => c.Name == Names.Cite(i, n)) is { } card)
            {
                card.BringIntoView();
                card.Focus();
            }
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    /// <summary>The answer's words, each [n] that has a card a small button.</summary>
    private Control CitedMarkdown(int i, ChatLine line, string shown) =>
        MarkdownView.Render(shown, _t, Copy, (lang, code) => Run(() => SaveCode(lang, code)),
            n => line.Citations.Any(c => c.N == n) ? (Names.CiteRef(i, n), () => ShowCite(i, n)) : null);

    /// <summary>K8 A: the 知識庫 panel: the project and what counts in it, which kinds count, 重建索引 and 試找 (without the model).</summary>
    internal void ShowKnowledge()
    {
        var p = _vm.Prefs;
        string? blocked = _vm.KnowledgeBlocked;
        var tools = _vm.Tools;
        var project = ChatLook.Text(blocked is null && tools?.CurrentProject is { } id
            ? string.Format(CultureInfo.CurrentCulture, _t("chat.kb.project"), tools.ProjectName(id) ?? "") : _t(blocked ?? "chat.kb.note.project"), LeafMetrics.Body, "Text", FontWeight.SemiBold, wrap: true);
        project.Name = Names.KbProject;
        var count = ChatLook.Text(_kbCount is { } c0 ? string.Format(CultureInfo.CurrentCulture, _t("chat.kb.counts"), c0.Notes, c0.Artifacts, c0.Sources) : "—", LeafMetrics.Small, "Muted");
        count.Name = Names.KbCount;
        async Task Recount()
        {
            await CountKb(fresh: true);
            count.Text = _kbCount is { } c ? string.Format(CultureInfo.CurrentCulture, _t("chat.kb.counts"), c.Notes, c.Artifacts, c.Sources) : "—";
        }
        Run(Recount);
        var on = new ToggleSwitch { Name = Names.KbOn, IsChecked = p.Knowledge, OnContent = "", OffContent = "" };
        AutomationProperties.SetName(on, _t("chat.kb.on"));
        on.IsCheckedChanged += (_, _) =>
        {
            if ((on.IsChecked == true) != p.Knowledge) _vm.ToggleKnowledge();
            ShowKb();
        };
        CheckBox Kind(string name, string key, bool value, Action<bool> set)
        {
            var box = new CheckBox { Name = name, Content = _t(key), IsChecked = value };
            AutomationProperties.SetName(box, _t(key));
            box.IsCheckedChanged += (_, _) => Run(async () =>
            {
                set(box.IsChecked == true);
                await SavedOrSay();
            });
            return box;
        }
        var kinds = Stack(4, Kind(Names.KbNotes, "chat.kb.notes", p.KnowledgeNotes, v => p.KnowledgeNotes = v),
            Kind(Names.KbArtifacts, "chat.kb.artifacts", p.KnowledgeArtifacts, v => p.KnowledgeArtifacts = v),
            Kind(Names.KbSources, "chat.kb.sources", p.KnowledgeSources, v => p.KnowledgeSources = v));
        var tryBox = Box(Names.KbTryBox, _t("chat.kb.try.tip"), "", false, ChatKnowledge.MaxQuery);
        var tried = new StackPanel { Name = Names.KbTryList, Spacing = 6 };
        var tryIt = Plain(Names.KbTry, "chat.kb.try", () => Run(async () =>
        {
            tried.Children.Clear();
            var (found, note) = await _vm.TryKnowledge(tryBox.Text ?? "");
            if (note is not null) { tried.Children.Add(ChatLook.Text(_t(note), LeafMetrics.Small, "Muted", wrap: true)); return; }
            foreach (var c in found)
            {
                var row = Stack(2, ChatLook.Text("[" + c.N.ToString(CultureInfo.InvariantCulture) + "] " + c.Title + "（" + _t("chat.kb.kind." + c.Kind) + "）", LeafMetrics.Small + 1, "Text", FontWeight.SemiBold),
                    ChatLook.Text(c.Text.ReplaceLineEndings(" "), LeafMetrics.Small, "Muted", wrap: true));
                row.Name = Names.KbTried(c.N);
                tried.Children.Add(row);
            }
        }));
        Button? rebuild = null;
        rebuild = Plain(Names.KbRebuild, "chat.kb.rebuild", () => Run(async () =>
        {
            bool ok = tools is { Ready: true } && await tools.RebuildKnowledge(CancellationToken.None);
            Say(ok ? "chat.kb.rebuilt" : "chat.kb.rebuild.failed");
            await Recount();
        }));
        rebuild.IsEnabled = tools is { Ready: true };
        var onRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        onRow.Children.Add(ChatLook.Text(_t("chat.kb.on"), LeafMetrics.Body, "Text"));
        Grid.SetColumn(on, 1);
        onRow.Children.Add(on);
        var tryRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        tryRow.Children.Add(tryBox);
        Grid.SetColumn(tryIt, 1);
        tryRow.Children.Add(tryIt);
        var body = Stack(12, project, count, onRow, ChatLook.Text(_t("chat.kb.about"), LeafMetrics.Small, "Muted", wrap: true), ChatLook.Rule(),
            Field(_t("chat.kb.kinds"), kinds), ChatLook.Rule(), Field(_t("chat.kb.try"), tryRow), tried);
        Window(Names.KbSheet, _t("chat.kb.title"), body, 640, Row(rebuild));
    }
}
