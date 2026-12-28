extern alias leafcore;

using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using DuplexScanPDF.Shell.UI.HomeChat;
using DuplexScanPDF.Translate;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.LH1 (spec _handoff/S6_LH1_CHAT_STABILITY_SPEC_zh_TW.md, H1-H9 A, the loop guard graded by the user 2026-12-26): Leaf Chat
/// asks a busy service again, sees the model going round in circles and masks what goes to a cloud model. Never the internet: fake
/// handlers; the waits on a fake clock.</summary>
internal static partial class Program
{
    private const string SLH1Done = "data: {\"choices\":[{\"delta\":{\"content\":\"好\"}}]}\n\ndata: [DONE]\n\n";

    /// <summary>A fake clock for ChatRetry: the waits it was asked for, none really waited.</summary>
    private static List<TimeSpan> SLH1Clock()
    {
        var waits = new List<TimeSpan>();
        ChatRetry.Wait = (d, cancel) => { lock (waits) waits.Add(d); cancel.ThrowIfCancellationRequested(); return Task.CompletedTask; };
        ChatRetry.Jitter = () => 0;
        return waits;
    }

    private static void SLH1RealClock()
    {
        ChatRetry.Wait = Task.Delay;
        ChatRetry.Jitter = Random.Shared.NextDouble;
    }

    private static HttpResponseMessage SLH1Status(int code, TimeSpan? retryAfter = null, DateTimeOffset? retryAt = null)
    {
        var r = code == 200 ? S648Answer(200, SLH1Done, "text/event-stream") : S648Answer(code, "{}", "application/json");
        if (retryAfter is { } d) r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(d);
        if (retryAt is { } at) r.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(at);
        return r;
    }

    /// <summary>The whole answer of one cloud question with these answers of the service in turn; the waits told, the failure.</summary>
    private static (string Text, int Asked, List<ChatRetryWait> Told, Exception? Failed) SLH1Cloud(params Func<HttpResponseMessage>[] answers)
    {
        int n = 0;
        var handler = new S648Handler((_, _) => answers[Math.Min(n++, answers.Length - 1)]());
        using var web = new WebAccess(handler);
        var model = new ChatModelClient(web, new Uri("https://api.example.com/v1/chat/completions"), "gpt-test", "sk-test-FAKE-KEY-0001");
        var told = new List<ChatRetryWait>();
        var ask = new ChatAsk([new ChatTurn("user", "你好")]) { Waiting = w => { lock (told) told.Add(w); } };
        var text = new StringBuilder();
        Exception? failed = null;
        try
        {
            Task.Run(async () => { await foreach (var p in model.Stream(ask, CancellationToken.None)) text.Append(p.Text); }).GetAwaiter().GetResult();
        }
        catch (Exception e) { failed = e; }
        return (text.ToString(), handler.Seen.Count, told, failed);
    }

    /// <summary>T901 (H1, H2, H4 A): a cloud model that is busy (429, 500, 502, 503, 504) is asked again, at most 3 more times, the wait
    /// doubling from 0.8 s; the person is told of each wait; given up, it says how often it asked again.</summary>
    private static void T901RetryCloud()
    {
        var waits = SLH1Clock();
        try
        {
            var once = SLH1Cloud(() => SLH1Status(429), () => SLH1Status(200));
            True(once.Failed is null && once.Text == "好" && once.Asked == 2, "429 then the answer: asked twice: " + once.Asked + " " + once.Failed);
            True(once.Told is [{ Attempt: 1, Of: ChatRetry.MaxRetries }], "told of the wait once");
            foreach (int code in new[] { 500, 502, 503, 504 })
            {
                var r = SLH1Cloud(() => SLH1Status(code), () => SLH1Status(code), () => SLH1Status(200));
                True(r.Failed is null && r.Asked == 3, code + " twice, then the answer: asked three times: " + r.Asked);
            }
            waits.Clear();
            var busy = SLH1Cloud(() => SLH1Status(503));
            True(busy.Failed is WebProblem { Key: "chat.web.http", Detail: "503", Retried: ChatRetry.MaxRetries } && busy.Asked == 1 + ChatRetry.MaxRetries,
                "always busy: asked 4 times, then the problem says 3: " + busy.Asked + " " + busy.Failed);
            True(waits.Select(w => Math.Round(w.TotalSeconds, 2)).SequenceEqual([0.8, 1.6, 3.2]), "waits doubling: " + string.Join(",", waits));
            True(Math.Abs(ChatRetry.Delay(10).TotalSeconds - ChatRetry.Longest.TotalSeconds) < 0.001, "at most 12 s");
            ChatRetry.Jitter = () => 1;
            True(Math.Abs(ChatRetry.Delay(0).TotalSeconds - 1.0) < 0.001, "plus at most 25%");
            ChatRetry.Jitter = () => 0;
        }
        finally { SLH1RealClock(); }
    }

