using Avalonia.Controls;
using Avalonia.Input;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.HomeChat;
using DuplexScanPDF.Shell.UI;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.50 (spec _handoff/S6_50_VOICE_INPUT_SPEC_zh_TW.md, V1-V8 A): 🎤 語音輸入. A fake recognizer: no microphone is opened. The real
/// Windows recognizer listening to a sound file is tools/smoke_dictation.py.</summary>
internal static partial class Program
{
    /// <summary>A recognizer for tests: the test says the words; it listens until stopped (or <see cref="End"/>).</summary>
    private sealed class S650Dictation : IChatDictation
    {
        public DictationEngine? Found = new("假的辨識引擎", true);
        public string? FailWith;
        public ManualResetEventSlim? Gate;
        public readonly List<string> Languages = [];
        private Action<string>? _heard, _said;
        private CancellationToken _stop;
        private volatile string? _end;
        private int _running, _looked, _most;
        public int Linger;
        public int MostAtOnce => Volatile.Read(ref _most);

        public int Running => Volatile.Read(ref _running);
        public int Looked => Volatile.Read(ref _looked);
        public bool StopAsked => _stop.IsCancellationRequested;

        public DictationEngine? Engine(string language)
        {
            Interlocked.Increment(ref _looked);
            Gate?.Wait(TimeSpan.FromSeconds(20));
            return Found;
        }

        public void Listen(string language, Action<string> heard, Action<string> said, CancellationToken stop)
        {
            lock (Languages) Languages.Add(language);
            if (FailWith is { } key) throw new DictationException(key);
            (_heard, _said, _stop, _end) = (heard, said, stop, null);
            int now = Interlocked.Increment(ref _running);
            int most;
            while (now > (most = Volatile.Read(ref _most)) && Interlocked.CompareExchange(ref _most, now, most) != most) { }
            try
            {
                while (!stop.IsCancellationRequested && _end is null) stop.WaitHandle.WaitOne(10);
                if (_end is { Length: > 0 } problem) throw new DictationException(problem);
                if (Linger > 0) Thread.Sleep(Linger);   // letting the microphone go takes a moment
            }
            finally { Interlocked.Decrement(ref _running); }
        }

        public void Hear(string words) => _heard!(words);

        public void Say(string words) => _said!(words);

        /// <summary>Ends by itself: "" the end of the sound, else a problem.</summary>
        public void End(string problem = "") => _end = problem;
    }

    private static (S650Dictation Fake, Func<DateTimeOffset> Clock, Action<double> Advance) S650Fake(HomeChatViewModel hc)
    {
        var fake = new S650Dictation();
        var now = new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
        object gate = new();
        hc.Dictation = fake;
        DateTimeOffset Clock() { lock (gate) return now; }
        void Advance(double seconds) { lock (gate) now = now.AddSeconds(seconds); }
        hc.DictationClock = Clock;
        return (fake, Clock, Advance);
    }

