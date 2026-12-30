using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.HomeChat;

namespace DuplexScanPDF.Shell.UI.Update;

/// <summary>S6.83p (spec _handoff/S6_83p_AUTO_UPDATE_SPEC_zh_TW.md, U1-U4 all A, the user 2026-12-26): a newer version found in the
/// version list at the address the person gave: when it was first seen (the delay counts from there) and, once its signature and
/// SHA-256 were right, where the downloaded file is.</summary>
public sealed record UpdateFound(string Version, DateTimeOffset FirstSeen, string File, long Size, string Sha256, string? Downloaded)
{
    /// <summary>The version list's signature (S6.83q: kept, LeafUpdate checks it again before installing).</summary>
    public string? Signature { get; init; }
    /// <summary>S6.83q (Q10 A): this version changes how the data is kept (going back, the older one may not read all of it).</summary>
    public bool DataChange { get; init; }
}

/// <summary>What a check said: a text key and its arguments (shown under the switch).</summary>
public sealed record UpdateSaid(string Key, params string[] Args);

/// <summary>S6.83p: 自動更新. Off until the person turns it on and agrees (U1 A: then, and only then, checking and downloading may go
/// to the network in the background, at most once a day, only to the address they gave, nothing sent but the requests).
/// 立即檢查 works with it off too (they pressed it). Everything goes through <see cref="WebAccess"/> (no proxy, no automatic
/// redirects, no cookies, no address on the local network). S6.83q: installing is <see cref="UpdateInstaller"/> and LeafUpdate.exe.</summary>
public sealed class AutoUpdater
{
    /// <summary>延後 in days; V1.0.1 (U4 A, the user 2026-12-28): 0 is 不延後 (the card comes once it is downloaded), last in the list.</summary>
    public static readonly IReadOnlyList<int> Delays = [5, 15, 30, 0];
    public const int DefaultDelay = 15;
    public const long MaxFile = 2L << 30, MaxList = 64 << 10;
    public static readonly TimeSpan Every = TimeSpan.FromDays(1);
    /// <summary>What is signed: these lines, UTF-8, with ECDSA P-256 and SHA-256 (the signature as r‖s, Base64). S6.83q (Q10 A): v2.</summary>
    public const string SignedHead = DuplexScanPDF.Update.UpdateSignature.Head;
    /// <summary>S6.83q (Q7 A): 再延後 asks again a day later.</summary>
    public static readonly TimeSpan Postponed = TimeSpan.FromDays(1);
    private static readonly Regex VersionText = new(@"^[Vv]?(\d{1,5})\.(\d{1,5})\.(\d{1,5})$", RegexOptions.CultureInvariant);
    private static readonly Regex Hex64 = new("^[0-9a-f]{64}$", RegexOptions.CultureInvariant);

    private readonly string _folder;
    private readonly string _current;
    private readonly Func<WebAccess> _web;
    private readonly Func<DateTimeOffset> _now;
    private readonly string? _publicKey;
    private readonly string _defaultUrl;
    private int _busy;

    /// <param name="folder">update.json and the downloads (the person's local folder, or a test's).</param>
    /// <param name="current">This program's version (V0.10.1).</param>
    /// <param name="web">The guarded web access (tests: one over a fake handler: nothing goes out).</param>
    /// <param name="publicKey">The release key (SubjectPublicKeyInfo, Base64); empty: none yet, nothing is downloaded.</param>
    /// <param name="defaultUrl">V1.0.0 (R9 A): the version list's address until the person types another one.</param>
    public AutoUpdater(string folder, string current, Func<WebAccess> web, Func<DateTimeOffset> now, string? publicKey, string? defaultUrl = null)
    {
        _defaultUrl = defaultUrl is { Length: > 0 } d && WebAccess.Check(d, httpsOnly: true) is not null ? d : "";
        Url = _defaultUrl;
        _folder = folder;
        _current = current;
        _web = web;
        _now = now;
        _publicKey = string.IsNullOrWhiteSpace(publicKey) ? null : publicKey.Trim();
        Load();
    }

