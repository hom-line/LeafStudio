extern alias leafcore;

using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;
using leafcore::Leaf.Bridge;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.LH5 (spec _handoff/S6_LH5_CHAT_TURN_CHANGES_SPEC_zh_TW.md, G5-G9 A): under an answer that proposed changes of files, what
/// it proposed, and what the person does with them.</summary>
public sealed partial class HomeChatView
{
    public static partial class Names
    {
        public static string Turn(int line) => "HomeChatTurn" + N(line);
        public static string TurnFile(int line, int k) => "HomeChatTurn" + N(line) + "File" + N(k);
        public static string TurnAccept(int line) => "HomeChatTurnAccept" + N(line);
        public static string TurnRefuse(int line) => "HomeChatTurnRefuse" + N(line);
        public static string TurnUndo(int line) => "HomeChatTurnUndo" + N(line);
        public static string TurnUndoYes(int line) => "HomeChatTurnUndoYes" + N(line);
        public static string TurnUndoNo(int line) => "HomeChatTurnUndoNo" + N(line);
        public static string TurnTests(int line) => "HomeChatTurnTests" + N(line);
        public static string TurnTestsSaid(int line) => "HomeChatTurnTestsSaid" + N(line);
        public static string TurnTell(int line) => "HomeChatTurnTell" + N(line);
    }

    /// <summary>The card's redraw key: what became of each change.</summary>
    private string TurnKey(ChatLine line)
    {
        if (line.Changes is not { Count: > 0 } changes) return "";
        var states = _vm.ChangeStates(line);
        return string.Concat(changes.Select(c => (c.Command ? "c" : states.TryGetValue(c.Id, out var p) ? p.State + (p.Written is null ? "" : "w") : "x") + (c.Undone ? "u" : "") + ";"))
            + line.UndoAsking + line.TurnBusy + (line.TurnTests is { } t ? t.Found + "/" + t.Passed + "/" + t.Failed + t.Problem : "");
    }

    private string TurnState(ChatChange c, IReadOnlyDictionary<Guid, AiFileProposal> states) =>
        c.Undone ? _t("chat.turn.s.undone")
        : c.Command ? _t(c.Undoable ? "chat.turn.s.cmd" : "chat.turn.s.noundo")
        : !states.TryGetValue(c.Id, out var p) ? _t("chat.turn.s.gone")
        : _t("chat.turn.s." + p.State switch { AiProposalState.Waiting => "waiting", AiProposalState.Accepted => "accepted", AiProposalState.Refused => "refused", _ => "void" });

