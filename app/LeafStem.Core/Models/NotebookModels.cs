// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text.Json;

namespace LeafStem.Core.Models;

public enum NotebookCellKind
{
    Code,
    Markdown,
    Raw
}

public enum NotebookOutputKind
{
    Stream,
    ExecuteResult,
    DisplayData,
    Error
}

/// <summary>
/// Represents a single output item inside a Jupyter Notebook (.ipynb) code cell (nbformat v4).
/// </summary>
public sealed class NotebookCellOutput
{
    public NotebookOutputKind Kind { get; set; }
    public string StreamName { get; set; } = "stdout";
    public string Text { get; set; } = string.Empty;
    public string? ImagePngBase64 { get; set; }
    public int? ExecutionCount { get; set; }
    public string? ErrorName { get; set; }
    public string? ErrorValue { get; set; }
    public List<string> Traceback { get; set; } = new();

    /// <summary>
    /// Preserves any additional MIME types (e.g. text/html, application/json) for lossless round-trip serialization.
    /// </summary>
    public Dictionary<string, JsonElement>? ExtraMimeData { get; set; }

    /// <summary>
    /// Preserves raw output metadata JSON object for lossless round-trip serialization.
    /// </summary>
    public JsonElement? MetadataJson { get; set; }

    /// <summary>S6.79 (codex679 #10): an output of a kind Leaf does not know, written back exactly as it was read.</summary>
    public JsonElement? RawJson { get; set; }
}

/// <summary>
/// Represents a single cell (code, markdown, or raw) in an nbformat v4 Jupyter Notebook.
/// </summary>
public sealed class NotebookCell
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..8];
    public NotebookCellKind CellKind { get; set; } = NotebookCellKind.Code;
    public string Source { get; set; } = string.Empty;
    public int? ExecutionCount { get; set; }
    public List<NotebookCellOutput> Outputs { get; set; } = new();
    public JsonElement? MetadataJson { get; set; }

    /// <summary>S6.79 (codex679 #10): pictures a 說明 cell carries (attachments), written back as they were read.</summary>
    public JsonElement? AttachmentsJson { get; set; }
}

/// <summary>
/// Represents an entire nbformat v4 Jupyter Notebook (.ipynb) document.
/// </summary>
public sealed class NotebookDocument
{
    public int NbFormat { get; set; } = 4;
    public int NbFormatMinor { get; set; } = 5;
    public JsonElement? MetadataJson { get; set; }
    public List<NotebookCell> Cells { get; set; } = new();
}
