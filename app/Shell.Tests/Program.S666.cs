using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.66 (spec _handoff/S6_66_VOICE_TALK_SPEC_zh_TW.md, K1-K7 A): 語音對話. A fake recognizer, a fake voice and a fake model: no
/// microphone, no sound.</summary>
internal static partial class Program
{
    /// <summary>A voice for tests: each reading lasts until <see cref="Finish"/> (or it is stopped); it notes a microphone open meanwhile.</summary>
    private sealed class S666Voice(S650Dictation mic) : IChatVoice
    {
        public bool Any = true, Fail;
        public int Linger;
        private readonly List<string> _said = [];
        private readonly SemaphoreSlim _finish = new(0);
        private int _running, _most, _overlap, _stopped;
        public int Running => Volatile.Read(ref _running);
        public int Most => Volatile.Read(ref _most);
        public int Overlap => Volatile.Read(ref _overlap);
        public int Stopped => Volatile.Read(ref _stopped);
        public volatile bool Quick;
        public string[] Said { get { lock (_said) return [.. _said]; } }
        public bool Available => Any;
        public bool Has(string language) => true;

        public void Speak(string text, string language, CancellationToken stop)
        {
            lock (_said) _said.Add(text);
            if (Fail) throw new InvalidOperationException("no sound");
            int now = Interlocked.Increment(ref _running);
            if (now > Most) Interlocked.Exchange(ref _most, now);
            if (mic.Running > 0) Interlocked.Increment(ref _overlap);
            try
            {
                // Codex #15: the microphone is looked at all the time it reads
                for (int i = 0; !Quick && i < 4000 && !_finish.Wait(5, stop); i++)
                    if (mic.Running > 0) Interlocked.Increment(ref _overlap);
            }
            catch (OperationCanceledException)
            {
                Interlocked.Increment(ref _stopped);
                if (Linger > 0) Thread.Sleep(Linger);   // letting the sound go takes a moment
            }
            finally
            {
                if (mic.Running > 0) Interlocked.Increment(ref _overlap);
                Interlocked.Decrement(ref _running);
            }
        }

        public void Finish() => _finish.Release();
    }

    private static (S650Dictation Mic, S666Voice Voice, Action<double> Advance) S666Fake(HomeChatViewModel hc)
    {
        var (mic, _, advance) = S650Fake(hc);
        var voice = new S666Voice(mic);
        hc.Voice = voice;
        return (mic, voice, advance);
    }

    private static void S666Start(ShellView view, HomeChatViewModel hc, S650Dictation mic)
    {
        S643Click(view, HN.Talk);
        Pump(() => hc.Talk == ChatTalk.Listening && mic.Running == 1);
    }

    /// <summary>Says a sentence and lets the pause pass.</summary>
    private static void S666Say(HomeChatViewModel hc, S650Dictation mic, Action<double> advance, string words)
    {
        int lines = hc.Lines.Count;
        mic.Say(words);
        Pump(() => hc.TalkHeard.Contains(words, StringComparison.Ordinal));
        advance(1.6);
        Pump(() => hc.Lines.Count > lines);
    }

    private static void S666Off(HomeChatViewModel hc, S650Dictation mic, S666Voice voice, string when)
    {
        Pump(() => hc.Talk == ChatTalk.Off && mic.Running == 0 && voice.Running == 0);
        S650Wait(0.3);
        True(hc.Talk == ChatTalk.Off && mic.Running == 0 && voice.Running == 0, when + ": the microphone and the sound are let go");
    }

