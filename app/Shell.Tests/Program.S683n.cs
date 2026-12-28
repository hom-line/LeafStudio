using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;
using FN = DuplexScanPDF.Shell.UI.HomeChat.FloatingChatPanel.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83n (spec _handoff/S6_83n_FLOATING_CHAT_SPEC_zh_TW.md, P1-P5, P7, P9 all A, the user 2026-12-26): Leaf Chat floating
/// over the pages. A fake model only; the cloud model's address is this computer's (nothing goes out). Only the tests' own temp folders.</summary>
internal static partial class Program
{
    private sealed record S683nWorld(Window Window, ShellViewModel Vm, ShellView View, S642Model Model, string Chat);

    private static S683nWorld S683nOpen(int wait = 5)
    {
        string chat = NewDir("s683n-chat");
        var model = new S642Model { Wait = wait };
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        vm.Prefs.Animations = ShellSettings.AnimationsOff;
        return new(window, vm, view, model, chat);
    }

    private static void S683nKey(Window w) => Press(w, Avalonia.Input.Key.L, PhysicalKey.L, RawInputModifiers.Control | RawInputModifiers.Shift);

    private static void S683nClick(Control root, string name) => Named<Button>(root, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void S683nAsk(FloatingChatPanel f, string text)
    {
        Named<TextBox>(f, FN.Input).Text = text;
        S683nClick(f, FN.Send);
    }

    /// <summary>T819 (P2, P4 A): Ctrl+Shift+L and the bar's button show it on the other pages; it stays when the page changes; Esc and
    /// the button hide it; the home page has Leaf Chat itself (no button, the key does nothing there, going home hides it); listed in 指令.</summary>
    private static void T819FloatEverywhere()
    {
        var w = S683nOpen();
        try
        {
            var button = Named<Button>(w.View, ShellView.FloatButtonName);
            False(button.IsVisible, "no button on the home page");
            S683nKey(w.Window);
            Pump(() => true);
            True(w.View.FloatingChat is null, "the key does nothing on the home page");
            True(w.Vm.Actions.All.Any(a => a.Id == "chat.float" && a.Keys.Contains("Ctrl+Shift+L")), "listed in 指令 and F1 with its key");
            True((ToolTip.GetTip(button) as string ?? "").Contains("Ctrl+Shift+L", StringComparison.Ordinal), "the key in its tooltip");

            foreach (string page in new[] { ShellViewModel.SettingsKey, ShellViewModel.HistoryKey, ShellViewModel.ExplorerKey, ShellViewModel.NotesKey })
            {
                w.Vm.Navigate(page);
                Pump(() => button.IsVisible, 5);
                if (w.View.FloatingChat is null) S683nKey(w.Window);
                Pump(() => w.View.FloatingChat is { IsEffectivelyVisible: true }, 5);
            }
            var f = w.View.FloatingChat!;
            w.Vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => true);
            True(ReferenceEquals(f, w.View.FloatingChat), "it stays when the page changes");
            Named<TextBox>(f, FN.Input).Focus();
            Pump(() => Named<TextBox>(f, FN.Input).IsKeyboardFocusWithin, 5);
            Press(w.Window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
            Pump(() => w.View.FloatingChat is null, 5);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => w.View.FloatingChat is not null, 5);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => w.View.FloatingChat is null, 5);
            S683nKey(w.Window);
            Pump(() => w.View.FloatingChat is not null, 5);
            w.Vm.Navigate(ShellViewModel.Home);
            Pump(() => w.View.FloatingChat is null && !button.IsVisible, 5);
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T820 (P1 A): dragged by its title it moves and stays inside the page; its place is kept; pinned it is a column at the
    /// right (the page beside it), and a new window opens it pinned again.</summary>
    private static void T820FloatPlace()
    {
        var w = S683nOpen();
        string data = w.Vm.Services.Settings.DataDirectory!;
        try
        {
            w.Vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => true);
            w.View.ShowFloatingChat();
            var f = w.View.FloatingChat!;
            Pump(() => f.Bounds.Width > 0, 5);
            var title = Named<Control>(f, FN.Title);
            var at = title.TranslatePoint(new Point(4, 4), w.Window) ?? throw new InvalidOperationException("not on screen");
            double right = f.Margin.Right;
            w.Window.MouseDown(at, MouseButton.Left);
            w.Window.MouseMove(at - new Point(120, 60), RawInputModifiers.LeftMouseButton);
            w.Window.MouseUp(at - new Point(120, 60), MouseButton.Left);
            Pump(() => true);
            True(f.Margin.Right > right + 100, "moved left: " + f.Margin.Right);
            var kept = FloatingChatPlace.Load(data);
            Eq(Math.Round(f.Margin.Right), Math.Round(kept.Right), "the place is kept");
            w.Window.MouseDown(at - new Point(120, 60), MouseButton.Left);
            w.Window.MouseMove(at + new Point(4000, 4000), RawInputModifiers.LeftMouseButton);
            w.Window.MouseUp(at + new Point(4000, 4000), MouseButton.Left);
            Pump(() => true);
            True(f.Margin.Right >= 0 && f.Margin.Bottom >= 0, "inside the page");

            S683nClick(f, FN.Pin);
            Pump(() => f.Pinned && Named<Border>(w.View, ShellView.FloatSideName).IsVisible, 5);
            True(ReferenceEquals(Named<Border>(w.View, ShellView.FloatSideName).Child, f), "a column at the right");
            True(FloatingChatPlace.Load(data).Pinned, "kept pinned");
            Eq(w.Vm.T("chat.float.unpin"), AutomationProperties.GetName(Named<Button>(f, FN.Pin)), "取消釘選");
        }
        finally { Close(w.Window, w.Vm); }

        // a new window: pinned again
        var (window, vm, view) = Open(Services(NotesEnv([], out _), data));
        try
        {
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => true);
            view.ShowFloatingChat();
            Pump(() => view.FloatingChat is { Pinned: true }, 5);
            S683nClick(view.FloatingChat!, FN.Pin);
            Pump(() => view.FloatingChat is { Pinned: false } && !Named<Border>(view, ShellView.FloatSideName).IsVisible, 5);
            False(FloatingChatPlace.Load(data).Pinned, "unpinned is kept too");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T821 (P3 A): what is asked in the floating chat is the home page's conversation; the answer comes in steps and the
    /// window does not wait; 在首頁開啟 goes there and hides it; 新對話 starts another.</summary>
    private static void T821FloatSameConversation()
    {
        var w = S683nOpen();
        try
        {
            w.Vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => true);
            w.View.ShowFloatingChat();
            var f = w.View.FloatingChat!;
            Pump(() => true);
            Named<TextBlock>(f, FN.Empty);
            S683nAsk(f, "浮動的問題");
            Pump(() => w.Vm.HomeChat is { Answering: false, Lines.Count: 2 } && w.Vm.HomeChat.Lines[1].Text.Length > 0, 10);
            Eq("浮動的問題", w.Vm.HomeChat.Lines[0].Text, "the home page's conversation");
            Eq("", Named<TextBox>(f, FN.Input).Text ?? "", "the box is empty again");
            Pump(() => Named<StackPanel>(f, FN.Lines).Children.Count == 2, 5);
            True(w.Model.Asked.Count == 1, "asked once");
            S683nClick(f, FN.Home);
            Pump(() => w.Vm.CurrentKey == ShellViewModel.Home && w.View.FloatingChat is null, 5);
            Pump(() => S642Line(w.View, 0) == "浮動的問題", 5);
            w.Vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => true);
            w.View.ShowFloatingChat();
            Pump(() => Named<StackPanel>(w.View.FloatingChat!, FN.Lines).Children.Count == 2, 5);
            S683nClick(w.View.FloatingChat!, FN.New);
            Pump(() => w.Vm.HomeChat.Lines.Count == 0, 5);
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T822 (P5 A): in the 工作台 the selection goes on a card with its lines, else the whole file; × takes it away; a long
    /// file is cut and the card says so; nothing is asked until 送出.</summary>
    private static void T822FloatCardsEditor()
    {
        string root = NewDir("t822");
        File.WriteAllText(Path.Combine(root, "a.txt"), "一\n二\n三\n四\n");
        File.WriteAllText(Path.Combine(root, "long.txt"), new string('x', 30_000));
        var b = S662Open(root);
        try
        {
            S661Do(b.W, b.W.OpenFile(b.Path("a.txt")));
            Pump(() => b.Editor.Document?.Text.Length > 0, 5);
            b.Editor.Select(2, 4);          // 二 and 三 with the line end after 三: lines 2-3
            b.View.ShowFloatingChat();
            var f = b.View.FloatingChat!;
            var chat = b.Vm.HomeChat;
            Pump(() => chat.Pending.Count == 1, 5);
            Eq("a.txt 第 2～3 行", chat.Pending[0].Name, "the lines chosen");
            Eq("二\n三\n", chat.Pending[0].Text, "what is selected");
            Pump(() => f.GetVisualDescendants().Any(c => c.Name == FN.Card(0)), 5);
            S683nClick(f, FN.Remove(0));
            Pump(() => chat.Pending.Count == 0 && !f.GetVisualDescendants().Any(c => c.Name == FN.Card(0)), 5);
            b.Editor.Select(0, 0);
            S683nClick(f, FN.Attach);
            Pump(() => chat.Pending.Count == 1, 5);
            Eq("a.txt", chat.Pending[0].Name, "no selection: the whole file");
            Eq("一\n二\n三\n四\n", chat.Pending[0].Text, "all of it");
            S683nClick(f, FN.Attach);
            Pump(() => true);
            Eq(1, chat.Pending.Count, "not twice");

            S661Do(b.W, b.W.OpenFile(b.Path("long.txt")));
            Pump(() => b.Editor.Document?.Text.Length == 30_000, 5);
            S683nClick(f, FN.Attach);
            Pump(() => chat.Pending.Count == 2, 5);
            True(chat.Pending[1].Text.EndsWith(ChatModelClient.Cut, StringComparison.Ordinal) && chat.Pending[1].Text.Length < 13_000, "cut");
            Pump(() => f.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("太長", StringComparison.Ordinal) == true), 5);
            Eq(0, chat.Lines.Count, "nothing asked before 送出");
        }
        finally { Close(b.Window, b.Vm); }
    }

