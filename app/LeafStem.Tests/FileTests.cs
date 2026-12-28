using System.Text;
using LeafStem.Core.Security;
using LeafStem.Engine.History;
using LeafStem.Orchestrator.Workspace;

namespace LeafStem.Tests;

/// <summary>ST7, ST8: how the person's own files are saved (F3 A).</summary>
internal static class FileTests
{
    public static async Task Saving()
    {
        using var temp = new TempFolder();
        string work = temp.Folder("work"), file = Path.Combine(work, "note.md");
        var history = new LocalHistoryService(temp.Folder("stem", "history"));
        var service = new HumanWorkspaceFileService(new ReadOnlySourceGuard(), history);

        // the first save of a file that was there before keeps what it held, byte for byte
        byte[] first = [0xEF, 0xBB, 0xBF, .. "舊的\r\n"u8];
        byte[] second = [0xEF, 0xBB, 0xBF, .. "新的\r\n"u8];
        await File.WriteAllBytesAsync(file, first);
        var opened = await HumanWorkspaceFileService.OpenFileAsync(work, file);
        Assert.Equal("舊的\r\n", opened.Text);
        Assert.Null(opened.ReadOnlyReason);
        string stamp = await service.SaveFileAsync(work, file, "新的\r\n", opened.Stamp);
        Assert.Equal<byte>(second, await File.ReadAllBytesAsync(file));
        var kept = Assert.Single(history.GetSnapshots(file));
        Assert.Equal<byte>(first, history.ReadSnapshotBytes(file, kept.SnapshotId));

        // the same text again: nothing to keep
        stamp = await service.SaveFileAsync(work, file, "新的\r\n", stamp);
        Assert.Single(history.GetSnapshots(file));

        // putting it back is a save too
        stamp = await service.RestoreSnapshotAsync(work, file, kept.SnapshotId, humanConfirmed: true, stamp);
        Assert.Equal<byte>(first, await File.ReadAllBytesAsync(file));
        Assert.Equal("新的\r\n", history.ReadSnapshotContent(history.GetSnapshots(file)[0]));

        // no snapshot, no save: Local History cannot write, or there is none
        string blocked = Path.Combine(temp.Root, "blocked");
        await File.WriteAllTextAsync(blocked, "a file where the folder should be");
        var noHistory = new HumanWorkspaceFileService(null, new LocalHistoryService(blocked));
        await Refused(() => noHistory.SaveFileAsync(work, file, "x", stamp));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new HumanWorkspaceFileService().SaveFileAsync(work, file, "x", stamp));
        Assert.Equal<byte>(first, await File.ReadAllBytesAsync(file));

        // it fails in the middle, or the file is held by another program: the file is whole and nothing is left beside it
        service.BeforeReplace = () => throw new InvalidDataException("power cut");
        await Assert.ThrowsAsync<InvalidDataException>(() => service.SaveFileAsync(work, file, "x", stamp));
        service.BeforeReplace = null;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            await Refused(() => service.SaveFileAsync(work, file, "x", stamp));
        Assert.Equal<byte>(first, await File.ReadAllBytesAsync(file));
        Assert.Equal(file, Assert.Single(Directory.GetFileSystemEntries(work)));

        // Windows takes the old file away and fails before the new one has its name: the new text is there, the old one is a snapshot
        var swap = service.Swap;
        service.Swap = (_, to) =>
        {
            File.Delete(to);
            throw new IOException("half way");
        };
        stamp = await service.SaveFileAsync(work, file, "新的\r\n", stamp);
        service.Swap = swap;
        Assert.Equal<byte>(second, await File.ReadAllBytesAsync(file));
        Assert.Equal<byte>(first, history.ReadSnapshotBytes(file, history.GetSnapshots(file)[0].SnapshotId));

        // who hears of a save may save again; the stamp is the one of the file
        int heard = 0;
        service.FileSaved += (_, _) =>
        {
            if (heard++ == 0) service.SaveFileAsync(work, file, "三\r\n", stamp).Wait(5000);
        };
        stamp = await service.SaveFileAsync(work, file, "新的\r\n", stamp);
        Assert.Equal(2, heard);
        Assert.Equal("三\r\n", (await HumanWorkspaceFileService.OpenFileAsync(work, file)).Text);

