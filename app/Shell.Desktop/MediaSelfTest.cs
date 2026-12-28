using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;

namespace DuplexScanPDF.Shell.Desktop;

/// <summary>S6.81 (M1 A): the 工作台's player (WebView2) in a real window, before anything of Leaf Studio's data is opened.
///   --media-selftest &lt;result.json&gt; &lt;work folder&gt; &lt;port&gt;
/// A 3-second WAV the test makes is played (muted, so the policy lets a script start it): its length is known, it plays on, a jump to
/// 2 s lands there (the file given in parts). The page then asks for another address of the player's, and for the test's counting
/// server on 127.0.0.1 (tools/smoke_media.py), and tries to go there: all refused, the server gets nothing. Automated only:
/// AUTOMATED_PASS_ONLY at most.</summary>
internal static class MediaSelfTest
{
    private sealed class TestApp : Application
    {
        public override void Initialize() => Styles.Add(new FluentTheme());
    }

    public static int Run(string resultPath, string work, int port, double seconds = 60)
    {
        var started = Stopwatch.StartNew();
        Directory.CreateDirectory(work);
        string wav = Path.Combine(work, "tone.wav");
        File.WriteAllBytes(wav, Tone(3));
        string error = MediaSelfTest.Ranges(), loaded = "", playing = "", jumped = "", asked = "";
        double maxGap = 0, last = -1, stageAt = 0;
        int stage = 0;
        WebView2Media? player = null;
        string runtime = WebView2Preview.Runtime() ?? "";
        string u = "http://127.0.0.1:" + port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var builder = AppBuilder.Configure<TestApp>().UsePlatformDetect().LogToTrace();
        builder.AfterSetup(app =>
        {
            player = WebView2Media.TryCreate(Path.Combine(work, "data"), wav) as WebView2Media;
            var window = new Window { Width = 640, Height = 360, Title = DuplexScanPDF.Dsp.TestTitle.Of("Leaf Studio media self-test"), Content = player?.View ?? new TextBlock { Text = "no WebView2" } };
            window.Show();
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Background, (_, _) =>
            {
                double now = started.Elapsed.TotalSeconds;
                if (last >= 0) maxGap = Math.Max(maxGap, now - last);
                last = now;
                try
                {
                    if (player is null) { error = "no WebView2 runtime"; stage = 99; }
                    else if (stage == 0 && player.Ready) { stage = 1; stageAt = now; }
                    else if (stage == 1 && now - stageAt > 2) { stage = 2; _ = Ask("JSON.stringify({d:m.duration,r:m.readyState,e:m.error?m.error.code:0,p:m.paused?1:0,t:m.currentTime,w:Math.round(m.getBoundingClientRect().width),v:window.innerWidth})", s => { loaded = s; stage = 3; }); }
                    else if (stage == 3) { stage = 4; stageAt = now; _ = Ask("m.muted=true;m.play().then(function(){window.__p='ok';},function(x){window.__p='no:'+x.name;});'1'", _ => { }); }
                    else if (stage == 4 && now - stageAt > 1.5) { stage = 5; _ = Ask("JSON.stringify({t:m.currentTime,p:m.paused,q:window.__p||''})", s => { playing = s; stage = 6; }); }
                    else if (stage == 6) { stage = 7; stageAt = now; _ = Ask("m.pause();m.currentTime=2;'1'", _ => { }); }
                    else if (stage == 7 && now - stageAt > 1) { stage = 8; _ = Ask("JSON.stringify({t:m.currentTime,s:m.seeking})", s => { jumped = s; stage = 9; }); }
                    else if (stage == 9)
                    {
                        stage = 10;
                        stageAt = now;
                        _ = Ask("window.__f=[];['" + WebView2Media.Address + "x','" + u + "/fetch'].forEach(function(a){fetch(a).then(function(r){__f.push(r.status);},"
                            + "function(){__f.push('blocked');});});var i=new Image();i.src='" + u + "/img';setTimeout(function(){location.href='" + u + "/go';},300);'1'", _ => { });
                    }
                    else if (stage == 10 && now - stageAt > 3) { stage = 11; _ = Ask("JSON.stringify(window.__f||null)", s => { asked = s; stage = 12; }); }
                }
                catch (Exception e) { error = e.GetType().Name + ": " + e.Message; stage = 99; }
                if ((stage >= 12 || now > seconds) && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime d) d.Shutdown();
            });
            timer.Start();

            async Task Ask(string script, Action<string> then)
            {
                try { then(Unwrap(await player!.Run(script))); }
                catch (Exception e) { error = e.GetType().Name + ": " + e.Message; stage = 99; }
            }
        });
        builder.StartWithClassicDesktopLifetime([]);
        static string Unwrap(string s)
        {
            try { return JsonSerializer.Deserialize<string>(s) ?? s; }
            catch (Exception e) when (e is JsonException or ArgumentException) { return s; }
        }
        static JsonElement? Parse(string s)
        {
            try { return JsonSerializer.Deserialize<JsonElement>(s); }
            catch (Exception e) when (e is JsonException or ArgumentException) { return null; }
        }
        double Num(string json, string name) => Parse(json) is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : -1;
        var refusals = Parse(asked) is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray().Select(x => x.ToString()).ToList() : [];
        bool ok = error.Length == 0 && player is not null
                  && Math.Abs(Num(loaded, "d") - 3) < 0.1 && Num(loaded, "e") == 0
                  && Num(loaded, "p") == 1 && Num(loaded, "t") == 0          // nothing plays by itself
                  && Num(loaded, "w") >= Num(loaded, "v") * 0.8          // and it is there to see: most of the width (manual check 12-23: it was 0 wide)
                  && player.Parts >= 1          // given as the range the player asked
                  && Num(playing, "t") > 0.3
                  && Math.Abs(Num(jumped, "t") - 2) < 0.2
                  && refusals.Count == 2 && refusals.All(r => r is "403" or "blocked")
                  && player.Served >= 1 && player.Refused >= 1          // the page's own rules stop most requests before the web view counts them
                  && maxGap < 1.5;
        File.WriteAllText(resultPath, JsonSerializer.Serialize(new
        {
            scenario = "media-selftest", ok, error, runtime, loaded, playing, jumped, asked,
            served = player?.Served ?? -1, parts = player?.Parts ?? -1, blocked = player?.Blocked ?? -1, refused = player?.Refused ?? -1,
            max_ui_gap_s = Math.Round(maxGap, 3),
        }));
        return ok ? 0 : 1;
    }

    /// <summary>The ranges given (checked before the window: one plain range, or 416).</summary>
    internal static string Ranges()
    {
        const long size = 1000;
        var bad = new[] { "bytes=abc-", "bytes=5--10", "bytes=999999999999999999999999-", "bytes=10-5", "bytes=-0", "bytes=0-1,5-6", "bytes=1000-", " bytes=0-", "bytes=+1-2", "items=0-1" }
            .Where(r => WebView2Media.Range(r, size) is not null).ToList();
        var good = new (string R, long F, long T)[] { ("bytes=0-", 0, 999), ("bytes=10-19", 10, 19), ("bytes=-100", 900, 999), ("bytes=-5000", 0, 999), ("bytes=990-5000", 990, 999) }
            .Where(g => WebView2Media.Range(g.R, size) != (g.F, g.T)).Select(g => g.R).ToList();
        return bad.Count == 0 && good.Count == 0 ? "" : "taken: " + string.Join(" ", bad) + " wrong: " + string.Join(" ", good);
    }

    /// <summary>A 440 Hz tone, 16-bit mono 22,050 Hz, <paramref name="seconds"/> long.</summary>
    internal static byte[] Tone(int seconds)
    {
        const int rate = 22050;
        int samples = rate * seconds;
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8);
        w.Write(36 + samples * 2);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(rate);
        w.Write(rate * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8);
        w.Write(samples * 2);
        for (int i = 0; i < samples; i++) w.Write((short)(Math.Sin(2 * Math.PI * 440 * i / rate) * 8000));
        w.Flush();
        return ms.ToArray();
    }
}
