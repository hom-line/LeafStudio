using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83i (I3, I4 A, the user 2026-12-25): every test has a category (LeafStudio-筆記, -聊天, -PDF, …) from
/// tests/categories.json. The report groups by them (results_by_category.txt), --category runs one, and each test's
/// temporary folders are named after it (LeafStudio-test-&lt;category&gt;-…).</summary>
internal static partial class Program
{
    private static Dictionary<string, string> _categories = [];
    private static string? _onlyCategory;
    private static string _currentSlug = "shell";

    /// <summary>The folder-name form of each category (folder names stay ASCII: some tools here do not like others).</summary>
    private static readonly Dictionary<string, string> CategorySlugs = new()
    {
        ["筆記"] = "notes", ["聊天"] = "chat", ["PDF"] = "pdf", ["影像"] = "imaging", ["檔案總管"] = "explorer",
        ["工作台"] = "workbench", ["專案"] = "projects", ["AI"] = "ai", ["設定"] = "settings", ["外框"] = "shell",
    };

    private static void LoadCategories(string? only)
    {
        string path = Path.Combine(_repo, "tests", "categories.json");
        if (File.Exists(path))
            _categories = JsonNode.Parse(File.ReadAllText(path))!["tests"]!.AsObject()
                .ToDictionary(kv => kv.Key, kv => (string)kv.Value!, StringComparer.Ordinal);
        _onlyCategory = only is null ? null : only.StartsWith("LeafStudio-", StringComparison.Ordinal) ? only["LeafStudio-".Length..] : only;
    }

    private static string CategoryOf(string test) => _categories.TryGetValue(test, out var c) ? c : "";

    /// <summary>Whether --category leaves <paramref name="test"/> out.</summary>
    private static bool OutOfCategory(string test) => _onlyCategory is not null && CategoryOf(test) != _onlyCategory;

    private static readonly List<string> Uncategorized = [];

    private static void EnterCategory(string test)
    {
        if (CategoryOf(test).Length == 0) Uncategorized.Add(test);          // a name made in code (T799 says so)
        _currentSlug = CategorySlugs.TryGetValue(CategoryOf(test), out var slug) ? slug : "shell";
    }

    private static void WriteCategoryResults(string evidence)
    {
        var lines = new List<string>();
        foreach (var group in Results.GroupBy(r => CategoryOf(r.Name)).OrderBy(g => Array.IndexOf(CategorySlugs.Keys.ToArray(), g.Key)))
        {
            int failed = group.Count(r => r.Result != "PASS");
            lines.Add($"LeafStudio-{(group.Key.Length > 0 ? group.Key : "未分類")}\t{group.Count() - failed} passed\t{failed} failed");
        }
        lines.Add("");
        lines.AddRange(Results.Select(r => $"LeafStudio-{CategoryOf(r.Name)}\t{r.Result}\t{r.Name}"));
        File.WriteAllLines(Path.Combine(evidence, "results_by_category.txt"), lines);
    }

    /// <summary>T799 (S6.83i, I3 A): every test this program runs has one of the ten categories in tests/categories.json, and
    /// the file names no test that is gone. A new test without one fails here (tools/make_test_categories.py adds it).</summary>
    private static void T799EveryTestHasACategory()
    {
        string program = File.ReadAllText(Path.Combine(_repo, "app", "Shell.Tests", "Program.cs"));
        var names = Regex.Matches(program, "Run\\(\"([^\"]+)\"").Select(m => m.Groups[1].Value).ToList();
        // names made in code: Run(T141Name, ...) and the constant elsewhere
        foreach (Match run in Regex.Matches(program, "Run\\((T\\d+Name),"))
            foreach (var source in Directory.EnumerateFiles(Path.Combine(_repo, "app", "Shell.Tests"), "*.cs"))
                if (Regex.Match(File.ReadAllText(source), run.Groups[1].Value + "\\s*=\\s*\"([^\"]+)\"") is { Success: true } c) names.Add(c.Groups[1].Value);
        names = names.Distinct().ToList();
        True(names.Count > 700, "the tests are found: " + names.Count);
        var missing = names.Where(n => CategoryOf(n).Length == 0).ToList();
        True(missing.Count == 0, "tests without a category: " + string.Join(", ", missing.Take(10)));
        var wrong = names.Where(n => CategoryOf(n).Length > 0 && !CategorySlugs.ContainsKey(CategoryOf(n))).ToList();
        True(wrong.Count == 0, "unknown categories: " + string.Join(", ", wrong.Take(10).Select(n => n + "=" + CategoryOf(n))));
        True(Uncategorized.Count == 0, "tests run so far without a category: " + string.Join(", ", Uncategorized));
        var gone = _categories.Keys.Except(names).ToList();
        True(gone.Count == 0, "categories.json names tests that are gone: " + string.Join(", ", gone.Take(10)));
        foreach (var slug in CategorySlugs.Keys)
            True(names.Any(n => CategoryOf(n) == slug), "a test in LeafStudio-" + slug);
        var file = JsonNode.Parse(File.ReadAllText(Path.Combine(_repo, "tests", "categories.json")))!;
        Eq(string.Join(",", CategorySlugs.Keys.Select(k => "LeafStudio-" + k)), string.Join(",", file["categories"]!.AsArray().Select(c => (string)c!)), "the ten categories");
        // the temporary folders of this test are named after its category
        string dir = NewDir("t799");
        True(Path.GetFileName(dir).StartsWith("LeafStudio-test-shell-t799-", StringComparison.Ordinal), "temporary folder name: " + dir);
    }
}