    /// <summary>T902 (H1, H2 A): never asked again for 400, 401, 403, 404 or an address that is not allowed, nor once the answer began
    /// (it broke off: S6.77); Retry-After is waited for (seconds or a date), but one over 30 s is not: the person is told how long.</summary>
    private static void T902RetryNotAgain()
    {
        var waits = SLH1Clock();
        try
        {
            foreach (int code in new[] { 400, 401, 403, 404 })
            {
                var r = SLH1Cloud(() => SLH1Status(code), () => SLH1Status(200));
                True(r.Failed is WebProblem { Retried: 0 } && r.Asked == 1 && r.Told.Count == 0, code + ": asked once: " + r.Asked);
            }
            var broke = SLH1Cloud(() => S648Answer(200, "data: {\"choices\":[{\"delta\":{\"content\":\"一半\"}}]}\n\n", "text/event-stream"), () => SLH1Status(200));
            True(broke.Failed is WebProblem { Key: "chat.web.broke" } && broke.Asked == 1 && broke.Text == "一半", "broke off after it began: not asked again: " + broke.Failed);
            waits.Clear();
            var asked = SLH1Cloud(() => SLH1Status(429, TimeSpan.FromSeconds(2)), () => SLH1Status(200));
            True(asked.Failed is null && asked.Asked == 2 && waits is [{ TotalSeconds: 2 }], "Retry-After: 2 waited for: " + string.Join(",", waits));
            True(asked.Told is [{ Delay.TotalSeconds: 2 }], "and the person told 2 s");
            waits.Clear();
            var dated = SLH1Cloud(() => SLH1Status(503, retryAt: DateTimeOffset.UtcNow.AddSeconds(20)), () => SLH1Status(200));
            True(dated.Failed is null && waits is [{ TotalSeconds: > 15 and <= 21 }], "Retry-After as a date: " + string.Join(",", waits));
            waits.Clear();
            var late = SLH1Cloud(() => SLH1Status(429, TimeSpan.FromSeconds(120)), () => SLH1Status(200));
            True(late.Failed is WebProblem { Key: "chat.retry.later", Detail: "120" } && late.Asked == 1 && waits.Count == 0, "120 s: not waited for, said: " + late.Failed);
            // an address that is not allowed (a cloud model on the local network)
            using var web = new WebAccess(new S648Handler((_, _) => SLH1Status(200)));
            var lan = new ChatModelClient(web, new Uri("https://192.168.1.5/v1/chat/completions"), "m", null);
            Exception? refused = null;
            try { Task.Run(async () => { await foreach (var _ in lan.Stream(new ChatAsk([new ChatTurn("user", "x")]), CancellationToken.None)) { } }).GetAwaiter().GetResult(); }
            catch (Exception e) { refused = e; }
            True(refused is WebProblem { Key: "chat.web.private", Retried: 0 } && waits.Count == 0, "a local address: refused, not asked again: " + refused);
        }
        finally { SLH1RealClock(); }
    }

