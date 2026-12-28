// From Leaf Stem v5.4.0 (3cade0c), S6.60.
// S6.79: a number that is null (a cell not run yet, as Jupyter writes it) is read as none, not as an error.
using System.Text;
using System.Text.Json;
using LeafStem.Core.Models;
using LeafStem.Core.Security;

namespace LeafStem.Engine.Notebook;

/// <summary>
/// Pure .NET <see cref="System.Text.Json"/> lossless nbformat v4 Jupyter Notebook (.ipynb) parser and serializer.
/// Supports <c>markdown</c>, <c>code</c>, and <c>raw</c> cells along with <c>stream</c>, <c>execute_result</c>,
/// <c>display_data</c> (including <c>image/png</c> Base64 and <c>text/plain</c>), and <c>error</c> traceback outputs.
/// </summary>
public sealed class NotebookDocumentService
{
    private readonly ReadOnlySourceGuard? _sourceGuard;

    public NotebookDocumentService(ReadOnlySourceGuard? sourceGuard = null)
    {
        _sourceGuard = sourceGuard;
    }

    public NotebookDocument LoadFromFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("Notebook file path is required.", nameof(filePath));
        }

        string fullPath = Path.GetFullPath(filePath);
        _sourceGuard?.RegisterProtectedSource(fullPath);
        string json = File.ReadAllText(fullPath, Encoding.UTF8);
        return Parse(json);
    }

    public NotebookDocument Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new NotebookDocument();
        }

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        var notebook = new NotebookDocument
        {
            NbFormat = root.TryGetProperty("nbformat", out var nf) && nf.ValueKind == JsonValueKind.Number && nf.TryGetInt32(out int nfv) ? nfv : 4,
            NbFormatMinor = root.TryGetProperty("nbformat_minor", out var nfm) && nfm.ValueKind == JsonValueKind.Number && nfm.TryGetInt32(out int nfmv) ? nfmv : 5,
            MetadataJson = root.TryGetProperty("metadata", out var meta) ? meta.Clone() : null
        };

        if (root.TryGetProperty("cells", out var cellsEl) && cellsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var cellEl in cellsEl.EnumerateArray())
            {
                notebook.Cells.Add(ParseCell(cellEl));
            }
        }

        return notebook;
    }

    public string Serialize(NotebookDocument notebook)
    {
        ArgumentNullException.ThrowIfNull(notebook);

        using var ms = new MemoryStream();
        // S6.79: as Jupyter writes it: one space, the letters as they are (not \uXXXX), a line end after the last brace
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true, IndentSize = 1, NewLine = "\n", Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            writer.WriteStartObject();

            writer.WritePropertyName("cells");
            writer.WriteStartArray();
            foreach (var cell in notebook.Cells)
            {
                WriteCell(writer, cell);
            }
            writer.WriteEndArray();

            writer.WritePropertyName("metadata");
            if (notebook.MetadataJson.HasValue && notebook.MetadataJson.Value.ValueKind == JsonValueKind.Object)
            {
                notebook.MetadataJson.Value.WriteTo(writer);
            }
            else
            {
                writer.WriteStartObject();
                writer.WriteStartObject("kernelspec");
                writer.WriteString("display_name", "Python 3");
                writer.WriteString("language", "python");
                writer.WriteString("name", "python3");
                writer.WriteEndObject();
                writer.WriteStartObject("language_info");
                writer.WriteString("name", "python");
                writer.WriteEndObject();
                writer.WriteEndObject();
            }

            writer.WriteNumber("nbformat", notebook.NbFormat > 0 ? notebook.NbFormat : 4);
            writer.WriteNumber("nbformat_minor", notebook.NbFormatMinor >= 0 ? notebook.NbFormatMinor : 5);

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(ms.ToArray()) + "\n";
    }

    private static NotebookCell ParseCell(JsonElement el)
    {
        string typeStr = el.TryGetProperty("cell_type", out var ct) ? ct.GetString() ?? "code" : "code";
        NotebookCellKind kind = typeStr.ToLowerInvariant() switch
        {
            "markdown" => NotebookCellKind.Markdown,
            "raw" => NotebookCellKind.Raw,
            _ => NotebookCellKind.Code
        };

        var cell = new NotebookCell
        {
            Id = el.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String
                ? idEl.GetString() ?? Guid.NewGuid().ToString("N")[..8]
                : Guid.NewGuid().ToString("N")[..8],
            CellKind = kind,
            Source = el.TryGetProperty("source", out var srcEl) ? ReadMultilineText(srcEl) : string.Empty,
            ExecutionCount = el.TryGetProperty("execution_count", out var ecEl) && ecEl.ValueKind == JsonValueKind.Number && ecEl.TryGetInt32(out int ec) ? ec : null,
            MetadataJson = el.TryGetProperty("metadata", out var metaEl) ? metaEl.Clone() : null,
            AttachmentsJson = el.TryGetProperty("attachments", out var attEl) && attEl.ValueKind == JsonValueKind.Object ? attEl.Clone() : null,
        };

        if (kind == NotebookCellKind.Code &&
            el.TryGetProperty("outputs", out var outputsEl) &&
            outputsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var outEl in outputsEl.EnumerateArray())
            {
                cell.Outputs.Add(ParseOutput(outEl));
            }
        }

        return cell;
    }

    private static NotebookCellOutput ParseOutput(JsonElement el)
    {
        string outType = el.TryGetProperty("output_type", out var ot) ? ot.GetString() ?? "stream" : "stream";
        var output = new NotebookCellOutput
        {
            MetadataJson = el.TryGetProperty("metadata", out var m) ? m.Clone() : null
        };

        switch (outType)
        {
            case "stream":
                output.Kind = NotebookOutputKind.Stream;
                output.StreamName = el.TryGetProperty("name", out var nm) ? nm.GetString() ?? "stdout" : "stdout";
                output.Text = el.TryGetProperty("text", out var txt) ? ReadMultilineText(txt) : string.Empty;
                break;

            case "execute_result":
            case "display_data":
                output.Kind = outType == "execute_result" ? NotebookOutputKind.ExecuteResult : NotebookOutputKind.DisplayData;
                if (el.TryGetProperty("execution_count", out var ec) && ec.ValueKind == JsonValueKind.Number && ec.TryGetInt32(out int ecv))
                {
                    output.ExecutionCount = ecv;
                }

                if (el.TryGetProperty("data", out var dataEl) && dataEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var prop in dataEl.EnumerateObject())
                    {
                        if (string.Equals(prop.Name, "text/plain", StringComparison.OrdinalIgnoreCase))
                        {
                            output.Text = ReadMultilineText(prop.Value);
                        }
                        else if (string.Equals(prop.Name, "image/png", StringComparison.OrdinalIgnoreCase))
                        {
                            output.ImagePngBase64 = ReadMultilineText(prop.Value).Replace("\r", string.Empty).Replace("\n", string.Empty).Trim();
                        }
                        else
                        {
                            output.ExtraMimeData ??= new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
                            output.ExtraMimeData[prop.Name] = prop.Value.Clone();
                        }
                    }
                }
                break;

            case "error":
                output.Kind = NotebookOutputKind.Error;
                output.ErrorName = el.TryGetProperty("ename", out var en) ? en.GetString() : "Error";
                output.ErrorValue = el.TryGetProperty("evalue", out var ev) ? ev.GetString() : string.Empty;
                if (el.TryGetProperty("traceback", out var tb) && tb.ValueKind == JsonValueKind.Array)
                {
                    foreach (var line in tb.EnumerateArray())
                    {
                        output.Traceback.Add(line.GetString() ?? string.Empty);
                    }
                }
                output.Text = output.Traceback.Count > 0
                    ? string.Join("\n", output.Traceback)
                    : $"{output.ErrorName}: {output.ErrorValue}";
                break;

            default:          // S6.79 (codex679 #10): kept as it is, not made into text
                output.Kind = NotebookOutputKind.DisplayData;
                output.RawJson = el.Clone();
                break;
        }

        return output;
    }

    private static void WriteCell(Utf8JsonWriter writer, NotebookCell cell)
    {
        writer.WriteStartObject();
        writer.WriteString("cell_type", cell.CellKind switch
        {
            NotebookCellKind.Markdown => "markdown",
            NotebookCellKind.Raw => "raw",
            _ => "code"
        });

        if (cell.CellKind == NotebookCellKind.Code)
        {
            if (cell.ExecutionCount.HasValue)
            {
                writer.WriteNumber("execution_count", cell.ExecutionCount.Value);
            }
            else
            {
                writer.WriteNull("execution_count");
            }
        }

        if (!string.IsNullOrWhiteSpace(cell.Id))
        {
            writer.WriteString("id", cell.Id);
        }

        writer.WritePropertyName("metadata");
        if (cell.MetadataJson.HasValue && cell.MetadataJson.Value.ValueKind == JsonValueKind.Object)
        {
            cell.MetadataJson.Value.WriteTo(writer);
        }
        else
        {
            writer.WriteStartObject();
            writer.WriteEndObject();
        }

        if (cell.AttachmentsJson is { ValueKind: JsonValueKind.Object } attachments && cell.CellKind != NotebookCellKind.Code)
        {
            writer.WritePropertyName("attachments");
            attachments.WriteTo(writer);
        }

        if (cell.CellKind == NotebookCellKind.Code)
        {
            writer.WritePropertyName("outputs");
            writer.WriteStartArray();
            foreach (var output in cell.Outputs)
            {
                WriteOutput(writer, output);
            }
            writer.WriteEndArray();
        }

        writer.WritePropertyName("source");
        WriteMultilineArray(writer, cell.Source);

        writer.WriteEndObject();
    }

    private static void WriteOutput(Utf8JsonWriter writer, NotebookCellOutput output)
    {
        if (output.RawJson is { ValueKind: JsonValueKind.Object } raw)
        {
            raw.WriteTo(writer);
            return;
        }
        writer.WriteStartObject();
        switch (output.Kind)
        {
            case NotebookOutputKind.Stream:
                writer.WriteString("name", string.IsNullOrWhiteSpace(output.StreamName) ? "stdout" : output.StreamName);
                writer.WriteString("output_type", "stream");
                writer.WritePropertyName("text");
                WriteMultilineArray(writer, output.Text);
                break;

            case NotebookOutputKind.ExecuteResult:
            case NotebookOutputKind.DisplayData:
                writer.WriteString("output_type", output.Kind == NotebookOutputKind.ExecuteResult ? "execute_result" : "display_data");
                if (output.Kind == NotebookOutputKind.ExecuteResult)
                {
                    if (output.ExecutionCount.HasValue) writer.WriteNumber("execution_count", output.ExecutionCount.Value);
                    else writer.WriteNull("execution_count");
                }

                writer.WritePropertyName("data");
                writer.WriteStartObject();
                if (!string.IsNullOrEmpty(output.ImagePngBase64))
                {
                    writer.WriteString("image/png", output.ImagePngBase64);
                }
                if (!string.IsNullOrEmpty(output.Text))
                {
                    writer.WritePropertyName("text/plain");
                    WriteMultilineArray(writer, output.Text);
                }
                if (output.ExtraMimeData is not null)
                {
                    foreach (var kv in output.ExtraMimeData)
                    {
                        writer.WritePropertyName(kv.Key);
                        kv.Value.WriteTo(writer);
                    }
                }
                writer.WriteEndObject();

                writer.WritePropertyName("metadata");
                if (output.MetadataJson.HasValue && output.MetadataJson.Value.ValueKind == JsonValueKind.Object)
                {
                    output.MetadataJson.Value.WriteTo(writer);
                }
                else
                {
                    writer.WriteStartObject();
                    writer.WriteEndObject();
                }
                break;

            case NotebookOutputKind.Error:
                writer.WriteString("ename", output.ErrorName ?? "Error");
                writer.WriteString("evalue", output.ErrorValue ?? string.Empty);
                writer.WriteString("output_type", "error");
                writer.WritePropertyName("traceback");
                writer.WriteStartArray();
                foreach (string line in output.Traceback)
                {
                    writer.WriteStringValue(line);
                }
                writer.WriteEndArray();
                break;
        }
        writer.WriteEndObject();
    }

    private static string ReadMultilineText(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.String)
        {
            return (el.GetString() ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        }

        if (el.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    sb.Append(item.GetString());
                }
            }
            return sb.ToString().Replace("\r\n", "\n", StringComparison.Ordinal);
        }

        return string.Empty;
    }

    private static void WriteMultilineArray(Utf8JsonWriter writer, string text)
    {
        writer.WriteStartArray();
        if (!string.IsNullOrEmpty(text))
        {
            string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
            string[] lines = normalized.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string line = (i < lines.Length - 1) ? lines[i] + "\n" : lines[i];
                if (i == lines.Length - 1 && line.Length == 0) continue;
                writer.WriteStringValue(line);
            }
        }
        writer.WriteEndArray();
    }
}
