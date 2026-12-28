// S4.10 R2 tests (_handoff/S4_10_R2_EDIT_SPEC_zh_TW.md 5): T70 the Leaf frame of ③'s floating panels. T57, T69 and
// T71 (the picker, the flow layout, speed) are in Program.R2Layout.cs. Headless and automated: at most
// AUTOMATED_PASS_ONLY (CLAUDE.md section 2).
using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Edit;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    /// <summary>T70: the four PDF tools, sign, signature list, trusted roots (real engine) and the text dialog, opened
    /// from ③'s own menu: each sits in a Leaf frame (card colour, radius 28, a title, a close icon with name, tooltip
    /// and a 40 px target); only one is open at a time; Esc inside closes it, and so does a real click on the close
    /// icon; opening fades in within 0.2 s with interface animation on and at once with it off; light and dark pass the
    /// T67 contrast sweep.</summary>
    private static void T70PanelFrames()
    {
        int swept = 0;
        var failures = new List<string>();
        foreach (string theme in new[] { ShellSettings.ThemeLight, ShellSettings.ThemeDark })
        {
            string dir = NewDir("frames70-" + theme);
            var engine = RealEngine();
            var (window, vm, page, tools, panel, pdf) = OpenPdfTools(engine, dir, "s43b-plain.pdf");
            try
            {
                bool animate = theme == ShellSettings.ThemeLight;
                vm.Prefs.Animations = animate ? ShellSettings.AnimationsOn : ShellSettings.AnimationsOff;
                vm.Prefs.Theme = theme;
                Pump(() => true);
                var sign = page.GetVisualDescendants().OfType<SignPanel>().Single();
                var list = page.GetVisualDescendants().OfType<SignatureListPanel>().Single();
                var roots = page.GetVisualDescendants().OfType<TrustRootsPanel>().Single();
                var dialog = page.TextDialogFrame;
                Control[] overlays = [panel, sign, list, roots, dialog];
                int Open() => overlays.Count(o => o.IsVisible);
                var card = ResourceColor((Control)window.Content!, LeafColors.Key("Card"));

                void Check(Control host, LeafFrame frame, string name, Func<bool> isOpen, string closeName)
                {
                    True(isOpen(), name + " open");
                    Eq(1, Open(), name + ": one panel open");
                    if (animate)
                    {
                        var sw = Stopwatch.StartNew();
                        Pump(() => !frame.TimerRunning, 5);
                        True(sw.Elapsed.TotalSeconds <= LeafFrame.OpenSeconds + 0.15, $"{name} faded in within 0.2 s (plus pump slack)");
                    }
                    else True(!frame.TimerRunning, name + ": no fade with animation off");
                    Pump(() => true);
                    True(frame.Opacity == 1, name + " fully shown");
                    Eq(LeafMetrics.PanelRadius, frame.CornerRadius.TopLeft, name + " radius 28");
                    Eq(card, (frame.Background as ISolidColorBrush)?.Color, name + " card colour");
                    var close = frame.CloseButton;
                    Eq(closeName, close.Name, name + " close icon name");
                    True(!string.IsNullOrWhiteSpace(AutomationProperties.GetName(close)) && ToolTip.GetTip(close) is string { Length: > 0 }, name + " close icon named, with tooltip");
                    True(close.Bounds.Width >= 40 && close.Bounds.Height >= 40, $"{name} close icon 40 px ({close.Bounds})");
                    True(frame.GetVisualDescendants().OfType<TextBlock>().Any(t => t.FontWeight == FontWeight.SemiBold && !string.IsNullOrWhiteSpace(t.Text)), name + " has a title");
                    failures.AddRange(ContrastFailures(frame, $"{theme}/{name}", out int n, out _));
                    swept += n;
                }

                void ByMenu(string tool)
                {
                    PdfToolsItem(page, tool).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    Pump(() => true);
                }

                // the four PDF tools: by the menu; Esc closes the first, the close icon the second
                foreach (string tool in PdfToolsViewModel.ToolKeys)
                {
                    ByMenu(tool);
                    Pump(() => panel.Tool == tool && panel.IsVisible, 20);
                    Wait(panel.Pending);
                    Check(panel, panel.Frame, "pdftools-" + tool, () => panel.IsVisible, PdfToolsPanel.Names.CloseIcon);
                }
                panel.Frame.CloseButton.Focus(NavigationMethod.Tab);
                Press(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
                True(!panel.IsVisible && panel.Tool is null, "Esc closes the PDF tools panel");

                ByMenu(PdfToolsViewModel.Sign);
                Pump(() => sign.IsVisible, 20);
                Wait(sign.Pending);
                Check(sign, sign.Frame, "sign", () => sign.IsVisible, SignPanel.Names.CloseIcon);
                MouseClick(window, sign.Frame.CloseButton);
                True(!sign.IsVisible, "the close icon closes the sign panel");

                ByMenu(PdfToolsViewModel.SignatureList);
                Pump(() => list.IsVisible, 20);
                Wait(list.Pending);
                Check(list, list.Frame, "signature-list", () => list.IsVisible, SignatureListPanel.Names.CloseIcon);
                ByMenu(PdfToolsViewModel.TrustRoots);
                Pump(() => roots.IsVisible, 20);
                Wait(roots.Pending);
                True(!list.IsVisible, "opening another closes the list");
                Check(roots, roots.Frame, "trust-roots", () => roots.IsVisible, TrustRootsPanel.Names.CloseIcon);
                roots.Frame.CloseButton.Focus(NavigationMethod.Tab);
                Press(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
                True(!roots.IsVisible, "Esc closes trusted roots");

                ByMenu("review");
                Pump(() => panel.IsVisible, 20);
                Wait(panel.Pending);
                page.OpenTextDialog(null);
                Pump(() => true);
                True(!panel.IsVisible, "the text dialog closes the open panel");
                Check(dialog, dialog, "text-dialog", () => dialog.IsVisible, EditPage.Names.TextCloseIcon);
                page.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible && t.AcceptsReturn).Focus();
                Press(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
                True(!dialog.IsVisible && page.TextDialog is null, "Esc closes the text dialog");
                ByMenu("review");
                Pump(() => panel.IsVisible, 20);
                Wait(panel.Pending);
                page.OpenTextDialog(null);
                Pump(() => true);
                ByMenu("form");
                Pump(() => panel.IsVisible, 20);
                Wait(panel.Pending);
                True(!dialog.IsVisible, "a panel closes the text dialog");
                Eq(1, Open(), "one open at the end");
            }
            finally { vm.Prefs.Theme = ShellSettings.ThemeSystem; Close(window, vm); engine.Dispose(); }
        }
        Measurements["t70_texts_checked"] = swept;
        Measurements["t70_contrast_failures"] = failures.Count;
        foreach (string f in failures.Take(20)) Console.WriteLine("  contrast: " + f);
        True(swept > 100, $"{swept} texts and icons checked");
        True(failures.Count == 0, $"contrast failures: {failures.Count} (first: {failures.FirstOrDefault()})");
    }
}
