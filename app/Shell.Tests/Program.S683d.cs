extern alias leafcore;

using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.AiPrograms;
using DuplexScanPDF.Shell.UI.Design;
using leafcore::Leaf.Bridge;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83d (spec _handoff/S6_83d_PAIR_FOLDER_SPEC_zh_TW.md, J1-J5 A): a folder the person chooses themselves, when pairing and in 範圍.</summary>
internal static partial class Program
{
    /// <summary>T766 (J2 A): Leaf Studio's own folders and those of %APPDATA%, %LOCALAPPDATA% (and inside them), a whole drive, the whole
    /// user folder and above it may not be given; a folder inside the user folder may.</summary>
    [SupportedOSPlatform("windows")]
    private static void T766WhichFolders()
    {
        string profile = @"C:\Users\someone", leaf = @"C:\Users\someone\AppData\Local\Leaf Studio", roaming = @"C:\Users\someone\AppData\Roaming";
        string? Why(string f) => AiPrograms.WhyNot(f, [leaf, roaming], profile);
        Eq("ai.pick.leaf", Why(leaf), "Leaf Studio's own");
        Eq("ai.pick.leaf", Why(leaf + @"\projects"), "inside it");
        Eq("ai.pick.leaf", Why(roaming + @"\Other\"), "inside %APPDATA%");
        Eq("ai.pick.big", Why(@"C:\"), "a whole drive");
        Eq("ai.pick.big", Why(@"D:\"), "another whole drive");
        Eq("ai.pick.bad", Why(@"D:"), "a drive without \\ is not a full path");
        Eq("ai.pick.big", Why(profile), "the whole user folder");
        Eq("ai.pick.big", Why(@"C:\Users"), "above it");
        Eq("ai.pick.bad", Why(@"relative\folder"), "not a full path");
        Eq("ai.pick.bad", Why(""), "nothing");
        Eq<string?>(null, Why(profile + @"\Documents\work"), "inside the user folder: may be given");
        Eq<string?>(null, Why(@"C:\Users\someone2"), "another folder that only starts the same");
        Eq<string?>(null, Why(@"D:\projects"), "another drive's folder");
        // the real one: also %APPDATA% and %LOCALAPPDATA% themselves
        var (ai, _, _, _, _) = S682cAi();
        try
        {
            Eq("ai.pick.leaf", ai.WhyNot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)), "%LOCALAPPDATA%");
            Eq("ai.pick.leaf", ai.WhyNot(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData)), "%APPDATA%");
            Eq("ai.pick.big", ai.WhyNot(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)), "the user folder");
            Eq<string?>(null, ai.WhyNot(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents", "s683d")), "a folder in Documents");
            Eq("ai.pick.leaf", ai.WhyNot(NewDir("s683d-temp")), "inside %LOCALAPPDATA% (a test's folder is in Temp)");
        }
        finally { ai.Dispose(); }
    }

    private sealed class S683dPort : IAiLinkPort
    {
        public Func<CancellationToken, Task<AiScope?>> Answer = c => Task.FromResult<AiScope?>(null);
        public Task<AiScope?> Ask(string name, string code, CancellationToken cancel) => Answer(cancel);
        public IReadOnlyList<string> Folders() => [];
        public Task<string?> Summary(string path, CancellationToken cancel) => Task.FromResult<string?>(null);
        public Task<string?> Outline(string path, CancellationToken cancel) => Task.FromResult<string?>(null);
        public Task<string> Git(string folder, bool diff, Func<string, bool> may, CancellationToken cancel) => Task.FromResult("");
        public Task<IReadOnlyList<AiWindowNow>> Now(CancellationToken cancel) => Task.FromResult<IReadOnlyList<AiWindowNow>>([]);
        public Task<bool> Show(string path, CancellationToken cancel) => Task.FromResult(false);
    }

    /// <summary>T767 (J5 A): the pairing card's time stands still while a folder is chosen, and is whole again after; without it, the
    /// card goes at its time.</summary>
    [SupportedOSPlatform("windows")]
    private static void T767PairingHold()
    {
        string folder = NewDir("s683d-link"), pipe = "leaf-studio-ai-683d-" + Guid.NewGuid().ToString("N"), work = NewDir("s683d-work");
        var port = new S683dPort();
        var host = new AiLinkHost(new AiLinkStore(folder), new S682Secrets(), port, pipe, []) { AskTime = TimeSpan.FromSeconds(1) };
        host.Start();
        try
        {
            host.HoldAsk(true);          // no card: nothing
            var seen = new List<string>();
            port.Answer = async cancel =>
            {
                host.HoldAsk(true);          // the person opens Windows' window
                try { await Task.Delay(2500, cancel); }
                catch (OperationCanceledException) { seen.Add("gone while choosing"); return null; }
                seen.Add("still there after 2.5 s");
                host.HoldAsk(false);          // closed: a whole second again
                var t = System.Diagnostics.Stopwatch.StartNew();
                try { await Task.Delay(5000, cancel); }
                catch (OperationCanceledException) { seen.Add(t.Elapsed.TotalSeconds is > 0.7 and < 3 ? "gone at its time after" : "gone after " + t.Elapsed.TotalSeconds); return null; }
                seen.Add("never gone");
                return new AiScope([work]);
            };
            var client = S682Wait(AiLinkClient.Connect(pipe, TimeSpan.FromSeconds(5), CancellationToken.None))!;
            try
            {
                False(S682Wait(client.Hello("Claude Code", null, null, CancellationToken.None)), "not paired yet");
                var made = S682Wait(client.Pair("Claude Code", "4821", CancellationToken.None), 15);
                Eq("still there after 2.5 s|gone at its time after", string.Join("|", seen), "held, then its time");
                True(made is null, "no answer: not paired");
            }
            finally { _ = client.DisposeAsync(); }

            // without holding: gone at its time
            seen.Clear();
            port.Answer = async cancel =>
            {
                try { await Task.Delay(2500, cancel); }
                catch (OperationCanceledException) { seen.Add("gone"); return null; }
                seen.Add("still there");
                return null;
            };
            var other = S682Wait(AiLinkClient.Connect(pipe, TimeSpan.FromSeconds(5), CancellationToken.None))!;
            try
            {
                False(S682Wait(other.Hello("Codex", null, null, CancellationToken.None)), "not paired yet");
                S682Wait(other.Pair("Codex", "4821", CancellationToken.None), 15);
                Eq("gone", string.Join("|", seen), "not held: gone after a second");
            }
            finally { _ = other.DisposeAsync(); }
        }
        finally { host.Dispose(); }
    }

    /// <summary>T768 (J1, J2, J4 A): the pairing card with no folder of the 工作台: 選其他資料夾… adds the folder chosen, checked; 允許 gives
    /// it; one J2 keeps out is said and not added; the time is held while Windows' window is open; 拒絕 gives nothing; in 範圍 the folders
    /// given stay and one more can be added.</summary>
    private static void T768PickFolder()
    {
        string a = NewDir("s683d-a"), b = NewDir("s683d-b");
        var owner = new Window { Width = 600, Height = 400 };
        owner.Show();
        var picks = new Queue<string?>();
        var was = AiPairDialog.Picker;
        AiPairDialog.Picker = _ => Task.FromResult(picks.Count > 0 ? picks.Dequeue() : null);
        Window? dialog = null;
        void Seen(Window w) => dialog = w;
        AiPairDialog.Opened += Seen;
        try
        {
            var holds = new List<bool>();
            string? Why(string f) => f == b ? "ai.pick.big" : null;
            var prefs = new UiPrefs(null, () => false);
            var asked = AiPairDialog.Choose(owner, "「Claude Code」想要讀取", "4821", [], [], S683bT, prefs, false, CancellationToken.None, Why, holds.Add);
            try { Pump(() => dialog is { IsVisible: true } && S621Has(dialog, AiPairDialog.Pick), 10); }
            catch (TimeoutException) { throw new InvalidOperationException("dialog " + (dialog is null ? "none " + asked.Status + " " + asked.Exception?.InnerException : dialog.IsVisible + " " + string.Join(",", dialog.GetVisualDescendants().OfType<Control>().Select(c => c.Name).Where(n => n is not null)) + " asked " + asked.Status + " " + asked.Exception?.InnerException?.Message)); }
            True(string.Join("\n", dialog!.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text)).Contains("選其他資料夾", StringComparison.Ordinal), "the card says it");
            var pick = Named<Button>(dialog!, AiPairDialog.Pick);
            picks.Enqueue(b);
            pick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => Named<TextBlock>(dialog!, AiPairDialog.Why).IsVisible, 5);
            True(Named<TextBlock>(dialog!, AiPairDialog.Why).Text!.Contains(b, StringComparison.Ordinal) && Named<TextBlock>(dialog!, AiPairDialog.Why).Text!.Contains("範圍太大", StringComparison.Ordinal),
                "why not: " + Named<TextBlock>(dialog!, AiPairDialog.Why).Text);
            False(S621Has(dialog!, AiPairDialog.Folder(0)), "not added");
            Eq("True,False", string.Join(",", holds), "the time held while Windows' window was open");
            picks.Enqueue(a + Path.DirectorySeparatorChar);
            pick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => S621Has(dialog!, AiPairDialog.Folder(0)), 5);
            False(Named<TextBlock>(dialog!, AiPairDialog.Why).IsVisible, "the reason goes");
            True(Named<CheckBox>(dialog!, AiPairDialog.Folder(0)) is { IsChecked: true } box && (string)box.Content! == a, "added, checked, without the last \\");
            pick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));          // Windows' window closed with nothing
            Pump(() => holds.Count == 6, 5);
            False(S621Has(dialog!, AiPairDialog.Folder(1)), "nothing chosen: nothing added");
            picks.Enqueue(a);
            pick.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => holds.Count == 8, 5);
            False(S621Has(dialog!, AiPairDialog.Folder(1)), "the same one again: once");
            Named<Button>(dialog!, AiPairDialog.Allow).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => asked.IsCompleted, 5);
            Eq(a, string.Join("|", asked.Result ?? ["(none)"]), "允許 gives it");

            // 拒絕 gives nothing
            dialog = null;
            var refused = AiPairDialog.Choose(owner, "「Codex」想要讀取", "1234", [], [], S683bT, prefs, false, CancellationToken.None, Why, holds.Add);
            Pump(() => dialog is { IsVisible: true } && S621Has(dialog, AiPairDialog.Pick), 10);
            picks.Enqueue(a);
            Named<Button>(dialog!, AiPairDialog.Pick).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => S621Has(dialog!, AiPairDialog.Folder(0)), 5);
            Named<Button>(dialog!, AiPairDialog.Refuse).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => refused.IsCompleted, 5);
            True(refused.Result is null, "拒絕: nothing");

            // 範圍: the folders given stay, one more is added
            dialog = null;
            string c = NewDir("s683d-c");
            var scope = AiPairDialog.Choose(owner, "範圍", null, [b], [b], S683bT, prefs, false, CancellationToken.None, null);
            Pump(() => dialog is { IsVisible: true } && S621Has(dialog, AiPairDialog.Pick), 10);
            picks.Enqueue(c);
            Named<Button>(dialog!, AiPairDialog.Pick).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => S621Has(dialog!, AiPairDialog.Folder(1)), 5);
            Named<Button>(dialog!, AiPairDialog.Allow).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump(() => scope.IsCompleted, 5);
            Eq(b + "|" + c, string.Join("|", scope.Result ?? ["(none)"]), "both");
        }
        finally
        {
            AiPairDialog.Opened -= Seen;
            AiPairDialog.Picker = was;
            owner.Close();
        }
    }
}