    public bool On { get; private set; }
    public bool Agreed { get; private set; }
    public int DelayDays { get; private set; } = DefaultDelay;
    public string Url { get; private set; } = "";
    public DateTimeOffset? LastCheck { get; private set; }
    /// <summary>S6.83q (U5 A): 關閉後安裝 was chosen: LeafUpdate runs when Leaf is next closed.</summary>
    public bool InstallOnClose { get; private set; }
    /// <summary>S6.83q (Q7 A): 再延後 until then.</summary>
    public DateTimeOffset? PostponedUntil { get; private set; }
    /// <summary>S6.83q (spec 6): went back from this version: not offered again by itself (立即安裝 still works).</summary>
    public string? Skipped { get; private set; }
    /// <summary>S6.83q (Q10 A): the version installed that changes how the data is kept (回到上一版 from it says so first).</summary>
    public string? DataChangeVersion { get; private set; }
    /// <summary>V1.0.1 (U3 A): the version whose 「已下載好」 notice was shown (once a version).</summary>
    public string? Announced { get; private set; }
    /// <summary>V1.0.1 (U6 A): the version whose card was shown and not answered (no button pressed).</summary>
    public string? Unanswered { get; private set; }
    /// <summary>V1.0.1 (U6 A): at this start the card of <see cref="Unanswered"/> had been left: it asks 「要先安裝嗎？」 instead, until
    /// something is pressed.</summary>
    public bool AskAtStart { get; private set; }

    public void MarkDataChange(string? version)
    {
        DataChangeVersion = version;
        Keep();
    }
    public UpdateFound? Found { get; private set; }
    public UpdateSaid? Said { get; private set; }
    public bool Busy => _busy != 0;
    public bool HasKey => _publicKey is not null;
    public string Current => _current;
    public string StatePath => Path.Combine(_folder, "update.json");
    public string Downloads => Path.Combine(_folder, "downloads");

    public event Action? Changed;

    /// <summary>V1.0.0 (U8 A): the program's own address (not one the person typed): the list and the package come only from the
    /// release page of Leaf Studio on GitHub, and GitHub's own download hosts it sends them to.</summary>
    public bool Locked => string.Equals(Url, AppInfo.UpdateUrl, StringComparison.OrdinalIgnoreCase);

    /// <summary>U8 A: where the release page sends a download (GitHub's own hosts).</summary>
    public static readonly IReadOnlyList<string> ReleaseHosts = ["objects.githubusercontent.com", "release-assets.githubusercontent.com", "github-releases.githubusercontent.com"];
    public const string ReleasePath = "/hom-line/LeafStudio/releases/", PackagePath = "/hom-line/LeafStudio/releases/download/";

    private static bool Plain(Uri u) => u.IsAbsoluteUri && u.Scheme == Uri.UriSchemeHttps && u.IsDefaultPort && u.UserInfo.Length == 0;

    /// <summary>U8 A: each hop of the list and of the package (the first one and every redirect).</summary>
    public static bool FromRelease(Uri u) => Plain(u) && (u.Host == "github.com" && u.AbsolutePath.StartsWith(ReleasePath, StringComparison.OrdinalIgnoreCase)
        || ReleaseHosts.Contains(u.Host));

    /// <summary>U8 A: the package's address in the list: on the release page itself.</summary>
    public static bool ReleasePackage(string file) => Uri.TryCreate(file, UriKind.Absolute, out var u) && Plain(u) && u.Host == "github.com"
        && u.AbsolutePath.StartsWith(PackagePath, StringComparison.OrdinalIgnoreCase) && u.AbsolutePath.Length > PackagePath.Length;

    /// <summary>V1.0.0 (U2 A): the version being downloaded now (null: none), and how far.</summary>
    public string? Downloading { get; private set; }
    public long DownloadDone { get; private set; }
    public long DownloadTotal { get; private set; }

    /// <summary>The day it is to be installed: found + the delay (U3 A).</summary>
    public DateTimeOffset? InstallOn => Found is { } f ? f.FirstSeen.AddDays(DelayDays) : null;

