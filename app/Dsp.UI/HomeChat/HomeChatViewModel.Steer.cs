using System.Text;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using DuplexScanPDF.Translate;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.LH3 (spec _handoff/S6_LH3_CHAT_TODO_STEER_SPEC_zh_TW.md, D1-D14 A; from LeafHarness v3): the model's to-do list, questions typed
/// while an answer comes (interjections and the queue) and the grey suggestion of the next question (local models only).</summary>
public sealed partial class HomeChatViewModel
{
    // ------------------------------------------------------------------ D1-D6: the to-do list

    /// <summary>The to-do list of one answer as it is written (read and written off the window's thread by that answer only).</summary>
    private sealed class TodoState
    {
        public IReadOnlyList<ChatTodo>? Items;
        public bool Written;
        public ChatLine? Line;
    }

    /// <summary>D2 A: the conversation's latest list (an empty one: it was cleared).</summary>
    private IReadOnlyList<ChatTodo>? LastTodos() => Lines.LastOrDefault(l => l.Role == "assistant" && l.Todos is not null)?.Todos;

    /// <summary>todo_write: the list is checked, shown (one card for the answer, D4 A) and kept on the answer (D3 A).</summary>
    private async Task<(string Result, bool Wrong)> WriteTodos(ChatCall call, ChatLine answer, TodoState todo)
    {
        var (items, error) = ChatTodos.Read(call.Arguments);
        if (items is null)
            return (ChatToolCatalog.Result(new JsonObject { ["status"] = "failed", ["error"] = new JsonObject { ["code"] = "BRIDGE_SCHEMA", ["detail"] = error } }), true);
        (todo.Items, todo.Written) = (items, true);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            int at = Lines.IndexOf(answer);
            if (_disposed || at < 0) return;
            answer.Todos = items;
            if (todo.Line is { } shown && Lines.Contains(shown)) shown.Todos = items;
            else Lines.Insert(at, todo.Line = new ChatLine(ChatTodos.Role, "") { Todos = items });
            Raise(false);
        });
        return (ChatTodos.Result(items), false);
    }

    // ------------------------------------------------------------------ D7-D12: interjections and the queue

    private readonly List<ChatQueued> _queue = [];

    /// <summary>What waits (in the order it goes); shown above the input.</summary>
    public IReadOnlyList<ChatQueued> Queued
    {
        get { lock (_queue) return [.. _queue]; }
    }

    /// <summary>D11 A: an answer failed: what waits is not asked until 繼續.</summary>
    public bool QueuePaused { get; private set; }

    /// <summary>D12 A: 停止 (or 新對話): what waited goes back to the input, one a line.</summary>
    public event Action<string>? PutBack;

    /// <summary>D7 A: something can be typed for later now (an answer comes; not side by side, not a voice conversation).</summary>
    public bool CanQueue => Answering && !Comparing && !Talking && !_disposed;

    /// <summary>Enter while an answer comes: given to the model at the next tool's end (D8 A), else asked right after this answer.</summary>
    public bool Interject(string text) => Queue(text, true);

    /// <summary>Alt+Enter while an answer comes: asked after this answer (D11 A).</summary>
    public bool Later(string text) => Queue(text, false);

    /// <summary>The queue is full (<see cref="ChatSteer.Max"/>).</summary>
    public bool QueueFull
    {
        get { lock (_queue) return _queue.Count >= ChatSteer.Max; }
    }

    private bool Queue(string text, bool steer)
    {
        text = text.Trim();
        if (text.Length == 0 || !CanQueue) return false;
        if (text.Length > MaxInput) text = text[..MaxInput];
        lock (_queue)
        {
            if (_queue.Count >= ChatSteer.Max) return false;
            _queue.Add(new ChatQueued(text, steer));
        }
        ClearGhost();
        Raise(false);
        return true;
    }

    /// <summary>✕, or taken back to the input to be changed: what it was; null when there is none.</summary>
    public string? Unqueue(int i)
    {
        ChatQueued taken;
        lock (_queue)
        {
            if (i < 0 || i >= _queue.Count) return null;
            taken = _queue[i];
            _queue.RemoveAt(i);
        }
        if (Queued.Count == 0) QueuePaused = false;
        Raise(false);
        return taken.Text;
    }

    /// <summary>The interjections (taken out of the queue); null when there are none. Any thread.</summary>
    private List<string>? TakeSteer()
    {
        lock (_queue)
        {
            var steer = _queue.Where(q => q.Steer).ToList();
            if (steer.Count == 0) return null;
            _queue.RemoveAll(q => q.Steer);
            return [.. steer.Select(q => q.Text)];
        }
    }

    /// <summary>Interjections taken and not given to the model (the answer ended first): first again.</summary>
    private void Requeue(List<string> texts)
    {
        lock (_queue) _queue.InsertRange(0, texts.Select(t => new ChatQueued(t, true)));
    }

    private List<ChatQueued> TakeAll()
    {
        lock (_queue)
        {
            var all = _queue.ToList();
            _queue.Clear();
            return all;
        }
    }

    /// <summary>D12 A: back to the input.</summary>
    private void GiveBack()
    {
        var all = TakeAll();
        QueuePaused = false;
        if (all.Count > 0) PutBack?.Invoke(string.Join("\n", all.Select(q => q.Text)));
    }

    /// <summary>After an answer (the window's thread): 停止 gives back what waited; a failed one pauses it; else the next is asked, or the grey
    /// suggestion is made.</summary>
    private void AfterAnswer(ChatLine answer, bool stopped)
    {
        if (stopped) { GiveBack(); return; }
        if (Queued.Count > 0)
        {
            if (answer.Problem is not null || answer.Broke) QueuePaused = true;
            else Dispatcher.UIThread.Post(() => Next());
            return;
        }
        StartGhost(answer);
    }

    /// <summary>繼續 (D11 A): what waits is asked again.</summary>
    public bool Resume()
    {
        QueuePaused = false;
        return Next();
    }

    /// <summary>The next of the queue: the interjections together first, then one asked for later. A question that cannot be asked now (a cloud
    /// model not agreed to, S6.48) stays first and the queue pauses.</summary>
    private bool Next()
    {
        if (_disposed || Answering || QueuePaused) return false;
        ChatQueued next;
        lock (_queue)
        {
            if (_queue.Count == 0) return false;
            var steer = _queue.Where(q => q.Steer).ToList();
            if (steer.Count > 0)
            {
                _queue.RemoveAll(q => q.Steer);
                next = new ChatQueued(ChatSteer.Joined(steer.Select(q => q.Text)), true);
            }
            else
            {
                next = _queue[0];
                _queue.RemoveAt(0);
            }
        }
        if (Send(next.Text)) return true;
        lock (_queue) _queue.Insert(0, next);
        QueuePaused = true;
        Raise(false);
        return false;
    }

    // ------------------------------------------------------------------ D13, D14: the grey suggestion (local models only)

    /// <summary>The suggestion is made only where it is wanted: the tests of the other segments count the model's questions (they turn it off).</summary>
    internal static bool GhostAllowed { get; set; } = true;

    private string _ghost = "", _ghostModel = "";
    private CancellationTokenSource? _ghosting;
    private bool _inputHasText;

    /// <summary>The suggested next question, shown grey in the empty input; "" when none (or the model was changed since).</summary>
    public string Ghost => _ghostModel == Prefs.Model ? _ghost : "";

    /// <summary>The input has words (the view says so): no suggestion is made, and one being made stops.</summary>
    public bool InputHasText
    {
        get => _inputHasText;
        set
        {
            _inputHasText = value;
            if (value) ClearGhost();
        }
    }

    /// <summary>True while the suggestion is being made (for the tests).</summary>
    internal bool GhostComing => _ghosting is not null;

    /// <summary>Esc, typing, 送出: the suggestion goes (one being made stops).</summary>
    public void ClearGhost()
    {
        _ghosting?.Cancel();
        _ghosting = null;
        if (_ghost.Length == 0) return;
        _ghost = "";
        Raise(false);
    }

    /// <summary>Tab: the suggestion, taken into the input.</summary>
    public string TakeGhost()
    {
        string ghost = Ghost;
        ClearGhost();
        return ghost;
    }

    private const int GhostMax = 220;

    private void StartGhost(ChatLine answer)
    {
        ClearGhost();
        if (!GhostAllowed || !Prefs.Ghost || _disposed || Answering || InputHasText || Comparing || Talking || answer.Side.Length > 0 || answer.Direct) return;
        if (Prefs.Model.StartsWith(ChatNetwork.CloudPrefix, StringComparison.Ordinal) || CloudNow is not null) return;
        if (answer.Stopped || answer.Problem is not null || answer.Broke || string.IsNullOrWhiteSpace(answer.Text) || !ReferenceEquals(Lines.LastOrDefault(), answer)) return;
        string question = Lines.LastOrDefault(l => l.Asked)?.Text ?? "";
        var open = LastTodos()?.Where(t => t.Open).Take(4).ToList() ?? [];
        var prompt = new StringBuilder("根據下面的對話，猜使用者接下來最可能傳給 Leaf Chat 的一句話。用使用者的語言寫。只輸出那一句（最多 220 字），不要引號、不要條列、不要解釋。\n\n")
            .Append("使用者最後問：\n").Append(Cut(question, 600)).Append("\n\nLeaf Chat 最後回答：\n").Append(Cut(answer.Text, 800));
        if (open.Count > 0) prompt.Append("\n\n還沒做完的待辦：").Append(string.Join("；", open.Select(t => t.Content)));
        var ask = new ChatAsk([new ChatTurn("user", prompt.ToString())], "", 0.3, ChatThinking.Off, 96);
        var making = _ghosting = new CancellationTokenSource();
        string model = Prefs.Model;
        Guid id = Id;
        _ = Task.Run(async () =>
        {
            var (text, _) = await Summarize(ask, making.Token, null).ConfigureAwait(false);
            Dispatcher.UIThread.Post(() =>
            {
                if (!ReferenceEquals(_ghosting, making)) return;
                _ghosting = null;
                making.Dispose();
                if (_disposed || Id != id || Answering || InputHasText || Prefs.Model != model) return;
                (_ghost, _ghostModel) = (GhostLine(text), model);
                if (_ghost.Length > 0) Raise(false);
            });
        });
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max];

    /// <summary>The suggestion as one line: its first line, without quotes, at most 220 characters.</summary>
    internal static string GhostLine(string text)
    {
        string line = text.ReplaceLineEndings("\n").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        line = line.Trim('"', '\'', '“', '”', '「', '」', '『', '』', '`', ' ');
        if (line.Length > GhostMax) line = line[..GhostMax];
        if (line.Length > 0 && char.IsHighSurrogate(line[^1])) line = line[..^1];
        return line;
    }
}
