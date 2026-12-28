using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Collection;

public sealed partial class CollectionExporter
{
    public ExportResult Export(
        IReadOnlyList<PageItem> items,
        ExportOptions options,
        string output,
        Action<int, int>? progress = null,
        CancellationToken cancel = default) =>
        Export(items, [], options, output, progress, cancel);

    /// <summary>S4.2: export with the objects drawn on the pages (see <see cref="PlanBuilder"/>). Everything else as
    /// the S4.1 export: a new file only, nothing left behind on failure or cancel, nothing ever deleted.</summary>
    public ExportResult Export(
        IReadOnlyList<PageItem> items,
        IReadOnlyList<PageObject> objects,
        ExportOptions options,
        string output,
        Action<int, int>? progress = null,
        CancellationToken cancel = default)
    {
        if (items.Count == 0)
        {
            throw new CollectionException("NO_SOURCES");
        }

        cancel.ThrowIfCancellationRequested();

        // Check for signed PDF sources
        foreach (var item in items)
        {
            if (item.Kind == "pdf")
            {
                var facts = Builder.Engine.Inspect(item.Path);
                if (facts.Signed)
                {
                    throw new CollectionException("SOURCE_SIGNED", Path.GetFileName(item.Path));
                }
            }
        }

        // BuildPlan writes through a temporary file and removes it on failure, so there is nothing to clean up here.
        // (Deleting "output" after a failure could remove a file somebody else created in the meantime.)
        if (string.IsNullOrEmpty(options.FileName)) options = options with { FileName = Path.GetFileName(output) };
        var builtPlan = Builder.Build(items, objects, options, progress, cancel);
        cancel.ThrowIfCancellationRequested();
        var buildResult = Write(builtPlan.Plan, output, cancel);
        return new ExportResult(output, buildResult.Sha256, buildResult.Pages, builtPlan.Metrics);
    }
}
