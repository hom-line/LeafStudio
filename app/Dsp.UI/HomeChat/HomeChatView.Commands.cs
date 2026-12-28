using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.49 (spec 3.2-3.4): the side-by-side bar, the CLI panel, the MCP window, the 命令和 MCP switch.</summary>
public sealed partial class HomeChatView
{
    public static partial class Names
    {
        public const string SetCommands = "HomeChatSetCommands", Cli = "HomeChatCli", CliClose = "HomeChatCliClose", CliInput = "HomeChatCliInput", CliRun = "HomeChatCliRun",
            CliStop = "HomeChatCliStop", CliShell = "HomeChatCliShell", CliFolder = "HomeChatCliFolder", CliFolderPick = "HomeChatCliFolderPick", CliLog = "HomeChatCliLog",
            CliClear = "HomeChatCliClear", McpSheet = "HomeChatMcpSheet", McpAdd = "HomeChatMcpAdd", McpEditor = "HomeChatMcpEditor", McpName = "HomeChatMcpName",
            McpCommand = "HomeChatMcpCommand", McpArgs = "HomeChatMcpArgs", McpFolder = "HomeChatMcpFolder", McpEnv = "HomeChatMcpEnv", McpSave = "HomeChatMcpSave",
            CompareBar = "HomeChatCompareBar", CompareSwap = "HomeChatCompareSwap", CompareOff = "HomeChatCompareOff", CompareB = "HomeChatCompareB",
            CompareMenu = "HomeChatCompareMenu", CompareConsent = "HomeChatCompareConsent", CompareAgree = "HomeChatCompareAgree";
        public static string CliEntry(int i) => "HomeChatCliEntry" + i.ToString(CultureInfo.InvariantCulture);
        public static string McpItem(int i) => "HomeChatMcpItem" + i.ToString(CultureInfo.InvariantCulture);
        public static string McpConnect(int i) => "HomeChatMcpConnect" + i.ToString(CultureInfo.InvariantCulture);
        public static string McpRemove(int i) => "HomeChatMcpRemove" + i.ToString(CultureInfo.InvariantCulture);
        public static string McpTool(int i, int t) => "HomeChatMcpTool" + i.ToString(CultureInfo.InvariantCulture) + "_" + t.ToString(CultureInfo.InvariantCulture);
        public static string CompareItem(int i) => "HomeChatCompareItem" + i.ToString(CultureInfo.InvariantCulture);
        public static string SideUse(int i) => "HomeChatSideUse" + i.ToString(CultureInfo.InvariantCulture);
        public static string Beam(int group) => "HomeChatBeam" + group.ToString(CultureInfo.InvariantCulture);
        public static string Sides(int group) => "HomeChatSides" + group.ToString(CultureInfo.InvariantCulture);
    }

    // ---------------------------------------------------------------- the switch and the first-use notes (spec 3.3)

    /// <summary>命令和 MCP is off: says so (and where to turn it on). True when it is on.</summary>
    private bool CmdOn()
    {
        if (_vm.Commands.Allowed) return true;
        Say("chat.cmd.off");
        return false;
    }

    /// <summary>The first time the CLI or MCP is used: what it does (your Windows account's rights); <paramref name="go"/> after 知道了，繼續.</summary>
    private void ExplainCmd(string feature, Action go)
    {
        if (!CmdOn()) return;
        if (_vm.CommandsExplained(feature)) { go(); return; }
        var skip = new CheckBox { Name = Names.ExplainSkip, Content = _t("chat.net.skip"), IsChecked = true };
        AutomationProperties.SetName(skip, _t("chat.net.skip"));
        Window(Names.Explain, _t("chat.cmd.explain.title"), Stack(10, ChatLook.Text(_t("chat.cmd.explain." + feature), LeafMetrics.Body, "Text", wrap: true), skip), 500,
            Row(Plain(Names.LaterOk, "chat.v10.cancel", CloseOverlay), Primary(Names.ExplainGo, "chat.net.go", () =>
            {
                bool remember = skip.IsChecked == true;
                CloseOverlay();
                if (remember) Run(async () => { await _vm.MarkCommandsExplained(feature); });
                go();
            })));
    }

