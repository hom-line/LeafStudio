using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using DuplexScanPDF.Shell.UI.HomeChat;

namespace DuplexScanPDF.Shell.Desktop;

/// <summary>S6.50 (V6 A): the real Windows recognizer, given a sound file instead of the microphone. Windows' Chinese voice reads two fixed
/// sentences into a WAV file in the test's own folder; <see cref="WindowsDictation"/> listens to it. Pass: at least half of the sentences'
/// characters come back in order, the recognizer is the one for Chinese, adaptation was turned off. No Chinese voice or recognizer: NOT_RUN.
/// Nothing of the user's is read or written; no internet; no microphone.</summary>
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
internal static class DictationSelfTest
{
    internal const string Sentences = "今天天氣很好，我們去公園散步。請幫我把這份文件翻譯成英文。";

    public static int Run(string resultPath, string work)
    {
        Directory.CreateDirectory(work);
        string wav = Path.Combine(work, "dictation.wav");
        var clock = Stopwatch.StartNew();
        string error = "", said = "", engine = "";
        bool forLanguage = false, notRun = false, timedOut = false;
        bool? adaptationOff = null;
        int heard = 0;
        try
        {
            // agy650 #8: no Chinese voice is NOT_RUN; a voice that fails to make the file is a failure
            string? spoken = Speak(Sentences, wav);
            if (spoken == "no Chinese voice") { notRun = true; error = spoken; }
            else if (spoken is not null) error = spoken;
            else
            {
                var dictation = new WindowsDictation(wav);
                var found = dictation.Engine("zh");
                // agy650 #7: only another language's recognizer: NOT_RUN too
                if (found is null || !found.ForLanguage) { notRun = true; error = found is null ? "no recognizer" : "no Chinese recognizer (" + found.Name + ")"; }
                else
                {
                    (engine, forLanguage) = (found.Name, found.ForLanguage);
                    var all = new StringBuilder();
                    using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                    dictation.Listen("zh", _ => Interlocked.Increment(ref heard), s => { lock (all) all.Append(s); }, stop.Token);
                    said = all.ToString();
                    timedOut = stop.IsCancellationRequested;   // agy650 #9: the end of the sound never came
                    adaptationOff = dictation.AdaptationOff;
                }
            }
        }
        catch (DictationException e) { error = e.Key; }
        catch (Exception e) when (e is not OutOfMemoryException) { error = e.GetType().Name + ": " + e.Message; }
        finally
        {
            try { File.Delete(wav); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        double match = Match(Sentences, said);
        bool ok = !notRun && error.Length == 0 && !timedOut && forLanguage && adaptationOff == true && match >= 0.5;
        File.WriteAllText(resultPath, JsonSerializer.Serialize(new
        {
            scenario = "dictation-selftest", ok, not_run = notRun, error, engine, for_language = forLanguage, adaptation_off = adaptationOff,
            expected = Sentences, said, match = Math.Round(match, 3), timed_out = timedOut, wav_left = File.Exists(wav), hypotheses = heard, seconds = Math.Round(clock.Elapsed.TotalSeconds, 1),
        }, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
        return notRun ? 3 : ok ? 0 : 1;
    }

    /// <summary>The longest common subsequence of the letters (punctuation and spaces left out) over the longer of the two (agy650 #9: extra
    /// words count against it too).</summary>
    internal static double Match(string expected, string said)
    {
        string a = new([.. expected.Where(char.IsLetterOrDigit)]), b = new([.. said.Where(char.IsLetterOrDigit)]);
        if (a.Length == 0 || b.Length == 0) return 0;
        var row = new int[b.Length + 1];
        foreach (char c in a)
        {
            int diagonal = 0;
            for (int j = 1; j <= b.Length; j++)
            {
                int up = row[j];
                row[j] = c == b[j - 1] ? diagonal + 1 : Math.Max(row[j], row[j - 1]);
                diagonal = up;
            }
        }
        return (double)row[b.Length] / Math.Max(a.Length, b.Length);
    }

    /// <summary>Windows' Chinese voice reads <paramref name="text"/> into a 22 kHz 16-bit mono WAV file. Null: done; else why not
    /// ("no Chinese voice", or what failed).</summary>
    private static string? Speak(string text, string wav)
    {
        string? why = "no Chinese voice";
        var thread = new Thread(() =>
        {
            dynamic? voice = null, stream = null, format = null, voices = null;
            try
            {
                voice = Make("SAPI.SpVoice");
                if (voice is null) return;
                voices = voice.GetVoices();
                bool chinese = false;
                for (int i = 0; i < (int)voices.Count && !chinese; i++)
                {
                    dynamic token = voices.Item(i);
                    try
                    {
                        if (WindowsDictation.Matches((string?)token.GetAttribute("Language"), "zh")) { voice.Voice = token; chinese = true; }
                    }
                    finally { Release(token); }
                }
                if (!chinese) return;
                why = "the voice could not make the sound file";
                stream = Make("SAPI.SpFileStream");
                format = Make("SAPI.SpAudioFormat");
                format!.Type = 22;   // SAFT22kHz16BitMono
                stream!.Format = format;
                stream.Open(wav, 3, false);   // SSFMCreateForWrite
                voice.AudioOutputStream = stream;
                voice.Speak(text, 0);
                stream.Close();
                stream = Released(stream);
                if (File.Exists(wav) && new FileInfo(wav).Length > 1000) why = null;
            }
            catch (Exception e) when (e is not OutOfMemoryException) { why = "the voice failed: " + e.GetType().Name + ": " + e.Message; }
            finally
            {
                try { stream?.Close(); } catch (Exception e) when (e is not OutOfMemoryException) { }
                foreach (object? com in new[] { (object?)voices, format, stream, voice }) Release(com);
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return why;
    }

    private static object? Released(object? com)
    {
        Release(com);
        return null;
    }

    private static void Release(object? com)
    {
        if (com is not null && Marshal.IsComObject(com)) Marshal.FinalReleaseComObject(com);
    }

    private static dynamic? Make(string progId) => OperatingSystem.IsWindows() && Type.GetTypeFromProgID(progId) is { } t ? Activator.CreateInstance(t) : null;
}
