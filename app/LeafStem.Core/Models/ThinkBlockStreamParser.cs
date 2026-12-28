// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text;

namespace LeafStem.Core.Models;

/// <summary>
/// Streaming and batch parser that cleanly separates model &lt;think&gt;...&lt;/think&gt;
/// reasoning blocks from visible answer text, preventing raw tags from leaking into replies.
/// </summary>
public sealed class ThinkBlockStreamParser
{
    private const string OpenTag = "<think>";
    private const string CloseTag = "</think>";

    private readonly StringBuilder _buffer = new();
    private readonly StringBuilder _visibleTotal = new();
    private readonly StringBuilder _thinkingTotal = new();
    private bool _insideThink;

    public string VisibleText => _visibleTotal.ToString().Trim();
    public string ThinkingText => _thinkingTotal.ToString().Trim();
    public bool IsInsideThink => _insideThink;

    /// <summary>
    /// Feeds a streaming chunk and returns incremental (VisibleDelta, ThinkingDelta).
    /// Holds back potential partial tag prefixes at chunk boundaries until disambiguated.
    /// </summary>
    public (string VisibleDelta, string ThinkingDelta) AppendChunk(string? chunk)
    {
        if (string.IsNullOrEmpty(chunk)) return (string.Empty, string.Empty);

        _buffer.Append(chunk);
        var visibleOut = new StringBuilder();
        var thinkingOut = new StringBuilder();

        while (_buffer.Length > 0)
        {
            string current = _buffer.ToString();
            string targetTag = _insideThink ? CloseTag : OpenTag;
            int idx = current.IndexOf(targetTag, StringComparison.OrdinalIgnoreCase);

            if (idx >= 0)
            {
                string before = current[..idx];
                EmitSegment(before, _insideThink, visibleOut, thinkingOut);
                _buffer.Remove(0, idx + targetTag.Length);
                _insideThink = !_insideThink;
                continue;
            }

            // Check if the tail of _buffer could be the start of targetTag (e.g. "<thi" or "</th")
            int holdBack = ComputePartialTagHoldback(current, targetTag);
            int safeLen = current.Length - holdBack;
            if (safeLen > 0)
            {
                string safe = current[..safeLen];
                EmitSegment(safe, _insideThink, visibleOut, thinkingOut);
                _buffer.Remove(0, safeLen);
            }

            break;
        }

        return (visibleOut.ToString(), thinkingOut.ToString());
    }

    /// <summary>
    /// Flushes any remaining buffered characters at end-of-stream.
    /// </summary>
    public (string VisibleDelta, string ThinkingDelta) Flush()
    {
        if (_buffer.Length == 0) return (string.Empty, string.Empty);

        string rem = _buffer.ToString();
        _buffer.Clear();

        var visibleOut = new StringBuilder();
        var thinkingOut = new StringBuilder();
        EmitSegment(rem, _insideThink, visibleOut, thinkingOut);
        return (visibleOut.ToString(), thinkingOut.ToString());
    }

    private void EmitSegment(string text, bool isThinking, StringBuilder visibleOut, StringBuilder thinkingOut)
    {
        if (string.IsNullOrEmpty(text)) return;
        if (isThinking)
        {
            thinkingOut.Append(text);
            _thinkingTotal.Append(text);
        }
        else
        {
            visibleOut.Append(text);
            _visibleTotal.Append(text);
        }
    }

    private static int ComputePartialTagHoldback(string text, string tag)
    {
        int maxCheck = Math.Min(text.Length, tag.Length - 1);
        for (int len = maxCheck; len >= 1; len--)
        {
            if (text.EndsWith(tag[..len], StringComparison.OrdinalIgnoreCase))
            {
                return len;
            }
        }

        return 0;
    }

    /// <summary>
    /// Convenience batch extractor for a complete model output string.
    /// </summary>
    public static (string VisibleAnswer, string ThinkingContent) Extract(string? rawResponse)
    {
        if (string.IsNullOrEmpty(rawResponse)) return (string.Empty, string.Empty);
        var parser = new ThinkBlockStreamParser();
        parser.AppendChunk(rawResponse);
        parser.Flush();
        return (parser.VisibleText, parser.ThinkingText);
    }
}

/// <summary>
/// Pure-logic state machine backing <c>AgentLiveThinkingCard</c> for step transitions,
/// elapsed time formatting, and snapshot persistence into <see cref="AgentThinkingState"/>.
/// </summary>
public sealed class AgentPlanStateMachine
{
    private readonly List<AgentPlanStep> _steps = new();
    private readonly List<string> _thinkingChunks = new();

