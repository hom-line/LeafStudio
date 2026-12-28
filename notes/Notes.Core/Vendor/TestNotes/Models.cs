using System.Text.Json.Serialization;

namespace TestNotes.DocumentCore;

/// <summary>Independent test_notes format. NOT a Samsung Notes format.</summary>
public sealed class NoteDocument
{
    public int SchemaVersion { get; set; } = 1;
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "新筆記";
    public DateTimeOffset ModifiedUtc { get; set; } = DateTimeOffset.UtcNow;
    public List<NotePage> Pages { get; set; } = new();
    /// <summary>D3-A: Optional document-owned explicit text-to-audio links.
    /// Missing/null in legacy .tnote means no links; no timestamps are inferred.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<TextAudioAnchor>? TextAudioAnchors { get; set; }
}

public sealed class NotePage
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Optional user-facing page name. Legacy .tnote files default to blank.</summary>
    public string Name { get; set; } = "";
    public double Width { get; set; } = 794;
    public double Height { get; set; } = 1123;
    public List<NoteLayer> Layers { get; set; } = new();
    /// <summary>R5-J: optional page-owned continuous plain text. Older .tnote files omit it.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FlowText { get; set; }

    /// <summary>ON-I1: independently designed page tags; absent in legacy .tnote.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Tags { get; set; }
    /// <summary>Optional original test_notes vector paper pattern. Null in legacy documents.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PageTemplateSettings? Template { get; set; }
    /// <summary>Optional PDF background asset for a page. Actual rendering requires a separately licensed backend.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PdfBackgroundReference? PdfBackground { get; set; }
}

public sealed class NoteLayer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "內容";
    public bool IsVisible { get; set; } = true;
    public bool IsLocked { get; set; }
    public List<NoteElement> Elements { get; set; } = new();
}

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(TextElement), "text")]
[JsonDerivedType(typeof(InkElement), "ink")]
[JsonDerivedType(typeof(ImageElement), "image")]
[JsonDerivedType(typeof(ShapeElement), "shape")]
[JsonDerivedType(typeof(PdfPageReferenceElement), "pdfPage")]
public abstract class NoteElement
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 100;
    public double Height { get; set; } = 100;
    /// <summary>Optional rotation for visual objects; older .tnote documents default to zero.</summary>
    public double RotationDegrees { get; set; }
    /// <summary>Optional source PDF identity for editable overlays; null for legacy and non-PDF pages.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PdfAnnotationReference? PdfAnnotation { get; set; }
}

public sealed class TextElement : NoteElement
{
    public string Text { get; set; } = "";
    public double FontSize { get; set; } = 14;
    public string Color { get; set; } = "#202124";
}

public sealed class InkElement : NoteElement
{
    /// <summary>Optional C1 ink-only group; null for legacy and ungrouped strokes.</summary>
    public Guid? GroupId { get; set; }
    public List<InkSample> Samples { get; set; } = new();
    /// <summary>ON-I1: locally recorded stroke order/timing, null for legacy ink. Not an audio track.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public InkReplayMetadata? Replay { get; set; }
    public double Thickness { get; set; } = 2;
    /// <summary>Optional V0.3 pen style. Legacy .tnote defaults to ballpoint.</summary>
    public string PenStyle { get; set; } = "ballpoint";
    /// <summary>Optional V0.3 opacity multiplier. Legacy .tnote defaults to 1.</summary>
    public double Opacity { get; set; } = 1.0;
    public string Color { get; set; } = "#1976D2";
    /// <summary>Optional fitted geometry label; empty for ordinary legacy freehand ink.</summary>
    public string GeometryKind { get; set; } = "";
    /// <summary>Optional non-destructive source samples for inspection, not an extra visible ink stroke.</summary>
    public List<InkSample>? OriginalSamples { get; set; }
}

public sealed class InkSample
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Pressure { get; set; } = 0.5;
}

public sealed class ImageElement : NoteElement
{
    /// <summary>Lowercase SHA-256 of the packaged image bytes.</summary>
    public string AssetId { get; set; } = "";
    public string MediaType { get; set; } = "image/png";
}

public sealed class ShapeElement : NoteElement
{
    public string Shape { get; set; } = "rectangle";
    public string StrokeColor { get; set; } = "#1976D2";
    public double StrokeWidth { get; set; } = 2;
}

public sealed class PdfPageReferenceElement : NoteElement
{
    /// <summary>Asset references only; no PDF rendering implemented here.</summary>
    public string AssetId { get; set; } = "";
    public int PageIndex { get; set; }
}

public sealed class LoadedNote
{
    public required NoteDocument Document { get; init; }
    public required IReadOnlyDictionary<string, byte[]> Assets { get; init; }
}
