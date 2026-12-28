using System.Text.Json;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.65: the models whose SHA-256 was read in full (model-check.json in the chat folder): a model is not read again while its place,
/// size and time stay. One entry a model, so that changing between two models does not read gigabytes each time.</summary>
internal static class ModelChecks
{
    public const string File = "model-check.json";
    private const int MaxKept = 12, MaxBytes = 64 * 1024;
    private static readonly object Gate = new();

    /// <summary><see cref="Path"/>: empty in a file of before S6.65.</summary>
    private sealed record Seen(string Sha256, long Size, long Written, string Path);

    private static List<Seen> Read(string cache)
    {
        try
        {
            var info = new FileInfo(Path.Combine(cache, File));
            if (!info.Exists || info.Length > MaxBytes) return [];
            if (JsonNode.Parse(System.IO.File.ReadAllText(info.FullName)) is not JsonObject o) return [];
            // before S6.65 the file held one model by itself
            var all = o["models"] is JsonArray a ? a.OfType<JsonObject>() : [o];
            return [.. all.Select(m => new Seen((string?)m["sha256"] ?? "", (long?)m["size"] ?? 0, (long?)m["written"] ?? 0, (string?)m["path"] ?? "")).Take(MaxKept)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException or ArgumentException) { return []; }
    }

    public static bool Has(string cache, string sha256, FileInfo model)
    {
        lock (Gate)
            return Read(cache).Any(s => string.Equals(s.Sha256, sha256, StringComparison.OrdinalIgnoreCase) && s.Size == model.Length && s.Written == model.LastWriteTimeUtc.Ticks
                && (s.Path.Length == 0 || string.Equals(s.Path, model.FullName, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>Only after a full hash; written whole, through a temporary file.</summary>
    public static void Keep(string cache, string sha256, FileInfo model)
    {
        string target = Path.Combine(cache, File), temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        lock (Gate)
        {
            try
            {
                var now = new Seen(sha256.ToLowerInvariant(), model.Length, model.LastWriteTimeUtc.Ticks, model.FullName);
                var all = Read(cache).Where(s => s != now && !string.Equals(s.Path, now.Path, StringComparison.OrdinalIgnoreCase) && s.Sha256 is { Length: 64 }).Prepend(now).Take(MaxKept);
                Directory.CreateDirectory(cache);
                System.IO.File.WriteAllText(temp, new JsonObject
                {
                    ["models"] = new JsonArray([.. all.Select(s => (JsonNode)new JsonObject { ["sha256"] = s.Sha256, ["size"] = s.Size, ["written"] = s.Written, ["path"] = s.Path })]),
                }.ToJsonString());
                System.IO.File.Move(temp, target, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            finally
            {
                try { System.IO.File.Delete(temp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
