using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

// S6.50 (V1-V5 A): 🎤 語音輸入
public sealed partial class HomeChatView
{
    public static partial class Names
    {
        public const string Hearing = "HomeChatHearing", SetVoice = "HomeChatSetVoice";
    }

    private Button _voice = null!;
    private bool? _voiceDrawn;
    private bool _noVoiceDrawn, _voiceTalk;

    /// <summary>正在聽… and the words so far of the sentence being said (grey), above the input box.</summary>
    private readonly TextBlock _hearing = MakeHearing();

    private static TextBlock MakeHearing()
    {
        var t = ChatLook.Text("", LeafMetrics.Small, "Muted", wrap: true);
        t.Name = Names.Hearing;
        t.HorizontalAlignment = HorizontalAlignment.Center;
        t.IsVisible = false;
        return t;
    }

    private void ShowVoice()
    {
        ShowTalk();
        bool on = _vm.Listening || _vm.ListenStarting;
        _voice.IsEnabled = !_vm.Talking;
        _hearing.IsVisible = _vm.Listening;
        _hearing.Text = _vm.Listening ? _t("chat.voice.listening") + (_vm.Hearing.Length > 0 ? " " + _vm.Hearing : "") : "";
        if (_voiceDrawn != on || _noVoiceDrawn != _vm.NoDictation || _voiceTalk != _vm.Talking)
        {
            _voiceDrawn = on;
            _voiceTalk = _vm.Talking;
            _noVoiceDrawn = _vm.NoDictation;
            // listening: a red ⏺; no recognizer: grey, and it says why
            _voice.Content = on ? ChatLook.Text("⏺", LeafMetrics.Body, "Red") : ChatIcons.Of("mic", 17, "Muted");
            string tip = _t(_vm.Talking ? "chat.talk.micoff" : on ? "chat.voice.stop" : _vm.NoDictation ? "chat.voice.none" : "chat.voice.start");
            ToolTip.SetTip(_voice, tip);
            AutomationProperties.SetName(_voice, tip);
            _voice.Opacity = _vm.NoDictation && !on || _vm.Talking ? 0.45 : 1;
        }
    }

    /// <summary>A sentence done: put at the caret (a space before it in English when it follows a word).</summary>
    private void PutWords(string words)
    {
        string text = _input.Text ?? "";
        int at = Math.Clamp(_input.CaretIndex, 0, text.Length);
        // agy650 #12: a space only between two words (not before a comma)
        if (at > 0 && words.Length > 0 && char.IsLetterOrDigit(words[0]) && words[0] < 0x2E80 && char.IsLetterOrDigit(text[at - 1]) && text[at - 1] < 0x2E80)
            words = " " + words;
        // agy650 #12: what fits goes in; when nothing more fits, it is said
        int room = HomeChatViewModel.MaxInput - text.Length;
        if (room <= 0) { Say("chat.voice.full"); return; }
        if (words.Length > room) { words = words[..room]; Say("chat.voice.full"); }
        _input.Text = text.Insert(at, words);
        _input.CaretIndex = at + words.Length;
    }

    private void SayVoice(string key, object[] args) => Say(key, args);

    /// <summary>S6.74 (T6 A): what 問 Leaf Chat gave goes in the box (after what is already written there), and is not sent: the person reads
    /// it, may change it, and sends it.</summary>
    private void PutOffer()
    {
        if (_vm.Offered is not { Length: > 0 } waiting) return;
        string text = _input.Text ?? "";
        string joined = text.Trim().Length == 0 ? waiting : text.TrimEnd() + "\n\n" + waiting;
        if (joined.Length > HomeChatViewModel.MaxInput)          // codex674c #18: it does not fit after what is written: it is not put in (nor half of it)
        {
            _vm.TakeOffer(put: false);
            Say("chat.voice.full");
            return;
        }
        _vm.TakeOffer();
        _input.Text = joined;
        _input.CaretIndex = joined.Length;
        Say("workbench.tests.readonly");          // what goes with it when sent
        Dispatcher.UIThread.Post(() => _input.Focus(), DispatcherPriority.Background);
    }

    /// <summary>設定 → 一般: 語音輸入 (what it uses, and the recognizer found).</summary>
    private Control VoiceRow()
    {
        var engine = ChatLook.Text(_t("chat.voice.engine.finding"), LeafMetrics.Small, "Muted", wrap: true);
        engine.Name = Names.SetVoice;
        Run(async () =>
        {
            var found = await _vm.FindDictation();
            engine.Text = found is null ? _t("chat.voice.engine.none") : string.Format(System.Globalization.CultureInfo.CurrentCulture, _t("chat.voice.engine"), found.Name);
        });
        return Field(_t("chat.voice.title"), Stack(6, ChatLook.Text(_t("chat.voice.about"), LeafMetrics.Small, "Muted", wrap: true),
            ChatLook.Text(_t("chat.talk.about"), LeafMetrics.Small, "Muted", wrap: true), engine));
    }
}
