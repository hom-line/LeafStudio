using System.Text.Json;

namespace DuplexScanPDF.Notes.Edit;

/// <summary>One note in a restore point. Status: COPIED (copy taken, not written yet), WRITTEN, UNCHANGED,
/// FAILED (write or check failed; the file may or may not have changed — see NewSha256), NOT_WRITTEN
/// (stopped before this file), RESTORED, RESTORE_REFUSED.</summary>
public sealed class RestoreItem
{
    public string Path { get; set; } = "";
    public string Copy { get; set; } = "";
    public string OldSha256 { get; set; } = "";
    public string? NewSha256 { get; set; }
    public string Status { get; set; } = "COPIED";
    public string? Error { get; set; }
}

public sealed class RestoreManifest
{
    public string Format { get; set; } = RestorePointStore.FormatName;
    public DateTimeOffset CreatedUtc { get; set; }
    public string Reason { get; set; } = "";
    public List<RestoreItem> Items { get; set; } = [];
}

public sealed class RestorePoint
{
    public string Directory { get; }
    public RestoreManifest Manifest { get; }
    internal RestorePoint(string directory, RestoreManifest manifest) { Directory = directory; Manifest = manifest; }
    public string ManifestPath => System.IO.Path.Combine(Directory, "manifest.json");

    internal void Save() =>
        SafeFiles.WriteAtomic(ManifestPath, s => JsonSerializer.Serialize(s, Manifest, RestorePointStore.Json));
}

public sealed record RestoreResult(string Path, string Status, string? Why, string? ConflictCopyPath = null)
{
    /// <summary>S4.10 R6: <see cref="Why"/> with its text key, for the English interface (null when there is no
    /// message, or the message is an exception's own text).</summary>
    public NoteMessage? Text { get; init; }

    /// <summary>
    /// Explicit 3-parameter constructor providing source and binary backward compatibility for callers
    /// expecting the pre-Q18 3-parameter signature.
    /// </summary>
    public RestoreResult(string path, string status, string? why) : this(path, status, why, null) { }

    /// <summary>
    /// Explicit 3-parameter Deconstruct providing source backward compatibility for (Path, Status, Why) deconstruction.
    /// </summary>
    public void Deconstruct(out string path, out string status, out string? why)
    {
        path = Path;
        status = Status;
        why = Why;
    }
}

/// <summary>NC-D4 restore points (N3): before the notes centre changes an existing note, a copy of the
/// file goes to <c>&lt;data&gt;\restore\&lt;yyyyMMdd_HHmmss&gt;\</c> with a manifest (path, old SHA-256,
/// new SHA-256, status). Nothing here deletes anything: old points are only listed (<see cref="Excess"/>)
/// so the user can move them to <c>_to_delete\</c>.</summary>
public sealed class RestorePointStore
{
    public const string FormatName = "dsp.notes-restore/1";
    /// <summary>NC-D4: keep the newest 20; above that the screen suggests moving old ones to _to_delete.</summary>
    public const int Keep = 20;
    internal static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    public string Root { get; }

    /// <summary>Test hook: global pre-replace observer for RestoreAsync and other UI flows.</summary>
    internal static Action<string>? GlobalBeforeReplace = null;

    public RestorePointStore(string root) => Root = System.IO.Path.GetFullPath(root);

