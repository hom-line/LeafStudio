extern alias leafcore;

using Avalonia.Threading;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Imaging;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Shell.UI.Restore;
using leafcore::Leaf.Bridge;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Chat;

/// <summary>S6.45 (spec _handoff/S6_45_CHAT_TOOLS_SPEC_zh_TW.md, U1 and U6 A): 去背 and 合併 PDF for Leaf Chat, and the actions of the Leaf Chat
/// inside Leaf Studio. The sources are copied (checked) into Leaf's own work folder <c>work\chat-tools</c>, the new file is made from the copies
/// with ⑥'s background model or ②'s export, and the copies are removed. Nothing of the person's is changed.</summary>
public sealed partial class ChatBridge
{
    /// <summary>S6.45 (U1 A): an action of the Leaf Chat on the home page, through the same checks, permissions and record as the pipe. Without
    /// the bridge on (where the projects Leaf Chat may use are chosen) the answer says so (<c>bridge_off</c>).</summary>
    public async Task<System.Text.Json.Nodes.JsonObject> Tool(string action, Guid? project, System.Text.Json.Nodes.JsonObject input, string model, bool userInitiated,
        CancellationToken cancel)
    {
        if (!Windows || _host is not { } host)
            return new System.Text.Json.Nodes.JsonObject
            {
                ["status"] = "denied", ["risk"] = BridgeContract.Risk(action), ["summary"] = "bridge_off",
                ["error"] = new System.Text.Json.Nodes.JsonObject { ["code"] = BridgeFault.Unsupported, ["detail"] = "bridge_off", ["retryable"] = false },
            };
        return await host.InvokeLocal(action, project, input, model, userInitiated, cancel).ConfigureAwait(false);
    }

    /// <summary>The projects Leaf Chat may read now (for the tools' default project).</summary>
    public bool MayRead(Guid project) => Projects.Any(p => p.Id.Value == project && p.Readable);

