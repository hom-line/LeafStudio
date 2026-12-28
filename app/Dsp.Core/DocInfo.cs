using System.Text.Json.Nodes;

namespace DuplexScanPDF.Dsp;

// S4.13b (S4_13B_DOCINFO_COMPONENTS_SPEC 2.1): 文件資訊, read only. Contract written by Claude; bodies are the
// implementer's (D181 A). Every public signature here is checked by Shell.Tests T113; change them only with Claude.

/// <summary>pdf_security_gate.SourceSecurity: what one source tells the security gate. <see cref="Kind"/> "pdf" or
/// "image"; <see cref="FormType"/> 0 none, 1 AcroForm, 2 XFA; <see cref="Permissions"/> -1 when none was reported;
/// <see cref="Error"/> non-empty when the source could not be inspected (the gate then fails closed).</summary>
public sealed record SourceSecurity(string Path, string Kind, bool Encrypted = false, bool NeedsPassword = false,
    int Permissions = -1, int Signatures = 0, int FormType = 0, int Pages = 0, string Error = "");

/// <summary>pdf_security_gate.GateDecision: <see cref="Code"/> is "OK" or the first denial's code; reasons and
/// warnings are the Tk version's Chinese MESSAGES with the file name filled in (the screen shows ShellText instead).</summary>
public sealed record GateDecision(string Operation, string Capability, bool Allow, string Code,
    IReadOnlyList<string> Reasons, IReadOnlyList<string> Warnings);

/// <summary>pdf_security_gate.check, every operation (import, preview, session_edit, export_new, text_copy,
/// overwrite_non_source, delete_sources, security_commit): deny by default, the same codes, order and messages.
/// S4.13b uses it for the 匯出新檔 line only; ①'s real export keeps its own refusal rules.</summary>
public static class SecurityGate
{
    /// <summary>pdf_security_gate.CAPABILITY.</summary>
    public static readonly IReadOnlyDictionary<string, string> Capability = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["import"] = "C0", ["preview"] = "C0", ["session_edit"] = "C1", ["export_new"] = "C2", ["text_copy"] = "C2",
        ["overwrite_non_source"] = "C3", ["delete_sources"] = "C4", ["security_commit"] = "C5",
    };

    /// <summary>pdf_security_gate.MESSAGES (Chinese; "{name}" and "{detail}" are filled in).</summary>
    public static readonly IReadOnlyDictionary<string, string> Messages = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["ENCRYPTED_NEEDS_PASSWORD"] = "此 PDF 需要開啟密碼；DuplexScanPDF 不處理加密文件：{name}",
        ["PERMISSION_RESTRICTED"] = "此 PDF 已加密或設有權限限制，只能閱讀，不能重新匯出成新檔（避免產生無限制的副本）：{name}",
        ["SIGNED_DOCUMENT"] = "此 PDF 含數位簽章，重新匯出會使簽章失效，因此不能匯出：{name}",
        ["INSPECTION_FAILED"] = "無法檢查此 PDF 的安全屬性，為安全起見停止：{name}（{detail}）",
        ["TEXT_COPY_RESTRICTED"] = "此 PDF 已加密或設有權限限制，不能把文字複製成翻譯工作稿：{name}",
        ["FORM_FIELDS"] = "此 PDF 含表單欄位；匯出時會把欄位平面化（外觀保留，但不能再填寫）：{name}",
        ["SECURITY_COMMIT_BLOCKED"] = "安全相關的寫入（加密、權限、簽章、遮蔽）目前停用（PDF Studio 安全門檻未通過）。",
    };

    /// <summary>pdf_security_gate.check(operation, sources). An unknown operation → Allow false, Capability "?",
    /// Code "UNKNOWN_OPERATION", reason "未知的操作：" + operation.</summary>
    public static GateDecision Check(string operation, IEnumerable<SourceSecurity> sources)
    {
        if (!Capability.TryGetValue(operation, out string? capability))
            return new(operation, "?", false, "UNKNOWN_OPERATION", ["未知的操作：" + operation], []);
        if (capability == "C5")
            return new(operation, capability, false, "SECURITY_COMMIT_BLOCKED", [Messages["SECURITY_COMMIT_BLOCKED"]], []);

        string code = "OK";
        var reasons = new List<string>();
        var warnings = new List<string>();
        foreach (var source in sources)
        {
            if (source.Kind != "pdf") continue;
            string name = Path.GetFileName(source.Path.Replace('\\', '/'));
            if (source.Error.Length > 0) Deny("INSPECTION_FAILED");
            else if (source.NeedsPassword) Deny("ENCRYPTED_NEEDS_PASSWORD");
            else if (operation == "text_copy")
            {
                if (source.Encrypted) Deny("TEXT_COPY_RESTRICTED");
            }
            else if (capability is "C2" or "C3" or "C4")
            {
                if (source.Encrypted) Deny("PERMISSION_RESTRICTED");
                else if (source.Signatures != 0) Deny("SIGNED_DOCUMENT");
                else if (source.FormType != 0) warnings.Add(Format("FORM_FIELDS"));
            }

            string Format(string key) => Messages[key].Replace("{detail}", source.Error).Replace("{name}", name);
            void Deny(string key)
            {
                if (code == "OK") code = key;
                reasons.Add(Format(key));
            }
        }
        return new(operation, capability, code == "OK", code, reasons, warnings);
    }
}

