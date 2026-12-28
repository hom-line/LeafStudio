extern alias leafcore;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using Avalonia.Interactivity;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;
using leafcore::Leaf.Bridge;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.67 T660-: Leaf Chat's title bar and node rail (spec _handoff/S6_67_PHASE2_CHAT_SPEC_zh_TW.md, J1-J7 A).</summary>
internal static partial class Program
{
    /// <summary>A saved conversation of <paramref name="questions"/> questions, each answered with a few lines.</summary>
    private static ChatConversation S667Long(int questions, string folder = "") => new(Guid.NewGuid(), "長對話", DateTimeOffset.Now,
        [.. Enumerable.Range(0, questions).SelectMany(i => new[]
        {
            new ChatTurn("user", $"第 {i + 1} 題：這個段落要怎麼整理？"),
            new ChatTurn("assistant", string.Join("\n\n", Enumerable.Range(0, 3).Select(p => $"第 {i + 1} 題的回答，第 {p + 1} 段。" + new string('字', 60)))),
        })], folder);

    private static ScrollViewer S667Scroll(ShellView view) => (ScrollViewer)Named<StackPanel>(view, HN.Lines).Parent!;

    private static bool S667AtEnd(ScrollViewer s) => s.Offset.Y >= s.Extent.Height - s.Viewport.Height - 3;

    /// <summary>Opens <paramref name="c"/>: the longest pause until the newest line shows, until all are drawn, and while scrolled from the top to the end
    /// one screen at a time.</summary>
    private static (double Open, double Fill, double Scroll) S667Through(ShellViewModel vm, ShellView view, ChatConversation c)
    {
        double before = _maxUiSlice;
        _maxUiSlice = 0;
        var sync = Stopwatch.StartNew();
        True(vm.HomeChat.Open(c), "opened");
        double itself = sync.Elapsed.TotalSeconds;          // codex667 #11: the open itself is a pause too
        Pump(() => S621Has(view, HN.Line(vm.HomeChat.Lines.Count - 1)), 60);          // S6.68: the last line (side by side: more lines than turns)
        double opened = Math.Max(itself, _maxUiSlice);
        _maxUiSlice = 0;
        var scroll = S667Scroll(view);
        Pump(() => S621Has(view, HN.Line(0)), 60);
        Pump(() => S667AtEnd(scroll));
        double filled = _maxUiSlice;
        True(S667AtEnd(scroll), "while the older lines were drawn it stayed at the newest");
        _maxUiSlice = 0;
        scroll.Offset = new Vector(0, 0);
        Pump(() => true);
        while (scroll.Offset.Y < scroll.Extent.Height - scroll.Viewport.Height - 1)
        {
            scroll.Offset = new Vector(0, scroll.Offset.Y + scroll.Viewport.Height);
            Pump(() => true);
        }
        double scrolled = _maxUiSlice;
        _maxUiSlice = Math.Max(before, Math.Max(opened, Math.Max(filled, scrolled)));
        return (opened, filled, scrolled);
    }

    private static HomeChatView S667Home(ShellView view) => view.GetVisualDescendants().OfType<HomeChatView>().Single();

    /// <summary>T660 (spec 2.5, the user's choice A): 1,000 messages are opened, drawn and scrolled through with no pause of 1.5 s; the newest show at
    /// once, the older ones after; it stays at the newest, and a question jumped to stays at the top while the ones above it are drawn.</summary>
    private static void T660LongConversation()
    {
        var (window, vm, view) = S642Open(NewDir("s667-chat"), () => null);
        try
        {
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar));
            var (open, fill, scroll) = S667Through(vm, view, S667Long(500));
            Console.WriteLine($"  note: T660 1,000 messages: open {open:0.000}s, drawn {fill:0.000}s, scrolled {scroll:0.000}s");
            Measurements["s667_open_1000_s"] = Math.Round(open, 3);
            Measurements["s667_fill_1000_s"] = Math.Round(fill, 3);
            Measurements["s667_scroll_1000_s"] = Math.Round(scroll, 3);
            True(open < 1.5 && fill < 1.5 && scroll < 1.5, $"open {open:0.000} s, drawn {fill:0.000} s, scrolled {scroll:0.000} s");
            // the same without the rail (spec 6)
            S667Home(view).RailShown = false;
            var (open0, fill0, scroll0) = S667Through(vm, view, S667Long(500));
            S667Home(view).RailShown = true;
            Console.WriteLine($"  note: T660 without the rail: open {open0:0.000}s, drawn {fill0:0.000}s, scrolled {scroll0:0.000}s");
            Measurements["s667_open_1000_norail_s"] = Math.Round(open0, 3);
            Measurements["s667_scroll_1000_norail_s"] = Math.Round(Math.Max(fill0, scroll0), 3);
            True(open0 < 1.5 && fill0 < 1.5 && scroll0 < 1.5, "without the rail too");

