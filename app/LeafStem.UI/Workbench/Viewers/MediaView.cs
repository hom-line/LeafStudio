using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;

namespace LeafStem.UI.Workbench;

/// <summary>S6.81 (M1 A, M2 A): a sound or video file, played by the web view of Leaf Studio's window with its own controls (play,
/// position, volume, speed; no full screen, no picture in picture). Each time from the start. A kind the web view does not play, or no
/// web view on this computer: the reason, and 用系統程式開啟 above. Another file, or the tab closed: it stops.</summary>
internal sealed class MediaView : DockPanel
{
    public const string ViewName = "WorkbenchMedia", SaidName = "WorkbenchMediaSaid";

    private readonly Func<string, string> _t;
    private readonly TextBlock _said;
    private readonly ContentControl _body = new();
    private IMediaPlayer? _player;
    private string? _path;

    public MediaView(Func<string, string> t)
    {
        _t = t;
        Name = ViewName;
        AutomationProperties.SetName(this, t("workbench.media"));
        _said = new TextBlock { Name = SaidName, Margin = new Thickness(12, 8), TextWrapping = TextWrapping.Wrap, IsVisible = false };
        _said[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        AutomationProperties.SetLiveSetting(_said, AutomationLiveSetting.Polite);
        SetDock(_said, Dock.Top);
        Children.Add(_said);
        Children.Add(_body);
    }

    // for the tests
    public string? Path => _path;
    public string Said => _said.Text ?? "";
    public IMediaPlayer? Player => _player;

    public void Show(string path, Func<string, IMediaPlayer?>? players)
    {
        Clear();
        _path = path;
        if (!FileViewers.Playable(path))
        {
            Tell(_t("workbench.media.unsupported"));
            return;
        }
        IMediaPlayer? player = null;
        try { player = players?.Invoke(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.Runtime.InteropServices.COMException) { player = null; }
        if (player is null)
        {
            Tell(_t("workbench.media.noview"));
            return;
        }
        _player = player;
        player.Problem += key => { if (ReferenceEquals(_player, player)) Tell(_t(key)); };
        _body.Content = player.View;
    }

    public void Clear()
    {
        _path = null;
        _body.Content = null;
        _player?.Dispose();
        _player = null;
        Tell("");
    }

    private void Tell(string text)
    {
        _said.Text = text;
        _said.IsVisible = text.Length > 0;
    }
}
