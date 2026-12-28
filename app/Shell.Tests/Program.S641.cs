extern alias leafcore;

using System.Diagnostics;
using System.Text.Json.Nodes;
using DuplexScanPDF.Shell.UI;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.41 T512 (spec _handoff/S6_41_CHAT_TRANSLATE_SPEC_zh_TW.md, T2-T5 A): Leaf Chat prepares ④ 翻譯; the person translates.</summary>
internal static partial class Program
{
    private const string S641Png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==";

    private static void T512ChatTranslate()
    {
        string leaf = NewDir("s641-leaf"), files = NewDir("s641-files"), own = NewDir("s641-own");
        File.WriteAllBytes(Path.Combine(files, "頁.png"), Convert.FromBase64String(S641Png));
        File.WriteAllText(Path.Combine(files, "說明.txt"), "文字");
        File.WriteAllBytes(Path.Combine(own, "自己的.png"), Convert.FromBase64String(S641Png));
        var (s, a, root) = S633Project(leaf, files, "甲");
        var page = s.RegisterSource(a, root.Id, "頁.png").Value.Id.Value;
        var text = s.RegisterSource(a, root.Id, "說明.txt").Value.Id.Value;
        s.Dispose();
        var (window, vm, view, pipe, _) = S634Open(leaf);
        try
        {
            S634On(vm);
            Pump(() => S621Has(view, UI.Chat.ChatCard.Names.Pair));
            using var chat = S634Paired(vm, view, pipe);
            var read = vm.Chat.SetRead(a, true);
            Pump(() => read.IsCompleted);
            JsonObject Prepare(Guid source) => chat.Invoke("translate.prepare", a.Value, new JsonObject { ["sourceId"] = source.ToString("D") });
            JsonObject Status() => chat.Invoke("translate.status", a.Value);

            Eq("{\"open\":false}", Status()["output"]!.ToJsonString(), "nothing loaded");
            Eq("BRIDGE_UNSUPPORTED", (string?)Prepare(text)["error"]?["code"], "a text file is not for ④");
            Eq(ShellViewModel.SettingsKey, vm.CurrentKey, "nothing moved");

            // the person's own file: not told; not held (nothing changed), so it may be replaced
            vm.Navigate(ShellViewModel.TranslateKey);
            Pump(() => vm.Translate is { Busy: false }, 30);            // its settings are read first
            var mine = vm.Translate!.OpenSources([Path.Combine(own, "自己的.png")]);
            Pump(() => mine.IsCompleted && !vm.Translate.Busy, 30);
            True(vm.Translate.Work is not null, "the person's file opened: " + vm.Translate.Status);
            var status = Status()["output"]!.ToJsonString();
            True(status == "{\"open\":false}" && !status.Contains("自己的", StringComparison.Ordinal), "the person's file is not told about");
            vm.Navigate(ShellViewModel.Home);
            Pump(() => vm.CurrentKey == ShellViewModel.Home);

            double longest = 0;
            var limit = Stopwatch.StartNew();
            var started = chat.Start("translate.prepare", a.Value, new JsonObject { ["sourceId"] = page.ToString("D") });
            for (bool end = false; !end;)
            {
                var one = Stopwatch.StartNew();
                Pump(() => { end = started.IsCompleted; return true; });
                longest = Math.Max(longest, one.Elapsed.TotalSeconds);
                True(limit.Elapsed.TotalSeconds < 60, "in time");
            }
            var done = (JsonObject)started.Result!["result"]!;
            Eq("succeeded", (string?)done["status"], "prepared: " + done.ToJsonString());
            True((int?)done["output"]!["pages"] == 1 && (string?)done["output"]!["engine"] == vm.Translate.EngineSettings.Kind, "one page, the engine ④ has");
            True(vm.CurrentKey == ShellViewModel.TranslateKey && vm.Translate.Work!.Pages[0].Path.EndsWith("頁.png", StringComparison.Ordinal), "④ shows it");
            True(!vm.Translate.Translating && vm.Translate.Work!.Progress().Done == 0, "nothing translated");
            Console.WriteLine($"  note: T512 longest pause {longest:0.000}s");
            True(longest < 1.5, "the window stays responsive");
            var open = Status()["output"]!;
            True((bool?)open["open"] == true && (int?)open["pages"] == 1 && (bool?)open["translating"] == false, "its state: " + open.ToJsonString());

            // a glossary typed and not saved: not replaced, and nothing moves (agy 4, 2)
            var box = Named<Avalonia.Controls.TextBox>(view, UI.Translate.TranslatePage.Names.Glossary);
            box.Text = "dog=狗";
            vm.Navigate(ShellViewModel.Home);
            Pump(() => vm.CurrentKey == ShellViewModel.Home);
            vm.Navigate(ShellViewModel.TranslateKey);
            box = Named<Avalonia.Controls.TextBox>(view, UI.Translate.TranslatePage.Names.Glossary);
            box.Text = "dog=狗";
            Pump(() => true);
            var kept = vm.Translate.Work;
            Eq("BRIDGE_BUSY", (string?)Prepare(page)["error"]?["code"], "a glossary not saved is not replaced");
            True(ReferenceEquals(kept, vm.Translate.Work) && box.Text == "dog=狗", "the draft stays");
            box.Text = vm.Translate.GlossaryText;
            Pump(() => true);

            // too slow: BRIDGE_FAILED, and the page is not switched (agy 7)
            vm.Navigate(ShellViewModel.Home);
            Pump(() => vm.CurrentKey == ShellViewModel.Home);
            vm.Chat.TranslateLoadTime = TimeSpan.Zero;
            var late = Prepare(page);
            vm.Chat.TranslateLoadTime = TimeSpan.FromSeconds(30);
            True((string?)late["error"]?["code"] == "BRIDGE_FAILED" && (string?)late["error"]?["detail"] == "time", "too slow: " + late.ToJsonString());
            Eq(ShellViewModel.Home, vm.CurrentKey, "nothing shown");
            vm.Navigate(ShellViewModel.TranslateKey);
            Pump(() => vm.CurrentKey == ShellViewModel.TranslateKey);

            // the person changed something: not replaced (T3 A)
            vm.Translate.SetGlossary("cat=貓");
            Pump(() => vm.Translate.HasUnsaved);
            var held = vm.Translate.Work;
            Eq("BRIDGE_BUSY", (string?)Prepare(page)["error"]?["code"], "unsaved work is not replaced");
            True(ReferenceEquals(held, vm.Translate.Work) && vm.Translate.GlossaryText.Contains("貓", StringComparison.Ordinal), "it stays as it was");

            // the person opens another file: no more state
            held!.Dirty = false;
            var other = vm.Translate.OpenSources([Path.Combine(own, "自己的.png")]);
            Pump(() => other.IsCompleted && !vm.Translate.Busy && !ReferenceEquals(vm.Translate.Work, held), 30);
            Eq("{\"open\":false}", Status()["output"]!.ToJsonString(), "only what Leaf Chat loaded");
            True(File.Exists(Path.Combine(files, "頁.png")) && Directory.GetFiles(files).Length == 2, "nothing written in the project folder");
        }
        finally { Close(window, vm); }
    }
}
