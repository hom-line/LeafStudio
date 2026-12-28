using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>One line of a page as text: "h1", "h2", "h3", "p", "li" or "pre".</summary>
public sealed record WebLine(string Kind, string Text);

/// <summary>A link on a page: its words and where it goes (http or https only).</summary>
public sealed record WebLink(string Text, Uri Url);

/// <summary>S6.48 (N1 A): a page in reading mode: its title, lines and links; nothing of it runs.</summary>
public sealed record WebText(string Title, Uri Url, IReadOnlyList<WebLine> Lines, IReadOnlyList<WebLink> Links, bool Cut)
{
    /// <summary>The words as plain text (headings with "#", items with "•"), at most <paramref name="max"/> characters.</summary>
    public string Plain(int max = WebReader.MaxChars)
    {
        var s = new StringBuilder();
        foreach (var l in Lines)
        {
            s.Append(l.Kind switch { "h1" => "# ", "h2" => "## ", "h3" => "### ", "li" => "• ", _ => "" }).Append(l.Text).Append('\n');
            if (l.Kind is "h1" or "h2" or "h3" or "p") s.Append('\n');
            if (s.Length > max) break;
        }
        string text = s.ToString().Trim();
        return text.Length <= max ? text : text[..(char.IsHighSurrogate(text[max - 1]) ? max - 1 : max)] + ChatModelClient.Cut;
    }
}