    public AgentPlanStateMachine(IEnumerable<(string Id, string Title)> initialSteps, DateTimeOffset? startedAtUtc = null)
    {
        StartedAtUtc = startedAtUtc ?? DateTimeOffset.UtcNow;
        foreach (var (id, title) in initialSteps)
        {
            _steps.Add(new AgentPlanStep(id, title, AgentPlanStepStatus.Pending));
        }

        CurrentActivityText = _steps.Count > 0 ? _steps[0].Title : "準備執行…";
    }

    public DateTimeOffset StartedAtUtc { get; }
    public string CurrentActivityText { get; private set; }
    public bool IsCompleted { get; private set; }
    public double FrozenElapsedSeconds { get; private set; }
    public IReadOnlyList<AgentPlanStep> Steps => _steps.AsReadOnly();
    public IReadOnlyList<string> ThinkingChunks => _thinkingChunks.AsReadOnly();

    public void StartStep(string stepId, string? activityText = null)
    {
        for (int i = 0; i < _steps.Count; i++)
        {
            if (string.Equals(_steps[i].Id, stepId, StringComparison.OrdinalIgnoreCase))
            {
                _steps[i] = _steps[i] with { Status = AgentPlanStepStatus.Running };
                CurrentActivityText = string.IsNullOrWhiteSpace(activityText) ? _steps[i].Title : activityText;
            }
            else if (_steps[i].Status == AgentPlanStepStatus.Running)
            {
                _steps[i] = _steps[i] with { Status = AgentPlanStepStatus.Completed };
            }
        }
    }

    public void CompleteStep(string stepId, string detail = "")
    {
        for (int i = 0; i < _steps.Count; i++)
        {
            if (string.Equals(_steps[i].Id, stepId, StringComparison.OrdinalIgnoreCase))
            {
                _steps[i] = _steps[i] with { Status = AgentPlanStepStatus.Completed, Detail = detail };
                break;
            }
        }
    }

    public void FailStep(string stepId, string detail = "")
    {
        for (int i = 0; i < _steps.Count; i++)
        {
            if (string.Equals(_steps[i].Id, stepId, StringComparison.OrdinalIgnoreCase))
            {
                _steps[i] = _steps[i] with { Status = AgentPlanStepStatus.Failed, Detail = detail };
                CurrentActivityText = string.IsNullOrWhiteSpace(detail) ? $"{_steps[i].Title}（失敗）" : detail;
                break;
            }
        }
    }

    public void AppendThinkingChunk(string? chunk)
    {
        if (string.IsNullOrWhiteSpace(chunk)) return;
        _thinkingChunks.Add(chunk.Trim());
    }

    public void FinishAll(bool succeeded, string? finalActivityText = null, DateTimeOffset? completedAtUtc = null)
    {
        for (int i = 0; i < _steps.Count; i++)
        {
            if (_steps[i].Status == AgentPlanStepStatus.Running ||
                (succeeded && _steps[i].Status == AgentPlanStepStatus.Pending))
            {
                _steps[i] = _steps[i] with
                {
                    Status = succeeded ? AgentPlanStepStatus.Completed : AgentPlanStepStatus.Failed
                };
            }
        }

        IsCompleted = true;
        DateTimeOffset end = completedAtUtc ?? DateTimeOffset.UtcNow;
        FrozenElapsedSeconds = Math.Max(0, (end - StartedAtUtc).TotalSeconds);
        CurrentActivityText = !string.IsNullOrWhiteSpace(finalActivityText)
            ? finalActivityText
            : (succeeded ? "已完成所有執行步驟" : "執行中斷或發生錯誤");
    }

    public double GetElapsedSeconds(DateTimeOffset? nowUtc = null)
    {
        if (IsCompleted) return FrozenElapsedSeconds;
        return Math.Max(0, ((nowUtc ?? DateTimeOffset.UtcNow) - StartedAtUtc).TotalSeconds);
    }

    public AgentThinkingState BuildSnapshot(bool isExpanded = false, DateTimeOffset? nowUtc = null) =>
        new(
            PlanSteps: _steps.ToList(),
            CurrentActivityText: CurrentActivityText,
            StartedAtUtc: StartedAtUtc,
            ElapsedSeconds: GetElapsedSeconds(nowUtc),
            ThinkingChunks: _thinkingChunks.ToList(),
            IsCompleted: IsCompleted,
            IsExpanded: isExpanded);

    public static string FormatElapsed(double totalSeconds)
    {
        int sec = Math.Max(0, (int)Math.Floor(totalSeconds));
        int mins = sec / 60;
        int rem = sec % 60;
        return $"{mins}m {rem:D2}s";
    }
}
