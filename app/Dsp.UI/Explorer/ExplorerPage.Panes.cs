using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Records;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Shell.UI.Workspace;

namespace DuplexScanPDF.Shell.UI.Explorer;

/// <summary>S6.83h: 檢視選項 ▾ (H1 A), the 詳細資料窗格 with 計算大小 (H2, H12 A), the items' boxes (H3 A) and 複製路徑 in four
/// ways (H8 A).</summary>
public sealed partial class ExplorerPage
{
    // ------------------------------------------------------------------ 檢視選項 ▾ (H1 A)

    /// <summary>The five switches; the ones on have a tick.</summary>
    private List<Control> OptionItems()
    {
        var items = new List<Control>();
        foreach (string key in ExplorerOptionsStore.Keys)
        {
            bool on = key == "preview" ? _vm.PreviewOpen : key == "details" ? _vm.DetailsOpen : _vm.Options[key];
            var m = MenuLine("opt_" + key, "explorer.opt." + key, () => { _vm.SetOption(key, !on); return Task.CompletedTask; });
            m.ToggleType = MenuItemToggleType.CheckBox;
            m.IsChecked = on;
            items.Add(m);
        }
        return items;
    }

    // ------------------------------------------------------------------ 詳細資料窗格 (H2, H12 A)

    private TextBlock _detailsText = null!;
    private Image _detailsImage = null!;
    private ContentControl _detailsGlyph = null!;
    private LeafButton _countSize = null!, _countCancel = null!;
    private string? _detailsState;

    private Border DetailsPane()
    {
        var heading = RecordsUi.Label("", T("explorer.details"), LeafMetrics.Small);
        heading.FontWeight = FontWeight.SemiBold;
        _detailsGlyph = new ContentControl { HorizontalAlignment = HorizontalAlignment.Center };
        _detailsImage = new Image { Name = Names.DetailsImage, Stretch = Stretch.Uniform, MaxWidth = 236, MaxHeight = 180, HorizontalAlignment = HorizontalAlignment.Center, IsVisible = false };
        AutomationProperties.SetName(_detailsImage, T("explorer.details"));
        _detailsText = RecordsUi.Label(Names.DetailsText, "", LeafMetrics.Small, wrap: true);
        _countSize = Btn(Names.Action("count_size"), "explorer.details.count", LeafButtonKind.Secondary, () => _vm.CountSize());
        _countCancel = Btn(Names.Action("count_cancel"), "explorer.details.count_cancel", LeafButtonKind.Secondary, () => { _vm.CancelCount(); return Task.CompletedTask; });
        var body = new StackPanel { Spacing = 8, Children = { heading, _detailsGlyph, _detailsImage, _detailsText, _countSize, _countCancel } };
        var pane = Card(new ScrollViewer { Content = body, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }, padding: 10);
        pane.Name = Names.Details;
        pane.IsVisible = false;
        AutomationProperties.SetName(pane, T("explorer.details"));
        return pane;
    }

    private void ShowDetails()
    {
        if (!_vm.DetailsOpen)
        {
            _detailsState = null;
            return;
        }
        string state = string.Join("|", _vm.Selected.Select(s => s.FullPath + s.ModifiedUtc.Ticks + s.Length)) + "#" + _vm.Folder + "#" + _vm.Items.Count + "#" + _vm.SizeCounting
                       + "#" + _vm.PropertiesText + "#" + _vm.ShowExtensions;
        if (state == _detailsState) return;
        _detailsState = state;
        _detailsText.Text = _vm.PropertiesText ?? _vm.DetailsText;
        var item = _vm.Selected.Count == 1 ? _vm.Selected[0] : null;
        string glyph = item is not null ? ExplorerKinds.Glyph(item) : _vm.Selected.Count > 1 ? "duplicate" : "open";
        _detailsGlyph.Content = RecordsUi.Icon(glyph, 48);
        _detailsImage.Source = null;
        _detailsImage.IsVisible = false;
        if (item is not null && _vm.HasPreviews && Preview.PreviewService.KindOf(item.FullPath) is not null)
        {
            string at = state;          // VW0b (B3 A): the preview service
            _ = _vm.Picture(item, Preview.PreviewService.Thumb).ContinueWith(t =>
            {
                if (_detailsState != at || t.Result is null) return;
                _detailsImage.Source = t.Result;
                _detailsImage.IsVisible = true;
                _detailsGlyph.IsVisible = false;
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        else if (item is { Kind: ExplorerKind.Image or ExplorerKind.Pdf } && _thumbnails() is { } cache)
        {
            string at = state;
            _ = cache.Get(new PageItem("explorer:" + item.FullPath, item.Kind == ExplorerKind.Pdf ? "pdf" : "image", item.FullPath)).ContinueWith(t =>
            {
                if (_detailsState != at || t.Result is null) return;
                _detailsImage.Source = t.Result;
                _detailsImage.IsVisible = true;
                _detailsGlyph.IsVisible = false;
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }
        _detailsGlyph.IsVisible = true;
        _countSize.IsVisible = _vm.PropertiesText is null && !_vm.SizeCounting && _vm.SizeTarget is not null && !_vm.SizeKnown;
        _countCancel.IsVisible = _vm.SizeCounting;
    }

    // ------------------------------------------------------------------ the items' boxes (H3 A)

    /// <summary>The box of one item: a click on it turns only that item on or off.</summary>
    private CheckBox ItemCheck(ExplorerItem item)
    {
        var box = new CheckBox
        {
            Name = Names.Check(item), Tag = item, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0), Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center, IsChecked = _vm.Selected.Contains(item),
        };
        AutomationProperties.SetName(box, string.Format(CultureInfo.CurrentCulture, T("explorer.check.item"), item.Name));
        box.Click += (_, e) =>
        {
            e.Handled = true;
            ToggleChecked(item);
        };
        return box;
    }

    /// <summary>The item is added to what is selected, or taken out of it; nothing else changes.</summary>
    internal void ToggleChecked(ExplorerItem item)
    {
        var sel = _vm.Selected.ToList();
        if (!sel.Remove(item)) sel.Add(item);
        _vm.Select(sel);
    }

    private void PaintChecks()
    {
        if (!_vm.ShowChecks) return;
        foreach (var box in _center.GetVisualDescendants().OfType<CheckBox>())
            if (box.Tag is ExplorerItem item) box.IsChecked = _vm.Selected.Contains(item);
        _checkAll.IsChecked = _vm.Items.Count > 0 && _vm.Selected.Count == _vm.Items.Count ? true : _vm.Selected.Count == 0 ? false : null;
    }

    // ------------------------------------------------------------------ 複製路徑 (H8 A)

    /// <summary>複製路徑 ▸: 完整路徑, 只有名稱, 加引號的完整路徑, 所在資料夾的路徑.</summary>
    private List<Control> CopyPathItems(MakeItem make) => ExplorerViewModel.PathFormats
        .Select(f => (Control)make("copy_" + f, "explorer.copy." + f, () => CopyPaths(f), f == "full" ? "Ctrl+Shift+C" : null)).ToList();

    private async Task CopyPaths(string format)
    {
        if (_vm.Selected.Count == 0) return;
        string text = _vm.PathText(format);
        if (CopyText is { } copy) await copy(text);
        ShowToast(T("explorer.done.copied_path"));
    }
}
