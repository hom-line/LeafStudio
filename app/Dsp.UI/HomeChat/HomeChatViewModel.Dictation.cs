using Avalonia.Threading;

namespace DuplexScanPDF.Shell.UI.HomeChat;

// S6.50 (V1-V5 A): 🎤 語音輸入. The words go into the input box (the view puts them at the caret); nothing is sent by itself.
public sealed partial class HomeChatViewModel
{
    /// <summary>The recognizer (tests give their own); null: Windows' own.</summary>
    public IChatDictation? Dictation { get; set; }

    private IChatDictation DictationNow => Dictation ??= new WindowsDictation();

    /// <summary>The last look found no recognizer at all: 🎤 is grey (with the reason). A later look that finds one clears it (agy650 #13).</summary>
    public bool NoDictation { get; private set; }

    /// <summary>The microphone is open.</summary>
    public bool Listening => _listening is not null;

    /// <summary>🎤 was pressed and the recognizer is being looked for or started (agy650 #2: 🎤 again or Esc cancels it).</summary>
    public bool ListenStarting => _starting;

    /// <summary>The words so far of the sentence being said (shown grey); "" between sentences.</summary>
    public string Hearing { get; private set; } = "";

    /// <summary>A sentence done: the view puts it at the caret.</summary>
    public event Action<string>? Dictated;

    /// <summary>S6.74 (T6 A): text another page gives to Leaf Chat (問 Leaf Chat of 測試): the view puts it in the box, never sends it. Kept until
    /// the view is there to take it.</summary>
    public string? Offered { get; private set; }
    public event Action? OfferedChanged;

    public void Offer(string text) => Offer(text, readOnly: true);

    /// <summary>S6.LH5 (G9 A): <paramref name="readOnly"/> false: the question keeps its tools (the failures of the turn card's tests).</summary>
    public void Offer(string text, bool readOnly)
    {
        (Offered, _offerReadOnly) = (text, readOnly);
        OfferedChanged?.Invoke();
    }

    private bool _offerReadOnly = true;

    /// <summary>The view took it. The next question sent goes without tools (spec T6 A: the AI only reads what it is given).</summary>
    internal string? TakeOffer(bool put = true)
    {
        string? text = Offered;
        Offered = null;
        if (put && text is { Length: > 0 } && _offerReadOnly) ReadOnlyNext = true;
        return text;
    }

    /// <summary>S6.74 (T6 A, codex674 #7): the next question is sent with no tool at all (no command, no MCP, no change of a file or note).</summary>
    public bool ReadOnlyNext { get; internal set; }

    /// <summary>Why listening stopped by itself, or why it could not start (a text key with its arguments).</summary>
    public event Action<string, object[]>? DictationSaid;

    /// <summary>Listening, starting or the words so far changed. Only the 🎤 line is redrawn, never the conversation (agy650 #6).</summary>
    public event Action? DictationChanged;

    /// <summary>V4 A: listening stops after this long with no words, and after this long in all.</summary>
    public static readonly TimeSpan DictationSilence = TimeSpan.FromSeconds(8), DictationLongest = TimeSpan.FromSeconds(60);

    /// <summary>The clock the limits are counted on (tests give their own).</summary>
    internal Func<DateTimeOffset> DictationClock { get; set; } = () => DateTimeOffset.UtcNow;

    private CancellationTokenSource? _listening;
    private bool _starting;
    private int _listenTurn;

    /// <summary>The last listening, until its thread has let the microphone go (agy650 #3: never two at once).</summary>
    private Task _listened = Task.CompletedTask;

    private void DictationRaise()
    {
        if (!_disposed) DictationChanged?.Invoke();
    }

    /// <summary>The recognizer for the screen's language, for 設定 → 一般 (null: none at all). Looked for off the window's thread.</summary>
    public async Task<DictationEngine?> FindDictation()
    {
        var dictation = DictationNow;
        string language = SpeechLanguage;
        var found = await Task.Run(() =>
        {
            try { return dictation.Engine(language); }
            catch (DictationException) { return null; }
        });
        if (!_disposed && NoDictation != (found is null) && !Listening)
        {
            NoDictation = found is null;
            DictationRaise();
        }
        return found;
    }