            // again, and at once to question 300 while the ones above it are still being drawn
            var c = S667Long(500);
            True(vm.HomeChat.Open(c), "opened again");
            Pump(() => S621Has(view, HN.Line(999)));
            True(!S621Has(view, HN.Line(0)) && !S621Has(view, HN.Line(500)), "the older lines come after the newest");
            var home = S667Home(view);
            home.GoTo(598);
            Pump(() => true);
            var sv = S667Scroll(view);
            var lines = Named<StackPanel>(view, HN.Lines);
            double Gap() => Named<Border>(view, HN.Line(598)).TranslatePoint(default, lines)!.Value.Y - sv.Offset.Y;
            True(Math.Abs(Gap()) < 40, "question 300 at the top: " + Gap());
            Pump(() => S621Has(view, HN.Line(0)), 60);
            Pump(() => true);
            True(Math.Abs(Gap()) < 40, "it stayed there while the ones above were drawn: " + Gap());
        }
        finally { Close(window, vm); }
    }

    /// <summary>T661 (spec 3.1): the title bar: 資料夾 › 標題; renamed in place (Enter keeps, Esc does not, empty: the first question again); saved and shown in
    /// the list; also from 指令.</summary>
    private static void T661TitleBar()
    {
        string chat = NewDir("s667-chat");
        var model = new S642Model { Wait = 60 };
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar));
            True(!Named<Border>(view, HN.Crumb).IsVisible, "no conversation: no title bar");
            var c = S667Long(4, "作業") with { Title = "長對話" };
            True(vm.HomeChat.Open(c), "opened");
            Pump(() => Named<Border>(view, HN.Crumb).IsVisible);
            string Text(string name) => Named<TextBlock>(view, name).Text!.Trim('\u2068', '\u2069');
            Eq(("作業", "長對話"), (Text(HN.CrumbFolder), view.GetVisualDescendants().OfType<Button>().Single(b => b.Name == HN.CrumbTitle).GetVisualDescendants().OfType<TextBlock>().First().Text!.Trim('\u2068', '\u2069')), "資料夾 › 標題");
            True(Named<TextBlock>(view, HN.CrumbFolder).Text!.StartsWith('\u2068'), "a name keeps its own direction");

            S621Click(view, HN.CrumbTitle);
            var box = Named<TextBox>(view, HN.CrumbEdit);
            True(box.IsVisible && box.Text == "長對話", "it becomes a box with the name");
            box.Text = "不要這個";
            box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Escape });
            Pump(() => true);
            Eq(("長對話", false), (vm.HomeChat.Title, box.IsVisible), "Esc: nothing changes");

            S621Click(view, HN.CrumbTitle);
            box.Text = "整理  掃描檔\n的流程";
            box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
            Pump(() => Directory.GetFiles(chat, "*.json", SearchOption.AllDirectories).Length == 1);
            Eq(("整理  掃描檔 的流程", true), (vm.HomeChat.Title, vm.HomeChat.Named), "Enter keeps it");
            Pump(() => File.ReadAllText(Directory.GetFiles(chat, "*.json", SearchOption.AllDirectories)[0]).Contains("整理  掃描檔 的流程", StringComparison.Ordinal));
            Pump(() => S621Has(view, HN.Item(0)) && view.GetVisualDescendants().OfType<Control>().Any(x => x.Name == HN.Item(0) && ToolTip.GetTip(x) is string tip && tip.StartsWith("整理", StringComparison.Ordinal)));

            // empty: the first question is its name again
            vm.Actions.Run("home.rename");
            Pump(() => box.IsVisible);
            box.Text = "  ";
            box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
            Pump(() => !vm.HomeChat.Named);
            Eq("第 1 題：這個段落要怎麼整理？", vm.HomeChat.Title, "the first question again");

            // the place where the person reads stays (codex667 #8)
            var sv = S667Scroll(view);
            sv.Offset = new Vector(0, 0);
            Pump(() => true);
            vm.Actions.Run("home.rename");
            box.Text = "讀到一半";
            box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
            Pump(() => vm.HomeChat.Title == "讀到一半");
            Pump(() => true);
            True(sv.Offset.Y < 1, "a new name does not scroll to the end: " + sv.Offset.Y);

            // while an answer comes it is written at once (codex667 #2, #3); a new conversation then does not lose it
            string file = Directory.GetFiles(chat, "*.json", SearchOption.AllDirectories)[0];
            S642Say(view, "再一題");
            Pump(() => vm.HomeChat.Answering);
            vm.Actions.Run("home.rename");
            box.Text = "回答時改的";
            box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Enter });
            Pump(() => File.ReadAllText(file).Contains("回答時改的", StringComparison.Ordinal));
            vm.Actions.Run("home.new");
            Pump(() => !vm.HomeChat.Answering);
            Pump(() => File.ReadAllText(file).Contains("回答時改的", StringComparison.Ordinal));
            True(vm.HomeChat.Open(new ChatHistory(chat).Load(c.Id)!), "back to it");
            Pump(() => Named<Border>(view, HN.Crumb).IsVisible);
            Eq("回答時改的", vm.HomeChat.Title, "the name stayed");

            // a new name never costs old turns (codex667 2nd #2): too big, nothing is written
            var history = new ChatHistory(NewDir("s667-big"));
            var big = new ChatConversation(Guid.NewGuid(), "大", DateTimeOffset.Now, [new ChatTurn("user", "問"), new ChatTurn("assistant", new string('a', 1000))]);
            True(history.Save(big), "saved");
            string bigFile = Directory.GetFiles(history.Folder, "*.json")[0];
            big = big with { Turns = [big.Turns[0], new ChatTurn("assistant", new string('a', 1000 + (int)(ChatHistory.MaxFileBytes - new FileInfo(bigFile).Length) - 60))] };
            True(history.Save(big) && new FileInfo(bigFile).Length > ChatHistory.MaxFileBytes - 120, "nearly full: " + new FileInfo(bigFile).Length);
            True(!history.Update(big.Id, d => d with { Title = new string('名', 80), Named = true }, trim: false), "too big with the name: not written");
            Eq((2, "大"), (history.Load(big.Id)!.Turns.Count, history.Load(big.Id)!.Title), "the turns and the old name are there");

            // Esc in 專注模式: the name first (codex667 #9)
            vm.Actions.Run("home.rename");
            Pump(() => box.IsVisible);
            box.Text = "不要";
            view.GetVisualDescendants().OfType<Button>().First(b => b.Name == HN.RailFocus).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => true);
            vm.Actions.Run("home.rename");
            Pump(() => box.IsVisible);
            box.Text = "不要";
            box.Focus();
            box.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Escape, Source = box });
            Pump(() => true);
            Eq(("回答時改的", false), (vm.HomeChat.Title, box.IsVisible), "Esc took back the name");

            // a new conversation has no title bar until something is said
            vm.Actions.Run("home.new");
            Pump(() => !Named<Border>(view, HN.Crumb).IsVisible);
        }
        finally { Close(window, vm); }
    }

    /// <summary>T662 (spec 3.2): the node rail: none under 3 questions; Leaf Stem's 15 around the one shown; a click goes to the question, a double
    /// click to the top or the end; 上一題、下一題 from the arrows and 指令.</summary>
    private static void T662NodeRail()
    {
        var (window, vm, view) = S642Open(NewDir("s667-chat"), () => null);
        try
        {
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar));
            True(vm.HomeChat.Open(S667Long(2)), "two questions");
            Pump(() => S621Has(view, HN.Line(3)));
            True(!Named<Grid>(view, HN.Nodes).IsVisible, "no rail for two questions");
            True(vm.HomeChat.Open(S667Long(30)), "thirty");
            Pump(() => S621Has(view, HN.Line(59)) && Named<Grid>(view, HN.Nodes).IsVisible);
            var rail = Named<Grid>(view, HN.Nodes);
            List<Button> Dots() => [.. rail.GetVisualDescendants().OfType<Button>().Where(b => b.Name!.StartsWith("HomeChatNode_", StringComparison.Ordinal))];
            Eq(15, Dots().Count, "Leaf Stem's window of 15");
            Eq(HN.Node(30), Dots()[^1].Name, "at the end: the last question is the last dot");
            True(((string)ToolTip.GetTip(Dots()[^1])!).Contains("第 30 題", StringComparison.Ordinal), "its words in the tip");

            var sv = S667Scroll(view);
            var lines = Named<StackPanel>(view, HN.Lines);
            double Top(int line) => Named<Border>(view, HN.Line(line)).TranslatePoint(default, lines)!.Value.Y - sv.Offset.Y;
            S621Click(view, HN.Node(20));
            True(Math.Abs(Top(38)) < 40, "a click: question 20 at the top: " + Top(38));
            Pump(() => Dots().Any(b => b.Name == HN.Node(20) && b.GetVisualDescendants().OfType<Border>().Any(d => d.Width == 10)));
            True(Dots().Count == 15 && Dots()[0].Name == HN.Node(13), "the window moved with it: " + Dots()[0].Name);

            vm.Actions.Run("home.turn.up");
            Pump(() => true);
            True(Math.Abs(Top(36)) < 40, "上一題: 19");
            vm.Actions.Run("home.turn.down");
            vm.Actions.Run("home.turn.down");
            Pump(() => true);
            True(Math.Abs(Top(40)) < 40, "下一題 twice: 21");

            // a double click: the top half to the first, the bottom half to the newest
            // between the arrows (they come with the pointer) and the dots
            double first = Dots()[0].TranslatePoint(default, rail)!.Value.Y, last = Dots()[^1].TranslatePoint(new Point(0, Dots()[^1].Bounds.Height), rail)!.Value.Y;
            var near = rail.TranslatePoint(new Point(11, (20 + first) / 2), window)!.Value;
            foreach (var at in new[] { near, near })
            {
                window.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
                window.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
                Pump(() => true);
            }
            Pump(() => sv.Offset.Y < 1);
            var low = rail.TranslatePoint(new Point(11, (last + rail.Bounds.Height - 20) / 2), window)!.Value;
            foreach (var at in new[] { low, low })
            {
                window.MouseDown(at, MouseButton.Left, RawInputModifiers.None);
                window.MouseUp(at, MouseButton.Left, RawInputModifiers.None);
                Pump(() => true);
            }
            Pump(() => S667AtEnd(sv));

            // the arrows show while the pointer is over the rail, as Leaf Stem has it
            window.MouseMove(new Point(400, 300), RawInputModifiers.None);
            Pump(() => true);
            True(!Named<Button>(view, HN.NodeUp).IsVisible, "not over it: no arrows");
            window.MouseMove(rail.TranslatePoint(new Point(11, rail.Bounds.Height / 2), window)!.Value, RawInputModifiers.None);
            Pump(() => Named<Button>(view, HN.NodeUp).IsVisible);
            True(!Named<Button>(view, HN.NodeDown).IsVisible, "at the end: only up");
            S621Click(view, HN.NodeUp);
            bool Active(int n) => Dots().Any(b => b.Name == HN.Node(n) && b.GetVisualDescendants().OfType<Border>().Any(d => d.Width == 10));
            Pump(() => Active(29));
            bool Seen(int line) => Top(line) >= -1 && Top(line) < sv.Viewport.Height - 20;
            True(Seen(56), "question 29 can be seen: " + Top(56));
            // near the end the screen cannot put it at the top; up again still goes on (codex667 #6), and it is on the screen (2nd #12)
            S621Click(view, HN.NodeUp);
            Pump(() => Active(28));
            True(Seen(54), "question 28 can be seen: " + Top(54));
            S621Click(view, HN.NodeUp);
            Pump(() => Active(27));
            True(Seen(52), "question 27 can be seen: " + Top(52));
            // scrolled by the person: the place decides again (2nd #11)
            sv.Offset = new Vector(0, 0);
            Pump(() => Active(1));
        }
        finally { Close(window, vm); }
    }

    /// <summary>T663 (spec 6): the system prompt and the tool definitions are what they were (the model's scores stay comparable).</summary>
    private static void T663PromptUnchanged()
    {
        string prompts = string.Join("\u0000", ChatModelClient.Prompt, ChatModelClient.ToolPrompt, ChatModelClient.AgainPrompt, ChatModelClient.LastRoundPrompt, ChatModelClient.SpokenPrompt);
        string tools = ChatToolCatalog.Tools(BridgeContract.Actions.Append(BridgeContract.Undo)).ToJsonString();
        string Hash(string s) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(s)))[..16];
        Console.WriteLine($"  note: T663 prompts {Hash(prompts)}, tools {Hash(tools)}");
        Eq((S667Prompts, S667Tools), (Hash(prompts), Hash(tools)), "as in S6.64");
    }

    private const string S667Prompts = "F2333F8C24D03275", S667Tools = "45178AFC60463FD3";          // s5.1 after S6.64 (dbe05c4)

    /// <summary>S6.67 screenshots: the title bar and the node rail, in both colour sets, light and dark, Chinese and four right-to-left languages.</summary>
    /// <param name="folded">S6.69: 工具 and the five below folded, after a page was gone back from (上一頁 can be pressed).</param>
    private static void S667Shots(string dir, bool folded = false)
    {
        var (window, vm, view) = S642Open(NewDir("s667-shots"), () => null);
        try
        {
            (window.Width, window.Height) = (1280, 800);
            vm.Navigate(ShellViewModel.Home);
            Pump(() => S621Has(view, HN.Bar));
            True(vm.HomeChat.Open(S667Long(24, "作業") with { Title = "整理掃描檔的流程" }), "opened");
            Pump(() => S621Has(view, HN.Line(0)));
            S667Home(view).GoTo(20);
            if (folded)
            {
                vm.Navigate(ShellViewModel.SettingsKey);
                vm.Navigate(ShellViewModel.Home);
                Pump(() => S621Has(view, HN.Bar));
                Click(S669Button(view, HN.FoldTools));
                Click(S669Button(view, HN.FoldFoot));
            }
            void Shot(string name)
            {
                for (int i = 0; i < 6; i++)
                {
                    Pump(() => true);
                    AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                }
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                frame.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            foreach (string palette in ShellSettings.PaletteChoices)
            {
                vm.Prefs.Palette = palette;
                foreach (var (theme, variant) in new[] { ("light", Avalonia.Styling.ThemeVariant.Light), ("dark", Avalonia.Styling.ThemeVariant.Dark) })
                {
                    window.RequestedThemeVariant = variant;
                    foreach (string language in folded ? new[] { ShellText.Zh, "ar" } : new[] { ShellText.Zh, "ar", "he", "fa", "ur" })
                    {
                        vm.SetLanguage(language);
                        Pump(() => view.CurrentPage is HomeChatView { IsArrangeValid: true } && view.NavChips.Any(c => c.Key == ShellViewModel.Home && c.Label == vm.T("nav.home")));
                        Pump(() => S621Has(view, HN.Line(0)) && Named<Grid>(view, HN.Nodes).IsVisible);
                        S667Home(view).GoTo(20);
                        Shot($"{palette}-{theme}-{(language == ShellText.Zh ? "zh" : language)}");
                    }
                }
            }
        }
        finally
        {
            vm.Prefs.Palette = ShellSettings.PaletteLeaf;
            Close(window, vm);
        }
    }
}