/// <summary>S6.48 (N1 A): HTML as reading-mode text, with a scanner of its own (no regular expression runs over the page): script, style,
/// forms, pictures and the like are left out; headings, paragraphs, items and links stay. Never throws on bad HTML.</summary>
public static partial class WebReader
{
    /// <summary>What goes to Leaf Chat (an attachment) at most; lines and links kept at most.</summary>
    public const int MaxChars = 18_000, MaxLines = 4000, MaxLinks = 300, MaxLine = 4000;

    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "style", "noscript", "svg", "template", "iframe", "object", "embed", "select", "textarea", "canvas", "math", "video", "audio", "map", "button", "form",
    };

    /// <summary>Elements whose content is raw text (never nested; ends at the first matching end tag).</summary>
    private static readonly HashSet<string> Raw = new(StringComparer.OrdinalIgnoreCase) { "script", "style", "textarea", "title", "noscript" };

    /// <summary>agy648 #11: only these may close themselves with "/>" (SVG and MathML, and elements without content).</summary>
    private static readonly HashSet<string> SelfClosing = new(StringComparer.OrdinalIgnoreCase) { "svg", "math", "iframe", "embed", "object", "canvas", "video", "audio", "map" };

    /// <summary>At most <paramref name="max"/> characters, never half of a pair.</summary>
    internal static string Cut(string s, int max) => s.Length <= max ? s : s[..(char.IsHighSurrogate(s[max - 1]) ? max - 1 : max)];

    /// <summary>Where the end tag of <paramref name="name"/> that closes the element opened before <paramref name="from"/> starts (nested ones
    /// of the same name counted, the name's end checked); -1 when there is none.</summary>
    private static int CloseOf(string body, int from, string name)
    {
        int depth = 1, i = from;
        bool raw = Raw.Contains(name);
        while (i < body.Length)
        {
            int lt = body.IndexOf('<', i);
            if (lt < 0 || lt + 1 >= body.Length) return -1;
            bool closing = body[lt + 1] == '/';
            int at = lt + (closing ? 2 : 1);
            bool same = string.Compare(body, at, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0
                && (at + name.Length >= body.Length || body[at + name.Length] is ' ' or '>' or '/' or '\t' or '\n' or '\r' or '\f');
            if (same && closing && --depth == 0) return lt;
            if (same && !closing && !raw)
            {
                int gt = TagEnd(body, lt);
                if (gt < 0) return -1;
                if (body[gt - 1] != '/' || !SelfClosing.Contains(name)) depth++;
                i = gt + 1;
                continue;
            }
            i = lt + 1;
        }
        return -1;
    }

    private static readonly HashSet<string> Blocks = new(StringComparer.OrdinalIgnoreCase)
    {
        "p", "div", "br", "li", "h1", "h2", "h3", "h4", "h5", "h6", "tr", "td", "th", "section", "article", "header", "footer", "nav", "aside", "main",
        "blockquote", "pre", "ul", "ol", "dl", "dt", "dd", "table", "hr", "figure", "figcaption", "address", "details", "summary", "body", "html",
    };

    static WebReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    [GeneratedRegex("""charset\s*=\s*["']?\s*([A-Za-z0-9_.:-]{1,40})""", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 200)]
    private static partial Regex Charset();

    [GeneratedRegex("""(?<![\w-])href\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>"']+))""", RegexOptions.IgnoreCase, matchTimeoutMilliseconds: 200)]
    private static partial Regex Href();

    /// <summary>The bytes as text: the header's charset, else a BOM, else a meta charset in the first 4 KB, else UTF-8.</summary>
    public static string Decode(byte[] bytes, string? charset)
    {
        Encoding? encoding = Named(charset);
        if (encoding is null)
        {
            if (bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF })) encoding = Encoding.UTF8;
            else if (bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE })) encoding = Encoding.Unicode;
            else if (bytes.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF })) encoding = Encoding.BigEndianUnicode;
        }
        if (encoding is null)
        {
            string head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 4096));
            try { if (Charset().Match(head) is { Success: true } m) encoding = Named(m.Groups[1].Value); }
            catch (RegexMatchTimeoutException) { }
        }
        encoding ??= new UTF8Encoding(false);
        string text = encoding.GetString(bytes);
        return text.Length > 0 && text[0] == '﻿' ? text[1..] : text;
    }

    private static Encoding? Named(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        try { return Encoding.GetEncoding(name.Trim().Trim('"', '\'')); }
        catch (ArgumentException) { return null; }
    }

    /// <summary>A page as reading-mode text. <paramref name="mediaType"/> "text/plain": the lines as they are.</summary>
    public static WebText Read(string body, Uri url, string mediaType = "text/html", bool cut = false)
    {
        var lines = new List<WebLine>();
        var links = new List<WebLink>();
        if (mediaType == "text/plain")
        {
            foreach (string l in body.ReplaceLineEndings("\n").Split('\n').Take(MaxLines)) lines.Add(new WebLine("pre", Clean(l, keepSpaces: true)));
            return new WebText(url.Host, url, lines, links, cut || lines.Count >= MaxLines);
        }
        var text = new StringBuilder();
        string kind = "p";
        int pre = 0;
        string title = "";
        Uri? linkTo = null;
        bool inLink = false;
        var linkText = new StringBuilder();
        void Add(string words)
        {
            text.Append(words);
            if (inLink && linkText.Length < 2000) linkText.Append(words);
        }
        void Flush()
        {
            string t = Clean(text.ToString(), keepSpaces: pre > 0);
            text.Clear();
            if (t.Length == 0 || lines.Count >= MaxLines) return;
            t = Cut(t, MaxLine);
            lines.Add(new WebLine(pre > 0 ? "pre" : kind, t));
        }
        int i = 0, n = body.Length;
        while (i < n && lines.Count < MaxLines)
        {
            int lt = body.IndexOf('<', i);
            if (lt < 0) lt = n;
            if (lt > i) Add(WebUtility.HtmlDecode(body[i..lt]));
            if (lt >= n) break;
            i = lt;
            if (string.CompareOrdinal(body, i, "<!--", 0, 4) == 0)
            {
                int end = body.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = end < 0 ? n : end + 3;
                continue;
            }
            int gt = TagEnd(body, i);
            if (gt < 0) { Add(WebUtility.HtmlDecode(body[i..])); break; }
            string tag = body[(i + 1)..gt];
            i = gt + 1;
            if (tag.Length == 0 || tag[0] is '!' or '?') continue;
            bool closing = tag[0] == '/';
            string rest = closing ? tag[1..] : tag;
            int nameEnd = 0;
            while (nameEnd < rest.Length && (char.IsAsciiLetterOrDigit(rest[nameEnd]) || rest[nameEnd] == '-')) nameEnd++;
            string name = rest[..nameEnd].ToLowerInvariant();
            if (name.Length == 0) { Add(WebUtility.HtmlDecode("<" + tag + ">")); continue; }
            if (!closing && (Skipped.Contains(name) || name == "title"))
            {
                // its content is left out (the title kept); a self-closed one has none
                if (tag.EndsWith('/') && SelfClosing.Contains(name)) continue;
                int close = CloseOf(body, i, name);
                if (close < 0) { i = n; continue; }
                if (name == "title" && title.Length == 0) title = Clean(WebUtility.HtmlDecode(body[i..close]), false);
                int after = TagEnd(body, close);
                i = after < 0 ? n : after + 1;
                continue;
            }
            if (name == "a")
            {
                if (!closing)
                {
                    Uri? to = null;
                    try
                    {
                        if (Href().Match(rest) is { Success: true } h)
                        {
                            string href = WebUtility.HtmlDecode(h.Groups[1].Success ? h.Groups[1].Value : h.Groups[2].Success ? h.Groups[2].Value : h.Groups[3].Value).Trim();
                            if (Uri.TryCreate(url, href, out var abs) && (abs.Scheme == Uri.UriSchemeHttp || abs.Scheme == Uri.UriSchemeHttps) && abs.UserInfo.Length == 0) to = abs;
                        }
                    }
                    catch (RegexMatchTimeoutException) { }
                    (inLink, linkTo) = (true, to);
                    linkText.Clear();
                }
                else if (inLink)
                {
                    // agy648 #11: the link's words are kept apart (a heading inside it starts a new line)
                    string words = Clean(linkText.ToString(), false);
                    if (linkTo is { } to && words.Length > 0 && links.Count < MaxLinks)
                    {
                        links.Add(new WebLink(Cut(words, 200), to));
                        text.Append(" [").Append(links.Count.ToString(CultureInfo.InvariantCulture)).Append(']');
                    }
                    (inLink, linkTo) = (false, null);
                    linkText.Clear();
                }
                continue;
            }
            if (name == "img" && !closing)
            {
                continue;
            }
            if (!Blocks.Contains(name)) continue;
            Flush();
            if (name == "pre") pre = Math.Max(0, pre + (closing ? -1 : 1));
            kind = closing ? "p" : name switch
            {
                "h1" => "h1", "h2" => "h2", "h3" or "h4" or "h5" or "h6" => "h3", "li" or "dt" => "li", _ => "p",
            };
        }
        Flush();
        if (title.Length == 0) title = lines.FirstOrDefault(l => l.Kind is "h1" or "h2")?.Text ?? url.Host;
        title = Cut(title, 300);
        return new WebText(title, url, lines, links, cut || lines.Count >= MaxLines);
    }

    /// <summary>Where the tag that starts at <paramref name="lt"/> ends (a ">" outside a quoted attribute value); -1 when it never does.</summary>
    private static int TagEnd(string s, int lt)
    {
        char quote = '\0', before = '\0';
        for (int i = lt + 1; i < s.Length; i++)
        {
            char c = s[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '"' or '\'' && before == '=') quote = c;
            else if (c == '>') return i;
            if (!char.IsWhiteSpace(c)) before = c;
        }
        return -1;
    }

    /// <summary>Spaces collapsed (kept in <c>pre</c>), control characters and lone surrogates dropped.</summary>
    private static string Clean(string s, bool keepSpaces)
    {
        var b = new StringBuilder(s.Length);
        bool space = false;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (char.IsHighSurrogate(c))
            {
                if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { b.Append(c).Append(s[++i]); space = false; }
                continue;
            }
            if (char.IsLowSurrogate(c)) continue;
            if (c is '\t' or '\n' or '\r' or ' ' || char.IsWhiteSpace(c))
            {
                if (keepSpaces) { b.Append(c is '\n' or '\t' ? c : ' '); continue; }
                if (!space && b.Length > 0) b.Append(' ');
                space = true;
                continue;
            }
            if (char.IsControl(c)) continue;
            b.Append(c);
            space = false;
        }
        return keepSpaces ? b.ToString().TrimEnd() : b.ToString().Trim();
    }

    /// <summary>What the page gives Leaf Chat as an attachment: where and when it was read, then the words (at most <see cref="MaxChars"/>).</summary>
    public static ChatAttachment Attachment(WebText page, DateTimeOffset now)
    {
        string head = "網址：" + WebAccess.Shown(page.Url) + "\n抓取時間：" + now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "\n\n";
        string name = (page.Title.Length > 0 ? page.Title : page.Url.Host);
        name = Cut(name, 100);
        return new ChatAttachment(name + "（" + page.Url.Host + "）", "web", head + page.Plain(MaxChars));
    }
}