    /// <summary>Lets the window run for a while (nothing to wait for).</summary>
    private static void S650Wait(double seconds)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        Pump(() => DateTime.UtcNow >= until);
    }

    private static void S650Start(ShellView view, HomeChatViewModel hc, S650Dictation fake)
    {
        int running = fake.Running;
        S643Click(view, HN.Voice);
        Pump(() => hc.Listening && fake.Running == running + 1);
    }

    /// <summary>T568 (spec 4.1, V3, V4 A): 🎤 starts and stops; the words so far grey above the box; a sentence at the caret (never sent);
    /// Esc, 送出, 新對話 and leaving the page stop it; 8 s with no words and 60 s in all stop it (a fake clock).</summary>
    private static void T568Listen()
    {
        string chat = NewDir("s650-listen");
        var model = new S643Model();
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var hc = vm.HomeChat;
            var (fake, _, advance) = S650Fake(hc);
            var input = Named<TextBox>(view, HN.Input);
            var hearing = Named<TextBlock>(view, HN.Hearing);
            True(!hearing.IsVisible && ToolTip.GetTip(Named<Button>(view, HN.Voice)) as string == vm.T("chat.voice.start"), "not listening at first");

            // start; the words so far; a sentence at the caret
            S650Start(view, hc, fake);
            True(hearing.IsVisible && hearing.Text == vm.T("chat.voice.listening"), "正在聽…");
            True(ToolTip.GetTip(Named<Button>(view, HN.Voice)) as string == vm.T("chat.voice.stop"), "the button says it stops");
            Eq("zh", fake.Languages[^1], "the screen's language");
            fake.Hear("今天");
            Pump(() => hearing.Text == vm.T("chat.voice.listening") + " 今天");
            input.Text = "前後";
            input.CaretIndex = 1;
            fake.Say("天氣好");
            Pump(() => input.Text == "前天氣好後");
            True(input.CaretIndex == 4 && hearing.Text == vm.T("chat.voice.listening") && hc.Lines.Count == 0 && model.Asks.Count == 0, "at the caret; nothing sent");

            // 🎤 again stops; the words stay
            S643Click(view, HN.Voice);
            Pump(() => !hc.Listening && fake.Running == 0);
            True(fake.StopAsked && !hearing.IsVisible && input.Text == "前天氣好後", "stopped; the words stay");

            // Esc
            S650Start(view, hc, fake);
            Key(input, Avalonia.Input.Key.Escape);
            Pump(() => !hc.Listening && fake.Running == 0);

            // 送出
            S650Start(view, hc, fake);
            input.Text = "問一下";
            Key(input, Avalonia.Input.Key.Enter);
            Pump(() => !hc.Listening && fake.Running == 0 && hc.Lines.Count == 2 && !hc.Answering);

            // 新對話
            S650Start(view, hc, fake);
            hc.New();
            Pump(() => !hc.Listening && fake.Running == 0);

            // agy650 #14: opening a saved conversation stops it
            var saved = new ChatHistory(chat).All().First();
            S650Start(view, hc, fake);
            True(hc.Open(saved), "opened");
            Pump(() => !hc.Listening && fake.Running == 0);

            // spec 4.1: listening while the model answers changes nothing of the answer
            var part = model.Part;
            model.Part = (_, i) => i < 30 ? new ChatPart("答", false) : null;   // about 1.8 s of answer
            hc.New();
            input.Text = "慢慢答";
            Key(input, Avalonia.Input.Key.Enter);
            Pump(() => hc.Answering);
            S650Start(view, hc, fake);
            fake.Say("邊聽邊打");
            Pump(() => input.Text == "邊聽邊打");
            True(hc.Answering && hc.Lines.Count == 2, "still answering, nothing sent");
            Pump(() => !hc.Answering);
            model.Part = part;
            True(hc.Lines[1].Text == string.Concat(Enumerable.Repeat("答", 30)), "the whole answer came");
            True(hc.Listening && input.Text == "邊聽邊打", "the answer ended; still listening, the words stay");
            S643Click(view, HN.Voice);
            Pump(() => !hc.Listening && fake.Running == 0);

            // agy650 #12: a full box: what fits goes in, and it is said
            S650Start(view, hc, fake);
            input.Text = new string('x', HomeChatViewModel.MaxInput - 2);
            input.CaretIndex = input.Text.Length;
            fake.Say("一二三四");
            Pump(() => input.Text!.Length == HomeChatViewModel.MaxInput && Named<TextBlock>(view, HN.Status).Text == vm.T("chat.voice.full"));
            True(input.Text!.EndsWith("一二", StringComparison.Ordinal), "the two that fit");
            input.Text = "hello";
            input.CaretIndex = 5;
            fake.Say(", world");
            Pump(() => input.Text == "hello, world");
            fake.Say("again");
            Pump(() => input.Text == "hello, world again");
            S643Click(view, HN.Voice);
            Pump(() => !hc.Listening && fake.Running == 0);
            input.Text = "";

            // 8 s with no words
            S650Start(view, hc, fake);
            advance(7.5);
            S650Wait(0.4);
            True(hc.Listening, "7.5 s: still listening");
            advance(0.6);
            Pump(() => !hc.Listening && fake.Running == 0 && Named<TextBlock>(view, HN.Status).Text == vm.T("chat.voice.silent"));

            // 60 s in all, even with words all the time
            S650Start(view, hc, fake);
            for (int i = 1; i < 12; i++)
            {
                advance(5);
                fake.Hear("字" + i);
                string expected = vm.T("chat.voice.listening") + " 字" + i;
                Pump(() => hearing.Text == expected);
                True(hc.Listening, i * 5 + " s: still listening");
            }
            advance(5);
            Pump(() => !hc.Listening && fake.Running == 0 && Named<TextBlock>(view, HN.Status).Text == vm.T("chat.voice.longest"));

            // the end of the sound: stops by itself, no message
            S650Start(view, hc, fake);
            Named<TextBlock>(view, HN.Status).IsVisible = false;
            fake.End();
            Pump(() => !hc.Listening && fake.Running == 0);
            True(!Named<TextBlock>(view, HN.Status).IsVisible, "ended: nothing to say");

            // leaving the page closes the microphone
            S650Start(view, hc, fake);
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => !hc.Listening && fake.Running == 0);
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar));
            True(!Named<TextBlock>(view, HN.Hearing).IsVisible, "back: not listening");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T569 (spec 4.2, 4.3, V2 A): no recognizer: 🎤 grey and why; a recognizer of another language: said, and it listens; the
    /// microphone not opened and a failure: said, stopped; pressed again while the recognizer is looked for: nothing starts.</summary>
    private static void T569Problems()
    {
        True(WindowsDictation.Matches("404;C04", "zh") && !WindowsDictation.Matches("404;C04", "en"), "Chinese (Taiwan, Hong Kong)");
        True(WindowsDictation.Matches("409", "en") && WindowsDictation.Matches("809;409", "en") && !WindowsDictation.Matches("409", "zh"), "English");
        True(!WindowsDictation.Matches("", "zh") && !WindowsDictation.Matches("zz", "zh"), "nothing or nonsense");

        string chat = NewDir("s650-problems");
        var runtime = new S642Runtime(() => new ChatStart(new S643Model(), null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var hc = vm.HomeChat;
            var (fake, _, _) = S650Fake(hc);
            var status = Named<TextBlock>(view, HN.Status);
            var voice = Named<Button>(view, HN.Voice);

            // no recognizer at all
            fake.Found = null;
            S643Click(view, HN.Voice);
            Pump(() => status.Text == vm.T("chat.voice.none"));
            True(hc.NoDictation && !hc.Listening && fake.Running == 0 && fake.Languages.Count == 0, "nothing opened");
            True(voice.Opacity < 1 && ToolTip.GetTip(voice) as string == vm.T("chat.voice.none"), "grey, and it says why");

            // another language's recognizer listens, and that is said
            fake.Found = new DictationEngine("Microsoft Speech Recognizer 8.0 (English)", false);
            status.IsVisible = false;
            S650Start(view, hc, fake);
            True(status.IsVisible && status.Text!.Contains("Microsoft Speech Recognizer 8.0 (English)", StringComparison.Ordinal)
                && status.Text.Contains(vm.T("chat.voice.lang.zh"), StringComparison.Ordinal), "says which listens: " + status.Text);
            S643Click(view, HN.Voice);
            Pump(() => !hc.Listening && fake.Running == 0);

            // the microphone not opened
            fake.Found = new DictationEngine("假的辨識引擎", true);
            fake.FailWith = "chat.voice.nomic";
            S643Click(view, HN.Voice);
            Pump(() => status.Text == vm.T("chat.voice.nomic") && !hc.Listening);
            fake.FailWith = null;

            // a failure while listening
            S650Start(view, hc, fake);
            fake.End("chat.voice.failed");
            Pump(() => status.Text == vm.T("chat.voice.failed") && !hc.Listening && fake.Running == 0);
            True(!Named<TextBlock>(view, HN.Hearing).IsVisible, "正在聽… gone");

            // agy650 #2: 🎤 again while the recognizer is looked for cancels it (nothing opens)
            fake.Gate = new ManualResetEventSlim(false);
            int looked = fake.Looked, listened = fake.Languages.Count;
            S643Click(view, HN.Voice);
            Pump(() => fake.Looked == looked + 1 && hc.ListenStarting);
            S643Click(view, HN.Voice);
            True(!hc.ListenStarting, "the start is cancelled");
            fake.Gate.Set();
            S650Wait(0.5);
            True(!hc.Listening && fake.Languages.Count == listened && fake.Looked == looked + 1, "nothing started, not looked for again");
            // and Esc
            fake.Gate.Reset();
            S643Click(view, HN.Voice);
            Pump(() => fake.Looked == looked + 2 && hc.ListenStarting);
            Key(Named<TextBox>(view, HN.Input), Avalonia.Input.Key.Escape);
            True(!hc.ListenStarting, "Esc cancels the start");
            fake.Gate.Set();
            S650Wait(0.5);
            True(!hc.Listening && fake.Languages.Count == listened, "nothing started");
            fake.Gate = null;

            // agy650 #3: stopped and pressed again at once: the new one waits for the old one to let the microphone go
            fake.Linger = 300;
            S650Start(view, hc, fake);
            S643Click(view, HN.Voice);
            S643Click(view, HN.Voice);
            Pump(() => hc.Listening && fake.Running == 1);
            True(fake.MostAtOnce == 1, "never two at once");
            S643Click(view, HN.Voice);
            Pump(() => !hc.Listening && fake.Running == 0);
            fake.Linger = 0;

            // agy650 #13: a recognizer found later: no longer grey
            fake.Found = null;
            S643Click(view, HN.Voice);
            Pump(() => hc.NoDictation);
            fake.Found = new DictationEngine("假的辨識引擎", true);
            S650Start(view, hc, fake);
            S643Click(view, HN.Voice);
            Pump(() => !hc.Listening && fake.Running == 0);
            True(!hc.NoDictation && voice.Opacity == 1 && ToolTip.GetTip(voice) as string == vm.T("chat.voice.start"), "not grey any more");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T570 (spec 4.4, V7 A): the texts in Chinese and English (the same keys and blanks); 設定 → 一般 says what is used and the
    /// recognizer found (or none); 🎤 no longer says 之後才做.</summary>
    private static void T570Texts()
    {
        var zh = ShellText.ZhTable.Keys.Where(k => k.StartsWith("chat.voice.", StringComparison.Ordinal)).ToHashSet();
        var en = ShellText.EnTable.Keys.Where(k => k.StartsWith("chat.voice.", StringComparison.Ordinal)).ToHashSet();
        True(zh.Count >= 16 && zh.SetEquals(en), "the same keys: " + string.Join(",", zh.Except(en).Concat(en.Except(zh))));
        foreach (string k in zh)
        {
            int Blanks(string lang) => System.Text.RegularExpressions.Regex.Matches(ShellText.Get(lang, k), @"\{\d(:[^}]*)?\}").Count;
            Eq(Blanks(ShellText.Zh), Blanks(ShellText.En), "blanks of " + k);
        }
        True(ShellText.Get(ShellText.Zh, "chat.voice.about").Contains("不上網", StringComparison.Ordinal)
            && ShellText.Get(ShellText.Zh, "chat.voice.about").Contains("聲音不存檔", StringComparison.Ordinal), "says no internet and no sound kept");

        string chat = NewDir("s650-texts");
        var runtime = new S642Runtime(() => new ChatStart(new S643Model(), null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var home = S644Home(view);
            var (fake, _, _) = S650Fake(vm.HomeChat);
            Am2Settings(view, vm, home, "general");          // ACCOUNT_MENU segment 2 (B7 A): the 設定 page's Leaf Chat · 一般
            Pump(() => S621Has(view, HN.SetVoice) && Named<TextBlock>(view, HN.SetVoice).Text == string.Format(System.Globalization.CultureInfo.CurrentCulture, vm.T("chat.voice.engine"), "假的辨識引擎"));
            home = Am2Back(view, vm);
            fake.Found = null;
            Am2Settings(view, vm, home, "general");
            Pump(() => S621Has(view, HN.SetVoice) && Named<TextBlock>(view, HN.SetVoice).Text == vm.T("chat.voice.engine.none"));
            home = Am2Back(view, vm);

            // 🎤 is no longer 之後才做
            fake.Found = new DictationEngine("假的辨識引擎", true);
            S650Start(view, vm.HomeChat, fake);
            True(!S621Has(view, HN.Later), "🎤 listens, never 之後才做");
            vm.HomeChat.StopListening();
            Pump(() => fake.Running == 0);
        }
        finally { Close(window, vm); }
    }
}