    /// <summary>T648 (spec 7, K2, K3, K5 A): a whole round: listen, the pause, the answer read while it comes, listen again; the microphone never
    /// open while it reads; 說完了; a short answer asked for in that request only; 🎤 and the speaker keys off meanwhile.</summary>
    private static void T648Round()
    {
        string chat = NewDir("s666-round");
        string[] parts = ["第一句", "話。第二", "句話。", "\n```py\nx=1\n```\n", "最後"];
        var model = new S643Model { Wait = 20, Part = (_, i) => i < parts.Length ? new ChatPart(parts[i], false) : null };
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var hc = vm.HomeChat;
            var (mic, voice, advance) = S666Fake(hc);
            var state = Named<TextBlock>(view, HN.TalkState);
            var heard = Named<TextBlock>(view, HN.TalkHeard);
            var bar = Named<Border>(view, HN.TalkBar);
            True(!bar.IsVisible && mic.Looked == 0, "nothing is opened or looked for before the button");

            S666Start(view, hc, mic);
            True(bar.IsVisible && state.Text == vm.T("chat.voice.listening"), "正在聽");
            True(!Named<Button>(view, HN.Voice).IsEnabled, "🎤 is off meanwhile");
            Wait(hc.ToggleListening());
            True(!hc.Listening && mic.Running == 1, "🎤 opens no second microphone");
            True(!Named<Button>(view, HN.TalkDone).IsEnabled, "nothing to send yet");

            // the words so far, sentences, and the pause (not before 1.5 s)
            mic.Hear("今天");
            Pump(() => heard.Text == "今天");
            mic.Say("今天天氣");
            mic.Say("怎麼樣");
            Pump(() => heard.Text == "今天天氣怎麼樣");
            advance(1.4);
            S650Wait(0.4);
            True(hc.Talk == ChatTalk.Listening && hc.Lines.Count == 0, "1.4 s: not sent yet");
            advance(0.2);
            Pump(() => voice.Running == 1);
            Eq("今天天氣怎麼樣", hc.Lines[0].Text, "sent as said");
            True(hc.Talk == ChatTalk.Speaking && state.Text == vm.T("chat.talk.speaking") && mic.Running == 0, "正在唸, the microphone closed");
            True(voice.Said[0].StartsWith("第一句話。", StringComparison.Ordinal), "the first sentence at once: " + voice.Said[0]);
            Pump(() => !hc.Answering);
            True(hc.Lines[1].Text == string.Concat(parts), "the words are shown as always");
            S650Wait(0.3);
            True(mic.Running == 0 && voice.Said.Length == 1, "one at a time, still not listening");
            voice.Finish();
            Pump(() => voice.Said.Length == 2 && voice.Running == 1);
            string all = string.Concat(voice.Said);
            True(all.Contains("第二句話。", StringComparison.Ordinal) && all.Contains(vm.T("chat.speak.code"), StringComparison.Ordinal) && all.Contains("最後", StringComparison.Ordinal)
                && !all.Contains("x=1", StringComparison.Ordinal), "the rest, no code: " + all);
            True(!Named<Button>(view, HN.LineSpeak(1)).IsEnabled, "the speaker key is off meanwhile");
            Eq(null, S647Get(hc.Speak(hc.Lines[1])), "and reads nothing");
            voice.Finish();
            Pump(() => hc.Talk == ChatTalk.Listening && mic.Running == 1);
            True(voice.Overlap == 0 && voice.Most == 1 && mic.MostAtOnce == 1, "never listening and reading at once");

            // K5 A: in this request only
            True(model.Asks[0].Spoken, "asked as spoken");
            static string System(ChatAsk a) => (string)ChatModelClient.Request(a)["messages"]![0]!["content"]!;
            Eq(System(model.Asks[0] with { Spoken = false }) + "\n\n" + ChatModelClient.SpokenPrompt, System(model.Asks[0]), "only added to");

            // 說完了 sends at once, with what is still being said
            mic.Say("再說");
            mic.Hear("一次");
            Pump(() => heard.Text == "再說一次");
            S643Click(view, HN.TalkDone);
            Eq("再說一次", hc.Lines[2].Text, "說完了");
            Pump(() => voice.Running == 1);

            // a sentence the recognizer gives up (a noise) is not sent
            voice.Quick = true;
            voice.Finish();
            Pump(() => hc.Talk == ChatTalk.Listening && mic.Running == 1 && !hc.Answering);
            mic.Hear("雜音");
            Pump(() => heard.Text == "雜音");
            advance(3.1);
            Pump(() => heard.Text == "");
            True(hc.Lines.Count == 4 && hc.Talk == ChatTalk.Listening, "a noise is let go, not sent");

            // a typed question during the talk is read too
            S642Say(view, "打字問");
            Pump(() => hc.Lines.Count == 6);
            Pump(() => hc.Talk == ChatTalk.Listening && mic.Running == 1 && !hc.Answering);
            True(model.Asks[^1].Spoken && voice.Said.Count(s => s.Contains("第一句話。", StringComparison.Ordinal)) == 3, "typed: read too");

            S643Click(view, HN.TalkEnd);
            S666Off(hc, mic, voice, "結束");
            True(!bar.IsVisible && Named<Button>(view, HN.Voice).IsEnabled && Named<Button>(view, HN.LineSpeak(1)).IsEnabled, "🎤 and the speaker keys are back");
            S642Say(view, "不是語音");
            Pump(() => !hc.Answering && hc.Lines.Count == 8);
            True(!model.Asks[^1].Spoken, "not in an ordinary question");

            // no sound is kept
            Pump(() => new ChatHistory(chat).All().Any());
            True(!Directory.EnumerateFiles(chat, "*", SearchOption.AllDirectories).Any(f => Path.GetExtension(f).ToLowerInvariant() is ".wav" or ".mp3" or ".pcm" or ".ogg"), "no sound file");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T649 (spec 7): 打斷, the space bar, 結束, Esc, another page, another conversation, the language, closing: in every state; both are
    /// always let go.</summary>
    private static void T649Ends()
    {
        string chat = NewDir("s666-ends");
        var model = new S643Model { Wait = 20 };
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        bool closed = false;
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var hc = vm.HomeChat;
            var (mic, voice, advance) = S666Fake(hc);
            bool talkative = false, asks = false;
            hc.Tools = new S645Tools();
            // asked: nothing comes for a long time, or a sentence at once and then more
            model.Part = (_, i) => asks ? (i == 0 ? S645Call(("image_remove_background", "{\"sourceId\":\"0193a1b2-0000-7000-8000-0000000000bb\"}")) : null)
                : talkative ? new ChatPart(i == 0 ? "先說一句。" : "又一句。", false) : new ChatPart("", false);

            void To(ChatTalk state)
            {
                S666Start(view, hc, mic);
                if (state == ChatTalk.Listening) return;
                talkative = state == ChatTalk.Speaking;
                asks = state == ChatTalk.Asking;
                S666Say(hc, mic, advance, asks ? "把圖片去背" : "問題");
                Pump(() => hc.Talk == state && voice.Running == (talkative || asks ? 1 : 0));
            }
            void Calm()
            {
                hc.Stop();
                Pump(() => !hc.Answering);
            }

            var ends = new (string Name, Action End)[]
            {
                ("結束", () => S643Click(view, HN.TalkEnd)),
                ("the button again", () => S643Click(view, HN.Talk)),
                ("Esc", () => Key(Named<TextBox>(view, HN.Input), Avalonia.Input.Key.Escape)),
                ("新對話", hc.New),
                ("another page", () => { vm.Navigate(ShellViewModel.SettingsKey); Pump(() => hc.Talk == ChatTalk.Off); vm.Navigate(ShellViewModel.Home); Pump(() => S621Has(view, HN.Bar)); }),
                // ACCOUNT_MENU segment 2 (B7 A): Leaf Chat's 設定 is the 設定 page now
                ("設定", () => { S644Home(view).ShowSettings("general"); Pump(() => hc.Talk == ChatTalk.Off); Am2Back(view, vm); Pump(() => S621Has(view, HN.Bar)); }),
                ("Ctrl+K", () => { vm.Search.Open(); Pump(() => vm.Search.IsOpen); vm.Search.Close(); }),
                ("the language", () => { vm.SetLanguage(ShellText.En); Pump(() => hc.Talk == ChatTalk.Off); vm.SetLanguage(ShellText.Zh); Pump(() => S621Has(view, HN.Bar)); }),
            };
            foreach (var at in new[] { ChatTalk.Listening, ChatTalk.Thinking, ChatTalk.Speaking, ChatTalk.Asking })
                foreach (var (name, end) in ends)
                {
                    To(at);
                    end();
                    S666Off(hc, mic, voice, name + " while " + at);
                    Calm();
                }

            asks = false;
            // while it looks for the recognizer
            mic.Gate = new ManualResetEventSlim(false);
            int listened = mic.Languages.Count;
            S643Click(view, HN.Talk);
            Pump(() => hc.Talk == ChatTalk.Starting);
            Key(Named<TextBox>(view, HN.Input), Avalonia.Input.Key.Escape);
            True(hc.Talk == ChatTalk.Off, "Esc while it starts");
            mic.Gate.Set();
            S666Off(hc, mic, voice, "a cancelled start");
            Eq(listened, mic.Languages.Count, "the microphone was never opened");
            mic.Gate = null;

            // another saved conversation
            model.Part = (_, i) => i == 0 ? new ChatPart("短。", false) : null;
            hc.New();
            S642Say(view, "存起來");
            Pump(() => !hc.Answering && new ChatHistory(chat).All().Any());
            var saved = new ChatHistory(chat).All().First();
            S666Start(view, hc, mic);
            True(hc.Open(saved), "opened");
            S666Off(hc, mic, voice, "another conversation");

            // 打斷 and the space bar: the reading and the answer stop; it listens
            model.Part = (_, i) => talkative ? new ChatPart(i == 0 ? "先說一句。" : "又一句。", false) : new ChatPart("", false);
            foreach (bool space in new[] { false, true })
            {
                var input = Named<TextBox>(view, HN.Input);
                To(ChatTalk.Speaking);
                int stopped = voice.Stopped, said = voice.Said.Length;
                if (space)
                {
                    input.Text = "打到一半";
                    input.Focus();
                    Press(window, Avalonia.Input.Key.Space, Avalonia.Input.PhysicalKey.Space);
                    True(hc.Talk == ChatTalk.Speaking, "a space while typing is a space");
                    input.Text = "";
                    // on 結束 the space bar is still 打斷 (the press and the release)
                    Named<Button>(view, HN.TalkEnd).Focus();
                    Press(window, Avalonia.Input.Key.Space, Avalonia.Input.PhysicalKey.Space);
                    True(hc.Talking, "not 結束");
                }
                else S643Click(view, HN.TalkCut);
                Pump(() => hc.Talk == ChatTalk.Listening && mic.Running == 1 && !hc.Answering);
                True(voice.Stopped == stopped + 1 && voice.Said.Length == said && hc.Lines[^1].Stopped, "cut: nothing more is read");
                S643Click(view, HN.TalkEnd);
                S666Off(hc, mic, voice, "after 打斷");
            }
            // 停止 does the same
            To(ChatTalk.Speaking);
            hc.Stop();
            Pump(() => hc.Talk == ChatTalk.Listening && mic.Running == 1 && voice.Running == 0);

            // K6 A: 30 s with nothing said
            advance(29);
            S650Wait(0.4);
            True(hc.Talk == ChatTalk.Listening, "29 s: still listening");
            advance(1.5);
            S666Off(hc, mic, voice, "30 s");
            Eq(vm.T("chat.talk.silent"), Named<TextBlock>(view, HN.Status).Text, "and it is said");
            True(voice.Overlap == 0 && mic.MostAtOnce == 1 && voice.Most == 1, "never both at once, never two");

            // Codex #1: 朗讀 still letting the sound go, and a question typed meanwhile: answered, read, then it listens
            model.Part = (_, i) => i == 0 ? new ChatPart("短短的。", false) : null;
            hc.New();
            S642Say(view, "先唸一個");
            Pump(() => !hc.Answering);
            voice.Linger = 500;
            Eq(null, S647Get(hc.Speak(hc.Lines[1])), "朗讀");
            Pump(() => voice.Running == 1);
            S643Click(view, HN.Talk);
            S650Wait(0.15);
            True(hc.Talk == ChatTalk.Starting && mic.Running == 0, "waits for the sound");
            S642Say(view, "等的時候打字");
            Pump(() => voice.Said.Length > 0 && hc.Talk == ChatTalk.Speaking);
            voice.Finish();
            Pump(() => hc.Talk == ChatTalk.Listening && mic.Running == 1);
            // Codex #4: ended while it reads, 🎤 at once: only when the sound is gone; ended while it listens, 朗讀 at once: only when the microphone is
            S666Say(hc, mic, advance, "再一題");
            Pump(() => voice.Running == 1 && !hc.Answering);
            hc.StopTalk();
            _ = hc.ToggleListening();
            S650Wait(0.2);
            True(voice.Running == 1 && mic.Running == 0, "🎤 waits for the sound");
            Pump(() => hc.Listening && mic.Running == 1 && voice.Running == 0);
            hc.StopListening();
            Pump(() => mic.Running == 0);
            S666Start(view, hc, mic);
            mic.Linger = 400;
            hc.StopTalk();
            var speak = hc.Speak(hc.Lines[^1]);
            Wait(speak);
            Pump(() => voice.Running == 1);
            True(mic.Running == 0, "朗讀 waits for the microphone");
            hc.StopSpeaking();
            Pump(() => voice.Running == 0);
            (mic.Linger, voice.Linger) = (0, 0);

            // Codex #10: a noise that goes on and on
            S666Start(view, hc, mic);
            for (int i = 0; i < 31 && hc.Talking; i++)
            {
                mic.Hear("雜" + i);
                string now = "雜" + i;
                Pump(() => hc.TalkHeard == now || !hc.Talking);
                advance(2);
                S650Wait(0.15);
            }
            S666Off(hc, mic, voice, "an endless noise");
            True(voice.Overlap == 0 && mic.MostAtOnce == 1 && voice.Most == 1, "still never both");

            // closing the window while it reads
            model.Part = (_, i) => new ChatPart(i == 0 ? "先說一句。" : "又一句。", false);
            To(ChatTalk.Speaking);
            closed = true;
            Close(window, vm);
            var until = DateTime.UtcNow.AddSeconds(10);
            while ((voice.Running > 0 || mic.Running > 0) && DateTime.UtcNow < until) Thread.Sleep(20);
            True(voice.Running == 0 && mic.Running == 0, "closed: both let go");
        }
        finally { if (!closed) Close(window, vm); }
    }

