using System.Text;
using Avalonia.Controls;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.49 (spec 3.1, W1-W2 A): what the Canvas shows: an HTML page, an SVG picture or Markdown, with its versions.</summary>
public sealed partial class ChatCanvas
{
    /// <summary>Versions kept (the oldest goes first); the longest source.</summary>
    public const int MaxVersions = 20, MaxSource = 400_000;

    /// <summary>The CSP put first in every page (spec 3.1): nothing from outside; the page's own scripts, styles, data: pictures and fonts.</summary>
    public const string Policy = "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; img-src data:; font-src data:; "
        + "connect-src 'none'; media-src data:; frame-src 'none'; child-src 'none'; worker-src 'none'; object-src 'none'; form-action 'none'; base-uri 'none'";

    private readonly List<string> _versions = [];

    public ChatCanvas(string kind, string source)
    {
        Kind = kind;
        Add(source);
    }

    /// <summary>"html", "svg" or "markdown".</summary>
    public string Kind { get; }

    public IReadOnlyList<string> Versions => _versions;

    /// <summary>The version shown (0-based).</summary>
    public int Current { get; private set; }

    public string Source => _versions[Current];

    /// <summary>A new version (opened, edited by the model); it becomes the one shown. The oldest goes past <see cref="MaxVersions"/>.</summary>
    public void Add(string source)
    {
        if (source.Length > MaxSource) source = source[..MaxSource];
        _versions.Add(source);
        while (_versions.Count > MaxVersions) _versions.RemoveAt(0);
        Current = _versions.Count - 1;
    }

    /// <summary>The source box changed: the version shown changes with it (no new version for each key).</summary>
    public void Edit(string source)
    {
        if (source.Length > MaxSource) source = source[..MaxSource];
        _versions[Current] = source;
    }

    public bool Show(int version)
    {
        if (version < 0 || version >= _versions.Count) return false;
        Current = version;
        return true;
    }

    /// <summary>The kind of a code block's language; null: not one the Canvas shows.</summary>
    public static string? KindOf(string lang) => lang.Trim().ToLowerInvariant() switch
    {
        "html" or "htm" or "xhtml" => "html",
        "svg" => "svg",
        "markdown" or "md" => "markdown",
        _ => null,
    };

    public static string Extension(string kind) => kind switch { "html" => ".html", "svg" => ".svg", _ => ".md" };

    /// <summary>The page the preview loads: the CSP first, before anything of the source (a policy the source writes can only add to it).</summary>
    public static string Page(string kind, string source)
    {
        var page = new StringBuilder("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"")
            .Append(Policy).Append("\"><meta name=\"referrer\" content=\"no-referrer\">");
        if (kind == "svg") return page.Append("<style>html,body{margin:0;background:#fff}svg{max-width:100%;height:auto}</style></head><body>")
            .Append(source).Append("</body></html>").ToString();
        // the source as written follows the policy: its own <head> and <html> are only text after ours (browsers take the first policy)
        return page.Append("</head><body>").Append(source).Append("</body></html>").ToString();
    }

    /// <summary>The code blocks of an answer: (language, text). agy649 #15: read line by line (no regular expression); a block opened with n
    /// backticks ends at a line of n or more, so a Markdown block in four can hold blocks in three.</summary>
    public static IReadOnlyList<(string Lang, string Code)> Blocks(string markdown)
    {
        var found = new List<(string, string)>();
        string[] lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string open = lines[i].Trim();
            int n = 0;
            while (n < open.Length && open[n] == '`') n++;
            if (n < 3 || open[n..].Contains('`')) continue;
            string lang = open[n..].Trim().Split(' ', 2)[0];
            var code = new StringBuilder();
            int j = i + 1;
            for (; j < lines.Length; j++)
            {
                string close = lines[j].Trim();
                if (close.Length >= n && close.All(c => c == '`')) break;
                code.Append(lines[j]).Append('\n');
            }
            if (j >= lines.Length) break;
            found.Add((lang, code.ToString().TrimEnd('\n')));
            i = j;
        }
        return found;
    }

    /// <summary>The model's new version from its answer: the last block of the same kind (or any kind the Canvas shows); null when none.</summary>
    public static string? NewVersion(string kind, string answer)
    {
        var blocks = Blocks(answer);
        for (int i = blocks.Count - 1; i >= 0; i--) if (KindOf(blocks[i].Lang) == kind) return blocks[i].Code;
        return null;
    }

    /// <summary>What the model is asked when the person asks for a change (spec 3.1, 請模型修改).</summary>
    public static string Ask(string kind, string source, string request)
    {
        // a fence longer than any run of backticks in the source, so its own blocks stay inside (agy649 #15)
        int longest = 0, run = 0;
        foreach (char c in source) { run = c == '`' ? run + 1 : 0; longest = Math.Max(longest, run); }
        string fence = new('`', Math.Max(3, longest + 1)), lang = kind == "markdown" ? "markdown" : kind;
        return "請依照下面的要求修改這份" + (kind == "html" ? " HTML 網頁" : kind == "svg" ? " SVG 圖" : " Markdown 文件") + "。\n要求：" + request.Trim()
            + "\n\n請回答完整的新版本，放在一個 " + fence + lang + " 程式碼區塊裡" + (fence.Length > 3 ? "（用 " + fence.Length + " 個反引號開頭和結尾）" : "") + "。\n\n目前的版本：\n"
            + fence + lang + "\n" + source + "\n" + fence;
    }

    /// <summary>The longest question 請模型修改 sends (agy649 #15: never cut without saying).</summary>
    public const int MaxAsk = 60_000;

}

/// <summary>S6.49 (W1 A): the web view that shows a Canvas page. Leaf Studio's window gives one (WebView2, in Shell.Desktop); without one
/// (tests, no WebView2 runtime) the preview says why and the source still works.</summary>
public interface ICanvasPreview : IDisposable
{
    /// <summary>The control to put in the panel.</summary>
    Control View { get; }

    /// <summary>Shows a page (made by <see cref="ChatCanvas.Page"/>); nothing else is ever loaded.</summary>
    void Show(string page);

    /// <summary>A link was clicked (never followed): its address, for the status line.</summary>
    event Action<string>? LinkClicked;

    /// <summary>The page stopped answering, or the preview cannot work: a text key of why.</summary>
    event Action<string>? Problem;
}

public static class CanvasPreview
{
    /// <summary>Set by Leaf Studio's window (Shell.Desktop); null: no preview here (the reason is <see cref="Missing"/>).</summary>
    public static Func<ICanvasPreview?>? Factory { get; set; }

    /// <summary>Why there is no preview (a text key).</summary>
    public static string Missing { get; set; } = "chat.canvas.noview";
}
