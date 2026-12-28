using Avalonia.Controls;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Restore;

/// <summary>The box, light, retouch and output steps of the restore flow.</summary>
internal static class RestoreRail
{
    public static ActionRail Create(RestoreViewModel vm, Func<string, string> text, UiPrefs? prefs,
        LightModeIcon lightIcon, Control boxes, Control light, Control? textOptions, Control format, Func<RestoreOutput> output)
    {
        string FormatKey() => output() switch
        {
            RestoreOutput.Jpeg => "jpeg",
            RestoreOutput.PdfAll => "pdf",
            RestoreOutput.PdfEach => "pdfeach",
            _ => "png",
        };
        string BoxesStatus() => vm.SelectedSource is { } source && source.Docs.Count > 0
            ? string.Format(text("restore.r4.boxes"), source.Docs.Count)
            : text("restore.r4.boxes.none");
        List<RailSegment> segments =
        [
            new RailSegment("boxes", text("restore.r4.seg.boxes"),
                new LeafIcon { Name = RestorePage.Names.BoxesIcon, Glyph = "frame", Width = 24, Height = 24 },
                BoxesStatus, boxes),
            new RailSegment("light", text("restore.r4.seg.light"), lightIcon,
                () => text("restore.light." + LightModeIcon.Key(vm.SelectedDoc?.Light ?? vm.DefaultLight)), light),
            new RailSegment("retouch", text("restore.retouch.segment"),
                new LeafIcon { Name = RestorePage.Names.RetouchIcon, Glyph = "eraser", Width = 24, Height = 24 },
                () => string.Format(text("restore.retouch.segmentCount"), vm.SelectedDoc?.Retouch.Pending.Count ?? 0),
                new Border { Width = 1, Height = 1 }),
        ];
        if (textOptions is not null)
            segments.Add(new RailSegment("text", text("restore.ocr.segment"),
                new LeafIcon { Glyph = "text", Width = 24, Height = 24 }, () => text("restore.ocr.segment"), textOptions));
        segments.Add(new RailSegment("format", text("restore.r4.seg.format"),
            new LeafIcon { Name = RestorePage.Names.FormatIcon, Glyph = "format", Width = 24, Height = 24 },
            () => text("restore.r4.format." + FormatKey()), format));
        return new ActionRail(segments, prefs, text("restore.r4.rail")) { Name = RestorePage.Names.Rail, CompactWhenOpen = true };
    }
}
