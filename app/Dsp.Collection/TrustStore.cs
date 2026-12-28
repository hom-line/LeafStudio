using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Collection;

/// <summary>dsp_core.trust_store.TrustStoreError: TRUST_FILE_TYPE / TRUST_FILE_TOO_LARGE / TRUST_NOT_CERTIFICATE /
/// TRUST_LIMIT / TRUST_NOT_FOUND. <see cref="Text"/> gives the message in either language (the Tk version shows the
/// bare code).</summary>
public sealed class TrustStoreException(string code, string detail = "") : Exception(TrustStore.Message(code, detail ?? "", ShellText.Zh))
{
    public string Code { get; } = code;
    public string Detail { get; } = detail ?? "";
    public string Text(string lang) => TrustStore.Message(Code, Detail, lang);
}

/// <summary>S4.3c2 (S4_3C_WM_SIGN_SPEC 3.4): dsp_core.trust_store, the root certificates the user trusts for signature
/// checks, in <see cref="Folder"/> (the Tk version's %APPDATA%\DuplexScanPDF\trust; the shell's own data folder when it
/// has one).
/// <list type="bullet">
/// <item><see cref="Import"/> copies a .cer / .crt / .pem / .der file in (the original is only read); a PEM file may hold
/// several certificates, each stored as its own DER file named by its SHA-256, so the same certificate is stored
/// once.</item>
/// <item><see cref="Remove"/> moves a stored file to <c>_removed\</c> (never deleted).</item>
/// <item>"Also trust the Windows root certificates" is off by default (trust_settings.json).</item>
/// <item><see cref="Job"/> is what the engine's sig-inspect / trust-inspect take: {Roots: [base64 DER], UseWindowsRoots}.</item>
/// </list>
/// Certificates are not parsed here; trust-inspect describes them. Only public certificates are stored, never keys.
/// app/Collection.Tests X10 compares with tools/s43c2_reference.py.</summary>
public sealed class TrustStore(string folder)
{
    public static readonly IReadOnlyList<string> Extensions = [".cer", ".crt", ".pem", ".der"];
    public const int MaxFile = 256 * 1024;
    public const int MaxRoots = 100;                              // the engine's TRUST_LIMIT
    public const string SettingsFile = "trust_settings.json";
    private static readonly Regex Pem = new("-----BEGIN CERTIFICATE-----(.+?)-----END CERTIFICATE-----", RegexOptions.Singleline | RegexOptions.CultureInvariant);

    public string Folder { get; } = Path.GetFullPath(folder);
    /// <summary>Imports, removals and the settings file are written one at a time (Copilot review: two imports at once
    /// could pass the 100-root limit; two switches could share a temporary file).</summary>
    private static readonly Lock WriteLock = new();

    /// <summary>%APPDATA%\DuplexScanPDF\trust (dsp_core.paths.data_dir() / 'trust'), or &lt;dataFolder&gt;\trust.</summary>
    public static TrustStore Default(string? dataFolder = null) => new(Path.Combine(dataFolder ??
        DataFolders.Roaming(DataFolders.AppData()), "trust"));

