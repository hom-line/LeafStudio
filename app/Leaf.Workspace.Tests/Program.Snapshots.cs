using System.Text.RegularExpressions;
using Leaf.Artifacts;
using Leaf.Contracts;
using Leaf.Registry;

namespace Leaf.Workspace.Tests;

/// <summary>S6.14 WS45-WS50: registered source snapshots.</summary>
internal static partial class Program
{
    private static (RootInfo Root, SourceInfo Source, string Path) SnapshotSource(WorkspaceService s)
    {
        var w = Ok(s.CreateWorkspace("W"), "workspace");
        var p = Ok(s.CreateProject(w.Id, null, "P"), "project");
        string folder = NewDir("snapshot-source");
        string path = Path.Combine(folder, "source.pdf");
        File.WriteAllText(path, "%PDF-1.4 fixture");
        var root = Ok(s.AddFolder(p.Id, folder), "register folder");
        return (root, Ok(s.RegisterSource(p.Id, root.Id, "source.pdf"), "register source"), path);
    }

    private static int SnapshotArtifactCount(WorkspaceService s, SourceInfo source) =>
        Ok(s.Content(source.ProjectId), "project content").Artifacts.Count;

    private static void WS45Snapshot()
    {
        var (s, _, _) = Open();
        using var service = s;
        var (_, source, path) = SnapshotSource(s);
        string sha = Sha(path);
        long length = new FileInfo(path).Length;
        var modified = File.GetLastWriteTimeUtc(path);

        var artifact = Ok(s.Snapshots.Snapshot(source.Id), "make snapshot");
        Eq(source.Sha256, artifact.Sha256, "registered SHA-256");
        Eq(sha, artifact.Sha256, "original SHA-256");
        Eq("application/pdf", artifact.MediaType, "media type");
        Eq(ArtifactState.Ready, artifact.State, "ready without review");

        using var seed = new Seed(s);
        var lineage = Ok(seed.Art.GetArtifactLineage(Me, artifact.Id), "lineage");
        Eq(1, lineage.Count, "one lineage entry");
        Eq(source.Id, lineage[0].Source!.Id, "registered source");
        Eq(Relation.DerivedFrom, lineage[0].Link.Relation, "derived from source");
        Eq(sha, Sha(path), "original SHA-256 unchanged");
        Eq(length, new FileInfo(path).Length, "original length unchanged");
        Eq(modified, File.GetLastWriteTimeUtc(path), "original last-write time unchanged");
    }

    private static void WS46Snapshot()
    {
        var (s, _, _) = Open();
        using var service = s;
        var (_, source, _) = SnapshotSource(s);
        var first = Ok(s.Snapshots.Snapshot(source.Id), "first snapshot");
        int count = SnapshotArtifactCount(s, source);
        Eq(first.Id, Ok(s.Snapshots.Snapshot(source.Id), "reuse").Id, "same artifact");
        Eq(count, SnapshotArtifactCount(s, source), "same artifact count");

        // Claude (review of Codex's ask 2): a file only touched (same content, a newer time) is still the registered version
        var (s2, _, _) = Open();
        using var service2 = s2;
        var (_, touched, path) = SnapshotSource(s2);
        File.SetLastWriteTimeUtc(path, touched.ModifiedAt.UtcDateTime.AddMinutes(5));
        var t = Ok(s2.Snapshots.Snapshot(touched.Id), "a touched file is still the registered version");
        Eq(touched.Sha256, t.Sha256, "touched: same content");
        Eq(t.Id, Ok(s2.Snapshots.Snapshot(touched.Id), "touched, again").Id, "touched: reused");
    }

    private static void WS47Snapshot()
    {
        var (s, _, _) = Open();
        using var service = s;
        var (root, source, path) = SnapshotSource(s);
        File.WriteAllText(path, "%PDF-1.4 updated");
        File.SetLastWriteTimeUtc(path, source.ModifiedAt.UtcDateTime.AddMinutes(1));
        Code(LeafErrors.FileChanged, s.Snapshots.Snapshot(source.Id), "changed before snapshot", "source_changed");
        Eq(0, SnapshotArtifactCount(s, source), "no artifact recorded");

        File.SetLastWriteTimeUtc(path, source.ModifiedAt.UtcDateTime);
        Eq(source.Length, new FileInfo(path).Length, "same length as registered");
        Code(LeafErrors.FileChanged, s.Snapshots.Snapshot(source.Id), "same metadata but different content", "source_changed");
        Eq(0, SnapshotArtifactCount(s, source), "hash mismatch records no artifact");

        File.SetLastWriteTimeUtc(path, source.ModifiedAt.UtcDateTime.AddMinutes(1));
        var next = Ok(s.RegisterSource(source.ProjectId, root.Id, "source.pdf"), "register update");
        var before = Ok(s.Snapshots.Snapshot(next.Id), "snapshot updated source");
        int count = SnapshotArtifactCount(s, next);
        File.AppendAllText(path, "\nnew revision");
        File.SetLastWriteTimeUtc(path, next.ModifiedAt.UtcDateTime.AddMinutes(1));
        Code(LeafErrors.FileChanged, s.Snapshots.Snapshot(next.Id), "changed after snapshot", "source_changed");
        Eq(count, SnapshotArtifactCount(s, next), "no extra artifact recorded");

        var latest = Ok(s.RegisterSource(next.ProjectId, root.Id, "source.pdf"), "register new version");
        Eq(next.Version + 1, latest.Version, "next source version");
        var after = Ok(s.Snapshots.Snapshot(latest.Id), "snapshot new version");
        True(before.Id != after.Id, "different snapshot for new source version");
    }

