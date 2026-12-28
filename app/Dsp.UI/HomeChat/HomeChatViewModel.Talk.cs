using System.Text;
using Avalonia.Threading;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.66: where a voice conversation is. <see cref="Asking"/>: a tool waits for 同意 on the screen.</summary>
public enum ChatTalk { Off, Starting, Listening, Thinking, Speaking, Asking }

// S6.66 (spec _handoff/S6_66_VOICE_TALK_SPEC_zh_TW.md, K1-K7 A): 語音對話. You speak, it is sent after a pause, the answer is read sentence by
// sentence, then it listens again. Only what is there is used: the recognizer, the voice and Send. What is said is always a plain question:
// never a command, never an agreement (while a tool waits for 同意 the microphone is closed). Every member is used on the window's thread.
public sealed partial class HomeChatViewModel
{
    /// <summary>K2 A: sent after this pause. A sentence the recognizer does not finish is let go after <see cref="TalkLost"/>. K6 A: ended after
    /// <see cref="TalkSilence"/> with nothing said.</summary>
    public static readonly TimeSpan TalkPause = TimeSpan.FromSeconds(1.5), TalkLost = TimeSpan.FromSeconds(3), TalkSilence = TimeSpan.FromSeconds(30);

    /// <summary>Sentences waiting are read together up to about this many characters (fewer gaps).</summary>
    private const int TalkTogether = 300;

    public ChatTalk Talk { get; private set; }

    public bool Talking => Talk != ChatTalk.Off;

    /// <summary>The words heard so far (not sent yet).</summary>
    public string TalkHeard => Join(_talkSaid.ToString(), _talkHearing);

    /// <summary>The state or the words heard changed. Only the talk's bar is drawn again, not the conversation.</summary>
    public event Action? TalkChanged;

    /// <summary>Why a voice conversation cannot start (a text key), as far as it is known; null: it can be tried.</summary>
    public string? TalkBlocked => Comparing ? "chat.talk.compare" : NoDictation ? "chat.voice.none" : NoVoice ? "chat.speak.novoice" : null;

    /// <summary>打斷 (and the space bar) has something to stop: an answer being read, or one read in part.</summary>
    public bool TalkReading => Talk == ChatTalk.Speaking || Talk == ChatTalk.Thinking && _talkRead.Length > 0;

    private int _talkTurn;                              // raised by every start and end: what was begun before is over
    private CancellationTokenSource? _talkMic, _talkVoice;
    private Task _talkVoiced = Task.CompletedTask;      // the last reading, until its thread has let the sound go
    private Task _talkListened = Task.CompletedTask;    // the last listening of a talk (朗讀 waits for it)
    private Task _spoke = Task.CompletedTask;           // the last 朗讀
    private readonly StringBuilder _talkSaid = new();
    private string _talkHearing = "";
    private ChatLine? _talkAnswer;                      // the answer waited for or read; null while listening
    private string _talkRead = "";                      // how much of it was taken to be read (as written)
    private readonly Queue<(int From, int To, string Words)> _talkQueue = new();
    private ChatLine? _talkAsked;                       // the card 需要你在畫面上同意 was said for
    private bool _talkNotice, _talkCut;

    private void TalkRaise()
    {
        if (!_disposed) TalkChanged?.Invoke();
    }

    private void TalkTo(ChatTalk state)
    {
        if (Talk == state) return;
        Talk = state;
        TalkRaise();
    }

