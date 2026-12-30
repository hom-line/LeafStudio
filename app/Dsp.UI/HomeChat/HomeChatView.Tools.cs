using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.45 (spec 3.5, U4 A): a tool call in the conversation. Read-only ones are one line ("已查詢：專案內容", opened: what the model asked
/// and what it got); R2 and R3 are a card that says what will be done, to which files, whether anything of the person's changes and whether it
/// can be taken back, with 不同意 and 同意.</summary>
public sealed partial class HomeChatView
{
    public static partial class Names
    {
        public static string ToolLine(int i) => "HomeChatTool" + N(i);
        public static string ToolYes(int i) => "HomeChatToolYes" + N(i);
        public static string ToolNo(int i) => "HomeChatToolNo" + N(i);
        // S6.70: the keys of a card, 改指令再問, its boxes, the line of keys; /guide's sample card
        public static string ToolKeys(int i) => "HomeChatToolKeys" + N(i);
        public static string ToolEdit(int i) => "HomeChatToolEdit" + N(i);
        public static string ToolEditBox(int i) => "HomeChatToolEditBox" + N(i);
        public static string ToolReason(int i) => "HomeChatToolReason" + N(i);
        public static string ToolHint(int i) => "HomeChatToolHint" + N(i);
        public const string Guide = "HomeChatGuide", GuideSaid = "HomeChatGuideSaid", GuideClose = "HomeChatGuideClose", Waiting = "HomeChatWaiting", WaitingRow = "HomeChatWaitingRow", SlashGuide = "HomeChatSlashGuide";
        public static string ToolMore(int i) => "HomeChatToolMore" + N(i);
        public static string ToolExact(int i) => "HomeChatToolExact" + N(i);
        public static string SlashTool(int i) => "HomeChatSlashTool" + N(i);
        public static string ToolFile(int i) => "HomeChatToolFile" + N(i);
        public const string ToolProject = "HomeChatToolProject", ToolFrom = "HomeChatToolFrom", ToolTo = "HomeChatToolTo", ToolQuery = "HomeChatToolQuery",
            ToolName = "HomeChatToolName", ToolRun = "HomeChatToolRun", ToolCancel = "HomeChatToolCancel";
    }

    private int _toolForm;

    /// <summary>S6.45 (U5 A): a tool command's small form: the project, the files that fit (or the words to find), then 執行: the same card and
    /// bridge as the model's calls, without the model.</summary>
    internal void PickTool(string command, string action) => Run(() => PickToolNow(command, action));

    private static readonly string[] PictureKinds = [".png", ".jpg", ".jpeg", ".bmp", ".webp", ".tif", ".tiff", ".gif"];

    private static bool Fits(string command, string name)
    {
        string ext = Path.GetExtension(name).ToLowerInvariant();
        bool pdf = ext == ".pdf", picture = PictureKinds.Contains(ext);
        // agy S6.45 #5: 去背 reads PNG, JPEG and WebP only
        return command switch { "ocr" => pdf, "bg" => ext is ".png" or ".jpg" or ".jpeg" or ".webp", _ => pdf || picture };
    }

    internal async Task PickToolNow(string command, string action)
    {
        CloseOverlay();
        _slash.IsVisible = false;
        int turn = ++_toolForm;
        _slashForm.Children.Clear();
        _slashForm.Children.Add(ChatLook.Text("/" + command + "  " + _t("chat.tool.cmd." + command), LeafMetrics.Label, "Muted", FontWeight.SemiBold));
        // agy S6.45 #9: the setting 讓 Leaf Chat 使用工具 too
        if (!_vm.ToolsOn || _vm.Tools is not { } tools)
        {
            _slashForm.IsVisible = false;
            Say(_vm.Tools is { Ready: true } ? "chat.tool.form.offset" : "chat.tool.off");
            return;
        }
        var loading = ChatLook.Text(_t("chat.tool.form.loading"), LeafMetrics.Small, "Muted");
        _slashForm.Children.Add(loading);
        _slashForm.IsVisible = true;
        var listed = await _vm.Look("project.list", null, new System.Text.Json.Nodes.JsonObject());
        if (turn != _toolForm) return;
        var projects = (listed?["projects"] as System.Text.Json.Nodes.JsonArray ?? []).OfType<System.Text.Json.Nodes.JsonObject>()
            .Select(p => (Id: Guid.TryParse((string?)p["id"], out var g) ? g : Guid.Empty, Name: (string?)p["name"] ?? "")).Where(p => p.Id != Guid.Empty).ToList();
        _slashForm.Children.Remove(loading);
        if (projects.Count == 0)
        {
            _slashForm.Children.Add(ChatLook.Text(_t("chat.tool.form.noproject"), LeafMetrics.Small, "Muted", wrap: true));
            _slashForm.Children.Add(SmallButton(Names.ToolCancel, _t("chat.home.cancel"), _t("chat.home.cancel"), () => { _toolForm++; _slashForm.IsVisible = false; }));
            return;
        }
        var pick = new ComboBox { Name = Names.ToolProject, ItemsSource = projects.Select(p => p.Name).ToList(), HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(pick, _t("chat.tool.form.project"));
        int start = tools.CurrentProject is { } current && projects.FindIndex(p => p.Id == current) is var at and >= 0 ? at : 0;
        _slashForm.Children.Add(new StackPanel { Spacing = 2, Children = { ChatLook.Text(_t("chat.tool.form.project"), LeafMetrics.Small, "Muted"), pick } });
        var files = new StackPanel { Spacing = 2 };
        var chosen = new List<(Guid Id, string Name)>();
        var body = new StackPanel { Spacing = 6 };
        TextBox? query = null, name = null;
        NumericUpDown? from = null, to = null;
        if (command == "find")
        {
            query = new TextBox { Name = Names.ToolQuery, PlaceholderText = _t("chat.tool.form.query"), MaxLength = 200 };
            AutomationProperties.SetName(query, _t("chat.tool.form.query"));
            body.Children.Add(query);
        }
        else
        {
            body.Children.Add(ChatLook.Text(_t("chat.tool.form.files") + (command == "merge" ? "（" + _t("chat.tool.form.order") + "）" : ""), LeafMetrics.Small, "Muted", wrap: true));
            body.Children.Add(new ScrollViewer { Content = files, MaxHeight = 200 });
            if (command == "ocr")
            {
                from = new NumericUpDown { Name = Names.ToolFrom, Minimum = 1, Maximum = 100000, Value = 1, Increment = 1, FormatString = "0", Width = 120 };
                to = new NumericUpDown { Name = Names.ToolTo, Minimum = 1, Maximum = 100000, Value = 1, Increment = 1, FormatString = "0", Width = 120 };
                AutomationProperties.SetName(from, _t("chat.tool.form.pages") + " 1");
                AutomationProperties.SetName(to, _t("chat.tool.form.pages") + " 2");
                body.Children.Add(new StackPanel { Spacing = 2, Children = { ChatLook.Text(_t("chat.tool.form.pages"), LeafMetrics.Small, "Muted"),
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { from, ChatLook.Text("～", LeafMetrics.Body), to } } } });
            }
            if (command is "bg" or "merge")
            {
                name = new TextBox { Name = Names.ToolName, PlaceholderText = _t("chat.tool.form.name"), MaxLength = 120 };
                AutomationProperties.SetName(name, _t("chat.tool.form.name"));
                body.Children.Add(name);
            }
        }
        _slashForm.Children.Add(body);
        async Task Fill()
        {
            int mine = ++_toolForm;
            files.Children.Clear();
            chosen.Clear();
            if (command == "find" || pick.SelectedIndex < 0) return;
            files.Children.Add(ChatLook.Text(_t("chat.tool.form.loading"), LeafMetrics.Small, "Muted"));
            var content = await _vm.Look("project.content.list", projects[pick.SelectedIndex].Id,
                new System.Text.Json.Nodes.JsonObject { ["kinds"] = new System.Text.Json.Nodes.JsonArray("source"), ["limit"] = 100 });
            if (mine != _toolForm) return;
            files.Children.Clear();
            // agy S6.45 #10: two files of the same name in different folders are told apart by their folder
            var items = (content?["items"] as System.Text.Json.Nodes.JsonArray ?? []).OfType<System.Text.Json.Nodes.JsonObject>()
                .Select(o => (Id: Guid.TryParse((string?)o["id"], out var g) ? g : Guid.Empty, Name: (string?)o["name"] ?? "", Path: (string?)o["relativePath"] ?? ""))
                .Where(o => o.Id != Guid.Empty && Fits(command, o.Name)).ToList();
            var twice = items.GroupBy(o => o.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var shownItems = items.Select((o, n) => (o.Id, Name: !twice.Contains(o.Name) ? o.Name : o.Path.Length > 0 ? o.Path : o.Name + " (" + (n + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) + ")")).ToList();
            if (items.Count == 0) files.Children.Add(ChatLook.Text(_t("chat.tool.form.none"), LeafMetrics.Small, "Muted"));
            for (int i = 0; i < shownItems.Count; i++)
            {
                var item = shownItems[i];
                if (command == "merge")
                {
                    var box = new CheckBox { Name = Names.ToolFile(i), Content = item.Name };
                    AutomationProperties.SetName(box, item.Name);
                    box.IsCheckedChanged += (_, _) =>
                    {
                        chosen.RemoveAll(c => c.Id == item.Id);
                        if (box.IsChecked == true) chosen.Add(item);
                    };
                    files.Children.Add(box);
                }
                else
                {
                    var radio = new RadioButton { Name = Names.ToolFile(i), Content = item.Name, GroupName = "HomeChatToolFiles" };
                    AutomationProperties.SetName(radio, item.Name);
                    radio.IsCheckedChanged += (_, _) =>
                    {
                        if (radio.IsChecked != true) return;
                        chosen.Clear();
                        chosen.Add(item);
                    };
                    files.Children.Add(radio);
                }
            }
        }
        pick.SelectedIndex = start;
        pick.SelectionChanged += (_, _) => Run(Fill);
        var run = ChatLook.Button(Names.ToolRun, _t("chat.tool.form.run"), ChatLook.Text(_t("chat.tool.form.run"), LeafMetrics.Small + 1, "OnAccent", FontWeight.SemiBold), "primary", () =>
        {
            if (pick.SelectedIndex < 0) return;
            var project = projects[pick.SelectedIndex].Id;
            var input = new System.Text.Json.Nodes.JsonObject();
            string said = "/" + command;
            string? fileName = name?.Text?.Trim() is { Length: > 0 } n ? n : null;
            switch (command)
            {
                case "find":
                    string q = query?.Text?.Trim() ?? "";
                    if (q.Length == 0) return;
                    input["query"] = q;
                    said += " " + q;
                    break;
                case "merge":
                    if (chosen.Count < 2) return;
                    // agy S6.45 #10: actions.json takes at most 50
                    if (chosen.Count > 50) { Say("chat.tool.form.toomany"); return; }
                    input["sourceIds"] = new System.Text.Json.Nodes.JsonArray([.. chosen.Select(c => (System.Text.Json.Nodes.JsonNode)c.Id.ToString("D"))]);
                    said += " " + string.Join("、", chosen.Select(c => c.Name));
                    break;
                default:
                    if (chosen.Count != 1) return;
                    input["sourceId"] = chosen[0].Id.ToString("D");
                    said += " " + chosen[0].Name;
                    if (command == "ocr")
                    {
                        int first = (int)(from?.Value ?? 1), last = Math.Max(first, (int)(to?.Value ?? first));
                        (input["mode"], input["firstPage"], input["lastPage"]) = ("ocr", first, last);
                    }
                    break;
            }
            if (fileName is not null) input["fileName"] = fileName;
            // agy S6.45 #10: while an answer goes on the form stays as it is
            if (_vm.Answering) { Say("chat.tool.form.busy"); return; }
            if (!_vm.RunTool(action, project, input, said)) { Say(_vm.ToolsOn ? "chat.tool.form.busy" : "chat.tool.off"); return; }
            _toolForm++;
            _slashForm.IsVisible = false;
            _input.Text = "";
        });
        _slashForm.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { run, SmallButton(Names.ToolCancel, _t("chat.home.cancel"), _t("chat.home.cancel"), () => { _toolForm++; _slashForm.IsVisible = false; }) },
        });
        await Fill();
    }

    private Control ToolLine(int i, ChatLine line)
    {
        string what = _t("chat.tool.a." + line.Tool);
        if (what.StartsWith("chat.tool.a.", StringComparison.Ordinal)) what = line.Tool;
        string state = _t("chat.tool.s." + line.ToolState);
        bool asking = line.ToolState == "asking";
        string title = string.Format(System.Globalization.CultureInfo.CurrentCulture, _t(line.Risk is "R0" ? "chat.tool.read" : "chat.tool.do"), what);
        var head = new DockPanel { LastChildFill = true };
        // S6.70: the reason of a 不同意, the command written in place of this one
        string why = line.ToolSummary.Length == 0 || line.Risk == "R0" ? ""
            : line.ToolState is "failed" or "done" ? "（" + line.ToolSummary + "）"
            : line.ToolState == "denied" ? "（" + _t("chat.card.reason.said") + line.ToolSummary + "）" : "";
        var stateText = ChatLook.Text(state + why,
            LeafMetrics.Small, line.ToolState is "failed" ? "Red" : line.ToolState is "done" ? "AccentText" : "Muted");
        DockPanel.SetDock(stateText, Dock.Right);
        head.Children.Add(stateText);
        head.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Children = { ChatIcons.Of(line.Risk is "R0" or "R1" ? "search" : "bolt", 15, asking ? "Accent" : "Muted"), ChatLook.Text(title, LeafMetrics.Small, "Text", FontWeight.SemiBold) },
        });
        var parts = new StackPanel { Spacing = 6, Children = { head } };
        // agy S6.45 #2: in which project; said plainly when it is not the open one
        if (line.ToolProject.Length > 0)
            parts.Children.Add(ChatLook.Text(string.Format(System.Globalization.CultureInfo.CurrentCulture, _t("chat.tool.project"), line.ToolProject)
                + (line.ToolElsewhere && line.Risk != "R0" ? "　" + _t("chat.tool.elsewhere") : ""), LeafMetrics.Small, line.ToolElsewhere && line.Risk != "R0" ? "Red" : "Muted", wrap: true));
        // S6.49 (W8, W9 A): a command or an MCP call: what exactly runs is on the card itself, with what it can do
        if (line.Tool is "cli.run" or "mcp.call")
        {
            parts.Children.Add(ChatLook.Text(_t(line.Tool == "cli.run" ? "chat.cli.warn" : "chat.mcp.warn"), LeafMetrics.Small, "Red", wrap: true));
            var exact = new SelectableTextBlock
            {
                Name = Names.ToolExact(i), Text = line.ToolInput, TextWrapping = TextWrapping.Wrap, FlowDirection = FlowDirection.LeftToRight, FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"),
                [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small),
            };
            exact[!TextBlock.ForegroundProperty] = ChatLook.Res("Text");
            parts.Children.Add(new ScrollViewer { Content = exact, MaxHeight = 200 });
        }
        // S6.LH4 (6): what the model would have remembered, where, and why
        else if (line.Tool == ChatMemoryTool.Action)
        {
            int cut = line.ToolInput.IndexOf("\n\n", StringComparison.Ordinal);
            string about = cut >= 0 ? line.ToolInput[..cut] : "", words = cut >= 0 ? line.ToolInput[(cut + 2)..] : line.ToolInput;
            var said = ChatLook.Text("「" + words + "」", LeafMetrics.Body, "Text", FontWeight.SemiBold, wrap: true);
            said.Name = Names.ToolExact(i);
            parts.Children.Add(said);
            foreach (string part in about.Split('\n', StringSplitOptions.RemoveEmptyEntries)) parts.Children.Add(ChatLook.Text(part, LeafMetrics.Small, "Muted", wrap: true));
            if (asking) parts.Children.Add(ChatLook.Text(_t("chat.mem.card.later"), LeafMetrics.Small, "Muted", wrap: true));
        }
        // S6.LH5 (G11 A): a cloud model would be given the 工作台's files: where they would go, once in a conversation
        else if (line.Tool == ChatWorkbenchTools.ReadAction)
        {
            var said = ChatLook.Text(line.ToolInput, LeafMetrics.Body, "Red", FontWeight.SemiBold, wrap: true);
            said.Name = Names.ToolExact(i);
            parts.Children.Add(said);
        }
        // S6.51: an undo adds nothing: the card says what it takes back (or that this is not known)
        else if (line.Tool == ChatToolCatalog.Undo)
        {
            parts.Children.Add(line.UndoTool.Length > 0
                ? ChatLook.Text(UndoSaid(line), LeafMetrics.Body, "Text", FontWeight.SemiBold, wrap: true)
                : ChatLook.Text(_t("chat.tool.undo.unknown"), LeafMetrics.Small, "Red", wrap: true));
            // agy S6.51b #6: an extraction is stopped, not taken back; nothing is promised of what is not known
            if (line.UndoTool.Length > 0) parts.Children.Add(ChatLook.Text(_t(line.UndoTool == "extract.start" ? "chat.tool.why.undo.run" : "chat.tool.why.undo"), LeafMetrics.Small, "Muted", wrap: true));
        }
        else if (asking || line.Risk is "R2" or "R3")
        {
            parts.Children.Add(ChatLook.Text(_t("chat.tool.why." + (line.Risk == "R3" ? "r3" : "r2")), LeafMetrics.Small, "Muted", wrap: true));
            if (Targets(line.ToolInput) is { Length: > 0 } targets) parts.Children.Add(ChatLook.Text(_t("chat.tool.targets") + targets, LeafMetrics.Small, "Muted", wrap: true));
        }
        var more = new SelectableTextBlock
        {
            Text = _t("chat.tool.input") + "\n" + line.ToolInput + (line.ToolOutput.Length > 0 ? "\n\n" + _t("chat.tool.output") + "\n" + line.ToolOutput : ""),
            TextWrapping = TextWrapping.Wrap, FlowDirection = FlowDirection.LeftToRight, FontFamily = new FontFamily("Consolas, Cascadia Mono, monospace"), [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Label),
        };
        more[!TextBlock.ForegroundProperty] = ChatLook.Res("Muted");
        var expander = new Expander
        {
            Name = Names.ToolMore(i), Header = _t("chat.tool.more"), Content = new ScrollViewer { Content = more, MaxHeight = 220 }, IsExpanded = false,
            HorizontalAlignment = HorizontalAlignment.Stretch, CornerRadius = new CornerRadius(10),
        };
        // agy S6.45 #12: each card's 細節 says whose
        AutomationProperties.SetName(expander, _t("chat.tool.more") + "：" + what + " " + (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture));
        parts.Children.Add(expander);
        // S6.LH3 (D9 A): interjected while the card waits: it goes to the model after 同意 or with 不同意
        if (asking && _vm.Queued.Where(q => q.Steer).Select(q => q.Text).ToList() is { Count: > 0 } steer)
        {
            var note = ChatLook.Text(string.Format(System.Globalization.CultureInfo.CurrentCulture, _t("chat.steer.oncard"), ChatSteer.Joined(steer)), LeafMetrics.Small, "AccentText", wrap: true);
            note.Name = Names.SteerOnCard(i);
            parts.Children.Add(note);
        }
        if (asking)
        {
            if (line.Tool == ChatToolCatalog.Undo) what = line.UndoTool.Length > 0 ? UndoSaid(line) : what + "：" + _t("chat.tool.undo.unknown");
            parts.Children.Add(CardChoices(i, line, what, ActsOf(line), CommandOf(line)));          // S6.70 (spec 3.3)
        }
        var box = new Border
        {
            Name = Names.ToolLine(i), Child = parts, Padding = new Thickness(12, 8), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1),
            MaxWidth = BarWidth, HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        box[!Border.BackgroundProperty] = ChatLook.Res(asking ? "AccentSoft" : "Raised");
        box[!Border.BorderBrushProperty] = ChatLook.Res(asking ? "Accent" : "Line");
        AutomationProperties.SetName(box, title + "，" + state);
        return box;
    }

    /// <summary>S6.51: what an undo takes back, as its card says it.</summary>
    private string UndoSaid(ChatLine line)
    {
        string did = _t("chat.tool.a." + line.UndoTool);
        return line.UndoName.Length > 0 ? string.Format(System.Globalization.CultureInfo.CurrentCulture, _t("chat.tool.undo.what"), did, line.UndoName)
            : string.Format(System.Globalization.CultureInfo.CurrentCulture, _t("chat.tool.undo.noname"), did);
    }

    /// <summary>The names and IDs the call is about, from its input (fileName, ids), for the card.</summary>
    private static string Targets(string input)
    {
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(input) is not System.Text.Json.Nodes.JsonObject o) return "";
            var said = new List<string>();
            foreach (var (k, v) in o)
            {
                if (v is System.Text.Json.Nodes.JsonArray a && k.EndsWith("Ids", StringComparison.Ordinal)) said.Add(a.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " × " + k[..^3]);
                else if (v is System.Text.Json.Nodes.JsonValue && k is "fileName" or "title" or "format" or "sourceId" or "noteId") said.Add(k + " " + v.ToString());
                else if (k == "operations" && v is System.Text.Json.Nodes.JsonArray ops) said.Add(ops.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + " × operation");
            }
            return string.Join("、", said);
        }
        catch (System.Text.Json.JsonException) { return ""; }
    }
}
