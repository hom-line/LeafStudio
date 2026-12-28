using System.Runtime.CompilerServices;
using DuplexScanPDF.Translate;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.LH1 (H4 A): the model's service is busy: which try this is (1-based), of how many, and how long it waits first.</summary>
public sealed record ChatRetryWait(int Attempt, int Of, TimeSpan Delay);

/// <summary>S6.LH1 (H1-H3, H8 A; from LeafHarness v3.0.0's loop.py, written again): a question the person sent is asked again when
/// the service was busy, but only before any of its answer came (nothing on the screen is said twice). A cloud model: HTTP 429,
/// 500, 502, 503, 504, not reachable, no answer in time. The model on this computer: only 503 (still loading). Never 400, 401, 403,
/// 404, an address that is not allowed, or an answer that broke off after it began. It is the same question, not another connection
/// the person did not ask for (H8 A).</summary>
public static class ChatRetry
{
    /// <summary>H2 A: at most this many more tries; the first wait, the longest, and the most a service may ask (Retry-After).</summary>
    public const int MaxRetries = 3;
    public static readonly TimeSpan First = TimeSpan.FromSeconds(0.8), Longest = TimeSpan.FromSeconds(12), MostAsked = TimeSpan.FromSeconds(30);

    /// <summary>Waits (tests: their own clock, so nothing really waits).</summary>
    internal static Func<TimeSpan, CancellationToken, Task> Wait { get; set; } = Task.Delay;

    /// <summary>0..1 for the up to 25% added to a wait (tests: fixed).</summary>
    internal static Func<double> Jitter { get; set; } = Random.Shared.NextDouble;

    /// <summary>The events of <paramref name="start"/>, started again while it fails before its first event and may be tried again.</summary>
    public static async IAsyncEnumerable<string> Events(Func<CancellationToken, IAsyncEnumerable<string>> start, bool cloud,
        Action<ChatRetryWait>? waiting, [EnumeratorCancellation] CancellationToken cancel)
    {
        for (int attempt = 0; ; attempt++)
        {
            var events = start(cancel).GetAsyncEnumerator(cancel);
            bool any;
            Exception? failed = null;
            try { any = await events.MoveNextAsync().ConfigureAwait(false); }
            catch (Exception e) when (!cancel.IsCancellationRequested && Again(e, cloud))
            {
                (failed, any) = (e, false);
            }
            if (failed is not null)
            {
                await events.DisposeAsync().ConfigureAwait(false);
                if (attempt >= MaxRetries) throw Retried(failed, attempt);
                var asked = (failed as WebProblem)?.RetryAfter;
                // H2 A: a service that asks for more than MostAsked is not waited for; the person is told how long
                if (asked is { } a && a > MostAsked)
                    throw new WebProblem("chat.retry.later", Math.Ceiling(a.TotalSeconds).ToString(System.Globalization.CultureInfo.InvariantCulture));
                var delay = asked is { } given && given > TimeSpan.Zero ? given : Delay(attempt);
                waiting?.Invoke(new ChatRetryWait(attempt + 1, MaxRetries, delay));
                await Wait(delay, cancel).ConfigureAwait(false);
                continue;
            }
            try
            {
                if (!any) yield break;
                yield return events.Current;
                while (await events.MoveNextAsync().ConfigureAwait(false)) yield return events.Current;
            }
            finally { await events.DisposeAsync().ConfigureAwait(false); }
            yield break;
        }
    }

    /// <summary>The wait before try <paramref name="attempt"/> + 2: First doubled each time, at most Longest, plus up to 25%.</summary>
    public static TimeSpan Delay(int attempt)
    {
        double seconds = Math.Min(Longest.TotalSeconds, First.TotalSeconds * Math.Pow(2, attempt));
        return TimeSpan.FromSeconds(seconds * (1 + 0.25 * Math.Clamp(Jitter(), 0, 1)));
    }

    /// <summary>Whether a failure before the first event may be tried again (H1, H3 A).</summary>
    public static bool Again(Exception e, bool cloud) => e switch
    {
        WebProblem p when cloud => p.Key switch
        {
            "chat.cloud.rate" or "chat.web.unreachable" or "chat.web.timeout" => true,
            "chat.web.http" => p.Detail is "500" or "502" or "503" or "504",
            _ => false,
        },
        ModelEngineException m when !cloud => m.Code == "ENGINE_HTTP" && m.Detail == "503",
        _ => false,
    };

    /// <summary>The same failure, saying it was tried <paramref name="times"/> more times.</summary>
    private static Exception Retried(Exception e, int times) => e switch
    {
        WebProblem p => new WebProblem(p.Key, p.Detail) { Retried = times, RetryAfter = p.RetryAfter },
        ModelEngineException m => new ModelEngineException(m.Code, m.Detail) { Retried = times },
        _ => e,
    };
}