    /// <summary>語音對話: looks for a recognizer and a voice, then listens. What cannot be done is said (<see cref="DictationSaid"/>). A cloud
    /// model's agreement is asked by the window first; without it nothing starts.</summary>
    public async Task StartTalk()
    {
        if (_disposed || Talking) return;
        if (Comparing) { DictationSaid?.Invoke("chat.talk.compare", []); return; }
        if (Answering) { DictationSaid?.Invoke("chat.talk.busy", []); return; }
        if (Prefs.Model.StartsWith(ChatNetwork.CloudPrefix, StringComparison.Ordinal) && (CloudNow is null || !Network.Allowed || CloudNeedsConsent))
        {
            DictationSaid?.Invoke("chat.talk.cloud", []);
            return;
        }
        StopListening();
        StopSpeaking();
        int turn = ++_talkTurn;
        Talk = ChatTalk.Starting;
        Raise(false);
        TalkRaise();
        var dictation = DictationNow;
        var voice = VoiceNow;
        string language = SpeechLanguage;
        var (engine, available, has, failed) = await Task.Run(() =>
        {
            try { return (dictation.Engine(language), voice.Available, voice.Available && voice.Has(language), false); }
            catch (DictationException) { return (null, false, false, true); }
        });
        if (_disposed || turn != _talkTurn) return;
        if (failed) { StopTalk("chat.voice.failed"); return; }
        (NoDictation, NoVoice) = (engine is null, !available);
        if (engine is null || !available) { StopTalk(engine is null ? "chat.voice.none" : "chat.speak.novoice"); return; }
        if (!engine.ForLanguage)
            DictationSaid?.Invoke("chat.voice.otherlang", [Words(language == "en" ? "chat.voice.lang.en" : "chat.voice.lang.zh"), engine.Name]);
        else if (!has) DictationSaid?.Invoke("chat.speak.otherlang", []);
        await TalkListen();
    }

    /// <summary>結束, Esc, another page or conversation, the window closing: the microphone and the sound are let go. An answer still coming goes on
    /// as words. <paramref name="why"/>: a text key to say (what was heard and not sent goes into the input box then).</summary>
    public void StopTalk(string? why = null)
    {
        if (!Talking) return;
        _talkTurn++;
        string heard = why is null ? "" : TalkHeard;
        Talk = ChatTalk.Off;
        TalkMicOff();
        TalkVoiceOff();
        _talkAnswer = _talkAsked = null;
        _talkRead = "";
        _talkCut = false;
        if (_disposed) return;
        Raise(false);
        TalkRaise();
        if (heard.Length > 0) Dictated?.Invoke(heard);
        if (why is not null) DictationSaid?.Invoke(why, []);
    }

    private void TalkMicOff()
    {
        var stop = _talkMic;
        _talkMic = null;
        _talkSaid.Clear();
        _talkHearing = "";
        // cancelled, not disposed: the listening task disposes it when it is done
        try { stop?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private void TalkVoiceOff()
    {
        _talkQueue.Clear();
        _talkNotice = false;
        var stop = _talkVoice;
        _talkVoice = null;
        try { stop?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    // ------------------------------------------------------------------ listening

    /// <summary>The microphone opens only when the voice has let the sound go (K3 A) and the last listening its microphone.</summary>
    private async Task TalkListen()
    {
        int turn = _talkTurn;
        while (!_talkVoiced.IsCompleted || !_spoke.IsCompleted || !_listened.IsCompleted) await Task.WhenAll(_talkVoiced, _spoke, _listened);
        if (_disposed || turn != _talkTurn) return;
        // Codex #1: a question typed meanwhile is answered first (it listens after that)
        if (_talkAnswer is not null)
        {
            if (Talk == ChatTalk.Starting) TalkTo(ChatTalk.Thinking);
            TalkFollow();
            return;
        }
        if (_talkMic is not null) return;
        var dictation = DictationNow;
        string language = SpeechLanguage;
        var stop = _talkMic = new CancellationTokenSource();
        var token = stop.Token;
        DateTimeOffset last = DictationClock(), said = last;
        Talk = ChatTalk.Listening;
        TalkRaise();
        bool Mine() => !_disposed && ReferenceEquals(_talkMic, stop);
        void Heard(string words) => Dispatcher.UIThread.Post(() =>
        {
            if (!Mine()) return;
            last = DictationClock();
            _talkHearing = words;
            TalkRaise();
        });
        void Said(string words) => Dispatcher.UIThread.Post(() =>
        {
            if (!Mine()) return;
            last = said = DictationClock();
            _talkHearing = "";
            string all = Join(_talkSaid.ToString(), words);
            _talkSaid.Clear().Append(all);
            TalkRaise();
            if (_talkSaid.Length >= MaxInput) SendTalk();
        });
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try { await Task.Delay(100, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!Mine()) return;
                    var now = DictationClock();
                    // the recognizer gave this one up (a noise): not sent
                    if (_talkHearing.Length > 0 && now - last >= TalkLost) { _talkHearing = ""; TalkRaise(); }
                    // Codex #10: a noise that goes on and on never becomes a sentence
                    if (_talkSaid.Length == 0 && now - said >= DictationLongest) { _talkHearing = ""; StopTalk("chat.talk.silent"); return; }
                    if (_talkHearing.Length > 0) return;
                    if (_talkSaid.Length > 0) { if (now - last >= TalkPause) SendTalk(); }
                    else if (now - said >= TalkSilence) StopTalk("chat.talk.silent");
                });
            }
        });
        string? problem = null;
        var listening = Task.Run(() =>
        {
            try { dictation.Listen(language, Heard, Said, token); }
            catch (DictationException e) { problem = e.Key; }
            catch (Exception e) when (e is not OutOfMemoryException) { problem = "chat.voice.failed"; }
        });
        _listened = _talkListened = listening;
        _ = listening.ContinueWith(_ => Dispatcher.UIThread.Post(() =>
        {
            bool mine = ReferenceEquals(_talkMic, stop);
            try { stop.Cancel(); }
            catch (ObjectDisposedException) { }
            stop.Dispose();
            if (!mine || _disposed) return;
            // ended by itself: the microphone went away, or a problem
            StopTalk(problem ?? "chat.voice.failed");
        }), TaskScheduler.Default);
    }

