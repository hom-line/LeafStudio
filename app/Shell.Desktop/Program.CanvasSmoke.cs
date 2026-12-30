using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Projects;

namespace DuplexScanPDF.Shell.Desktop;

internal static partial class Program
{
    /// <summary>VW2a (spec _handoff/VW2_CANVAS_CARDS_SPEC_zh_TW.md 5: the real-window smoke VW1 left out): in the real window, with a
    /// data folder of the run's own (DSP_SHELL_DATA), it makes a workspace, a project and adds <paramref name="folder"/>, turns
    /// 專案畫布 on, opens the 畫布 tab and waits for the cards, then 全部顯示, zooms in, pans, 縮略圖, 全部顯示, 導圖, searches and goes
    /// to what was found, 0.4 s apart. A timer on the UI thread records the longest gap (CLAUDE.md rule 6) and after which step.
    /// It only reads the folder.</summary>
    private static int SmokeCanvas(AppBuilder builder, double seconds, string resultPath, string folder)
    {
        var started = Stopwatch.StartNew();
        double maxGap = 0, last = -1, cardsAt = -1, doneAt = -1;
        int ticks = 0, cards = -1, gridCards = -1, hits = -1, pictures = -1;
        var steps = new List<string>();
        string error = "", gapAfter = "start";
        bool begun = false;

        async Task Tour()
        {
            var vm = ShellApp.Shell!;
            async Task Until(Func<bool> ready, double limit, string what)
            {
                var t = Stopwatch.StartNew();
                while (!ready())
                {
                    if (t.Elapsed.TotalSeconds > limit) throw new TimeoutException(what);
                    await Task.Delay(50);
                }
            }
            async Task Step(string name, Action act)
            {
                steps.Add(name);
                act();
                await Task.Delay(400);
            }
            vm.Prefs.CanvasPreview = true;
            vm.Navigate(ShellViewModel.ProjectsKey);
            await Until(() => vm.Projects is { Busy: false }, 30, "the projects page");
            var p = vm.Projects!;
            await p.CreateWorkspace("W");
            await Until(() => p.Rows.Any(r => r.Project is null && r.Workspace.Name == "W"), 20, "the workspace");
            await p.Select(p.Rows.First(r => r.Project is null && r.Workspace.Name == "W"));
            await p.CreateProject("P", sub: false);
            await Until(() => p.Project?.Name == "P" && !p.Busy, 20, "the project");
            await p.AddFolder(folder);
            await Until(() => p.Content?.Roots.Count == 1 && !p.Busy, 30, "the folder");
            steps.Add("canvas tab");
            p.SetTab(ProjectsViewModel.CanvasTab);
            await Until(() => p.Canvas is not null && !p.CanvasBuilding && !p.CanvasSorting, 60, "the cards");
            cardsAt = started.Elapsed.TotalSeconds;
            cards = p.Canvas!.Cards.Count;
            var window = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            var surface = window?.GetVisualDescendants().OfType<ProjectCanvasSurface>().FirstOrDefault() ?? throw new InvalidOperationException("no canvas on screen");
            await Task.Delay(400);
            await Step("fit", surface.FitAll);
            await Step("zoom in", () => surface.ZoomBy(12, new Point(surface.Bounds.Width / 2, surface.Bounds.Height / 2)));
            await Step("pan", () => surface.PanBy(-400, -250));
            await Step("zoom out", () => surface.ZoomBy(1 / 6.0));
            await Step("thumbnails", () => p.SetCanvasGrid(true));
            await Until(() => p.Canvas?.Grid == true, 20, "縮略圖");
            gridCards = p.Canvas!.Cards.Count;
            await Step("fit thumbnails", surface.FitAll);
            await Step("zoom thumbnails", () => surface.ZoomBy(10, new Point(surface.Bounds.Width / 2, surface.Bounds.Height / 2)));
            await Task.Delay(600);
            pictures = p.CanvasPicturesAsked;
            await Step("tree", () => p.SetCanvasGrid(false));
            steps.Add("search");
            p.OpenCanvasFind();
            await p.FindInCanvas("0500");
            await Until(() => !p.CanvasFinding, 20, "the search");
            hits = p.CanvasHits.Count;
            steps.Add("go to");
            await p.NextCanvasHit();
            await Task.Delay(600);
            await Step("close search", p.CloseCanvasFind);
            doneAt = started.Elapsed.TotalSeconds;
        }

        builder.AfterSetup(_ =>
        {
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Background, (_, _) =>
            {
                double now = started.Elapsed.TotalSeconds;
                if (last >= 0 && now - last > maxGap)
                {
                    maxGap = now - last;
                    gapAfter = steps.Count > 0 ? steps[^1] : "start";
                }
                last = now;
                ticks++;
                if (!begun && ShellApp.Shell is not null && now > 1.0)
                {
                    begun = true;
                    Dispatcher.UIThread.Post(async () =>
                    {
                        try { await Tour(); }
                        catch (Exception ex) { error = ex.GetType().Name + ": " + ex.Message; doneAt = started.Elapsed.TotalSeconds; }
                    });
                }
                bool finished = now > seconds || doneAt >= 0 && now > doneAt + 0.5;
                if (finished && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d) d.Shutdown();
            });
            timer.Start();
        });
        int code = builder.StartWithClassicDesktopLifetime([]);
        File.WriteAllText(resultPath, System.Text.Json.JsonSerializer.Serialize(new
        {
            scenario = "project-canvas",
            ok = error.Length == 0 && doneAt >= 0 && cards > 0 && hits > 0,
            error,
            max_ui_gap_s = Math.Round(maxGap, 3),
            max_ui_gap_after = gapAfter,
            ticks,
            seconds,
            steps,
            cards,
            grid_cards = gridCards,
            hits,
            pictures_asked = pictures,
            cards_s = Math.Round(cardsAt, 3),
            done_s = Math.Round(doneAt, 3),
        }));
        return code;
    }
}