    /// <summary>T903 (H3, H4 A): the model on this computer is asked again only while it answers 503 (still loading); 停止 during a wait
    /// ends it at once and nothing more is asked; Leaf Chat shows the wait on the answer and takes it away when the answer begins.</summary>
    private static void T903RetryLocalStopShown()
    {
        var waits = SLH1Clock();
        try
        {
            int n = 0;
            var loading = new S648Handler((_, _) => ++n < 3 ? SLH1Status(503) : SLH1Status(200));
            var local = new ChatModelClient("http://127.0.0.1:8080/v1", loading);
            var text = new StringBuilder();
            Task.Run(async () => { await foreach (var p in local.Stream(new ChatAsk([new ChatTurn("user", "x")]), CancellationToken.None)) text.Append(p.Text); }).GetAwaiter().GetResult();
            True(text.ToString() == "好" && loading.Seen.Count == 3, "503 while loading: asked again: " + loading.Seen.Count);
            var broken = new S648Handler((_, _) => SLH1Status(500));
            var local2 = new ChatModelClient("http://127.0.0.1:8080/v1", broken);
            Exception? failed = null;
            try { Task.Run(async () => { await foreach (var _ in local2.Stream(new ChatAsk([new ChatTurn("user", "x")]), CancellationToken.None)) { } }).GetAwaiter().GetResult(); }
            catch (Exception e) { failed = e; }
            True(failed is ModelEngineException { Code: "ENGINE_HTTP", Detail: "500", Retried: 0 } && broken.Seen.Count == 1, "500 on this computer: not asked again: " + failed);

            // 停止 while it waits: at once, nothing more
            ChatRetry.Wait = Task.Delay;
            var busy = new S648Handler((_, _) => SLH1Status(503, TimeSpan.FromSeconds(25)));
            using var web = new WebAccess(busy);
            var cloud = new ChatModelClient(web, new Uri("https://api.example.com/v1/chat/completions"), "gpt-test", null);
            using var stop = new CancellationTokenSource();
            var waiting = new TaskCompletionSource();
            var run = Task.Run(async () =>
            {
                await foreach (var _ in cloud.Stream(new ChatAsk([new ChatTurn("user", "x")]) { Waiting = _ => waiting.TrySetResult() }, stop.Token)) { }
            });
            True(waiting.Task.Wait(TimeSpan.FromSeconds(10)), "it waits");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            stop.Cancel();
            bool cancelled = false;
            try { run.GetAwaiter().GetResult(); } catch (OperationCanceledException) { cancelled = true; }
            True(cancelled && clock.Elapsed < TimeSpan.FromSeconds(2) && busy.Seen.Count == 1, "停止: at once, asked once: " + clock.Elapsed + " " + busy.Seen.Count);

            // on the screen: the wait, then the answer
            SLH1Clock();
            string chat = NewDir("slh1-wait");
            var held = new TaskCompletionSource();
            var model = new SLH1Waiting(held.Task);
            var vm = new HomeChatViewModel(() => new S642Runtime(() => new ChatStart(model, null)), new ChatHistory(chat), chat);
            try
            {
                True(vm.Send("你好"), "asked");
                Pump(() => vm.Lines[^1].Waiting.Length > 0);
                True(vm.Lines[^1].Waiting.Contains("chat.retry.wait", StringComparison.Ordinal) && vm.Lines[^1].Streaming, "the wait on the answer: " + vm.Lines[^1].Waiting);
                held.SetResult();
                Pump(() => !vm.Answering);
                True(vm.Lines[^1].Waiting.Length == 0 && vm.Lines[^1].Text == "好。", "gone when it answered: " + vm.Lines[^1].Text);
            }
            finally { vm.Dispose(); }
        }
        finally { SLH1RealClock(); }
    }

    /// <summary>A model that says it waits, waits for <paramref name="gate"/>, then answers.</summary>
    private sealed class SLH1Waiting(Task gate) : IChatModel
    {
        public async IAsyncEnumerable<string> Answer(IReadOnlyList<ChatTurn> turns, [EnumeratorCancellation] CancellationToken cancel)
        {
            await foreach (var p in Stream(new ChatAsk(turns), cancel)) yield return p.Text;
        }

        public async IAsyncEnumerable<ChatPart> Stream(ChatAsk ask, [EnumeratorCancellation] CancellationToken cancel)
        {
            ask.Waiting?.Invoke(new ChatRetryWait(1, ChatRetry.MaxRetries, TimeSpan.FromSeconds(5)));
            await gate.WaitAsync(cancel);
            yield return new ChatPart("好。", false);
        }
    }