    /// <summary>🎤: starts listening; when listening or starting, stops.</summary>
    public async Task ToggleListening()
    {
        // S6.66: a voice conversation has the microphone
        if (_disposed || Talking) return;
        if (Listening || _starting) { StopListening(); return; }
        int turn = ++_listenTurn;
        _starting = true;
        DictationRaise();
        try
        {
            var dictation = DictationNow;
            string language = SpeechLanguage;
            DictationEngine? engine = null;
            bool failed = false;
            try { engine = await Task.Run(() => dictation.Engine(language)); }
            catch (DictationException) { failed = true; }
            // the last listening lets the microphone go first
            await _listened;
            // S6.66 (Codex #4): and a voice conversation that just ended, the sound
            await _talkVoiced;
            // pressed again, Esc, or the conversation changed while the recognizer was looked for: this press is over
            if (_disposed || turn != _listenTurn) return;
            if (failed) { DictationSaid?.Invoke("chat.voice.failed", []); return; }
            NoDictation = engine is null;
            if (engine is null) { DictationSaid?.Invoke("chat.voice.none", []); return; }
            if (!engine.ForLanguage)
                DictationSaid?.Invoke("chat.voice.otherlang", [Words(language == "en" ? "chat.voice.lang.en" : "chat.voice.lang.zh"), engine.Name]);
            Listen(dictation, language);
        }
        finally
        {
            if (turn == _listenTurn) _starting = false;
            DictationRaise();
        }
    }

    private void Listen(IChatDictation dictation, string language)
    {
        var stop = _listening = new CancellationTokenSource();
        var token = stop.Token;
        DateTimeOffset started = DictationClock(), last = started;
        Hearing = "";
        _starting = false;
        DictationRaise();
        void Heard(string words) => Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !ReferenceEquals(_listening, stop)) return;
            last = DictationClock();
            Hearing = words;
            DictationRaise();
        });
        void Said(string words) => Dispatcher.UIThread.Post(() =>
        {
            if (_disposed || !ReferenceEquals(_listening, stop)) return;
            last = DictationClock();
            Hearing = "";
            Dictated?.Invoke(words);
            DictationRaise();
        });
        // V4 A: the limits, counted on the window's thread; the loop ends when listening does (agy650 #1: always cancelled)
        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try { await Task.Delay(100, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_disposed || !ReferenceEquals(_listening, stop)) return;
                    var now = DictationClock();
                    string? why = now - started >= DictationLongest ? "chat.voice.longest" : now - last >= DictationSilence ? "chat.voice.silent" : null;
                    if (why is null) return;
                    StopListening();
                    DictationSaid?.Invoke(why, []);
                });
            }
        });
        string? problem = null;
        var listening = Task.Run(() =>
        {
            try { dictation.Listen(language, Heard, Said, token); }
            catch (DictationException e) { problem = e.Key; }
            catch (Exception e) when (e is InvalidOperationException or ObjectDisposedException or System.Runtime.InteropServices.ExternalException) { problem = "chat.voice.failed"; }
        });
        _listened = listening;
        _ = listening.ContinueWith(_ => Dispatcher.UIThread.Post(() =>
        {
            bool mine = ReferenceEquals(_listening, stop);
            // cancelled before disposed: the limit loop sees it and ends (agy650 #1)
            try { stop.Cancel(); }
            catch (ObjectDisposedException) { }
            stop.Dispose();
            if (!mine) return;
            // ended by itself (the end of a sound file, or a problem)
            _listening = null;
            Hearing = "";
            DictationRaise();
            if (problem is not null && !_disposed) DictationSaid?.Invoke(problem, []);
        }), TaskScheduler.Default);
    }

    /// <summary>Closes the microphone (or cancels a start); the words already put in stay.</summary>
    public void StopListening()
    {
        _listenTurn++;
        bool starting = _starting;
        _starting = false;
        var stop = _listening;
        _listening = null;
        // cancelled, not disposed: the listening task disposes it when it is done
        try { stop?.Cancel(); }
        catch (ObjectDisposedException) { }
        if (stop is null && !starting) return;
        Hearing = "";
        DictationRaise();
    }
}
