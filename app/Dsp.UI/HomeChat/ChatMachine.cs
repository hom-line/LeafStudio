using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.44 (V5 A): what this computer has, for V10's hardware pill and 系統與硬體詳細規格. Read from Windows itself (the
/// registry, the memory status, the drives); nothing leaves the computer. Null or 0 when not known.</summary>
public sealed record ChatHardware(string Os, string Cpu, int Cores, double RamGb, double RamFreeGb, string Gpu, double VramGb,
    IReadOnlyList<(string Name, double FreeGb, double SizeGb)> Disks, IReadOnlyList<(string Name, double Gb)>? Gpus = null)
{
    /// <summary>V1.0.0: every graphics card found (not Windows' basic one); <see cref="Gpu"/> is the one shown.</summary>
    public IReadOnlyList<(string Name, double Gb)> Adapters => Gpus ?? (Gpu.Length > 0 ? [(Gpu, VramGb)] : []);

    /// <summary>V1.0.0 (the user 2026-12-28): the card the person chose by its name, or 自動 (empty, or a card no longer there):
    /// the one with the most memory.</summary>
    public ChatHardware Choose(string? name)
    {
        var (gpu, gb) = Pick(Adapters, name);
        return this with { Gpu = gpu, VramGb = gb };
    }

    public static readonly ChatHardware Unknown = new("", "", 0, 0, 0, "", 0, []);

    /// <summary>The pill: the graphics card (or the processor) and its memory, e.g. "Arc B580 · 11.6G" or "CPU · 16G".</summary>
    public string Short(IReadOnlySet<string> shown)
    {
        string G(double gb) => gb.ToString("0.#", CultureInfo.InvariantCulture) + "G";
        if (shown.Contains("gpu") && Gpu.Length > 0 && VramGb > 0.5) return Trim(Gpu) + " · " + G(VramGb);
        if (shown.Contains("ram") && RamGb > 0) return "CPU · " + G(RamGb);
        return "CPU";
    }

    private static string Trim(string gpu)
    {
        string g = gpu.Replace("(R)", "", StringComparison.Ordinal).Replace("(TM)", "", StringComparison.Ordinal);
        foreach (string drop in new[] { "Intel ", "NVIDIA ", "GeForce ", "AMD ", "Radeon ", "Graphics", "Microsoft " }) g = g.Replace(drop, "", StringComparison.Ordinal);
        g = string.Join(' ', g.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        return g.Length is > 0 and <= 24 ? g : g.Length > 24 ? g[..24] : gpu;
    }

    /// <summary>This computer (Windows only; elsewhere <see cref="Unknown"/>).</summary>
    public static ChatHardware Read()
    {
        if (!OperatingSystem.IsWindows()) return Unknown;
        try { return ReadWindows(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException) { return Unknown; }
    }

    [SupportedOSPlatform("windows")]
    private static ChatHardware ReadWindows()
    {
        string os = OsName(Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "ProductName", null) as string,
                Environment.OSVersion.Version.Build)
            + " (" + RuntimeInformation.OSArchitecture + ", " + Environment.OSVersion.Version.Build.ToString(CultureInfo.InvariantCulture) + ")";
        string cpu = (Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string ?? "").Trim();
        var status = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        double ram = 0, free = 0;
        if (GlobalMemoryStatusEx(ref status)) { ram = status.TotalPhys / 1e9; free = status.AvailPhys / 1e9; }
        (string gpu, double vram) = ("", 0);
        IReadOnlyList<(string, double)> gpus = [];
        try { gpus = Real(Graphics()); (gpu, vram) = Pick(gpus); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ObjectDisposedException) { }
        // agy S6.44 #10: one drive or adapter that cannot be read leaves the others
        var disks = new List<(string, double, double)>();
        foreach (var d in DriveInfo.GetDrives().Take(26))
        {
            try { if (d.DriveType == DriveType.Fixed && d.IsReady && disks.Count < 8) disks.Add((d.Name.TrimEnd('\\'), d.AvailableFreeSpace / 1e9, d.TotalSize / 1e9)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        return new ChatHardware(os, cpu, Environment.ProcessorCount, ram, free, gpu, vram, disks, gpus);
    }

    /// <summary>V1.0.0 (the user's Windows 11 check, 2026-12-28): Windows 11 keeps "Windows 10" in ProductName; from build 22000
    /// it is Windows 11.</summary>
    internal static string OsName(string? productName, int build)
    {
        string name = string.IsNullOrWhiteSpace(productName) ? "Windows" : productName.Trim();
        return build >= 22000 && name.StartsWith("Windows 10", StringComparison.OrdinalIgnoreCase) ? "Windows 11" + name["Windows 10".Length..] : name;
    }

    /// <summary>V1.0.0 (the user's check: an Intel Arc B580 beside the processor's own graphics was not found): of the display
    /// adapters that are not Windows' basic one, the one with the most memory (HardwareInformation.qwMemorySize), the first on a
    /// tie.</summary>
    internal static (string Name, double Gb) Pick(IEnumerable<(string Name, double Gb)> adapters, string? choice = null)
    {
        var real = adapters.Where(a => a.Name.Length > 0 && !a.Name.Contains("Basic", StringComparison.OrdinalIgnoreCase)).ToList();
        if (!string.IsNullOrEmpty(choice) && real.FirstOrDefault(a => a.Name == choice) is { Name.Length: > 0 } chosen) return chosen;
        return real.Select((a, i) => (a, i)).OrderByDescending(x => x.a.Gb).ThenBy(x => x.i).Select(x => x.a).DefaultIfEmpty(("", 0)).First();
    }

    /// <summary>V1.0.0 (the user 2026-12-28 「虛擬顯示卡也隱藏」): not Windows' basic one, and not a virtual display adapter
    /// without memory (remote-desktop programs such as GameViewer and StarDesk add those).</summary>
    internal static IReadOnlyList<(string Name, double Gb)> Real(IEnumerable<(string Name, double Gb)> adapters) =>
        [.. adapters.Where(a => a.Name.Length > 0 && !a.Name.Contains("Basic", StringComparison.OrdinalIgnoreCase)
            && !(a.Gb <= 0 && a.Name.Contains("Virtual", StringComparison.OrdinalIgnoreCase)))];

    /// <summary>The display adapters (see <see cref="Pick"/>).</summary>
    [SupportedOSPlatform("windows")]
    private static List<(string Name, double Gb)> Graphics()
    {
        using var root = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}");
        if (root is null) return [];
        var found = new List<(string, double)>();
        foreach (string sub in root.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsAsciiDigit)).Take(16))
        {
            Microsoft.Win32.RegistryKey? key;
            try { key = root.OpenSubKey(sub); }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { continue; }
            using var _ = key;
            if (key?.GetValue("DriverDesc") is not string name || name.Contains("Basic", StringComparison.OrdinalIgnoreCase)) continue;
            double gb = key.GetValue("HardwareInformation.qwMemorySize") switch
            {
                long l => (ulong)l / 1e9,
                byte[] b when b.Length >= 8 => BitConverter.ToUInt64(b, 0) / 1e9,
                int i => (uint)i / 1e9,
                byte[] b when b.Length >= 4 => BitConverter.ToUInt32(b, 0) / 1e9,
                _ => 0,
            };
            found.Add((name, gb is > 0 and < 1024 ? gb : 0));
        }
        return found;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
}
