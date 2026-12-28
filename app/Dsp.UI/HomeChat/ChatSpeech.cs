using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.47 (P7 A): a voice that reads words aloud. <see cref="Speak"/> blocks until done or <paramref name="stop"/>.</summary>
public interface IChatVoice
{
    /// <summary>False: this computer has no voice at all.</summary>
    bool Available { get; }

    /// <summary>True when a voice for <paramref name="language"/> ("zh" or "en") is there (otherwise the default one reads).</summary>
    bool Has(string language);

    /// <summary>Throws <see cref="InvalidOperationException"/> when nothing could be heard (S6.66).</summary>
    void Speak(string text, string language, CancellationToken stop);
}

/// <summary>S6.47 (P7 A): Windows' own voices (SAPI, through COM: no package, nothing downloaded), on a thread of their own.</summary>
public sealed class WindowsVoice : IChatVoice
{
    private const int Async = 1, Purge = 2, IsNotXml = 16;   // never read as SAPI XML (agy647 #5)
    private static readonly Lazy<(bool Any, string[] Languages)> Voices = new(Find);

    public bool Available => Voices.Value.Any;

    public bool Has(string language) => Voices.Value.Languages.Any(l => Matches(l, language));

    /// <summary>SAPI's Language attribute: hex LCIDs separated by ";" (404 zh-TW, 804 zh-CN, C04 zh-HK, 1004 zh-SG; 409 en-US, 809 en-GB...).</summary>
    private static bool Matches(string lcids, string language) =>
        lcids.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Any(hex =>
            int.TryParse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out int lcid)
            && (lcid & 0x3FF) == (language == "zh" ? 0x04 : 0x09));

    private static Type? SpVoice() => OperatingSystem.IsWindows() ? Type.GetTypeFromProgID("SAPI.SpVoice") : null;

    private static (bool, string[]) Find()
    {
        (bool, string[]) found = (false, []);
        Sta(() =>
        {
            if (SpVoice() is not { } type) return;
            dynamic? voice = null;
            try
            {
                voice = Activator.CreateInstance(type);
                if (voice is null) return;
                dynamic tokens = voice.GetVoices();
                try
                {
                    int count = tokens.Count;
                    var languages = new List<string>();
                    for (int i = 0; i < count; i++)
                    {
                        dynamic? token = null;
                        try { token = tokens.Item(i); languages.Add((string)token.GetAttribute("Language")); }
                        catch (COMException) { }
                        finally { Release(token); }
                    }
                    found = (count > 0, [.. languages]);
                }
                finally { Release(tokens); }
            }
            catch (Exception e) when (e is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or TypeLoadException) { }
            finally { if (voice is not null) Marshal.FinalReleaseComObject(voice); }
        });
        return found;
    }

    public void Speak(string text, string language, CancellationToken stop)
    {
        // S6.66 (Codex #6): a failure is told to the caller, not lost on the thread
        bool failed = false;
        Sta(() => failed = !Read(text, language, stop));
        if (failed) throw new InvalidOperationException("the voice could not read");
    }

    private static bool Read(string text, string language, CancellationToken stop)
    {
        if (SpVoice() is not { } type) return false;
        dynamic? voice = null;
        try
        {
            voice = Activator.CreateInstance(type);
            if (voice is null) return false;
            dynamic tokens = voice.GetVoices();
            try
            {
                for (int i = 0; i < (int)tokens.Count; i++)
                {
                    dynamic token = tokens.Item(i);
                    try
                    {
                        string lcids = (string)token.GetAttribute("Language");
                        if (Matches(lcids, language)) { voice.Voice = token; break; }
                    }
                    catch (COMException) { }
                    finally { Release(token); }
                }
            }
            finally { Release(tokens); }
            if (stop.IsCancellationRequested) return true;
            voice.Speak(text, Async | IsNotXml);
            while (!(bool)voice.WaitUntilDone(100))
                if (stop.IsCancellationRequested) { voice.Speak("", Async | Purge); return true; }
            // what went wrong while it read (e.g. the speaker went away)
            dynamic? status = voice.Status;
            try { return status is null || (int)status.LastHResult >= 0; }
            finally { Release(status); }
        }
        catch (Exception e) when (e is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or TypeLoadException) { return stop.IsCancellationRequested; }
        finally { if (voice is not null) Marshal.FinalReleaseComObject(voice); }
    }

    private static void Release(object? com)
    {
        if (OperatingSystem.IsWindows() && com is not null && Marshal.IsComObject(com)) Marshal.ReleaseComObject(com);
    }

    /// <summary>COM's voices want a single-threaded apartment: a thread of their own, waited for (the caller is never the window's thread).</summary>
    private static void Sta(Action act)
    {
        if (!OperatingSystem.IsWindows()) return;
        var thread = new Thread(() => act()) { IsBackground = true, Name = "Leaf Chat voice" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
    }
}

