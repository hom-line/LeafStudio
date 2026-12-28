// S5.1t (T2 A, T5 A, T6 A, T7 A; user 2026-11-28): the Tk answers are frozen in tests\reference (made once by
// tools\freeze_tk_reference.py, with the old program's commit and every file's SHA-256 in MANIFEST.json). The
// ...-match-tk tests read them; the old program is no longer needed for the default run.
//   default                 frozen answers (SHA-256 checked first; a change is a FAIL, never a silent new answer)
//   LEAF_TK_ROOT set        (--only legacy) the answers are made live by the Tk copy, as before S5.1t, and the
//                           checks where the Tk program reads files Leaf wrote run too
//   --freeze-tk <dir>       made live and copied to <dir>\<name> for tools\freeze_tk_reference.py
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace DuplexScanPDF.Shell.Tests;

internal static partial class Program
{
    private static string? _freezeTk;
    private static JsonObject? _tkManifest;
    private static string? _freezeTkReadback;

    /// <summary>--freeze-tk: makes every Shell.Tests Tk answer once with the Tk copy and copies it to
    /// <paramref name="folder"/>\&lt;name&gt; (with &lt;name&gt;.root.txt, the folder it was made in).</summary>
    private static int FreezeTk(string folder)
    {
        if (!TkLive) { Console.Error.WriteLine("--freeze-tk needs LEAF_TK_ROOT (a copy of the Tk repository)"); return 2; }
        _freezeTk = Path.GetFullPath(folder);
        Directory.CreateDirectory(_freezeTk);
        var steps = new (string Name, Action Make)[]
        {
            ("modes", () => Snapshot()), ("s411", () => Ref411()), ("s412", () => Ref412()), ("s413", () => Ref413()),
            ("s413b", () => Ref413b()), ("s414a", () => Ref414a()), ("s414b", () => Ref414b()), ("s415", () => Ref415()),
            ("s48b2", () => TkRef48b2()), ("s51b", () => TkRefS51b()), ("s51c", () => TkRefS51c()),
        };
        foreach (var (name, make) in steps)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            make();
            Console.WriteLine($"FROZE {name} ({sw.Elapsed.TotalSeconds:0.0}s)");
        }
        return 0;
    }

    /// <summary>The Tk copy is there (tools/run_suite.py sets LEAF_TK_ROOT only for --only legacy and the freeze tool).</summary>
    private static bool TkLive =>
        Environment.GetEnvironmentVariable("LEAF_TK_ROOT") is { Length: > 0 } root && File.Exists(Path.Combine(root, "tools", "s41_reference.py"));

    /// <summary>Live Tk readback is retained for an explicit LEAF_TK_ROOT run.</summary>
    private static bool TkLivePart(string what)
    {
        if (TkLive) return true;
        return false;
    }

    /// <summary>S5.2a: values that differ per run (a test folder) and are written as a placeholder in the frozen
    /// readback files: "@@TOKEN@@" for the plain text and "@@TOKEN_J@@" for its JSON-escaped form, as in tests\reference.</summary>
    private static readonly Dictionary<string, string> ReadbackPlaceholders = new(StringComparer.Ordinal);

    private static void ReadbackPlaceholder(string token, string value) => ReadbackPlaceholders[token] = value;

    private static bool ReadbackIsText(string file) => file.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase);

    private static string JsonEscapedPath(string value) => value.Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>Per-run values -> placeholders (the JSON-escaped form first: it contains the plain one's characters).</summary>
    private static string ToPlaceholders(string text)
    {
        foreach (var (token, value) in ReadbackPlaceholders.OrderByDescending(kv => kv.Value.Length))
            text = text.Replace(JsonEscapedPath(value), "@@" + token + "_J@@").Replace(value, "@@" + token + "@@");
        return text;
    }

    private static string FromPlaceholders(string text)
    {
        foreach (var (token, value) in ReadbackPlaceholders)
            text = text.Replace("@@" + token + "_J@@", JsonEscapedPath(value)).Replace("@@" + token + "@@", value);
        return text;
    }

    private static byte[] ReadbackBytes(string file, string path) => ReadbackIsText(file)
        ? new UTF8Encoding(false).GetBytes(ToPlaceholders(File.ReadAllText(path, Encoding.UTF8)))
        : File.ReadAllBytes(path);

    private static void SaveReadback(string name, params (string Name, string Path)[] files)
    {
        if (_freezeTkReadback is null) return;
        string folder = Path.Combine(_freezeTkReadback, name);
        Directory.CreateDirectory(folder);
        foreach (var (file, source) in files) File.WriteAllBytes(Path.Combine(folder, file), ReadbackBytes(file, source));
    }

    /// <summary>A frozen readback text file with this run's values put back for the placeholders.</summary>
    private static string ReadbackText(string name, string file) => FromPlaceholders(File.ReadAllText(ReadbackFile(name, file), Encoding.UTF8));

    private static string ReadbackFile(string name, string file)
    {
        string folder = Path.Combine(TkReferenceRoot(), "readback", name);
        string manifestPath = Path.Combine(TkReferenceRoot(), "readback", "MANIFEST.json");
        var entry = JsonNode.Parse(File.ReadAllText(manifestPath, Encoding.UTF8))?["tests"]?[name]?["files"]?.AsObject()
            ?? throw new InvalidOperationException("readback manifest lacks " + name);
        var disk = Directory.EnumerateFiles(folder).Select(Path.GetFileName).ToHashSet(StringComparer.Ordinal);
        True(disk.SetEquals(entry.Select(kv => kv.Key)), name + " readback file list matches manifest");
        foreach (var (rel, info) in entry)
        {
            byte[] data = File.ReadAllBytes(Path.Combine(folder, rel));
            True(data.Length == (long)info!["size"]! &&
                Convert.ToHexStringLower(SHA256.HashData(data)) == (string)info["sha256"]!,
                name + "/" + rel + " matches manifest");
        }
        True(entry.ContainsKey(file), name + " manifest contains " + file);
        return Path.Combine(folder, file);
    }

    private static void SameReadbackBytes(string name, string file, string actual)
    {
        True(ReadbackBytes(file, actual).AsSpan().SequenceEqual(File.ReadAllBytes(ReadbackFile(name, file))),
            name + " Leaf file matches the frozen bytes: " + file);
    }

    /// <summary>The folder with the Tk answers <paramref name="name"/>: made live by <paramref name="make"/> (Tk copy or
    /// --freeze-tk), else the frozen copy.</summary>
    private static string TkRef(string name, Action<string> make)
    {
        if (_freezeTk is null && !TkLive) return FrozenTk(name);
        string root = NewDir("tk-" + name);
        make(root);
        if (_freezeTk is not null)
        {
            string dst = Path.Combine(_freezeTk, name);
            if (Directory.Exists(dst)) Directory.Delete(dst, true);
            CopyTree(root, dst);
            File.WriteAllText(Path.Combine(_freezeTk, name + ".root.txt"), root, new UTF8Encoding(false));
        }
        return root;
    }

    private static void SetTimes(string path, long mtimeNs, long ctimeNs, bool folder)
    {
        DateTime write = DateTime.UnixEpoch.AddTicks(mtimeNs / 100), created = DateTime.UnixEpoch.AddTicks(ctimeNs / 100);
        if (folder)
        {
            Directory.SetLastWriteTimeUtc(path, write);
            Directory.SetCreationTimeUtc(path, created);
        }
        else
        {
            File.SetLastWriteTimeUtc(path, write);
            File.SetCreationTimeUtc(path, created);
        }
    }

    private static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (string dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), true);
    }

    private static string TkReferenceRoot() => Path.Combine(_repo, "tests", "reference");

    private static JsonObject TkManifest() =>
        _tkManifest ??= JsonNode.Parse(File.ReadAllText(Path.Combine(TkReferenceRoot(), "MANIFEST.json"), Encoding.UTF8))!.AsObject();

    /// <summary>Checks the frozen folder against MANIFEST.json (no file missing, changed or added), copies it to a
    /// fresh folder and puts that folder's path where the freeze tool wrote placeholders.</summary>
    private static string FrozenTk(string name)
    {
        var entry = TkManifest()["references"]?[name]?.AsObject()
            ?? throw new InvalidOperationException("tests/reference/MANIFEST.json has no frozen Tk answers named " + name);
        string src = Path.Combine(TkReferenceRoot(), name);
        var files = entry["files"]!.AsObject();
        var problems = new List<string>();
        var onDisk = Directory.Exists(src)
            ? Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(src, f).Replace('\\', '/')).ToHashSet()
            : [];
        foreach (var (rel, info) in files)
        {
            string path = Path.Combine(src, rel);
            if (!onDisk.Remove(rel)) { problems.Add("missing " + rel); continue; }
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length != (long)info!["size"]! || Convert.ToHexStringLower(SHA256.HashData(bytes)) != (string)info["sha256"]!)
                problems.Add("changed " + rel);
        }
        problems.AddRange(onDisk.Select(rel => "added " + rel));
        if (problems.Count > 0)
            throw new InvalidOperationException($"frozen Tk answers {name} differ from MANIFEST.json: " + string.Join(", ", problems.Take(5)));

        string root = NewDir("frozen-" + name);
        foreach (var dir in entry["dirs"]?.AsArray() ?? new JsonArray()) Directory.CreateDirectory(Path.Combine(root, (string)dir!));
        var places = new (string Mark, string Value)[]
        {
            ("@@REF_J@@", root.Replace("\\", "\\\\")), ("@@REF_F@@", root.Replace('\\', '/')), ("@@REF@@", root),
            ("@@REPO_J@@", _repo.Replace("\\", "\\\\")), ("@@REPO_F@@", _repo.Replace('\\', '/')), ("@@REPO@@", _repo),
        };
        foreach (var (rel, info) in files)
        {
            string from = Path.Combine(src, rel), to = Path.Combine(root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if ((bool?)info!["placeholders"] == true)
            {
                byte[] bytes = File.ReadAllBytes(from);
                string text = Encoding.UTF8.GetString(bytes);
                foreach (var (mark, value) in places) text = text.Replace(mark, value, StringComparison.Ordinal);
                bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
                File.WriteAllText(to, bom ? text.TrimStart('﻿') : text, new UTF8Encoding(bom));
            }
            else File.Copy(from, to);
        }
        // the Tk answers record file times (S4.13 history "created", S4.15 settings "updated"): put them back
        foreach (var (rel, info) in files)
            if (info!["mtime_ns"] is { } m)
                SetTimes(Path.Combine(root, rel), (long)m, (long)info["ctime_ns"]!, false);
        if (entry["dir_times"] is JsonObject dirTimes)
            foreach (var (rel, pair) in dirTimes.OrderByDescending(kv => kv.Key.Length))
                SetTimes(rel.Length == 0 ? root : Path.Combine(root, rel), (long)pair![0]!, (long)pair[1]!, true);
        return root;
    }
    /// <summary>Same JSON shape: the same keys in every object (order free) and the same kind of value at each place;
    /// arrays are compared item by item up to the shorter one (values themselves may differ).</summary>
    private static void SameShape411(JsonNode? expected, JsonNode? actual, string what)
    {
        switch (expected)
        {
            case JsonObject e:
                var a = actual as JsonObject ?? throw new InvalidOperationException($"Expected: {what} is an object");
                Eq(string.Join(",", e.Select(kv => kv.Key).Order(StringComparer.Ordinal)),
                   string.Join(",", a.Select(kv => kv.Key).Order(StringComparer.Ordinal)), what + ": keys");
                foreach (var (key, value) in e) SameShape411(value, a[key], what + "." + key);
                break;
            case JsonArray e:
                var list = actual as JsonArray ?? throw new InvalidOperationException($"Expected: {what} is an array");
                for (int i = 0; i < Math.Min(e.Count, list.Count); i++) SameShape411(e[i], list[i], $"{what}[{i}]");
                break;
            case null:
                break;
            default:
                Eq(expected.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False ? "bool" : expected.GetValueKind().ToString(),
                   actual is null ? "null" : actual.GetValueKind() is System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False ? "bool" : actual.GetValueKind().ToString(),
                   what + ": kind of value");
                break;
        }
    }
}