    /// <summary>T904 (H5, H6 A, graded): what counts as going round. A change: the same tool and arguments whatever it answered (3: told,
    /// 5: stop). A read: only when it answered the same again. A state still going: asked until it changes, at most 12 times the same.
    /// Two calls taking turns. The nudge never stays in an answer.</summary>
    private static void T904LoopGuard()
    {
        var g = new ChatLoopGuard();
        var changes = Enumerable.Range(1, 5).Select(i => g.Before("artifact_save", i % 2 == 0 ? "{\"b\":1,\"a\":2}" : "{ \"a\": 2, \"b\": 1 }")).ToList();
        True(changes.SequenceEqual([ChatLoopGuard.Verdict.Go, ChatLoopGuard.Verdict.Go, ChatLoopGuard.Verdict.Nudge, ChatLoopGuard.Verdict.Nudge, ChatLoopGuard.Verdict.Stop]),
            "a change, the same arguments written otherwise: " + string.Join(",", changes));
        g = new ChatLoopGuard();
        var progress = Enumerable.Range(1, 8).Select(i => g.After("project_list", "{}", "{\"n\":" + i + "}")).ToList();
        True(progress.All(v => v == ChatLoopGuard.Verdict.Go), "a read with a new answer each time: going on (S6.55, T573's eight rounds)");
        g = new ChatLoopGuard();
        var same = Enumerable.Range(1, 5).Select(_ => g.After("note_read", "{\"noteId\":\"x\"}", "{\"status\":\"succeeded\",\"output\":{\"title\":\"a\"}}")).ToList();
        True(same is [_, _, ChatLoopGuard.Verdict.Nudge, ChatLoopGuard.Verdict.Nudge, ChatLoopGuard.Verdict.Stop], "a read with no progress: " + string.Join(",", same));
        g = new ChatLoopGuard();
        var noted = Enumerable.Range(1, 3).Select(i => g.After("note_read", "{}", "{\"a\":1}" + (i > 1 ? "\n（" + ChatToolResults.RepeatSame + "）" : ""))).ToList();
        Eq(ChatLoopGuard.Verdict.Nudge, noted[^1], "S6.55's note that it was the same does not make it another answer");
        g = new ChatLoopGuard();
        string running = ChatToolCatalog.Result(new JsonObject { ["status"] = "succeeded", ["output"] = new JsonObject { ["state"] = "running" } });
        True(ChatLoopGuard.Polling(running) && !ChatLoopGuard.Polling(ChatToolCatalog.Result(new JsonObject { ["status"] = "succeeded", ["output"] = new JsonObject { ["state"] = "done" } })), "a state still going");
        var polls = Enumerable.Range(1, 13).Select(_ => g.After("studio_context_get", "{}", running)).ToList();
        True(polls.Take(ChatLoopGuard.PollStop).All(v => v == ChatLoopGuard.Verdict.Go) && polls[^1] == ChatLoopGuard.Verdict.Stop, "still running: 12 times, the 13th stops: " + string.Join(",", polls));
        g = new ChatLoopGuard();
        var different = Enumerable.Range(0, 10).Select(i => g.Before("file_organize", "{\"i\":" + i + "}")).ToList();
        True(different.All(v => v == ChatLoopGuard.Verdict.Go), "ten different changes: going on");
        g = new ChatLoopGuard();
        var ab = Enumerable.Range(0, 10).Select(i => g.After(i % 2 == 0 ? "a" : "b", "{}", "{\"same\":" + (i % 2) + "}")).ToList();
        True(ab[5] == ChatLoopGuard.Verdict.Nudge && ab.Contains(ChatLoopGuard.Verdict.Stop), "A B A B A B: told; then it stops: " + string.Join(",", ab));
        Eq("答案。\n下一行", ChatLoopGuard.Clean("答案。\n" + ChatLoopGuard.NudgeText + "\n下一行"), "the nudge written back is taken out");
        Eq("沒有提醒", ChatLoopGuard.Clean("沒有提醒"), "other answers as they are");
        Eq("{\"a\":2,\"b\":[{\"c\":1,\"d\":0}]}", ChatLoopGuard.Normal("{\"b\":[{\"d\":0,\"c\":1}],\"a\":2}"), "keys in order");
        Eq("not json", ChatLoopGuard.Normal(" not json "), "else as written");
        // review of the full suite (T537): a name twice in the arguments is no crash
        Eq("{\"a\":1,\"a\":2}", ChatLoopGuard.Normal("{\"a\":1,\"a\":2}"), "a name twice: as written");
        // (T534, T581): S6.55's state tools are asked again while nothing changes, as many as a state still going
        g = new ChatLoopGuard();
        var state = Enumerable.Range(1, 13).Select(_ => g.After("studio_context_get", "{}", "{\"same\":1}", state: true)).ToList();
        True(state.Take(ChatLoopGuard.PollStop).All(v => v == ChatLoopGuard.Verdict.Go) && state[^1] == ChatLoopGuard.Verdict.Stop, "a state tool: 12 times: " + string.Join(",", state));
    }

