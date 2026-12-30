using System.Text;
using Avalonia.Threading;
using System.Runtime.InteropServices;
using DuplexScanPDF.Translate;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.47: branches (P4 A), the summary of the first turns (P5 A) and what is exported (P1 A).</summary>
public sealed partial class HomeChatViewModel
{
    /// <summary>S6.47 (P4 A): where this conversation was branched from; null: it was not.</summary>
    public ChatBranch? From { get; private set; }

    /// <summary>S6.47 (P5 A): the first turns, written short; null: none.</summary>
    public ChatSummary? Summary { get; private set; }

    /// <summary>The title of the conversation this one was branched from; null while not known or when it is gone (<see cref="ParentGone"/>).</summary>
    public string? ParentTitle { get; private set; }

    public bool ParentGone { get; private set; }

    /// <summary>The conversations branched from this one: their id, title and after how many turns.</summary>
    public IReadOnlyList<(Guid Id, string Title, int Turn)> Branches { get; private set; } = [];

    /// <summary>True while the model writes the summary (停止 stops it; nothing changes then).</summary>
    public bool Compacting { get; private set; }

    /// <summary>How many turns are kept up to and with line <paramref name="i"/> (branches and the summary count turns, not lines).</summary>
    public int TurnCountTo(int i) => Lines.Take(i + 1).Count(Kept);

    /// <summary>The turns as they are kept (what 匯出 writes).</summary>
    public IReadOnlyList<ChatTurn> TurnsNow => Turns();

    /// <summary>The turns that go to the model: with a summary, it and Leaf Chat's short reply stand for the first turns.</summary>
    private List<ChatTurn> AskTurns(IEnumerable<ChatLine>? upTo = null)
    {
        var turns = upTo is null ? Turns() : TurnsOf(upTo);
        if (Summary is not { } s || s.Turns >= turns.Count || turns[s.Turns].Role != "user") return turns;
        return [new ChatTurn("user", Words("chat.compact.intro") + "\n" + s.Text), new ChatTurn("assistant", Words("chat.compact.ok")), .. turns.Skip(s.Turns)];
    }

    /// <summary>The parent's title and the branches of this conversation, read from the saved ones off the window's thread.</summary>
    private async Task Family()
    {
        Guid id = Id;
        var from = From;
        if (_history is not { } history) return;
        // every saved conversation, not only the newest 200: an older parent is not "gone" (agy647 #9)
        var (parent, saved) = await Task.Run(() => (from is null ? null : history.Load(from.Parent), history.All()));
        if (_disposed || id != Id) return;
        ParentGone = from is not null && parent is null;
        ParentTitle = parent?.Title;
        Branches = [.. saved.Where(c => c.From?.Parent == id).OrderBy(c => c.From!.Turn).ThenBy(c => c.Updated).Select(c => (c.Id, c.Title, c.From!.Turn))];
        Raise(false);
    }

    /// <summary>S6.47 (P4 A): a new conversation with the turns up to <paramref name="line"/> (its attachments' references and cards too), in the same
    /// folder, titled "… ⎇"; this one is saved first. The new one is shown. Null when nothing could be branched or saved.</summary>
    public async Task<Guid?> Branch(ChatLine line)
    {
        if (_disposed || Answering || _branching || _history is not { } history) return null;
        int at = Lines.IndexOf(line);
        if (at < 0) return null;
        // agy649 #8: a side-by-side turn goes whole (its other answers too)
        if (line.Side.Length > 0) while (at + 1 < Lines.Count && Lines[at + 1].Group == line.Group && Lines[at + 1].Side.Length > 0) at++;
        // CHAT_VERSIONS (V7 A): only the version shown goes
        List<ChatTurn> turns = [.. TurnsOf(Lines.Take(at + 1)).Select(t => t with { Versions = null, Shown = 0 })];
        if (turns.Count == 0) return null;
        Save();
        string title = (Title.Length > 0 ? Title : ChatHistory.TitleOf(turns)) + " ⎇";
        if (title.Length > 80) title = title[..78] + " ⎇";
        var child = new ChatConversation(Guid.NewGuid(), title, DateTimeOffset.Now, turns, Folder, true, new ChatBranch(Id, turns.Count),
            Summary is { } s && s.Turns < turns.Count ? s : null) { Memory = MemoryUsed, NoMemory = NoMemory };          // S6.LH4: the same memory
        Guid parent = Id;
        int opening = _opening;          // S6.68 (review 2): one picked meanwhile is not taken back
        _branching = true;
        try
        {
            var done = _saving.ContinueWith(_ => history.Save(child), TaskScheduler.Default);
            _saving = done;
            if (!await done || _disposed) return null;
            StoredHere();
            // another conversation was opened meanwhile, or an answer started: the branch is saved, not shown
            if (Answering || Id != parent || opening != _opening) return child.Id;
            return Open(child) ? child.Id : null;
        }
        finally { _branching = false; }
    }

