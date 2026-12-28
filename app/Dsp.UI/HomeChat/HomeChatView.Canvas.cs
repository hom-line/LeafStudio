using System.Globalization;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.49 (spec 3.1, W1-W2 A): the Canvas panel: preview (WebView2 from Leaf Studio's window, or Markdown) and source, versions,
/// 請模型修改, 存檔, 存到專案.</summary>
public sealed partial class HomeChatView
{
    public static partial class Names
    {
        public const string Canvas = "HomeChatCanvas", CanvasClose = "HomeChatCanvasClose", CanvasPreviewTab = "HomeChatCanvasPreview", CanvasSourceTab = "HomeChatCanvasSourceTab",
            CanvasSource = "HomeChatCanvasSource", CanvasVersion = "HomeChatCanvasVersion", CanvasSave = "HomeChatCanvasSave", CanvasProject = "HomeChatCanvasProject",
            CanvasAsk = "HomeChatCanvasAsk", CanvasAskGo = "HomeChatCanvasAskGo", CanvasStatus = "HomeChatCanvasStatus", CanvasNoView = "HomeChatCanvasNoView",
            CanvasEmpty = "HomeChatCanvasEmpty", CanvasShown = "HomeChatCanvasShown";
    }

    private readonly Border _canvas;
    private readonly StackPanel _canvasHead = new() { Spacing = 8 };
    private readonly ContentControl _canvasBody = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly TextBlock _canvasStatus = new() { Name = Names.CanvasStatus, TextWrapping = TextWrapping.Wrap };
    private ChatCanvas? _canvasDoc;
    private bool _canvasSource;
    private ICanvasPreview? _preview;
    private ChatLine? _canvasWaiting;

    /// <summary>What the preview shows now (tests read it): the page given to the web view, or the Markdown.</summary>
    internal string CanvasShown { get; private set; } = "";

    internal ChatCanvas? CanvasDoc => _canvasDoc;

    private Border CanvasPanel()
    {
        _canvasStatus[!TextBlock.ForegroundProperty] = ChatLook.Res("Muted");
        _canvasStatus[!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small);
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto"), RowSpacing = 8, Margin = new Thickness(12) };
        Grid.SetRow(_canvasBody, 1);
        Grid.SetRow(_canvasStatus, 2);
        var ask = Box(Names.CanvasAsk, _t("chat.canvas.ask.hint"), "", max: 2000);
        var go = Primary(Names.CanvasAskGo, "chat.canvas.ask.go", () => AskCanvas(ask));
        var askRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 6 };
        Grid.SetColumn(go, 1);
        askRow.Children.AddRange([ask, go]);
        Grid.SetRow(askRow, 3);
        body.Children.AddRange([_canvasHead, _canvasBody, _canvasStatus, askRow]);
        var panel = ChatLook.Panel(body, 20, "Raised");
        panel.Name = Names.Canvas;
        panel.Width = WebWidth;
        panel.Margin = new Thickness(0, 10, 10, 10);
        panel.IsVisible = false;
        return panel;
    }

    /// <summary>The right column shows one panel at a time (瀏覽器, Canvas, CLI); the result panel closes.</summary>
    private void ShowSidePanel(Border which)
    {
        foreach (var p in new[] { _web, _canvas, _cli }) if (!ReferenceEquals(p, which) && p.IsVisible) p.IsVisible = false;
        _result.IsVisible = false;
        which.IsVisible = true;
        Layout(Bounds.Width);
    }

    private bool SidePanelOpen => _web.IsVisible || _canvas.IsVisible || _cli.IsVisible;

    /// <summary>右側「畫布」: the Canvas (empty until a code block is opened in it).</summary>
    private void ShowCanvas()
    {
        ShowSidePanel(_canvas);
        DrawCanvas();
    }

    /// <summary>▶ 在 Canvas 打開 on a code block: a new Canvas with it.</summary>
    internal void OpenCanvas(string lang, string code)
    {
        if (ChatCanvas.KindOf(lang) is not { } kind) return;
        _canvasDoc = new ChatCanvas(kind, code);
        _canvasSource = false;
        _canvasWaiting = null;
        _canvasStatus.Text = "";
        ShowCanvas();
    }

    private void DrawCanvas()
    {
        _canvasHead.Children.Clear();
        var close = ChatLook.Button(Names.CanvasClose, _t("chat.canvas.close"), ChatIcons.Of("x", 16), "icon", () =>
        {
            _canvas.IsVisible = false;
            Layout(Bounds.Width);
        });
        var title = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        title.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { ChatIcons.Of("canvas", 17, "Accent"), ChatLook.Text("Canvas", LeafMetrics.Body, "Text", FontWeight.SemiBold) },
        });
        Grid.SetColumn(close, 1);
        title.Children.Add(close);
        _canvasHead.Children.Add(title);
        if (_canvasDoc is not { } doc)
        {
            var empty = ChatLook.Text(_t("chat.canvas.empty"), LeafMetrics.Small, "Muted", wrap: true);
            empty.Name = Names.CanvasEmpty;
            _canvasBody.Content = empty;
            return;
        }
        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        tabs.Children.Add(ChatLook.Button(Names.CanvasPreviewTab, _t("chat.canvas.preview"), ChatLook.Text(_t("chat.canvas.preview"), LeafMetrics.Small, _canvasSource ? "Muted" : "AccentText",
            FontWeight.SemiBold), "chip", () => { _canvasSource = false; DrawCanvas(); }));
        tabs.Children.Add(ChatLook.Button(Names.CanvasSourceTab, _t("chat.canvas.source"), ChatLook.Text(_t("chat.canvas.source"), LeafMetrics.Small, _canvasSource ? "AccentText" : "Muted",
            FontWeight.SemiBold), "chip", () => { _canvasSource = true; DrawCanvas(); }));
        tabs.Children.Add(ChatLook.Tag(doc.Kind.ToUpperInvariant(), "Hover", "Muted"));
        var versions = new ComboBox { Name = Names.CanvasVersion, MinWidth = 90 };
        for (int v = 0; v < doc.Versions.Count; v++) versions.Items.Add(string.Format(CultureInfo.CurrentCulture, _t("chat.canvas.version"), v + 1));
        versions.SelectedIndex = doc.Current;
        AutomationProperties.SetName(versions, _t("chat.canvas.versions"));
        versions.SelectionChanged += (_, _) =>
        {
            if (versions.SelectedIndex >= 0 && versions.SelectedIndex != doc.Current && doc.Show(versions.SelectedIndex)) DrawCanvas();
        };
        tabs.Children.Add(versions);
        _canvasHead.Children.Add(tabs);
        var actions = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 4 };
        actions.Children.Add(ChatLook.Button(Names.CanvasSave, _t("chat.canvas.save"), ChatLook.IconText("download", _t("chat.canvas.save"), LeafMetrics.Small), "chip", () => Run(SaveCanvas)));
        actions.Children.Add(ChatLook.Button(Names.CanvasProject, _t("chat.canvas.project"), ChatLook.IconText("file", _t("chat.canvas.project"), LeafMetrics.Small), "chip", SaveCanvasToProject));
        _canvasHead.Children.Add(actions);
        if (_canvasSource)
        {
            var source = new TextBox
            {
                Name = Names.CanvasSource, Text = doc.Source, AcceptsReturn = true, AcceptsTab = true, TextWrapping = TextWrapping.NoWrap, MaxLength = ChatCanvas.MaxSource,
                FlowDirection = FlowDirection.LeftToRight, FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"), VerticalContentAlignment = VerticalAlignment.Top,
            };
            AutomationProperties.SetName(source, _t("chat.canvas.source"));
            source.TextChanged += (_, _) => doc.Edit(source.Text ?? "");
            _canvasBody.Content = source;
            return;
        }
        ShowPreview(doc);
    }

    /// <summary>The preview of the version shown: Markdown with Leaf Studio's own view; HTML and SVG in the web view (W1 A) inside the sandbox
    /// (W2 A: ChatCanvas.Page's policy first; the web view itself loads nothing else).</summary>
    private void ShowPreview(ChatCanvas doc)
    {
        if (doc.Kind == "markdown")
        {
            CanvasShown = doc.Source;
            _canvasBody.Content = new ScrollViewer { Name = Names.CanvasShown, Content = MarkdownView.Render(doc.Source, _t, Copy) };
            return;
        }
        string page = ChatCanvas.Page(doc.Kind, doc.Source);
        CanvasShown = page;
        if (_preview is null && CanvasPreview.Factory?.Invoke() is { } made)
        {
            _preview = made;
            _preview.LinkClicked += url => Dispatcher.UIThread.Post(() => _canvasStatus.Text = _t("chat.canvas.link") + " " + url);
            _preview.Problem += key => Dispatcher.UIThread.Post(() => _canvasStatus.Text = _t(key));
        }
        if (_preview is null)
        {
            var none = ChatLook.Text(_t(CanvasPreview.Missing), LeafMetrics.Small, "Muted", wrap: true);
            none.Name = Names.CanvasNoView;
            _canvasBody.Content = none;
            return;
        }
        _canvasBody.Content = _preview.View;
        _preview.Show(page);
    }

    private async Task SaveCanvas()
    {
        if (_canvasDoc is not { } doc) return;
        if (await AskSavePath(ChatExport.FileName("canvas", ChatCanvas.Extension(doc.Kind).TrimStart('.')), "downloads") is not { } path) return;
        string text = doc.Source;
        bool ok = await Task.Run(() =>
        {
            try
            {
                File.WriteAllText(path, text, new System.Text.UTF8Encoding(false));
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
        });
        Say(ok ? "chat.canvas.saved" : "chat.canvas.savefailed");
    }

    /// <summary>存到專案: the bridge's artifact.save (R2: the same card with 同意).</summary>
    private void SaveCanvasToProject()
    {
        if (_canvasDoc is not { } doc) return;
        if (_vm.Tools is not { Ready: true } tools || !_vm.ToolsOn) { Say("chat.web.save.bridge"); return; }
        if (tools.CurrentProject is not { } project) { Say("chat.web.save.project"); return; }
        string ext = ChatCanvas.Extension(doc.Kind);
        string kind = doc.Kind switch { "html" => "text/html", "svg" => "image/svg+xml", _ => "text/markdown" };
        string name = "canvas-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ext;
        if (!_vm.RunTool("artifact.save", project, new JsonObject { ["fileName"] = name, ["mediaType"] = kind, ["text"] = doc.Source, ["sources"] = new JsonArray() },
            "Canvas：" + _t("chat.canvas.project") + " " + name))
            Say("chat.compact.busy");
    }

    /// <summary>請模型修改: the source and the request go to the model as a question; its new code block becomes the next version.</summary>
    private void AskCanvas(TextBox ask)
    {
        if (_canvasDoc is not { } doc) { Say("chat.canvas.empty"); return; }
        string request = (ask.Text ?? "").Trim();
        if (request.Length == 0) return;
        if (_vm.Answering) { Say("chat.compact.busy"); return; }
        if (_vm.Comparing) { Say("chat.canvas.nocompare"); return; }
        string question = ChatCanvas.Ask(doc.Kind, doc.Source, request);
        if (question.Length > ChatCanvas.MaxAsk) { Say("chat.canvas.toolong"); return; }
        void Go()
        {
            if (!_vm.Send(question, ChatCanvas.MaxAsk)) return;
            ask.Text = "";
            _canvasWaiting = _vm.Lines[^1];
            _canvasStatus.Text = _t("chat.canvas.asking");
        }
        if (CloudReady(Go)) Go();
    }

    /// <summary>After each change: the answer Canvas waits for is whole → its new version (or why there is none).</summary>
    private void CanvasAnswered()
    {
        if (_canvasWaiting is not { } line || line.Streaming) return;
        _canvasWaiting = null;
        if (_canvasDoc is not { } doc) return;
        if (line.Problem is null && ChatCanvas.NewVersion(doc.Kind, line.Text) is { } code)
        {
            doc.Add(code);
            _canvasStatus.Text = string.Format(CultureInfo.CurrentCulture, _t("chat.canvas.added"), doc.Current + 1);
            _canvasSource = false;
            if (_canvas.IsVisible) DrawCanvas();
        }
        else _canvasStatus.Text = _t("chat.canvas.nocode");
    }
}