    /// <summary>S6.83q (U5 A): the card 「新版本 x.y.z 可以安裝了」 is due: downloaded and checked, its day has come, not put off, not
    /// skipped, and 關閉後安裝 not chosen yet.</summary>
    public bool AskInstall => Found is { Downloaded: not null } f && InstallOn is { } on && _now() >= on && !InstallOnClose
        && (PostponedUntil is not { } until || _now() >= until) && !string.Equals(Skipped, f.Version, StringComparison.OrdinalIgnoreCase);

    /// <summary>再延後, V1.0.1 之後再說 and 先不要 (Q7 A: a day).</summary>
    public void Postpone()
    {
        PostponedUntil = _now() + Postponed;
        Answer();
        Keep();
    }

    public void SetInstallOnClose(bool on)
    {
        if (on) Answer();
        if (InstallOnClose == on) { if (on) Keep(); return; }
        InstallOnClose = on;
        Keep();
    }

    /// <summary>V1.0.1 (U3 A): the version downloaded and checked whose notice has not been shown yet (null: none).</summary>
    public string? NewlyReady => Found is { Downloaded: not null } f && !string.Equals(Announced, f.Version, StringComparison.OrdinalIgnoreCase) ? f.Version : null;

    /// <summary>The notice of <paramref name="version"/> was shown.</summary>
    public void MarkAnnounced(string version)
    {
        Announced = version;
        Keep();
    }

    /// <summary>V1.0.1 (U6 A): the card of <paramref name="version"/> is on the screen (nothing pressed yet).</summary>
    public void MarkShown(string version)
    {
        if (string.Equals(Unanswered, version, StringComparison.OrdinalIgnoreCase)) return;
        Unanswered = version;
        Keep();
    }

    /// <summary>A button of the card was pressed (立即更新, 關閉後安裝, 之後再說; 安裝, 先不要): not asked again at the next start.</summary>
    public void Answer()
    {
        if (Unanswered is null && !AskAtStart) return;
        Unanswered = null;
        AskAtStart = false;
        Keep();
    }

    /// <summary>Went back from <paramref name="version"/>: not offered again by itself; nothing is to be installed at closing.</summary>
    public void Skip(string? version)
    {
        Skipped = version;
        InstallOnClose = false;
        Keep();
    }

    /// <summary>The background loop's turn: says when the card is due now (it depends on the clock only).</summary>
    public void Poke()
    {
        if (AskInstall) Changed?.Invoke();
    }

    /// <summary>Where it goes: the host of the address, or null when there is none (or it is not https).</summary>
    public string? Host => WebAccess.Check(Url, httpsOnly: true)?.Host;

    /// <summary>Turned on only after 同意 (once); off at any time.</summary>
    public void SetOn(bool on)
    {
        if (on && !Agreed) throw new InvalidOperationException("自動更新 needs 同意 first");
        if (On == on) return;
        On = on;
        Keep();
    }

    public void Agree()
    {
        Agreed = true;
        On = true;
        Keep();
    }

    public void SetDelay(int days)
    {
        if (!Delays.Contains(days) || DelayDays == days) return;
        DelayDays = days;
        Keep();
    }