    /// <summary>T905 (H5, H6 A, spec test 10, 12): through Leaf Chat: a model that saves the same thing again and again is told the third and
    /// fourth time and stopped the fifth (not done); the answer says so; every call it was sent has its result.</summary>
    private static void T905LoopGuardInChat()
    {
        string chat = NewDir("slh1-loop");
        var model = new S643Model { Wait = 1 };
        var tools = new S645Tools
        {
            Answer = (action, _) => new JsonObject { ["invocationId"] = Guid.CreateVersion7().ToString("D"), ["status"] = "succeeded", ["output"] = new JsonObject { ["saved"] = DateTime.UtcNow.Ticks } },
        };
        var vm = new HomeChatViewModel(() => new S642Runtime(() => new ChatStart(model, null)), new ChatHistory(chat), chat) { Tools = tools };
        try
        {
            const string save = "{\"fileName\":\"a.md\",\"mediaType\":\"text/markdown\",\"text\":\"x\"}";
            S651Ask(vm, "存成成果", c => c <= 7 ? new(("artifact_save", save)) : S651None, model);
            Eq(4, tools.Calls.Count, "the fifth is not done");
            Eq(5, model.Asks.Count, "no round after it");
            True(vm.Lines.Last(l => l.Role == "assistant").Text.Contains("chat.tool.stop.loop", StringComparison.Ordinal), "the answer says it stopped: " + vm.Lines[^1].Text);
            var results = model.Asks[^1].Exchange.Where(m => (string?)m["role"] == "tool").Select(m => ((string)m["content"]!).Contains(ChatLoopGuard.NudgeText, StringComparison.Ordinal)).ToList();
            True(results is [false, false, true, true], "told the third and fourth time: " + string.Join(",", results));
            foreach (var a in model.Asks)
            {
                var called = a.Exchange.Where(m => m["tool_calls"] is JsonArray).SelectMany(m => m["tool_calls"]!.AsArray().Select(c => (string)c!["id"]!)).Count();
                var answered = a.Exchange.Count(m => (string?)m["role"] == "tool");
                Eq(called, answered, "every call sent has its result");
            }
            True(!vm.Lines[^1].Text.Contains(ChatLoopGuard.Mark, StringComparison.Ordinal), "no nudge in the answer");
            // T573's eight rounds of a read with a new answer each time are not stopped (S6.55)
            vm.New();
            tools.Calls.Clear();
            tools.Answer = (_, _) => new JsonObject { ["status"] = "succeeded", ["output"] = new JsonObject { ["n"] = tools.Calls.Count } };
            S651Ask(vm, "一直查", c => c <= ChatToolCatalog.MaxRounds ? new(("project_list", "{}")) : S651None, model, "查到的是這些。");
            True(tools.Calls.Count == ChatToolCatalog.MaxRounds && vm.Lines[^1].Text == "查到的是這些。", "eight reads with progress: all done");
        }
        finally { vm.Dispose(); }
    }

    /// <summary>T906 (H7 A): what goes to a cloud model is masked (keys, tokens, PEM, Google's AIza keys); a result written as JSON stays
    /// JSON; ordinary words stay; SEC-04's own masking also knows AIza now. (Leaf Chat gives a cloud model no tools yet: this is the guard
    /// for when it does.)</summary>
    private static void T906MaskForCloud()
    {
        const string google = "AIzaSyA1234567890abcdefghijklmnopqrstuv";
        var answer = new JsonObject
        {
            ["status"] = "succeeded",
            ["output"] = new JsonObject
            {
                ["text"] = "設定：api_key=" + google + "，另一個 sk-abcdefghijklmnopqrstuvwxyz，password=\"hunter2\" token: abc123,下一段",
                ["pem"] = "-----BEGIN PRIVATE KEY-----\nMIIE\n-----END PRIVATE KEY-----",
                ["plain"] = "期末報告的第 3 章：AIza 這個字不是金鑰。",
            },
        };
        string result = ChatToolCatalog.Result(answer);
        string sent = leafcore::Leaf.Tools.Scrub.ForModel(result);
        True(!sent.Contains(google, StringComparison.Ordinal) && !sent.Contains("sk-abcdefghijklmnop", StringComparison.Ordinal) && !sent.Contains("hunter2", StringComparison.Ordinal)
            && !sent.Contains("abc123", StringComparison.Ordinal) && !sent.Contains("MIIE", StringComparison.Ordinal), "masked: " + sent);
        int at = sent.IndexOf('{');
        var back = JsonNode.Parse(sent[at..])!;
        True(((string)back["output"]!["plain"]!).Contains("AIza 這個字不是金鑰", StringComparison.Ordinal) && ((string)back["output"]!["text"]!).Contains("下一段", StringComparison.Ordinal),
            "still JSON, ordinary words kept: " + back.ToJsonString());
        True(!leafcore::Leaf.Tools.Scrub.Text("key " + google + " end").Contains(google, StringComparison.Ordinal), "SEC-04 masks AIza too");
        Eq("AIza 不是金鑰", leafcore::Leaf.Tools.Scrub.Text("AIza 不是金鑰"), "the word alone stays");
        Eq("", leafcore::Leaf.Tools.Scrub.ForModel(null), "nothing");
    }
}
