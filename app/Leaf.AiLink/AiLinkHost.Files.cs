using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Leaf.Bridge;

/// <summary>S6.83b (spec _handoff/S6_83b_WORKBENCH_PROPOSALS_SPEC_zh_TW.md, I1-I7 A): a program proposes a change of a file in a folder
/// where the person let it (可以提修改), or a new file. Nothing is written here: the change waits in <see cref="Files"/> until the person
/// presses 同意 in the 工作台, which writes it the way a save does (the file as it was goes to Local History first).</summary>
public sealed partial class AiLinkHost
{
    /// <summary>Folders the 工作台 never writes in (as HumanWorkspaceFileService): the change could never be accepted.</summary>
    private static readonly IReadOnlySet<string> NotWritten = AiFolderFiles.NotWritten;

    private string Propose(AiPairing p, JsonObject args)
    {
        var files = Files ?? throw new No("Leaf Studio cannot take proposed changes now.");
        var scope = p.Scope;
        var now = _clock.GetUtcNow();
        string path = Must(args, "path");
        string? baseStamp = (string?)(args["base_sha256"] as JsonValue) is { Length: > 0 } b ? b.Trim() : null;
        string? content = args["content"] is JsonValue cv && cv.TryGetValue<string>(out var c) ? c : null;
        var edits = args["edits"] as JsonArray;
        string why = ((string?)(args["why"] as JsonValue) ?? "").Trim();
        if (why.Length > 500) why = why[..500];
        if (content is null == (edits is null)) throw new No("Give edits or content (one of them).");

        // where: an existing file inside its folders, or a new one in a folder there
        string real;
        bool exists = File.Exists(path) || Directory.Exists(path);
        if (exists)
        {
            if (Directory.Exists(path)) throw new No("A folder: give a file.");
            real = Inside(path, scope, file: true);
        }
        else
        {
            if (path.Length > 1024 || !Path.IsPathFullyQualified(path) || Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(path)) is not { } parent)
                throw new No("Give a full path inside a folder you may read (leaf_scope).");
            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Bad(name)) throw new No(Secret);
            string folderReal = Inside(parent, scope);
            if (!Directory.Exists(folderReal)) throw new No("No such folder: " + parent);
            real = Path.Combine(folderReal, name);
            if (File.Exists(real) || Directory.Exists(real)) throw new No("It is there already: read it, then propose edits.");
            if (edits is not null) throw new No("A new file: give its content.");
        }
        string root = scope.Folders.Where(f => Under(real, f)).OrderByDescending(f => f.Length).First();
        if (scope.EditUntil(root, now) is null)
            throw new No("You may only read in " + root + ". Ask the person with " + AiLinkContract.FolderRequestTool + ".");
        if (Path.GetRelativePath(root, real).Split(Path.DirectorySeparatorChar).SkipLast(1).Any(NotWritten.Contains))
            throw new No("Leaf Studio's 工作台 does not write in .git, bin or obj folders.");

        // what it is now: UTF-8 text, the version that was read (S6.LH5: AiFolderFiles, as it was here)
        string text = "", eol = "\n";
        string? stamp = null;
        if (exists) (text, eol, stamp) = Do(() => AiFolderFiles.Current(real, baseStamp));
        else if (baseStamp is not null) throw new No("There is no such file: leave base_sha256 out for a new file.");
        string after = Do(() => AiFolderFiles.After(text, eol, exists, content, edits));

        var proposal = new AiFileProposal(Guid.NewGuid(), p.Id, p.Name, root, real, stamp, why, now);
        if (!files.Add(proposal, after)) throw new No("Too much already waits for the person in " + root + " (" + AiFileProposalStore.MostWaiting + "). Wait until they have decided.");
        // the person made the folder read-only (or took it back) while this was checked: then it does not wait either
        if (Find(p.Id)?.Scope is not { } still || !still.Folders.Contains(root, StringComparer.OrdinalIgnoreCase) || still.EditUntil(root, _clock.GetUtcNow()) is null)
        {
            files.Void(x => x.Id == proposal.Id, "the person made the folder read-only", _clock.GetUtcNow());
            throw new No("The person made " + root + " read-only meanwhile.");
        }
        return "Sent to the person: proposal " + proposal.Id.ToString("D") + " for " + real + (exists ? "" : " (a new file)")
            + ". Nothing is changed until they press 同意 in Leaf Studio's 工作台. leaf_file_proposals tells what they decided.";
    }

    private string Proposals(AiPairing p)
    {
        var mine = (Files?.All() ?? []).Where(x => x.Pairing == p.Id).OrderByDescending(x => x.Made).Take(50).ToList();
        if (mine.Count == 0) return "You have proposed no changes of files.";
        var sb = new StringBuilder();
        foreach (var x in mine)
        {
            sb.Append(x.Id.ToString("D")).Append("  ").Append(x.State.ToString().ToLowerInvariant()).Append("  ").Append(x.Path)
                .Append("  proposed ").Append(x.Made.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            if (x.Decided is { } d) sb.Append(", ").Append(x.State == AiProposalState.Void ? "void " : "decided ").Append(d.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            if (x.Note is { Length: > 0 } note) sb.Append(" (").Append(note).Append(')');
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