    /// <summary>設定 → 一般: 允許執行命令和 MCP 伺服器 (off at first).</summary>
    private Control CommandsRow()
    {
        var on = new CheckBox { Name = Names.SetCommands, Content = _t("chat.cmd.allow"), IsChecked = _vm.Commands.Allowed };
        AutomationProperties.SetName(on, _t("chat.cmd.allow"));
        // S6.72: the 工作台 can turn it on too (允許執行程式): the box follows
        void Follow(bool _) { if (on.IsChecked != _vm.Commands.Allowed) on.IsChecked = _vm.Commands.Allowed; }
        on.AttachedToVisualTree += (_, _) => { _vm.Changed -= Follow; _vm.Changed += Follow; Follow(false); };
        on.DetachedFromVisualTree += (_, _) => _vm.Changed -= Follow;
        on.IsCheckedChanged += (_, _) => Run(async () =>
        {
            if (on.IsChecked == _vm.Commands.Allowed) return;          // it followed; nothing was chosen
            if (!await _vm.AllowCommands(on.IsChecked == true)) Say("settings.chat.savefailed");
            ShowCounts();
            if (_cli.IsVisible) DrawCli();
        });
        return Field(_t("chat.cmd.title"), Stack(6, on, ChatLook.Text(_t("chat.cmd.about"), LeafMetrics.Small, "Muted", wrap: true)));
    }

    // ---------------------------------------------------------------- the CLI panel (W7, W8 A)

    private readonly Border _cli;
    private readonly StackPanel _cliBody = new() { Spacing = 8 };
    private readonly StackPanel _cliLog = new() { Name = Names.CliLog, Spacing = 8 };
    private readonly ScrollViewer _cliScroll;

    private Border CliPanel(out ScrollViewer scroll)
    {
        scroll = new ScrollViewer { Content = _cliLog };
        var body = new Grid { RowDefinitions = new RowDefinitions("Auto,*"), RowSpacing = 8, Margin = new Thickness(12) };
        Grid.SetRow(scroll, 1);
        body.Children.AddRange([_cliBody, scroll]);
        var panel = ChatLook.Panel(body, 20, "Raised");
        panel.Name = Names.Cli;
        panel.Width = WebWidth;
        panel.Margin = new Thickness(0, 10, 10, 10);
        panel.IsVisible = false;
        return panel;
    }

    /// <summary>右側「CLI」: the panel (after the first-use note).</summary>
    private void ShowCli() => ExplainCmd("cli", () =>
    {
        ShowSidePanel(_cli);
        DrawCli();
    });