    private bool _branching;

    /// <summary>Shows a saved conversation by its id (the parent, a branch); false when it is gone.</summary>
    public async Task<bool> OpenSaved(Guid id)
    {
        if (_history is not { } history || _disposed || Answering) return false;
        int mine = ++_opening;          // S6.68 (F2 A): only the last one asked for is shown (新對話, 刪除 and another open count too)
        ChatConversation? c;
        while (true)
        {
            var written = _saving;
            await written;   // what is waiting to be written (or deleted) first
            c = await Task.Run(() => history.Load(id));
            if (ReferenceEquals(written, _saving) || _disposed || mine != _opening) break;          // review: written meanwhile: read again
        }
        return c is not null && !_disposed && mine == _opening && OpenCore(c);
    }

    private int _opening;

    /// <summary>S6.68 (F2 A): one picked in the list, as it is on the disk once what waits to be written is written (the list may show an
    /// older copy); without a folder for conversations, as it is.</summary>
    public Task<bool> OpenLatest(ChatConversation c) => _history is null ? Task.FromResult(Open(c)) : OpenSaved(c.Id);

    /// <summary>S6.47 (P5 A): the turns before the last <see cref="KeptRounds"/> questions are written short by the model in use (no tools, no 📖,
    /// no thinking, at most <see cref="ChatSummary.MaxText"/> characters). What it says: the key of the words to tell the person.</summary>
    public const int KeptRounds = 2;

    /// <summary>S6.LH2: what 壓縮 would write short now; null when nothing can be (fewer than <see cref="KeptRounds"/> questions after the summary).</summary>
    private CompactAsk? CompactPlan()
    {
        var turns = Turns();
        int keep = turns.Count, rounds = 0;
        for (int i = turns.Count - 1; i >= 0; i--)
            if (turns[i].Role == "user" && ++rounds == KeptRounds) { keep = i; break; }
        if (rounds < KeptRounds || keep <= (Summary?.Turns ?? 0)) return null;
        int chars = turns.Take(keep).Skip(Summary?.Turns ?? 0).Sum(t => ChatModelClient.Said(t).Length);
        return new CompactAsk(new ChatAsk([new ChatTurn("user", CompactPrompt(turns, keep, Summary))], "", 0.3, ChatThinking.Off, 1024), keep) { Chars = chars };
    }

    public async Task<string> Compact()
    {
        if (_disposed || Answering) return "chat.compact.busy";
        if (CompactPlan() is not { } plan) return "chat.compact.none";
        int keep = plan.Keep;
        var cloud = CloudNow;
        if (Eval is null && Prefs.Model.StartsWith(ChatNetwork.CloudPrefix, StringComparison.Ordinal) && (cloud is null || !Network.Allowed || CloudNeedsConsent)) return "chat.cloud.notready";
        StopTalk();   // S6.66
        Guid id = Id;
        var stop = _answering = new CancellationTokenSource();
        Compacting = true;
        Raise(false);
        string text = "", problem = "";
        bool stopped;
        try
        {
            (text, problem) = await Task.Run(() => Summarize(plan.Ask, stop.Token, cloud));
        }
        finally
        {
            // agy647 #7: read before it is disposed; only this compaction's state is cleared (New() may have started another)
            stopped = stop.IsCancellationRequested;
            if (ReferenceEquals(_answering, stop)) { _answering = null; Compacting = false; }
            stop.Dispose();
        }
        if (_disposed) return "chat.compact.failed";
        text = text.Trim();
        if (stopped || id != Id) { Raise(false); return "chat.compact.stopped"; }
        if (problem.Length > 0 || text.Length == 0) { Raise(false); return "chat.compact.failed"; }
        Summary = new ChatSummary(text.Length > ChatSummary.MaxText ? text[..ChatSummary.MaxText] : text, keep);
        Eval?.Sink(new ChatEvalEvent.Compacted());          // S6.LH6
        Save();
        Raise(false);
        return "chat.compact.done";
    }

    /// <summary>還原: the model is sent the turns themselves again.</summary>
    public bool Uncompact()
    {
        if (_disposed || Answering || Summary is null) return false;
        Summary = null;
        Save();
        Raise(false);
        return true;
    }

