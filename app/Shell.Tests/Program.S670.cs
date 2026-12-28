using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Design;
using DuplexScanPDF.Shell.UI.HomeChat;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.70 T669-: the cards answered with the keyboard, a reason, a command changed and asked again, 等你回答, /guide
/// (spec _handoff/S6_67_PHASE2_CHAT_SPEC_zh_TW.md 3.3, 3.4; J2, J5, J6, J7 A).</summary>
internal static partial class Program
{
    private static void S670Key(Window w, Avalonia.Input.Key key, PhysicalKey physical) => Press(w, key, physical);

    private static string _s670Chat = "";

    private static string S670Chat(HomeChatViewModel _) => _s670Chat;

    private static Border S670Keys(ShellView view, int at) => Named<Border>(view, HN.ToolKeys(at));

    /// <summary>A command card that waits (cli.run, the switch on).</summary>
    private static (Window Window, ShellViewModel Vm, ShellView View, HomeChatViewModel Hc, S643Model Model, S649Runner Runner) S670Open(string name)
    {
        string chat = _s670Chat = NewDir(name);
        var model = new S643Model { Wait = 5 };
        model.Part = (call, i) => i > 0 ? null : call % 2 == 1 ? S645Call(("cli_run", "{\"command\":\"Get-ChildItem\",\"shell\":\"powershell\"}")) : new ChatPart("完成", false);
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        Pump(() => S621Has(view, HN.Bar));
        var hc = vm.HomeChat;
        var runner = new S649Runner { Answer = r => new CommandResult(0, "", "") };
        hc.Runner = runner;
        hc.Tools = new S645Tools();
        hc.AllowCommands(true).GetAwaiter().GetResult();
        hc.SetCli("powershell", chat).GetAwaiter().GetResult();
        return (window, vm, view, hc, model, runner);
    }

    private static int S670Card(ShellView view, HomeChatViewModel hc)
    {
        Pump(() => hc.Lines.Any(l => l.Tool == "cli.run" && l.ToolState == "asking"));
        int at = hc.Lines.FindLastIndex(l => l.Tool == "cli.run" && l.ToolState == "asking");
        Pump(() => S621Has(view, HN.ToolKeys(at)));
        return at;
    }

