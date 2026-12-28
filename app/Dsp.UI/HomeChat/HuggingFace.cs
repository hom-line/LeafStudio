using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DuplexScanPDF.Shell.UI.HomeChat;

public sealed record HfModel(string Repo, long Downloads, long Likes, string License);

/// <summary>A .gguf file of a model: its path in the repository, size, SHA-256 (from Hugging Face's LFS pointer), where to download it.</summary>
public sealed record HfFile(string Name, string Path, long Size, string? Sha256, Uri Url);

/// <summary>S6.48 (N5 A): GGUF models on Hugging Face. Only huggingface.co and hf.co (and their subdomains, where the files are served from)
/// are connected to; nothing is added to the model list by itself.</summary>
public static partial class HuggingFace
{
    public const int MaxModels = 20, MaxFiles = 200;

    public static bool HostOk(Uri url)
    {
        string h = url.Host.ToLowerInvariant();
        return url.Scheme == Uri.UriSchemeHttps && (h is "huggingface.co" or "hf.co" || h.EndsWith(".huggingface.co", StringComparison.Ordinal) || h.EndsWith(".hf.co", StringComparison.Ordinal));
    }

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,95}/[A-Za-z0-9][A-Za-z0-9._-]{0,95}$")]
    private static partial Regex Repo();

    [GeneratedRegex("^[0-9a-f]{64}$")]
    private static partial Regex Sha();

    public static bool IsRepo(string repo) => Repo().IsMatch(repo) && !repo.Contains("..", StringComparison.Ordinal);

    /// <summary>S6.78 (H3 A): a model's address pasted in the search box (<c>https://huggingface.co/owner/model</c>, also with
    /// <c>/tree/…</c>, <c>/blob/…</c> or <c>?…</c> after it) → "owner/model". Only https and huggingface.co; null for anything else
    /// (datasets, spaces, other sites, a search word).</summary>
    public static string? RepoOf(string text)
    {
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttps || !url.IsDefaultPort) return null;
        if (!url.Host.Equals("huggingface.co", StringComparison.OrdinalIgnoreCase) || url.UserInfo.Length > 0) return null;
        // codex678 #8, copilot678 #2: owner/model, or owner/model/<a model page>/...; no empty part, no site page
        string path = url.AbsolutePath.EndsWith('/') ? url.AbsolutePath[..^1] : url.AbsolutePath;
        var parts = path.Split('/')[1..];
        if (parts.Length < 2 || parts.Any(p => p.Length == 0) || NotOwners.Contains(parts[0])) return null;
        if (parts.Length > 2 && !ModelPages.Contains(parts[2])) return null;
        string repo = parts[0] + "/" + parts[1];
        return IsRepo(repo) ? repo : null;
    }

    private static readonly HashSet<string> NotOwners = new(StringComparer.OrdinalIgnoreCase)
    {
        "datasets", "spaces", "api", "models", "docs", "collections", "papers", "settings", "blog", "pricing", "login", "join", "organizations",
        "new", "new-dataset", "new-space", "search", "tasks", "learn", "chat", "posts", "enterprise", "inference-endpoints", "notifications", "billing", "oauth",
    };

    private static readonly HashSet<string> ModelPages = new(StringComparer.Ordinal) { "tree", "blob", "resolve", "commits", "commit", "discussions", "files" };

    /// <summary>S6.78 (codex678 #2): what is typed in the search box looks like an address (so it is never sent as a search word).</summary>
    public static bool LooksLikeAddress(string text) =>
        text.Contains("://", StringComparison.Ordinal) || text.StartsWith("www.", StringComparison.OrdinalIgnoreCase) || text.StartsWith("huggingface.co", StringComparison.OrdinalIgnoreCase);

    /// <summary>The longest search word sent (the box takes more, for an address).</summary>
    public const int MaxQuery = 100;

    public static Uri SearchUrl(string query) =>
        new("https://huggingface.co/api/models?search=" + Uri.EscapeDataString(query.Trim()) + "&filter=gguf&sort=downloads&direction=-1&limit=" + MaxModels);

    public static Uri TreeUrl(string repo) => new("https://huggingface.co/api/models/" + repo + "/tree/main?recursive=true");

    public static IReadOnlyList<HfModel> Models(JsonNode? answer) =>
        [.. (answer as JsonArray ?? []).OfType<JsonObject>().Select(o =>
        {
            string repo = Str(o["id"]) ?? Str(o["modelId"]) ?? "";
            string license = (o["tags"] as JsonArray ?? []).Select(Str).FirstOrDefault(t => t?.StartsWith("license:", StringComparison.Ordinal) == true)?["license:".Length..] ?? "";
            return new HfModel(repo, Num(o["downloads"]), Num(o["likes"]), license.Length > 40 ? license[..40] : license);
        }).Where(m => IsRepo(m.Repo)).Take(MaxModels)];

    public static IReadOnlyList<HfFile> Files(string repo, JsonNode? answer) =>
        [.. (answer as JsonArray ?? []).OfType<JsonObject>().Where(o => Str(o["type"]) == "file").Select(o =>
        {
            string path = Str(o["path"]) ?? "";
            var lfs = o["lfs"] as JsonObject;
            string? sha = Str(lfs?["oid"]) is { } oid && Sha().IsMatch(oid) ? oid : null;
            long size = lfs is not null ? Num(lfs["size"]) : Num(o["size"]);
            return (path, sha, size);
        }).Where(f => f.path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) && f.path.Length <= 400 && !f.path.Split('/').Any(p => p is "" or "." or ".."))
        .Take(MaxFiles)
        .Select(f => new HfFile(f.path.Split('/')[^1], f.path, f.size, f.sha,
            new Uri("https://huggingface.co/" + repo + "/resolve/main/" + string.Join('/', f.path.Split('/').Select(Uri.EscapeDataString)))))];

    public static async Task<IReadOnlyList<HfModel>> Search(WebAccess web, string query, CancellationToken cancel) =>
        Models(await web.Json(SearchUrl(query), HostOk, cancel).ConfigureAwait(false));

    public static async Task<IReadOnlyList<HfFile>> List(WebAccess web, string repo, CancellationToken cancel) =>
        IsRepo(repo) ? Files(repo, await web.Json(TreeUrl(repo), HostOk, cancel).ConfigureAwait(false)) : [];

    private static string? Str(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? (string?)v : null;

    private static long Num(JsonNode? n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue(out long l) && l >= 0 ? l : 0;
}