    private void DrawCli()
    {
        _cliBody.Children.Clear();
        var close = ChatLook.Button(Names.CliClose, _t("chat.cli.close"), ChatIcons.Of("x", 16), "icon", () =>
        {
            _cli.IsVisible = false;
            Layout(Bounds.Width);
        });
        var title = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        title.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { ChatIcons.Of("terminal", 17, "Accent"), ChatLook.Text("CLI", LeafMetrics.Body, "Text", FontWeight.SemiBold) },
        });
        Grid.SetColumn(close, 1);
        title.Children.Add(close);
        _cliBody.Children.Add(title);
        _cliBody.Children.Add(ChatLook.Text(_t("chat.cli.warn"), LeafMetrics.Small, "Red", wrap: true));
        if (!_vm.Commands.Allowed)
        {
            _cliBody.Children.Add(ChatLook.Text(_t("chat.cmd.off"), LeafMetrics.Small, "Muted", wrap: true));
            DrawCliLog();
            return;
        }
        var shell = new ComboBox { Name = Names.CliShell, MinWidth = 130 };
        shell.Items.Add("PowerShell");
        shell.Items.Add("cmd");
        shell.SelectedIndex = _vm.Commands.Shell == "cmd" ? 1 : 0;
        AutomationProperties.SetName(shell, _t("chat.cli.shell"));
        shell.SelectionChanged += (_, _) => Run(async () => { await _vm.SetCli(shell.SelectedIndex == 1 ? "cmd" : "powershell", null); });
        var folder = ChatLook.Text(_vm.CliFolder, LeafMetrics.Small, "Muted", wrap: true);
        folder.Name = Names.CliFolder;
        var pick = Plain(Names.CliFolderPick, "chat.cli.folder.pick", () => Run(async () =>
        {
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
            var picked = await storage.OpenFolderPickerAsync(new Avalonia.Platform.Storage.FolderPickerOpenOptions { Title = _t("chat.cli.folder.pick"), AllowMultiple = false });
            if (picked.Count == 0 || picked[0].TryGetLocalPath() is not { } path) return;
            if (ChatCommands.CheckFolder(path) is { } bad) { Say(bad); return; }
            await _vm.SetCli(_vm.Commands.Shell, path);
            DrawCli();
        }));
        _cliBody.Children.Add(Row(shell, pick));
        _cliBody.Children.Add(Field(_t("chat.cli.folder"), folder));
        var input = Box(Names.CliInput, _t("chat.cli.input"), "", max: HomeChatViewModel.MaxCommand);
        input.FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace");
        input.FlowDirection = FlowDirection.LeftToRight;   // S6.58 (L4 A): code keeps its direction
        input.PlaceholderText = _t("chat.cli.input");
        void Go()
        {
            if (_vm.RunCommand(input.Text ?? "") is { } problem) { Say(problem); return; }
            input.Text = "";
            DrawCli();
        }
        input.KeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            Go();
        };
        var run = Primary(Names.CliRun, "chat.cli.run", Go);
        var stop = Plain(Names.CliStop, "chat.cli.stop", _vm.StopCommand);
        run.IsVisible = !_vm.CliRunning;
        stop.IsVisible = _vm.CliRunning;
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 6 };
        Grid.SetColumn(run, 1);
        Grid.SetColumn(stop, 2);
        row.Children.AddRange([input, run, stop]);
        _cliBody.Children.Add(row);
        _cliBody.Children.Add(Plain(Names.CliClear, "chat.cli.clear", () =>
        {
            _vm.CliLog.RemoveAll(c => c.State != "running");
            DrawCliLog();
        }));
        DrawCliLog();
    }

    /// <summary>What each drawn entry shows (agy649 #12: output that grows changes its own text only).</summary>
    private readonly List<(CliEntry Entry, TextBlock State, SelectableTextBlock Output, int Length, string Was)> _cliDrawn = [];

    private static string CliTail(string output) => output.Length > 20000 ? "…" + output[^20000..] : output;

    private string CliState(CliEntry e) => e.State == "running" ? _t("chat.cli.running") : e.Stopped.Length > 0 ? _t(e.Stopped) : _t("chat.cli.exit") + " " + e.ExitCode;

    /// <summary>The same entries as drawn: only their output and state change; else everything is drawn again.</summary>
    private void UpdateCliLog()
    {
        if (_cliDrawn.Count != _vm.CliLog.Count || _cliDrawn.Where((d, k) => !ReferenceEquals(d.Entry, _vm.CliLog[k])).Any()) { DrawCliLog(); return; }
        for (int k = 0; k < _cliDrawn.Count; k++)
        {
            var d = _cliDrawn[k];
            int length;
            lock (d.Entry.Text) length = d.Entry.Text.Length;
            string state = d.Entry.State + d.Entry.Stopped + d.Entry.ExitCode;
            if (length == d.Length && state == d.Was) continue;
            if (length != d.Length) d.Output.Text = CliTail(d.Entry.Output);
            if (state != d.Was) d.State.Text = (d.Entry.Shell == "cmd" ? "cmd" : "PowerShell") + " · " + d.Entry.Folder + " · " + CliState(d.Entry);
            _cliDrawn[k] = d with { Length = length, Was = state };
        }
        Dispatcher.UIThread.Post(_cliScroll.ScrollToEnd, DispatcherPriority.Background);
    }

    private void DrawCliLog()
    {
        _cliLog.Children.Clear();
        _cliDrawn.Clear();
        for (int i = 0; i < _vm.CliLog.Count; i++)
        {
            var e = _vm.CliLog[i];
            string state = CliState(e);
            var head = ChatLook.Text((e.ByModel ? "🤖 " : "› ") + e.Command, LeafMetrics.Small, "Text", FontWeight.SemiBold, wrap: true);
            head.FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace");
            head.FlowDirection = FlowDirection.LeftToRight;   // S6.58 (L4 A): code keeps its direction
            string output = e.Output;
            var text = new SelectableTextBlock
            {
                Text = CliTail(output), TextWrapping = TextWrapping.Wrap,
                FlowDirection = FlowDirection.LeftToRight, FontFamily = new FontFamily("Cascadia Mono, Consolas, monospace"), [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Label),
            };
            text[!TextBlock.ForegroundProperty] = ChatLook.Res("Muted");
            var stateText = ChatLook.Text((e.Shell == "cmd" ? "cmd" : "PowerShell") + " · " + e.Folder + " · " + state, LeafMetrics.Label,
                e.State == "running" ? "AccentText" : e.ExitCode == 0 ? "Muted" : "Red", wrap: true);
            var box = new Border
            {
                Name = Names.CliEntry(i), Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
                Child = Stack(4, head, stateText, text),
            };
            _cliDrawn.Add((e, stateText, text, output.Length, e.State + e.Stopped + e.ExitCode));
            box[!Border.BorderBrushProperty] = ChatLook.Res("Line");
            AutomationProperties.SetName(box, e.Command + "，" + state);
            _cliLog.Children.Add(box);
        }
        Dispatcher.UIThread.Post(_cliScroll.ScrollToEnd, DispatcherPriority.Background);
    }

    private void CliChanged()
    {
        if (!_cli.IsVisible) return;
        // the input keeps what is typed: only the list and the run/stop buttons change
        if (Named(Names.CliRun) is { } run && Named(Names.CliStop) is { } stop) { run.IsVisible = !_vm.CliRunning; stop.IsVisible = _vm.CliRunning; }
        UpdateCliLog();
    }

    // ---------------------------------------------------------------- MCP (W9 A)

    /// <summary>側欄「MCP」: the servers (after the first-use note).</summary>
    private void ShowMcp() => ExplainCmd("mcp", McpSheet);

    private void McpSheet()
    {
        var list = Stack(8);
        var servers = _vm.McpServers;
        for (int i = 0; i < servers.Count; i++)
        {
            var c = servers[i];
            var s = c.Server;
            int at = i;
            string state = _t("chat.mcp.state." + c.State) + (c.State == "on" ? " · " + string.Format(CultureInfo.CurrentCulture, _t("chat.mcp.tools"), c.Tools.Count) : "");
            var head = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 6 };
            head.Children.Add(ChatLook.Button(Names.McpItem(i), s.Name, Stack(2, ChatLook.Text(s.Name, LeafMetrics.Body, "Text", FontWeight.SemiBold),
                ChatLook.Text(s.Command + (s.Args.Count > 0 ? " " + string.Join(' ', s.Args) : ""), LeafMetrics.Small, "Muted", wrap: true),
                ChatLook.Text(state, LeafMetrics.Small, c.State == "failed" ? "Red" : c.State == "on" ? "AccentText" : "Muted")), "row", () => McpEditor(s)));
            bool on = c.State is "on" or "connecting";
            var connect = Plain(Names.McpConnect(i), on ? "chat.mcp.disconnect" : "chat.mcp.connect", () => Run(async () =>
            {
                if (on) await _vm.DisconnectMcp(s.Id);
                else
                {
                    var going = _vm.ConnectMcp(s.Id);
                    McpSheet();
                    if (await going is { } problem) Say(problem);
                }
                if (Named(Names.McpSheet) is not null) McpSheet();
                ShowCounts();
            }));
            var remove = ChatLook.Button(Names.McpRemove(i), _t("chat.mcp.remove") + " " + s.Name, ChatIcons.Of("x", 14, "Muted"), "icon", () => Run(async () =>
            {
                if (!await _vm.RemoveMcpServer(s.Id)) Say("settings.chat.savefailed");
                McpSheet();
                ShowCounts();
            }));
            Grid.SetColumn(connect, 1);
            Grid.SetColumn(remove, 2);
            head.Children.AddRange([connect, remove]);
            var item = Stack(6, head);
            if (c.State == "failed" && c.Problem.Length > 0) item.Children.Add(ChatLook.Text(c.Problem, LeafMetrics.Small, "Red", wrap: true));
            for (int t = 0; t < c.Tools.Count; t++)
            {
                var tool = c.Tools[t];
                var box = new CheckBox { Name = Names.McpTool(at, t), Content = tool.Name + (tool.Description.Length > 0 ? " — " + (tool.Description.Length > 90 ? tool.Description[..90] + "…" : tool.Description) : ""),
                    IsChecked = !s.OffTools.Contains(tool.Name) };
                AutomationProperties.SetName(box, tool.Name);
                box.IsCheckedChanged += (_, _) => Run(async () => { await _vm.SetMcpTool(s.Id, tool.Name, box.IsChecked == true); });
                item.Children.Add(box);
            }
            var card = new Border { Child = item, Padding = new Thickness(12, 9), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1) };
            card[!Border.BorderBrushProperty] = ChatLook.Res("Line");
            list.Children.Add(card);
        }
        if (servers.Count == 0) list.Children.Add(ChatLook.Text(_t("chat.mcp.none"), LeafMetrics.Small, "Muted", wrap: true));
        var add = Plain(Names.McpAdd, "chat.mcp.add", () => McpEditor(null));
        add.IsEnabled = servers.Count < ChatCommands.MaxServers;
        Window(Names.McpSheet, "MCP", Stack(10, ChatLook.Text(_t("chat.mcp.about"), LeafMetrics.Small, "Muted", wrap: true), list), 620, Row(add));
    }

    /// <summary>新增 or change a server: name, command, arguments (one per line), working folder, environment values (NAME=value per line; shown only
    /// as ••••; left empty, the kept ones stay).</summary>
    private void McpEditor(McpServer? s)
    {
        var name = Box(Names.McpName, _t("chat.mcp.name"), s?.Name ?? "", max: 60);
        var command = Box(Names.McpCommand, _t("chat.mcp.command"), s?.Command ?? "", max: 260);
        var args = Box(Names.McpArgs, _t("chat.mcp.args"), s is null ? "" : string.Join('\n', s.Args), multi: true, max: 8000);
        var folder = Box(Names.McpFolder, _t("chat.mcp.folder"), s?.Folder ?? "", max: 260);
        var env = Box(Names.McpEnv, _t("chat.mcp.env"), "", multi: true, max: 8000);
        env.PlaceholderText = s is { EnvNames.Count: > 0 } ? string.Join('\n', s.EnvNames.Select(n => n + "=••••")) : "NAME=value";
        var save = Primary(Names.McpSave, "chat.mcp.save", () => Run(async () =>
        {
            Dictionary<string, string>? values = null;
            string typed = env.Text ?? "";
            if (typed.Trim().Length > 0)
            {
                values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string raw in typed.Split('\n'))
                {
                    string l = raw.Trim('\r', ' ');
                    if (l.Length == 0) continue;
                    int eq = l.IndexOf('=', StringComparison.Ordinal);
                    if (eq <= 0) { Say("chat.mcp.envbad"); return; }
                    values[l[..eq].Trim()] = l[(eq + 1)..];
                }
                if (values.Count > ChatCommands.MaxEnv) { Say("chat.mcp.envbad"); return; }
            }
            var server = new McpServer(s?.Id ?? Guid.NewGuid().ToString("N")[..12], (name.Text ?? "").Trim(), (command.Text ?? "").Trim(),
                [.. (args.Text ?? "").Split('\n').Select(a => a.Trim('\r')).Where(a => a.Trim().Length > 0).Take(ChatCommands.MaxArgs)], (folder.Text ?? "").Trim(),
                s?.EnvNames ?? [], s?.OffTools ?? []);
            if (await _vm.SaveMcpServer(server, values) is { } problem) { Say(problem); return; }
            McpSheet();
            ShowCounts();
        }));
        Window(Names.McpEditor, _t(s is null ? "chat.mcp.add" : "chat.mcp.edit"), Stack(10,
            ChatLook.Text(_t("chat.mcp.warn"), LeafMetrics.Small, "Red", wrap: true),
            Field(_t("chat.mcp.name"), name), Field(_t("chat.mcp.command"), command), Field(_t("chat.mcp.args"), args), Field(_t("chat.mcp.folder"), folder),
            Field(_t("chat.mcp.env"), env), ChatLook.Text(_t("chat.mcp.env.about"), LeafMetrics.Small, "Muted", wrap: true)), 560,
            Row(Plain(Names.LaterOk, "chat.v10.cancel", McpSheet), save));
    }

    // ---------------------------------------------------------------- side by side (W4-W6 A)

    private readonly Border _compareBar = new() { Name = Names.CompareBar, IsVisible = false, Padding = new Thickness(10, 6), CornerRadius = new CornerRadius(14) };

    /// <summary>VS / 右側「雙模型」: on: the bar with A ⇄ B; B is picked from the models (never the same as A).</summary>
    private void ShowCompare() => Run(ShowCompareMenu);

    private async Task ShowCompareMenu()
    {
        int turn = Turn();
        var (models, _) = await _vm.Models();
        if (!Still(turn)) return;
        var list = Stack(4);
        int i = 0;
        var choices = models.Where(m => m.Ready).Select(m => (Id: m.Id, Name: _vm.ModelLabel(m.Id)))
            .Concat(_vm.Network.Clouds.Select(c => (Id: c.ModelId, Name: "☁ " + c.Name))).Where(c => c.Id != _vm.Prefs.Model).ToList();
        foreach (var (id, label) in choices)
        {
            string pick = id;
            list.Children.Add(ChatLook.Button(Names.CompareItem(i++), label, ChatLook.Text((pick == _vm.CompareWith ? "✓ " : "") + label, LeafMetrics.Small + 1), "row", () =>
            {
                CloseOverlay();
                // agy649 #10: why it did not change
                if (!_vm.SetCompare(pick)) Say(_vm.Answering ? "chat.compact.busy" : "chat.compare.same");
                ShowCompareBar();
            }));
        }
        if (choices.Count == 0) list.Children.Add(ChatLook.Text(_t("chat.compare.nomodel"), LeafMetrics.Small, "Muted", wrap: true));
        Menu(Named(Names.Compare) ?? this, Names.CompareMenu, Stack(8, ChatLook.Text(_t("chat.compare.pick"), LeafMetrics.Small + 1, "Muted", FontWeight.SemiBold),
            ChatLook.Text(_t("chat.compare.about"), LeafMetrics.Small, "Muted", wrap: true), new ScrollViewer { Content = list, MaxHeight = 320 }), 380);
    }

    private void ShowCompareBar()
    {
        ShowCloudBar();
        _compareBar.IsVisible = _vm.Comparing;
        if (_vm.CompareWith is not { } b) return;
        _compareBar[!Border.BackgroundProperty] = ChatLook.Res("AccentSoft");
        var swap = ChatLook.Button(Names.CompareSwap, _t("chat.compare.swap"), ChatLook.Text("⇄", LeafMetrics.Body, "AccentText", FontWeight.Bold), "icon", () => Run(async () =>
        {
            if (!await _vm.SwapCompare()) Say("chat.compact.busy");
            ShowCounts();
        }));
        var pickB = ChatLook.Button(Names.CompareB, _t("chat.compare.pick"), ChatLook.Text("B：" + _vm.ModelLabel(b), LeafMetrics.Small + 1, "Text", FontWeight.SemiBold), "chip", ShowCompare);
        var off = ChatLook.Button(Names.CompareOff, _t("chat.compare.off"), ChatIcons.Of("x", 14, "Muted"), "icon", () =>
        {
            _vm.SetCompare(null);
            ShowCompareBar();
        });
        _compareBar.Child = new WrapPanel
        {
            Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 4, HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                ChatLook.Text("A：" + _vm.ModelLabel(_vm.Prefs.Model), LeafMetrics.Small + 1, "Text", FontWeight.SemiBold), swap, pickB, off,
                ChatLook.Text(_t("chat.compare.notools"), LeafMetrics.Small, "Muted"),
            },
        };
        AutomationProperties.SetName(_compareBar, _t("chat.compare.on"));
    }

    /// <summary>Before a side-by-side question: why it cannot go, or the cloud side's agreement (asked once per conversation).</summary>
    private bool CompareReady(Action go)
    {
        // S6.78 (H2 A, codex678 #6): a cloud side with the network off asks first, then checks again
        if (_vm.CompareBlocked == "chat.web.off") { Online(() => { if (CompareReady(go)) go(); }); return false; }
        if (_vm.CompareBlocked is { } blocked) { Say(blocked); return false; }
        if (_vm.CompareConsent is not { } c) return true;
        Explain("cloud", () => Window(Names.CompareConsent, _t("chat.cloud.consent.title"),
            ChatLook.Text(string.Format(CultureInfo.CurrentCulture, _t("chat.cloud.consent"), c.Name, c.Host), LeafMetrics.Body, "Text", wrap: true), 500,
            Row(Plain(Names.LaterOk, "chat.v10.cancel", CloseOverlay), Primary(Names.CompareAgree, "chat.cloud.agree", () =>
            {
                CloseOverlay();
                _vm.AgreeCompareCloud();
                go();
            }))));
        return false;
    }

    /// <summary>A side-by-side turn: its answers in columns (stacked when narrow), each with 用這個繼續; ✦ 融合 under them.</summary>
    private Control SideGroup(int group, List<(int Index, Control Box)> sides)
    {
        var grid = new Grid { Name = Names.Sides(group), ColumnSpacing = 10, RowSpacing = 10 };
        bool narrow = Bounds.Width > 0 && Bounds.Width < NarrowWidth;
        for (int k = 0; k < sides.Count; k++)
        {
            var (i, box) = sides[k];
            var line = _vm.Lines[i];
            string label = line.Side == "beam" ? "✦ " + _t("chat.compare.beam") : line.Side;
            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            head.Children.Add(ChatLook.Tag(label, line.Chosen ? "AccentSoft" : "Hover", line.Chosen ? "AccentText" : "Muted"));
            head.Children.Add(ChatLook.Text(line.SideModel, LeafMetrics.Small, "Muted", FontWeight.SemiBold));
            if (line.Chosen) head.Children.Add(ChatLook.Text(_t("chat.compare.chosen"), LeafMetrics.Small, "AccentText"));
            var col = Stack(6, head, box);
            if (!line.Chosen && !line.Streaming && line.Problem is null && line.Text.Length > 0)
                col.Children.Add(ChatLook.Button(Names.SideUse(i), _t("chat.compare.use") + " " + label, ChatLook.Text(_t("chat.compare.use"), LeafMetrics.Small), "chip", () =>
                {
                    if (!_vm.Choose(line)) Say("chat.compact.busy");
                }));
            var cell = new Border { Child = col, Padding = new Thickness(8), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1) };
            cell[!Border.BorderBrushProperty] = ChatLook.Res(line.Chosen ? "Accent" : "Line");
            if (narrow)
            {
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                Grid.SetRow(cell, k);
            }
            else
            {
                grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
                Grid.SetColumn(cell, k);
            }
            grid.Children.Add(cell);
        }
        var all = Stack(8, grid);
        var lines = sides.Select(s => _vm.Lines[s.Index]).ToList();
        if (!_vm.Answering && lines.Count == 2 && lines.All(l => !l.Streaming && l.Problem is null && l.Text.Length > 0))
        {
            var beam = ChatLook.Button(Names.Beam(group), _t("chat.compare.beam.go"), ChatLook.Text("✦ " + _t("chat.compare.beam.go"), LeafMetrics.Small, "AccentText", FontWeight.SemiBold), "chip",
                () => { if (CloudReady(() => _vm.Beam(group)) && !_vm.Beam(group)) Say("chat.compact.busy"); });
            beam.HorizontalAlignment = HorizontalAlignment.Center;
            all.Children.Add(beam);
        }
        all.MaxWidth = Math.Max(BarWidth, Math.Min(BarWidth * 1.5, Bounds.Width - 40));
        return all;
    }
}