    /// <summary>說完了, or the pause: what was heard is sent as a plain question. Nothing heard: it goes on listening.</summary>
    public void SendTalk()
    {
        if (Talk != ChatTalk.Listening || TalkHeard.Trim().Length == 0) return;
        // Send closes the microphone (TalkAsked); not sent (a cloud model not agreed to, or busy): the words go into the input box
        if (!Send(TalkHeard, MaxInput, false)) StopTalk("chat.talk.notsent");          // codex674c #5: what was said leaves the box's mark as it is
    }

    /// <summary>A question (said, typed or asked again) went out while a voice conversation is on: its answer is the one to read.</summary>
    private void TalkAsked(ChatLine answer)
    {
        TalkMicOff();
        TalkVoiceOff();
        _talkAnswer = answer;
        _talkAsked = null;
        _talkRead = "";
        _talkCut = false;
        if (Talk != ChatTalk.Starting) TalkTo(ChatTalk.Thinking);
    }

    // ------------------------------------------------------------------ the answer

    /// <summary>The conversation changed (<see cref="Raise"/>): the answer grew or ended, or a tool asks.</summary>
    private void TalkFollow()
    {
        if (_disposed || _talkAnswer is not { } answer || Talk is ChatTalk.Off or ChatTalk.Starting) return;
        if (!Lines.Contains(answer)) { StopTalk(); return; }
        if (answer.Problem is not null) { StopTalk("chat.talk.problem"); return; }
        // Codex #5: it broke off in the middle
        if (answer.Broke) { StopTalk("chat.talk.broke"); return; }
        // 停止 was pressed: the rest is not read
        if (answer.Stopped && !_talkCut)
        {
            TalkVoiceOff();
            _talkCut = true;
        }
        if (_talkCut)
        {
            if (answer.Streaming) TalkTo(ChatTalk.Thinking);
            else TalkDone();
            return;
        }
        var asking = TalkCard();
        // Codex #14: calls written as text, round by round (the words of a later round stay)
        string now = answer.Text;
        int round = Math.Min(answer.RoundStart, now.Length);
        string text = ChatToolResults.WithoutCalls(now[..round]) + ChatToolResults.WithoutCalls(now[round..]);
        // the words of a round may be taken back: go on from what is still the same
        if (!text.StartsWith(_talkRead, StringComparison.Ordinal))
        {
            int same = text.AsSpan().CommonPrefixLength(_talkRead);
            // Codex #13: what waits to be read and was changed is not read; that sentence is taken again
            var waits = _talkQueue.ToList();
            _talkQueue.Clear();
            foreach (var w in waits)
                if (w.To <= same) _talkQueue.Enqueue(w);
                else same = Math.Min(same, w.From);
            _talkRead = text[..same];
        }
        var (pieces, next) = ChatSpeech.Sentences(text, _talkRead.Length, !answer.Streaming || asking is not null);
        int at = _talkRead.Length;
        _talkRead = text[..next];
        foreach (string piece in pieces)
        {
            string words = ChatSpeech.PieceWords(piece, Words("chat.speak.code"));
            if (words.Any(char.IsLetterOrDigit)) _talkQueue.Enqueue((at, at + piece.Length, words));
            at += piece.Length;
        }
        if (asking is not null && !ReferenceEquals(asking, _talkAsked))
        {
            (_talkAsked, _talkNotice) = (asking, true);
            // Codex #7: the reading stops here; the sentences not begun are read after the decision
            var stop = _talkVoice;
            _talkVoice = null;
            try { stop?.Cancel(); }
            catch (ObjectDisposedException) { }
        }
        TalkSay();
    }

