using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using LeafStem.Core.Security;
using LeafStem.Engine.Processes;
using LeafStem.Orchestrator.Workspace;
using LeafStem.UI.Workbench;
using Disk = System.IO.File;

namespace LeafStem.Tests;

/// <summary>ST14: what the compiled code really calls. Unlike the text search of ST6 and ST9 it sees calls over several lines,
/// other names for a class and methods of an object, and it allows one method to do one thing, not a whole file to do everything.</summary>
internal static class CallTests
{
    /// <summary>Who may change files or start programs. A new line here needs a look at what it writes.</summary>
    private static readonly string[] Allowed =
    [
        // everything of the program's own goes through here, only inside a folder that was passed in
        "StemFiles.Write: Directory.CreateDirectory",
        "StemFiles.Write: File.Delete",
        "StemFiles.Write: File.Move",
        "StemFiles.Write: File.WriteAllBytes",
        "StemFiles: kernel32.dll CreateFileW",          // opens without the right to write
        "StemFiles: kernel32.dll GetFinalPathNameByHandleW",
        // the person's own files
        "HumanWorkspaceFileService..ctor: File.Replace",
        "HumanWorkspaceFileService.CreateFileAsync: FileStream..ctor",
        "HumanWorkspaceFileService.CreateFileFromAsync: File.Delete",          // S6.80: only its own .leaf-part, when it failed
        "HumanWorkspaceFileService.CreateFileFromAsync: File.Move",          // S6.80: the .leaf-part to its name, never over a file
        "HumanWorkspaceFileService.CreateFileFromAsync: FileStream..ctor",          // S6.80: a new .leaf-part (CreateNew), one file of a .zip
        "HumanWorkspaceFileService.CreateFolderAsync: Directory.CreateDirectory",
        "HumanWorkspaceFileService.HoldFolder: Directory.CreateDirectory",
        "HumanWorkspaceFileService.RenameItemAsync: Directory.Move",
        "HumanWorkspaceFileService.RenameItemAsync: File.Move",
        "HumanWorkspaceFileService.ReplaceAsync: File.Delete",
        "HumanWorkspaceFileService.ReplaceAsync: File.Move",
        "HumanWorkspaceFileService.ReplaceAsync: FileStream..ctor",
        // programs
        // the program's own data and temporary files, in folders that were passed in
        "CodeFormatterService.TryRunIsolatedDotnetFormatWhitespaceAsync: Directory.Delete",
        "LocalHistoryService.TryDeleteFile: File.Delete",
        "PersistentPythonKernelService.ForgetPlotFiles: File.Delete",          // S6.76: the pictures it wrote, once shown
        "PersistentPythonKernelService.StartProcessInternalAsync: Directory.CreateDirectory",
        "PythonVariableInspectorService.TryDeleteQuietly: File.Delete",          // the two files it made
        "ScratchFileService.CreateScratchFile: Directory.CreateDirectory",
        "SessionRecoveryService.ClearRecovery: File.Delete",
        "ShadowPatchSandboxService.CleanupShadowWorkspace: Directory.Delete",
        "ShadowPatchSandboxService.CleanupShadowWorkspace: File.SetAttributes",
        "ShadowPatchSandboxService.CopyDirectoryFiltered: Directory.CreateDirectory",
        "ShadowPatchSandboxService.CopyDirectoryFiltered: File.Copy",
        "ShadowPatchSandboxService.VerifyPatchInSandboxAsync: Directory.CreateDirectory",
        "WorkspaceManagerService..ctor: Directory.CreateDirectory",
        "WorkspaceManagerService.MakeDirectory: Directory.CreateDirectory",
        // S6.LH5/LH7 (user 2026-12-28 「加進清單」): 還原這一回合 — a new file to the folder's _to_delete (never deleted), a deleted one back
        "WorkbenchViewModel.<UndoChatChange: Directory.CreateDirectory",
        "WorkbenchViewModel.<UndoChatChange: File.Move",
        "WorkbenchViewModel.<UndoCommandChange: Directory.CreateDirectory",
        // these only read (FileAccess.Read)
        "BinaryHexStreamReader.ComputeFullSha256Async: FileStream..ctor",
        "BinaryHexStreamReader.InspectSignature: FileStream..ctor",
        "BinaryHexStreamReader.ReadPage: FileStream..ctor",
        "BinaryHexStreamReader.SearchBytes: FileStream..ctor",
        "GgufMetadataReader.ReadHeader: FileStream..ctor",
        "OpenXmlDocumentReader.ReadDocx: FileStream..ctor",
        "OpenXmlDocumentReader.ReadPptx: FileStream..ctor",
        "OpenXmlDocumentReader.ReadVisio: FileStream..ctor",
        "OpenXmlDocumentReader.ReadXlsx: FileStream..ctor",
        "OpenXmlDocumentReader.ReadZipArchiveDirectory: FileStream..ctor",
        "PythonEnvironmentDiscoveryService.ParsePyCharmJdkTableXml: FileStream..ctor",
        "PythonSitePackagesReader.ParseDistInfoMetadata: FileStream..ctor",
        "RunConfigurationService.ParsePyCharmRunConfigXmlFile: FileStream..ctor",
        "WorkbenchFile.ReadAsync: FileStream..ctor",          // S6.61
        "WorkbenchFile.OpenShared: FileStream..ctor",          // S6.80: the viewers read (others may go on writing)
        "AiReading.Head: FileStream..ctor",          // S6.82: an AI program's summary reads a file's first bytes (FileAccess.Read)
        // S6.82 (K2 A): the window dock moves and measures windows only (no file, no program started)
        "WindowDock: dwmapi.dll DwmGetWindowAttribute",
        "WindowDock: user32.dll GetDpiForWindow",
        "WindowDock: user32.dll GetMonitorInfoW",
        "WindowDock: user32.dll GetWindowThreadProcessId",
        "WindowDock: user32.dll GetWindowPlacement",
        "WindowDock: user32.dll GetWindowRect",
        "WindowDock: user32.dll IsIconic",
        "WindowDock: user32.dll IsWindow",
        "WindowDock: user32.dll IsZoomed",
        "WindowDock: user32.dll MonitorFromWindow",
        "WindowDock: user32.dll SetWindowPlacement",
        "WindowDock: user32.dll SetWindowPos",
        "WindowDock: user32.dll ShowWindow",
        "WindowDock: user32.dll ShowWindowAsync",
        // S6.82c (spec 6): the AI task manager asks Windows about processes and only looks (PROCESS_QUERY_LIMITED_INFORMATION; no other
        // process's memory is read, none is started or ended)
        "AiProcessReader: kernel32.dll CloseHandle",
        "AiProcessReader: kernel32.dll CreateToolhelp32Snapshot",
        "AiProcessReader: kernel32.dll GetProcessTimes",
        "AiProcessReader: kernel32.dll K32GetProcessMemoryInfo",
        "AiProcessReader: kernel32.dll OpenProcess",
        "AiProcessReader: kernel32.dll Process32FirstW",
        "AiProcessReader: kernel32.dll Process32NextW",
        "AiProcessReader: kernel32.dll QueryFullProcessImageNameW",
        "AiProcessReader: ntdll.dll NtQueryInformationProcess",
        "AiProcessReader: user32.dll EnumWindows",
        "AiProcessReader: user32.dll GetWindowTextLengthW",
        "AiProcessReader: user32.dll GetWindowThreadProcessId",
        "AiProcessReader: user32.dll IsWindowVisible",
        "DockSelfTest: user32.dll SetWindowPos",          // S6.82 (K8 A): the self-test's own two windows
        "DockSelfTest: user32.dll ShowWindow",
    ];

