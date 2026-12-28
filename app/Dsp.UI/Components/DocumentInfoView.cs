using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Collection;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.Edit;
using DuplexScanPDF.Shell.UI.Workspace;

namespace DuplexScanPDF.Shell.UI.Components;

internal sealed class DocumentInfoView
{
    private readonly ShellViewModel _shell;
    private readonly string _mode;
    private readonly Func<PageItem?> _current;
    private readonly Action<string, string> _openTool;
    private readonly StackPanel _lines = new() { Name = DocInfoNames.Lines, Spacing = 5 };
    private readonly TextBlock _reason = new() { Name = DocInfoNames.Reason, TextWrapping = TextWrapping.Wrap };
    private readonly WrapPanel _tools = new() { ItemSpacing = 6, LineSpacing = 6 };
    private readonly Button _components;
    private string? _path;
    private string? _kind;
    private string? _engineError;
    private int _request;

    private DocumentInfoView(ShellViewModel shell, string mode, Func<PageItem?> current, Action<string, string> openTool)
    {
        _shell = shell;
        _mode = mode;
        _current = current;
        _openTool = openTool;
        if (mode != ShellViewModel.ReportKey) AddTool(DocInfoNames.Annotations, "annotations", PdfToolsViewModel.Annotate);
        AddTool(DocInfoNames.Review, "review", PdfToolsViewModel.Review);
        AddTool(DocInfoNames.Form, "form", PdfToolsViewModel.Form);
        if (mode != ShellViewModel.ReportKey) AddTool(DocInfoNames.Signatures, "signatures", PdfToolsViewModel.SignatureList);

        _components = new LeafButton(LeafButtonKind.Secondary, shell.T("docinfo.components"), prefs: shell.Prefs, english: English)
        {
            Name = DocInfoNames.ComponentsLink, HorizontalAlignment = HorizontalAlignment.Left,
        };
        _components.Click += (_, _) => shell.ShowComponents();
    }

    private bool English => ShellText.EnglishBase(_shell.Language);
    private StackPanel Body() => new() { Spacing = 12, Children = { _lines, _tools, _reason, _components } };

    private void AddTool(string name, string label, string tool)
    {
        var button = new LeafButton(LeafButtonKind.Secondary, _shell.T("docinfo." + label), prefs: _shell.Prefs, english: English) { Name = name };
        button.Click += (_, _) =>
        {
            if (_current() is { Kind: "pdf" } page) _openTool(tool, page.Path);
        };
        _tools.Children.Add(button);
    }

    internal static LeafButton Button(ShellViewModel shell, string mode) =>
        new(LeafButtonKind.Icon, shell.T("docinfo.button"), "info", shell.Prefs, ShellText.EnglishBase(shell.Language))
        {
            Name = mode + "." + DocInfoNames.Button,
        };