    private ChatLine? TalkCard() => Lines.FirstOrDefault(l => l.Role == "tool" && l.ToolState == "asking");

    /// <summary>Reads what is next; with nothing left of a whole answer it listens again. While a tool asks only the notice is read.</summary>
    private void TalkSay()
    {
        if (_disposed || _talkAnswer is not { } answer || Talk is ChatTalk.Off or ChatTalk.Starting) return;
        bool asking = TalkCard() is not null;
        if (_talkVoice is not null) { if (asking) TalkTo(ChatTalk.Asking); return; }
        string words = "";
        if (asking)
        {
            TalkTo(ChatTalk.Asking);
            if (!_talkNotice) return;
            words = Words("chat.talk.consent");
        }
        else
        {
            while (_talkQueue.Count > 0 && (words.Length == 0 || words.Length + _talkQueue.Peek().Words.Length <= TalkTogether)) words += (words.Length > 0 ? " " : "") + _talkQueue.Dequeue().Words;
            if (words.Length == 0)
            {
                if (answer.Streaming) TalkTo(ChatTalk.Thinking);
                else TalkDone();
                return;
            }
            TalkTo(ChatTalk.Speaking);
        }
        _talkNotice = false;
        _talkVoiced = TalkRead(words, _talkVoiced);
    }

    private async Task TalkRead(string words, Task before)
    {
        var stop = _talkVoice = new CancellationTokenSource();
        var token = stop.Token;
        var voice = VoiceNow;
        string language = SpeechLanguage;
        bool failed = false;
        // K3 A: never while the microphone is open, never two at once
        await Task.WhenAll(before, _spoke, _listened);
        if (!token.IsCancellationRequested)
            await Task.Run(() =>
            {
                try { voice.Speak(words, language, token); }
                catch (Exception e) when (e is not OutOfMemoryException) { failed = true; }
            });
        bool mine = ReferenceEquals(_talkVoice, stop);
        stop.Dispose();
        if (!mine) return;
        _talkVoice = null;
        if (_disposed) return;
        if (failed) StopTalk("chat.talk.nosound");
        else TalkSay();
    }

    /// <summary>The answer is read (or cut): listens again.</summary>
    private void TalkDone()
    {
        _talkAnswer = _talkAsked = null;
        _talkCut = false;
        _ = TalkListen();
    }

    /// <summary>打斷 or the space bar (K3 A): the reading stops (and the answer, when it is still coming), and it is the person's turn.</summary>
    public void CutTalk()
    {
        if (_talkAnswer is null || Talk is not (ChatTalk.Thinking or ChatTalk.Speaking or ChatTalk.Asking)) return;
        TalkVoiceOff();
        _talkCut = true;
        if (_talkAnswer.Streaming) Stop();
        TalkFollow();
    }

    /// <summary>Two parts of what was said: a space only between two words of letters (as the input box does).</summary>
    private static string Join(string a, string b) =>
        a.Length > 0 && b.Length > 0 && char.IsLetterOrDigit(a[^1]) && a[^1] < 0x2E80 && char.IsLetterOrDigit(b[0]) && b[0] < 0x2E80 ? a + " " + b : a + b;
}
