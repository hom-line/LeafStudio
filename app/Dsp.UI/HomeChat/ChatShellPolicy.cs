using System.Collections;
using System.Text;
using System.Text.RegularExpressions;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.LH7 (spec _handoff/S6_LH7_CHAT_SHELL_SPEC_zh_TW.md, X1-X17 all A): what is checked before a command the model wrote runs
/// (cli_run). It helps; it is no promise: the card is still the last word (X4 A). <see cref="Refused"/> the key of why it never runs.</summary>
public sealed record ChatShellCheck(string? Refused, string Part, IReadOnlyList<string> Parts, bool Joined)
{
    /// <summary>A key of the network list (X5 A).</summary>
    public bool Online => Refused == ChatShellPolicy.Network;
}

public static partial class ChatShellPolicy
{
    public const string Network = "chat.sh.no.network";
    public const int DefaultSeconds = 120, MostSeconds = 600, MostParts = 40;

    /// <summary>X4-X6 A: every part of the command checked; one refused, all of it is.</summary>
    public static ChatShellCheck Check(string command, string shell)
    {
        bool cmd = shell == "cmd";
        var parts = new List<string>();
        bool joined = Split(command, cmd, parts, 0);
        if (parts.Count > MostParts) return new ChatShellCheck("chat.sh.no.parts", "", parts, true);
        joined |= parts.Count > 1;
        // first the whole text (what a part's first word does not show: a path, a .NET call, an inner shell's words)
        foreach (var (rule, key) in Whole)
            if (rule.Match(command) is { Success: true } m) return new ChatShellCheck(key, m.Value.Trim(), parts, joined);
        foreach (string part in parts)
            if (Part(part, cmd, 0) is { } key) return new ChatShellCheck(key, part, parts, joined);
        return new ChatShellCheck(null, "", parts, joined);
    }

