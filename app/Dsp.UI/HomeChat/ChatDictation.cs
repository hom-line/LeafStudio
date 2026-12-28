using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.50 (V1 A): the recognizer found for a language. <see cref="ForLanguage"/> false: none for it, Windows' default one listens.</summary>
public sealed record DictationEngine(string Name, bool ForLanguage);

/// <summary>S6.50: why listening stopped or could not start (a text key).</summary>
public sealed class DictationException(string key) : Exception(key)
{
    public string Key => Message;
}

/// <summary>S6.50 (V1 A): speech to words. Tests give their own.</summary>
public interface IChatDictation
{
    /// <summary>The recognizer for <paramref name="language"/> ("zh" or "en"); null: this computer has none at all.</summary>
    DictationEngine? Engine(string language);

    /// <summary>Listens until <paramref name="stop"/> (or the end of a sound file). <paramref name="heard"/>: the words so far of the sentence
    /// being said; <paramref name="said"/>: a sentence done. Both are called on the listening thread. Throws <see cref="DictationException"/>.</summary>
    void Listen(string language, Action<string> heard, Action<string> said, CancellationToken stop);
}

/// <summary>S6.50 (V1, V5 A): Windows' own recognizer (SAPI's in-process one, through COM: no package, nothing downloaded, nothing sent).
/// Never the shared one (that one lets a voice run all of Windows). Adaptation is turned off, so the Windows speech profile is not changed.
/// The sound is never saved: only the words come out.</summary>
public sealed class WindowsDictation : IChatDictation
{
    private const int DictationActive = 1, DictationInactive = 0, ReadOnly = 0;
    private readonly string? _wav;

    /// <summary><paramref name="wav"/>: a sound file to listen to instead of the microphone (the real test).</summary>
    public WindowsDictation(string? wav = null) => _wav = wav;

    /// <summary>The last start could turn adaptation off (V5 A); null: not started yet.</summary>
    public bool? AdaptationOff { get; private set; }

    public DictationEngine? Engine(string language)
    {
        DictationEngine? found = null;
        Sta(() =>
        {
            dynamic? rec = null;
            try
            {
                if (Make("SAPI.SpInprocRecognizer") is not { } r) return;
                rec = r;
                dynamic? token = Pick(rec, language, out bool matched);
                if (token is null) return;
                try { found = new DictationEngine((string?)token.GetDescription(0) ?? "", matched); }
                finally { Release(token); }
            }
            catch (Exception e) when (Com(e)) { }
            finally { Release(rec); }
        });
        return found;
    }

    public void Listen(string language, Action<string> heard, Action<string> said, CancellationToken stop)
    {
        DictationException? problem = null;
        Sta(() =>
        {
            dynamic? rec = null, context = null, grammar = null, input = null, inputs = null;
            IConnectionPoint? point = null;
            int cookie = 0;
            try
            {
                if (Make("SAPI.SpInprocRecognizer") is not { } r) { problem = new DictationException("chat.voice.none"); return; }
                rec = r;
                dynamic? token = Pick(rec, language, out bool _);
                if (token is null) { problem = new DictationException("chat.voice.none"); return; }
                try { rec.Recognizer = token; }
                finally { Release(token); }
                try { AdaptationOff = (bool)rec.SetPropertyNumber("AdaptationOn", 0); }
                catch (Exception e) when (Com(e)) { AdaptationOff = false; }
                // agy650 #4: stopped while it started: the microphone is never opened
                if (stop.IsCancellationRequested) return;
                try
                {
                    if (_wav is not null)
                    {
                        input = Make("SAPI.SpFileStream") ?? throw new COMException("SpFileStream");
                        input.Open(_wav, ReadOnly, false);
                        rec.AudioInputStream = input;
                    }
                    else
                    {
                        inputs = rec.GetAudioInputs();
                        if ((int)inputs.Count == 0) { problem = new DictationException("chat.voice.nomic"); return; }
                        dynamic mic = inputs.Item(0);
                        try { rec.AudioInput = mic; }
                        finally { Release(mic); }
                    }
                    context = rec.CreateRecoContext();
                }
                catch (Exception e) when (Com(e)) { problem = new DictationException("chat.voice.nomic"); return; }
                var events = new DictationEvents(heard, said);
                Guid id = typeof(IDictationEvents).GUID;
                ((IConnectionPointContainer)context!).FindConnectionPoint(ref id, out IConnectionPoint? found);
                point = found;
                found!.Advise(events, out cookie);
                grammar = context.CreateGrammar(0);
                grammar.DictationLoad("", 0);
                // the microphone opens here: refused by Windows' privacy settings or held by another program
                if (stop.IsCancellationRequested) return;
                try { grammar.DictationSetState(DictationActive); }
                catch (Exception e) when (Com(e)) { problem = new DictationException("chat.voice.nomic"); return; }
                // the events come as window messages to this thread
                while (!stop.IsCancellationRequested && !events.Ended)
                {
                    Pump();
                    if (events.Failed) { problem = new DictationException("chat.voice.failed"); return; }
                    stop.WaitHandle.WaitOne(15);
                }
                if (!stop.IsCancellationRequested) Pump();
            }
            catch (Exception e) when (Com(e)) { problem = new DictationException("chat.voice.failed"); }
            finally
            {
                // agy650 #5: the grammar off and unloaded, the recognizer inactive (the microphone let go), then released in order
                try { grammar?.DictationSetState(DictationInactive); } catch (Exception e) when (Com(e)) { }
                try { grammar?.DictationUnload(); } catch (Exception e) when (Com(e)) { }
                try { if (rec is not null) rec.State = 0; } catch (Exception e) when (Com(e)) { }
                try { if (point is not null && cookie != 0) point.Unadvise(cookie); } catch (Exception e) when (Com(e)) { }
                try { input?.Close(); } catch (Exception e) when (Com(e)) { }
                Release(grammar);
                Release(point);
                Release(context);
                Release(inputs);
                Release(input);
                Release(rec);
            }
        });
        if (problem is not null) throw problem;
    }