    private static readonly HashSet<string> Harmless = ["Exists", "ReadAllText", "ReadAllTextAsync", "ReadAllBytes", "ReadAllBytesAsync", "ReadAllLines", "ReadAllLinesAsync",
        "ReadLines", "ReadLinesAsync", "OpenRead", "OpenText", "GetAttributes", "ResolveLinkTarget", "GetFiles", "GetDirectories", "GetFileSystemEntries", "EnumerateFiles",
        "EnumerateDirectories", "EnumerateFileSystemEntries", "GetParent", "GetDirectoryRoot", "GetCurrentDirectory", "GetLogicalDrives", "GetUnixFileMode"];

    private static readonly HashSet<string> Changing = ["Delete", "MoveTo", "CopyTo", "Create", "CreateText", "AppendText", "Open", "OpenWrite", "Replace", "Encrypt", "Decrypt",
        "CreateSubdirectory", "CreateAsSymbolicLink", "set_Attributes", "set_IsReadOnly", "set_UnixFileMode"];

    private static bool Counts(string type, string method) => type switch
    {
        "System.IO.File" or "System.IO.Directory" => !Harmless.Contains(method) && !(method.StartsWith("Get", StringComparison.Ordinal) && method.Contains("Time", StringComparison.Ordinal)),
        "System.IO.FileInfo" or "System.IO.DirectoryInfo" or "System.IO.FileSystemInfo" => Changing.Contains(method) || method.StartsWith("set_", StringComparison.Ordinal) && method.Contains("Time", StringComparison.Ordinal),
        "System.IO.FileStream" or "System.IO.StreamWriter" => method == ".ctor",
        "System.IO.RandomAccess" => method.StartsWith("Write", StringComparison.Ordinal) || method == "SetLength",
        "System.Diagnostics.Process" => method is "Start" or ".ctor",
        "Microsoft.Win32.RegistryKey" or "Microsoft.Win32.Registry" => method.StartsWith("Set", StringComparison.Ordinal) || method.StartsWith("Create", StringComparison.Ordinal) || method.StartsWith("Delete", StringComparison.Ordinal),
        "System.Runtime.InteropServices.NativeLibrary" or "System.Reflection.Emit.DynamicMethod" => true,
        "System.Reflection.Assembly" => method.StartsWith("Load", StringComparison.Ordinal) || method == "UnsafeLoadFrom",
        "System.Type" => method is "InvokeMember" or "GetTypeFromProgID" or "GetTypeFromCLSID",
        "System.Reflection.MethodBase" or "System.Reflection.MethodInfo" => method == "Invoke",
        _ => type.StartsWith("System.IO.Compression.Zip", StringComparison.Ordinal) && (method.StartsWith("Create", StringComparison.Ordinal) || method.StartsWith("Extract", StringComparison.Ordinal))
            || type.StartsWith("System.IO.MemoryMappedFiles.MemoryMappedFile", StringComparison.Ordinal) && method.StartsWith("Create", StringComparison.Ordinal)
            || type.StartsWith("System.Net.", StringComparison.Ordinal) && !type.StartsWith("System.Net.WebUtility", StringComparison.Ordinal) || type.StartsWith("System.IO.Pipes.", StringComparison.Ordinal),
    };

