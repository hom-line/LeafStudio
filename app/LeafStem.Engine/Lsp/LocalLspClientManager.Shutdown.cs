// From Leaf Stem v5.4.0 (3cade0c), S6.60.
namespace LeafStem.Engine.Lsp;

public sealed partial class LocalLspClientManager
{
    /// <summary>The connection ended by itself (the server closed its output or sent nonsense): the program may still run, and
    /// nobody else knows of it any more.</summary>
    private void OnClosed(Session session)
    {
        bool mine = _ready.TryRemove(new KeyValuePair<string, Session>(session.Group, session));
        if (!mine) return;          // it is being shut down
        _ = session.Transport.DisposeAsync().AsTask();
        session.Held.Dispose();
        Crashed(session.Group);          // S6.75
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>S6.77 (Q3 A #7): a server that has not answered <see cref="MostMissed"/> requests in a row is ended.</summary>
    private void EndUnanswering(Session session)
    {
        if (!_ready.TryRemove(new KeyValuePair<string, Session>(session.Group, session))) return;
        session.Held.End();
        _ = session.Transport.DisposeAsync().AsTask();
        session.Held.Dispose();
        Crashed(session.Group);
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Reads what the server says beside the protocol and forgets it, also when it never ends a line.</summary>
    private static async Task Drain(StreamReader reader)
    {
        var buffer = new char[4096];
        try
        {
            while (await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false) > 0) { }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException) { }
    }

    // ================================ Shutdown ===============================================

    /// <summary>依序送出 shutdown + exit 並清理子程序樹。</summary>
    public async Task ShutdownAllAsync()
    {
        foreach (var cts in _debounce.Values) { try { cts.Cancel(); } catch { } }
        _debounce.Clear();
        _pendingText.Clear();

        List<Session> sessions;
        List<Task<Session?>> starting;
        lock (_gate)
        {
            sessions = _ready.Values.ToList();
            _ready.Clear();
            starting = _starting.Values.ToList();
            foreach (var startup in _startingCancellation.Values)
            {
                try { startup.Cancel(); } catch (ObjectDisposedException) { }
            }

            _starting.Clear();
        }

        foreach (var s in sessions) await ShutdownSessionAsync(s).ConfigureAwait(false);
        // 啟動中的（尚未就緒）也一併收掉
        foreach (var t in starting)
        {
            try
            {
                var s = await t.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                if (s is not null && !sessions.Contains(s)) await ShutdownSessionAsync(s).ConfigureAwait(false);
            }
            catch
            {
            }
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task ShutdownGroupAsync(string group)
    {
        Session? session;
        Task<Session?>? starting = null;
        lock (_gate)
        {
            _ready.TryRemove(group, out session);
            _starting.TryGetValue(group, out starting);
            if (_startingCancellation.TryGetValue(group, out var startup))
            {
                try { startup.Cancel(); } catch (ObjectDisposedException) { }
            }

            _starting.Remove(group);
        }

        if (session is not null)
        {
            await ShutdownSessionAsync(session).ConfigureAwait(false);
        }

        if (starting is not null)
        {
            try
            {
                var started = await starting.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
                if (started is not null && !ReferenceEquals(started, session))
                {
                    await ShutdownSessionAsync(started).ConfigureAwait(false);
                }
            }
            catch { }
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private static async Task ShutdownSessionAsync(Session s)
    {
        try
        {
            await s.Transport.SendRequestAsync("shutdown", null, TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            await s.Transport.SendNotificationAsync("exit").ConfigureAwait(false);
            using var waitCts = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
            await s.Process.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
        }
        catch
        {
        }
        finally
        {
            s.Held.End();
            try { await s.Transport.DisposeAsync().ConfigureAwait(false); } catch { }
            s.Held.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _closed = true;
        await ShutdownAllAsync().ConfigureAwait(false);
    }
}
