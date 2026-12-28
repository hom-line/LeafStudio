namespace DuplexScanPDF.Notes.UI.Controls;

/// <summary>S4.6b2: a repeating timer on the UI thread as a delay loop (await Task.Delay resumes on the UI thread's
/// synchronisation context), like S4.14a's smart-ink canvas: the headless test platform does not run a
/// DispatcherTimer. Start restarts the wait; Stop ends it (a tick already waiting is dropped).</summary>
public sealed class UiTimer(TimeSpan interval, Action tick)
{
    private int _run;

    public bool IsEnabled { get; private set; }

    public void Start()
    {
        IsEnabled = true;
        int run = ++_run;
        _ = Loop(run);
    }

    public void Stop()
    {
        IsEnabled = false;
        _run++;
    }

    private async Task Loop(int run)
    {
        while (true)
        {
            await Task.Delay(interval);
            if (run != _run) return;
            tick();
        }
    }
}
