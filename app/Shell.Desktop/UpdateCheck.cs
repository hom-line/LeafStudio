using System.Reflection;
using System.Text.Json.Nodes;
using DuplexScanPDF.Dsp;

namespace DuplexScanPDF.Shell.Desktop;

/// <summary>S6.83q (Q9 A, the first check): Leaf Studio.exe --update-check &lt;answer.json&gt;, run by LeafUpdate right after the new
/// version is in place. No window, no data folder: it loads every .NET library shipped beside it and compares version.json with its own
/// version, then writes {"ok": true|false, "version", "why"}. Exit 0 only when all of it was right.</summary>
internal static class UpdateCheck
{
    public static int Run(string answer)
    {
        string? why = null;
        try
        {
            // every library shipped beside it (a native one is passed over), and what Leaf Studio.exe itself names
            foreach (string dll in Directory.GetFiles(AppContext.BaseDirectory, "*.dll"))
            {
                AssemblyName name;
                try { name = AssemblyName.GetAssemblyName(dll); }
                catch (BadImageFormatException) { continue; }          // not .NET
                Assembly.Load(name);
            }
            foreach (var name in Assembly.GetExecutingAssembly().GetReferencedAssemblies()) Assembly.Load(name);
            string? folderVersion = DuplexScanPDF.Update.AppFolder.Version(AppContext.BaseDirectory);
            if (folderVersion is not null && !DuplexScanPDF.Update.AppFolder.SameVersion(folderVersion, AppInfo.ProductVersion))
                why = "version.json " + folderVersion + " is not " + AppInfo.ProductVersion;
        }
        catch (Exception e) when (e is FileNotFoundException or FileLoadException or BadImageFormatException) { why = e.GetType().Name + ": " + e.Message; }
        try
        {
            File.WriteAllText(answer, new JsonObject { ["ok"] = why is null, ["version"] = AppInfo.ProductVersion, ["why"] = why }.ToJsonString());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 1; }
        return why is null ? 0 : 1;
    }
}
