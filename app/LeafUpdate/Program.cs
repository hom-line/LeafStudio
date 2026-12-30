namespace DuplexScanPDF.Update;

/// <summary>LeafUpdate.exe --request &lt;request.json&gt;: Leaf copied it out of the program folder and started it, then closed
/// (spec 5). Exit 0 when it did what was asked, 1 when it failed or was cancelled (result.json says which), 2 for a bad request,
/// 3 when another one is working.</summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        int at = Array.IndexOf(args, "--request");
        if (at < 0 || at + 1 >= args.Length || !OperatingSystem.IsWindows()) return 2;
        UpdateRequest? request;
        try { request = UpdateRequest.Parse(File.ReadAllText(args[at + 1])); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 2; }
        if (request is null) return 2;
        using var mutex = new Mutex(true, UpdateLock.Name, out bool mine);
        if (!mine) return 3;
        try
        {
            using var host = new WindowsHost(Path.Combine(AppFolder.Normal(request.App), AppFolder.Exe));          // its icon
            var result = Installer.Run(request, host);
            return result.Kind is UpdateResult.Installed or UpdateResult.RolledBack ? 0 : 1;
        }
        finally
        {
            mutex.ReleaseMutex();
            try { File.Delete(args[at + 1]); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
}
