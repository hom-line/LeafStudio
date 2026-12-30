using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI;

/// <summary>V1.0.0 (D1-D4 A, the user 2026-12-30): 設定 → 關於's 支持 Leaf Studio. The button only shows a confirm card with the
/// address; the browser opens only when the person presses 打開 there. Leaf sends nothing.</summary>
public sealed partial class ShellView
{
    public static class SupportNames
    {
        public const string Box = "AboutSupport", Button = "AboutSupportButton", Confirm = "AboutSupportConfirm",
            Text = "AboutSupportText", Go = "AboutSupportGo", Cancel = "AboutSupportCancel", Result = "AboutSupportResult";
    }

    private Action? _supportAsk;
    private Control? _supportBox;

    private Control SupportRow()
    {
        bool english = ShellText.EnglishBase(_vm.Language);
        var box = new StackPanel { Name = SupportNames.Box, Spacing = 6, Margin = new Avalonia.Thickness(0, 8, 0, 0) };
        box.Children.Add(new TextBlock { Text = _vm.T("about.support"), FontWeight = FontWeight.SemiBold });
        box.Children.Add(new TextBlock { Text = _vm.T("about.support.why"), TextWrapping = TextWrapping.Wrap, Opacity = 0.75, FontSize = LeafMetrics.Small });
        var open = new LeafButton(LeafButtonKind.Secondary, _vm.T("about.support.button"), prefs: _vm.Prefs, english: english)
        {
            Name = SupportNames.Button, HorizontalAlignment = HorizontalAlignment.Left,
        };
        var confirm = new Border
        {
            Name = SupportNames.Confirm, IsVisible = false, Padding = new Avalonia.Thickness(12), CornerRadius = new Avalonia.CornerRadius(8),
            BorderThickness = new Avalonia.Thickness(1), BorderBrush = new SolidColorBrush(Color.FromArgb(0x55, 0x80, 0x80, 0x80)),
        };
        var inner = new StackPanel { Spacing = 8 };
        inner.Children.Add(new TextBlock
        {
            Name = SupportNames.Text, TextWrapping = TextWrapping.Wrap,
            Text = string.Format(System.Globalization.CultureInfo.InvariantCulture, _vm.T("about.support.confirm"),
                string.Join("\n", AppInfo.DonateLinks.Select(l => l.Name + (english ? ": " : "：") + l.Url))),
        });
        // one 打開 per page (the user gave two links: Ko-fi and NOWPayments)
        var gos = AppInfo.DonateLinks.Select((l, i) => (Link: l, Button: new LeafButton(i == 0 ? LeafButtonKind.Primary : LeafButtonKind.Secondary,
            _vm.T("about.support.go") + " " + l.Name, prefs: _vm.Prefs, english: english) { Name = SupportNames.Go + i })).ToList();
        var cancel = new LeafButton(LeafButtonKind.Secondary, _vm.T("about.support.cancel"), prefs: _vm.Prefs, english: english) { Name = SupportNames.Cancel };
        var buttons = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var g in gos) { g.Button.Margin = new Avalonia.Thickness(0, 0, 8, 4); buttons.Children.Add(g.Button); }
        cancel.Margin = new Avalonia.Thickness(0, 0, 8, 4);
        buttons.Children.Add(cancel);
        inner.Children.Add(buttons);
        confirm.Child = inner;
        var result = new TextBlock { Name = SupportNames.Result, TextWrapping = TextWrapping.Wrap, FontSize = LeafMetrics.Small, IsVisible = false };

        void Ask()
        {
            result.IsVisible = false;
            confirm.IsVisible = true;
            open.IsEnabled = false;
            Dispatcher.UIThread.Post(() => gos[0].Button.Focus(), DispatcherPriority.Loaded);
        }
        void Close()
        {
            confirm.IsVisible = false;
            open.IsEnabled = true;
        }
        open.Click += (_, _) => Ask();
        cancel.Click += (_, _) => { Close(); open.Focus(); };
        foreach (var (link, button) in gos)
            button.Click += (_, _) =>
            {
                Close();
                bool opened = _vm.OpenWebPage(link.Url);
                result.Text = opened ? _vm.T("about.support.opened") : string.Format(System.Globalization.CultureInfo.InvariantCulture, _vm.T("about.support.failed"), link.Url);
                result.IsVisible = true;
            };
        box.Children.Add(open);
        box.Children.Add(confirm);
        box.Children.Add(result);
        _supportAsk = Ask;
        _supportBox = box;
        return box;
    }

    /// <summary>指令／Ctrl+K: 設定 with 支持 Leaf Studio's confirm card shown (nothing opens before 打開).</summary>
    private void ShowSupport()
    {
        _vm.Navigate(ShellViewModel.SettingsKey);
        Dispatcher.UIThread.Post(() =>
        {
            _supportAsk?.Invoke();
            ScrollTo(() => _supportBox);
        }, DispatcherPriority.Loaded);
    }
}
