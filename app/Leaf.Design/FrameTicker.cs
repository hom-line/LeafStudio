using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace DuplexScanPDF.Shell.UI.Design;

/// <summary>Calls <c>tick</c> once per frame of the owner's window (TopLevel.RequestAnimationFrame, as the start-up
/// animation does) while enabled, so design-language animations follow the screen's frames and nothing runs when they
/// are still. Without a window yet it falls back to a 16 ms background timer.</summary>
internal sealed class FrameTicker(Visual owner, Action tick)
{
    private DispatcherTimer? _fallback;
    private bool _requested;

    public bool IsEnabled { get; private set; }

    public void Start()
    {
        IsEnabled = true;
        Request();
    }

    public void Stop()
    {
        IsEnabled = false;
        _fallback?.Stop();
    }

    private void Request()
    {
        if (!IsEnabled || _requested) return;
        if (TopLevel.GetTopLevel(owner) is { } top)
        {
            _fallback?.Stop();
            _requested = true;
            top.RequestAnimationFrame(_ =>
            {
                _requested = false;
                if (!IsEnabled) return;
                tick();
                Request();
            });
        }
        else
        {
            _fallback ??= new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Background, (_, _) => { if (IsEnabled) tick(); });
            _fallback.Start();
        }
    }
}
