using System.Text.Json.Nodes;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Collection;

/// <summary>2026-11-17 (S4.1 follow-up): how the built plan is written.
/// 1. The engine's pdf-build fails (SAVE_FAILED) when one plan carries roughly 250 MB of raw pixels
///    (60 PNG pages of 1000×1400; 50 still work; not the 512 MB job limit, 1024 MB fails the same).
///    A plan with more than <see cref="RawBudget"/> bytes of raw pixels is therefore built in parts of at most that
///    much, each into a temporary PDF, and the parts are put together by one more pdf-build that only imports pages.
///    Smaller plans (all the compared scenarios) are built in one go as before.
/// 2. The result goes to a temporary file next to <c>output</c> first, so a cancel that arrives while the engine is
///    writing still leaves nothing behind: the finished file is removed instead of being renamed to <c>output</c>.</summary>
public sealed partial class CollectionExporter
{
    /// <summary>Raw (bgr / bgra) bytes one pdf-build may carry.</summary>
    internal static long RawBudget { get; set; } = 96L * 1024 * 1024;

    private PdfBuildResult Write(PdfPlan plan, string output, CancellationToken cancel)
    {
        string target = Path.GetFullPath(output);
        if (File.Exists(target)) throw new EngineException("DESTINATION_EXISTS", Path.GetFileName(target));
        string temp = Path.Combine(Path.GetDirectoryName(target)!, "." + Path.GetFileNameWithoutExtension(target) + "." + Guid.NewGuid().ToString("N")[..8] + ".part.pdf");
        string? partsDir = null;
        try
        {
            var parts = Split(plan);
            PdfBuildResult result;
            if (parts.Count == 1)
            {
                result = Builder.Engine.BuildPlan(plan, temp);
            }
            else
            {
                partsDir = Path.Combine(Path.GetTempPath(), "DuplexScanPDF-parts-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(partsDir);
                var joinItems = new List<PdfPlanItem>();
                var joinPages = new JsonArray();
                for (int p = 0; p < parts.Count; p++)
                {
                    cancel.ThrowIfCancellationRequested();
                    string partPath = Path.Combine(partsDir, $"part{p + 1}.pdf");
                    var built = Builder.Engine.BuildPlan(parts[p], partPath);
                    joinItems.Add(new PdfPlanItem("pdf", Path: partPath));
                    for (int q = 0; q < built.Pages; q++) joinPages.Add(new JsonObject { ["Item"] = p, ["Page"] = q });
                }
                cancel.ThrowIfCancellationRequested();
                result = Builder.Engine.BuildPlan(new PdfPlan(joinItems, joinPages), temp);
            }
            cancel.ThrowIfCancellationRequested();
            try { File.Move(temp, target, overwrite: false); }
            catch (IOException) when (File.Exists(target)) { throw new EngineException("DESTINATION_EXISTS", Path.GetFileName(target)); }
            return result;
        }
        finally
        {
            if (File.Exists(temp)) try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            if (partsDir is not null) try { Directory.Delete(partsDir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>The plan itself when its raw pixels fit <see cref="RawBudget"/>; otherwise runs of consecutive pages,
    /// each with only the items its pages (and their image operations) use, renumbered, and at most
    /// <see cref="RawBudget"/> raw bytes unless a single page alone needs more.</summary>
    internal static List<PdfPlan> Split(PdfPlan plan)
    {
        static bool IsRaw(PdfPlanItem item) => item.Data is not null && item.Kind is "bgr" or "bgra";
        long total = plan.Items.Where(IsRaw).Sum(i => (long)i.Data!.Length);
        if (total <= RawBudget || plan.Pages.Count < 2) return [plan];

        var parts = new List<PdfPlan>();
        var items = new List<PdfPlanItem>();
        var map = new Dictionary<int, int>();
        var pages = new JsonArray();
        long raw = 0;
        foreach (var node in plan.Pages)
        {
            var page = (JsonObject)node!;
            var used = Used(page);
            long extra = used.Where(i => !map.ContainsKey(i) && IsRaw(plan.Items[i])).Sum(i => (long)plan.Items[i].Data!.Length);
            if (pages.Count > 0 && extra > 0 && raw + extra > RawBudget)
            {
                parts.Add(new PdfPlan(items, pages));
                items = []; map = []; pages = []; raw = 0;
                extra = used.Where(i => IsRaw(plan.Items[i])).Sum(i => (long)plan.Items[i].Data!.Length);
            }
            foreach (int i in used)
            {
                if (map.ContainsKey(i)) continue;
                map[i] = items.Count;
                items.Add(plan.Items[i]);
            }
            raw += extra;
            var copy = (JsonObject)page.DeepClone();
            Renumber(copy, map);
            if (copy["Ops"] is JsonArray ops)
                foreach (var op in ops)
                    if (op is JsonObject o) Renumber(o, map);
            pages.Add(copy);
        }
        if (pages.Count > 0) parts.Add(new PdfPlan(items, pages));
        return parts;
    }

    /// <summary>The item numbers a page uses: its own "Item" (a blank page has -1) and its operations' "Item".</summary>
    private static List<int> Used(JsonObject page)
    {
        var used = new List<int>();
        void Add(JsonObject o)
        {
            if (o["Item"] is JsonValue v && v.TryGetValue(out int i) && i >= 0 && !used.Contains(i)) used.Add(i);
        }
        Add(page);
        if (page["Ops"] is JsonArray ops)
            foreach (var op in ops)
                if (op is JsonObject o) Add(o);
        return used;
    }

    private static void Renumber(JsonObject o, Dictionary<int, int> map)
    {
        if (o["Item"] is JsonValue v && v.TryGetValue(out int i) && i >= 0) o["Item"] = map[i];
    }
}
