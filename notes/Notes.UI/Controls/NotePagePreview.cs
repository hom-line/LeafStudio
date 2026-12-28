using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using DuplexScanPDF.Notes.UI.Preview;

namespace DuplexScanPDF.Notes.UI.Controls;

/// <summary>Draws a <see cref="PagePreviewModel"/> scaled to fit, on a white page with a thin border.</summary>
public sealed class NotePagePreview : Control
{
    public static readonly StyledProperty<PagePreviewModel?> PreviewProperty =
        AvaloniaProperty.Register<NotePagePreview, PagePreviewModel?>(nameof(Preview));

    private static readonly FontFamily Font = new("Microsoft JhengHei UI, Microsoft JhengHei, PingFang TC, Noto Sans CJK TC, sans-serif");
    private static readonly IBrush ProblemFill = new SolidColorBrush(Color.FromRgb(0xFD, 0xEC, 0xEA));
    private static readonly IPen ProblemPen = new Pen(new SolidColorBrush(Color.FromRgb(0xB3, 0x26, 0x1E)), 3);
    private static readonly IPen PageBorder = new Pen(new SolidColorBrush(Color.FromArgb(0x40, 0, 0, 0)), 1);

    static NotePagePreview() => AffectsRender<NotePagePreview>(PreviewProperty);

    public PagePreviewModel? Preview
    {
        get => GetValue(PreviewProperty);
        set => SetValue(PreviewProperty, value);
    }

    public override void Render(DrawingContext dc)
    {
        var p = Preview;
        if (p is null || p.Width <= 0 || p.Height <= 0 || Bounds.Width < 2 || Bounds.Height < 2) return;
        double scale = Math.Min(Bounds.Width / p.Width, Bounds.Height / p.Height);
        double ox = (Bounds.Width - p.Width * scale) / 2, oy = (Bounds.Height - p.Height * scale) / 2;
        var pageRect = new Rect(ox, oy, p.Width * scale, p.Height * scale);
        dc.FillRectangle(Brushes.White, pageRect);
        using (dc.PushClip(pageRect))
        using (dc.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(ox, oy)))
        {
            var page = new Rect(0, 0, p.Width, p.Height);
            if (p.PdfBitmap() is { } pdf) dc.DrawImage(pdf, page);
            else if (p.PdfProblem is not null)
            {
                dc.DrawRectangle(ProblemFill, ProblemPen, page);
                dc.DrawLine(ProblemPen, page.TopLeft, page.BottomRight);
            }
            foreach (var (img, bmp) in p.ImageBitmaps())
            {
                using (dc.PushTransform(Rotation(img.Rotation, img.Box)))
                {
                    if (bmp is not null) dc.DrawImage(bmp, img.Box);
                    else dc.FillRectangle(Brushes.LightGray, img.Box);
                }
            }
            foreach (var t in p.Texts)
            {
                using (dc.PushTransform(Rotation(t.Rotation, t.Box)))
                using (dc.PushClip(t.Box))
                {
                    if (t.Opaque) dc.FillRectangle(Brushes.White, t.Box);
                    if (t.Text.Length == 0) continue;
                    var ft = new FormattedText(t.Text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                        new Typeface(Font), t.FontSize, new SolidColorBrush(t.Color))
                    {
                        MaxTextWidth = Math.Max(1, t.Box.Width - 8),
                        MaxTextHeight = Math.Max(1, t.Box.Height - 5),
                        Trimming = TextTrimming.CharacterEllipsis,
                    };
                    dc.DrawText(ft, new Point(t.Box.X + 4, t.Box.Y + 2));
                }
            }
            foreach (var s in p.Strokes)
            {
                var pen = new Pen(new SolidColorBrush(s.Color), s.Thickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
                if (s.Points.Length == 1)
                {
                    dc.DrawEllipse(pen.Brush, null, s.Points[0], s.Thickness / 2, s.Thickness / 2);
                    continue;
                }
                var g = new StreamGeometry();
                using (var ctx = g.Open())
                {
                    ctx.BeginFigure(s.Points[0], false);
                    for (int i = 1; i < s.Points.Length; i++) ctx.LineTo(s.Points[i]);
                    ctx.EndFigure(false);
                }
                dc.DrawGeometry(null, pen, g);
            }
        }
        dc.DrawRectangle(null, PageBorder, pageRect);
    }

    private static Matrix Rotation(double degrees, Rect box)
    {
        if (degrees == 0) return Matrix.Identity;
        var c = box.Center;
        return Matrix.CreateTranslation(-c.X, -c.Y) * Matrix.CreateRotation(degrees * Math.PI / 180) * Matrix.CreateTranslation(c.X, c.Y);
    }
}
