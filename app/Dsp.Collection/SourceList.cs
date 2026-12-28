using System.Text.RegularExpressions;
using DuplexScanPDF.Notes.Engine;

namespace DuplexScanPDF.Collection;

public static partial class SourceList
{
    public static IReadOnlyList<string> ListSupportedFiles(string target, string prefix = "")
    {
        if (File.Exists(target))
        {
            string ext = Path.GetExtension(target).ToLowerInvariant();
            return SupportedInputs.Contains(ext) ? [Path.GetFullPath(target)] : [];
        }

        if (!Directory.Exists(target))
        {
            return [];
        }

        var files = new List<string>();
        foreach (var file in Directory.EnumerateFiles(target, "*", SearchOption.TopDirectoryOnly))
        {
            string ext = Path.GetExtension(file).ToLowerInvariant();
            if (!SupportedInputs.Contains(ext)) continue;

            if (prefix.Length > 0)
            {
                string stem = Path.GetFileNameWithoutExtension(file);
                if (!stem.StartsWith(prefix, StringComparison.Ordinal)) continue;
            }

            files.Add(Path.GetFullPath(file));
        }

        files.Sort(NaturalComparer.Instance);
        return files;
    }

    public static IReadOnlyList<PageItem> ExpandSources(IReadOnlyList<string> files, IPdfEngine engine, string origin = "main")
    {
        var pages = new List<PageItem>();
        foreach (var path in files)
        {
            string full = Path.GetFullPath(path);
            string ext = Path.GetExtension(full).ToLowerInvariant();
            string name = Path.GetFileName(full);

            if (ext == ".pdf")
            {
                var facts = engine.Inspect(full);
                if (facts.NeedsPassword)
                {
                    throw new CollectionException("ENCRYPTED_NEEDS_PASSWORD", name);
                }

                for (int i = 0; i < facts.Pages; i++)
                {
                    pages.Add(new PageItem(
                        Uid: Guid.NewGuid().ToString("N"),
                        Kind: "pdf",
                        Path: full,
                        PdfPage: i,
                        Label: $"{name} - 第 {i + 1} 頁",
                        Origin: origin));
                }
            }
            else
            {
                pages.Add(new PageItem(
                    Uid: Guid.NewGuid().ToString("N"),
                    Kind: "image",
                    Path: full,
                    PdfPage: 0,
                    Label: name,
                    Origin: origin));
            }
        }
        return pages;
    }

    public static IReadOnlyList<T> DuplexReorder<T>(IReadOnlyList<T> items, bool allowOdd)
    {
        int total = items.Count;
        if (total == 0) return [];
        if (total % 2 != 0 && !allowOdd)
        {
            throw new CollectionException("ODD_PAGES");
        }

        int frontCount = (total % 2 == 0) ? total / 2 : (total + 1) / 2;
        var front = items.Take(frontCount).ToList();
        var back = items.Skip(frontCount).Reverse().ToList();

        var result = new List<T>(total);
        for (int i = 0; i < front.Count; i++)
        {
            result.Add(front[i]);
            if (i < back.Count)
            {
                result.Add(back[i]);
            }
        }
        return result;
    }

    public static string SanitizeFileName(string name)
    {
        const string invalid = "<>:\"/\\|?*";
        var chars = name.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (invalid.IndexOf(chars[i]) >= 0)
            {
                chars[i] = '_';
            }
        }
        return new string(chars).Trim().TrimEnd('.');
    }

    public static string FreeOutputName(string path)
    {
        string full = Path.GetFullPath(path);
        if (!File.Exists(full)) return full;

        string dir = Path.GetDirectoryName(full) ?? "";
        string stem = Path.GetFileNameWithoutExtension(full);
        string ext = Path.GetExtension(full);

        for (int n = 1; n < 10000; n++)
        {
            string cand = Path.Combine(dir, $"{stem} ({n}){ext}");
            if (!File.Exists(cand)) return cand;
        }

        throw new IOException("找不到可用的輸出檔名：" + path);
    }
}

internal sealed class NaturalComparer : IComparer<string>
{
    public static readonly NaturalComparer Instance = new();

    public int Compare(string? x, string? y)
    {
        if (ReferenceEquals(x, y)) return 0;
        if (x is null) return -1;
        if (y is null) return 1;

        string nameX = Path.GetFileName(x).ToLowerInvariant();
        string nameY = Path.GetFileName(y).ToLowerInvariant();

        var partsX = Regex.Split(nameX, @"(\d+)");
        var partsY = Regex.Split(nameY, @"(\d+)");

        int len = Math.Min(partsX.Length, partsY.Length);
        for (int i = 0; i < len; i++)
        {
            string px = partsX[i];
            string py = partsY[i];

            bool isNumX = px.Length > 0 && px.All(char.IsAsciiDigit);
            bool isNumY = py.Length > 0 && py.All(char.IsAsciiDigit);

            if (isNumX && isNumY)
            {
                if (System.Numerics.BigInteger.TryParse(px, out var bx) &&
                    System.Numerics.BigInteger.TryParse(py, out var by))
                {
                    int cmp = bx.CompareTo(by);
                    if (cmp != 0) return cmp;
                }
            }
            else
            {
                int cmp = string.Compare(px, py, StringComparison.Ordinal);
                if (cmp != 0) return cmp;
            }
        }

        return partsX.Length.CompareTo(partsY.Length);
    }
}