/// <summary>One bookmark of the outline: level (1 = top), title, 1-based page (-1 when it has no page), as the engine's outline items.</summary>
public sealed record PdfBookmark(int Level, string Title, int Page);

/// <summary>pdf_backend.facts for one PDF, from the engine's raw inspect reply (the D22 / D23 rules) plus the outline.
/// <see cref="Signatures"/> is 0 or 1 (signed or not, as facts); <see cref="FormType"/> 0 / 1 / 2;
/// <see cref="Annotations"/> any annotation whose subtype is not Link or Widget (NON_MARKUP_ANNOTATIONS).
/// When the PDF needs a password only NeedsPassword, Encrypted (true) and Permissions are set.</summary>
public sealed record DocFacts(int Pages, bool NeedsPassword, bool Encrypted, int Permissions, int Signatures, int FormType,
    bool Annotations, IReadOnlyList<PdfBookmark> Outline);

/// <summary>pdf_backend.facts' rules on the engine's inspect reply (no engine here: the caller passes the reply).</summary>
public static class DocFactsRules
{
    /// <summary>The engine's <c>outline</c> result → bookmarks, as engine_client.outline reads it: each of
    /// result["items"] → (int level, str title, int page); a missing "items" → none.</summary>
    public static IReadOnlyList<PdfBookmark> Outline(JsonNode? outlineReply) =>
        outlineReply?["items"] is JsonArray items
            ? items.Select(item => new PdfBookmark(Number(item?["level"], 1), (string?)item?["title"] ?? "", Number(item?["page"], -1))).ToArray()
            : [];

    /// <summary>pdf_backend.EngineBackend.facts on <paramref name="inspect"/> (the engine's "inspect" result) and the
    /// already-read <paramref name="outline"/>: permissions (-1 when missing); needsPassword → only that; signed =
    /// signatures &gt; 0 or acroForm.sigFlags &gt; 0 or (acroForm.source is not "MODEL" and formType &gt; 0 and not
    /// encrypted); form type from acroForm.fields when it is &gt;= 0 (1 when &gt; 0) else from formType (0 / 1 / 2);
    /// annotations from annotationSubtypes.</summary>
    public static DocFacts FromInspect(JsonObject inspect, IReadOnlyList<PdfBookmark> outline)
    {
        int permissions = Number(inspect["permissions"], -1);
        if ((bool?)inspect["needsPassword"] == true) return new(0, true, true, permissions, 0, 0, false, []);
        var acro = inspect["acroForm"] as JsonObject;
        int fields = Number(acro?["fields"], -1);
        int form = Number(inspect["formType"], 0);
        bool encrypted = (bool?)inspect["encrypted"] ?? false;
        bool signed = Number(inspect["signatures"], 0) > 0 || Number(acro?["sigFlags"], -1) > 0
            || ((string?)acro?["source"] != "MODEL" && form > 0 && !encrypted);
        int formType = fields >= 0 ? Math.Min(fields, 1) : Math.Clamp(form, 0, 2);
        bool annotations = inspect["annotationSubtypes"] is JsonObject subtypes
            && subtypes.Any(p => p.Key is not ("Link" or "Widget") && Number(p.Value, 0) > 0);
        return new(Number(inspect["pages"], 0), false, encrypted, permissions, signed ? 1 : 0, formType, annotations, outline);
    }