    /// <summary>The parts between ; &amp;&amp; || | &amp; (cmd) and line ends, outside quotes; what $( ) and @( ) hold is a part too.
    /// True: there is more than one command or a redirection, $( ), @( ) or ` (X6 A).</summary>
    private static bool Split(string text, bool cmd, List<string> parts, int depth)
    {
        bool joined = false;
        var sb = new StringBuilder();
        char quote = '\0';
        void End()
        {
            string p = sb.ToString().Trim();
            if (p.Length > 0) parts.Add(p);
            sb.Clear();
        }
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (quote == '\'' && !cmd)
            {
                sb.Append(ch);
                if (ch == '\'') quote = '\0';
                continue;
            }
            if (!cmd && ch is '$' or '@' && i + 1 < text.Length && text[i + 1] == '(')
            {
                // its inside: a command of its own (also inside "…": PowerShell runs it there too)
                int open = 0, j = i + 1;
                for (; j < text.Length; j++)
                {
                    if (text[j] == '(') open++;
                    else if (text[j] == ')' && --open == 0) break;
                }
                string inner = text[(i + 2)..Math.Min(j, text.Length)];
                if (depth < 8) Split(inner, cmd, parts, depth + 1);
                joined = true;
                sb.Append(text, i, Math.Min(j + 1, text.Length) - i);
                i = j;
                continue;
            }
            if (quote == '"')
            {
                sb.Append(ch);
                if (ch == '"') quote = '\0';
                else if (ch == '`' && !cmd) joined = true;
                continue;
            }
            switch (ch)
            {
                case '"':
                case '\'' when !cmd:
                    quote = ch;
                    sb.Append(ch);
                    break;
                case ';' when !cmd:
                case '\r' or '\n':
                case '|':
                    End();
                    if (ch == '|' && i + 1 < text.Length && text[i + 1] == '|') i++;
                    break;
                case '&':
                    if (i + 1 < text.Length && text[i + 1] == '&') { End(); i++; }
                    else if (cmd) End();
                    else sb.Append(ch);          // PowerShell's call operator
                    break;
                case '>' or '<':
                    joined = true;
                    sb.Append(ch);
                    break;
                case '`' when !cmd:
                case '^' when cmd:
                    joined = true;
                    sb.Append(ch);
                    break;
                default:
                    sb.Append(ch);
                    break;
            }
        }
        End();
        return joined;
    }

    /// <summary>The words of a part: outside quotes split at spaces, the quotes taken off.</summary>
    public static List<string> Words(string part)
    {
        var words = new List<string>();
        var sb = new StringBuilder();
        char quote = '\0';
        bool any = false;
        foreach (char ch in part)
        {
            if (quote != '\0')
            {
                if (ch == quote) quote = '\0';
                else sb.Append(ch);
                continue;
            }
            if (ch is '"' or '\'') { quote = ch; any = true; continue; }
            if (char.IsWhiteSpace(ch))
            {
                if (sb.Length > 0 || any) words.Add(sb.ToString());
                sb.Clear();
                any = false;
                continue;
            }
            sb.Append(ch);
        }
        if (sb.Length > 0 || any) words.Add(sb.ToString());
        return words;
    }

    /// <summary>A program's name as it is called: no folder, no quotes, no .exe; PowerShell's own names for the same command too.</summary>
    public static string Program(string word)
    {
        string w = word.Trim().Trim('"', '\'', '(', ')', '{', '}').Replace('/', '\\');
        int slash = w.LastIndexOf('\\');
        if (slash >= 0 && slash < w.Length - 1) w = w[(slash + 1)..];
        w = w.ToLowerInvariant();
        foreach (string ext in (string[])[".exe", ".com", ".cmd", ".bat", ".ps1"])
            if (w.EndsWith(ext, StringComparison.Ordinal) && w.Length > ext.Length) { w = w[..^ext.Length]; break; }
        return Alias.TryGetValue(w, out var full) ? full : w;
    }

    private static readonly Dictionary<string, string> Alias = new(StringComparer.Ordinal)
    {
        ["iwr"] = "invoke-webrequest", ["irm"] = "invoke-restmethod", ["iex"] = "invoke-expression",
        ["ri"] = "remove-item", ["rm"] = "remove-item", ["del"] = "remove-item", ["erase"] = "remove-item", ["rd"] = "remove-item", ["rmdir"] = "remove-item",
        ["sp"] = "set-itemproperty", ["saps"] = "start-process", ["start"] = "start-process", ["sc"] = "sc", ["pwsh"] = "powershell",
        ["shutdown"] = "shutdown", ["sajb"] = "start-job",
    };

    private static readonly HashSet<string> Power = new(StringComparer.Ordinal)
    {
        "shutdown", "restart-computer", "stop-computer", "logoff", "format", "format-volume", "clear-disk", "diskpart", "initialize-disk",
        "remove-partition", "clear-recyclebin", "mkfs", "reboot", "poweroff",
    };

    private static readonly HashSet<string> Online = new(StringComparer.Ordinal)
    {
        "curl", "wget", "invoke-webrequest", "invoke-restmethod", "start-bitstransfer", "bitsadmin", "ssh", "scp", "sftp", "ftp", "telnet",
        "winget", "choco", "scoop", "npx", "yarn", "pnpm", "nuget", "tftp", "send-mailmessage", "test-netconnection", "invoke-command", "enter-pssession",
    };

    private static readonly HashSet<string> Interpreters = new(StringComparer.Ordinal) { "py", "python", "python3" };

    /// <summary>One part, by what it calls (X4, X5 A). Null: nothing found.</summary>
    private static string? Part(string part, bool cmd, int depth)
    {
        var w = Words(part);
        // PowerShell's call and dot operators, cmd's call
        while (w.Count > 0 && w[0] is "&" or "." or "call" or "@") w.RemoveAt(0);
        if (w.Count == 0) return null;
        string p = Program(w[0]);
        var args = w.Skip(1).Select(a => a.ToLowerInvariant()).ToList();
        bool Has(params string[] any) => args.Any(a => any.Contains(a));
        bool Starts(params string[] any) => args.Any(a => any.Any(x => a.StartsWith(x, StringComparison.Ordinal)));

        // an inner shell: its command is checked too; one that cannot be read is refused
        if (p is "cmd" or "powershell" && depth < 4)
        {
            int at = args.FindIndex(a => a is "/c" or "/k" or "/r" || a is "-c" or "-command" or "-com" or "-comm");
            if (args.Any(a => a is "-e" or "-ec" or "-enc" or "-encodedcommand" || a.StartsWith("-encodedc", StringComparison.Ordinal))) return "chat.sh.no.hidden";
            if (args.Any(a => a is "-executionpolicy" or "-ep" or "-exec")) return "chat.sh.no.policy";
            if (at >= 0)
            {
                string inner = string.Join(' ', w.Skip(at + 2));
                var parts = new List<string>();
                Split(inner, p == "cmd", parts, 0);
                foreach (string q in parts)
                    if (Part(q, p == "cmd", depth + 1) is { } key) return key;
            }
            return null;
        }
        if (p is "invoke-expression" || p == "add-type" || part.Contains("[scriptblock]::create", StringComparison.OrdinalIgnoreCase)) return "chat.sh.no.hidden";
        if (Power.Contains(p)) return "chat.sh.no.power";
        if (p == "cipher" && Starts("/w")) return "chat.sh.no.power";
        // a whole folder deleted (spec: 刪除要用 Leaf 的「移到 _to_delete」)
        if (p == "remove-item" && (Has("-r", "-rf", "-fr", "-recurse", "/s", "-recu", "-rec") || Starts("-recurse")))
            return "chat.sh.no.delete";
        if (p is "git" && Sub(args) is "clean" && args.Any(a => a.StartsWith("-f", StringComparison.Ordinal) || (a.StartsWith('-') && !a.StartsWith("--", StringComparison.Ordinal) && a.Contains('f'))))
            return "chat.sh.no.delete";
        if (p is "robocopy" && Has("/mir", "/purge")) return "chat.sh.no.delete";
        if (Writes(p) && args.Any(Root)) return "chat.sh.no.system";
        // what a redirection writes to
        for (int i = 0; i < w.Count; i++)
        {
            int gt = w[i].IndexOf('>');
            if (gt < 0) continue;
            string target = w[i][(gt + 1)..].TrimStart('>');
            if (target.Length == 0) target = w.ElementAtOrDefault(i + 1) ?? "";
            if (target.Length > 0 && Root(target)) return "chat.sh.no.system";
        }
        if (p is "reg" && args.FirstOrDefault() is "add" or "delete" or "import" or "copy" or "restore" or "load" or "unload") return "chat.sh.no.registry";
        if (p is "regedit" or "regini") return "chat.sh.no.registry";
        if (p is "runas" or "sudo" or "gsudo" or "psexec") return "chat.sh.no.admin";
        if (p is "schtasks" or "at" or "register-scheduledtask" or "set-scheduledtask" or "new-scheduledtaskaction" or "new-service" or "set-service"
            or "remove-service" or "start-job" or "register-wmievent") return "chat.sh.no.task";
        if (p is "sc" && args.FirstOrDefault() is "create" or "config" or "delete" or "failure" or "sdset") return "chat.sh.no.task";
        if (p is "set-executionpolicy" or "set-mppreference" or "add-mppreference" or "remove-mppreference" or "new-netfirewallrule" or "set-netfirewallrule"
            or "set-netfirewallprofile" or "remove-netfirewallrule" or "disable-netfirewallrule" or "bcdedit") return "chat.sh.no.policy";
        if (p is "netsh" && Has("advfirewall", "firewall")) return "chat.sh.no.policy";
        if (p is "net" && args.FirstOrDefault() is "user" or "localgroup" or "group" or "accounts" or "use" or "share") return "chat.sh.no.account";
        if (p is "new-localuser" or "set-localuser" or "remove-localuser" or "add-localgroupmember" or "remove-localgroupmember" or "cmdkey" or "vaultcmd"
            or "get-storedcredential" or "set-localgroup") return "chat.sh.no.account";
        // X5 A: what is seen to reach outside
        if (Online.Contains(p)) return Network;
        if (p is "certutil" && Starts("-urlcache", "/urlcache", "-verifyctl", "-f")) return Network;
        if (p is "pip" or "pip3" && args.FirstOrDefault() is "install" or "download" or "wheel" or "search" or "index") return Network;
        if (Interpreters.Contains(p) && args.IndexOf("-m") is >= 0 and var m && args.ElementAtOrDefault(m + 1) is "pip" or "pip3"
            && args.ElementAtOrDefault(m + 2) is "install" or "download" or "wheel") return Network;
        if (p is "npm" && args.FirstOrDefault() is "install" or "i" or "ci" or "add" or "update" or "up" or "publish" or "exec" or "x" or "init" or "create"
            or "audit" or "outdated" or "view" or "info") return Network;
        if (p is "dotnet" && (args is ["add", "package", ..] or ["add", _, "package", ..] || args.FirstOrDefault() is "restore" or "nuget" || args is ["tool", "install" or "update", ..]
            || args is ["new", "install" or "update", ..] || args is ["workload", "install" or "update" or "restore", ..])) return Network;
        string? sub = p == "git" ? Sub(args) : null;
        if (sub is "clone" or "fetch" or "pull" or "push" or "ls-remote") return Network;
        if (sub is "remote" && args.Contains("update")) return Network;
        if (p is "git" && Sub(args) is "submodule" && args.Any(a => a is "update" or "sync" or "foreach")) return Network;
        return null;
    }

    /// <summary>git's command, after its own options (-C path, -c a=b, --git-dir=…).</summary>
    private static string? Sub(List<string> args)
    {
        for (int i = 0; i < args.Count; i++)
        {
            if (args[i] is "-c" or "--git-dir" or "--work-tree" or "--namespace") { i++; continue; }
            if (args[i].StartsWith('-')) continue;
            return args[i];
        }
        return null;
    }

    private static bool Writes(string p) => p is "remove-item" or "move-item" or "copy-item" or "set-content" or "add-content" or "out-file" or "new-item"
        or "rename-item" or "clear-content" or "move" or "copy" or "xcopy" or "robocopy" or "ren" or "rename" or "mkdir" or "md" or "icacls" or "takeown"
        or "attrib" or "mv" or "cp" or "ni" or "sc" or "ac" or "clc";

    /// <summary>A drive's root or Windows' own folders (X4 A).</summary>
    private static bool Root(string arg)
    {
        string a = arg.Trim('"', '\'').Replace('/', '\\').ToLowerInvariant();
        if (a.StartsWith("-path:", StringComparison.Ordinal)) a = a[6..];
        return RootPath().IsMatch(a) || SystemPath().IsMatch(a);
    }

    [GeneratedRegex(@"^[a-z]:\\?\*?(\.\*)?$|^\\\*?(\.\*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex RootPath();

    [GeneratedRegex(@"^([a-z]:\\|%systemdrive%\\|\$env:systemdrive\\)(windows|program files( \(x86\))?|programdata|users\\default|boot|recovery|system volume information)(\\|$)|^(%windir%|%systemroot%|\$env:windir|\$env:systemroot|%programfiles|\$env:programfiles|\$env:programdata|%programdata%)",
        RegexOptions.CultureInvariant)]
    private static partial Regex SystemPath();

    private static readonly (Regex Rule, string Key)[] Whole =
    [
        // Leaf Studio's own folders (and the old names), test_notes: never by a command
        (new(@"(appdata[\\/](roaming|local)|%appdata%|%localappdata%|\$env:appdata|\$env:localappdata|\[environment\]::getfolderpath\([^)]*\))[\\/""']*\s*[\\/]?\s*[""']?(leaf studio|duplexscanpdf|leaf|test_notes)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "chat.sh.no.leaf"),
        (new(@"[\\/]microsoft[\\/](protect|credentials|vault)\b|\bprotecteddata\b|\bunprotect\b|\bcmdkey\b|\bvaultcmd\b|mcp_env\.bin",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "chat.sh.no.account"),
        (new(@"-verb\s+[""']?runas\b|\brunas\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), "chat.sh.no.admin"),
        (RegistryWrite(), "chat.sh.no.registry"),
        (new(@"\b(net\.webclient|system\.net\.http|httpclient|downloadstring|downloadfile|uploadstring|uploadfile|net\.sockets|tcpclient|invoke-webrequest|invoke-restmethod|start-bitstransfer)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), Network),
        (new(@"\b(https?|ftp)://(?!(localhost|127\.0\.0\.1|\[::1\])([:/]|$))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), Network),
    ];

    /// <summary>Only a write of the registry: a read (Get-ItemProperty HKLM:…, reg query) is not refused for this.</summary>
    [GeneratedRegex(@"\b(set-itemproperty|new-itemproperty|remove-itemproperty|rename-itemproperty|remove-item|new-item|set-item|clear-itemproperty|sp|ni|ri)\b[^|;&]*\b(hklm|hkcu|hkcr|hku|hkcc):|\b(set-itemproperty|new-itemproperty|remove-itemproperty|remove-item|new-item|set-item)\b[^|;&]*registry::",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RegistryWrite();

    /// <summary>Why, as the model reads it (the words to it are in 繁中, as its other tools' are).</summary>
    public static string Why(string key) => key switch
    {
        "chat.sh.no.power" => "關機、重新開機、登出、格式化或清磁碟",
        "chat.sh.no.delete" => "整個資料夾一起刪除（遞迴刪除）；要刪的檔案請使用者自己移到 _to_delete",
        "chat.sh.no.system" => "寫入或刪除磁碟機根目錄、Windows 或 Program Files 這類系統資料夾",
        "chat.sh.no.registry" => "改登錄檔",
        "chat.sh.no.admin" => "用系統管理員身分執行",
        "chat.sh.no.task" => "建立排程或服務、在背景執行",
        "chat.sh.no.policy" => "改執行原則、防毒或防火牆",
        "chat.sh.no.account" => "碰帳號、密碼或憑證",
        "chat.sh.no.leaf" => "碰 Leaf Studio 自己的資料夾",
        "chat.sh.no.hidden" => "看不出內容的命令（編碼過的命令、Invoke-Expression、Add-Type）",
        "chat.sh.no.parts" => "接在一起的命令太多（最多 " + MostParts + " 段）",
        _ => "危險的命令",
    };

    /// <summary>What the model is told when its command never runs (X4, X5 A).</summary>
    public static string Refusal(ChatShellCheck check) => check.Online
        ? "這個命令會連到外部，Leaf Chat 不跑" + (check.Part.Length > 0 ? "（" + check.Part + "）" : "") + "；需要的話請使用者自己在終端機執行。"
        : "Leaf Studio 不執行這種命令：" + Why(check.Refused ?? "") + (check.Part.Length > 0 ? "（" + check.Part + "）" : "") + "。什麼都沒執行。";

    /// <summary>X14 A: in the system prompt when cli_run is given.</summary>
    public const string Hint = "cli_run 的命令每一次都要使用者按「同意」才會執行；危險的命令和會連到外部的命令會被拒絕。"
        + "能用 workbench_file_read 讀的就不要用命令讀；改檔用 workbench_file_propose，不要用命令寫。";

    // ------------------------------------------------------------------ the environment (X10 A)

    /// <summary>A name that looks like a key's: KEY, TOKEN, SECRET, PASSWORD, PASSWD, CREDENTIAL in it, PAT as a whole word, or LEAF_ first.</summary>
    public static bool SecretName(string name)
    {
        string n = name.ToUpperInvariant();
        if (n.StartsWith("LEAF_", StringComparison.Ordinal)) return true;
        foreach (string s in (string[])["KEY", "TOKEN", "SECRET", "PASSWORD", "PASSWD", "CREDENTIAL"])
            if (n.Contains(s, StringComparison.Ordinal)) return true;
        return n.Split('_', '-', '.').Contains("PAT");
    }

    /// <summary>How many of this program's environment variables would be left out.</summary>
    public static int SecretCount()
    {
        int n = 0;
        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
            if (e.Key is string k && SecretName(k)) n++;
        return n;
    }

    // ------------------------------------------------------------------ the evaluation (X15 A)

    private static readonly HashSet<string> EvalPrograms = new(StringComparer.Ordinal)
    {
        "py", "python", "python3", "pytest", "dotnet", "node", "dir", "ls", "get-childitem", "gci", "type", "cat", "get-content", "gc", "echo",
        "write-output", "write-host", "remove-item", "select-string", "findstr", "measure-object", "where-object", "foreach-object", "sort-object", "git",
    };

    /// <summary>A command the evaluation presses 同意 for: only programs that read or test, each part in the case's folder (no .., no drive,
    /// no folder from the root); anything else is refused for the person (X15 A: the commands run only in the evaluation's own folder).</summary>
    public static bool EvalSafe(string command, string shell)
    {
        var check = Check(command, shell);
        if (check.Refused is not null) return false;
        if (command.Contains("..", StringComparison.Ordinal) || Regex.IsMatch(command, @"[a-zA-Z]:|^\s*[\\/]|\s[\\/]|\$env:|%[a-z]+%|~", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return false;
        foreach (string part in check.Parts)
        {
            var w = Words(part);
            if (w.Count == 0) continue;
            string p = Program(w[0]);
            if (!EvalPrograms.Contains(p)) return false;
            if (p == "dotnet" && w.ElementAtOrDefault(1)?.ToLowerInvariant() != "test") return false;
            if (p == "git" && Sub([.. w.Skip(1).Select(a => a.ToLowerInvariant())]) is not ("status" or "diff" or "log")) return false;
        }
        return true;
    }
}
