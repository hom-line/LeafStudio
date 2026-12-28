using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.65: one model of the list: what it is called, its file, where it comes from, its size and SHA-256. <see cref="BuiltIn"/>: in the
/// program itself; otherwise it came with 更新清單 ("額外"), and runs as a model the person added.</summary>
public sealed record CatalogModel(string Id, string DisplayName, string Version, string Quantization, string Filename, Uri? DownloadUrl, long SizeBytes,
    string Sha256, int RecommendedRamGb, IReadOnlyList<string> Capabilities, bool IsRecommended, string BadgeText, string Notes, bool BuiltIn);

/// <summary>What a models.json holds: <see cref="Updated"/> as written in it, <see cref="Skipped"/> the entries that were not right.</summary>
public sealed record ModelList(IReadOnlyList<CatalogModel> Models, string Updated, int Skipped);

/// <summary>S6.65 (spec _handoff/S6_65_MODEL_DOWNLOAD_SPEC_zh_TW.md 4.1, H3 A): the models Leaf Studio knows. The list in the program (models.json,
/// embedded) is the one that is trusted; a newer list is read only when the person presses 更新清單, can only add models, and only ones on
/// huggingface.co.</summary>
public static partial class ModelCatalog
{
    public const int Schema = 1, MaxModels = 50, MaxBytes = 64 * 1024;
    public const long MaxSize = 20L << 30;

    /// <summary>The newer list's address (H3 A).</summary>
    public static readonly Uri RemoteUrl = new("https://huggingface.co/YuYu2247/Leaf-S1-2B/resolve/main/models.json");

    /// <summary>The list in the program.</summary>
    public static readonly ModelList BuiltIn = ReadBuiltIn();

    private static ModelList ReadBuiltIn()
    {
        using var stream = typeof(ModelCatalog).Assembly.GetManifestResourceStream("Leaf.models.json") ?? throw new InvalidOperationException("models.json");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var list = Parse(JsonNode.Parse(reader.ReadToEnd()), builtIn: true);
        return list is { Skipped: 0, Models.Count: > 0 } ? list : throw new InvalidOperationException("models.json");
    }