    private static int Number(JsonNode? node, int fallback)
    {
        if (node is not JsonValue value) return fallback;
        if (value.TryGetValue(out int number)) return number;
        if (value.TryGetValue(out uint unsigned)) return unchecked((int)unsigned);
        return value.TryGetValue(out string? text) && int.TryParse(text, out number) ? number : fallback;
    }

    /// <summary>pdf_security_gate._inspect_engine: the gate's record of a PDF from its facts (pages, signatures and
    /// form type only when no password is needed).</summary>
    public static SourceSecurity Security(string path, DocFacts facts) => new(path, "pdf", facts.Encrypted, facts.NeedsPassword,
        facts.Permissions, facts.NeedsPassword ? 0 : facts.Signatures, facts.NeedsPassword ? 0 : facts.FormType,
        facts.NeedsPassword ? 0 : facts.Pages);
}

/// <summary>pdf_docinfo.DocInfo without the PDF Studio half (D152): the built-in check only.</summary>
public sealed record DocInfo(string Path, string Sha256, SourceSecurity Security, bool Annotations, IReadOnlyList<PdfBookmark> Bookmarks)
{
    /// <summary>pdf_docinfo.DocInfo.export: check('export_new', [merged]).</summary>
    public GateDecision Export => SecurityGate.Check("export_new", [Security]);
}

/// <summary>docinfo_ui's pure parts: the panel's lines, the thumbnail marks, the signature text. The Chinese lines
/// equal the Tk version's; the English ones equal the Tk version's i18n tr of them (tools/s413b_reference.py).</summary>
public static class DocInfoText
{
    /// <summary>docinfo_ui.MARKS order: the flag keys a thumbnail shows (encrypted, signatures, form, annotations).</summary>
    public static readonly IReadOnlyList<string> MarkKeys = ["encrypted", "signatures", "form", "annotations"];

    /// <summary>docinfo_ui.flags.</summary>
    public static IReadOnlyDictionary<string, bool> Flags(DocInfo info) => new Dictionary<string, bool>
    {
        ["encrypted"] = info.Security.Encrypted,
        ["signatures"] = info.Security.Signatures != 0,
        ["form"] = info.Security.FormType != 0,
        ["annotations"] = info.Annotations,
    };

    /// <summary>docinfo_ui.doc_marks as keys (the Leaf screen draws an icon per key): empty for null or an image.</summary>
    public static IReadOnlyList<string> Marks(DocInfo? info) =>
        info?.Security.Kind == "pdf" ? MarkKeys.Where(Flags(info).GetValueOrDefault).ToArray() : [];

    /// <summary>docinfo_ui.signature_text: 否 / 是 / 是（n 個：v 個有效）; <paramref name="sig"/> = (signatures, valid)
    /// from the engine's sig-inspect, or null when not checked.</summary>
    public static string SignatureText(DocInfo info, (int Signatures, int Valid)? sig, bool english)
    {
        if (info.Security.Signatures == 0) return ShellText.Pick(english, "否", "No");
        if (sig is not { } counts) return ShellText.Pick(english, "是", "Yes");
        return string.Format(System.Globalization.CultureInfo.InvariantCulture, ShellText.Pick(english, SignatureCounts), counts.Signatures, counts.Valid);
    }

