using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Collection;

public static partial class WmMessages
{
    /// <summary>S6.59 (M3 A): the (Chinese, English) texts of the tables, for the language files.</summary>
    public static IEnumerable<(string Zh, string En)> Phrases() =>
        Codes.Values.Concat(RefusedNames.Values).Append((RefusedFormat.Zh, RefusedFormat.En)).Distinct();

    /// <summary>wm_plan.wm_message: the message of <paramref name="code"/> (or of its part before ':'), else the code itself.</summary>
    public static string Message(string code, string lang = ShellText.Zh)
    {
        code ??= "";
        string key = Codes.ContainsKey(code) ? code : code.Split(':')[0];
        return Codes.TryGetValue(key, out var m) ? ShellText.Pick(lang, m) : code;
    }

    /// <summary>wm.WmError's text: the first issue in <paramref name="detail"/> that has a message, else the code's own
    /// message, followed by the code (and the issue) in brackets.</summary>
    public static string Error(string code, string detail = "", string lang = ShellText.Zh)
    {
        string shown = (detail ?? "").Split(',').FirstOrDefault(i => i.Length > 0 && Codes.ContainsKey(i)) ?? code;
        string tail = shown == code ? code : code + ShellText.Get(lang, "punct.colon") + shown;
        return string.Format(ShellText.Get(lang, "punct.tail"), Message(shown, lang), tail);
    }

    /// <summary>wm.WmRefused's text: the kinds of the refused objects (wm_plan.REFUSED names, sorted), joined.</summary>
    public static string Refused(IEnumerable<string> keys, string lang = ShellText.Zh)
    {
        var names = keys.Select(k => RefusedNames.TryGetValue(k, out var n) ? ShellText.Pick(lang, n) : k).Distinct().Order(StringComparer.Ordinal);
        return string.Format(System.Globalization.CultureInfo.InvariantCulture,
            ShellText.Pick(lang, RefusedFormat).Replace("%s", "{0}"), string.Join(ShellText.Get(lang, "punct.list"), names));
    }

    /// <summary>The name of one refusal reason (wm_plan.REFUSED), else the key.</summary>
    public static string RefusedName(string key, string lang = ShellText.Zh) =>
        RefusedNames.TryGetValue(key, out var n) ? ShellText.Pick(lang, n) : key;
}