    /// <summary>What the model is asked: the earlier summary (if any) and the turns to write short, at most <see cref="MaxCompactChars"/>
    /// characters (the newest kept when it is longer).</summary>
    public const int MaxCompactChars = 24_000;

    private string CompactPrompt(List<ChatTurn> turns, int keep, ChatSummary? before)
    {
        var said = new StringBuilder();
        foreach (var t in turns.Take(keep).Skip(before is { } b && b.Turns < keep ? b.Turns : 0))
            said.Append(t.Role == "user" ? Words("chat.compact.user") : "Leaf Chat").Append('：').Append(t.Text.ReplaceLineEndings(" ")).Append('\n');
        string text = said.ToString();
        if (text.Length > MaxCompactChars) text = text[^MaxCompactChars..];
        return Words("chat.compact.ask") + "\n\n" + (before is { } prev && prev.Turns < keep ? Words("chat.compact.before") + "\n" + prev.Text + "\n\n" : "") + text;
    }

    private async Task<(string Text, string Problem)> Summarize(ChatAsk ask, CancellationToken stop, CloudModel? cloud)
    {
        var text = new StringBuilder();
        try
        {
            // the runtime reads the settings file before it starts: what was just changed is written first (as Run does)
            await _prefsSaving.ConfigureAwait(false);
            // S6.48: the model in use writes it (a cloud one only when this conversation was agreed to; the view asks first)
            using var cloudRuntime = cloud is not null && Eval is null ? new CloudRuntime(this, cloud) : null;
            IChatRuntime? runtime = Eval?.Runtime ?? cloudRuntime ?? (_runtime ??= _makeRuntime());          // S6.LH6 (E13 A)
            if (runtime is null) return ("", "runtime");
            var started = await runtime.Start(stop).ConfigureAwait(false);
            if (started.Model is not { } model) return ("", started.Problem ?? "runtime");
            await foreach (var part in model.Stream(ask, stop).ConfigureAwait(false))
                if (!part.Thought && text.Length < ChatSummary.MaxText * 2) text.Append(part.Text);
            return (text.ToString(), "");
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return ("", ""); }
        // a time-out (not 停止) or a runtime already closed: the summary failed, nothing changes
        catch (Exception e) when (e is ModelEngineException or HttpRequestException or IOException or OperationCanceledException or ObjectDisposedException
            or InvalidOperationException or WebProblem) { return ("", "engine"); }
    }

    /// <summary>S6.47 (P1 A): the conversation as Markdown for 匯出: its title, then each turn under "你" or "Leaf Chat".</summary>
    public static string ConversationMarkdown(string title, IEnumerable<ChatTurn> turns, Func<string, string> t)
    {
        var s = new StringBuilder();
        s.Append("# ").Append(title.Length > 0 ? title : "Leaf Chat").Append("\n\n");
        foreach (var turn in turns)
        {
            s.Append("## ").Append(turn.Role == "user" ? t(turn.Steer ? "chat.steer.label" : "chat.compact.user") : "Leaf Chat").Append("\n\n").Append(turn.Text.Trim()).Append("\n\n");
            // S6.LH3 (D3 A): the answer's to-do list
            if (turn.Todos is { Count: > 0 } todos)
                foreach (var item in todos)
                    s.Append(item.Status == ChatTodos.Done ? "- [x] " : "- [ ] ").Append(item.Status == ChatTodos.Cancelled ? "~~" + item.Content + "~~" : item.Content).Append('\n');
            if (turn.Todos is { Count: > 0 }) s.Append('\n');
        }
        return s.ToString();
    }

    // ------------------------------------------------------------------ S6.47 (P7 A): 朗讀

    /// <summary>The voice (tests give their own); null: Windows' own.</summary>
    public IChatVoice? Voice { get; set; }

    private IChatVoice VoiceNow => Voice ??= new WindowsVoice();

    /// <summary>The first press found no voice at all: the buttons are grey (with the reason) from then on.</summary>
    public bool NoVoice { get; private set; }

    /// <summary>The answer being read; null: none.</summary>
    public ChatLine? Speaking { get; private set; }

    private CancellationTokenSource? _speaking;

    /// <summary>The language of the voice to read with: the screen's ("zh" or "en").</summary>
    public string SpeechLanguage => Words("chat.speak.lang") == "en" ? "en" : "zh";   // asked each time: the language can change (agy647 #11)

