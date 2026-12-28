using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.HomeChat;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    /// <summary>S6.44: a machine made up for tests (never this computer's).</summary>
    private static ChatHardware S644Machine() =>
        new("Windows 10 IoT Enterprise LTSC 2021", "Test CPU 8-core", 16, 15.9, 9.2, "Test GPU", 8, [("C:", 120.5, 476.3)]);

    private static void S644Click(Control root, string name) =>
        root.GetVisualDescendants().OfType<Button>().First(b => b.Name == name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    /// <summary>--home-shots: the home page at three sizes in light and dark, a conversation, and the windows (synthetic data only,
    /// a made-up model and machine; nothing of this computer's user is read).</summary>
    private static void HomeShots(string dir)
    {
        string chat = NewDir("s644-shots");
        var model = new S642Model();
        string answer = "## 摘要\n\n這是一段**測試**回答：\n\n- 第一點\n- 第二點\n\n```python\nprint('leaf')\n```\n";
        model.Part = i => i < answer.Length ? answer[i].ToString() : null;
        model.Wait = 1;
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            vm.HomeChat.Machine = S644Machine;
            HomeChatView Home() => view.GetVisualDescendants().OfType<HomeChatView>().Single();
            void Shot(string name)
            {
                Pump(() => true);
                Pump(() => true);
                using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("no frame");
                frame.Save(Path.Combine(dir, name + ".png"), Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            }
            Pump(() => S621Has(view, HN.Bar));
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                window.RequestedThemeVariant = theme;
                string t = theme == ThemeVariant.Dark ? "dark" : "light";
                foreach (var (w, h) in new[] { (1920.0, 1080.0), (1280.0, 820.0), (1024.0, 768.0) })
                {
                    (window.Width, window.Height) = (w, h);
                    Shot($"home-{t}-{w:0}");
                }
            }
            window.RequestedThemeVariant = ThemeVariant.Light;
            (window.Width, window.Height) = (1440, 900);
            S642Say(view, "幫我摘要這份文件");
            Pump(() => !vm.HomeChat.Answering && vm.HomeChat.Lines.Count == 2);
            Shot("chat-light-1440");
            window.RequestedThemeVariant = ThemeVariant.Dark;
            Shot("chat-dark-1440");
            window.RequestedThemeVariant = ThemeVariant.Light;
            S644Click(view, HN.Ctx);
            Shot("pop-context");
            Home().CloseOverlay();
            S644Click(view, HN.HwPill);
            Pump(() => S621Has(view, HN.HwAllow));
            Shot("sheet-hardware-ask");
            S644Click(view, HN.HwAllow);
            Pump(() => S621Has(view, HN.HwBody));
            Shot("sheet-hardware");
            Home().CloseOverlay();
            Home().ShowSettings("hardware");
            Shot("sheet-settings-hardware");
            Home().ShowSettings("sampling");
            Shot("sheet-settings-sampling");
            Home().ShowModels();
            Pump(() => S621Has(view, HN.ModelsSheet));
            Shot("sheet-models");
            Home().ShowTemplates();
            Shot("sheet-templates");
            Home().ShowSkills();
            Shot("sheet-skills");
            Home().ShowPresets();
            Shot("sheet-presets");
            Home().Later("chat.v10.feature.canvas", "S6.49");
            Shot("sheet-later");
            Home().CloseOverlay();
            S644Click(view, HN.SideToggle);
            Shot("chat-folded");
        }
        finally { Close(window, vm); }
    }

    private static HomeChatView S644Home(ShellView view) => view.GetVisualDescendants().OfType<HomeChatView>().Single();

    private static bool S644Inside(Control c, Window w)
    {
        var at = c.TranslatePoint(new Point(0, 0), w);
        return at is { } p && p.X >= -0.5 && p.Y >= -0.5 && p.X + c.Bounds.Width <= w.Width + 0.5 && p.Y + c.Bounds.Height <= w.Height + 0.5;
    }

    /// <summary>T526 (spec 4, V2, V3 A): V10's layout at 1920, 1280, 1024 and 900 px in light and dark: the side bar folds to its
    /// rail below 1100, the right rail goes into ⋯ below 960, every main control is there and inside the window, the colours are
    /// V10's; 收合 is kept; 專注模式 shows only the conversation.</summary>
    private static void T526HomeLayout()
    {
        string chat = NewDir("s644-layout");
        var runtime = new S642Runtime(() => new ChatStart(new S642Model(), null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            string[] always = [HN.Bar, HN.Input, HN.Send, HN.Attach, HN.Preset, HN.Think, HN.Ctx, HN.ModelPill, HN.StudioPill, HN.HwPill, HN.SideToggle,
                HN.SuggestItem(0), HN.SuggestItem(1), HN.SuggestItem(2), HN.SuggestItem(3), HN.Templates, HN.Voice, HN.Kb, HN.Compare, "Card_" + ShellViewModel.ExplorerKey];
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                window.RequestedThemeVariant = theme;
                foreach (var (w, h) in new[] { (1920.0, 1080.0), (1280.0, 820.0), (1024.0, 768.0), (900.0, 700.0) })
                {
                    (window.Width, window.Height) = (w, h);
                    Pump(() => true);
                    Pump(() => S621Has(view, w >= HomeChatView.NarrowWidth ? HN.Side : HN.SideRail));
                    string at = $"{theme}/{w}";
                    foreach (string name in always)
                    {
                        True(S621Has(view, name), at + ": " + name + " is there");
                        True(S644Inside(view.GetVisualDescendants().OfType<Control>().First(c => c.Name == name && c.IsEffectivelyVisible), window), at + ": " + name + " inside the window");
                    }
                    True(S621Has(view, HN.Side) == w >= HomeChatView.NarrowWidth && S621Has(view, HN.SideRail) == w < HomeChatView.NarrowWidth, at + ": the side bar folds when narrow");
                    True(S621Has(view, HN.Rail) == w >= HomeChatView.RightRailWidth && S621Has(view, HN.More) == w < HomeChatView.RightRailWidth, at + ": the right rail goes into ⋯");
                    if (S621Has(view, HN.Rail))
                    {
                        // V1.0.0 (the user's Windows 11 check 2026-12-28): the theme button in line with the rail's other buttons
                        double Mid(string n)
                        {
                            var c = view.GetVisualDescendants().OfType<Control>().First(x => x.Name == n && x.IsEffectivelyVisible);
                            return c.TranslatePoint(new Point(c.Bounds.Width / 2, 0), view)!.Value.X;
                        }
                        True(Math.Abs(Mid(HN.RailTheme) - Mid(HN.RailFocus)) < 1, at + $": the theme button is centred ({Mid(HN.RailTheme):0.#} / {Mid(HN.RailFocus):0.#})");
                    }
                    var mark = Named<Control>(view, "BrandMark");
                    True(mark.IsEffectivelyVisible && mark.Bounds.Width == 40, at + ": the brand mark is in the side bar or its rail");
                    var root = (Panel)S644Home(view).Content!;
                    Eq(ChatLook.For(theme)["Page"], ((ISolidColorBrush)root.Background!).Color, at + ": V10's page colour");
                }
            }
            window.RequestedThemeVariant = ThemeVariant.Light;
            (window.Width, window.Height) = (1280, 820);
            Pump(() => S621Has(view, HN.Side));
            S643Click(view, HN.SideToggle);
            Pump(() => !S621Has(view, HN.Side) && S621Has(view, HN.SideRail) && ChatPrefs.Load(chat).SideFolded);
            S643Click(view, HN.SideToggle);
            Pump(() => S621Has(view, HN.Side) && !ChatPrefs.Load(chat).SideFolded);
            S643Click(view, HN.RailFocus);
            Pump(() => S621Has(view, HN.FocusExit));
            True(!S621Has(view, HN.Side) && !S621Has(view, HN.SideRail) && !S621Has(view, HN.Rail) && !S621Has(view, HN.TopBar) && S621Has(view, HN.Bar), "專注模式: only the conversation");
            S643Click(view, HN.FocusExit);
            Pump(() => S621Has(view, HN.Side) && S621Has(view, HN.Rail) && !S621Has(view, HN.FocusExit));
            (window.Width, window.Height) = (900, 700);
            Pump(() => S621Has(view, HN.More));
            S643Click(view, HN.More);
            Pump(() => S621Has(view, HN.MoreMenu) && S621Has(view, HN.MoreItem(8)));
            S644Home(view).CloseOverlay();
            Eq(0, runtime.Starts, "nothing here starts the model");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T527 (spec 6, V4-V6 A): settings /2 are written whole and read back; /1 files still read; anything out of range is
    /// clamped or dropped (network paths, "..", unknown skills); what the model is told is the preset, the system message and the
    /// skills that are on, in that order; the built-in skills are off at first.</summary>
    private static void T527ChatPrefsV2()
    {
        string chat = NewDir("s644-prefs");
        var p = new ChatPrefs();
        True(p.SkillsOn.Count == 0 && p.Extra() == p.CurrentPreset.Prompt.Trim(), "the skills are off at first");
        string folder = NewDir("s644-models");
        p.GpuLayers = 12; p.MaxTokens = 700; p.RepeatPenalty = 1.15; p.Temperature = 0.25; p.HistoryTurns = 3; p.SystemMessage = "用條列";
        p.HardwareConsent = true; p.HardwareShown.Remove("disk"); p.ModelFolders.Add(folder); p.SideFolded = true;
        p.CustomSkills.Add(new ChatSkill("s1", "短", "", "回答不超過三句。"));
        p.SkillsOn.Add("s1"); p.SkillsOn.Add("taiwan");
        var pin = Guid.NewGuid();
        p.Pinned.Add(pin);
        p.CustomPresets.Add(new ChatPreset("p1", "我的", "你是老師。", 0.4, ChatThinking.High, false, "教"));
        p.Preset = "p1";
        True(p.Save(chat), "saved");
        var q = ChatPrefs.Load(chat);
        True(q.GpuLayers == 12 && q.MaxTokens == 700 && q.RepeatPenalty == 1.15 && q.Temperature == 0.25 && q.HistoryTurns == 3 && q.SystemMessage == "用條列"
            && q.HardwareConsent == true && !q.HardwareShown.Contains("disk") && q.ModelFolders.SequenceEqual([folder]) && q.SideFolded && q.Pinned.SequenceEqual([pin])
            && q.CurrentPreset.Tag == "教" && q.TemperatureNow == 0.25, "read back: " + q.ToJson());
        string taiwan = ChatPrefs.BuiltInSkills.First(s => s.Id == "taiwan").Prompt.Trim();
        Eq("你是老師。\n\n用條列\n\n" + taiwan + "\n\n回答不超過三句。", q.Extra(), "the preset, the system message, then the skills that are on");

        File.WriteAllText(ChatPrefs.PathIn(chat), new JsonObject
        {
            ["schema"] = ChatPrefs.SchemaV1, ["thinking"] = "Medium", ["context"] = 16384,
        }.ToJsonString());
        var v1 = ChatPrefs.Load(chat);
        True(v1.Thinking == ChatThinking.Medium && v1.Context == 16384 && v1.GpuLayers == -1 && v1.HistoryTurns == 20 && v1.HardwareConsent is null, "a /1 file is read");

        File.WriteAllText(ChatPrefs.PathIn(chat), new JsonObject
        {
            ["schema"] = ChatPrefs.Schema, ["gpuLayers"] = 500, ["maxTokens"] = -5, ["repeatPenalty"] = 9.0, ["historyTurns"] = 99, ["temperature"] = 7.0,
            ["systemMessage"] = new string('字', 5000), ["hardwareShown"] = new JsonArray("cpu", "password"),
            ["modelFolders"] = new JsonArray(@"\\server\share", @"C:\a\..\b", "relative", folder),
            ["modelFiles"] = new JsonArray(@"C:\x\m.bin", Path.Combine(folder, "m.gguf")),
            ["model"] = Path.Combine(NewDir("s644-elsewhere"), "x.gguf"), ["skillsOn"] = new JsonArray("nope", "honest"), ["pinned"] = new JsonArray("not-a-guid"),
        }.ToJsonString());
        var bad = ChatPrefs.Load(chat);
        True(bad.GpuLayers == 99 && bad.MaxTokens == 0 && bad.RepeatPenalty == ChatPrefs.MaxRepeat && bad.HistoryTurns == ChatPrefs.MaxHistoryTurns && bad.Temperature == 2
            && bad.SystemMessage.Length == ChatPrefs.MaxSystem && bad.HardwareShown.SetEquals(["cpu"]), "clamped: " + bad.ToJson());
        True(bad.ModelFolders.SequenceEqual([folder]) && bad.ModelFiles.SequenceEqual([Path.Combine(folder, "m.gguf")]), "only whole local paths: " + string.Join("|", bad.ModelFolders));
        Eq(ChatRuntimePins.Default.ModelFile, bad.Model, "a model that was not added is not used");
        True(bad.SkillsOn.SetEquals(["honest"]) && bad.Pinned.Count == 0, "unknown skills and pins are dropped");
        True(!ChatPrefs.LocalPath(@"\\?\C:\x") && !ChatPrefs.LocalPath("C:") && ChatPrefs.LocalPath(@"D:\模型\a.gguf"), "LocalPath");
    }

    /// <summary>T528 (V4 A): 模型管理 lists the registered models and the .gguf files of a folder the person allowed (授權路徑 needs
    /// "this is mine"); a file that is not GGUF is listed apart and never used; picking one is what the runtime starts, with -ngl
    /// from 設定.</summary>
    private static void T528ChatModels()
    {
        string chat = NewDir("s644-models-chat");
        string folder = NewDir("s644-gguf");
        File.WriteAllBytes(Path.Combine(folder, "Tiny-Test-Q4_K_M.gguf"), [.. "GGUF"u8.ToArray(), .. new byte[2_000]]);
        File.WriteAllBytes(Path.Combine(folder, "fake.gguf"), [.. "XXXX"u8.ToArray(), .. new byte[100]]);
        File.WriteAllText(Path.Combine(folder, "readme.txt"), "x");
        Directory.CreateDirectory(Path.Combine(folder, "inner"));
        File.WriteAllBytes(Path.Combine(folder, "inner", "deep.gguf"), [.. "GGUF"u8.ToArray(), 0]);
        var (window, vm, view) = S642Open(chat, () => null);
        try
        {
            vm.HomeChat.ModelsFolder = NewDir("s644-no-models");
            Pump(() => S621Has(view, HN.Bar));
            var probe = new ChatPrefs();
            probe.ModelFolders.Add(folder);
            var (models, unrecognised) = ChatModels.Scan(vm.HomeChat.ModelsFolder, probe);
            True(models.Count(m => !m.Registered) == 1 && models.Single(m => !m.Registered).Name == "Tiny-Test-Q4_K_M" && models.Single(m => !m.Registered).Ready,
                "the GGUF file right in the folder: " + string.Join(", ", models.Select(m => m.Name)));
            True(unrecognised.Count == 1 && unrecognised[0].EndsWith("fake.gguf", StringComparison.Ordinal), "a .gguf that is not GGUF is apart");
            True(models.Count(m => m.Registered) == ChatRuntimePins.Registered.Count && models.Where(m => m.Registered).All(m => !m.Ready), "registered ones are listed, missing here");

            var home = S644Home(view);
            Wait(home.Authorise(@"\\server\models", true));
            True(!S621Has(view, HN.AuthSheet), "a network path is refused");
            Wait(home.Authorise(folder, true));
            Pump(() => S621Has(view, HN.AuthSheet));
            True(!Named<Button>(view, HN.AuthOk).IsEnabled, "not before 'this is mine'");
            Named<CheckBox>(view, HN.AuthOwner).IsChecked = true;
            Pump(() => Named<Button>(view, HN.AuthOk).IsEnabled);
            S643Click(view, HN.AuthOk);
            Pump(() => S621Has(view, HN.ModelsSheet) && ChatPrefs.Load(chat).ModelFolders.Contains(folder));
            Pump(() => S621Has(view, HN.ModelUse(0)));
            S643Click(view, HN.ModelUse(0));
            string tiny = Path.Combine(folder, "Tiny-Test-Q4_K_M.gguf");
            Pump(() => ChatPrefs.Load(chat).Model == tiny);
            var options = ChatRuntimeOptions.From(ChatPrefs.Load(chat));
            True(options.AddedModel && options.Model == tiny, "the runtime starts the added model");
            True(!new ChatRuntimeOptions(ChatRuntimePins.Default.ModelFile).AddedModel, "a registered model is not 'added'");
            home.CloseOverlay();
            S643Click(view, HN.FootModels);
            Pump(() => S621Has(view, HN.ModelsSheet) && S621Has(view, HN.FolderRemove(0)));
            S643Click(view, HN.FolderRemove(0));
            Pump(() => ChatPrefs.Load(chat) is { ModelFolders.Count: 0 } p && p.Model == ChatRuntimePins.Default.ModelFile);

            var a = LlamaRuntime.Arguments("m.gguf", 9, 8192, 0, -1);
            var b = LlamaRuntime.Arguments("m.gguf", 9, 8192, 4, 0);
            var c = LlamaRuntime.Arguments("m.gguf", 9, 8192, 0, 120);
            True(!a.Contains("-ngl") && b.SkipWhile(x => x != "-ngl").Skip(1).First() == "0" && !c.Contains("-ngl"), "-ngl only for 0-99");
            Eq(string.Join(" ", LlamaRuntime.Arguments("m.gguf", 9, 4096, 8)), string.Join(" ", LlamaRuntime.Arguments("m.gguf", 9, 4096, 8, -1)), "the S6.43 arguments are kept");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T529 (V5 A): the hardware is read only after the person allows it (asked the first time), from the source given
    /// (here a made-up one); 不要 keeps it unread; the fields shown can be chosen; nothing is read before.</summary>
    private static void T529ChatHardware()
    {
        string chat = NewDir("s644-hw");
        var (window, vm, view) = S642Open(chat, () => null);
        try
        {
            int reads = 0;
            vm.HomeChat.Machine = () => { reads++; return S644Machine(); };
            Pump(() => S621Has(view, HN.Bar));
            Eq(0, reads, "not read before it is allowed");
            Eq(vm.T("chat.v10.hw"), Named<Button>(view, HN.HwPill).GetVisualDescendants().OfType<TextBlock>().Last().Text, "the pill says 硬體");
            S643Click(view, HN.HwPill);
            Pump(() => S621Has(view, HN.HwAllow) && S621Has(view, HN.HwDeny));
            S643Click(view, HN.HwDeny);
            Pump(() => !S644Home(view).OverlayOpen && ChatPrefs.Load(chat).HardwareConsent == false);
            Eq(0, reads, "不要: not read");
            S643Click(view, HN.RailHardware);
            Pump(() => S621Has(view, HN.HwAllow));
            S643Click(view, HN.HwAllow);
            Pump(() => S621Has(view, HN.HwBody) && ChatPrefs.Load(chat).HardwareConsent == true);
            True(reads >= 1, "read once allowed");
            string body = string.Join("|", Named<StackPanel>(view, HN.HwBody).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            True(body.Contains("Test CPU 8-core", StringComparison.Ordinal) && body.Contains("Test GPU", StringComparison.Ordinal) && body.Contains("C:", StringComparison.Ordinal), "shown: " + body);
            Pump(() => Named<Button>(view, HN.HwPill).GetVisualDescendants().OfType<TextBlock>().Last().Text == "Test GPU · 8G");
            S643Click(view, HN.HwAdjust);
            Pump(() => S621Has(view, HN.HwField("disk")));
            Named<CheckBox>(view, HN.HwField("disk")).IsChecked = false;
            Pump(() => !ChatPrefs.Load(chat).HardwareShown.Contains("disk"));
            True(ChatHardware.Unknown.Short(new HashSet<string> { "gpu", "ram" }) == "CPU" && S644Machine().Short(new HashSet<string> { "ram" }) == "CPU · 15.9G", "the short form");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T530 (V6 A): what is sent: the turns kept (設定's 輪數), max_tokens (with the thinking's budget), repeat_penalty only
    /// above 1.00, the usage asked for; usage and llama.cpp's timings are read; the home page sends the settings and skills.</summary>
    private static void T530ChatRequestV2()
    {
        ChatTurn U(string t) => new("user", t);
        ChatTurn A(string t) => new("assistant", t);
        var turns = new[] { U("一"), A("1"), U("二"), A("2"), U("三") };
        var r = ChatModelClient.Request(new ChatAsk(turns, "", 0.6, ChatThinking.Off, 500, 1.1, 1));
        var said = r["messages"]!.AsArray().Skip(1).Select(m => (string?)m!["content"]).ToList();
        True(said.SequenceEqual(["二", "2", "三"]), "one earlier question with its answer: " + string.Join(",", said));
        True((int?)r["max_tokens"] == 500 && (double?)r["repeat_penalty"] == 1.1 && (bool?)r["stream_options"]!["include_usage"] == true, r.ToJsonString());
        var low = ChatModelClient.Request(new ChatAsk(turns, "", 0.6, ChatThinking.Low, 500, 1.0, 0));
        True((int?)low["max_tokens"] == 500 + ChatPrefs.BudgetTokens(ChatThinking.Low) && low["repeat_penalty"] is null && low["messages"]!.AsArray().Count == 2, low.ToJsonString());
        var all = ChatModelClient.Request(new ChatAsk(turns));
        True(all["max_tokens"] is null && all["messages"]!.AsArray().Count == 6, "the defaults send everything, no limit");
        Eq(new ChatUsage(31, 12, 14.5), ChatModelClient.Usage("{\"choices\":[],\"timings\":{\"prompt_n\":31,\"predicted_n\":12,\"predicted_per_second\":14.5}}"), "timings");
        Eq(new ChatUsage(9, 4, 0), ChatModelClient.Usage("{\"usage\":{\"prompt_tokens\":9,\"completion_tokens\":4}}"), "usage");
        True(ChatModelClient.Usage("{\"choices\":[]}") is null && ChatModelClient.Usage("usage{") is null && ChatModelClient.Usage("{\"timings\":{\"prompt_n\":-3}}") == new ChatUsage(0, 0, 0), "bad ones");

        string chat = NewDir("s644-request");
        var model = new S643Model { Wait = 5 };
        model.Part = (_, i) => i == 0 ? new ChatPart("答", false) : i == 1 ? new ChatPart("", false, new ChatUsage(40, 2, 9.5)) : null;
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            var p = vm.HomeChat.Prefs;
            p.MaxTokens = 300; p.HistoryTurns = 0; p.SystemMessage = "請用條列"; p.RepeatPenalty = 1.2; p.SkillsOn.Add("honest");
            Pump(() => S621Has(view, HN.Bar));
            S642Say(view, "你好");
            Pump(() => !vm.HomeChat.Answering && vm.HomeChat.Lines.Count == 2);
            var asked = model.Asks[^1];
            True(asked.MaxTokens == 300 && asked.HistoryTurns == 0 && asked.RepeatPenalty == 1.2 && asked.Extra.Contains("請用條列", StringComparison.Ordinal)
                && asked.Extra.Contains(ChatPrefs.BuiltInSkills.First(s => s.Id == "honest").Prompt.Trim(), StringComparison.Ordinal), "sent with the settings: " + asked);
            Pump(() => vm.HomeChat.Usage == new ChatUsage(40, 2, 9.5) && vm.HomeChat.ContextUsed == 42);
            S643Click(view, HN.Ctx);
            Pump(() => S621Has(view, HN.CtxPop));
            string pop = string.Join("|", Named<Border>(view, HN.CtxPop).GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            True(pop.Contains("40 tok", StringComparison.Ordinal) && pop.Contains("9.5 tok/s", StringComparison.Ordinal), "用量: " + pop);
            S644Home(view).CloseOverlay();
            S643Click(view, HN.Regenerate);
            Pump(() => model.Asks.Count == 2 && !vm.HomeChat.Answering && vm.HomeChat.Lines.Count == 2);
            Eq("你好", model.Asks[1].Turns[^1].Text, "重新回答 asks the same question again");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T531 (spec 3, V6, V7 A): the windows work: a template of one's own with a field, a skill, a preset, 設定's sampling,
    /// pinning, find; every button of a later segment only says which segment (nothing is saved, sent or started).</summary>
    private static void T531ChatSheets()
    {
        string chat = NewDir("s644-sheets");
        var model = new S643Model { Wait = 5 };
        model.Part = (_, i) => i == 0 ? new ChatPart("葉子的答案", false) : null;
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var home = S644Home(view);
            var p = vm.HomeChat.Prefs;

            // a later segment's buttons
            S642Say(view, "找葉子");
            Pump(() => !vm.HomeChat.Answering && vm.HomeChat.Lines.Count == 2);
            Pump(() => File.Exists(ChatPrefs.PathIn(chat)) || true);
            string before = File.Exists(ChatPrefs.PathIn(chat)) ? File.ReadAllText(ChatPrefs.PathIn(chat)) : "";
            int asks = model.Asks.Count, starts = runtime.Starts;
            // S6.50 (V7 A, user 2026-12-14): the later list is empty: HN.Voice was taken out (S6.50 made 🎤). What is checked now: no button of
            // the chat bar says 之後才做 (🎤 starts listening with a fake recognizer; it never opens the 之後才做 note)
            // S6.49 (W10 A, user 2026-12-13): RailCanvas, RailCompare, RailCli, RailMcp (never listed), Compare and FootMcp were taken out:
            // S6.49 made them
            // S6.48 (N8 A, user 2026-12-13): RailBrowser was taken out: S6.48 made the reading browser
            // S6.46 (user 2026-12-13): 📖 (Kb) and the side bar's 知識庫 (FootKb) were taken out: S6.46 made them
            // S6.47 (P8 A, user 2026-12-13): LineExport, LineBranch and LineSpeak were taken out: S6.47 made them
            var (dictation, _, _) = S650Fake(vm.HomeChat);
            S643Click(view, HN.Voice);
            Pump(() => vm.HomeChat.Listening && dictation.Running == 1);
            True(!S621Has(view, HN.Later), "🎤 is no longer 之後才做");
            vm.HomeChat.StopListening();
            Pump(() => dictation.Running == 0);
            True(model.Asks.Count == asks && runtime.Starts == starts && vm.HomeChat.Lines.Count == 2
                && (File.Exists(ChatPrefs.PathIn(chat)) ? File.ReadAllText(ChatPrefs.PathIn(chat)) : "") == before, "nothing else happened");

            // find
            S643Click(view, HN.RailFind);
            Pump(() => S621Has(view, HN.FindBar));
            Named<TextBox>(view, HN.FindInput).Text = "葉子";
            Pump(() => Named<TextBlock>(view, HN.FindCount).Text == "1 / 2");
            S643Click(view, HN.FindNext);
            Pump(() => Named<TextBlock>(view, HN.FindCount).Text == "2 / 2");
            Named<TextBox>(view, HN.FindInput).Text = "沒有";
            Pump(() => Named<TextBlock>(view, HN.FindCount).Text == vm.T("chat.v10.find.none"));
            S643Click(view, HN.FindClose);
            Pump(() => !S621Has(view, HN.FindBar));

            // a template with a field
            home.ShowTemplates();
            Pump(() => S621Has(view, HN.TemplateSheet));
            S643Click(view, HN.TplNew);
            Pump(() => S621Has(view, HN.TplCommand) && !Named<TextBox>(view, HN.TplCommand).IsReadOnly);
            Named<TextBox>(view, HN.TplCommand).Text = "leafy";
            Named<TextBox>(view, HN.TplName).Text = "葉";
            Named<TextBox>(view, HN.TplText).Text = "請寫{{主題:葉子}}的詩";
            Pump(() => Named<TextBlock>(view, HN.TplVars).Text?.Contains("主題", StringComparison.Ordinal) == true);
            S643Click(view, HN.TplSave);
            Pump(() => ChatPrefs.Load(chat).CustomTemplates.Any(t => t.Command == "leafy"));
            home.Pick(p.Templates.First(t => t.Command == "leafy"));
            Pump(() => S621Has(view, HN.Blank(0)) && Named<TextBox>(view, HN.Blank(0)).Text == "葉子");
            S643Click(view, HN.SlashFill);
            Pump(() => Named<TextBox>(view, HN.Input).Text == "請寫葉子的詩");
            Named<TextBox>(view, HN.Input).Text = "";

            // a skill
            home.ShowSkills();
            Pump(() => S621Has(view, HN.SkillsSheet));
            Named<TextBox>(view, HN.SkillName).Text = "精簡";
            Named<TextBox>(view, HN.SkillPrompt).Text = "只回答重點。";
            S643Click(view, HN.SkillAdd);
            Pump(() => ChatPrefs.Load(chat) is { CustomSkills.Count: 1 } q && q.SkillsOn.Contains(q.CustomSkills[0].Id) && p.Extra().EndsWith("只回答重點。", StringComparison.Ordinal));
            Pump(() => S621Has(view, HN.SkillOn(0)));
            Named<ToggleSwitch>(view, HN.SkillOn(0)).IsChecked = true;
            Pump(() => ChatPrefs.Load(chat).SkillsOn.Contains(ChatPrefs.BuiltInSkills[0].Id));
            Pump(() => S621Has(view, HN.SkillDelete(ChatPrefs.BuiltInSkills.Count)));
            S643Click(view, HN.SkillDelete(ChatPrefs.BuiltInSkills.Count));
            Pump(() => ChatPrefs.Load(chat).CustomSkills.Count == 0);

            // a preset
            home.ShowPresets();
            Pump(() => S621Has(view, HN.PresetSheet));
            S643Click(view, HN.PresetNew);
            Pump(() => S621Has(view, HN.PresetName) && Named<TextBox>(view, HN.PresetName).Text == "");
            Named<TextBox>(view, HN.PresetName).Text = "寫作";
            Named<TextBox>(view, HN.PresetTag).Text = "文";
            S643Click(view, HN.PresetSave);
            Pump(() => ChatPrefs.Load(chat) is { CustomPresets.Count: 1 } q && q.Preset == q.CustomPresets[0].Id && q.CustomPresets[0].Tag == "文");
            Pump(() => Named<ComboBox>(view, HN.Preset).ItemCount == p.Presets.Count);

            // 設定's sampling
            home.ShowSettings("sampling");
            Pump(() => S621Has(view, HN.SetTempPreset));
            Named<CheckBox>(view, HN.SetTempPreset).IsChecked = false;
            Named<NumericUpDown>(view, HN.SetTemp).Value = 0.3m;
            Named<NumericUpDown>(view, HN.SetRepeat).Value = 1.1m;
            S643Click(view, HN.SettingsSave);
            Pump(() => ChatPrefs.Load(chat) is { Temperature: 0.3, RepeatPenalty: 1.1 });
            home.ShowSettings("general");
            Pump(() => S621Has(view, HN.SetSystem));
            Named<TextBox>(view, HN.SetSystem).Text = "請簡短";
            Named<NumericUpDown>(view, HN.SetHistory).Value = 4;
            S643Click(view, HN.SettingsSave);
            Pump(() => ChatPrefs.Load(chat) is { SystemMessage: "請簡短", HistoryTurns: 4 });
            home.CloseOverlay();

            // pinning
            Pump(() => S621Has(view, HN.ItemMenu(0)));
            S643Click(view, HN.ItemMenu(0));
            Pump(() => S621Has(view, HN.MenuPin));
            S643Click(view, HN.MenuPin);
            Pump(() => ChatPrefs.Load(chat).Pinned.Contains(vm.HomeChat.Id) && S621Has(view, HN.Folder(0))
                && Named<TextBlock>(view, HN.Folder(0)).Text == "📌 " + vm.T("chat.v10.pinned"));

            // Esc closes a window
            home.ShowHelp();
            Pump(() => S621Has(view, HN.HelpSheet));
            home.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Avalonia.Input.Key.Escape });
            Pump(() => !home.OverlayOpen);
        }
        finally { Close(window, vm); }
    }

    /// <summary>T532 (agy S6.44 #1-#12): paths that only look local are refused; a model under a junction is not listed or started;
    /// one bad value in the settings file leaves the rest; what the model is told has a limit; a skill file over 64 KB is refused and
    /// a long one is cut (and said); 釋放模型 while answering says so; 設定's tabs keep what was typed; menus stay inside the page;
    /// a window opened late does not cover a newer one; the light colours are 4.5:1.</summary>
    private static void T532AgyFixes()
    {
        foreach (string bad in new[] { @"\/srv\share\m.gguf", @"/\srv\share\m.gguf", @"\\?\C:\m.gguf", @"\\.\C:\m.gguf", @"C:/m/x.gguf", @"C:\m\a.txt:x.gguf",
            @"C:\con\x.gguf", @"C:\m\NUL.gguf", @"C:\m\.\x.gguf", @"C:\m\\x.gguf", @"C:\m\x. \y.gguf", @"C:\m\COM1.txt", @"C:\m\a*.gguf", "C:" })
            True(!ChatPrefs.LocalPath(bad), "refused: " + bad);
        True(ChatPrefs.LocalPath(@"C:\Models\My model v2\a.Q4.gguf") && ChatPrefs.LocalPath(@"D:\模型"), "plain paths are fine");

        // a junction on the way
        string real = NewDir("s644-real");
        File.WriteAllBytes(Path.Combine(real, "m.gguf"), [.. "GGUF"u8.ToArray(), 0, 0]);
        string outer = NewDir("s644-outer");
        string link = Path.Combine(outer, "link");
        var mk = Process.Start(new ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, real]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        mk.WaitForExit(10_000);
        True(Directory.Exists(link), "a junction was made for the test");
        var probe = new ChatPrefs();
        probe.ModelFolders.Add(link);
        probe.ModelFiles.Add(Path.Combine(link, "m.gguf"));
        True(ChatModels.Scan(NewDir("s644-none"), probe).Models.All(m => m.Registered), "nothing under a junction is listed");
        True(!ChatModels.PlainChain(link) && ChatModels.PlainChain(real), "PlainChain");
        var sub2 = Directory.CreateDirectory(Path.Combine(real, "sub")).FullName;
        File.WriteAllBytes(Path.Combine(sub2, "deep.gguf"), [.. "GGUF"u8.ToArray(), 0]);
        True(!ChatModels.PlainChain(Path.Combine(link, "sub")), "nor below one");
        using (var f = new FileStream(Path.Combine(real, "m.gguf"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Eq(Path.GetFullPath(Path.Combine(real, "m.gguf")), ChatModels.FinalPath(f.SafeFileHandle), "the handle's own path");
        Directory.Delete(link);

        // one bad value leaves the rest
        string folder = NewDir("s644-keep");
        var parsed = ChatPrefs.Parse(new JsonObject
        {
            ["schema"] = ChatPrefs.Schema, ["gpuLayers"] = 1.5, ["maxTokens"] = 999999999999L, ["temperature"] = "hot", ["preset"] = new string('x', 500),
            ["systemMessage"] = 12, ["modelFolders"] = new JsonArray(folder), ["presets"] = new JsonArray(new JsonObject { ["id"] = "p9", ["name"] = new JsonArray(), ["thinking"] = "Low" }),
            ["sideFolded"] = true,
        }.ToJsonString());
        True(parsed.GpuLayers == -1 && parsed.MaxTokens == ChatPrefs.MaxMaxTokens && parsed.Temperature is null && parsed.Preset == "general" && parsed.SystemMessage == ""
            && parsed.ModelFolders.SequenceEqual([folder]) && parsed.SideFolded && parsed.CustomPresets.Single().Name == "", "the rest is read: " + parsed.ToJson());

        // the limit on what the model is told
        var many = new ChatPrefs();
        for (int i = 0; i < 10; i++) { many.CustomSkills.Add(new ChatSkill("k" + i, "k", "", new string('字', 4000))); many.SkillsOn.Add("k" + i); }
        Eq(ChatPrefs.MaxExtra, many.Extra().Length, "at most MaxExtra");

        string chat = NewDir("s644-agy");
        var model = new S643Model { Wait = 40 };
        model.Part = (_, i) => i < 30 ? new ChatPart("字", false) : null;
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var home = S644Home(view);
            // skill files
            string big = Path.Combine(NewDir("s644-skill"), "big.md");
            File.WriteAllText(big, new string('a', ChatPrefs.MaxSkillFile + 10));
            Wait(home.ImportSkill(big));
            True(vm.HomeChat.Prefs.CustomSkills.Count == 0 && Named<TextBlock>(view, HN.Status).Text == vm.T("chat.v10.skills.badfile"), "over 64 KB: refused");
            string longer = Path.Combine(NewDir("s644-skill"), "長.md");
            File.WriteAllText(longer, new string('b', 6000));
            Wait(home.ImportSkill(longer));
            True(vm.HomeChat.Prefs.CustomSkills.Single() is { Name: "長" } k && k.Prompt.Length == ChatPrefs.MaxSkillPrompt
                && Named<TextBlock>(view, HN.Status).Text == string.Format(vm.T("chat.v10.skills.cut"), ChatPrefs.MaxSkillPrompt), "cut and said");
            string exe = Path.Combine(NewDir("s644-skill"), "x.json");
            File.WriteAllText(exe, "{}");
            Wait(home.ImportSkill(exe));
            Eq(1, vm.HomeChat.Prefs.CustomSkills.Count, "only .md and .txt");
            home.CloseOverlay();

            // 釋放模型 while answering
            vm.HomeChat.Prefs.HardwareConsent = true;
            vm.HomeChat.Machine = S644Machine;
            S642Say(view, "長一點");
            Pump(() => vm.HomeChat.Answering);
            home.ShowHardware();
            Pump(() => S621Has(view, HN.HwRelease));
            S643Click(view, HN.HwRelease);
            Pump(() => Named<TextBlock>(view, HN.Status).Text == vm.T("chat.v10.hw.busy"));
            True(vm.HomeChat.Answering, "nothing was stopped");
            home.CloseOverlay();
            S643Click(view, HN.Stop);
            Pump(() => !vm.HomeChat.Answering);

            // 設定's tabs keep what was typed; closing without saving keeps nothing
            home.ShowSettings("general");
            Pump(() => S621Has(view, HN.SetSystem));
            Named<TextBox>(view, HN.SetSystem).Text = "跨分頁";
            S643Click(view, HN.SettingsTab("hardware"));
            Pump(() => S621Has(view, HN.SetMaxTokens));
            Named<NumericUpDown>(view, HN.SetMaxTokens).Value = 256;
            S643Click(view, HN.SettingsTab("general"));
            Pump(() => S621Has(view, HN.SetSystem) && Named<TextBox>(view, HN.SetSystem).Text == "跨分頁");
            Eq("", vm.HomeChat.Prefs.SystemMessage, "not saved yet");
            S643Click(view, HN.SettingsSave);
            Pump(() => ChatPrefs.Load(chat) is { SystemMessage: "跨分頁", MaxTokens: 256 } q && q.HardwareConsent == true);
            home.ShowSettings("general");
            Pump(() => S621Has(view, HN.SetSystem));
            Named<TextBox>(view, HN.SetSystem).Text = "不存";
            home.CloseOverlay();
            Eq("跨分頁", vm.HomeChat.Prefs.SystemMessage, "closed without saving");

            // menus inside the page
            foreach (var (w, h) in new[] { (900.0, 500.0), (700.0, 460.0) })
            {
                (window.Width, window.Height) = (w, h);
                Pump(() => true);
                foreach (var (button, menu) in new[] { (HN.More, HN.MoreMenu), (HN.ModelPill, HN.ModelMenu), (HN.Ctx, HN.CtxPop) })
                {
                    if (!S621Has(view, button)) continue;
                    S643Click(view, button);
                    Pump(() => S621Has(view, menu));
                    Pump(() => true);
                    True(S644Inside(Named<Border>(view, menu), window), $"{w}x{h}: {menu} inside the page");
                    home.CloseOverlay();
                }
                home.ShowSettings("hardware");
                Pump(() => S621Has(view, HN.SettingsSheet));
                Pump(() => true);
                True(S644Inside(Named<Border>(view, HN.SettingsSheet), window), $"{w}x{h}: 設定 inside the page");
            }
            (window.Width, window.Height) = (1280, 820);
            Pump(() => true);
            True(S644Inside(Named<Border>(view, HN.SettingsSheet), window), "設定 fits again after the window grew");
            home.CloseOverlay();

            // a window that comes late does not cover a newer one
            home.ShowModels();
            home.ShowSkills();
            Pump(() => S621Has(view, HN.SkillsSheet));
            Pump(() => true);
            Thread.Sleep(200);
            Pump(() => true);
            True(S621Has(view, HN.SkillsSheet) && !S621Has(view, HN.ModelsSheet), "the newer window stays");
            home.CloseOverlay();
        }
        finally { Close(window, vm); }

        // contrast in light (WCAG): the words that are drawn on these colours
        static double L(Color c)
        {
            static double Ch(byte v) { double s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
            return 0.2126 * Ch(c.R) + 0.7152 * Ch(c.G) + 0.0722 * Ch(c.B);
        }
        static double Ratio(Color a, Color b) { double x = L(a), y = L(b); return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05); }
        static Color Over(Color top, Color under) => Color.FromRgb((byte)((top.R * top.A + under.R * (255 - top.A)) / 255), (byte)((top.G * top.A + under.G * (255 - top.A)) / 255), (byte)((top.B * top.A + under.B * (255 - top.A)) / 255));
        foreach (var (look, name) in new[] { (ChatLook.Light, "light"), (ChatLook.Dark, "dark") })
        {
            var softOnHover = Over(look["AccentSoft"], look["Hover"]);
            var twiceSoft = Over(look["AccentSoft"], Over(look["AccentSoft"], look["Raised"]));
            foreach (var (fore, back, what) in new[] { (look["OnAccent"], look["AccentStrong"], "primary"), (look["Red"], look["Raised"], "red"), (look["AccentText"], softOnHover, "tag"),
                (look["AccentText"], twiceSoft, "preset row"), (look["Muted"], look["Raised"], "muted"), (look["Text"], look["Page"], "text"), (look["AccentText"], look["Raised"], "accent text") })
                True(Ratio(fore, back) >= 4.5, $"{name} {what}: {Ratio(fore, back):0.00}");
        }
    }
}