    private static readonly Dictionary<int, OperandType> Operands = typeof(OpCodes).GetFields().Select(f => (OpCode)f.GetValue(null)!).ToDictionary(o => (int)(ushort)o.Value, o => o.OperandType);

    /// <summary>"Class.Method: Type.Method" for each call, use as a delegate or native function that counts.</summary>
    internal static SortedSet<string> Calls(string assembly, Func<string, bool>? which = null)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        using var pe = new PEReader(File.OpenRead(assembly));
        var md = pe.GetMetadataReader();
        foreach (var handle in md.MethodDefinitions)
        {
            var method = md.GetMethodDefinition(handle);
            string who = Owner(md, method, out string type);
            if (which?.Invoke(type) == false) continue;
            var import = method.GetImport();
            if (!import.Module.IsNil)
            {
                found.Add($"{type}: {md.GetString(md.GetModuleReference(import.Module).Name)} {md.GetString(import.Name.IsNil ? method.Name : import.Name)}");
                continue;
            }
            if (method.RelativeVirtualAddress == 0) continue;
            var il = pe.GetMethodBody(method.RelativeVirtualAddress).GetILReader();
            while (il.RemainingBytes > 0)
            {
                int code = il.ReadByte();
                if (code == 0xFE) code = 0xFE00 | il.ReadByte();
                switch (Operands[code])
                {
                    case OperandType.InlineNone: break;
                    case OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar: il.Offset += 1; break;
                    case OperandType.InlineVar: il.Offset += 2; break;
                    case OperandType.InlineI8 or OperandType.InlineR: il.Offset += 8; break;
                    case OperandType.InlineSwitch: int n = il.ReadInt32(); il.Offset += 4 * n; break;
                    case OperandType.InlineMethod or OperandType.InlineTok:
                        var target = MetadataTokens.EntityHandle(il.ReadInt32());
                        if (Target(md, target) is { } t && Counts(t.Type, t.Method)) found.Add($"{who}: {t.Type[(t.Type.LastIndexOf('.') + 1)..]}.{t.Method}");
                        break;
                    default: il.Offset += 4; break;
                }
            }
        }
        return found;
    }

    private static (string Type, string Method)? Target(MetadataReader md, EntityHandle handle)
    {
        if (handle.Kind == HandleKind.MethodSpecification) handle = md.GetMethodSpecification((MethodSpecificationHandle)handle).Method;
        if (handle.Kind != HandleKind.MemberReference) return null;          // its own methods are looked at themselves
        var member = md.GetMemberReference((MemberReferenceHandle)handle);
        if (member.Parent.Kind != HandleKind.TypeReference) return null;          // generic classes: none of those that count
        var type = md.GetTypeReference((TypeReferenceHandle)member.Parent);
        return (md.GetString(type.Namespace) + "." + md.GetString(type.Name), md.GetString(member.Name));
    }

    /// <summary>The method as it is written: the compiler moves async methods and lambdas into classes and methods named after it.</summary>
    private static string Owner(MetadataReader md, MethodDefinition method, out string type)
    {
        string name = md.GetString(method.Name);
        var holder = md.GetTypeDefinition(method.GetDeclaringType());
        while (!holder.GetDeclaringType().IsNil)
        {
            string inner = md.GetString(holder.Name);
            if (inner.StartsWith('<'))
            {
                if (inner.IndexOf('>') is > 1 and var end) name = inner[1..end];
                holder = md.GetTypeDefinition(holder.GetDeclaringType());
            }
            else break;
        }
        while (name.StartsWith('<') && name.IndexOf('>') > 1) name = name[1..name.IndexOf('>')];
        type = md.GetString(holder.Name);
        return type + "." + name;
    }

    public static void Check()
    {
        // the search finds what a search of the text misses
        var own = Calls(typeof(CallTests).Assembly.Location, t => t == nameof(Hidden));
        Assert.Equal<string>([
            "Hidden.Async: File.WriteAllTextAsync", "Hidden.Delegate: File.Delete", "Hidden.Lambda: Directory.Delete", "Hidden.Lines: File.Delete",
            "Hidden.Method: FileSystemInfo.Delete", "Hidden.OtherName: File.Move", "Hidden.Program: Process.Start", "Hidden: ws2_32.dll connect",
        ], own);

        var all = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var assembly in (System.Reflection.Assembly[])[typeof(StemFiles).Assembly, typeof(StemProcess).Assembly, typeof(HumanWorkspaceFileService).Assembly, typeof(WorkbenchFile).Assembly]) all.UnionWith(Calls(assembly.Location));
        var allowed = Allowed.ToHashSet();
        Assert.True(allowed.Count == Allowed.Length, "twice in the list");
        Assert.True(all.SetEquals(allowed), "new: " + string.Join(" | ", all.Except(allowed)) + "   gone: " + string.Join(" | ", allowed.Except(all)));
    }
}

/// <summary>For ST14 only: never called.</summary>
internal static class Hidden
{
    public static void Method(FileInfo file) => file.Delete();

    public static void Lines(string file) => File
        .Delete(file);

    public static void OtherName(string file) => Disk.Move(file, file);

    public static Action<string> Delegate() => Disk.Delete;

    public static Action Lambda(string folder) => () => Directory.Delete(folder);

    public static async Task Async(string file) => await File.WriteAllTextAsync(file, "");

    public static void Program() => System.Diagnostics.Process.Start("x");

    [System.Runtime.InteropServices.DllImport("ws2_32.dll")]
    public static extern int connect(nint socket, nint name, int length);
}
