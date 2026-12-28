using System.Globalization;
using System.Text;
using Leaf.Agents;
using Leaf.Artifacts;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace;

public enum ChatFileOp { CreateFolder, Rename, Move, Copy }

/// <summary>One thing Leaf Chat asks for, as it was sent. <see cref="Path"/>: the file (or the new folder) inside the project folder.</summary>
public sealed record ChatFileAsk(ChatFileOp Op, RootId Root, string Path, string? NewName = null, RootId? TargetRoot = null, string? TargetFolder = null,
    long? Length = null, DateTimeOffset? Modified = null);

/// <summary>One thing that was checked and is shown to the person: exactly this is done, or nothing. <see cref="Taken"/>: something with the
/// same name is there already, so it will be skipped, whatever happens meanwhile.</summary>
public sealed record ChatFileStep(ChatFileOp Op, RootInfo Root, string Path, FileEntry? Item, RootInfo TargetRoot, string TargetFolder, string Name, bool Taken)
{
    /// <summary>Where it is now; for a new folder, null.</summary>
    public string? From => Item is null ? null : System.IO.Path.Combine(Root.Path, Path);
    public string To => System.IO.Path.Combine(TargetRoot.Path, TargetFolder, Name);
}

/// <summary>The note's version to write as a new file. The same name gets " (2)".</summary>
public sealed record ChatExport(NoteId Note, string Title, int Revision, string Format, RootInfo Root, string Subfolder, string FileName)
{
    public string To => System.IO.Path.Combine(Root.Path, Subfolder, FileName);
}

/// <summary>S6.37 (spec _handoff/S6_37_CHAT_FILES_SPEC_zh_TW.md, Y1-Y5 A): what Leaf Chat asks to do in project folders. Checking changes
/// nothing. Carrying out is done as the person who agreed, through <see cref="FileOps"/>, which checks everything again: only in folders
/// marked 可以寫入, never through a link, nothing deleted or overwritten, no registered source moved.</summary>
public sealed class ChatFiles
{
    public const int MaxSteps = 100;
    public const long MaxCopyBytes = 1L << 30;

    private readonly WorkspaceService _s;

    internal ChatFiles(WorkspaceService service) => _s = service;

    private static ActorContext Me => WorkspaceService.LocalUser;

    /// <summary>No characters that are not seen or that turn the text around: what the person reads is what is there.</summary>
    public static bool Readable(string name) =>
        name.EnumerateRunes().All(r => r != Rune.ReplacementChar && Rune.GetUnicodeCategory(r) is not (UnicodeCategory.Format or UnicodeCategory.Control
            or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator));

    /// <summary>A new name. Not "x.{…}": Windows shows such a folder as something else. Not Leaf's own: an old ".leaf-….tmp" is cleaned away.</summary>
    private static bool IsNewName(string? name) => Names.IsFileName(name) && Readable(name!) && name!.IsNormalized() && !name.Contains(".{", StringComparison.Ordinal) && !IsLeafs(name);

    private static bool IsLeafs(string name) => name.StartsWith(".leaf-", StringComparison.OrdinalIgnoreCase);

    private static readonly EnumerationOptions ByLongName = new() { AttributesToSkip = 0, MatchType = MatchType.Simple, MatchCasing = MatchCasing.CaseInsensitive };

    /// <summary>Every part of the path that is there: not hidden, not Leaf's own, and called by its real name. "IMPORT~1.PDF" is Windows'
    /// short name of another one: with it the checks of names and sources would look at the wrong text.</summary>
    private static Failure? Ordinary(RootInfo root, string relative)
    {
        string at = root.Path;
        foreach (string part in relative.Split('\\', '/'))
        {
            string parent = at;
            at = Path.Combine(at, part);
            if (!Path.Exists(at)) return null;
            if (part.Contains('~', StringComparison.Ordinal) && !Directory.EnumerateFileSystemEntries(parent, part, ByLongName).Any()) return new Failure(LeafErrors.FileNameInvalid, "short_name");
            if ((File.GetAttributes(at) & NotForChat) != 0 || IsLeafs(part)) return new Failure(LeafErrors.RegistryAccessDenied, "hidden");
        }
        return null;
    }

