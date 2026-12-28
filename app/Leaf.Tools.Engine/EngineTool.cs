using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using DuplexScanPDF.Notes.Engine;
using Leaf.Contracts;
using Leaf.Tools;
using SkiaSharp;

namespace Leaf.Tools.Engine;

/// <summary>The read-only, locked engine adapter. Each call owns its engine process and session.</summary>
public sealed class EngineTool(string? workerPath, string? lockPath, string sessionBase) : IToolAdapter
{
    public static EngineTool Locate(string sessionBase)
    {
        string? worker = Environment.GetEnvironmentVariable("DSP" + "_ENGINE_WORKER");
        string? lockFile = Environment.GetEnvironmentVariable("DSP" + "_ENGINE_LOCK");
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null && (worker is null || lockFile is null); d = d.Parent)
        {
            string candidate = Path.Combine(d.FullName, "engine", "engine.lock.json");
            if (!File.Exists(candidate)) continue;
            lockFile ??= candidate;
            worker ??= Path.Combine(d.FullName, "engine", "bin", EngineLock.WorkerExe);
        }
        return new EngineTool(worker, lockFile, sessionBase);
    }

    public static Result<ToolManifest> Register(ToolCatalog catalog, EngineTool tool) =>
        catalog.Register(DspEngineTool.Manifest, tool);

    public ToolOutcome Run(ToolRun run)
    {
        if (workerPath is null || lockPath is null || !File.Exists(workerPath) || !File.Exists(lockPath))
            return ToolOutcome.Fail(LeafErrors.ToolUnavailable, "engine_not_found");
        var check = EngineLock.Check(workerPath, lockPath);
        if (!check.Verified) return ToolOutcome.Fail(LeafErrors.ToolUnavailable, check.Code.ToLowerInvariant());

        string operation = (string?)run.Parameters["operation"] ?? "";
        if (operation is not ("inspect" or "text" or "render"))
            return ToolOutcome.Fail(LeafErrors.ToolInputInvalid, "operation");
        int page = (int?)run.Parameters["page"] ?? 0;
        int width = (int?)run.Parameters["width"] ?? 1200;
        if (operation == "render" && (page < 1 || width is < 100 or > 2000))
            return ToolOutcome.Fail(LeafErrors.ToolInputInvalid, page < 1 ? "page" : "width");

        var outputs = new List<ToolOutput>();
        var watch = Stopwatch.StartNew();
        ToolInputArtifact? current = null;
        try
        {
            run.Cancel.ThrowIfCancellationRequested();
            using var engine = new DspEngineWorker(workerPath, lockPath, sessionBase);
            foreach (var input in run.Artifacts)
            {
                current = input;
                run.Cancel.ThrowIfCancellationRequested();
                string id = input.Info.Id.Value.ToString("N")[..12];
                string path = Path.Combine(run.WorkFolder, "input-" + id + ".pdf");
                File.WriteAllBytes(path, input.Content);
                IPdfEngine reader = engine;
                PdfFacts facts = reader.Inspect(path);
                run.Cancel.ThrowIfCancellationRequested();
                if (operation == "render" && page > facts.Pages)
                    return ToolOutcome.Fail(LeafErrors.ToolInputInvalid, "page");
                ToolOutput output;
                if (operation == "inspect")
                {
                    byte[] data = JsonSerializer.SerializeToUtf8Bytes(new
                    {
                        pages = facts.Pages,
                        pageSizes = facts.PageSizes.Select(s => new { width = s.Width, height = s.Height, rotation = s.Rotation }),
                        encrypted = facts.Encrypted,
                        needsPassword = facts.NeedsPassword,
                        signed = facts.Signed,
                        sha256 = facts.Sha256,
                    });
                    output = new ToolOutput("inspect-" + id + ".json", "application/json", data);
                }
                else if (operation == "text")
                {
                    var content = new StringBuilder();
                    for (int i = 0; i < facts.Pages; i++)
                    {
                        run.Cancel.ThrowIfCancellationRequested();
                        if (i > 0) content.Append('\n');
                        content.Append("--- page ").Append(i + 1).Append(" ---\n");
                        content.Append(reader.PageText(path, i));
                        run.Cancel.ThrowIfCancellationRequested();
                    }
                    output = new ToolOutput("text-" + id + ".txt", "text/plain", Encoding.UTF8.GetBytes(content.ToString()));
                }
                else
                {
                    var size = facts.PageSizes[page - 1];
                    if (size.Width <= 0 || size.Height <= 0)
                        return ToolOutcome.Fail(LeafErrors.ToolFailed, "page_size");
                    int height = Math.Max(1, checked((int)Math.Round(width * size.Height / size.Width)));
                    var rendered = reader.Render(path, page - 1, width, height);
                    run.Cancel.ThrowIfCancellationRequested();
                    output = new ToolOutput("page" + page + "-" + id + ".png", "image/png", EncodePng(rendered));
                }
                outputs.Add(output);
                run.Log("engine " + operation + " pages " + facts.Pages + " elapsed_ms " + watch.ElapsedMilliseconds + " output_bytes " + output.Content.Length);
            }
            run.Cancel.ThrowIfCancellationRequested();
            return new ToolOutcome(outputs);
        }
        catch (OperationCanceledException)
        {
            return ToolOutcome.Fail(LeafErrors.ToolFailed, "cancelled");
        }
        catch (EngineException ex)
        {
            if (run.Cancel.IsCancellationRequested) return ToolOutcome.Fail(LeafErrors.ToolFailed, "cancelled");
            return ToolOutcome.Fail(string.Equals(ex.Code, "worker_timeout", StringComparison.OrdinalIgnoreCase) ? LeafErrors.ToolTimeout : LeafErrors.ToolFailed,
                ex.Code.ToLowerInvariant(), repro: current is null ? null :
                    "leaf.dsp-engine 0.9.2 " + operation + " on artifact " + current.Info.Id + " version " + current.Info.Version);
        }
    }

    private static byte[] EncodePng(RenderedPage rendered)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(rendered.Width, rendered.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
        for (int row = 0; row < rendered.Height; row++)
            Marshal.Copy(rendered.Bgra, row * rendered.Stride, IntPtr.Add(bitmap.GetPixels(), row * bitmap.RowBytes), rendered.Width * 4);
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return encoded.ToArray();
    }
}