    /// <summary>T823 (P5 A): an open note goes with its text; in 檔案總管 only the names and places of the files chosen; another page
    /// only its name; a page with nothing to attach says so.</summary>
    private static void T823FloatCardsPages()
    {
        var n = OpenNotes683l("t823");
        try
        {
            n.Notes.Open(n.Notes.VisibleCards.First(c => c.Title == "Work one"));
            Pump(() => n.Notes.Detail is { Pages.Count: > 0 }, 10);
            n.View.ShowFloatingChat();
            var chat = n.Vm.HomeChat;
            Pump(() => chat.Pending.Count == 1, 5);
            Eq("Work one", chat.Pending[0].Name, "the note");
            True(chat.Pending[0].Text.Contains("第一行", StringComparison.Ordinal), "its text: " + chat.Pending[0].Text);
            chat.Unattach(0);

            string folder = NewDir("t823-files");
            File.WriteAllText(Path.Combine(folder, "秘密.txt"), "內容不送");
            n.Vm.Navigate(ShellViewModel.ExplorerKey);
            Pump(() => n.Vm.Explorer is not null, 5);
            var go = n.Vm.Explorer!.Go(folder);
            Pump(() => go.IsCompleted && n.Vm.Explorer.Items.Count == 1, 10);
            n.Vm.Explorer.Select(n.Vm.Explorer.Items);
            S683nClick(n.View.FloatingChat!, FN.Attach);
            Pump(() => chat.Pending.Count == 1, 5);
            Eq("files", chat.Pending[0].Kind, "files");
            True(chat.Pending[0].Text.Contains("秘密.txt", StringComparison.Ordinal) && !chat.Pending[0].Text.Contains("內容不送", StringComparison.Ordinal), "the name, not what is in it");
            chat.Unattach(0);

            n.Vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => true);
            S683nClick(n.View.FloatingChat!, FN.Attach);
            Pump(() => chat.Pending.Count == 1, 5);
            Eq("", chat.Pending[0].Text, "another page: its name only");
            Pump(() => n.View.FloatingChat!.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == n.Vm.T("chat.float.nameonly")), 5);
        }
        finally { Close(n.Window, n.Vm); }
    }

    /// <summary>T824 (P5, P7 A): the model menu has the local models and the cloud ones; a cloud model shows the red line, which says the
    /// cards go too; without the network it says so and asks nothing; with it, the agreement comes first, here.</summary>
    private static void T824FloatCloud()
    {
        var w = S683nOpen();
        try
        {
            var chat = w.Vm.HomeChat;
            var cloud = new CloudModel("t824", "本機假雲端", "http://127.0.0.1:9/v1/chat/completions", "fake");
            chat.Network.Clouds.Add(cloud);
            w.Vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => true);
            w.View.ShowFloatingChat();
            var f = w.View.FloatingChat!;
            var menu = Named<ComboBox>(f, FN.Model);
            Pump(() => menu.ItemCount >= 1, 5);
            var item = menu.Items.Cast<object>().First(o => o.ToString()!.Contains("本機假雲端", StringComparison.Ordinal));
            menu.SelectedItem = item;
            Pump(() => chat.CloudNow is not null, 5);
            var red = Named<TextBlock>(f, FN.CloudBar);
            Pump(() => red.IsVisible && red.Text!.Contains("127.0.0.1", StringComparison.Ordinal), 5);
            chat.AttachPage(new ChatAttachment("x", "text", "y"));
            Pump(() => red.Text!.Contains(w.Vm.T("chat.float.cloud.cards"), StringComparison.Ordinal), 5);
            chat.Network.Allowed = false;
            S683nAsk(f, "雲端問題");
            Pump(() => true);
            Eq(w.Vm.T("chat.web.off"), Named<TextBlock>(f, FN.Note).Text, "the network is off: said");
            Eq(0, chat.Lines.Count, "nothing asked");
            chat.Network.Allowed = true;
            S683nClick(f, FN.Send);
            Pump(() => Named<Border>(f, FN.Consent).IsVisible, 5);
            Eq(0, chat.Lines.Count, "first the agreement");
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T825 (P2, P9 A): hidden while it answers, the answer is finished all the same; 複製 copies and a short line says so
    /// (with 減少動態效果 it does not fade); the cards' × says 已拿掉.</summary>
    private static void T825FloatAnswersHidden()
    {
        var w = S683nOpen(wait: 30);
        try
        {
            w.Vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => true);
            w.View.ShowFloatingChat();
            var f = w.View.FloatingChat!;
            S683nAsk(f, "收起來也回答");
            Pump(() => w.Vm.HomeChat.Answering, 5);
            w.View.HideFloatingChat();
            Pump(() => !w.Vm.HomeChat.Answering, 15);
            Eq(string.Concat(Enumerable.Range(0, 20).Select(i => "字" + i)), w.Vm.HomeChat.Lines[1].Text, "answered to the end");
            w.View.ShowFloatingChat();
            Pump(() => f.GetVisualDescendants().Any(c => c.Name == FN.Copy(1)), 5);
            S683nClick(f, FN.Copy(1));
            var toast = w.View.GetVisualDescendants().OfType<DuplexScanPDF.Shell.UI.Design.FadeToast>().First(t => t.Name == "ShellToast");
            Pump(() => toast.Text == w.Vm.T("chat.float.copied"), 5);
            False(toast.Fades, "減少動態效果: no fading");
            w.Vm.HomeChat.AttachPage(new ChatAttachment("y", "text", "z"));
            Pump(() => f.GetVisualDescendants().Any(c => c.Name == FN.Remove(0)), 5);
            S683nClick(f, FN.Remove(0));
            Pump(() => toast.Text == w.Vm.T("chat.float.removed"), 5);
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T826 (P4 A): a window opened with 另開視窗 has its own floating chat (Ctrl+Shift+L, Esc), the same conversation, not pinned.</summary>
    private static void T826FloatOtherWindow()
    {
        var w = S683nOpen();
        Window? other = null;
        try
        {
            other = w.View.OpenHistoryWindow();
            Pump(() => other.IsVisible, 5);
            S683nKey(other);
            Pump(() => w.View.FloatingChatIn(other) is not null, 5);
            var f = w.View.FloatingChatIn(other)!;
            False(Named<Button>(f, FN.Pin).IsVisible, "not pinned there");
            S683nAsk(f, "另一個視窗");
            Pump(() => w.Vm.HomeChat is { Answering: false, Lines.Count: 2 }, 10);
            Eq("另一個視窗", w.Vm.HomeChat.Lines[0].Text, "the same conversation");
            Named<TextBox>(f, FN.Input).Focus();
            Pump(() => true);
            Press(other, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
            Pump(() => w.View.FloatingChatIn(other) is null, 5);
            True(w.View.FloatingChat is null, "the main window's stays as it was");
        }
        finally { other?.Close(); Pump(() => true); Close(w.Window, w.Vm); }
    }
}
