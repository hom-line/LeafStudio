// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Collections.Concurrent;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace LeafStem.Engine.Lsp;

/// <summary>伺服器推播之通知（無 id）。</summary>
public sealed record LspNotification(string Method, JsonElement Params);

public sealed class LspResponseException : Exception
{
    public LspResponseException(int code, string message) : base(message) => Code = code;
    public int Code { get; }
}

/// <summary>
/// LSP 3.17 <c>Content-Length</c> 串流切框器：處理黏包（單次讀取含多個封包）與分片（單一封包跨多次讀取）。
/// 內文長度一律以 UTF-8 位元組計算。
/// </summary>
public sealed class LspFrameParser
{
    private static readonly byte[] HeaderTerminator = "\r\n\r\n"u8.ToArray();
    private byte[] _buffer = new byte[8192];
    private int _length;

    /// <summary>S6.60 (F2 A): a server that sends more ends the connection.</summary>
    public const int MaxHeader = 64 * 1024, MaxMessage = 64 << 20;

    public int BufferedBytes => _length;

    public void Append(ReadOnlySpan<byte> data)
    {
        if (_length + data.Length > _buffer.Length)
        {
            Array.Resize(ref _buffer, Math.Max(_buffer.Length * 2, _length + data.Length));
        }

        data.CopyTo(_buffer.AsSpan(_length));
        _length += data.Length;
    }

    public bool TryReadMessage(out string json)
    {
        while (true)
        {
            json = string.Empty;
            int headerEnd = _buffer.AsSpan(0, _length).IndexOf(HeaderTerminator);
            if (headerEnd < 0)
            {
                if (_length > MaxHeader) throw new InvalidDataException("LSP header too long");
                return false;
            }

            int contentLength = -1;
            string header = Encoding.ASCII.GetString(_buffer, 0, headerEnd);
            foreach (string line in header.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
            {
                int colon = line.IndexOf(':');
                if (colon > 0 && line[..colon].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase) &&
                    int.TryParse(line[(colon + 1)..].Trim(), out int parsed))
                {
                    contentLength = parsed;
                }
            }

            if (contentLength < 0)
            {
                Consume(headerEnd + HeaderTerminator.Length); // 損壞標頭：丟棄後繼續同步
                continue;
            }

            if (contentLength > MaxMessage) throw new InvalidDataException("LSP message too long");
            int total = headerEnd + HeaderTerminator.Length + contentLength;
            if (_length < total) return false;

            json = Encoding.UTF8.GetString(_buffer, headerEnd + HeaderTerminator.Length, contentLength);
            Consume(total);
            return true;
        }
    }

    private void Consume(int count)
    {
        Buffer.BlockCopy(_buffer, count, _buffer, 0, _length - count);
        _length -= count;
    }
}