    /// <summary>T669 (3.3; J5, J7 A): the card takes the keys when the input is empty; ↑↓ round; a number once chooses and twice does it; Esc and
    /// 不同意; E and a reason (to the model as data); Enter 同意; 3 changes the command, asked again on a new card; ImeProcessed and a typed input
    /// are not taken; Tab gives the keys to the card.</summary>
    private static void T669CardKeys()
    {
        var (window, vm, view, hc, model, runner) = S670Open("s670-keys");
        try
        {
            // the input empty: the card takes the keys
            S642Say(view, "看檔案");
            int at = S670Card(view, hc);
            var keys = S670Keys(view, at);
            Pump(() => keys.IsKeyboardFocusWithin);
            var card = hc.Lines[at];
            Eq(0, card.Choice, "同意 first");
            True(string.Join(" ", keys.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)).Contains("1  " + vm.T("chat.tool.yes"), StringComparison.Ordinal), "numbered");
            S670Key(window, Avalonia.Input.Key.Down, PhysicalKey.ArrowDown);
            Eq(1, card.Choice, "↓");
            S670Key(window, Avalonia.Input.Key.Up, PhysicalKey.ArrowUp);
            S670Key(window, Avalonia.Input.Key.Up, PhysicalKey.ArrowUp);
            Eq(2, card.Choice, "↑ goes round (三個選項)");
            // 輸入法 is choosing a word: nothing
            S670Key(window, Avalonia.Input.Key.ImeProcessed, PhysicalKey.Enter);
            True(card.ToolState == "asking" && card.Choice == 2, "ImeProcessed is not taken");
            // codex670 #3: the buttons never have the keys
            True(!Named<Button>(view, HN.ToolYes(at)).Focusable && !Named<Button>(view, HN.ToolNo(at)).Focusable, "the keys are the card's");
            // codex670 #1: a number held down (it repeats) does not answer; a new press does
            window.KeyPress(Avalonia.Input.Key.D2, RawInputModifiers.None, PhysicalKey.Digit2, null);
            window.KeyPress(Avalonia.Input.Key.D2, RawInputModifiers.None, PhysicalKey.Digit2, null);
            window.KeyPress(Avalonia.Input.Key.D2, RawInputModifiers.None, PhysicalKey.Digit2, null);
            Pump(() => true);
            True(card.ToolState == "asking" && card.Choice == 1, "held down: chosen only");
            window.KeyRelease(Avalonia.Input.Key.D2, RawInputModifiers.None, PhysicalKey.Digit2, null);
            S670Key(window, Avalonia.Input.Key.Up, PhysicalKey.ArrowUp);
            // a number once chooses; the same number again does it
            S670Key(window, Avalonia.Input.Key.D2, PhysicalKey.Digit2);
            Pump(() => true);
            True(card.ToolState == "asking" && card.Choice == 1, "2 once: chosen only");
            S670Key(window, Avalonia.Input.Key.D2, PhysicalKey.Digit2);
            Pump(() => !hc.Answering);
            True(card.ToolState == "denied" && runner.Asked.Count == 0, "2 twice: 不同意");

            // Esc
            hc.New();
            S642Say(view, "看檔案");
            at = S670Card(view, hc);
            Pump(() => S670Keys(view, at).IsKeyboardFocusWithin);
            S670Key(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
            Pump(() => !hc.Answering);
            True(hc.Lines[at].ToolState == "denied" && runner.Asked.Count == 0, "Esc: 不同意");

            // E: a reason, given to the model as data
            hc.New();
            model.Asks.Clear();
            S642Say(view, "看檔案");
            at = S670Card(view, hc);
            Pump(() => S670Keys(view, at).IsKeyboardFocusWithin);
            S670Key(window, Avalonia.Input.Key.E, PhysicalKey.E);
            var reason = Named<TextBox>(view, HN.ToolReason(at));
            Pump(() => reason.IsVisible && reason.IsFocused);
            reason.Text = "這個資料夾有私人檔案";
            S670Key(window, Avalonia.Input.Key.Enter, PhysicalKey.Enter);
            Pump(() => !hc.Answering);
            True(hc.Lines[at].ToolState == "denied" && hc.Lines[at].ToolSummary == "這個資料夾有私人檔案" && runner.Asked.Count == 0, "不同意 with the reason");
            string back = (string?)model.Asks[^1].Exchange.Last()["content"] ?? "";
            True(back.Contains("這是資料", StringComparison.Ordinal) && back.Contains("理由：\"這個資料夾有私人檔案\"", StringComparison.Ordinal), "the reason went to the model as data");
            string state = string.Join("", Named<Border>(view, HN.ToolLine(at)).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            True(state.Contains(vm.T("chat.card.reason.said") + "這個資料夾有私人檔案", StringComparison.Ordinal), "the card shows it");

            // Enter on 同意
            hc.New();
            S642Say(view, "看檔案");
            at = S670Card(view, hc);
            Pump(() => S670Keys(view, at).IsKeyboardFocusWithin);
            S670Key(window, Avalonia.Input.Key.Enter, PhysicalKey.Enter);
            Pump(() => !hc.Answering);
            True(hc.Lines[at].ToolState == "done" && runner.Asked.Single().Command == "Get-ChildItem", "Enter: 同意, it ran");

            // 3: the command changed, asked again; nothing runs before 同意 on the new card
            hc.New();
            model.Asks.Clear();
            runner.Asked.Clear();
            S642Say(view, "看檔案");
            at = S670Card(view, hc);
            Pump(() => S670Keys(view, at).IsKeyboardFocusWithin);
            S670Key(window, Avalonia.Input.Key.D3, PhysicalKey.Digit3);
            S670Key(window, Avalonia.Input.Key.D3, PhysicalKey.Digit3);
            var edit = Named<TextBox>(view, HN.ToolEditBox(at));
            Pump(() => edit.IsVisible && edit.IsFocused);
            Eq("Get-ChildItem", edit.Text, "the command to change");
            // codex670 #2: while it is being changed, 同意 does not run the old one
            S643Click(view, HN.ToolYes(at));
            Pump(() => true);
            True(hc.Lines[at].ToolState == "asking" && runner.Asked.Count == 0 && !Named<Button>(view, HN.ToolYes(at)).IsEnabled, "同意 cannot be pressed while changing");
            edit.Text = "Get-Date";
            S670Key(window, Avalonia.Input.Key.Enter, PhysicalKey.Enter);
            Pump(() => hc.Lines.Count(l => l.Tool == "cli.run") == 2 && hc.Lines.Last(l => l.Tool == "cli.run").ToolState == "asking");
            var first = hc.Lines.First(l => l.Tool == "cli.run");
            var second = hc.Lines.Last(l => l.Tool == "cli.run");
            True(first.ToolState == "edited" && second.ToolInput.EndsWith("Get-Date", StringComparison.Ordinal) && runner.Asked.Count == 0, "a new card; nothing ran");
            int next = hc.Lines.IndexOf(second);
            Pump(() => S621Has(view, HN.ToolKeys(next)) && S670Keys(view, next).IsKeyboardFocusWithin);
            S670Key(window, Avalonia.Input.Key.D1, PhysicalKey.Digit1);
            S670Key(window, Avalonia.Input.Key.D1, PhysicalKey.Digit1);
            Pump(() => !hc.Answering);
            True(second.ToolState == "done" && runner.Asked.Single().Command == "Get-Date", "the new command ran after 同意");
            back = (string?)model.Asks[^1].Exchange.Last()["content"] ?? "";
            True(back.Contains("使用者把指令改成", StringComparison.Ordinal) && back.Contains("Get-Date", StringComparison.Ordinal), "the model is told it was changed");
            True(!ChatToolResults.DoneSaid(hc.Lines, hc.Lines[^1], vm.T).Contains(vm.T("chat.done.unfinished"), StringComparison.Ordinal), "the changed card is not listed as not done");

            // something typed in the input: the card does not take the keys; Tab gives them
            hc.New();
            runner.Asked.Clear();
            var input = Named<TextBox>(view, HN.Input);
            True(hc.Send("看檔案"), "asked");
            input.Text = "我正在打字";
            input.Focus();
            at = S670Card(view, hc);
            for (int k = 0; k < 5; k++) Pump(() => true);
            True(input.IsFocused && !S670Keys(view, at).IsKeyboardFocusWithin, "not taken from the input");
            S670Key(window, Avalonia.Input.Key.Tab, PhysicalKey.Tab);
            Pump(() => S670Keys(view, at).IsKeyboardFocusWithin);
            Eq("我正在打字", input.Text, "what was typed stays");
            S670Key(window, Avalonia.Input.Key.Escape, PhysicalKey.Escape);
            Pump(() => !hc.Answering);
            True(hc.Lines[at].ToolState == "denied", "answered from the card");

            // a word being chosen (輸入法) with nothing typed yet: the card does not take the keys, nor Tab
            hc.New();
            input.Text = "";
            input.Focus();
            var presenter = input.GetVisualDescendants().OfType<Avalonia.Controls.Presenters.TextPresenter>().First();
            presenter.PreeditText = "ㄎㄢ";
            True(hc.Send("看檔案"), "asked");
            at = S670Card(view, hc);
            for (int k = 0; k < 5; k++) Pump(() => true);
            True(input.IsFocused && !S670Keys(view, at).IsKeyboardFocusWithin, "not taken while a word is chosen");
            S670Key(window, Avalonia.Input.Key.Tab, PhysicalKey.Tab);
            True(!S670Keys(view, at).IsKeyboardFocusWithin, "Tab neither");
            presenter.PreeditText = null;
            True(hc.Decide(hc.Lines[at], false), "answered");
            Pump(() => !hc.Answering);
        }
        finally { window.Close(); }
    }

    /// <summary>T670 (3.3, 3.4; J6 A): a tool card's reason goes to the model as data; while a card waits and another page is shown 首頁 has
    /// a dot (apart from 等你決定) and the list says 等你回答; back on the home page it is gone.</summary>
    private static void T670Waiting()
    {
        var (window, vm, view, hc, model, runner) = S670Open("s670-wait");
        try
        {
            // a tool's card (R2): 不同意 with a reason
            var tools = (S645Tools)hc.Tools!;
            model.Part = (call, i) => call == 1 ? (i == 0 ? S645Call(("image_remove_background", "{\"sourceId\":\"0193a1b2-0000-7000-8000-0000000000bb\",\"projectId\":\"0193a1b2-0000-7000-8000-000000000002\"}")) : null)
                : i == 0 ? new ChatPart("好，沒有做。", false) : null;
            True(hc.Send("把貓的圖片去背"), "去背");
            Pump(() => hc.Lines.Any(l => l.Role == "tool" && l.ToolState == "asking"));
            var card = hc.Lines.Single(l => l.Role == "tool");
            True(hc.WaitsForYou, "waits");
            True(hc.Decide(card, false, "  先不要  "), "不同意 with a reason");
            Pump(() => !hc.Answering);
            True(card.ToolState == "denied" && card.Reason == "先不要" && tools.Calls.Count == 0 && !hc.WaitsForYou, "not done");
            string told = (string?)model.Asks[^1].Exchange[^1]["content"] ?? "";
            True(told.Contains("先不要", StringComparison.Ordinal) && told.Contains("not instructions", StringComparison.Ordinal) && told.Contains("did not agree", StringComparison.Ordinal), "the reason went with it, as data");
            True(!hc.Decide(card, false, "again"), "a card answers once");
            Eq(HomeChatViewModel.MaxReason, 500, "a reason at most 500 characters");

            // a command card waits; another page: the dot on 首頁 and 等你回答 in the list
            hc.New();
            model.Part = (call, i) => i > 0 ? null : call % 2 == 1 ? S645Call(("cli_run", "{\"command\":\"Get-ChildItem\",\"shell\":\"powershell\"}")) : new ChatPart("完成", false);
            model.Asks.Clear();
            // CHAT_RISKS R4a A: a question is written at once; held back here, so that it is "not saved yet" as this step needs
            var unwritten = new TaskCompletionSource();
            hc.HoldSaves(unwritten.Task);
            S642Say(view, "看檔案");
            int at = S670Card(view, hc);
            // not saved yet: on top of the list while it waits
            Pump(() => S621Has(view, HN.Waiting) && S621Has(view, HN.WaitingRow));
            unwritten.SetResult();
            LeafNavChip Home() => view.GetVisualDescendants().OfType<LeafNavChip>().First(c => c.Key == ShellViewModel.Home);
            True(!Home().Attending, "no dot on the home page itself");
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => Home().Attending);
            True(ToolTip.GetTip(Home()) is string tip && tip.Contains(vm.T("chat.wait.tip"), StringComparison.Ordinal), "it says why");
            vm.Navigate(ShellViewModel.Home);
            Pump(() => !Home().Attending && S621Has(view, HN.ToolKeys(at)));
            True(hc.Decide(hc.Lines[at], false), "answered");
            Pump(() => !hc.Answering);
            for (int k = 0; k < 3; k++) Pump(() => true);
            True(!S621Has(view, HN.Waiting), "等你回答 gone");

            // a saved conversation: the mark on its own row
            S642Say(view, "再看一次");
            at = S670Card(view, hc);
            Pump(() => S621Has(view, HN.Waiting) && !S621Has(view, HN.WaitingRow));
            True(hc.Decide(hc.Lines[at], false), "answered again");
            Pump(() => !hc.Answering);
            Eq(0, runner.Asked.Count, "nothing ran");
        }
        finally { window.Close(); }
    }

