// From Leaf Stem v5.4.0 (3cade0c), S6.60.
using System.Text;
using System.Text.Json;
using LeafStem.Core.Models;

namespace LeafStem.Engine.Python;

/// <summary>
/// Millisecond-speed pure-file offline package reader for Python virtual environments and Conda environments.
/// Parses Lib\site-packages\*.dist-info\METADATA and conda-meta\*.json with zero subprocess execution.
/// </summary>
public static class PythonSitePackagesReader
{
    public static IReadOnlyList<PythonPackageInfo> ReadInstalledPackages(PythonEnvironmentInfo? env)
    {
        if (env is null || string.IsNullOrWhiteSpace(env.RootDirectory) || !Directory.Exists(env.RootDirectory))
        {
            return Array.Empty<PythonPackageInfo>();
        }

        return ReadInstalledPackagesFromRoot(env.RootDirectory);
    }

    public static IReadOnlyList<PythonPackageInfo> ReadInstalledPackagesFromRoot(string envRoot)
    {
        if (string.IsNullOrWhiteSpace(envRoot) || !Directory.Exists(envRoot))
        {
            return Array.Empty<PythonPackageInfo>();
        }

        var byName = new Dictionary<string, PythonPackageInfo>(StringComparer.OrdinalIgnoreCase);

        // 1. Scan Lib\site-packages\*.dist-info\METADATA (Windows) & lib/python*/site-packages (Unix)
        var sitePackageDirs = new List<string>();
        string winSite = Path.Combine(envRoot, "Lib", "site-packages");
        if (Directory.Exists(winSite)) sitePackageDirs.Add(winSite);

        string unixLib = Path.Combine(envRoot, "lib");
        if (Directory.Exists(unixLib))
        {
            try
            {
                foreach (string pyLib in Directory.EnumerateDirectories(unixLib, "python*"))
                {
                    string sp = Path.Combine(pyLib, "site-packages");
                    if (Directory.Exists(sp)) sitePackageDirs.Add(sp);
                }
            }
            catch { }
        }

        foreach (string spDir in sitePackageDirs)
        {
            try
            {
                foreach (string distInfoDir in Directory.EnumerateDirectories(spDir, "*.dist-info", SearchOption.TopDirectoryOnly))
                {
                    string metaFile = Path.Combine(distInfoDir, "METADATA");
                    var pkg = ParseDistInfoMetadata(metaFile, spDir);
                    if (pkg is not null)
                    {
                        byName[pkg.Name] = pkg;
                    }
                }
            }
            catch { }
        }

        // 2. Scan conda-meta\*.json for Conda-managed packages (fills native/non-pip packages like openssl, mkl, etc.)
        string condaMetaDir = Path.Combine(envRoot, "conda-meta");
        if (Directory.Exists(condaMetaDir))
        {
            try
            {
                foreach (string jsonFile in Directory.EnumerateFiles(condaMetaDir, "*.json", SearchOption.TopDirectoryOnly))
                {
                    var pkg = ParseCondaMetaJson(jsonFile, condaMetaDir);
                    if (pkg is not null && !byName.ContainsKey(pkg.Name))
                    {
                        byName[pkg.Name] = pkg;
                    }
                }
            }
            catch { }
        }

        return byName.Values
            .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static PythonPackageInfo? ParseDistInfoMetadata(string metaFilePath, string locationDir)
    {
        if (!File.Exists(metaFilePath)) return null;

        string? name = null;
        string? version = null;
        string summary = string.Empty;

        try
        {
            using var fs = new FileStream(metaFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs, Encoding.UTF8);

            // RFC 822 style headers stop at the first blank line
            string? line;
            int lineCount = 0;
            while ((line = reader.ReadLine()) is not null && lineCount < 80)
            {
                lineCount++;
                if (string.IsNullOrWhiteSpace(line)) break;

                if (line.StartsWith("Name:", StringComparison.OrdinalIgnoreCase) && name is null)
                {
                    name = line["Name:".Length..].Trim();
                }
                else if (line.StartsWith("Version:", StringComparison.OrdinalIgnoreCase) && version is null)
                {
                    version = line["Version:".Length..].Trim();
                }
                else if (line.StartsWith("Summary:", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(summary))
                {
                    summary = line["Summary:".Length..].Trim();
                    if (summary.Equals("UNKNOWN", StringComparison.OrdinalIgnoreCase)) summary = string.Empty;
                }

                if (name is not null && version is not null && !string.IsNullOrEmpty(summary))
                {
                    break;
                }
            }
        }
        catch
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(name)) return null;
        return new PythonPackageInfo(name, version ?? string.Empty, summary, locationDir);
    }

    private static PythonPackageInfo? ParseCondaMetaJson(string jsonFilePath, string locationDir)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(jsonFilePath);
            using var doc = JsonDocument.Parse(bytes);
            var root = doc.RootElement;
            string? name = root.TryGetProperty("name", out var n) ? n.GetString() : null;
            if (string.IsNullOrWhiteSpace(name)) return null;

            string version = root.TryGetProperty("version", out var v) ? (v.GetString() ?? string.Empty) : string.Empty;
            string channel = root.TryGetProperty("channel", out var ch) ? (ch.GetString() ?? string.Empty) : "conda";
            string summary = string.IsNullOrWhiteSpace(channel) ? "Conda 套件" : $"Conda ({channel})";
            return new PythonPackageInfo(name, version, summary, locationDir);
        }
        catch
        {
            return null;
        }
    }
}