    private const FileAttributes NotForChat = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint | FileAttributes.Offline;

    private Result<RootInfo> Writable(ProjectId project, RootId root)
    {
        var r = _s.Reg.ResolveRootFor(Me, root, Permission.Edit);
        if (!r.Ok) return r;
        if (r.Value.ProjectId != project) return Result<RootInfo>.Fail(LeafErrors.RegistryNotFound, "root");
        return r.Value.Access == RootAccess.ReadWrite ? r : Result<RootInfo>.Fail(LeafErrors.RootReadOnly, "root");
    }

    /// <summary>Y3 A: the names in a folder, without what is hidden. Only in a writable project folder.</summary>
    public Result<FolderListing> List(ProjectId project, RootId root, string folder)
    {
        var ok = _s.Locked(() => Writable(project, root));
        if (!ok.Ok) return Result<FolderListing>.Fail(ok.Failure!);
        var all = _s.Files(root, folder);
        if (!all.Ok) return all;
        bool Shown(FileEntry e)
        {
            try { return Readable(e.Name) && !IsLeafs(e.Name) && (File.GetAttributes(Path.Combine(all.Value.Root.Path, e.RelativePath)) & NotForChat) == 0; }
            catch (Exception x) when (x is FileNotFoundException or DirectoryNotFoundException) { return false; }        // gone meanwhile
        }
        try
        {
            if (all.Value.RelativePath.Length > 0 && Ordinary(all.Value.Root, all.Value.RelativePath) is { } bad) return Result<FolderListing>.Fail(bad);
            return Result<FolderListing>.Success(all.Value with { Entries = [.. all.Value.Entries.Where(Shown)] });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<FolderListing>.Fail(LeafErrors.SourceUnstable, "cannot_read"); }
    }

    // ------------------------------------------------------------------ organizing (Y5 A)

    /// <summary>Checks everything and changes nothing. One thing that is not allowed refuses the whole request (the detail says which);
    /// a name that is taken is only marked. A folder made earlier in the list can be a target.</summary>
    public Result<IReadOnlyList<ChatFileStep>> Plan(ProjectId project, IReadOnlyList<ChatFileAsk> asks) => _s.Locked(() =>
    {
        if (asks.Count is 0 or > MaxSteps) return Result<IReadOnlyList<ChatFileStep>>.Fail(LeafErrors.ListTooLong, "operations");
        var steps = new List<ChatFileStep>();
        var made = new HashSet<string>(StringComparer.OrdinalIgnoreCase);             // folders that will be there
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);             // each file once
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long copied = 0;
        for (int i = 0; i < asks.Count; i++)
        {
            Result<ChatFileStep> one;
            try { one = Check(project, asks[i], made); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { one = Result<ChatFileStep>.Fail(LeafErrors.SourceUnstable, "cannot_read"); }
            if (!one.Ok) return Result<IReadOnlyList<ChatFileStep>>.Fail(one.Failure!.Error, "operations[" + i.ToString(CultureInfo.InvariantCulture) + "] " + one.Failure.Detail);
            var step = one.Value;
            if (step.From is { } from && !used.Add(from)) return Result<IReadOnlyList<ChatFileStep>>.Fail(LeafErrors.FileChanged, "operations[" + i.ToString(CultureInfo.InvariantCulture) + "] twice");
            if (!targets.Add(step.To)) step = step with { Taken = true };
            if (step.Op == ChatFileOp.CreateFolder && !step.Taken) made.Add(step.To);
            if (step is { Op: ChatFileOp.Copy, Taken: false } && (copied += step.Item!.Length) > MaxCopyBytes) return Result<IReadOnlyList<ChatFileStep>>.Fail(LeafErrors.ListTooLong, "copy_bytes");
            steps.Add(step);
        }
        return steps.All(s => s.Taken) ? Result<IReadOnlyList<ChatFileStep>>.Fail(LeafErrors.FileExists, "all") : Result<IReadOnlyList<ChatFileStep>>.Success(steps);
    });

