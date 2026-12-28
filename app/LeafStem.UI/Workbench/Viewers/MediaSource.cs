using Avalonia.Controls;

namespace LeafStem.UI.Workbench;

/// <summary>S6.81 (M1 A): a player of one sound or video file, from Leaf Studio's window (the WebView2 Windows already has). It reads
/// only that file; every other request is refused; nothing is downloaded. Disposed: it stops.</summary>
public interface IMediaPlayer : IDisposable
{
    Control View { get; }

    /// <summary>A text key: it could not start, or the file could not be played.</summary>
    event Action<string>? Problem;
}