    /// <summary>docinfo_ui.info_lines with the PDF Studio parts left out (no disagreements; 來源：內建檢查).
    /// <paramref name="mode"/> is the shell's key ("collection" adds the merge warning when the PDF has a form or
    /// annotations).</summary>
    public static IReadOnlyList<string> Lines(DocInfo info, string mode, (int Signatures, int Valid)? sig, bool english)
    {
        string Tr(string zh, string en) => ShellText.Pick(english, zh, en);
        string YesNo(bool value) => value ? Tr("是", "Yes") : Tr("否", "No");
        if (info.Security.Kind != "pdf") return [Tr("圖片沒有 PDF 資訊", "Images have no PDF information")];
        if (info.Security.Error.Length > 0) return [Tr("無法讀取文件資訊：", "Cannot read the document info: ") + info.Security.Error];
        var f = Flags(info);
        var decision = info.Export;
        var lines = new List<string>
        {
            $"{Tr("頁數", "Pages")} {info.Security.Pages}　{Tr("書籤", "Bookmarks")} {info.Bookmarks.Count}",
            $"{Tr("加密", "encrypted")} {YesNo(f["encrypted"])}　{Tr("簽章", "signatures")} {SignatureText(info, sig, english)}",
            $"{Tr("表單", "forms")} {YesNo(f["form"])}　{Tr("註解", "annotations")} {YesNo(f["annotations"])}",
            Tr("匯出新檔：", "Export as new file: ") + (decision.Allow ? Tr("允許", "Allowed") : Tr("拒絕", "refused") + " " + decision.Code),
        };
        if (decision.Warnings.Count > 0)
            lines.Add("⚠ " + Tr("含表單欄位，匯出時會平面化（不能再填寫）", "Has form fields; exporting flattens them (no longer fillable)"));
        if (mode == "collection" && (f["form"] || f["annotations"]))
            lines.Add("⚠ " + Tr("合併後可能失去表單或註解", "Forms or annotations may be lost after merging"));
        lines.Add(Tr("來源：內建檢查", "Source: built-in check"));
        return lines;
    }

    private static readonly (string Zh, string En) SignatureCounts = ("是（{0} 個：{1} 個有效）", "Yes ({0} signatures: {1} valid)");

    /// <summary>S6.59 (M3 A): the texts of <see cref="SignatureText"/> and <see cref="Lines"/>, for the language files
    /// (keep in step with the Tr calls above).</summary>
    public static IEnumerable<(string Zh, string En)> Phrases() =>
    [
        ("否", "No"), ("是", "Yes"), SignatureCounts, ("圖片沒有 PDF 資訊", "Images have no PDF information"),
        ("無法讀取文件資訊：", "Cannot read the document info: "), ("頁數", "Pages"), ("書籤", "Bookmarks"), ("加密", "encrypted"),
        ("簽章", "signatures"), ("表單", "forms"), ("註解", "annotations"), ("匯出新檔：", "Export as new file: "), ("允許", "Allowed"),
        ("拒絕", "refused"), ("含表單欄位，匯出時會平面化（不能再填寫）", "Has form fields; exporting flattens them (no longer fillable)"),
        ("合併後可能失去表單或註解", "Forms or annotations may be lost after merging"), ("來源：內建檢查", "Source: built-in check"),
    ];

    /// <summary>pdf_backend.signature_summary on a sig-inspect result: (rows, rows with integrity INTACT and trust TRUSTED).</summary>
    public static (int Signatures, int Valid) SignatureSummary(JsonObject sigInspect)
    {
        var rows = sigInspect["signatures"] as JsonArray ?? [];
        return (rows.Count, rows.Count(s => (string?)s?["integrity"] == "INTACT" && (string?)s?["trust"] == "TRUSTED"));
    }
}
