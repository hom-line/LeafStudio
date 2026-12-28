using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using TestNotes.DocumentCore;

// S4.6a T133 reference: S46WpfReference <file.tnote> <page index> <scale> <out.png> [full]
// Draws the page's ink on a white page with WPF's InkCanvas, as test_notes' MainWindow shows a loaded note.
// S4.6b2 T141: with "full", the whole page as test_notes' PageSurface stacks it: FlowTextPreview, the InkCanvas,
// then the OverlayCanvas with the text boxes and pictures (CreateTextVisual / CreateImageVisual / MakeDragHeader,
// copied from R5-K f8e3f43 without their event handlers; the audio button is disabled as it is without an anchor),
// in the window's font (Microsoft JhengHei UI, 13).
// CreateInkStroke and BuildDrawingAttributes are copied from test_notes R5-K
// (src/TestNotes.Wpf/MainWindow.xaml.cs, commit f8e3f43; the stroke property data, which does not draw, left out).
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "decode") return Decode(args[1]);
        if (args.Length is not (4 or 5))
        {
            Console.Error.WriteLine("usage: S46WpfReference <file.tnote> <page index> <scale> <out.png> [full]");
            return 2;
        }
        bool full = args.Length == 5 && args[4] == "full";
        var loaded = NoteArchive.Load(args[0]);
        var page = loaded.Document.Pages[int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture)];
        double scale = double.Parse(args[2], System.Globalization.CultureInfo.InvariantCulture);

        var ink = new InkCanvas { Width = page.Width, Height = page.Height, Background = Brushes.Transparent };
        foreach (var e in page.Layers.SelectMany(l => l.Elements).OfType<InkElement>())
            if (e.Samples.Count > 0) ink.Strokes.Add(CreateInkStroke(e));
        UIElement child = ink;
        if (full)
        {
            var surface = new Grid { Width = page.Width, Height = page.Height, ClipToBounds = true };
            surface.Children.Add(new TextBlock
            {
                Width = Math.Max(100, page.Width - 100), Margin = new Thickness(50), FontSize = 17, TextWrapping = TextWrapping.Wrap,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                MaxHeight = Math.Max(100, page.Height - 100), Foreground = new SolidColorBrush(Color.FromRgb(0x26, 0x38, 0x4A)),
                Text = page.FlowText ?? "",
            });
            surface.Children.Add(ink);
            var overlay = new Canvas { Width = page.Width, Height = page.Height };
            foreach (var e in page.Layers.SelectMany(l => l.Elements))
            {
                if (e is TextElement text) overlay.Children.Add(CreateTextVisual(text));
                else if (e is ImageElement img) overlay.Children.Add(CreateImageVisual(img, loaded.Assets));
            }
            surface.Children.Add(overlay);
            System.Windows.Documents.TextElement.SetFontFamily(surface, new FontFamily("Microsoft JhengHei UI"));
            System.Windows.Documents.TextElement.SetFontSize(surface, 13);
            child = surface;
        }
        var host = new Border { Background = Brushes.White, Child = child, LayoutTransform = new ScaleTransform(scale, scale) };
        var size = new Size(page.Width * scale, page.Height * scale);
        host.Measure(size);
        host.Arrange(new Rect(size));
        host.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Render);

        var bitmap = new RenderTargetBitmap((int)Math.Round(size.Width), (int)Math.Round(size.Height), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(host);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var fs = File.Create(args[3])) encoder.Save(fs);
        Console.WriteLine("reference: " + args[3]);
        return 0;
    }

    /// <summary>S4.6b2: "decode <image>" prints the size test_notes' DecodeImage gives (MainWindow.xaml.cs, R5-K
    /// f8e3f43, copied below), or "refused: <reason>".</summary>
    private static int Decode(string path)
    {
        try
        {
            var bmp = DecodeImage(File.ReadAllBytes(path));
            Console.WriteLine(FormattableString.Invariant($"{bmp.PixelWidth} {bmp.PixelHeight}"));
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine("refused: " + ex.GetType().Name);
            return 0;
        }
    }

    private static BitmapImage DecodeImage(byte[] data)
    {
        using var stream = new MemoryStream(data, writable: false);
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.DecodePixelWidth = 1200;
        bmp.StreamSource = stream;
        bmp.EndInit();
        if ((long)bmp.PixelWidth * bmp.PixelHeight > 25_000_000)
            throw new InvalidDataException("圖片尺寸過大。");
        bmp.Freeze();
        return bmp;
    }

    private static Border MakeDragHeader(string label)
    {
        return new Border
        {
            Height = 25,
            Background = new SolidColorBrush(Color.FromRgb(237, 245, 255)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(213, 227, 242)),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Child = new TextBlock
            {
                Text = label, Margin = new Thickness(7, 3, 5, 2),
                Foreground = new SolidColorBrush(Color.FromRgb(31, 92, 153)),
                FontSize = 11
            }
        };
    }

    private static Border CreateTextVisual(TextElement text)
    {
        var editor = new TextBox
        {
            Text = text.Text, FontSize = text.FontSize,
            Background = text.PdfAnnotation is null ? Brushes.White : Brushes.Transparent,
            Foreground = new SolidColorBrush(ParseColor(text.Color)),
            TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
            BorderThickness = new Thickness(0), Padding = new Thickness(6),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(25) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var header = MakeDragHeader("↕ 文字 · 拖曳此列移動");
        Grid.SetRow(header, 0);
        Grid.SetColumn(header, 0);
        Grid.SetRow(editor, 1);
        Grid.SetColumnSpan(editor, 2);
        grid.Children.Add(header);
        var jumpToAudio = new Button
        {
            Content = "▶ 音訊", FontSize = 10, Height = 22, MinWidth = 55,
            Padding = new Thickness(2, 0, 2, 0),
            IsEnabled = false,
        };
        Grid.SetRow(jumpToAudio, 0); Grid.SetColumn(jumpToAudio, 1);
        grid.Children.Add(jumpToAudio);
        grid.Children.Add(editor);
        var wrapper = new Border
        {
            Tag = text, Width = text.Width, Height = text.Height,
            Background = text.PdfAnnotation is null ? Brushes.White : Brushes.Transparent,
            BorderBrush = new SolidColorBrush(Color.FromRgb(205, 219, 234)),
            BorderThickness = new Thickness(1),
            Child = grid
        };
        Canvas.SetLeft(wrapper, text.X);
        Canvas.SetTop(wrapper, text.Y);
        ApplyRotation(wrapper, text.RotationDegrees);
        return wrapper;
    }

    private static Border CreateImageVisual(ImageElement info, IReadOnlyDictionary<string, byte[]> assets)
    {
        if (!assets.TryGetValue(info.AssetId, out byte[]? data))
            throw new InvalidDataException("圖片資產不存在。");
        var bitmap = DecodeImage(data);
        var image = new Image { Source = bitmap, Stretch = Stretch.Uniform };
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(25) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var header = MakeDragHeader("↕ 圖片 · 拖曳圖片或此列");
        Grid.SetRow(header, 0);
        Grid.SetRow(image, 1);
        grid.Children.Add(header);
        grid.Children.Add(image);
        var wrapper = new Border
        {
            Tag = info, Width = info.Width, Height = info.Height,
            BorderThickness = new Thickness(2), BorderBrush = Brushes.Transparent,
            Background = Brushes.White, Child = grid
        };
        Canvas.SetLeft(wrapper, info.X);
        Canvas.SetTop(wrapper, info.Y);
        ApplyRotation(wrapper, info.RotationDegrees);
        return wrapper;
    }

    /// <summary>test_notes ApplyObjectRotation: a RotateTransform about the box centre.</summary>
    private static void ApplyRotation(FrameworkElement element, double degrees)
    {
        if (degrees == 0) return;
        element.RenderTransformOrigin = new Point(.5, .5);
        element.RenderTransform = new RotateTransform(degrees);
    }

    private static Color ParseColor(string value)
    {
        try { return (Color)ColorConverter.ConvertFromString(value)!; }
        catch { return Colors.DodgerBlue; }
    }

    private static Stroke CreateInkStroke(InkElement ink)
    {
        var points = new StylusPointCollection();
        foreach (var p in ink.Samples)
            points.Add(new StylusPoint(p.X, p.Y, (float)p.Pressure));
        Color sourceColor = ParseColor(ink.Color);
        var rgba = Color.FromArgb((byte)Math.Clamp((int)Math.Round(sourceColor.A * ink.Opacity), 1, 255),
            sourceColor.R, sourceColor.G, sourceColor.B);
        var attributes = BuildDrawingAttributes(ink.PenStyle, rgba, ink.Thickness);
        if (!string.IsNullOrEmpty(ink.GeometryKind)) attributes.FitToCurve = false;
        return new Stroke(points, attributes);
    }

    private static DrawingAttributes BuildDrawingAttributes(string style, Color color, double thickness)
    {
        var attr = new DrawingAttributes
        {
            Color = color,
            Width = thickness,
            Height = thickness,
            FitToCurve = style != "pencil",
            IgnorePressure = style == "highlighter",
            IsHighlighter = style == "highlighter",
            StylusTip = style is "fountain" or "highlighter" ? StylusTip.Rectangle : StylusTip.Ellipse
        };
        if (style == "fountain")
            attr.StylusTipTransform = new RotateTransform(-30).Value;
        return attr;
    }
}
