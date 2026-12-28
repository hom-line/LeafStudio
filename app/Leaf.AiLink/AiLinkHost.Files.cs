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
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Folders the 工作台 never writes in (as HumanWorkspaceFileService): the change could never be accepted.</summary>
    private static readonly HashSet<string> NotWritten = new(StringComparer.OrdinalIgnoreCase) { ".git", "bin", "obj" };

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

        // what it is now: UTF-8 text, the version that was read
        string text = "", eol = "\n";
        string? stamp = null;
        if (exists)
        {
            var info = new FileInfo(real);
            if (info.Length > 4 * AiLinkContract.MaxProposed) throw new No("Too large: Leaf Studio takes changes of files up to " + AiLinkContract.MaxProposed / 1024 + " KB.");
            byte[] bytes = File.ReadAllBytes(real);
            Same(real);
            stamp = Convert.ToHexString(SHA256.HashData(bytes));
            if (baseStamp is null || !string.Equals(baseStamp, stamp, StringComparison.OrdinalIgnoreCase))
                throw new No("The file is not as you read it" + (baseStamp is null ? " (base_sha256 is missing)" : "") + ": read it again with leaf_read_file and give its sha256.");
            if (Array.IndexOf(bytes, (byte)0) >= 0) throw new No("Leaf Studio only changes UTF-8 text files.");
            int skip = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? 3 : 0;
            try { text = StrictUtf8.GetString(bytes, skip, bytes.Length - skip); }
            catch (DecoderFallbackException) { throw new No("Leaf Studio only changes UTF-8 text files."); }
            if (text.Contains("\r\n", StringComparison.Ordinal)) eol = "\r\n";
        }
        else if (baseStamp is not null) throw new No("There is no such file: leave base_sha256 out for a new file.");

        // the line ends of the file, whatever the program sent
        string Norm(string s)
        {
            s = s.Replace("\r\n", "\n", StringComparison.Ordinal);
            return eol == "\r\n" ? s.Replace("\n", "\r\n", StringComparison.Ordinal) : s;
        }
        string after;
        if (content is not null)
        {
            // Leaf Studio hid parts of it from the program: the whole file from the program would lose them
            if (exists && AiLinkContract.Mask(text) != text) throw new No("Leaf Studio hid parts of this file from you: propose edits, not the whole file.");
            after = Norm(content);
        }
        else
        {
            after = text;
            int n = 0;
            foreach (var e in edits!)
            {
                n++;
                if (e is not JsonObject o || o["old"] is not JsonValue ov || !ov.TryGetValue<string>(out var old) || o["new"] is not JsonValue nv || !nv.TryGetValue<string>(out var @new))
                    throw new No("Edit " + n + ": give old and new.");
                if (old.Length == 0) throw new No("Edit " + n + ": old is empty.");
                string from = Norm(old), to = Norm(@new);
                int at = after.IndexOf(from, StringComparison.Ordinal);
                if (at < 0) throw new No("Edit " + n + ": old is not in the file" + (old.Contains(AiLinkContract.Hidden, StringComparison.Ordinal) ? " (" + AiLinkContract.Hidden + " stands for something hidden: leave it out)" : "") + ". Read it again.");
                if (after.IndexOf(from, at + 1, StringComparison.Ordinal) >= 0) throw new No("Edit " + n + ": old is in the file more than once: give more of the text around it.");
                after = after[..at] + to + after[(at + from.Length)..];
            }
        }
        // what was hidden from it cannot come back as the word that hid it
        if (CountOf(after, AiLinkContract.Hidden) > CountOf(text, AiLinkContract.Hidden))
            throw new No(AiLinkContract.Hidden + " stands for something Leaf Studio hid from you: it cannot be written. Leave it out of your change.");
        if (exists && after == text) throw new No("This changes nothing.");
        int size;
        try { size = StrictUtf8.GetByteCount(after); }
        catch (EncoderFallbackException) { throw new No("The text has letters that cannot be written as UTF-8."); }
        if (size > AiLinkContract.MaxProposed) throw new No("Too large: a changed file may have at most " + AiLinkContract.MaxProposed / 1024 + " KB.");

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

    private static int CountOf(string text, string word)
    {
        int n = 0;
        for (int at = text.IndexOf(word, StringComparison.Ordinal); at >= 0; at = text.IndexOf(word, at + word.Length, StringComparison.Ordinal)) n++;
        return n;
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
