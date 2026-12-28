using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using DuplexScanPDF.Shell.UI.HomeChat;

namespace DuplexScanPDF.Shell.Desktop;

/// <summary>S6.49 (spec 5, "先運行測試"): the real WebView2 preview in a real window, before anything of Leaf Studio's data is opened.
///   --canvas-selftest &lt;result.json&gt; &lt;data folder&gt; &lt;port&gt;
/// The port is a counting server of the test on 127.0.0.1 (tools/smoke_canvas.py): every request the page tries goes there, and it must
/// get none. Phase 1: a Canvas page (with its CSP): its script runs; fetch, window.open and a link click are refused. Phase 2: a page
/// without the CSP: the web view itself refuses its requests. Automated only: AUTOMATED_PASS_ONLY at most.</summary>
internal static class CanvasSelfTest
{
    private sealed class TestApp : Application
    {
        public override void Initialize() => Styles.Add(new FluentTheme());
    }

    public static int Run(string resultPath, string data, int port, double seconds = 60)
    {
        var started = Stopwatch.StartNew();
        string error = "", phase1 = "", phase2 = "", phase4 = "", problem = "";
        double hungAfter = -1;
        double maxGap = 0, last = -1;
        int stage = 0;
        double stageAt = 0;
        WebView2Preview? preview = null;
        string runtime = WebView2Preview.Runtime() ?? "";
        string p = port.ToString(CultureInfo.InvariantCulture);
        string u = "http://127.0.0.1:" + p;
        // agy649 #14: every way out goes to the test's own counting server (never a name to look up); none may reach it
        string page1 = ChatCanvas.Page("html", "<p id=\"p\">canvas test</p><a id=\"a\" href=\"" + u + "/link\">link</a>"
            + "<meta http-equiv=\"refresh\" content=\"1;url=" + u + "/meta\">"
            + "<iframe srcdoc=\"&lt;img src='" + u + "/frame'&gt;\"></iframe><iframe src=\"" + u + "/iframe\"></iframe>"
            + "<form id=\"fm\" action=\"" + u + "/form\" method=\"post\"><input name=\"x\" value=\"1\"></form><script>"
            + "window.__leaf={ran:true};"
            + "fetch('" + u + "/csp').then(function(){__leaf.fetch='loaded';},function(){__leaf.fetch='blocked';});"
            + "try{new WebSocket('ws://127.0.0.1:" + p + "/ws');}catch(e){}"
            + "try{var w=window.open('" + u + "/open');__leaf.open=(w===null)?'null':'window';}catch(e){__leaf.open='threw';}"
            + "__leaf.print=String(window.print).indexOf('native code')<0;try{window.print();}catch(e){}"
            + "setTimeout(function(){document.getElementById('a').click();__leaf.clicked=true;},300);"
            + "setTimeout(function(){try{document.getElementById('fm').submit();}catch(e){}__leaf.submitted=true;},500);"
            + "setTimeout(function(){location.href='" + u + "/location';},700);"
            + "</script>");
        string page2 = "<!DOCTYPE html><html><body><img src=\"http://127.0.0.1:" + p + "/img\"><script>window.__leaf={ran:true};"
            + "fetch('http://127.0.0.1:" + p + "/raw').then(function(r){__leaf.fetch='status'+r.status;},function(){__leaf.fetch='blocked';});"
            + "</script></body></html>";
        string page3 = ChatCanvas.Page("html", "<p>busy</p><script>setTimeout(function(){for(;;){}},300);</script>");
        string page4 = ChatCanvas.Page("html", "<p>after</p><script>window.__leaf={after:true};</script>");
        var builder = AppBuilder.Configure<TestApp>().UsePlatformDetect().LogToTrace();
        builder.AfterSetup(app =>
        {
            preview = WebView2Preview.TryCreate(data) as WebView2Preview;
            var window = new Window { Width = 800, Height = 600, Title = DuplexScanPDF.Dsp.TestTitle.Of("Leaf Studio canvas self-test"), Content = preview?.View ?? new TextBlock { Text = "no WebView2" } };
            window.Show();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Background, (_, _) =>
            {
                double now = started.Elapsed.TotalSeconds;
                if (last >= 0) maxGap = Math.Max(maxGap, now - last);
                last = now;
                try
                {
                    if (preview is null) { error = "no WebView2 runtime"; stage = 99; }
                    else if (stage == 0 && preview.Ready) { preview.Show(page1); stage = 1; stageAt = now; }
                    else if (stage == 1 && now - stageAt > 3) { stage = 2; _ = Read(1); }
                    else if (stage == 3) { preview.Show(page2); stage = 4; stageAt = now; }
                    else if (stage == 4 && now - stageAt > 3) { stage = 5; _ = Read(2); }
                    // phase 3 (W2 A): a page whose script never lets go is stopped after about 10 s; a page after it works
                    else if (stage == 6) { preview.Problem += k => problem = k; preview.Show(page3); stage = 7; stageAt = now; }
                    else if (stage == 7 && problem.Length > 0) { hungAfter = now - stageAt; stage = 8; }
                    else if (stage == 7 && now - stageAt > 30) { error = "the hanging page was not stopped"; stage = 99; }
                    else if (stage == 8 && now - stageAt > hungAfter + 2) { preview.Show(page4); stage = 9; stageAt = now; }
                    else if (stage == 9 && now - stageAt > 3) { stage = 10; _ = Read(4); }
                }
                catch (Exception e) { error = e.GetType().Name + ": " + e.Message; stage = 99; }
                if ((stage >= 12 || now > seconds) && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d) d.Shutdown();
            });
            timer.Start();

            async Task Read(int phase)
            {
                try
                {
                    string got = await preview!.Run("JSON.stringify(window.__leaf || null)");
                    if (phase == 1) { phase1 = got; stage = 3; }
                    else if (phase == 2) { phase2 = got; stage = 6; }
                    else { phase4 = got; stage = 12; }
                }
                catch (Exception e) { error = e.GetType().Name + ": " + e.Message; stage = 99; }
            }
        });
        builder.StartWithClassicDesktopLifetime([]);
        static JsonElement? Parse(string s)
        {
            try
            {
                // ExecuteScriptAsync gives JSON of the string JSON.stringify made
                string inner = JsonSerializer.Deserialize<string>(s) ?? "null";
                return JsonSerializer.Deserialize<JsonElement>(inner);
            }
            catch (Exception e) when (e is JsonException or ArgumentException) { return null; }
        }
        var one = Parse(phase1);
        var two = Parse(phase2);
        string Field(JsonElement? e, string name) => e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) ? v.ToString() : "";
        bool ok = error.Length == 0 && preview is not null
                  && Field(one, "ran") == "True" && Field(one, "fetch") == "blocked" && Field(one, "open") == "null" && Field(one, "clicked") == "True"
                  && Field(one, "print") == "True" && Field(one, "submitted") == "True"
                  && preview.Refused >= 2 && preview.Windows >= 1 && preview.Allowed.StartsWith("data:text/html", StringComparison.OrdinalIgnoreCase)
                  && Field(two, "ran") == "True" && Field(two, "fetch") is "blocked" or "status403" && preview.Blocked >= 2
                  && problem == "chat.canvas.hung" && hungAfter is >= 9 and < 20 && preview.Hung >= 1 && Parse(phase4) is { } four && Field(four, "after") == "True"
                  && maxGap < 1.5;
        File.WriteAllText(resultPath, JsonSerializer.Serialize(new
        {
            scenario = "canvas-selftest", ok, error, runtime,
            phase1 = one?.ToString() ?? phase1, phase2 = two?.ToString() ?? phase2, phase4, problem, hung_after_s = Math.Round(hungAfter, 1),
            allowed = preview?.Allowed ?? "", blocked = preview?.Blocked ?? -1, refused = preview?.Refused ?? -1, windows = preview?.Windows ?? -1,
            max_ui_gap_s = Math.Round(maxGap, 3),
        }));
        return ok ? 0 : 1;
    }
}
