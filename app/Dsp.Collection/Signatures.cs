using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Collection;

/// <summary>One row of the signature list (signature_ui.signature_rows): number (1-based), field, signer, the time the
/// signer claims, content, trust, revocation (always "not checked": offline), timestamp.</summary>
public sealed record SignatureRow(int Number, string Field, string Signer, string Time, string Integrity, string Trust,
    string Revocation, string Timestamp);

/// <summary>S4.3c2 (S4_3C_WM_SIGN_SPEC 3.4): signature_ui's text for the read-only signature list, from an engine
/// sig-inspect result. Offline: revocation is never checked, a timestamp is never verified. The Chinese is the Tk
/// version's, the English its i18n_en (where the Tk version has none, as for the timestamp "無", ours is noted).
/// app/Collection.Tests X9 compares with tools/s43c2_reference.py.</summary>
public static class Signatures
{
    public const string OfflineNote = "不連網驗證；撤銷狀態未檢查。「可信任」只表示憑證鏈接到你信任的根憑證。";
    public static readonly IReadOnlyDictionary<string, string> IntegrityText = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["INTACT"] = "未修改", ["MODIFIED_AFTER"] = "簽署後有修改", ["BROKEN"] = "已損壞", ["UNSUPPORTED"] = "不支援",
    };
    public static readonly IReadOnlyDictionary<string, string> TrustTexts = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["TRUSTED"] = "可信任", ["UNTRUSTED_ROOT"] = "不在信任清單", ["NOT_CHECKED"] = "未檢查", ["CHAIN_ERROR"] = "憑證有問題",
    };
    public static readonly IReadOnlyDictionary<string, string> TimestampText = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["NONE"] = "無", ["PRESENT_NOT_VERIFIED"] = "有（未驗證）",
    };

    /// <summary>i18n_en for the strings above and the detail lines; "無" -> "None" is ours (the Tk version shows "無").</summary>
    private static readonly Dictionary<string, string> En = new(StringComparer.Ordinal)
    {
        [OfflineNote] = "Checked offline; revocation is not checked. \"Trusted\" only means the certificate chain leads to a root certificate you trust.",
        ["未修改"] = "Unchanged", ["簽署後有修改"] = "Changed after signing", ["已損壞"] = "Broken", ["不支援"] = "Not supported",
        ["可信任"] = "Trusted", ["不在信任清單"] = "Not on the trust list", ["未檢查"] = "Not checked", ["憑證有問題"] = "Certificate problem",
        ["無"] = "None", ["有（未驗證）"] = "Present (not verified)", ["（沒有簽署者憑證）"] = "(no signer certificate)",
        ["簽署者："] = "Signer:", ["發行者："] = "Issuer:", ["憑證有效期間："] = "Certificate valid:",
        ["憑證指紋（SHA-256）："] = "Certificate fingerprint (SHA-256):", ["憑證鏈："] = "Certificate chain:", ["（未建立）"] = "(not built)",
        ["原因："] = "Reason:", ["簽署時間（簽署者自稱）："] = "Signing time (as claimed by the signer):", ["格式："] = "Format:",
        ["簽署範圍："] = "Signed range:", ["整份檔案"] = "The whole file", ["不是整份檔案（之後還有修改）"] = "Not the whole file (changed later)",
        ["內容檢查："] = "Content check:", ["修改權限（DocMDP）："] = "Change permission (DocMDP):",
        ["{0}：{1} 個簽章，{2} 個有效"] = "{0}: {1} signatures, {2} valid", ["；另有 {0} 個空白簽章欄位"] = "; plus {0} empty signature fields",
    };

    /// <summary>i18n.tr for this list: the Chinese, or its English.</summary>
    public static string Tr(string zh, string lang) => ShellText.EnglishBase(lang) && En.TryGetValue(zh, out var en) ? ShellText.Pick(lang, zh, en) : zh;

    /// <summary>S6.59 (M3 A): the (Chinese, English) texts of this list, for the language files.</summary>
    public static IEnumerable<(string Zh, string En)> Phrases() => En.Select(p => (p.Key, p.Value));

    private static string S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    /// <summary>signature_ui.trust_text: CHAIN_ERROR:&lt;reason&gt; -> "憑證有問題（reason）".</summary>
    public static string TrustText(string? value, string lang = ShellText.Zh)
    {
        value ??= "";
        if (value.StartsWith("CHAIN_ERROR", StringComparison.Ordinal))
        {
            int colon = value.IndexOf(':');
            string reason = colon >= 0 ? value[(colon + 1)..] : "";
            return Tr("憑證有問題", lang) + (reason.Length > 0 ? $"（{reason}）" : "");
        }
        return Tr(TrustTexts.TryGetValue(value, out var t) ? t : value, lang);
    }

    /// <summary>signature_ui.signer_name.</summary>
    public static string SignerName(JsonObject s, string lang = ShellText.Zh)
    {
        var signer = s["signer"] as JsonObject;
        string cn = S(signer?["commonName"]), subject = S(signer?["subject"]);
        return cn.Length > 0 ? cn : subject.Length > 0 ? subject : Tr("（沒有簽署者憑證）", lang);
    }

    private static IEnumerable<JsonObject> Each(JsonObject result) => (result["signatures"] as JsonArray ?? []).OfType<JsonObject>();

    /// <summary>signature_ui.signature_rows.</summary>
    public static IReadOnlyList<SignatureRow> Rows(JsonObject result, string lang = ShellText.Zh) => Each(result).Select(s =>
    {
        string integrity = S(s["integrity"]), stamp = S(s["timestamp"]), signing = S(s["signingTime"]);
        return new SignatureRow(((int?)s["index"] ?? 0) + 1, S(s["field"]), SignerName(s, lang),
            signing.Length > 0 ? signing : S(s["claimedTime"]),
            Tr(IntegrityText.TryGetValue(integrity, out var i) ? i : integrity, lang), TrustText(S(s["trust"]), lang),
            Tr("未檢查", lang), Tr(TimestampText.TryGetValue(stamp, out var t) ? t : stamp, lang));
    }).ToList();

    /// <summary>signature_ui.signature_detail: plain lines for the detail box of one signature.</summary>
    public static IReadOnlyList<string> Detail(JsonObject s, string lang = ShellText.Zh)
    {
        var signer = s["signer"] as JsonObject;
        string Or(string v, string dash) => v.Length > 0 ? v : dash;
        var chain = (s["chain"] as JsonArray ?? []).Select(S).ToList();
        var lines = new List<string>
        {
            $"{Tr("簽署者：", lang)} {Or(S(signer?["subject"]), Tr("（沒有簽署者憑證）", lang))}",
            $"{Tr("發行者：", lang)} {S(signer?["issuer"])}",
            $"{Tr("憑證有效期間：", lang)} {S(signer?["notBefore"])} ～ {S(signer?["notAfter"])}",
            $"{Tr("憑證指紋（SHA-256）：", lang)} {S(signer?["sha256"])}",
            $"{Tr("憑證鏈：", lang)} {Or(string.Join(" → ", chain), Tr("（未建立）", lang))}",
            $"{Tr("原因：", lang)} {S(s["reason"])}",
            $"{Tr("簽署時間（簽署者自稱）：", lang)} {Or(S(s["signingTime"]), "-")} / {Or(S(s["claimedTime"]), "-")}",
            $"{Tr("格式：", lang)} {S(s["subFilter"])}",
            $"{Tr("簽署範圍：", lang)} {(s["coversWholeFile"] is JsonValue w && w.TryGetValue<bool>(out var whole) && whole ? Tr("整份檔案", lang) : Tr("不是整份檔案（之後還有修改）", lang))}",
        };
        if (S(s["integrityDetail"]) is { Length: > 0 } detail) lines.Add($"{Tr("內容檢查：", lang)} {detail}");
        if (S(s["docMdp"]) is { Length: > 0 } mdp) lines.Add($"{Tr("修改權限（DocMDP）：", lang)} {mdp}");
        return lines;
    }

    /// <summary>pdf_backend.signature_valid: INTACT and TRUSTED.</summary>
    public static bool Valid(JsonObject s) => S(s["integrity"]) == "INTACT" && S(s["trust"]) == "TRUSTED";

    /// <summary>pdf_backend.signature_summary: (signatures, valid ones).</summary>
    public static (int Total, int Valid) Summary(JsonObject result) => (Each(result).Count(), Each(result).Count(Valid));

    /// <summary>The list's summary line (signature_ui._signature_list): "&lt;file&gt;：n 個簽章，m 個有效；另有 k 個空白簽章欄位".</summary>
    public static string SummaryText(string fileName, JsonObject result, string lang = ShellText.Zh)
    {
        var (total, valid) = Summary(result);
        string text = string.Format(System.Globalization.CultureInfo.InvariantCulture, Tr("{0}：{1} 個簽章，{2} 個有效", lang), fileName, total, valid);
        int blank = (int?)result["unsignedFields"] ?? 0;
        if (blank > 0) text += string.Format(System.Globalization.CultureInfo.InvariantCulture, Tr("；另有 {0} 個空白簽章欄位", lang), blank);
        return text;
    }
}
