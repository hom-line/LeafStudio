// fix-tests (user 2026-12-27, _handoff/FIX_TESTS_SPEC_zh_TW.md F7 A): T990
using System.Reflection;
using Avalonia.Controls;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Collection;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    /// <summary>T990 (F7 A): opening 頁首／頁尾 makes its preview once. Its six boxes each told of their text a moment after it opened,
    /// and every one made the same picture again in the background (seven in all, about 68 MB, beside the page: T77 went over
    /// 0.1 s). A real change still makes a new one; the same again after closing and opening it is made again.</summary>
    private static void T990HeaderFooterOnePreview()
    {
        string dir = NewDir("fix990"), shell = NewDir("fix990-shell");
        var engine = RealEngine();
        CollectionSources(dir, engine, pictures: 2, pdf: false);
        var (window, vm, _, page) = OpenCollection(engine, shell);
        try
        {
            var c = page.ViewModel;
            Wait(c.SetFolder(dir));
            c.Select(0);
            Pump(() => true);
            var panel = page.GetVisualDescendants().OfType<HeaderFooterPanel>().Single();
            var version = typeof(HeaderFooterPanel).GetField("_version", BindingFlags.NonPublic | BindingFlags.Instance)!;
            int Made() => (int)version.GetValue(panel)!;

            int before = Made();
            Wait(panel.Open());
            var settle = System.Diagnostics.Stopwatch.StartNew();
            Pump(() => settle.Elapsed.TotalSeconds > 0.5);          // the boxes tell of their text after this
            Wait(panel.Pending);
            Eq(1, Made() - before, "opening makes the preview once");
            True(Named<Image>(panel, HeaderFooterPanel.Names.Preview).Source is not null, "and shows it");

            Find<TextBox>(panel, HeaderFooterPanel.Names.TextPrefix + "top-left").Text = "葉 {fileName}";
            Pump(() => true);
            Wait(panel.Pending);
            Eq(2, Made() - before, "a real change makes a new one");
            Find<TextBox>(panel, HeaderFooterPanel.Names.TextPrefix + "top-left").Text = "葉 {fileName}";
            Pump(() => true);
            Eq(2, Made() - before, "the same text again: no new one");

            panel.Close();
            int closed = Made();
            Wait(panel.Open());
            settle.Restart();
            Pump(() => settle.Elapsed.TotalSeconds > 0.5);
            Wait(panel.Pending);
            Eq(1, Made() - closed, "opened again: made again, once");
            True(Named<Image>(panel, HeaderFooterPanel.Names.Preview).Source is not null, "and shown again");
        }
        finally { Close(window, vm); engine.Dispose(); }
    }
}