/// <summary>S6.47 (P7 A): an answer as words to read: no Markdown symbols, a code block is "（程式碼）", no addresses, at most <see cref="MaxChars"/>.</summary>
public static partial class ChatSpeech
{
    public const int MaxChars = 20_000;

    public static string Words(string markdown, string code)
    {
        string s = Fence().Replace(markdown ?? "", " " + code + " ");
        s = Image().Replace(s, "$1");
        s = Link().Replace(s, "$1");
        s = Url().Replace(s, " ");
        s = Inline().Replace(s, "$1");
        var lines = s.ReplaceLineEndings("\n").Split('\n').Select(l =>
        {
            string t = Lead().Replace(l, "");
            if (Rule().IsMatch(t)) return "";
            if (t.Contains('|')) t = string.Join("，", t.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Where(c => !Rule().IsMatch(c)));
            return Marks().Replace(t, "").Trim();
        }).Where(l => l.Length > 0);
        var said = new StringBuilder();
        foreach (string l in lines)
        {
            if (said.Length > 0) said.Append(EndsSentence(said) ? " " : "。");
            said.Append(l);
        }
        string words = Spaces().Replace(said.ToString(), " ").Trim();
        return words.Length > MaxChars ? words[..MaxChars] : words;
    }

    /// <summary>S6.66: without a mark, a piece is cut near this many characters.</summary>
    private const int LongPiece = 120;

    /// <summary>S6.66: the whole sentences of an answer still coming, as written, from <paramref name="from"/> (0, or the last
    /// <c>Next</c>: never inside a code block). A code block is one piece, given once it is closed. Never cut inside `code` or a link.
    /// <paramref name="whole"/>: the answer is done, so what is left is a piece too.</summary>
    public static (List<string> Pieces, int Next) Sentences(string text, int from, bool whole)
    {
        var pieces = new List<string>();
        int start = from, i = from, clean = -1, depth = 0;
        bool tick = false, address = false, bare = false;
        void Cut(int end)
        {
            if (end > start) pieces.Add(text[start..end]);
            (start, i, clean, depth, tick, address, bare) = (end, end, -1, 0, false, false, false);
        }
        while (i < text.Length)
        {
            if (i == 0 || text[i - 1] == '\n')
            {
                int fence = FenceAt(text, i, out char mark, out bool sure);
                if (fence > 0)
                {
                    if (!sure && !whole) break;
                    int end = FenceEnd(text, i, mark, fence, whole);
                    if (end < 0) { if (!whole) break; end = text.Length; }
                    Cut(i);
                    Cut(end);
                    continue;
                }
            }
            char c = text[i];
            if (c == '\n') { Cut(i + 1); continue; }
            // Codex #11: an address written out is one piece with the words before it, up to the next space (so that Words takes all of it away)
            if (bare) bare = !char.IsWhiteSpace(c);
            else if (!tick && !address && Address(text, i)) bare = true;
            if (bare) { i++; continue; }
            if (c == '`') tick = !tick;
            else if (!tick && address) address = c != ')';
            else if (!tick && c == '[') depth++;
            else if (!tick && c == ']' && depth > 0)
            {
                // "](" begins an address: what comes next must be known
                if (i + 1 == text.Length && !whole) break;
                depth--;
                address = i + 1 < text.Length && text[i + 1] == '(';
            }
            bool inside = tick || address || depth > 0, wait = false;
            if (!inside && Ends(text, i, start, whole, out wait))
            {
                int end = i + 1;
                while (end < text.Length && (text[end] is '…' or '。' or '！' or '？' or '!' or '?' or '.' or '」' or '』' or '”' or '’' or '）' or ')' or '"' or '*')) end++;
                Cut(end);
                continue;
            }
            else if (!inside && wait) break;
            if (!inside && (c is '，' or '、' or ',' or '：' or ';' or ' ') && i - start >= LongPiece / 3) clean = i + 1;
            if (i + 1 - start >= LongPiece)
            {
                if (clean > 0) { Cut(clean); continue; }
                // no comma either: here, never between the two halves of a character; far too long inside a link or `code`: cut all the same
                if ((!inside && !char.IsAsciiLetterOrDigit(c) && c != ':' || i + 1 - start >= LongPiece * 10) && !char.IsHighSurrogate(c)) { Cut(i + 1); continue; }
            }
            i++;
        }
        if (whole) Cut(text.Length);
        return (pieces, start);
    }