    /// <summary>Reads <paramref name="line"/> aloud, or stops it when it is the one being read (one at a time). The key of what to tell the
    /// person, or null: "chat.speak.novoice" (no voice at all: nothing is read), "chat.speak.otherlang" (the default voice reads it).</summary>
    public async Task<string?> Speak(ChatLine line)
    {
        // S6.66: a voice conversation has the sound
        if (_disposed || Talking) return null;
        if (ReferenceEquals(Speaking, line)) { StopSpeaking(); return null; }
        StopSpeaking();
        // pressed again (or the conversation changed) while the voices were looked for: this press is over (agy647 #4)
        int turn = ++_speakTurn;
        var voice = VoiceNow;
        string language = SpeechLanguage;
        bool available = false, has = false;
        await Task.Run(() => (available, has) = (voice.Available, voice.Available && voice.Has(language)));
        // S6.66 (Codex #4): a voice conversation that just ended lets the microphone and the sound go first
        await Task.WhenAll(_talkListened, _talkVoiced);
        if (_disposed || Talking || turn != _speakTurn || !Lines.Contains(line)) return null;
        if (!available) { NoVoice = true; Raise(false); return "chat.speak.novoice"; }
        string words = ChatSpeech.Words(line.Text, Words("chat.speak.code"));
        if (words.Length == 0) return null;
        var stop = _speaking = new CancellationTokenSource();
        var token = stop.Token;
        Speaking = line;
        Raise(false);
        var reading = Task.Run(() =>
        {
            try { voice.Speak(words, language, token); }
            catch (Exception e) when (e is InvalidOperationException or ExternalException or ObjectDisposedException) { }
        });
        // S6.66: a voice conversation started now waits until this one has let the sound go
        _spoke = Task.WhenAll(_spoke, reading.ContinueWith(_ => { }, TaskScheduler.Default));
        _ = reading.ContinueWith(_ =>
        {
            stop.Dispose();   // only once the voice is done with it
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(_speaking, stop)) return;
                _speaking = null;
                Speaking = null;
                if (!_disposed) Raise(false);
            });
        }, TaskScheduler.Default);
        return has ? null : "chat.speak.otherlang";
    }

    private int _speakTurn;

    public void StopSpeaking()
    {
        _speakTurn++;
        var stop = _speaking;
        _speaking = null;
        // cancelled, not disposed: the reading thread disposes it when it is done
        try { stop?.Cancel(); }
        catch (ObjectDisposedException) { }
        if (Speaking is null) return;
        Speaking = null;
        if (!_disposed) Raise(false);
    }

    // ------------------------------------------------------------------ S6.47 (P6 A): 備份

    /// <summary>The backup file's bytes: the settings and every saved conversation (the one shown is saved first).</summary>
    public async Task<byte[]> Backup()
    {
        if (Lines.Count > 0 && !Answering) Save();
        await _saving;
        var history = _history;
        var store = Memory;          // S6.LH4 (8): with the memory
        string json = Prefs.ToJson();
        return await Task.Run(() => ChatBackup.Make(ChatPrefs.Parse(json), history?.All() ?? [], DateTimeOffset.Now, store is null ? [] : ChatBackup.MemoryOf(store)));
    }

    /// <summary>A backup is being imported.</summary>
    public bool Importing { get; private set; }

    /// <summary>Merges a backup that was read (<see cref="ChatBackup.Read"/>): the conversations on the save chain (after anything waiting to be
    /// written, before anything after), then the settings into the live ones on the window's thread, saved. Null while an answer is coming or
    /// another import runs (agy647 #3).</summary>
    public async Task<ChatBackupResult?> Import(ChatBackupContent content, bool settings)
    {
        if (_disposed || Answering || Importing || _history is not { } history) return null;
        Importing = true;
        try
        {
            var store = Memory;
            var job = _saving.ContinueWith(_ =>
            {
                var done = ChatBackup.ImportConversations(content, history);
                // S6.LH4 (8): the memory item by item; a place that could not be joined counts as failed
                int lost = store is null ? content.Memory.Count : ChatBackup.ImportMemory(content, store);
                return done with { Failed = done.Failed + lost };
            }, TaskScheduler.Default);
            _saving = job;
            var (added, same, copied, failed, pinned) = await job;
            if (content.Memory.Count > 0) RaiseMemoryChanged();
            if (_disposed) return new ChatBackupResult(added, same, copied, failed, 0, 0, 0, false);
            var (presets, templates, skills) = ChatBackup.MergePrefs(content, Prefs, settings, pinned);
            if (settings) Thinking = Prefs.Thinking;
            await SavePrefs();
            StoredHere();
            Raise(false);
            return new ChatBackupResult(added, same, copied, failed, presets, templates, skills, settings);
        }
        finally { Importing = false; }
    }

}
