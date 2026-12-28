using System.Runtime.Versioning;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Themes.Fluent;
using DuplexScanPDF.Shell.UI;

namespace DuplexScanPDF.Shell.Desktop;

/// <summary>S6.82 (K2, K8 A): Leaf Studio.exe --dock-selftest &lt;result.json&gt;: two real windows of this program (no other program is
/// started, nothing of Leaf Studio's data is opened); the steps are behind ShellServices.DockSelfTest. The window's thread must never wait
/// 1.5 s. Automated only: AUTOMATED_PASS_ONLY at most.</summary>
[SupportedOSPlatform("windows")]
internal static class DockSelfTest
{
    private sealed class TestApp : Application
    {
        public override void Initialize() => Styles.Add(new FluentTheme());
    }

    public static int Run(string resultPath, double seconds = 60)
    {
        JsonObject? result = null;
        var builder = AppBuilder.Configure<TestApp>().UsePlatformDetect().LogToTrace();
        builder.AfterSetup(_ =>
        {
            var other = new Window { Width = 700, Height = 500, Title = DuplexScanPDF.Dsp.TestTitle.Of("Leaf dock self-test: the other program"), Position = new PixelPoint(120, 120) };
            var leaf = new Window { Width = 500, Height = 400, Title = DuplexScanPDF.Dsp.TestTitle.Of("Leaf dock self-test: Leaf"), Position = new PixelPoint(300, 200) };
            other.Show();
            leaf.Show();
            ShellServices.DockSelfTest(other, leaf, seconds, r => result = r);
        });
        int exit = builder.StartWithClassicDesktopLifetime([], ShutdownMode.OnLastWindowClose);
        result ??= new JsonObject { ["ok"] = false, ["error"] = "no result" };
        bool ok = (bool?)result["ok"] == true && (double?)result["max_ui_gap_s"] < 1.5;
        result["ok"] = ok;
        result["exit"] = exit;
        File.WriteAllText(resultPath, result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return ok ? 0 : 1;
    }
}