    /// <summary>T650 (spec 4, 7): a tool that asks: it stops, says so once, and only the screen agrees (nothing said counts: the microphone is
    /// closed); 「斜線 fetch」 and "/fetch" are plain questions; a cloud model is asked on the screen before anything starts; side by side.</summary>
    private static void T650Safe()
    {
        string chat = NewDir("s666-safe");
        var model = new S643Model { Wait = 5 };
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var hc = vm.HomeChat;
            var (mic, voice, advance) = S666Fake(hc);
            var tools = new S645Tools();
            hc.Tools = tools;
            bool asks = true;
            model.Part = (_, i) => asks && i == 0 ? S645Call(("image_remove_background", "{\"sourceId\":\"0193a1b2-0000-7000-8000-0000000000bb\"}"))
                : !asks && i == 0 ? new ChatPart("做好了。", false) : null;
            S666Start(view, hc, mic);
            S666Say(hc, mic, advance, "把貓的圖片去背");
            Pump(() => hc.Talk == ChatTalk.Asking && voice.Running == 1);
            Eq(vm.T("chat.talk.consent"), voice.Said[^1], "says what is needed");
            Eq(vm.T("chat.talk.asking"), Named<TextBlock>(view, HN.TalkState).Text, "and shows it");
            voice.Finish();
            Pump(() => voice.Running == 0);
            int listened = mic.Languages.Count;
            S650Wait(0.5);
            True(hc.Talk == ChatTalk.Asking && mic.Running == 0 && mic.Languages.Count == listened && voice.Said.Length == 1, "waits: not listening, said once");
            // words that still come from the recognizer's thread change nothing
            mic.Say("好");
            mic.Say("同意");
            Key(Named<TextBox>(view, HN.Input), Avalonia.Input.Key.Space);
            S650Wait(0.3);
            var card = hc.Lines.Single(l => l.Role == "tool");
            True(card.ToolState == "asking" && tools.Calls.Count == 0 && hc.TalkHeard == "", "「同意」 said is no agreement");
            asks = false;
            True(hc.Decide(card, true), "同意 on the screen");
            Pump(() => voice.Running == 1 && voice.Said[^1] == "做好了。");
            True(tools.Calls.Count == 1, "then it is done");
            voice.Finish();
            Pump(() => hc.Talk == ChatTalk.Listening && mic.Running == 1);

            // never a command
            voice.Quick = true;
            foreach (string words in new[] { "斜線 fetch https://example.invalid", "/fetch https://example.invalid", "/new", "/compact" })
            {
                int lines = hc.Lines.Count;
                S666Say(hc, mic, advance, words);
                Pump(() => hc.Talk == ChatTalk.Listening && mic.Running == 1);
                True(hc.Lines.Count == lines + 2 && hc.Lines[lines].Text == words && tools.Calls.Count == 1 && !hc.Compacting, "a plain question: " + words);
            }

            // Codex #7: a card while it reads: the reading stops at once, the notice, and after the decision the rest
            voice.Quick = false;
            int round = 0;
            model.Part = (_, i) => round > 0 ? (i == 0 ? new ChatPart("沒有做。", false) : null)
                : i == 0 ? new ChatPart("我先看看。", false) : i < 30 ? new ChatPart(i == 1 ? "然後處理。" : "", false)
                : i == 30 ? S645Call(("image_remove_background", "{\"sourceId\":\"0193a1b2-0000-7000-8000-0000000000cc\"}")) : null;
            S666Say(hc, mic, advance, "再去背一張圖片");
            Pump(() => voice.Running == 1 && voice.Said[^1].StartsWith("我先看看。", StringComparison.Ordinal));
            int cut = voice.Stopped;
            Pump(() => hc.Talk == ChatTalk.Asking && voice.Running == 1 && voice.Said[^1] == vm.T("chat.talk.consent"));
            Eq(cut + 1, voice.Stopped, "the reading stopped for it");
            round = 1;
            True(hc.Decide(hc.Lines.Last(l => l.Role == "tool"), false), "不同意");
            voice.Finish();
            Pump(() => voice.Running == 1 && hc.Talk == ChatTalk.Speaking);
            voice.Quick = true;
            voice.Finish();
            Pump(() => hc.Talk == ChatTalk.Listening && mic.Running == 1);
            True(string.Concat(voice.Said).EndsWith("沒有做。", StringComparison.Ordinal) && tools.Calls.Count == 1, "and goes on: " + string.Join("|", voice.Said.TakeLast(3)));

            // Codex #13: words taken back before they were read (a call written as text) are not read
            voice.Quick = false;
            model.Part = (_, i) => i == 0 ? new ChatPart("開頭。", false) : i == 1 ? new ChatPart("答案在這。\n<tool_call>", false) : i == 2 ? new ChatPart("{\"name\": \"x\"}。不要唸。", false) : null;
            S666Say(hc, mic, advance, "寫成文字的呼叫");
            Pump(() => !hc.Answering && voice.Running == 1);
            voice.Quick = true;
            voice.Finish();
            Pump(() => hc.Talk == ChatTalk.Listening && mic.Running == 1);
            True(string.Concat(voice.Said.TakeLast(2)).Contains("答案在這。", StringComparison.Ordinal) && !string.Concat(voice.Said).Contains("不要唸", StringComparison.Ordinal), "no call is read: " + string.Join("|", voice.Said.TakeLast(3)));

            // side by side ends it, and it cannot start
            True(hc.SetCompare("other.gguf"), "side by side on");
            S666Off(hc, mic, voice, "side by side");
            var button = Named<Button>(view, HN.Talk);
            True(button.Opacity < 1 && ToolTip.GetTip(button) as string == vm.T("chat.talk.compare"), "grey, and it says why");
            int looked = mic.Looked;
            S643Click(view, HN.Talk);
            S650Wait(0.2);
            True(!hc.Talking && mic.Looked == looked && Named<TextBlock>(view, HN.Status).Text == vm.T("chat.talk.compare"), "said, not started");
            hc.SetCompare(null);

            // a cloud model: asked on the screen first
            var cloud = new S648Handler((_, _) => S648Answer(200, "data: {\"choices\":[{\"delta\":{\"content\":\"雲端答案。\"}}]}\n\ndata: [DONE]\n\n", "text/event-stream"));
            hc.MakeWeb = _ => new WebAccess(cloud);
            Wait(hc.AllowNetwork(true));
            Eq(null, S647Get(hc.SaveCloud(new CloudModel("t1", "測試雲", "https://api.example.com/v1", "gpt-test"), "sk-test-000000000001")), "saved");
            hc.New();
            hc.Prefs.Model = "cloud:t1";
            int seen = cloud.Seen.Count;
            Wait(hc.StartTalk());
            True(!hc.Talking && mic.Running == 0, "the view model does not start before the person agrees");
            S643Click(view, HN.Talk);
            Pump(() => S621Has(view, HN.Explain) || S621Has(view, HN.CloudConsent));
            if (S621Has(view, HN.Explain)) S643Click(view, HN.ExplainGo);
            Pump(() => S621Has(view, HN.CloudConsent));
            True(!hc.Talking && mic.Running == 0 && cloud.Seen.Count == seen, "nothing started or sent before 同意");
            S643Click(view, HN.CloudAgree);
            Pump(() => hc.Talk == ChatTalk.Listening && mic.Running == 1);
            S666Say(hc, mic, advance, "你好雲端");
            Pump(() => hc.Talk == ChatTalk.Listening && mic.Running == 1);
            True(cloud.Seen.Count == seen + 1 && cloud.Seen[^1].Body.Contains("gpt-test", StringComparison.Ordinal), "one request, words only: " + (cloud.Seen.Count - seen));
            var body = System.Text.Json.Nodes.JsonNode.Parse(cloud.Seen[^1].Body)!.AsObject();
            var sent = body["messages"]!.AsArray();
            True((string)sent[^1]!["content"]! == "你好雲端" && sent.All(m => m!["content"] is System.Text.Json.Nodes.JsonValue) && body.All(p => p.Key is "model" or "messages" or "stream" or "temperature" or "max_tokens" or "stream_options"),
                "what was said, as words; nothing else: " + cloud.Seen[^1].Body);
            Eq("雲端答案。", voice.Said[^1], "read");
            // the network turned off meanwhile: not sent; the words are kept
            Wait(hc.AllowNetwork(false));
            mic.Say("這句不送");
            Pump(() => hc.TalkHeard == "這句不送");
            advance(1.6);
            S666Off(hc, mic, voice, "not sent");
            True(cloud.Seen.Count == seen + 1 && Named<TextBox>(view, HN.Input).Text == "這句不送" && Named<TextBlock>(view, HN.Status).Text == vm.T("chat.talk.notsent"), "in the input box, and said");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T651 (spec 7): no recognizer, no voice, no microphone, one that goes away, a voice that fails, a model that fails: said, ended,
    /// and it can start again.</summary>
    private static void T651Problems()
    {
        string chat = NewDir("s666-problems");
        var model = new S643Model { Wait = 5, Part = (_, i) => i == 0 ? new ChatPart("好。", false) : null };
        ChatStart start = new(model, null);
        var runtime = new S642Runtime(() => start);
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var hc = vm.HomeChat;
            var (mic, voice, advance) = S666Fake(hc);
            var status = Named<TextBlock>(view, HN.Status);
            var button = Named<Button>(view, HN.Talk);
            void Said(string key)
            {
                Pump(() => status.IsVisible && status.Text == vm.T(key));
                S666Off(hc, mic, voice, key);
                status.IsVisible = false;
            }

            mic.Found = null;
            S643Click(view, HN.Talk);
            Said("chat.voice.none");
            True(button.Opacity < 1 && ToolTip.GetTip(button) as string == vm.T("chat.voice.none"), "grey: no recognizer");
            mic.Found = new DictationEngine("假的辨識引擎", true);
            voice.Any = false;
            S643Click(view, HN.Talk);
            Said("chat.speak.novoice");
            True(button.Opacity < 1 && ToolTip.GetTip(button) as string == vm.T("chat.speak.novoice"), "grey: no voice");
            voice.Any = true;

            mic.FailWith = "chat.voice.nomic";
            S643Click(view, HN.Talk);
            Said("chat.voice.nomic");
            mic.FailWith = null;
            True(button.Opacity == 1, "not grey any more");

            // the microphone goes away while it listens: what was heard is kept
            S666Start(view, hc, mic);
            mic.Say("說到一半");
            Pump(() => hc.TalkHeard == "說到一半");
            mic.End("chat.voice.failed");
            Said("chat.voice.failed");
            True(Named<TextBox>(view, HN.Input).Text == "說到一半" && hc.Lines.Count == 0, "kept in the input box, not sent");
            Named<TextBox>(view, HN.Input).Text = "";

            voice.Fail = true;
            S666Start(view, hc, mic);
            S666Say(hc, mic, advance, "聲音壞了");
            Said("chat.talk.nosound");
            voice.Fail = false;
            Pump(() => !hc.Answering);

            start = new ChatStart(null, "model");
            S666Start(view, hc, mic);
            S666Say(hc, mic, advance, "模型壞了");
            Said("chat.talk.problem");
            start = new ChatStart(model, null);

            // Codex #5: an answer that breaks off in the middle: what came is kept; it ends
            model.Part = (_, i) => i == 0 ? new ChatPart("說到一半，", false) : throw new IOException("gone");
            S666Start(view, hc, mic);
            S666Say(hc, mic, advance, "會斷掉");
            Said("chat.talk.broke");
            Eq("說到一半，", hc.Lines[^1].Text, "what came is kept");

            // while an answer comes it does not start
            model.Part = (_, i) => i < 20 ? new ChatPart("字", false) : null;
            S642Say(view, "慢慢答");
            Pump(() => hc.Answering);
            S643Click(view, HN.Talk);
            Said("chat.talk.busy");
            Pump(() => !hc.Answering);

            voice.Quick = true;
            S666Start(view, hc, mic);
            S666Say(hc, mic, advance, "又好了");
            Pump(() => hc.Talk == ChatTalk.Listening && mic.Running == 1);
            S643Click(view, HN.Talk);
            S666Off(hc, mic, voice, "works again");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T652 (spec 7): the sentences of an answer still coming, the same however it is cut into parts.</summary>
    private static void T652Sentences()
    {
        static List<string> All(string text, int step)
        {
            var got = new List<string>();
            int at = 0;
            for (int end = Math.Min(step, text.Length); ; end = Math.Min(end + step, text.Length))
            {
                bool whole = end == text.Length;
                var (pieces, next) = ChatSpeech.Sentences(text[..end], at, whole);
                got.AddRange(pieces);
                True(next >= at && next <= end, "goes on");
                at = next;
                if (whole) break;
            }
            Eq(text, string.Concat(got), "nothing lost, nothing twice (" + step + ")");
            return [.. got.Select(p => ChatSpeech.PieceWords(p, "（程式碼）")).Where(w => w.Any(char.IsLetterOrDigit))];
        }
        static void Check(string text, params string[] expected)
        {
            foreach (int step in new[] { 1, 2, 3, 7, 1000 })
                Eq(string.Join("|", expected), string.Join("|", All(text, step)), text.ReplaceLineEndings("\\n") + " by " + step);
        }
        Check("你好。今天好嗎？很好！", "你好。", "今天好嗎？", "很好！");
        Check("Hello there. How are you? Fine", "Hello there.", "How are you?", "Fine");
        Check("圓周率是 3.14。版本 10.0.1 也好。", "圓周率是 3.14。", "版本 10.0.1 也好。");
        Check("第一行\n第二行\n\n- 一\n- 二", "第一行", "第二行", "一", "二");
        Check("1. 先開檔案\n2. 再存檔", "先開檔案", "再存檔");
        Check("看這個：\n```py\nprint('a. b。c')\n```\n好了。", "看這個：", "（程式碼）", "好了。");
        Check("~~~\na。b\n```\nc\n~~~\n完。", "（程式碼）", "完。");
        Check("用 `a. b` 這個。見 [說明. 這裡](https://example.invalid/a?b=1. c)。完", "用 a. b 這個。", "見 說明. 這裡。", "完");
        Check("沒有關的\n```py\nx = 1", "沒有關的", "（程式碼）");
        Check("");
        // Codex #11, #12
        string address = "https://example.invalid/" + string.Concat(Enumerable.Repeat("part/a.b?c=d,e;", 120));
        Check("見 " + address + " 這裡。好。", "見", "這裡。", "好。");
        Check("看" + address + "\n好。", "看", "好。");
        Check("````md\n```py\n不要唸。\n```\n也不要唸。\n````\n要唸。", "（程式碼）", "要唸。");
        // nothing is given before it is known to be whole
        Eq(0, ChatSpeech.Sentences("價錢是 3.", 0, false).Pieces.Count, "3. may be 3.14");
        Eq(0, ChatSpeech.Sentences("```py\nx=1\n", 0, false).Pieces.Count, "a code block still open");
        // marks after the end may come in the next part: never read, whichever piece they are in
        foreach (int step in new[] { 1, 1000 })
        {
            Eq("他說：「好。」然後走了。", string.Concat(All("他說：「好。」然後走了。", step)).Replace(" ", "", StringComparison.Ordinal).Replace("」」", "」", StringComparison.Ordinal), "quotes by " + step);
            Eq("重點。後面。", string.Concat(All("**重點。**後面。", step)), "bold by " + step);
        }
        // no marks at all: cut, not between two halves, and nothing waits for ever
        string plain = string.Concat(Enumerable.Repeat("沒有標點的長文", 60));
        foreach (int step in new[] { 1, 50 })
            True(All(plain, step) is { Count: >= 3 } cut && cut.All(p => p.Length <= 121), "a long text without marks is cut");
        string commas = string.Concat(Enumerable.Repeat("這一段只有逗號，", 40));
        True(All(commas, 5).All(p => p.EndsWith('，')), "at a comma when there is one");
        var pairs = ChatSpeech.Sentences(string.Concat(Enumerable.Repeat("😀", 400)), 0, true).Pieces;
        True(pairs.All(p => !char.IsLowSurrogate(p[0]) && !char.IsHighSurrogate(p[^1])), "never half a character");
    }

    /// <summary>T653: the texts (the same keys), the bar and the button in the window at every width, with names; no pause of the window over
    /// 1.5 s while a long answer is read.</summary>
    private static void T653Looks()
    {
        var zh = ShellText.ZhTable.Keys.Where(k => k.StartsWith("chat.talk.", StringComparison.Ordinal)).ToHashSet();
        True(zh.Count >= 18 && zh.SetEquals(ShellText.EnTable.Keys.Where(k => k.StartsWith("chat.talk.", StringComparison.Ordinal))), "the same keys");
        string chat = NewDir("s666-looks");
        var model = new S643Model { Wait = 1, Part = (_, i) => i < 400 ? new ChatPart("這是第" + i + "句。", false) : null };
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var hc = vm.HomeChat;
            var (mic, voice, advance) = S666Fake(hc);
            S666Start(view, hc, mic);
            mic.Say(string.Concat(Enumerable.Repeat("很長的一句話", 30)));
            Pump(() => hc.TalkHeard.Length == 180);
            foreach (double w in new[] { 1920.0, 1280.0, 1024.0, 900.0 })
            {
                (window.Width, window.Height) = (w, 768);
                Pump(() => true);
                Pump(() => true);
                foreach (string name in new[] { HN.Talk, HN.TalkBar, HN.TalkState, HN.TalkHeard, HN.TalkDone, HN.TalkEnd })
                    True(S644Inside(Named<Control>(view, name), window), name + " inside at " + w);
            }
            foreach (string name in new[] { HN.Talk, HN.TalkDone, HN.TalkCut, HN.TalkEnd })
                True(AutomationProperties.GetName(Named<Button>(view, name)) is { Length: > 0 }, "a name: " + name);
            voice.Quick = true;
            advance(1.6);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            double last = 0, longest = 0;
            Pump(() =>
            {
                double now = watch.Elapsed.TotalSeconds;
                (longest, last) = (Math.Max(longest, now - last), now);
                return hc.Lines.Count == 2 && !hc.Answering && hc.Talk == ChatTalk.Listening && mic.Running == 1;
            });
            True(longest < 1.5, "the longest pause of the window: " + longest);
            True(voice.Overlap == 0 && string.Concat(voice.Said).Contains("這是第399句。", StringComparison.Ordinal), "read to the end");
            hc.StopTalk();
            S666Off(hc, mic, voice, "end");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T654 (the user, 2026-12-20: 「清掉同意紀錄」): an imported conversation does not bring the agreement to a cloud model along: it is
    /// asked again before anything is sent or said; imported again it is the same one; one already here keeps its own agreement.</summary>
    private static void T654ImportedConsent()
    {
        string chat = NewDir("s666-consent");
        var runtime = new S642Runtime(() => new ChatStart(new S643Model(), null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var hc = vm.HomeChat;
            var (mic, _, _) = S666Fake(hc);
            var cloud = new S648Handler((_, _) => S648Answer(200, "data: {\"choices\":[{\"delta\":{\"content\":\"雲端答案。\"}}]}\n\ndata: [DONE]\n\n", "text/event-stream"));
            hc.MakeWeb = _ => new WebAccess(cloud);
            Wait(hc.AllowNetwork(true));
            Eq(null, S647Get(hc.SaveCloud(new CloudModel("t1", "測試雲", "https://api.example.com/v1", "gpt-test"), "sk-test-000000000001")), "saved");
            hc.Prefs.Model = "cloud:t1";
            var history = new ChatHistory(chat);
            var agreed = new ChatConversation(Guid.NewGuid(), "同意過的", DateTimeOffset.Now, [new ChatTurn("user", "問"), new ChatTurn("assistant", "答")], Cloud: new ChatCloud("測試雲", "api.example.com"));
            var content = ChatBackup.Parse(ChatBackup.Make(hc.Prefs, [agreed], DateTimeOffset.Now)).Content!;
            True(content.Conversations.Single().Cloud is not null, "the backup has the agreement");

            // not here: imported without it; asked again
            True(S647Get(hc.Import(content, false)) is { Added: 1, Same: 0, Copied: 0 }, "added");
            var got = history.Load(agreed.Id)!;
            True(got.Cloud is null && got.Title == "同意過的" && got.Turns.Count == 2, "the words without the agreement");
            True(hc.Open(got), "opened");
            Eq("cloud:t1", hc.Prefs.Model, "the cloud model");
            True(hc.CloudNeedsConsent, "asked again");
            True(!hc.Send("直接送"), "not sent before 同意");
            S643Click(view, HN.Talk);
            Pump(() => S621Has(view, HN.Explain) || S621Has(view, HN.CloudConsent));
            if (S621Has(view, HN.Explain)) S643Click(view, HN.ExplainGo);
            Pump(() => S621Has(view, HN.CloudConsent));
            True(!hc.Talking && mic.Running == 0 && cloud.Seen.Count == 0, "a voice conversation asks too; nothing sent");
            S644Home(view).CloseOverlay();

            // the same backup again: the same one, not a copy
            True(S647Get(hc.Import(content, false)) is { Added: 0, Same: 1, Copied: 0 }, "the same");

            // agreed to here: it stays, and it is still the same one
            True(history.Save(got with { Cloud = new ChatCloud("測試雲", "api.example.com") }), "agreed here");
            True(S647Get(hc.Import(content, false)) is { Added: 0, Same: 1, Copied: 0 } && history.Load(agreed.Id)!.Cloud is not null, "its own agreement stays");

            // other words here: the copy has none
            True(history.Save(history.Load(agreed.Id)! with { Title = "改過的" }), "changed here");
            True(S647Get(hc.Import(content, false)) is { Copied: 1 }, "a copy");
            True(history.All().Single(c => c.Id != agreed.Id).Cloud is null && history.Load(agreed.Id)!.Cloud is not null, "the copy is asked again");
        }
        finally { Close(window, vm); }
    }

    /// <summary>Screenshots of the voice conversation (--talk-shots).</summary>
    private static void TalkShots(string dir)
    {
        const string answer = "今天台中多雲，最高大約 26 度。傍晚可能會下一點小雨，出門記得帶傘。";
        var model = new S643Model { Wait = 1, Part = (_, i) => i == 0 ? new ChatPart(answer, false) : null };
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(NewDir("s666-shots"), () => runtime);
        try
        {
            void Shot(string name)
            {
                Pump(() => true);
                Pump(() => true);
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                frame.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            Pump(() => S621Has(view, HN.Bar));
            var hc = vm.HomeChat;
            var (mic, voice, _) = S666Fake(hc);
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                string t = theme == ThemeVariant.Dark ? "dark" : "light";
                window.RequestedThemeVariant = theme;
                hc.New();
                (window.Width, window.Height) = (1280, 820);
                Shot($"talk-{t}-off");
                S666Start(view, hc, mic);
                mic.Say("今天台中的天氣怎麼樣");
                mic.Hear("要不要帶傘");
                Pump(() => hc.TalkHeard.Length > 12);
                Shot($"talk-{t}-listening");
                (window.Width, window.Height) = (900, 700);
                Shot($"talk-{t}-listening-900");
                (window.Width, window.Height) = (1280, 820);
                hc.SendTalk();
                Pump(() => voice.Running == 1 && !hc.Answering);
                Shot($"talk-{t}-speaking");
                hc.StopTalk();
            }
        }
        finally { Close(window, vm); }
    }
}
