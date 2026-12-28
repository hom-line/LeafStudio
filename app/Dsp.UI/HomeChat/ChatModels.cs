using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.44 (V4 A): a model Leaf Chat can run. <see cref="Id"/>: what <see cref="ChatPrefs.Model"/> holds (a registered model's
/// file name, or an added model's whole path). <see cref="Ready"/>: the file is there and starts with "GGUF".</summary>
public sealed record ChatModelEntry(string Id, string Name, string Path, long Size, bool Registered, bool Ready)
{
    /// <summary>V10's estimate of the memory it needs: size × 1.18 + 0.35 GB.</summary>
    public double EstimateGb => Size / 1e9 * 1.18 + 0.35;
}

/// <summary>S6.44 (V4 A): the registered models (models\chat) and the .gguf files the person added (a file, or right inside a
/// folder; never below it). Only read: the first four bytes of each file. Links, cloud-only files and network paths are left out.</summary>
public static class ChatModels
{
    public const int MaxListed = 200;

    /// <summary>The models to choose from, and the .gguf files that are not models (no "GGUF" at the start).</summary>
    public static (IReadOnlyList<ChatModelEntry> Models, IReadOnlyList<string> Unrecognised) Scan(string models, ChatPrefs prefs)
    {
        var list = new List<ChatModelEntry>();
        var bad = new List<string>();
        foreach (var pins in ChatRuntimePins.Registered)
        {
            string path = System.IO.Path.Combine(models, "chat", pins.ModelFile);
            var info = new FileInfo(path);
            bool there = Plain(info) && info.Exists;
            list.Add(new ChatModelEntry(pins.ModelFile, NameOf(pins.ModelFile), path, there ? info.Length : pins.ModelSize, true, there && Gguf(path)));
        }
        var seen = new HashSet<string>(list.Select(m => m.Path), StringComparer.OrdinalIgnoreCase);
        var files = new List<string>(prefs.ModelFiles);
        foreach (string folder in prefs.ModelFolders)
        {
            try
            {
                var dir = new DirectoryInfo(folder);
                if (!LocalDrive(folder) || !PlainChain(folder)) continue;
                files.AddRange(dir.EnumerateFiles("*.gguf").Take(MaxListed).Select(f => f.FullName).OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        foreach (string path in files)
        {
            if (list.Count >= MaxListed || bad.Count >= MaxListed || !ChatPrefs.LocalPath(path) || !path.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) || !seen.Add(path)) continue;
            var info = new FileInfo(path);
            if (!info.Exists || !Plain(info) || !LocalDrive(path) || System.IO.Path.GetDirectoryName(path) is not { } d || !PlainChain(d)) continue;
            if (Gguf(path)) list.Add(new ChatModelEntry(path, NameOf(info.Name), path, info.Length, false, true));
            else bad.Add(path);
        }
        return (list, bad);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> First = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>S6.65 (spec 4.5): the recommended model's file name; when only a model of before is there (one that cannot be downloaded), that one.
    /// Asked once while the program runs (codex665 #12): the page and the runtime use the same one, and a download changes nothing by itself.</summary>
    public static string FirstOf(string models) => First.GetOrAdd(System.IO.Path.GetFullPath(models), FindFirst);

    private static string FindFirst(string models)
    {
        bool There(ChatRuntimePins p) => new FileInfo(System.IO.Path.Combine(models, "chat", p.ModelFile)) is { Exists: true } f && f.Length == p.ModelSize;
        bool Before(ChatRuntimePins p) => ModelCatalog.BuiltIn.Models.Any(m => m.Filename == p.ModelFile && m.DownloadUrl is null);
        return (There(ChatRuntimePins.Default) ? ChatRuntimePins.Default : ChatRuntimePins.Registered.FirstOrDefault(p => Before(p) && There(p)) ?? ChatRuntimePins.Default).ModelFile;
    }

    public static string NameOf(string file) =>
        file.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase) ? file[..^5] : file;

    /// <summary>Not a link, a junction or a file kept only in a cloud.</summary>
    internal static bool Plain(FileSystemInfo info) =>
        info.LinkTarget is null && (!info.Exists || (info.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0);

    /// <summary>agy S6.44 #1: on a drive of this computer (fixed or removable), not a mapped network drive.</summary>
    public static bool LocalDrive(string path)
    {
        if (!ChatPrefs.LocalPath(path)) return false;
        try { return new DriveInfo(path[..3]).DriveType is DriveType.Fixed or DriveType.Removable; }
        catch (Exception e) when (e is ArgumentException or IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>agy S6.44 #2: the folder and every folder above it are there and none is a link or a junction.</summary>
    public static bool PlainChain(string folder)
    {
        try
        {
            for (var d = new DirectoryInfo(folder); d is not null; d = d.Parent)
                if (!d.Exists || d.LinkTarget is not null || (d.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) return false;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) { return false; }
    }

    /// <summary>agy S6.44 #2: the whole path of what an open handle really is (Windows), or null.</summary>
    public static string? FinalPath(SafeFileHandle handle)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var buffer = new char[1024];
        uint n = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Length, 0);
        if (n == 0 || n >= buffer.Length) return null;
        string p = new(buffer, 0, (int)n);
        return p.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? null : p.StartsWith(@"\\?\", StringComparison.Ordinal) ? p[4..] : p;
    }

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file, [Out] char[] path, uint length, uint flags);

    /// <summary>The file starts with "GGUF" (llama.cpp's model files).</summary>
    public static bool Gguf(string path)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            Span<byte> head = stackalloc byte[4];
            return file.Read(head) == 4 && head.SequenceEqual("GGUF"u8);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }
}