    /// <summary>An address begins here (what <see cref="Url"/> takes away).</summary>
    private static bool Address(string s, int i) =>
        (i == 0 || !char.IsAsciiLetterOrDigit(s[i - 1]) && s[i - 1] != '_')
        && Schemes.Any(a => string.CompareOrdinal(s, i, a, 0, a.Length) == 0);

    private static readonly string[] Schemes = ["https://", "http://", "ftp://", "file://", "www."];

    /// <summary>Codex #12: what is read of a piece of <see cref="Sentences"/>: a code block is only <paramref name="code"/>, whatever is in it.</summary>
    public static string PieceWords(string piece, string code) => FenceAt(piece, 0, out _, out _) >= 3 ? code : Words(piece, code);

    /// <summary>A mark that ends a sentence. "." only before a space (not in 3.14 or a file name) and not after a list's number; with
    /// nothing after it yet, <paramref name="wait"/>.</summary>
    private static bool Ends(string s, int i, int start, bool whole, out bool wait)
    {
        wait = false;
        char c = s[i];
        if (c is '。' or '！' or '？' or '；' or '…') return true;
        if (c is not ('.' or '!' or '?')) return false;
        if (c == '.' && s.AsSpan(start, i - start).Trim().IndexOfAnyExceptInRange('0', '9') < 0) return false;
        if (i + 1 == s.Length) { wait = !whole; return whole; }
        return char.IsWhiteSpace(s[i + 1]) || s[i + 1] is '"' or '”' or '」' or '）' || s[i + 1] >= 0x2E80 && c != '.';
    }

    /// <summary>The marks of a code block opened on the line at <paramref name="i"/> (0: none). <paramref name="sure"/>: the line is whole.</summary>
    private static int FenceAt(string s, int i, out char mark, out bool sure)
    {
        int at = i;
        while (at < s.Length && s[at] is ' ' or '\t') at++;
        (mark, sure) = (at < s.Length ? s[at] : '\0', true);
        if (mark is not ('`' or '~')) return 0;
        int n = 0;
        while (at + n < s.Length && s[at + n] == mark) n++;
        int line = s.IndexOf('\n', i);
        sure = line >= 0;
        // the line is still coming: it may become one
        if (n < 3) return !sure && at + n == s.Length ? n : 0;
        // ```x``` on one line is words, not a block
        return mark == '`' && s.AsSpan(at + n, (line < 0 ? s.Length : line) - at - n).Contains('`') ? 0 : n;
    }

    /// <summary>Just after the line that closes the block opened at <paramref name="i"/>; -1: not closed yet.</summary>
    private static int FenceEnd(string s, int i, char mark, int marks, bool whole)
    {
        int line = s.IndexOf('\n', i);
        while (line >= 0 && line + 1 < s.Length)
        {
            int next = s.IndexOf('\n', line + 1);
            if (next < 0 && !whole) return -1;
            var t = s.AsSpan(line + 1, (next < 0 ? s.Length : next) - line - 1).Trim();
            if (t.Length >= marks && t.IndexOfAnyExcept(mark) < 0) return next < 0 ? s.Length : next + 1;
            line = next;
        }
        return -1;
    }

    private static bool EndsSentence(StringBuilder s) => s.Length > 0 && s[^1] is '。' or '！' or '？' or '.' or '!' or '?' or '：' or ':' or '，' or ',' or '；';

    [GeneratedRegex(@"(```|~~~)[\s\S]*?(\1|$)")] private static partial Regex Fence();
    [GeneratedRegex(@"!\[([^\]]*)\]\([^)]*\)")] private static partial Regex Image();
    [GeneratedRegex(@"\[([^\]]+)\]\([^)]*\)")] private static partial Regex Link();
    [GeneratedRegex(@"(?<![A-Za-z0-9_])(?:(?:https?|ftp|file)://|www\.)\S+")] private static partial Regex Url();
    [GeneratedRegex(@"`([^`]*)`")] private static partial Regex Inline();
    [GeneratedRegex(@"^\s*(#{1,6}\s+|>+\s*|[-*+]\s+|\d{1,9}[.)]\s+)")] private static partial Regex Lead();
    [GeneratedRegex(@"^\s*[-*_=:|\s]{3,}\s*$")] private static partial Regex Rule();
    [GeneratedRegex(@"\*\*|__|~~|(?<!\w)[*_](?!\s)|(?<!\s)[*_](?!\w)|\$\$?")] private static partial Regex Marks();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