    /// <summary>Copy every file (checking each copy has the expected SHA-256) and write the manifest.
    /// Throws InvalidDataException("NOTE_CHANGED_SINCE_SCAN") when a file is not what the index saw.</summary>
    public RestorePoint Create(string reason, IReadOnlyList<(string Path, string Sha256)> files)
    {
        Directory.CreateDirectory(Root);
        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        string dir = System.IO.Path.Combine(Root, stamp);
        for (int n = 2; Directory.Exists(dir); n++) dir = System.IO.Path.Combine(Root, stamp + "_" + n);
        Directory.CreateDirectory(System.IO.Path.Combine(dir, "files"));
        var manifest = new RestoreManifest { CreatedUtc = DateTimeOffset.UtcNow, Reason = reason };
        var point = new RestorePoint(dir, manifest);
        for (int i = 0; i < files.Count; i++)
        {
            var (path, sha) = files[i];
            string copy = System.IO.Path.Combine("files", $"{i + 1:000}_{System.IO.Path.GetFileName(path)}");
            string full = System.IO.Path.Combine(dir, copy);
            File.Copy(path, full, overwrite: false);
            if (!string.Equals(SafeFiles.Sha256Hex(full), sha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("NOTE_CHANGED_SINCE_SCAN");
            manifest.Items.Add(new RestoreItem { Path = System.IO.Path.GetFullPath(path), Copy = copy, OldSha256 = sha.ToUpperInvariant() });
        }
        point.Save();
        return point;
    }

    /// <summary>Restore points, newest first.</summary>
    public IReadOnlyList<string> List() =>
        !Directory.Exists(Root) ? [] :
        Directory.EnumerateDirectories(Root)
            .Where(d => File.Exists(System.IO.Path.Combine(d, "manifest.json")))
            .OrderByDescending(d => System.IO.Path.GetFileName(d), StringComparer.Ordinal).ToList();

    /// <summary>Points beyond the newest <see cref="Keep"/> (to suggest moving to _to_delete; never deleted here).</summary>
    public IReadOnlyList<string> Excess() => List().Skip(Keep).ToList();

    public static RestorePoint Open(string directory)
    {
        string path = System.IO.Path.Combine(directory, "manifest.json");
        var manifest = JsonSerializer.Deserialize<RestoreManifest>(SafeFiles.ReadBounded(path, 4 * 1024 * 1024), Json)
                       ?? throw new InvalidDataException("RESTORE_MANIFEST_INVALID");
        if (manifest.Format != FormatName) throw new InvalidDataException("RESTORE_MANIFEST_INVALID");
        return new RestorePoint(System.IO.Path.GetFullPath(directory), manifest);
    }

    /// <summary>Put back the copies of files this point changed. A file is restored only when it is still
    /// exactly what the notes centre wrote (current SHA-256 = NewSha256); a file already back to the old
    /// content is left; anything else (changed again since) is refused and listed.</summary>
    /// <param name="beforeReplace">Test hook: invoked just before File.Replace in SafeFiles.WriteAtomic.</param>
    public IReadOnlyList<RestoreResult> Restore(RestorePoint point, Action<string>? beforeReplace = null)
    {
        var results = new List<RestoreResult>();
        foreach (var item in point.Manifest.Items)
        {
            if (item.Status is "COPIED" or "NOT_WRITTEN" or "UNCHANGED" or "RESTORED")
            {
                results.Add(new RestoreResult(item.Path, "NOT_NEEDED", null));
                continue;
            }
            string copy = System.IO.Path.Combine(point.Directory, item.Copy);
            string current = File.Exists(item.Path) ? SafeFiles.Sha256Hex(item.Path) : "";
            if (string.Equals(current, item.OldSha256, StringComparison.OrdinalIgnoreCase))
            {
                item.Status = "RESTORED";
                results.Add(new RestoreResult(item.Path, "NOT_NEEDED", null));
                continue;
            }
            if (item.NewSha256 is null || !string.Equals(current, item.NewSha256, StringComparison.OrdinalIgnoreCase))
            {
                item.Status = "RESTORE_REFUSED";
                item.Error = "CHANGED_AFTER_WRITE";
                results.Add(new RestoreResult(item.Path, "REFUSED", "檔案在寫入後又被改過，沒有還原。") { Text = NoteMessage.Of("core.restore.changed", "檔案在寫入後又被改過，沒有還原。") });
                continue;
            }
            if (!string.Equals(SafeFiles.Sha256Hex(copy), item.OldSha256, StringComparison.OrdinalIgnoreCase))
            {
                item.Status = "RESTORE_REFUSED";
                item.Error = "COPY_DAMAGED";
                results.Add(new RestoreResult(item.Path, "REFUSED", "恢復點裡的複本不完整，沒有還原。") { Text = NoteMessage.Of("core.restore.incomplete", "恢復點裡的複本不完整，沒有還原。") });
                continue;
            }

            string tempBackup = item.Path + "." + Guid.NewGuid().ToString("N") + ".bak";
            try
            {
                SafeFiles.WriteAtomic(item.Path, s => { using var src = File.OpenRead(copy); src.CopyTo(s); },
                    tmp =>
                    {
                        if (!string.Equals(SafeFiles.Sha256Hex(tmp), item.OldSha256, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("RESTORE_VERIFY_FAILED");
                        var hook = beforeReplace ?? GlobalBeforeReplace;
                        hook?.Invoke(item.Path);
                    },
                    backupPath: tempBackup);

                if (File.Exists(tempBackup))
                {
                    string backupSha = SafeFiles.Sha256Hex(tempBackup);
                    if (string.Equals(backupSha, current, StringComparison.OrdinalIgnoreCase))
                    {
                        // No conflict: move tempBackup to standard .bak
                        File.Move(tempBackup, item.Path + ".bak", overwrite: true);
                        item.Status = "RESTORED";
                        results.Add(new RestoreResult(item.Path, "RESTORED", null));
                    }
                    else
                    {
                        // Case B conflict during restore: another program wrote right before replacement
                        try
                        {
                            string conflictCopy = NoteTextWriter.MoveToConflictCopy(tempBackup, item.Path);
                            item.Status = "RESTORED";
                            string conflictName = System.IO.Path.GetFileName(conflictCopy);
                            results.Add(new RestoreResult(item.Path, "RESTORED_WITH_CONFLICT",
                                $"另一個程式剛好也存了這篇筆記。目前檔案已還原；另一個版本已另存為「{conflictName}」，請比較後刪掉其中一份。",
                                conflictCopy)
                            {
                                Text = NoteMessage.Of("core.restore.conflict",
                                    $"另一個程式剛好也存了這篇筆記。目前檔案已還原；另一個版本已另存為「{conflictName}」，請比較後刪掉其中一份。", conflictName),
                            });
                        }
                        catch (Exception moveEx)
                        {
                            string backupName = System.IO.Path.GetFileName(tempBackup);
                            item.Status = "RESTORE_FAILED";
                            item.Error = $"衝突副本改名失敗，備份檔保留在「{backupName}」: {moveEx.Message}";
                            results.Add(new RestoreResult(item.Path, "FAILED", item.Error));
                        }
                    }
                }
                else
                {
                    item.Status = "RESTORED";
                    results.Add(new RestoreResult(item.Path, "RESTORED", null));
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                item.Status = "RESTORE_FAILED";
                item.Error = ex.GetType().Name + ": " + ex.Message;
                results.Add(new RestoreResult(item.Path, "FAILED", ex.Message));
            }
        }
        point.Save();
        return results;
    }
}
