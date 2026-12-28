using System.Text.Json.Nodes;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Shell.UI.Edit;

/// <summary>A certificate the signing panel can use (engine cert-list): <see cref="Problems"/> are the engine's codes
/// (expired, not yet valid, key usage ...), empty when it can sign.</summary>
public sealed record CertRow(string Subject, string CommonName, string Issuer, string NotBefore, string NotAfter, string Thumbprint,
    string Sha256, bool HasPrivateKey, string KeyAlgorithm, IReadOnlyList<string> Problems)
{
    public string Name => CommonName.Length > 0 ? CommonName : Subject;
    public bool Usable => HasPrivateKey && Problems.Count == 0;
}

/// <summary>One trusted root (trust-inspect + the stored file): <see cref="Path"/> is the stored DER file.</summary>
public sealed record TrustRootRow(string Path, string Name, string NotAfter, bool IsCa, string Sha256);

/// <summary>S4.3c2 (S4_3C_WM_SIGN_SPEC 3.3, 3.4, 4; C-D4, C-D5): ③'s "PDF tools" signing, the read-only signature list
/// and the trusted root certificates. Signing goes through <see cref="Signing"/> (engine A6 on a copy, read back, the
/// original's SHA-256 unchanged) and <see cref="PdfTools.WriteNew"/>; it works on one PDF file (the document's single
/// PDF or one the user picks; the ②③ objects are not put into the new file). Engine calls run off the UI thread.
/// The certificate password lives only in the <see cref="SignSigner"/> the panel builds; this model clears it as soon
/// as a check or a signing has been sent, and never puts it into a status, result, report or setting.
/// Written by Claude (logic over the tested core); the panels are the implementing branch's.</summary>
public sealed partial class PdfToolsViewModel
{
    public const string Sign = "sign", SignatureList = "signatures", TrustRoots = "trust";
    /// <summary>The three S4.3c2 tools (they follow <see cref="ToolKeys"/>'s four in the menu, after a separator).</summary>
    public static readonly IReadOnlyList<string> SignToolKeys = [Sign, SignatureList, TrustRoots];

    private string? _signSource, _signaturesSource;
    private IReadOnlyList<CertRow> _certs = [];
    private IReadOnlyList<SignatureRow> _signatureRows = [];
    private JsonObject _signaturesResult = [];
    private string _signaturesSummary = "", _trustStatus = "";
    private IReadOnlyList<TrustRootRow> _trustRows = [];
    private TrustStore? _trust;

    /// <summary>The trusted roots' folder: null = %APPDATA%\DuplexScanPDF\trust (shared with the Tk version); a test kit
    /// (DSP_SHELL_DATA) keeps its own.</summary>
    public string? TrustFolder
    {
        get => _trustFolder;
        set { _trustFolder = value; _trust = null; }
    }
    private string? _trustFolder;
    public TrustStore Trust => _trust ??= TrustFolder is { Length: > 0 } f ? new TrustStore(f) : TrustStore.Default();
    /// <summary>The time written in a signature's text box (tests set a fixed clock).</summary>
    public Func<DateTime> Clock { get; init; } = () => DateTime.Now;

    /// <summary>Whether one of <see cref="SignToolKeys"/> can be used now: the engine is all it needs (the panels pick
    /// any PDF file).</summary>
    private PdfToolState SignState()
    {
        if (Busy) return new(false, "BUSY", _t("pdftools.busy"));
        if (WmEngine is null)
        {
            string code = _engineProblem() ?? "ENGINE_NOT_FOUND";
            return new(false, code, _t("pdftools.no_engine") + "（" + code + "）");
        }
        return new(true, "", "");
    }

    // ------------------------------------------------------------------------------------------------ open requests
    private (string Tool, string? Pdf)? _openRequest;
    /// <summary>A panel another page asked to open (① "簽署這個檔…"): the page shows it and calls
    /// <see cref="TakeOpenRequest"/>.</summary>
    public (string Tool, string? Pdf)? OpenRequest { get => _openRequest; private set => Set(ref _openRequest, value); }
    public void RequestOpen(string tool, string? pdf)
    {
        if (!SignToolKeys.Contains(tool) && !ToolKeys.Contains(tool)) throw new CollectionException("BAD_ARGUMENT", "tool");
        OpenRequest = (tool, pdf);
    }
    public (string Tool, string? Pdf)? TakeOpenRequest()
    {
        var r = OpenRequest;
        OpenRequest = null;
        return r;
    }