    /// <summary>G5 A: 「這一回合提了 N 個檔 +X −Y」, each file (a press shows its differences in the 工作台), and the buttons.</summary>
    private Control TurnCard(int i, ChatLine line)
    {
        var changes = line.Changes ?? [];
        var states = _vm.ChangeStates(line);
        int byCommand = changes.Count(c => c.Command);
        string title = byCommand > 0
            ? string.Format(CultureInfo.CurrentCulture, _t("chat.turn.title.cmd"), changes.Count, changes.Sum(c => c.Added), changes.Sum(c => c.Removed), byCommand)
            : string.Format(CultureInfo.CurrentCulture, _t("chat.turn.title"), changes.Count, changes.Sum(c => c.Added), changes.Sum(c => c.Removed));
        var list = new StackPanel { Spacing = 3 };
        for (int k = 0; k < changes.Count; k++)
        {
            var c = changes[k];
            string state = TurnState(c, states);
            bool waiting = !c.Undone && !c.Command && states.TryGetValue(c.Id, out var p) && p.State == AiProposalState.Waiting;
            var row = new DockPanel { LastChildFill = true };
            var mark = ChatLook.Text(c.Gone ? "D" : c.New ? "A" : "M", LeafMetrics.Small, c.New ? "AccentText" : c.Gone ? "Red" : "Muted", FontWeight.SemiBold);
            mark.Margin = new Thickness(0, 0, 8, 0);
            mark.FlowDirection = FlowDirection.LeftToRight;
            var counts = ChatLook.Text("+" + c.Added + " −" + c.Removed, LeafMetrics.Small, "Muted");
            counts.FlowDirection = FlowDirection.LeftToRight;
            counts.Margin = new Thickness(8, 0);
            var said = ChatLook.Text(state, LeafMetrics.Small, waiting ? "AccentText" : "Muted");
            DockPanel.SetDock(mark, Dock.Left);
            DockPanel.SetDock(said, Dock.Right);
            DockPanel.SetDock(counts, Dock.Right);
            var name = ChatLook.Text(Path.GetFileName(c.Path), LeafMetrics.Small + 1, "Text");
            name.FlowDirection = FlowDirection.LeftToRight;
            ToolTip.SetTip(name, c.Path);
            row.Children.Add(mark);
            if (c.Command)
            {
                // S6.LH7 (X11 A): 命令, before the name
                var by = ChatLook.Text(_t("chat.turn.cmd"), LeafMetrics.Small, "Muted");
                by.Margin = new Thickness(0, 0, 6, 0);
                DockPanel.SetDock(by, Dock.Left);
                row.Children.Add(by);
            }
            row.Children.AddRange([said, counts, name]);
            string about = (c.Command ? _t("chat.turn.cmd") + " " : "") + (c.Gone ? _t("chat.turn.deleted") : c.New ? _t("chat.turn.new") : _t("chat.turn.changed"))
                + "：" + c.Path + "，+" + c.Added + " −" + c.Removed + "，" + state;
            if (waiting)
            {
                var show = ChatLook.Button(Names.TurnFile(i, k), _t("chat.turn.show") + "：" + about, row, "row", () =>
                {
                    if (_vm.ShowChange(c) is { } problem) Say(problem);
                });
                show.HorizontalAlignment = HorizontalAlignment.Stretch;
                list.Children.Add(show);
            }
            else
            {
                row.Name = Names.TurnFile(i, k);
                AutomationProperties.SetName(row, about);
                list.Children.Add(row);
            }
        }
        var (accept, undo, tests) = _vm.TurnCan(line);
        bool busy = line.TurnBusy || _vm.Answering && i == _vm.Lines.Count - 1;
        var acts = new WrapPanel { Orientation = Orientation.Horizontal };
        void Add(Button b, bool on)
        {
            b.IsEnabled = on && !busy;
            b.Margin = new Thickness(0, 4, 6, 0);
            acts.Children.Add(b);
        }
        if (accept)
        {
            Add(Primary(Names.TurnAccept(i), "chat.turn.accept", () => Run(async () => Say(await _vm.AcceptAll(line)))), true);
            Add(Plain(Names.TurnRefuse(i), "chat.turn.refuse", () => Say(_vm.RefuseAll(line))), true);
        }
        if (undo && !line.UndoAsking) Add(Plain(Names.TurnUndo(i), "chat.turn.undo", () => { line.UndoAsking = true; Show(false); }), true);
        if (tests) Add(Plain(Names.TurnTests(i), "chat.turn.tests", () => Run(async () => Say(await _vm.RunTurnTests(line)))), true);
        var parts = new StackPanel { Spacing = 6, Children = { list } };
        if (line.UndoAsking)
        {
            // G6 A: one confirm first
            var ask = ChatLook.Text(_t((line.Changes ?? []).Any(c => c.Command) ? "chat.turn.undo.ask.cmd" : "chat.turn.undo.ask"), LeafMetrics.Small, "Red", wrap: true);
            var row = new WrapPanel { Orientation = Orientation.Horizontal };
            var yes = Primary(Names.TurnUndoYes(i), "chat.turn.undo.yes", () => Run(async () => Say(await _vm.UndoTurn(line))));
            var no = Plain(Names.TurnUndoNo(i), "chat.turn.undo.no", () => { line.UndoAsking = false; Show(false); });
            (yes.Margin, no.Margin, yes.IsEnabled) = (new Thickness(0, 4, 6, 0), new Thickness(0, 4, 6, 0), !busy);
            row.Children.AddRange([yes, no]);
            parts.Children.AddRange([ask, row]);
        }
        if (line.TurnTests is { } run)
        {
            var said = ChatLook.Text(_vm.TestsSaid(run), LeafMetrics.Small, run.Failed > 0 || run.Problem is not null ? "Red" : "AccentText", wrap: true);
            said.Name = Names.TurnTestsSaid(i);
            parts.Children.Add(said);
            if (run.Failed > 0) Add(Plain(Names.TurnTell(i), "chat.turn.tell", () =>
            {
                if (_vm.TellFailures(line)) Say(_t("chat.turn.tell.done"));
            }), true);
        }
        if (acts.Children.Count > 0) parts.Children.Add(acts);
        var fold = new Expander
        {
            Name = Names.Turn(i), Header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { ChatIcons.Of("file", 15, "Accent"), ChatLook.Text(title, LeafMetrics.Small, "Text", FontWeight.SemiBold) } },
            Content = parts, IsExpanded = true, HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(12), MaxWidth = BarWidth,
        };
        AutomationProperties.SetName(fold, title);
        return fold;
    }
}