    /// <summary>The version list's address: empty, or https. Null when kept; else why not.</summary>
    public string? SetUrl(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length > 0 && WebAccess.Check(text, httpsOnly: true) is null) return "update.problem.url";
        if (text.Length == 0) text = _defaultUrl;          // V1.0.0 (R9 A): emptied, the program's own address again
        if (text == Url) return null;
        Url = text;
        Found = null;          // another list: what was found there no longer counts
        Keep();
        return null;
    }

    /// <summary>The background check is due: on, agreed, an address, and a day since the last one (U1 A).</summary>
    public bool Due => On && Agreed && Host is not null && (LastCheck is not { } last || _now() - last >= Every);

    /// <summary>The background's turn: checks when <see cref="Due"/>, else nothing (no network).</summary>
    public async Task<bool> Tick(CancellationToken cancel = default)
    {
        if (!Due || Busy) return false;
        await Check(cancel);
        return true;
    }

    /// <summary>立即檢查, or the background's: reads the version list; a newer version with a right signature is downloaded and its
    /// SHA-256 and size compared; a wrong one is deleted and why is said.</summary>
    public async Task<UpdateSaid> Check(CancellationToken cancel = default)
    {
        if (Interlocked.Exchange(ref _busy, 1) != 0) return Say(new("update.checking"));
        Changed?.Invoke();
        try { return Say(await CheckNow(cancel)); }
        finally
        {
            _busy = 0;
            Keep();
        }
    }

    private async Task<UpdateSaid> CheckNow(CancellationToken cancel)
    {
        if (Url.Length == 0) return new("update.problem.nourl");
        if (WebAccess.Check(Url, httpsOnly: true) is not { } list) return new("update.problem.url");
        LastCheck = _now();
        Keep();
        using var web = _web();
        bool locked = Locked;
        Func<Uri, bool> hostOk = locked ? FromRelease : u => u.Scheme == Uri.UriSchemeHttps;
        JsonNode? json;
        try { json = await web.Json(list, hostOk, cancel, MaxList); }
        catch (WebProblem p) when (locked && p.Key == "chat.web.host") { return new("update.problem.source", p.Detail); }
        catch (WebProblem p) { return new("update.problem.net", p.Key); }
        if (Read(json, list) is not { } offer) return new("update.problem.list");
        if (locked && !ReleasePackage(offer.File))
        {
            Found = null;
            Clear(null);
            return new("update.problem.source", new Uri(offer.File).Host);
        }
        if (!Newer(offer.Version, _current))
        {
            Found = null;
            Clear(null);
            return new("update.latest", _current);
        }
        var found = Found is { } was && was.Version == offer.Version && was.Sha256 == offer.Sha256
            ? was with { File = offer.File, Size = offer.Size, Signature = offer.Signature, DataChange = offer.DataChange } : offer with { FirstSeen = _now() };
        if (Found is { } before && before.Version != found.Version)
        {
            PostponedUntil = null;          // another version: its own day, asked anew
            InstallOnClose = false;
            Unanswered = null;
            AskAtStart = false;
        }
        if (_publicKey is null)
        {
            Found = found with { Downloaded = null };
            return new("update.problem.nokey", found.Version);
        }
        if (!Signed(offer, _publicKey))
        {
            Found = null;
            Clear(null);
            return new("update.problem.signature", offer.Version);
        }
        if (found.Downloaded is { } had && File.Exists(had) && new FileInfo(had).Length == found.Size)
        {
            Found = found;
            return new("update.found", found.Version);
        }
        Directory.CreateDirectory(Downloads);
        string name = "LeafStudio-" + found.Version.TrimStart('V', 'v') + ".update";
        string final = Path.Combine(Downloads, name), part = final + ".part";
        Clear(null);
        Downloading = found.Version;
        DownloadDone = 0;
        DownloadTotal = found.Size;
        Changed?.Invoke();
        try
        {
            var (bytes, sha) = await web.Download(new Uri(found.File), part, found.Size, total => total is { } t && t != found.Size ? "update.problem.size" : null, new Meter(this, found.Size),
                hostOk, cancel);
            if (bytes != found.Size) return Drop(part, new("update.problem.size", found.Version));
            if (!string.Equals(sha, found.Sha256, StringComparison.Ordinal)) return Drop(part, new("update.problem.sha", found.Version));
            File.Move(part, final, overwrite: true);
        }
        catch (WebProblem p) when (p.Key is "update.problem.size" or "chat.web.toobig" or "chat.web.short") { return Drop(part, new("update.problem.size", found.Version)); }
        catch (WebProblem p) when (locked && p.Key == "chat.web.host") { return Drop(part, new("update.problem.source", p.Detail)); }
        catch (WebProblem p) { return Drop(part, new("update.problem.net", p.Key)); }
        catch (OperationCanceledException) { Drop(part, new("")); throw; }
        finally { Downloading = null; }
        Found = found with { Downloaded = final };
        return new("update.found", found.Version);
    }

    /// <summary>U2 A: how far the download is; says so (Changed) only when the whole percent moves, so the card is not drawn for every piece.</summary>
    private sealed class Meter(AutoUpdater up, long size) : IProgress<(long Done, long? Total)>
    {
        private int _shown = -1;

        public void Report((long Done, long? Total) value)
        {
            long total = value.Total is { } t && t > 0 ? t : size;
            up.DownloadDone = value.Done;
            up.DownloadTotal = total;
            int percent = total > 0 ? (int)Math.Min(100, value.Done * 100 / total) : 0;
            if (Interlocked.Exchange(ref _shown, percent) != percent) up.Changed?.Invoke();
        }
    }

    /// <summary>U2 A: 0-100.</summary>
    public int DownloadPercent => DownloadTotal > 0 ? (int)Math.Min(100, DownloadDone * 100 / DownloadTotal) : 0;

    private UpdateSaid Drop(string part, UpdateSaid said)
    {
        try { File.Delete(part); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        Found = Found is { } f ? f with { Downloaded = null } : null;
        if (said.Key is "update.problem.sha" or "update.problem.size") Found = null;          // a wrong file: not to be trusted, nor its day
        return said;
    }

    /// <summary>Deletes the downloads but <paramref name="keep"/> (older versions, halves).</summary>
    private void Clear(string? keep)
    {
        if (!Directory.Exists(Downloads)) return;
        foreach (string f in Directory.GetFiles(Downloads))
        {
            if (keep is not null && string.Equals(f, keep, StringComparison.OrdinalIgnoreCase)) continue;
            try { File.Delete(f); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private UpdateSaid Say(UpdateSaid said)
    {
        Said = said;
        Changed?.Invoke();
        return said;
    }

    /// <summary>The version list: {"version", "file", "size", "sha256", "signature"} and, S6.83q (Q10 A), "dataChange" (true or left out);
    /// the file's address absolute or next to the list.</summary>
    internal static UpdateFound? Read(JsonNode? json, Uri list)
    {
        try
        {
            if (json is not JsonObject o) return null;
            string version = o["version"]?.GetValue<string>()?.Trim() ?? "", file = o["file"]?.GetValue<string>()?.Trim() ?? "",
                sha = o["sha256"]?.GetValue<string>()?.Trim().ToLowerInvariant() ?? "", signature = o["signature"]?.GetValue<string>()?.Trim() ?? "";
            long size = o["size"]?.GetValue<long>() ?? 0;
            bool dataChange = o["dataChange"]?.GetValue<bool>() == true;
            if (!VersionText.IsMatch(version) || !Hex64.IsMatch(sha) || size <= 0 || size > MaxFile || signature.Length is 0 or > 400 || file.Length is 0 or > 2000) return null;
            if (!Uri.TryCreate(list, file, out var at) || WebAccess.Check(at.AbsoluteUri, httpsOnly: true) is null) return null;
            return new UpdateFound(version, default, at.AbsoluteUri, size, sha, null) { Signature = signature, DataChange = dataChange };
        }
        catch (Exception e) when (e is InvalidOperationException or FormatException or JsonException) { return null; }
    }

    /// <summary>The lines signed for <paramref name="f"/> (S6.83q: <see cref="DuplexScanPDF.Update.UpdateSignature"/>, which LeafUpdate checks too).</summary>
    public static byte[] SignedBytes(string version, string file, long size, string sha256, bool dataChange = false) =>
        DuplexScanPDF.Update.UpdateSignature.Bytes(version, file, size, sha256, dataChange);

    internal static bool Signed(UpdateFound f, string publicKey) =>
        DuplexScanPDF.Update.UpdateSignature.Verify(publicKey, f.Signature, f.Version, f.File, f.Size, f.Sha256, f.DataChange);

    /// <summary>The release key (null: none).</summary>
    public string? PublicKey => _publicKey;

    /// <summary>a newer than b (V0.10.1 against 0.11.0).</summary>
    public static bool Newer(string a, string b) => Parse(a) is { } x && Parse(b) is { } y && x > y;

    private static Version? Parse(string text) =>
        VersionText.Match(text.Trim()) is { Success: true } m ? new Version(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture), int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture)) : null;

    private void Load()
    {
        try
        {
            if (!File.Exists(StatePath) || JsonNode.Parse(File.ReadAllText(StatePath)) is not JsonObject o) return;
            Agreed = o["agreed"]?.GetValue<bool>() == true;
            On = Agreed && o["on"]?.GetValue<bool>() == true;
            int delay = o["delayDays"]?.GetValue<int>() ?? DefaultDelay;
            DelayDays = Delays.Contains(delay) ? delay : DefaultDelay;
            string url = o["url"]?.GetValue<string>() ?? "";
            Url = url.Length == 0 ? _defaultUrl : WebAccess.Check(url, httpsOnly: true) is not null ? url : _defaultUrl;
            InstallOnClose = o["installOnClose"]?.GetValue<bool>() == true;
            Skipped = o["skipped"]?.GetValue<string>();
            DataChangeVersion = o["dataChangeVersion"]?.GetValue<string>();
            Announced = o["announced"]?.GetValue<string>();
            Unanswered = o["unanswered"]?.GetValue<string>();
            if (o["postponedUntil"]?.GetValue<string>() is { } put && DateTimeOffset.TryParse(put, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var p)) PostponedUntil = p;
            if (o["lastCheck"]?.GetValue<string>() is { } last && DateTimeOffset.TryParse(last, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var at)) LastCheck = at;
            if (o["found"] is JsonObject f && f["version"]?.GetValue<string>() is { } v && DateTimeOffset.TryParse(f["firstSeen"]?.GetValue<string>(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var seen))
            {
                string? file = f["downloaded"]?.GetValue<string>();
                if (file is not null && !(File.Exists(file) && Path.GetDirectoryName(Path.GetFullPath(file)) is { } dir && string.Equals(dir, Path.GetFullPath(Downloads), StringComparison.OrdinalIgnoreCase))) file = null;
                Found = new UpdateFound(v, seen, f["file"]?.GetValue<string>() ?? "", f["size"]?.GetValue<long>() ?? 0, f["sha256"]?.GetValue<string>() ?? "", file)
                {
                    Signature = f["signature"]?.GetValue<string>(), DataChange = f["dataChange"]?.GetValue<bool>() == true,
                };
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException) { }
        AskAtStart = Unanswered is { } left && Found is { Downloaded: not null } was && string.Equals(was.Version, left, StringComparison.OrdinalIgnoreCase);
    }

    private void Keep()
    {
        var o = new JsonObject
        {
            ["on"] = On, ["agreed"] = Agreed, ["delayDays"] = DelayDays, ["url"] = Url,
            ["lastCheck"] = LastCheck?.ToString("o", CultureInfo.InvariantCulture),
            ["installOnClose"] = InstallOnClose, ["skipped"] = Skipped, ["dataChangeVersion"] = DataChangeVersion, ["announced"] = Announced, ["unanswered"] = Unanswered, ["postponedUntil"] = PostponedUntil?.ToString("o", CultureInfo.InvariantCulture),
            ["found"] = Found is { } f ? new JsonObject
            {
                ["version"] = f.Version, ["firstSeen"] = f.FirstSeen.ToString("o", CultureInfo.InvariantCulture), ["file"] = f.File, ["size"] = f.Size,
                ["sha256"] = f.Sha256, ["downloaded"] = f.Downloaded, ["signature"] = f.Signature, ["dataChange"] = f.DataChange,
            } : null,
        };
        try
        {
            Directory.CreateDirectory(_folder);
            string temp = StatePath + ".tmp";
            File.WriteAllText(temp, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, StatePath, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Changed?.Invoke();
    }
}