    /// <summary>The recognizer for the language (hex LCIDs: 404 zh-TW, C04 zh-HK, 804 zh-CN...; 409 en-US...), else the default one.</summary>
    private static object? Pick(dynamic rec, string language, out bool matched)
    {
        matched = false;
        dynamic all = rec.GetRecognizers("", "");
        try
        {
            int count = all.Count;
            if (count == 0) return null;
            for (int i = 0; i < count; i++)
            {
                dynamic token = all.Item(i);
                bool keep = false;
                try { keep = Matches((string?)token.GetAttribute("Language"), language); }
                catch (Exception e) when (Com(e)) { }
                if (keep) { matched = true; return token; }
                Release(token);
            }
            // agy650 #11: no default set in Windows: the first one
            object? fallback = null;
            try { fallback = rec.Recognizer; }
            catch (Exception e) when (Com(e)) { }
            return fallback ?? all.Item(0);
        }
        finally { Release(all); }
    }

    public static bool Matches(string? lcids, string language) => lcids is not null &&
        lcids.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Any(hex =>
            int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int lcid)
            && (lcid & 0x3FF) == (language == "zh" ? 0x04 : 0x09));

    private static dynamic? Make(string progId) =>
        OperatingSystem.IsWindows() && Type.GetTypeFromProgID(progId) is { } type ? Activator.CreateInstance(type) : null;

    private static bool Com(Exception e) =>
        e is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or TypeLoadException or InvalidComObjectException or ArgumentException;

    private static void Release(object? com)
    {
        if (OperatingSystem.IsWindows() && com is not null && Marshal.IsComObject(com))
            try { Marshal.FinalReleaseComObject(com); } catch (ArgumentException) { }
    }

    /// <summary>COM's recognizer wants a single-threaded apartment: a thread of its own, waited for (the caller is never the window's thread).</summary>
    private static void Sta(Action act)
    {
        if (!OperatingSystem.IsWindows()) return;
        Exception? failed = null;
        var thread = new Thread(() =>
        {
            try { act(); }
            catch (Exception e) { failed = e; }
        }) { IsBackground = true, Name = "Leaf Chat dictation" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failed is not null) throw new DictationException("chat.voice.failed");
    }

    private static void Pump()
    {
        while (PeekMessage(out var m, IntPtr.Zero, 0, 0, 1))
        {
            TranslateMessage(ref m);
            DispatchMessage(ref m);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Msg
    {
        public IntPtr Window;
        public uint Message;
        public IntPtr W, L;
        public uint Time;
        public int X, Y;
    }

    [DllImport("user32.dll", EntryPoint = "PeekMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PeekMessage(out Msg m, IntPtr window, uint first, uint last, uint remove);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TranslateMessage(ref Msg m);

    [DllImport("user32.dll", EntryPoint = "DispatchMessageW")]
    private static extern IntPtr DispatchMessage(ref Msg m);
}

/// <summary>SAPI's recognition-context events (_ISpeechRecoContextEvents): only the ones used.</summary>
[ComVisible(true), Guid("7B8FCB42-0E9D-4F00-A048-7B04D6179D3D"), InterfaceType(ComInterfaceType.InterfaceIsIDispatch)]
public interface IDictationEvents
{
    [DispId(2)] void EndStream(int stream, object position, bool released);
    [DispId(7)] void Recognition(int stream, object position, int type, object result);
    [DispId(8)] void Hypothesis(int stream, object position, object result);
}

/// <summary>Receives the events on the listening thread and passes the words on.</summary>
[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
public sealed class DictationEvents : IDictationEvents
{
    private readonly Action<string> _heard, _said;

    internal DictationEvents(Action<string> heard, Action<string> said) => (_heard, _said) = (heard, said);

    internal bool Ended { get; private set; }

    internal bool Failed { get; private set; }

    public void EndStream(int stream, object position, bool released) => Ended = true;

    public void Recognition(int stream, object position, int type, object? result) => Pass(result, _said);

    public void Hypothesis(int stream, object position, object? result) => Pass(result, _heard);

    /// <summary>agy650 #5: nothing thrown back into SAPI; the phrase and the result released every time.</summary>
    private void Pass(object? result, Action<string> to)
    {
        string text = "";
        object? info = null;
        try
        {
            if (result is null) return;
            info = ((dynamic)result).PhraseInfo;
            if (info is not null) text = (string?)((dynamic)info).GetText() ?? "";
            if (text.Length > 0) to(text);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Failed = true; }
        finally
        {
            if (OperatingSystem.IsWindows())
            {
                if (info is not null && Marshal.IsComObject(info)) Marshal.ReleaseComObject(info);
                if (result is not null && Marshal.IsComObject(result)) Marshal.ReleaseComObject(result);
            }
        }
    }
}