    // ------------------------------------------------------------------------------------------------ signing
    /// <summary>The PDF to sign: the document's single PDF when the panel opens (<see cref="DocumentPdf"/>), ① 's
    /// just-exported file (C-D4 "簽署這個檔…"), or one the user picks.</summary>
    public string? SignSource { get => _signSource; set => Set(ref _signSource, value); }
    /// <summary>The certificates of the last <see cref="CheckCertificate"/> / <see cref="LoadStoreCertificates"/>.</summary>
    public IReadOnlyList<CertRow> Certificates { get => _certs; private set => Set(ref _certs, value); }

    private static CertRow ToCert(JsonObject r)
    {
        string S(string k) => r[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        return new CertRow(S("subject"), S("commonName"), S("issuer"), S("notBefore"), S("notAfter"), S("thumbprint"), S("sha256"),
            (bool?)r["hasPrivateKey"] == true, S("keyAlgorithm"),
            (r["problems"] as JsonArray ?? []).Select(p => p is JsonValue v && v.TryGetValue<string>(out var s) ? s : "").Where(s => s.Length > 0).ToList());
    }

    /// <summary>One line about a certificate: "簽署人：… 簽發者：… 有效到 …" and, when it cannot sign, why.</summary>
    public string CertSummary(CertRow c)
    {
        string line = string.Format(_t("sign.cert.summary"), c.Name, c.Issuer, c.NotAfter);
        if (!c.HasPrivateKey) line += " " + WmMessages.Message("SIGN_NO_PRIVATE_KEY", Lang);
        foreach (var p in c.Problems) line += " " + WmMessages.Message(p, Lang);
        return line;
    }

    /// <summary>"檢查憑證": the certificates of the certificate file (cert-list). The password is cleared from
    /// <paramref name="signer"/> afterwards, whatever happened (the panel asks for it again to sign).</summary>
    public async Task<bool> CheckCertificate(SignSigner signer)
    {
        try
        {
            var rows = await Load(_ => new Signing(WmEngine!, Trust).CertList(signer));
            Certificates = rows?.Select(ToCert).ToList() ?? [];
            if (rows is not null) Status = Certificates.Count == 0 ? _t("sign.cert.none") : CertSummary(Certificates.FirstOrDefault(c => c.HasPrivateKey) ?? Certificates[0]);
            return rows is not null;
        }
        finally { signer.ClearPassword(); }
    }

    /// <summary>The certificates of the Windows personal store (C-D5: read only; only when the user picks that source).</summary>
    public async Task<bool> LoadStoreCertificates()
    {
        var rows = await Load(_ => new Signing(WmEngine!, Trust).CertList(SignSigner.Store(null)));
        Certificates = rows?.Select(ToCert).ToList() ?? [];
        if (rows is not null) Status = Certificates.Count == 0 ? _t("sign.cert.none_store") : string.Format(_t("sign.cert.count"), Certificates.Count);
        return rows is not null;
    }

    /// <summary>The default output for signing <paramref name="pdf"/>: "&lt;name&gt;_已簽署.pdf" (English _signed), " (2)" ...</summary>
    public string DefaultSignOutput(string pdf, string? folder = null) => DefaultOutput(pdf, Sign, folder);

    /// <summary>Signs <see cref="SignSource"/> into the new file <paramref name="output"/>. <paramref name="page"/> is
    /// 1-based (the panel's number); <paramref name="corner"/> null = invisible, else one of Signing.Corners. The
    /// password is cleared from <paramref name="signer"/> once the signing has been sent, whatever happened.</summary>
    public async Task<PdfToolResult> SignPdf(SignSigner signer, string reason, string location, string? corner, int page, string output)
    {
        try
        {
            if (SignSource is not { } source) return Finish(PdfToolResult.Fail(Sign, _t("sign.pick")));
            reason = (reason ?? "").Trim();
            location = (location ?? "").Trim();
            if (!Signing.TextOk(reason) || !Signing.TextOk(location)) return Finish(PdfToolResult.Fail(Sign, WmMessages.Error("SIGN_TEXT_INVALID", "", Lang)));
            if (corner is not null && !Signing.Corners.Contains(corner)) return Finish(PdfToolResult.Fail(Sign, WmMessages.Error("SIGN_RECT_INVALID", "", Lang)));
            if (page < 1) return Finish(PdfToolResult.Fail(Sign, WmMessages.Error("SIGN_PAGE", "", Lang)));
            string lang = Lang;
            var clock = Clock;
            return await Run(Sign, "sign.signing", (tools, cancel) => PdfTools.WriteNew(source, output, temp =>
            {
                var signing = new Signing(tools.Engine, Trust) { Clock = clock };
                var r = signing.SignDocument(source, temp, signer, page - 1, reason, location, "", corner, lang, cancel);
                cancel.ThrowIfCancellationRequested();
                return r;
            }));
        }
        finally { signer.ClearPassword(); }
    }

    // ------------------------------------------------------------------------------------------------ signature list
    public string? SignaturesSource { get => _signaturesSource; private set => Set(ref _signaturesSource, value); }
    public IReadOnlyList<SignatureRow> SignatureRows { get => _signatureRows; private set => Set(ref _signatureRows, value); }
    /// <summary>"&lt;file&gt;：n 個簽章，m 個有效（；另有 k 個空白簽章欄位）".</summary>
    public string SignaturesSummary { get => _signaturesSummary; private set => Set(ref _signaturesSummary, value); }
    /// <summary>signature_ui.OFFLINE_NOTE in the interface language.</summary>
    public string OfflineNote => Signatures.Tr(Signatures.OfflineNote, Lang);

    /// <summary>Lists the signatures of <paramref name="pdf"/> (sig-inspect with the trusted roots; offline, read only).</summary>
    public async Task<bool> LoadSignatures(string pdf)
    {
        var trust = Trust;
        var result = await Load(_ => WmEngine!.SigInspect(pdf, trust.Job()));
        SignaturesSource = result is null ? null : pdf;
        _signaturesResult = result ?? [];
        SignatureRows = result is null ? [] : Signatures.Rows(result, Lang);
        SignaturesSummary = result is null ? "" : Signatures.SummaryText(Path.GetFileName(pdf), result, Lang);
        if (result is not null) Status = SignaturesSummary;
        return result is not null;
    }

    /// <summary>The detail lines of row <paramref name="index"/> of <see cref="SignatureRows"/> (signature_detail).</summary>
    public IReadOnlyList<string> SignatureDetail(int index)
    {
        var all = (_signaturesResult["signatures"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        return index >= 0 && index < all.Count ? Signatures.Detail(all[index], Lang) : [];
    }

    // ------------------------------------------------------------------------------------------------ trusted roots
    public IReadOnlyList<TrustRootRow> TrustRows { get => _trustRows; private set => Set(ref _trustRows, value); }
    /// <summary>"n 個根憑證；Windows 根憑證：m／不使用".</summary>
    public string TrustStatus { get => _trustStatus; private set => Set(ref _trustStatus, value); }
    /// <summary>The panel's top line: where the files are.</summary>
    public string TrustFolderNote => string.Format(_t("trust.note"), Trust.Folder);

    /// <summary>The trusted roots as the engine reads them (trust-inspect), one row per stored file.</summary>
    public async Task<bool> LoadTrust()
    {
        var trust = Trust;
        var data = await Load(_ => Tuple.Create(trust.Roots(), WmEngine!.TrustInspect(trust.Job())));
        if (data is null) return false;
        var (files, info) = (data.Item1, data.Item2);
        var described = (info["roots"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        string S(JsonObject? r, string k) => r?[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";
        TrustRows = files.Select((path, i) =>
        {
            var r = i < described.Count ? described[i] : null;
            string name = S(r, "commonName") is { Length: > 0 } cn ? cn : S(r, "subject") is { Length: > 0 } sub ? sub : S(r, "error") is { Length: > 0 } err ? err : Path.GetFileName(path);
            return new TrustRootRow(path, name, S(r, "notAfter"), (bool?)r?["isCa"] == true, S(r, "sha256"));
        }).ToList();
        bool windows = trust.UseWindowsRoots;
        TrustStatus = string.Format(_t("trust.status"), TrustRows.Count, windows ? ((int?)info["windowsRoots"] ?? 0).ToString(System.Globalization.CultureInfo.InvariantCulture) : _t("trust.windows_off"));
        Status = TrustStatus;
        return true;
    }

    /// <summary>Copies the certificate(s) in <paramref name="file"/> into the trusted roots (the file is only read), then
    /// reloads the list.</summary>
    public async Task<bool> ImportRoot(string file)
    {
        var trust = Trust;
        var stored = await Load(_ => trust.Import(file));
        return stored is not null && await LoadTrust();
    }

    /// <summary>Stops trusting <paramref name="row"/>: its file moves to trust\_removed\ (never deleted).</summary>
    public async Task<bool> RemoveRoot(TrustRootRow row)
    {
        var trust = Trust;
        var moved = await Load(_ => trust.Remove(row.Path));
        return moved is not null && await LoadTrust();
    }

    /// <summary>"也信任 Windows 根憑證" (off by default); setting it saves trust_settings.json.</summary>
    public bool UseWindowsRoots
    {
        get => Trust.UseWindowsRoots;
        set
        {
            try { Trust.UseWindowsRoots = value; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Diagnostics.Record(ex);
                Status = _t("error.write");
            }
            Raise(nameof(UseWindowsRoots));
        }
    }
}