    [GeneratedRegex(@"^[a-z0-9][a-z0-9._-]{0,63}\z")]
    private static partial Regex IdOk();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,119}\.gguf\z")]
    private static partial Regex FileOk();

    [GeneratedRegex(@"^[0-9a-fA-F]{64}\z")]
    private static partial Regex ShaOk();

    [GeneratedRegex(@"^[a-z][a-z_]{0,31}\z")]
    private static partial Regex WordOk();

    /// <summary>A models.json; null when it is not one this program knows. An entry that is not right is left out and counted.</summary>
    public static ModelList? Parse(JsonNode? json, bool builtIn)
    {
        if (json is not JsonObject o || Num(o["schema"]) != Schema || o["models"] is not JsonArray all || all.Count > MaxModels) return null;
        var models = new List<CatalogModel>();
        int skipped = 0;
        foreach (var node in all)
        {
            // an entry of the program's own list stays the program's: nothing of it is taken from elsewhere
            if (!builtIn && node is JsonObject own && BuiltIn.Models.Any(m => Same(m.Id, Str(own["id"])) || Same(m.Filename, Str(own["filename"])))) continue;
            if (Model(node as JsonObject, builtIn) is { } model && !models.Any(m => Same(m.Id, model.Id) || Same(m.Filename, model.Filename))) models.Add(model);
            else skipped++;
        }
        return new ModelList(models, Plain(Str(o["updated"]), 20), skipped);
    }

    private static CatalogModel? Model(JsonObject? o, bool builtIn)
    {
        if (o is null || Str(o["id"]) is not { } id || !IdOk().IsMatch(id)) return null;
        // a plain file name: no folder, no "..", no device name
        if (Str(o["filename"]) is not { } file || !FileOk().IsMatch(file) || file.Contains("..", StringComparison.Ordinal) || !ChatPrefs.LocalPath(@"C:\" + file)) return null;
        long size = Num(o["sizeBytes"]);
        if (size is <= 0 or > MaxSize) return null;
        if (Str(o["sha256"]) is not { } sha || !ShaOk().IsMatch(sha)) return null;
        Uri? url = null;
        if (Str(o["downloadUrl"]) is { } address)
        {
            url = WebAccess.Check(address, httpsOnly: true);
            if (url is null || url.Host != "huggingface.co" || !url.IsDefaultPort || url.Query.Length > 0 || url.Fragment.Length > 0) return null;
        }
        else if (!builtIn) return null;
        string name = Plain(Str(o["displayName"]), 60);
        if (name.Length == 0) return null;
        var words = (o["capabilities"] as JsonArray ?? []).Select(Str).OfType<string>().Where(w => WordOk().IsMatch(w)).Distinct().Take(10).ToList();
        return new CatalogModel(id, name, Plain(Str(o["version"]), 20), Plain(Str(o["quantization"]), 20), file, url, size, sha.ToLowerInvariant(),
            (int)Math.Clamp(Num(o["recommendedRamGb"]), 0, 1024), words, builtIn && o["isRecommended"] is JsonValue v && v.GetValueKind() == JsonValueKind.True,
            Plain(Str(o["badgeText"]), 20), Plain(Str(o["notes"]), 200), builtIn);
    }

    private static bool Same(string a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string? Str(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? (string?)v : null;

    private static long Num(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue(out long l) ? l : 0;

    /// <summary>Words to show: one line, no control or direction characters, at most <paramref name="max"/>.</summary>
    private static string Plain(string? text, int max)
    {
        var b = new StringBuilder();
        foreach (var r in (text ?? "").EnumerateRunes())
        {
            if (b.Length + r.Utf16SequenceLength > max) break;
            if (Rune.GetUnicodeCategory(r) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
                or UnicodeCategory.PrivateUse or UnicodeCategory.Surrogate) continue;
            b.Append(r.ToString());
        }
        return b.ToString().Trim();
    }

    // ---------------------------------------------------------------- the list that came with 更新清單

    private static string PathIn(string chat) => Path.Combine(chat, "models.json");

    /// <summary>The list read last time (checked again), or null.</summary>
    public static ModelList? Kept(string? chat)
    {
        if (chat is null) return null;
        try
        {
            var info = new FileInfo(PathIn(chat));
            if (!info.Exists || info.Length > MaxBytes || !ChatModels.Plain(info)) return null;
            return Parse(JsonNode.Parse(File.ReadAllText(info.FullName)), builtIn: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException) { return null; }
    }

    /// <summary>Reads the newer list (the person pressed 更新清單) and keeps it. Nothing there yet (401, 403, 404): "chat.official.nolist".</summary>
    public static async Task<ModelList> Refresh(WebAccess web, string? chat, CancellationToken cancel)
    {
        JsonNode? json;
        try { json = await web.Json(RemoteUrl, HuggingFace.HostOk, cancel, MaxBytes, official: true).ConfigureAwait(false); }
        catch (WebProblem p) when (p is { Key: "chat.web.http", Detail: "401" or "403" or "404" }) { throw new WebProblem("chat.official.nolist"); }
        if (Parse(json, builtIn: false) is not { } list) throw new WebProblem("chat.official.badlist");
        if (chat is not null)
        {
            string target = PathIn(chat), temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(chat);
                await File.WriteAllTextAsync(temp, json!.ToJsonString(), new UTF8Encoding(false), cancel).ConfigureAwait(false);
                if (new FileInfo(target) is { Exists: true } old && !ChatModels.Plain(old)) return list;
                cancel.ThrowIfCancellationRequested();
                File.Move(temp, target, overwrite: true);
            }
            // not kept: it is still shown now
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            finally
            {
                try { File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
        return list;
    }

    /// <summary>The program's models, then the others.</summary>
    public static IReadOnlyList<CatalogModel> All(ModelList? more) => more is null ? BuiltIn.Models : [.. BuiltIn.Models, .. more.Models];
}