    private Result<ChatFileStep> Check(ProjectId project, ChatFileAsk a, HashSet<string> made)
    {
        static Result<ChatFileStep> No(LeafError error, string detail) => Result<ChatFileStep>.Fail(error, detail);
        var root = Writable(project, a.Root);
        if (!root.Ok) return Result<ChatFileStep>.Fail(root.Failure!);
        var rel = Names.Relative(a.Path);
        if (!rel.Ok) return Result<ChatFileStep>.Fail(rel.Failure!);
        if (!Readable(rel.Value)) return No(LeafErrors.FileNameInvalid, "path");
        var inside = Names.Inside(root.Value.Path, rel.Value);
        if (!inside.Ok) return Result<ChatFileStep>.Fail(inside.Failure!);
        string parent = Path.GetDirectoryName(rel.Value) ?? "", name = Path.GetFileName(rel.Value);
        if (a.Op == ChatFileOp.CreateFolder)
        {
            if (a.NewName is not null || a.TargetRoot is not null || a.TargetFolder is not null) return No(LeafErrors.FieldType, "create_folder");
            if (!IsNewName(name)) return No(LeafErrors.FileNameInvalid, "name");
            return Folder(root.Value, parent, made) is { } bad ? Result<ChatFileStep>.Fail(bad)
                : Result<ChatFileStep>.Success(new ChatFileStep(a.Op, root.Value, rel.Value, null, root.Value, parent, name, Path.Exists(inside.Value)));
        }
        var file = new FileInfo(inside.Value);
        if (!file.Exists) return No(Directory.Exists(inside.Value) ? LeafErrors.FieldType : LeafErrors.FileChanged, Directory.Exists(inside.Value) ? "folder" : "item");
        if (Ordinary(root.Value, rel.Value) is { } not) return Result<ChatFileStep>.Fail(not);
        var item = new FileEntry(file.Name, rel.Value, false, file.Length, new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero));
        if (a.Length is { } length && length != item.Length || a.Modified is { } at && at.UtcDateTime != item.Modified.UtcDateTime) return No(LeafErrors.FileChanged, "item");
        if (a.Op != ChatFileOp.Copy && _s.FileOps.IsSourceInUse(inside.Value)) return No(LeafErrors.SourceInUse, "source");
        if (a.Op == ChatFileOp.Rename)
        {
            if (a.TargetRoot is not null || a.TargetFolder is not null) return No(LeafErrors.FieldType, "rename");
            if (!IsNewName(a.NewName)) return No(LeafErrors.FileNameInvalid, "new_name");
            if (!string.Equals(Path.GetExtension(a.NewName), Path.GetExtension(file.Name), StringComparison.OrdinalIgnoreCase)) return No(LeafErrors.FileNameInvalid, "extension");
            if (a.NewName == name) return No(LeafErrors.FileExists, "same_name");
            bool letters = string.Equals(a.NewName, name, StringComparison.OrdinalIgnoreCase);
            return Result<ChatFileStep>.Success(new ChatFileStep(a.Op, root.Value, rel.Value, item, root.Value, parent, a.NewName!, !letters && Path.Exists(Path.Combine(root.Value.Path, parent, a.NewName!))));
        }
        if (a.NewName is not null || a.TargetFolder is null) return No(LeafErrors.FieldType, "target_folder");
        var target = a.TargetRoot is { } other ? Writable(project, other) : root;
        if (!target.Ok) return Result<ChatFileStep>.Fail(target.Failure!);
        string folder = "";
        if (a.TargetFolder.Length > 0)
        {
            var to = Names.Relative(a.TargetFolder);
            if (!to.Ok) return Result<ChatFileStep>.Fail(to.Failure!);
            folder = to.Value;
        }
        if (Folder(target.Value, folder, made) is { } wrong) return Result<ChatFileStep>.Fail(wrong);
        if (a.Op == ChatFileOp.Move && !string.Equals(Path.GetPathRoot(root.Value.Path), Path.GetPathRoot(target.Value.Path), StringComparison.OrdinalIgnoreCase)) return No(LeafErrors.RootInvalid, "other_drive");
        return Result<ChatFileStep>.Success(new ChatFileStep(a.Op, root.Value, rel.Value, item, target.Value, folder, file.Name, Path.Exists(Path.Combine(target.Value.Path, folder, file.Name))));
    }

    /// <summary>The target folder is there (no link on the way, not hidden), or is made earlier in the list.</summary>
    private static Failure? Folder(RootInfo root, string folder, HashSet<string> made)
    {
        if (folder.Length == 0) return null;
        if (!Readable(folder)) return new Failure(LeafErrors.FileNameInvalid, "target_folder");
        var full = Names.Inside(root.Path, folder);
        if (!full.Ok) return full.Failure;
        if (Ordinary(root, folder) is { } not) return not;
        return made.Contains(Path.Combine(root.Path, folder)) || Directory.Exists(full.Value) ? null : new Failure(LeafErrors.SourceOutsideRoot, "not_a_folder");
    }

    /// <summary>Does what the person agreed to, one after the other; one that fails does not stop the others. <paramref name="still"/> is asked
    /// before each: once it says no, the rest is not done (BRIDGE-side: 停止, revoked, the permission taken away).</summary>
    public IReadOnlyList<ItemResult> Carry(IReadOnlyList<ChatFileStep> steps, Func<bool> still)
    {
        var results = new List<ItemResult>();
        bool go = true;
        foreach (var step in steps)
        {
            go = go && still();
            results.Add(!go ? new ItemResult(step.Path, ItemOutcome.Failed, null, new Failure(LeafErrors.RegistryAccessDenied, "stopped"))
                : step.Taken ? new ItemResult(step.Path, ItemOutcome.Skipped, null, new Failure(LeafErrors.FileExists, "target")) : One(step));
        }
        return results;
    }

    private ItemResult One(ChatFileStep s)
    {
        ItemResult Of(Result<string> r) => r.Ok ? new ItemResult(s.Path, ItemOutcome.Done, r.Value, null)
            : new ItemResult(s.Path, r.Failure!.Error == LeafErrors.FileExists ? ItemOutcome.Skipped : ItemOutcome.Failed, null, r.Failure);
        ItemResult Batch(Result<BatchResult> r) => r.Ok ? r.Value.Items[0] : new ItemResult(s.Path, ItemOutcome.Failed, null, r.Failure);
        return s.Op switch
        {
            ChatFileOp.CreateFolder => Of(_s.FileOps.CreateFolder(s.Root.Id, s.TargetFolder, s.Name)),
            ChatFileOp.Rename => Of(_s.FileOps.Rename(s.Root.Id, s.Item!, s.Name)),
            ChatFileOp.Move => Batch(_s.FileOps.Move(s.Root.Id, [s.Item!], s.TargetRoot.Id, s.TargetFolder, ConflictChoice.Skip)),
            _ => Batch(_s.FileOps.Copy(s.Root.Id, [s.Item!], s.TargetRoot.Id, s.TargetFolder, ConflictChoice.Skip)),
        };
    }

    /// <summary>復原 (the person only): the renamed and moved files go back, the last one first. One that changed since, or whose old place is
    /// taken, stays. Returned in the order of the steps; null: nothing to put back.</summary>
    public IReadOnlyList<ItemResult?> PutBack(IReadOnlyList<ChatFileStep> steps, IReadOnlyList<ItemResult> results)
    {
        var back = new ItemResult?[steps.Count];
        for (int i = steps.Count - 1; i >= 0; i--)
        {
            var s = steps[i];
            if (!CanPutBack(s, results[i])) continue;
            string now = results[i].NewRelativePath!, old = Path.GetDirectoryName(s.Path) ?? "", name = Path.GetFileName(s.Path);
            var item = s.Item! with { Name = Path.GetFileName(now), RelativePath = now };            // the size and the time it had
            back[i] = One(s.Op == ChatFileOp.Rename ? new ChatFileStep(s.Op, s.Root, now, item, s.Root, old, name, false)
                : new ChatFileStep(s.Op, s.TargetRoot, now, item, s.Root, old, name, false));
        }
        return back;
    }

    public static bool CanPutBack(ChatFileStep step, ItemResult result) => step.Op is ChatFileOp.Rename or ChatFileOp.Move && result is { Outcome: ItemOutcome.Done, NewRelativePath: not null };

    // ------------------------------------------------------------------ exporting a note

    /// <summary>Checks and changes nothing. The local worker must be on in the project (TOOL_UNAVAILABLE worker_off).</summary>
    public Result<ChatExport> PlanExport(ProjectId project, NoteId note, string format, RootId root, string subfolder) => _s.Locked(() =>
    {
        if (!Extraction.ExportFormats.Contains(format)) return Result<ChatExport>.Fail(LeafErrors.FieldType, "format");
        var n = _s.NoteStore.GetNote(Me, note);
        if (!n.Ok) return Result<ChatExport>.Fail(n.Failure!);
        if (n.Value.ProjectId != project || n.Value.Archived) return Result<ChatExport>.Fail(LeafErrors.RegistryNotFound, "note");
        if (format == "xlsx" && !Extraction.HasTable(n.Value.Document)) return Result<ChatExport>.Fail(LeafErrors.ArtifactFormat, "no_tables");
        var r = Writable(project, root);
        if (!r.Ok) return Result<ChatExport>.Fail(r.Failure!);
        string folder = "";
        if (subfolder.Length > 0)
        {
            var rel = Names.Relative(subfolder);
            if (!rel.Ok) return Result<ChatExport>.Fail(rel.Failure!);
            folder = rel.Value;
        }
        try
        {
            if (Folder(r.Value, folder, []) is { } bad) return Result<ChatExport>.Fail(bad);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return Result<ChatExport>.Fail(LeafErrors.SourceUnstable, "cannot_read"); }
        string name = Extraction.FileName(n.Value.Title, format);
        if (!Names.IsFileName(name) || !Readable(name)) return Result<ChatExport>.Fail(LeafErrors.FileNameInvalid, "title");
        if (!_s.Worker.IsEnabled(project)) return Result<ChatExport>.Fail(LeafErrors.ToolUnavailable, "worker_off");
        return Result<ChatExport>.Success(new ChatExport(note, n.Value.Title, n.Value.Revision, format, r.Value, folder, name));
    });

    /// <summary>The worker makes the note's text; nothing is in the folder yet. REVISION_CONFLICT: the note changed after it was shown.</summary>
    public Result<RunInfo> StartExport(ChatExport export) => _s.Locked(() =>
    {
        var n = _s.NoteStore.GetNote(Me, export.Note);
        if (!n.Ok) return Result<RunInfo>.Fail(n.Failure!);
        if (!_s.Worker.IsEnabled(export.Root.ProjectId)) return Result<RunInfo>.Fail(LeafErrors.ToolUnavailable, "worker_off");
        return n.Value.Revision != export.Revision || n.Value.Title != export.Title ? Result<RunInfo>.Fail(LeafErrors.RevisionConflict, "note") : _s.Extraction.RenderNote(n.Value, export.Format);
    });

    /// <summary>Null: not made yet. Otherwise the new file, or why there is none. The worker may have taken a later version of the note than the
    /// one the person agreed to: then nothing is written.</summary>
    public Result<ExportInfo?> FinishExport(ChatExport export, RunId run) => _s.Locked(() =>
    {
        var info = _s.Orch.GetRun(Me, run);
        if (!info.Ok) return Result<ExportInfo?>.Fail(info.Failure!);
        if (info.Value.State is "failed" or "cancelled" or "blocked") return Result<ExportInfo?>.Fail(LeafErrors.WorkflowState, info.Value.State);
        if (info.Value.Nodes is not [{ Status: "done", Outputs: [var made, ..] }])       // switched off meanwhile: nobody will make it
            return _s.Worker.IsEnabled(export.Root.ProjectId) ? Result<ExportInfo?>.Success(null) : Result<ExportInfo?>.Fail(LeafErrors.ToolUnavailable, "worker_off");
        var artifact = _s.Artifacts.GetArtifact(Me, made);
        if (!artifact.Ok) return Result<ExportInfo?>.Fail(artifact.Failure!);
        string name = artifact.Value.FileName;
        if (!Path.GetFileNameWithoutExtension(name).EndsWith("-r" + export.Revision.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)) return Result<ExportInfo?>.Fail(LeafErrors.RevisionConflict, "note");
        var written = _s.Artifacts.ExportCopy(Me, made, export.Root.Id, export.Subfolder.Length == 0 ? null : export.Subfolder, export.FileName);
        return written.Ok ? Result<ExportInfo?>.Success(written.Value) : Result<ExportInfo?>.Fail(written.Failure!);
    });
}