/// <summary>
/// v5.4.0-B 標準 LSP JSON-RPC 傳輸層：Content-Length 封裝（UTF-8 位元組計數）、背景讀取迴圈、
/// 回應配對（逾時／取消）、通知派發，以及對伺服器主動請求回覆合法空結果以避免死鎖。
/// </summary>
public sealed class LspJsonRpcTransport : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly Stream _input;
    private readonly Stream _output;
    private readonly LspFrameParser _parser = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private int _nextId;
    private Task? _readLoop;
    private volatile bool _disposed;
    private int _disposing;

    public LspJsonRpcTransport(Stream serverOutput, Stream serverInput)
    {
        _input = serverOutput;
        _output = serverInput;
    }

    public event EventHandler<LspNotification>? NotificationReceived;

    private long _heard;

    /// <summary>S6.77 (codex677 #11): when the server last sent anything (a <see cref="System.Diagnostics.Stopwatch"/> timestamp; 0: never).</summary>
    public long LastHeard => Interlocked.Read(ref _heard);
    public event EventHandler? Closed;
    /// <summary>S6.75: the server asked to change files and was told no.</summary>
    public event EventHandler? EditRefused;

    /// <summary>讀取迴圈結束（串流關閉）時完成。</summary>
    public Task Completion => _readLoop ?? Task.CompletedTask;

    public void Start() => _readLoop ??= Task.Run(ReadLoopAsync);

    /// <summary>組成含 <c>Content-Length</c> 標頭之封包位元組（長度以 UTF-8 位元組計）。</summary>
    public static byte[] Frame(string json)
    {
        int byteCount = Encoding.UTF8.GetByteCount(json);
        byte[] header = Encoding.ASCII.GetBytes($"Content-Length: {byteCount}\r\n\r\n");
        byte[] frame = new byte[header.Length + byteCount];
        Buffer.BlockCopy(header, 0, frame, 0, header.Length);
        Encoding.UTF8.GetBytes(json, 0, json.Length, frame, header.Length);
        return frame;
    }

    public static string Serialize(object value) => JsonSerializer.Serialize(value, JsonOptions);

    public async Task<JsonElement> SendRequestAsync(
        string method,
        object? parameters,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int id = Interlocked.Increment(ref _nextId);
        string key = id.ToString();
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[key] = tcs;

        var msg = new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
        if (parameters is not null) msg["params"] = parameters;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _cts.Token);
        if (timeout is not null) linked.CancelAfter(timeout.Value);
        using var reg = linked.Token.Register(() =>
        {
            if (_pending.TryRemove(key, out var t)) t.TrySetCanceled(linked.Token);
        });

        try
        {
            await WriteAsync(Serialize(msg), linked.Token).ConfigureAwait(false);
            return await tcs.Task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _pending.TryRemove(key, out _);
            _ = SendNotificationAsync("$/cancelRequest", new { id }).ContinueWith(_ => { }, TaskScheduler.Default);
            throw;
        }
    }

    public Task SendNotificationAsync(string method, object? parameters = null, CancellationToken cancellationToken = default)
    {
        var msg = new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["method"] = method };
        if (parameters is not null) msg["params"] = parameters;
        return WriteAsync(Serialize(msg), cancellationToken);
    }

    private async Task WriteAsync(string json, CancellationToken ct)
    {
        byte[] frame = Frame(json);
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _output.WriteAsync(frame, ct).ConfigureAwait(false);
            await _output.FlushAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        byte[] chunk = new byte[16384];
        try
        {
            while (!_cts.IsCancellationRequested)
            {
                int n = await _input.ReadAsync(chunk, _cts.Token).ConfigureAwait(false);
                if (n <= 0) break;
                Interlocked.Exchange(ref _heard, System.Diagnostics.Stopwatch.GetTimestamp());
                _parser.Append(chunk.AsSpan(0, n));
                while (_parser.TryReadMessage(out string json))
                {
                    try { Dispatch(json); } catch (JsonException) { /* 忽略無法解析之封包 */ }
                }
            }
        }
        catch (Exception)
        {
            // 串流中斷／取消：結束迴圈
        }
        finally
        {
            foreach (var key in _pending.Keys.ToList())
            {
                if (_pending.TryRemove(key, out var tcs)) tcs.TrySetException(new IOException("LSP 連線已中斷"));
            }

            Closed?.Invoke(this, EventArgs.Empty);
        }
    }

    private void Dispatch(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        bool hasId = root.TryGetProperty("id", out var idEl) && idEl.ValueKind != JsonValueKind.Null;
        bool hasMethod = root.TryGetProperty("method", out var methodEl);

        if (hasId && !hasMethod)
        {
            string key = idEl.ValueKind == JsonValueKind.String ? idEl.GetString() ?? string.Empty : idEl.GetRawText();
            if (!_pending.TryRemove(key, out var tcs)) return;
            // S6.75 (codex675 #9): read all first; a reply of the wrong shape still ends the wait
            Exception? failed = null;
            JsonElement result = default;
            try
            {
                if (root.TryGetProperty("error", out var err))
                {
                    int code = err.ValueKind == JsonValueKind.Object && err.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out int n) ? n : -32603;
                    string message = err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? "LSP error" : "LSP error";
                    failed = new LspResponseException(code, message);
                }
                else if (root.TryGetProperty("result", out var res)) result = res.Clone();
            }
            catch (Exception e) when (e is InvalidOperationException or FormatException or ArgumentException)
            {
                failed = new LspResponseException(-32603, "LSP reply of the wrong shape");
            }
            if (failed is not null) tcs.TrySetException(failed);
            else tcs.TrySetResult(result);
            return;
        }

        if (!hasMethod) return;
        string method = methodEl.GetString() ?? string.Empty;
        JsonElement prms = root.TryGetProperty("params", out var p) ? p.Clone() : default;

        if (hasId)
        {
            // 伺服器主動請求：回覆合法空結果，避免語言伺服器死鎖等待。
            object? result = method switch
            {
                "workspace/configuration" when prms.ValueKind == JsonValueKind.Object &&
                                               prms.TryGetProperty("items", out var items) &&
                                               items.ValueKind == JsonValueKind.Array
                    => Enumerable.Repeat<object?>(null, items.GetArrayLength()).ToArray(),
                "workspace/workspaceFolders" => Array.Empty<object>(),
                // S6.75 (L8 A): no file is changed for a server, and it opens nothing
                "workspace/applyEdit" => new { applied = false, failureReason = "Leaf Studio does not let language servers change files." },
                "window/showDocument" => new { success = false },
                _ => null
            };
            var reply = new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = JsonSerializer.Deserialize<object>(idEl.GetRawText()), ["result"] = result };
            _ = WriteAsync(Serialize(reply), _cts.Token).ContinueWith(_ => { }, TaskScheduler.Default);
            if (method == "workspace/applyEdit") EditRefused?.Invoke(this, EventArgs.Empty);
            return;
        }

        NotificationReceived?.Invoke(this, new LspNotification(method, prms));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposing, 1) != 0) return;
        _disposed = true;
        try { _cts.Cancel(); } catch { }
        if (_readLoop is not null)
        {
            try { await _readLoop.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); } catch { }
        }

        _cts.Dispose();
    }
}