        // a clock set back does not make the newest snapshot the oldest
        string list = Path.Combine(history.GetBucketDirectory(file), "manifest.json");
        await File.WriteAllTextAsync(list, (await File.ReadAllTextAsync(list)).Replace("\"TimestampUtc\": \"2", "\"TimestampUtc\": \"3"));
        var few = new LocalHistoryService(history.StorageRoot, 2);
        var last = few.RecordSnapshot(file, "last"u8.ToArray(), "x");
        Assert.Equal(last.SnapshotId, few.GetSnapshots(file)[0].SnapshotId);
        Assert.Equal(2, few.GetSnapshots(file).Count);
    }

    /// <summary>Windows says no in one of two ways.</summary>
    private static async Task Refused(Func<Task> save)
    {
        try { await save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        Assert.Fail("it was saved");
    }

    public static async Task Limits()
    {
        using var temp = new TempFolder();
        string work = temp.Folder("work"), outside = temp.Folder("outside"), git = temp.Folder("work", ".git");
        var service = new HumanWorkspaceFileService(null, new LocalHistoryService(temp.Folder("stem")));
        string secret = Path.Combine(outside, "secret.txt");
        await File.WriteAllTextAsync(secret, "outside");

        // links out of the workspace and into .git; another name of .git; another stream of a file
        await ProcessTests.Link(Path.Combine(work, "out"), outside);
        await ProcessTests.Link(Path.Combine(work, "g"), git);
        foreach (string path in (string[])[@"out\secret.txt", @"out\new.txt", @"out\deep\new.txt", @"g\config", @".git::$INDEX_ALLOCATION\config", "a.txt:b"])
        {
            string target = Path.Combine(work, path);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.SaveFileAsync(work, target, "evil", null));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => HumanWorkspaceFileService.OpenFileAsync(work, target));
        }
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.CreateFileAsync(work, Path.Combine(work, "out"), "new.txt"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.CreateFolderAsync(work, Path.Combine(work, "out"), "new"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.RenameItemAsync(work, Path.Combine(work, "out", "secret.txt"), "b.txt"));
        Assert.Equal("outside", await File.ReadAllTextAsync(secret));
        Assert.Single(Directory.GetFileSystemEntries(outside));
        Assert.Empty(Directory.GetFileSystemEntries(git));

        // Big5 and UTF-16: shown, not saved
        byte[][] others = [[0xA4, 0xA4, 0xA4, 0xE5, 0x0A], [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("中文\n")], Encoding.Unicode.GetBytes("plain\n")];
        foreach (byte[] bytes in others)
        {
            string file = Path.Combine(work, "old.txt");
            await File.WriteAllBytesAsync(file, bytes);
            var opened = await HumanWorkspaceFileService.OpenFileAsync(work, file);
            Assert.NotNull(opened.ReadOnlyReason);
            await Assert.ThrowsAsync<NotUtf8Exception>(() => service.SaveFileAsync(work, file, "x", opened.Stamp));
            Assert.Equal<byte>(bytes, await File.ReadAllBytesAsync(file));
        }

        // another program changed, deleted or made the file after it was opened, also while it is being saved
        string shared = Path.Combine(work, "shared.txt");
        await File.WriteAllTextAsync(shared, "one");
        string? stamp = (await HumanWorkspaceFileService.OpenFileAsync(work, shared)).Stamp;
        await File.WriteAllTextAsync(shared, "two");
        await Assert.ThrowsAsync<FileChangedOutsideException>(() => service.SaveFileAsync(work, shared, "mine", stamp));
        await Assert.ThrowsAsync<FileChangedOutsideException>(() => service.SaveFileAsync(work, shared, "mine", null));
        Assert.Equal("two", await File.ReadAllTextAsync(shared));
        stamp = (await HumanWorkspaceFileService.OpenFileAsync(work, shared)).Stamp;
        service.BeforeReplace = () => File.WriteAllText(shared, "three");
        await Assert.ThrowsAsync<FileChangedOutsideException>(() => service.SaveFileAsync(work, shared, "mine", stamp));
        Assert.Equal("three", await File.ReadAllTextAsync(shared));
        string made = Path.Combine(work, "made.txt");
        service.BeforeReplace = () => File.WriteAllText(made, "theirs");
        await Assert.ThrowsAsync<IOException>(() => service.SaveFileAsync(work, made, "mine", null));
        Assert.Equal("theirs", await File.ReadAllTextAsync(made));
        service.BeforeReplace = null;
        File.Delete(shared);
        await Assert.ThrowsAsync<FileChangedOutsideException>(() => service.SaveFileAsync(work, shared, "mine", stamp));
        Assert.False(File.Exists(shared));
        Assert.DoesNotContain(Directory.GetFiles(work), f => f.EndsWith(".leaf-tmp", StringComparison.Ordinal));
    }
}