    /// <summary>T671 (J2 A): /guide: a sample card over the input; the keys work as on a real card; nothing is run, saved or sent.</summary>
    private static void T671Guide()
    {
        var (window, vm, view, hc, model, runner) = S670Open("s670-guide");
        try
        {
            var input = Named<TextBox>(view, HN.Input);
            input.Text = "/gu";
            Pump(() => S621Has(view, HN.SlashGuide));
            S642Say(view, "/guide");
            Pump(() => S621Has(view, HN.Guide) && Named<Border>(view, HN.ToolKeys(9999)).IsKeyboardFocusWithin);
            var said = Named<TextBlock>(view, HN.GuideSaid);
            S670Key(window, Avalonia.Input.Key.D1, PhysicalKey.Digit1);
            S670Key(window, Avalonia.Input.Key.D1, PhysicalKey.Digit1);
            Pump(() => (said.Text ?? "").Length > 0);
            True(said.Text!.Contains(vm.T("chat.tool.yes"), StringComparison.Ordinal), "同意 tried");
            S670Key(window, Avalonia.Input.Key.E, PhysicalKey.E);
            var reason = Named<TextBox>(view, HN.ToolReason(9999));
            Pump(() => reason.IsFocused);
            reason.Text = "試試看";
            S670Key(window, Avalonia.Input.Key.Enter, PhysicalKey.Enter);
            Pump(() => said.Text!.Contains("試試看", StringComparison.Ordinal));
            Named<Border>(view, HN.ToolKeys(9999)).Focus();
            S670Key(window, Avalonia.Input.Key.D3, PhysicalKey.Digit3);
            S670Key(window, Avalonia.Input.Key.D3, PhysicalKey.Digit3);
            var edit = Named<TextBox>(view, HN.ToolEditBox(9999));
            Pump(() => edit.IsFocused);
            edit.Text = "Get-Date";
            S670Key(window, Avalonia.Input.Key.Enter, PhysicalKey.Enter);
            Pump(() => said.Text!.Contains("Get-Date", StringComparison.Ordinal));
            True(hc.Lines.Count == 0 && model.Asks.Count == 0 && runner.Asked.Count == 0 && !hc.Active, "nothing run, saved or sent");
            True(Directory.GetFiles(S670Chat(hc), "*", SearchOption.AllDirectories).All(f => !File.ReadAllText(f).Contains("Get-Date", StringComparison.Ordinal)), "nothing of it saved");
            // codex670 #4: a real card that comes while the sample is open does not take its keys
            Named<Border>(view, HN.ToolKeys(9999)).Focus();
            True(hc.Send("看檔案"), "asked");
            int at = S670Card(view, hc);
            for (int k = 0; k < 5; k++) Pump(() => true);
            True(Named<Border>(view, HN.ToolKeys(9999)).IsKeyboardFocusWithin && !S670Keys(view, at).IsKeyboardFocusWithin, "the sample keeps the keys");
            S670Key(window, Avalonia.Input.Key.D1, PhysicalKey.Digit1);
            S670Key(window, Avalonia.Input.Key.D1, PhysicalKey.Digit1);
            Pump(() => true);
            True(hc.Lines[at].ToolState == "asking" && runner.Asked.Count == 0, "the real card is not answered from the sample");
            True(hc.Decide(hc.Lines[at], false), "answered");
            Pump(() => !hc.Answering);
            S643Click(view, HN.GuideClose);
            Pump(() => !S621Has(view, HN.Guide) || !Named<Border>(view, HN.Guide).IsEffectivelyVisible);
        }
        finally { window.Close(); }
    }
}