    internal static Control Attach(UserControl owner, Panel overlay, PageGrid? grid, CollectionViewModel shared,
        ShellViewModel shell, string mode, Action<string, string>? tool = null)
    {
        Action? closePanel = null;
        var view = new DocumentInfoView(shell, mode, () => shared.Pages.ElementAtOrDefault(shared.SelectedIndex), (key, path) =>
        {
            closePanel?.Invoke();
            (tool ?? shell.OpenDocumentTool)(key, path);
        });
        grid?.UseDocumentInfo(shell.DocInfo);
        var button = Button(shell, mode);
        var shift = new TranslateTransform();
        var clock = new Stopwatch();
        var slide = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        slide.Tick += (_, _) =>
        {
            double left = Math.Max(0, 1 - clock.Elapsed.TotalSeconds / 0.18);
            shift.X = 80 * left * left;
            if (left == 0) slide.Stop();
        };
        var panel = new LeafFrame(view.Body(), new TextBlock { Text = shell.T("docinfo.title") }, () => closePanel?.Invoke(),
            "DocInfoClose", shell.T("docinfo.close"))
        {
            Name = DocInfoNames.Panel, IsVisible = false, Focusable = true, Width = 330, ZIndex = 2,
            Margin = new Thickness(0, 4, 4, 4), HorizontalAlignment = HorizontalAlignment.Right, RenderTransform = shift,
        };
        closePanel = Close;
        overlay.Children.Add(panel);
        overlay.SizeChanged += (_, _) => panel.MaxWidth = Math.Max(0, overlay.Bounds.Width - panel.Margin.Right);
        button.Click += (_, _) =>
        {
            if (panel.IsVisible) { Close(); return; }
            panel.IsVisible = true;
            panel.Focus();
            if (shell.Prefs.AnimationsEnabled)
            {
                shift.X = 80;
                clock.Restart();
                slide.Start();
            }
            _ = view.Refresh(force: true);
        };
        owner.AddHandler(InputElement.KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || !panel.IsVisible) return;
            Close();
            e.Handled = true;
        }, RoutingStrategies.Tunnel);
        owner.AttachedToVisualTree += (_, _) =>
        {
            shared.PropertyChanged += Follow;
            shell.PropertyChanged += OnShellChanged;
            if (panel.IsVisible) _ = view.Refresh(force: true);
        };
        owner.DetachedFromVisualTree += (_, _) =>
        {
            shared.PropertyChanged -= Follow;
            shell.PropertyChanged -= OnShellChanged;
            slide.Stop();
            shift.X = 0;
            view._request++;
        };
        return button;

        void Close()
        {
            panel.IsVisible = false;
            slide.Stop();
            shift.X = 0;
            view._request++;
            button.Focus();
        }

        void Follow(object? sender, PropertyChangedEventArgs e)
        {
            if (panel.IsVisible && e.PropertyName is nameof(CollectionViewModel.SelectedIndex) or nameof(CollectionViewModel.Pages))
                _ = view.Refresh();
        }

        void OnShellChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (panel.IsVisible && e.PropertyName == nameof(ShellViewModel.EngineStatus)) view.UpdateTools(view._current());
        }
    }

    internal static Window ShowReport(Window owner, ShellViewModel shell, PageItem? page)
    {
        var window = new Window
        {
            Name = DocInfoNames.Window, Title = shell.T("docinfo.window.title"), Width = 410, SizeToContent = SizeToContent.Height,
            CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner,
            RequestedThemeVariant = owner.ActualThemeVariant,
        };
        var view = new DocumentInfoView(shell, ShellViewModel.ReportKey, () => page, OpenTool);
        window.Content = new Border { Padding = new Thickness(18), Child = view.Body() };
        window.KeyDown += (_, e) => { if (e.Key == Key.Escape) window.Close(); };
        window.Closed += (_, _) => view._request++;
        window.Show(owner);
        _ = view.Refresh();
        return window;

        void OpenTool(string tool, string path)
        {
            window.Close();
            shell.ShowReportDocumentTool(owner, tool, path);
        }
    }

    private async Task Refresh(bool force = false)
    {
        var page = _current();
        if (!force && _request != 0 && page?.Path == _path && page?.Kind == _kind) return;
        _path = page?.Path;
        _kind = page?.Kind;
        _engineError = null;
        int request = ++_request;
        UpdateTools(page);
        if (page is null) { SetLines([_shell.T("docinfo.none")]); return; }
        if (page.Kind != "pdf") { SetLines([_shell.T("docinfo.image")]); return; }
        SetLines([_shell.T("docinfo.loading")]);
        // Loading a page reads the same worker and cache as the thumbnail marks. Leave intermediate selections time to settle.
        await Task.Delay(18);
        if (request != _request) return;
        try
        {
            bool english = English;
            var lines = await Task.Run(() =>
            {
                var info = _shell.DocInfo.Summary(page.Path);
                return DocInfoText.Lines(info, _mode, _shell.DocInfo.SignatureSummary(page.Path, info), english);
            });
            if (request == _request) SetLines(lines);
        }
        catch (DocInfoException ex)
        {
            if (request == _request)
            {
                if (ex.Code.StartsWith("ENGINE_", StringComparison.Ordinal) || ex.Code.StartsWith("WORKER_", StringComparison.Ordinal)
                    || ex.Code.StartsWith("IPC_", StringComparison.Ordinal)) _engineError = ex.Code;
                SetLines([string.Format(_shell.T("docinfo.failed"), ex.Code)]);
            }
        }
        if (request == _request) UpdateTools(page);
    }

    private void UpdateTools(PageItem? page)
    {
        string? problem = _shell.DocumentEngineProblem ?? _engineError;
        foreach (var tool in _tools.Children) tool.IsEnabled = problem is null && page?.Kind == "pdf";
        _reason.IsVisible = _components.IsVisible = problem is not null;
        _reason.Text = problem is null ? "" : string.Format(_shell.T("docinfo.noengine"), problem);
    }

    private void SetLines(IReadOnlyList<string> lines)
    {
        _lines.Children.Clear();
        foreach (string text in lines) _lines.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
    }
}
