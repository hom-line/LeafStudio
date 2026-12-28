using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

// S6.66 (K1-K7 A): 語音對話: the button beside 🎤 and the bar above the input box (K4 A).
public sealed partial class HomeChatView
{
    public static partial class Names
    {
        public const string Talk = "HomeChatTalk", TalkBar = "HomeChatTalkBar", TalkState = "HomeChatTalkState", TalkHeard = "HomeChatTalkHeard",
            TalkDone = "HomeChatTalkDone", TalkCut = "HomeChatTalkCut", TalkEnd = "HomeChatTalkEnd";
    }

    private const int HeardShown = 160;

    private Button _talk = null!;
    private (bool On, string? Blocked)? _talkDrawn;
    private Border _talkBar = null!;
    private TextBlock _talkState = null!, _talkHeard = null!;
    private Button _talkDone = null!, _talkCut = null!;
    private readonly ContentControl _talkDot = new() { VerticalAlignment = VerticalAlignment.Center };
    private string _talkDotDrawn = "";

    private Button MakeTalkButton() =>
        _talk = ChatLook.Button(Names.Talk, _t("chat.talk.start"), ChatIcons.Of("wave", 17, "Muted"), "icon", ToggleTalk);

    private Border MakeTalkBar()
    {
        _talkState = ChatLook.Text("", LeafMetrics.Body, "Text", Avalonia.Media.FontWeight.SemiBold);
        _talkState.Name = Names.TalkState;
        _talkState.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetLiveSetting(_talkState, AutomationLiveSetting.Polite);
        _talkHeard = ChatLook.Text("", LeafMetrics.Body, "Muted", wrap: true);
        _talkHeard.Name = Names.TalkHeard;
        _talkHeard.VerticalAlignment = VerticalAlignment.Center;
        _talkDone = SmallButton(Names.TalkDone, _t("chat.talk.done"), _t("chat.talk.done.tip"), _vm.SendTalk);
        _talkCut = SmallButton(Names.TalkCut, _t("chat.talk.cut"), _t("chat.talk.cut.tip"), CutTalk);
        var end = SmallButton(Names.TalkEnd, _t("chat.talk.end"), _t("chat.talk.end.tip"), () => _vm.StopTalk());
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { _talkDone, _talkCut, end } };
        var state = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _talkDot, _talkState } };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12 };
        Grid.SetColumn(_talkHeard, 1);
        Grid.SetColumn(buttons, 2);
        row.Children.AddRange([state, _talkHeard, buttons]);
        var bar = ChatLook.Panel(row, 18, "Raised", soft: true);
        bar.Name = Names.TalkBar;
        bar.Padding = new Thickness(14, 8);
        bar.MaxWidth = BarWidth;
        bar.IsVisible = false;
        return bar;
    }

    /// <summary>Starts (a cloud model asks once per conversation first), or ends.</summary>
    private void ToggleTalk()
    {
        if (_vm.Talking) { _vm.StopTalk(); return; }
        // side by side: said before anything is asked
        if (_vm.Comparing) { Say("chat.talk.compare"); return; }
        if (!CloudReady(ToggleTalk)) return;
        _status.IsVisible = false;
        // the space bar is for 打斷, not for this button again
        _input.Focus();
        Run(_vm.StartTalk);
    }

    private void CutTalk()
    {
        _vm.CutTalk();
        _input.Focus();
    }

    /// <summary>The space bar stops the reading, except while words are being typed or a window is open.</summary>
    private bool TalkSpace(KeyEventArgs e) =>
        e.Key == Key.Space && e.KeyModifiers == KeyModifiers.None && _vm.TalkReading && !_overlay.IsVisible && e.Source is not TextBox { Text.Length: > 0 };

    private void ShowTalk()
    {
        var state = _vm.Talk;
        bool on = _vm.Talking;
        string? blocked = on ? null : _vm.TalkBlocked;
        if (_talkDrawn != (on, blocked))
        {
            _talkDrawn = (on, blocked);
            string tip = _t(on ? "chat.talk.end.tip" : blocked ?? "chat.talk.start");
            _talk.Content = ChatIcons.Of("wave", 17, on ? "Red" : "Muted");
            _talk.Opacity = blocked is null ? 1 : 0.45;
            ToolTip.SetTip(_talk, tip);
            AutomationProperties.SetName(_talk, tip);
        }
        _talkBar.IsVisible = on;
        if (!on) return;
        _talkState.Text = _t(state switch
        {
            ChatTalk.Starting => "chat.talk.starting", ChatTalk.Listening => "chat.voice.listening", ChatTalk.Speaking => "chat.talk.speaking",
            ChatTalk.Asking => "chat.talk.asking", _ => "chat.talk.thinking",
        });
        // red while the microphone is open
        string dot = state == ChatTalk.Listening ? "Red" : "Accent";
        if (_talkDotDrawn != dot) _talkDot.Content = ChatLook.Dot(_talkDotDrawn = dot);
        // the newest words when it is long (the bar stays small; all of it is sent)
        string heard = _vm.TalkHeard;
        _talkHeard.Text = heard.Length <= HeardShown ? heard : "…" + heard[^HeardShown..];
        _talkDone.IsVisible = state == ChatTalk.Listening;
        _talkDone.IsEnabled = heard.Length > 0;
        _talkCut.IsVisible = state is ChatTalk.Thinking or ChatTalk.Speaking or ChatTalk.Asking;
    }
}