    private static void WS48Snapshot()
    {
        var (s, _, _) = Open();
        using var service = s;
        var (root, source, path) = SnapshotSource(s);
        File.Move(path, Path.Combine(NewDir("removed-source"), "source.pdf"));
        Code(LeafErrors.FileChanged, s.Snapshots.Snapshot(source.Id), "source missing from registered path", "source_changed");
        Code(LeafErrors.RegistryNotFound, s.Snapshots.Snapshot(LeafIds.New<SourceId>()), "unknown source", "source");

        using var seed = new Seed(s);
        Code(LeafErrors.RegistryNotFound, seed.Reg.ResolveRootFor(Bob, root.Id, Permission.Read), "Bob cannot read the other project's folder", "root");
        Code(LeafErrors.RegistryNotFound, seed.Art.GetSource(Bob, source.Id), "Bob cannot read the other project's source", "source");
    }

    private static void WS49Snapshot()
    {
        var (s, home, _) = Open();
        using var service = s;
        var (_, source, path) = SnapshotSource(s);
        string snapshots = Path.Combine(home, "work", "snapshots");

        using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Code(LeafErrors.SourceUnstable, s.Snapshots.Snapshot(source.Id), "exclusive source handle", "cannot_read");
        True(!Directory.Exists(snapshots) || !Directory.EnumerateFiles(snapshots, "*.tmp").Any(), "no temporary file after read failure");

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Code(LeafErrors.SourceUnstable, s.Snapshots.Snapshot(source.Id, cancelled.Token), "already cancelled", "cancelled");
        True(!Directory.Exists(snapshots) || !Directory.EnumerateFiles(snapshots, "*.tmp").Any(), "no temporary file after cancellation");

        File.WriteAllText(path, "%PDF-1.4 changed");
        File.SetLastWriteTimeUtc(path, source.ModifiedAt.UtcDateTime);
        Code(LeafErrors.FileChanged, s.Snapshots.Snapshot(source.Id), "changed bytes after temp creation", "source_changed");
        True(Directory.Exists(snapshots), "copy reached temporary folder");
        True(!Directory.EnumerateFiles(snapshots, "*.tmp").Any(), "no temporary file after hash mismatch");
    }

    private static void WS50Snapshot()
    {
        string source = File.ReadAllText(Path.Combine(_repo, "app", "Leaf.Workspace", "SourceSnapshots.cs"));
        string[] forbidden = [
            "File.Write", "File.Move", "File.SetLastWriteTime",
            "Thread" + "(", "Task" + ".Run", "Timer", ".Submit(", ".Start(", ".RunNode(", ".RunStep(", ".CreateTask(",
            ".ClaimNext(", ".Advance(", ".AcceptHandoff(", ".SaveRevision(", "Ava" + "lonia", "Dispatcher",
            "APP" + "DATA", "Special" + "Folder", "test" + "_notes", "Notes" + ".Core", "engine" + "\\bin",
            "Dsp" + "Engine.exe", "DuplexScan" + "PDF", "GetEnvironment" + "Variable",
            "Http" + "Client", "Web" + "Client", "Web" + "Request", "Tcp" + "Client", "Sock" + "et", "System" + ".Net",
            "Dns" + ".", "Uri" + "Builder", "ht" + "tp:", "ht" + "tps:",
            "Process" + ".Start", "Process" + "StartInfo", "System.Diagnostics." + "Process", "cmd" + ".exe", "power" + "shell"
        ];
        foreach (string word in forbidden)
            True(!source.Contains(word, StringComparison.OrdinalIgnoreCase), "forbidden source text: " + word);

        // Claude (review): the copy is removed by DeleteOnClose, so Leaf.Workspace keeps its one File.Delete (WS24)
        Eq(0, Regex.Matches(source, @"\bFile\.Delete\s*\(").Count, "no deletion");
        True(source.Contains("Path.Combine(_s.BaseFolder, \"work\", \"snapshots\")", StringComparison.Ordinal) &&
            source.Contains("Path.Combine(folder, Guid.NewGuid().ToString(\"N\") + \".tmp\")", StringComparison.Ordinal), "temporary file comes from work/snapshots");
        Eq(1, Regex.Matches(source, @"\bFileMode\.Create\w*\b").Count, "only one file creation mode");
        Eq(1, Regex.Matches(source, @"\bFileAccess\.(Read)?Write\b").Count, "only one write access");
        True(source.Contains("new FileStream(candidate, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose)", StringComparison.Ordinal),
            "only a new temporary file, removed when closed, opens for writing");
        True(source.Contains("new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)", StringComparison.Ordinal),
            "source opens read-only");
        WS12Source();
    }
}