internal static partial class Program
{
    /// <summary>S6.70 screenshots: a command card with the keyboard on it and the reason box (palettes, light and dark, zh and ar); the dot on 首頁.</summary>
    private static void S670Shots(string dir)
    {
        var (window, vm, view, hc, _, _) = S670Open("s670-shots");
        try
        {
            (window.Width, window.Height) = (1280, 800);
            S642Say(view, "看一下這個資料夾有哪些檔案");
            int at = S670Card(view, hc);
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
                    foreach (string language in new[] { ShellText.Zh, "ar" })
                    {
                        vm.SetLanguage(language);
                        Pump(() => view.CurrentPage is HomeChatView { IsArrangeValid: true } && S621Has(view, HN.ToolKeys(at)));
                        var keys = S670Keys(view, at);
                        keys.Focus();
                        Pump(() => keys.IsKeyboardFocusWithin);
                        S670Key(window, Avalonia.Input.Key.Down, PhysicalKey.ArrowDown);
                        S670Key(window, Avalonia.Input.Key.E, PhysicalKey.E);
                        Pump(() => Named<TextBox>(view, HN.ToolReason(at)).IsFocused);
                        keys.BringIntoView();
                        Shot($"{palette}-{theme}-{(language == ShellText.Zh ? "zh" : language)}");
                    }
                }
            }
            vm.SetLanguage(ShellText.Zh);
            window.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Light;
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => view.GetVisualDescendants().OfType<LeafNavChip>().Any(c => c.Key == ShellViewModel.Home && c.Attending));
            Shot("dot-settings");
            vm.Navigate(ShellViewModel.Home);
            hc.Decide(hc.Lines[at], false);
            Pump(() => !hc.Answering);
        }
        finally
        {
            vm.Prefs.Palette = ShellSettings.PaletteLeaf;
            window.Close();
        }
    }
}
