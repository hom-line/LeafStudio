using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text;
using System.Text.Json.Nodes;

namespace Leaf.Bridge;

/// <summary>What the bell answers. Nothing else about Leaf Studio is ever said through it.</summary>
public enum AiBellAnswer
{
    /// <summary>AI access is off and nobody is being asked for this program.</summary>
    Off,
    /// <summary>The person is being asked now.</summary>
    Waiting,
    /// <summary>The person said no (lately, or for good).</summary>
    Refused,
}

/// <summary>S6.82c (G1 A): while AI access is off, a very small pipe of its own: a program may say its name and ask to be let in. It
/// answers off, waiting or refused: no file, folder or project name, and it cannot turn anything on. One line in, one line out, then
/// the connection ends. The person's window decides (<paramref name="ring"/> only asks for it to be shown).</summary>
[SupportedOSPlatform("windows")]
public sealed class AiBell(string pipe, Func<string, bool, AiBellAnswer> ring) : IDisposable
{
    public const int MaxLine = 4096;
    private const int Places = 2;
    private readonly CancellationTokenSource _stop = new();
    private Task? _loop;

    /// <summary>The bell's name for the AI programs' pipe.</summary>
    public static string PipeFor(string pipe) => pipe + ".bell";

    internal TimeSpan LineTime { get; init; } = TimeSpan.FromSeconds(3);

    public void Start() => _loop ??= Task.WhenAll(Task.Run(Listen), Task.Run(Listen));

    public void Dispose()
    {
        if (_stop.IsCancellationRequested) return;
        _stop.Cancel();
        try { _loop?.Wait(TimeSpan.FromSeconds(1)); }
        catch (AggregateException) { }
    }

    private async Task Listen()
    {
        while (!_stop.IsCancellationRequested)
        {
            NamedPipeServerStream? p = null;
            try
            {
                p = NamedPipeServerStreamAcl.Create(PipeFor(pipe), PipeDirection.InOut, Places, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, MaxLine, MaxLine, BridgeHost.Security());
                await p.WaitForConnectionAsync(_stop.Token).ConfigureAwait(false);
                using var late = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
                late.CancelAfter(LineTime);
                byte[] answer = Encoding.UTF8.GetBytes(new JsonObject { ["state"] = Answer(await Line(p, late.Token).ConfigureAwait(false)).ToString().ToLowerInvariant() }.ToJsonString() + "\n");
                await p.WriteAsync(answer, late.Token).ConfigureAwait(false);
                // the other side reads it and leaves; one that stays is cut off
                await p.ReadAsync(new byte[1], late.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                // the name is taken (another Leaf Studio has the bell), or a program left while it asked
                try { await Task.Delay(p is null ? TimeSpan.FromSeconds(5) : TimeSpan.FromMilliseconds(50), _stop.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            }
            finally { if (p is not null) await p.DisposeAsync().ConfigureAwait(false); }
        }
    }

    private AiBellAnswer Answer(string? line)
    {
        try
        {
            if (line is null || JsonNode.Parse(line) is not JsonObject o || Text(o["protocol"]) != AiLinkContract.Protocol) return AiBellAnswer.Off;
            string? op = Text(o["op"]);
            return AiLinkContract.CleanName(Text(o["name"])) is { } name && op is "ask" or "state" ? ring(name, op == "ask") : AiBellAnswer.Off;
        }
        catch (System.Text.Json.JsonException) { return AiBellAnswer.Off; }
    }

    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static async Task<string?> Line(Stream from, CancellationToken cancel)
    {
        var bytes = new byte[MaxLine];
        int n = 0;
        while (n < bytes.Length)
        {
            int got = await from.ReadAsync(bytes.AsMemory(n), cancel).ConfigureAwait(false);
            if (got == 0) return null;
            int end = Array.IndexOf(bytes, (byte)'\n', n, got);
            n += got;
            if (end >= 0) return Encoding.UTF8.GetString(bytes, 0, end);
        }
        return null;          // too long
    }

    /// <summary>The AI program's side: null when no bell answers (Leaf Studio is not open, or its bell is off).</summary>
    public static async Task<AiBellAnswer?> Ring(string pipe, string name, bool ask, TimeSpan wait, CancellationToken cancel)
    {
        using var late = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        late.CancelAfter(wait);
        try
        {
            await using var p = new NamedPipeClientStream(".", PipeFor(pipe), PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            await p.ConnectAsync(late.Token).ConfigureAwait(false);
            await p.WriteAsync(Encoding.UTF8.GetBytes(new JsonObject { ["op"] = ask ? "ask" : "state", ["protocol"] = AiLinkContract.Protocol, ["name"] = name }.ToJsonString() + "\n"), late.Token).ConfigureAwait(false);
            return await Line(p, late.Token).ConfigureAwait(false) is { } line && JsonNode.Parse(line) is JsonObject o && Enum.TryParse<AiBellAnswer>(Text(o["state"]), true, out var a) ? a : null;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or TimeoutException or System.Text.Json.JsonException) { return null; }
    }
}