    /// <summary>S6.51 (agy #2): as the store says now (granted, not expired, not archived), not as the settings page last read it.</summary>
    internal async Task<bool> MayReadNow(Guid project)
    {
        if (_store is not { } store) return false;
        try { return await Task.Run(() => store.MayRead(ProjectId.FromGuid(project))).ConfigureAwait(false); }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException or ArgumentException) { return false; }
    }

    /// <summary>S6.54 (agy #4): as project_list says now.</summary>
    internal async Task<IReadOnlyList<(Guid Id, string Name)>> ProjectsNow()
    {
        if (_store is not { } store) return [];
        try { return await Task.Run(store.ChatProjects).ConfigureAwait(false); }
        catch (Exception e) when (e is ObjectDisposedException or InvalidOperationException or ArgumentException) { return []; }
    }

    private async Task<WorkspaceService?> Workspace() =>
        await Dispatcher.UIThread.InvokeAsync(() => _disposed || !On ? Task.FromResult<WorkspaceService?>(null) : _vm.OpenProjects());

    /// <summary>As the bridge's limit for a made file (BridgeActions.MaxMadeBytes).</summary>
    private const long MaxMadeBytes = 50L << 20;

    private static string ToolFolder(WorkspaceService service) => Path.Combine(ToolsRoot(service.BaseFolder), Guid.NewGuid().ToString("N"));

    private static string ToolsRoot(string leaf) => Path.Combine(leaf, "work", "chat-tools");

    /// <summary>At most this much is copied for one 合併 PDF (agy S6.45 #8: the result may be 50 MB at most anyway).</summary>
    internal const long MaxMergeInput = 200L << 20;

    /// <summary>agy S6.45 #8: copies left by a crash or a locked file go when the bridge is turned on (not when work or chat-tools is a link).</summary>
    internal static void ClearToolFolders(string leaf)
    {
        try
        {
            string work = Path.Combine(leaf, "work"), root = ToolsRoot(leaf);
            foreach (string folder in new[] { work, root })
                if (!Directory.Exists(folder) || new DirectoryInfo(folder).Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
            foreach (var old in new DirectoryInfo(root).EnumerateDirectories())
                if (!old.Attributes.HasFlag(FileAttributes.ReparsePoint)) Clear(old.FullName);
                else try { old.Delete(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
    }

    /// <summary>Leaf's own folder of copies, whatever happened.</summary>
    private static void Clear(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>S6.45 (U6 A): a checked copy of a source in Leaf's own <paramref name="folder"/>: Leaf.Workspace says which file it is (read only);
    /// the copy has the registered length and SHA-256, and the source is still the registered one afterwards. The caller removes the folder.</summary>
    private static Result<string> CopyChecked(WorkspaceService service, ProjectId project, SourceId source, string folder, CancellationToken cancel)
    {
        var found = service.Snapshots.ForCopy(project, source);
        if (!found.Ok) return Result<string>.Fail(found.Failure!);
        var (info, path) = found.Value;
        static Result<string> Gone() => Result<string>.Fail(LeafErrors.FileChanged, "source_changed");
        try
        {
            Directory.CreateDirectory(folder);
            // agy S6.45 #8: Leaf's folder of copies is not a link
            for (var d = new DirectoryInfo(folder); d is not null && d.FullName.Length > service.BaseFolder.Length; d = d.Parent)
                if (d.Attributes.HasFlag(FileAttributes.ReparsePoint)) return Result<string>.Fail(LeafErrors.SourceUnstable, "work_folder");
            string extension = Path.GetExtension(info.RelativePath).ToLowerInvariant();
            if (extension.Length is 0 or > 6 || extension.Skip(1).Any(ch => !char.IsAsciiLetterOrDigit(ch))) extension = ".bin";
            string made = Path.Combine(folder, Guid.NewGuid().ToString("N") + extension);
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var output = new FileStream(made, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256))
            {
                var buffer = new byte[1 << 16];
                long length = 0;
                while (true)
                {
                    cancel.ThrowIfCancellationRequested();
                    int count = input.Read(buffer, 0, buffer.Length);
                    if (count == 0) break;
                    if ((length += count) > info.Length) return Gone();
                    hash.AppendData(buffer, 0, count);
                    output.Write(buffer, 0, count);
                }
                if (length != info.Length || !string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), info.Sha256, StringComparison.OrdinalIgnoreCase)) return Gone();
            }
            return service.Snapshots.StillSame(source, info, path) ? Result<string>.Success(made) : Gone();
        }
        catch (FileNotFoundException) { return Gone(); }
        catch (DirectoryNotFoundException) { return Gone(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<string>.Fail(LeafErrors.SourceUnstable, "cannot_read"); }
    }

    private static Result<Stream> Kept(string file)
    {
        var length = new FileInfo(file).Length;
        if (length is 0 or > MaxMadeBytes) return Result<Stream>.Fail(LeafErrors.ArtifactTooLarge, "max " + MaxMadeBytes);
        var memory = new MemoryStream((int)length);
        using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) f.CopyTo(memory);
        memory.Position = 0;
        return Result<Stream>.Success(memory);
    }

    private async Task<Result<Stream>> RemoveBackground(ProjectId project, SourceId source, CancellationToken cancel)
    {
        if (_services.RestoreBackground is not { } background) return Result<Stream>.Fail(LeafErrors.ToolUnavailable, "background");
        if (await Workspace() is not { } service) return Result<Stream>.Fail(LeafErrors.ToolUnavailable, "closed");
        return await Task.Run(() =>
        {
            string folder = ToolFolder(service);
            try
            {
                var copy = CopyChecked(service, project, source, folder, cancel);
                if (!copy.Ok) return Result<Stream>.Fail(copy.Failure!);
                RgbaImage picture;
                try { picture = ImageIo.Decode(copy.Value); }
                // agy S6.45 #5: what ImageIo cannot read, or too many pixels
                catch (ImageTooLargeException) { return Result<Stream>.Fail(LeafErrors.ArtifactTooLarge, "pixels"); }
                catch (Exception e) when (e is ImageReadException or AlgoException or IOException or InvalidDataException or ArgumentException or NotSupportedException or InvalidOperationException)
                {
                    return Result<Stream>.Fail(LeafErrors.ArtifactFormat, "picture");
                }
                var removal = background.Remove(picture, () => { }, cancel);
                string made = Path.Combine(folder, "made.png");
                using (var output = new FileStream(made, FileMode.CreateNew, FileAccess.Write, FileShare.None)) ImageIo.WriteBgPng(picture, removal.Mask, output, cancel);
                return Kept(made);
            }
            catch (AlgoException e) { return Result<Stream>.Fail(LeafErrors.ToolUnavailable, e.Code); }
            catch (OperationCanceledException) { throw; }
            catch (ObjectDisposedException) { return Result<Stream>.Fail(LeafErrors.RegistryNotFound, "closed"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<Stream>.Fail(LeafErrors.SourceUnstable, "cannot_read"); }
            finally { Clear(folder); }
        }, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task<Result<Stream>> MergePdf(ProjectId project, IReadOnlyList<SourceId> sources, CancellationToken cancel)
    {
        if (_services.Notes.Engine.Get() is not { } engine) return Result<Stream>.Fail(LeafErrors.ToolUnavailable, "engine");
        if (await Workspace() is not { } service) return Result<Stream>.Fail(LeafErrors.ToolUnavailable, "closed");
        var host = _vm.Algo;
        return await Task.Run(() =>
        {
            string folder = ToolFolder(service);
            try
            {
                var files = new List<string>();
                long copied = 0;
                foreach (var source in sources)
                {
                    cancel.ThrowIfCancellationRequested();
                    var copy = CopyChecked(service, project, source, folder, cancel);
                    if (!copy.Ok) return Result<Stream>.Fail(copy.Failure!);
                    files.Add(copy.Value);
                    // agy S6.45 #8: not gigabytes of copies for a result of at most 50 MB
                    if ((copied += new FileInfo(copy.Value).Length) > MaxMergeInput) return Result<Stream>.Fail(LeafErrors.ArtifactTooLarge, "max " + MaxMergeInput);
                }
                var pages = new List<PageItem>();
                foreach (string file in files)
                {
                    cancel.ThrowIfCancellationRequested();
                    pages.AddRange(SourceList.ExpandSources([file], engine));
                }
                cancel.ThrowIfCancellationRequested();
                string made = Path.Combine(folder, "made.pdf");
                new CollectionExporter(engine, host is null ? null : new AlgoOps(host)).Export(pages, new ExportOptions(), made, cancel: cancel);
                return Kept(made);
            }
            catch (CollectionException e) { return Result<Stream>.Fail(LeafErrors.ArtifactFormat, e.Code); }
            catch (EngineException e) { return Result<Stream>.Fail(LeafErrors.ToolUnavailable, e.Code); }
            catch (AlgoException e) { return Result<Stream>.Fail(LeafErrors.ToolUnavailable, e.Code); }
            catch (OperationCanceledException) { throw; }
            catch (ObjectDisposedException) { return Result<Stream>.Fail(LeafErrors.RegistryNotFound, "closed"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<Stream>.Fail(LeafErrors.SourceUnstable, "cannot_read"); }
            finally { Clear(folder); }
        }, CancellationToken.None).ConfigureAwait(false);
    }
}

/// <summary>S6.45 (U1 A): the home page's Leaf Chat's tools, through <see cref="ChatBridge.Tool"/>. The tools' project when the model names none:
/// the project chosen on the 專案 page, when Leaf Chat may read it.</summary>
internal sealed class ChatBridgeTools(ShellViewModel vm) : DuplexScanPDF.Shell.UI.HomeChat.IChatTools
{
    public bool Ready => vm.Chat is { On: true, Busy: false, Error: null } && OperatingSystem.IsWindows();

    public Guid? CurrentProject => vm.Projects?.Project is { } p && vm.Chat.MayRead(p.Id.Value) ? p.Id.Value : null;

    public Task<System.Text.Json.Nodes.JsonObject> Invoke(string action, Guid? project, System.Text.Json.Nodes.JsonObject input, string model, bool userInitiated, CancellationToken cancel) =>
        vm.Chat.Tool(action, project, input, model, userInitiated, cancel);

    public string? ProjectName(Guid project) => vm.Chat.Projects.FirstOrDefault(p => p.Id.Value == project && p.Readable)?.Name;

    public Task<IReadOnlyList<(Guid Id, string Name)>> ProjectsNow(CancellationToken cancel) => vm.Chat.ProjectsNow();

    public Task<bool> MayReadNow(Guid project, CancellationToken cancel) => vm.Chat.MayReadNow(project);

    public Task<string> CitationState(DuplexScanPDF.Shell.UI.HomeChat.ChatCitation card, CancellationToken cancel) => vm.Chat.CitationState(card);

    public async Task<(int Notes, int Artifacts, int Sources)?> KnowledgeCount(CancellationToken cancel) =>
        CurrentProject is { } project && await vm.Chat.CountKnowledge(project).ConfigureAwait(false) is { } c ? (c.Notes, c.Artifacts, c.Sources) : null;

    public Task<bool> RebuildKnowledge(CancellationToken cancel) => vm.Chat.RebuildKnowledge();
}