    /// <summary>The stored certificates (*.der), sorted by name.</summary>
    public IReadOnlyList<string> Roots() => Directory.Exists(Folder)
        ? Directory.GetFiles(Folder, "*.der").Where(p => string.Equals(Path.GetExtension(p), ".der", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal).ToList()
        : [];

    private static string NameOf(byte[] der) => Convert.ToHexString(SHA256.HashData(der)) + ".der";

    /// <summary>The DER certificates in a file: every PEM block, else the whole file when it starts like DER (a
    /// SEQUENCE), else TRUST_NOT_CERTIFICATE.</summary>
    private static List<byte[]> DerList(byte[] data, string name)
    {
        try
        {
            string text = System.Text.Encoding.Latin1.GetString(data);
            var found = Pem.Matches(text).Select(m => Convert.FromBase64String(string.Concat(m.Groups[1].Value.Where(c => !char.IsWhiteSpace(c))))).ToList();
            // stricter than trust_store._der_list: an empty block, or one that is not DER, is not stored
            if (found.Any(d => d.Length == 0 || d[0] != 0x30)) throw new TrustStoreException("TRUST_NOT_CERTIFICATE", name);
            if (found.Count > 0) return found;
        }
        catch (FormatException) { throw new TrustStoreException("TRUST_NOT_CERTIFICATE", name); }
        if (data.Length > 0 && data[0] == 0x30) return [data];
        throw new TrustStoreException("TRUST_NOT_CERTIFICATE", name);
    }

    /// <summary>trust_store.import_root: copy the certificate(s) in <paramref name="source"/> into <see cref="Folder"/>
    /// -> the stored paths (ones already there included).</summary>
    public IReadOnlyList<string> Import(string source)
    {
        var info = new FileInfo(source);
        if (!Extensions.Contains(info.Extension.ToLowerInvariant())) throw new TrustStoreException("TRUST_FILE_TYPE", info.Name);
        if (!info.Exists) throw new TrustStoreException("TRUST_NOT_FOUND", info.Name);
        if (info.Length > MaxFile) throw new TrustStoreException("TRUST_FILE_TOO_LARGE", info.Name);
        byte[] data;
        using (var f = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (f.Length > MaxFile) throw new TrustStoreException("TRUST_FILE_TOO_LARGE", info.Name);
            data = new byte[f.Length];
            f.ReadExactly(data);
        }
        var ders = DerList(data, info.Name);
        lock (WriteLock) return Store(ders);
    }

    private List<string> Store(List<byte[]> ders)
    {
        Directory.CreateDirectory(Folder);
        int fresh = ders.Select(NameOf).Distinct(StringComparer.Ordinal).Count(n => !File.Exists(Path.Combine(Folder, n)));
        if (Roots().Count + fresh > MaxRoots) throw new TrustStoreException("TRUST_LIMIT", MaxRoots.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var stored = new List<string>();
        foreach (var der in ders)
        {
            string target = Path.Combine(Folder, NameOf(der));
            if (!File.Exists(target))
            {
                string tmp = Path.ChangeExtension(target, ".tmp");
                File.WriteAllBytes(tmp, der);
                try { File.Move(tmp, target, overwrite: false); }
                catch (IOException) when (File.Exists(target)) { File.Delete(tmp); }   // stored meanwhile: the same bytes
            }
            stored.Add(target);
        }
        return stored;
    }

    /// <summary>trust_store.remove_root: move one stored certificate to _removed\&lt;yyyyMMdd_HHmmss&gt;_&lt;name&gt; -> its new path.</summary>
    public string Remove(string path)
    {
        string full = Path.GetFullPath(path);
        if (!string.Equals(Path.GetDirectoryName(full), Folder.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
            throw new TrustStoreException("TRUST_NOT_FOUND", Path.GetFileName(full));
        string removed = Path.Combine(Folder, "_removed");
        lock (WriteLock)
        {
            Directory.CreateDirectory(removed);
            // a _removed that is a link or junction could lead outside the folder: refused
            if ((File.GetAttributes(removed) & FileAttributes.ReparsePoint) != 0) throw new TrustStoreException("TRUST_NOT_FOUND", "_removed");
        string target = Path.Combine(removed, DateTime.Now.ToString("yyyyMMdd_HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "_" + Path.GetFileName(full));
            File.Move(full, target, overwrite: false);
            return target;
        }
    }

    /// <summary>trust_store.use_windows_roots: false unless trust_settings.json says true (also when it is missing or broken).</summary>
    public bool UseWindowsRoots
    {
        get
        {
            try
            {
                return JsonNode.Parse(File.ReadAllText(Path.Combine(Folder, SettingsFile))) is JsonObject o
                    && o["use_windows_roots"] is JsonValue v && v.TryGetValue<bool>(out var on) && on;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException) { return false; }
        }
        set
        {
            lock (WriteLock)
            {
                Directory.CreateDirectory(Folder);
                string target = Path.Combine(Folder, SettingsFile), tmp = target + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(new JsonObject { ["use_windows_roots"] = value }));
                File.Move(tmp, target, overwrite: true);
            }
        }
    }

    /// <summary>trust_store.job: the engine's Trust field.</summary>
    public JsonObject Job() => new()
    {
        ["Roots"] = new JsonArray(Roots().Select(p => (JsonNode?)JsonValue.Create(Convert.ToBase64String(File.ReadAllBytes(p)))).ToArray()),
        ["UseWindowsRoots"] = UseWindowsRoots,
    };

    private static readonly Dictionary<string, (string Zh, string En)> Messages = new(StringComparer.Ordinal)
    {
        ["TRUST_FILE_TYPE"] = ("只能匯入 .cer、.crt、.pem、.der 憑證檔", "Only .cer, .crt, .pem and .der certificate files can be imported"),
        ["TRUST_FILE_TOO_LARGE"] = ("憑證檔超過 256 KB", "The certificate file is larger than 256 KB"),
        ["TRUST_NOT_CERTIFICATE"] = ("這個檔案不是憑證", "This file is not a certificate"),
        ["TRUST_LIMIT"] = ("信任的根憑證最多 100 個", "At most 100 trusted root certificates"),
        ["TRUST_NOT_FOUND"] = ("找不到這個根憑證", "This root certificate was not found"),
    };

    /// <summary>The message for a TrustStoreException code, with the code (and the file name) after it.</summary>
    public static string Message(string code, string detail, string lang)
    {
        string text = Messages.TryGetValue(code, out var m) ? ShellText.Pick(lang, m) : code;
        string tail = string.IsNullOrEmpty(detail) ? code : code + ShellText.Get(lang, "punct.colon") + detail;
        return string.Format(ShellText.Get(lang, "punct.tail"), text, tail);
    }

    /// <summary>S6.59 (M3 A): the (Chinese, English) messages, for the language files.</summary>
    public static IEnumerable<(string Zh, string En)> Phrases() => Messages.Values;
}
