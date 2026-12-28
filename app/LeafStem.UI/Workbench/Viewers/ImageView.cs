using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;

namespace LeafStem.UI.Workbench;

/// <summary>S6.80 (V1 A): a picture. 適合視窗, 原尺寸, 放大, 縮小, and Ctrl+wheel. A GIF shows its first picture.</summary>
internal sealed class ImageView : DockPanel
{
    public const string ViewName = "WorkbenchImage", PictureName = "WorkbenchImagePicture", FitName = "WorkbenchImageFit", RealName = "WorkbenchImageReal",
        InName = "WorkbenchImageIn", OutName = "WorkbenchImageOut", ZoomName = "WorkbenchImageZoom";

    private const double Least = 0.02, Most = 16;
    private readonly Func<string, string> _t;
    private readonly Image _picture;
    private readonly ScrollViewer _scroll;
    private readonly TextBlock _zoomText;
    private ViewerImage? _shown;
    private double _zoom = 1;
    private bool _fit = true;

    public ImageView(Func<string, string> t, UiPrefs? prefs, bool english)
    {
        _t = t;
        Name = ViewName;
        AutomationProperties.SetName(this, t("workbench.image"));
        LeafButton Word(string name, string key, Action click)
        {
            var b = new LeafButton(LeafButtonKind.Secondary, t(key), prefs: prefs, english: english) { Name = name };
            b.Click += (_, _) => click();
            return b;
        }
        _zoomText = new TextBlock { Name = ZoomName, VerticalAlignment = VerticalAlignment.Center, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
        _zoomText[!TextBlock.ForegroundProperty] = Leaf.Res("Muted");
        var bar = new WrapPanel
        {
            ItemSpacing = 6, LineSpacing = 4, Margin = new Thickness(12, 6),
            Children = { Word(FitName, "workbench.image.fit", Fit), Word(RealName, "workbench.image.real", () => Zoom(1)),
                Word(InName, "workbench.image.in", () => Zoom(_zoom * 1.25)), Word(OutName, "workbench.image.out", () => Zoom(_zoom / 1.25)), _zoomText },
        };
        SetDock(bar, Dock.Top);
        _picture = new Image { Name = PictureName, Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapInterpolationMode(_picture, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        AutomationProperties.SetName(_picture, t("workbench.image"));
        _scroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto, Content = _picture,
        };
        _scroll[!ScrollViewer.BackgroundProperty] = Leaf.Res("Card");
        _scroll.AddHandler(PointerWheelChangedEvent, (_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || _shown is null) return;
            e.Handled = true;
            Zoom(e.Delta.Y > 0 ? _zoom * 1.1 : _zoom / 1.1);
        }, RoutingStrategies.Tunnel);
        _scroll.SizeChanged += (_, _) => { if (_fit) Fit(); };
        Children.Add(bar);
        Children.Add(_scroll);
    }

    // for the tests
    public ViewerImage? Shown => _shown;
    public double Scale => _zoom;
    public bool Fitted => _fit;
    public void ZoomBy(double by) => Zoom(_zoom * by);

    public void Show(ViewerImage image)
    {
        var old = _shown;
        _shown = image;
        _picture.Source = image.Bitmap;
        Fit();
        if (old is not null && !ReferenceEquals(old.Bitmap, image.Bitmap)) old.Bitmap.Dispose();
    }

    public void Clear()
    {
        _picture.Source = null;
        _shown?.Bitmap.Dispose();
        _shown = null;
    }

    /// <summary>The whole picture in the space there is, never larger than its real size.</summary>
    private void Fit()
    {
        if (_shown is not { } image) return;
        double width = _scroll.Bounds.Width - 4, height = _scroll.Bounds.Height - 4;
        double scale = width <= 0 || height <= 0 ? 1 : Math.Min(1, Math.Min(width / image.Width, height / image.Height));
        Apply(scale);
        _fit = true;
    }

    private void Zoom(double scale)
    {
        if (_shown is null) return;
        Apply(scale);
        _fit = false;
    }

    private void Apply(double scale)
    {
        _zoom = Math.Clamp(scale, Least, Most);
        if (_shown is { } image)
        {
            _picture.Width = image.Width * _zoom;
            _picture.Height = image.Height * _zoom;
        }
        _zoomText.Text = string.Format(CultureInfo.InvariantCulture, _t("workbench.image.zoom"), Math.Round(_zoom * 100), _shown?.Width, _shown?.Height, _shown?.Format);
    }
}
