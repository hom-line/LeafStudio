extern alias leafcore;

using Avalonia.Controls;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Projects;
using DuplexScanPDF.Shell.UI.Sync;
using leafcore::Leaf.Blocks;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.83w (spec _handoff/SYNC_S3_SPEC_zh_TW.md P1–P7, questions _handoff/S6_83w_QUESTIONS_zh_TW.md Q1–Q6 all A, the user
/// 2026-12-27): the 專案 page's projects through a sync folder (Leaf.Workspace.Tests WS112–WS117 has the two catalogs themselves).
/// Only the tests' own folders and a sync folder; nothing reaches the network.</summary>
internal static partial class Program
{
    /// <summary>A 1×1 PNG.</summary>
    private static readonly byte[] S683wPng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private sealed record S683wPc(string Base, string Temp, string Data, ProjectsSync Sync)
    {
        public string Catalog => Path.Combine(Base, "catalog", "leaf.sqlite");
        public string Backup => Path.Combine(Data, "_to_delete", "sync-test");
        public WorkspaceService Open() => WorkspaceService.Open(Base, Temp).Value;
        public ProjectsReport Run(ISyncFiles files, SyncStart? how = null) => Sync.Sync(files, how, Backup);
    }

    private static S683wPc S683wComputer(string tag)
    {
        string b = NewDir(tag + "-leaf"), t = NewDir(tag + "-temp"), d = NewDir(tag + "-data");
        var sync = new ProjectsSync(d)
        {
            DeviceName = tag,
            Open = create => !create && !File.Exists(Path.Combine(b, "catalog", "leaf.sqlite")) ? null : WorkspaceService.Open(b, t),
            CopyTitle = (title, _) => title + "（另一台）",
        };
        var st = sync.Load();
        st.On = true;
        sync.Save(st);
        return new(b, t, d, sync);
    }

    /// <summary>A workspace, a project with a folder holding a picture, a pinned note with two versions showing the picture.</summary>
    private static (ProjectId Project, NoteId Note, string Sha) S683wProject(S683wPc pc, string name)
    {
        using var s = pc.Open();
        var ws = s.CreateWorkspace("工作區").Value;
        var p = s.CreateProject(ws.Id, null, name).Value;
        string folder = NewDir(name + "-資料夾");
        File.WriteAllBytes(Path.Combine(folder, "圖.png"), S683wPng);
        var root = s.AddFolder(p.Id, folder).Value;
        var entry = s.Files(root.Id).Value.Entries.Single(e => e.Name == "圖.png");
        var picture = s.Notes.InsertImage(p.Id, root.Id, entry);
        True(picture.Ok, "the picture: " + picture.Failure);
        var n = s.Notes.Create(p.Id, "大綱", [NoteEditing.Paragraph(null, "第一版")]).Value;
        n = s.Notes.Save(n.Id, n.Revision, [NoteEditing.Paragraph(null, "第二版"), NoteEditing.Image(picture.Value.Id, "圖")]).Value;
        True(s.Notes.Pin(n.Id).Ok, "pinned");
        return (p.Id, n.Id, picture.Value.Sha256);
    }

    /// <summary>T931 (P1, P2 A): a project, its pinned note with both versions and its picture reach the other computer through the sync
    /// folder: one file per project and one per picture, sent once. Back and forth afterwards sends nothing.</summary>
    private static void T931ProjectsTravel()
    {
        var files = new FolderProvider(NewDir("t931-remote"));
        var a = S683wComputer("t931a");
        var b = S683wComputer("t931b");
        var (p, n, sha) = S683wProject(a, "論文");
        False(File.Exists(b.Catalog), "the other computer has no catalog yet");

        var ra = a.Run(files);
        Eq("1|0|0", $"{ra.Sent}|{ra.Projects}|{ra.Notes}", "sent the project");
        True(files.Get(ProjectsSync.FileOf(p)) is not null && files.Get(ProjectsSync.BlobOf(sha)) is not null && files.Get(ProjectsSync.ListFile) is not null,
            "its file, the picture and the list");
        var rb = b.Run(files);
        Eq("0|1|1|1", $"{rb.Sent}|{rb.Projects}|{rb.Notes}|{rb.Files}", "one project, its note and its picture came");
        using (var s = b.Open())
        {
            var c = s.Content(p).Value;
            Eq("大綱", c.Notes.Single().Title, "the note");
            Eq(2, s.Notes.History(n).Value.Count, "both versions");
            Eq(sha, c.Artifacts.Single().Sha256, "the picture");
            True(s.Notes.ReadImage(c.Artifacts.Single().Id).Ok, "the picture can be read here");
            Eq(1, c.Unlinked.Count, "its folder: not linked yet");
        }
        foreach (var _ in Enumerable.Range(0, 2))
        {
            var x = a.Run(files);
            var y = b.Run(files);
            Eq("0|0|0|0", $"{x.Sent}|{x.Projects}|{y.Sent}|{y.Projects}", "back and forth: nothing goes, nothing comes");
        }
        Eq(1, ProjectsSync.RemoteCount(files), "one project on the other side");
    }

    /// <summary>T932 (P7 A): the first sync with projects on both sides. 只用另一邊的: this computer's projects are copied to _to_delete
    /// first, the ones the other side lacks are archived and not sent. 只用這台的: the other side's are not taken. 合併: both.</summary>
    private static void T932ProjectsFirst()
    {
        foreach (var how in new[] { SyncStart.Cloud, SyncStart.This, SyncStart.Merge })
        {
            string tag = "t932" + how.ToString().ToLowerInvariant();
            var files = new FolderProvider(NewDir(tag + "-remote"));
            var a = S683wComputer(tag + "a");
            var b = S683wComputer(tag + "b");
            var (pa, _, _) = S683wProject(a, "甲的");
            var (pb, _, _) = S683wProject(b, "乙的");
            a.Run(files);
            var peek = b.Sync.Peek(files);
            True(peek.NeedsAsk, "both sides have projects: asked " + how);
            Eq("1|1|1|1", $"{peek.RemoteProjects}|{peek.RemoteNotes}|{peek.LocalProjects}|{peek.LocalNotes}", "the counts");
            var r = b.Run(files, how);
            using var s = b.Open();
            bool Has(ProjectId id) => s.Tree(true).Value.SelectMany(w => w.Projects).Any(x => x.Project.Id == id);
            bool Archived(ProjectId id) => s.Tree(true).Value.SelectMany(w => w.Projects).Single(x => x.Project.Id == id).Project.Archived;
            switch (how)
            {
                case SyncStart.Cloud:
                    Eq("1|1|0", $"{r.Projects}|{r.PutAway}|{r.Sent}", "took theirs, put mine away, sent nothing");
                    True(Has(pa) && Archived(pb), "mine archived, not deleted");
                    True(r.Backup is { } bk && File.Exists(Path.Combine(bk, "catalog", "leaf.sqlite")) && bk.StartsWith(b.Backup, StringComparison.Ordinal), "copied first: " + r.Backup);
                    True(files.Get(ProjectsSync.FileOf(pb)) is null, "mine never went");
                    Eq(0, b.Run(files).Sent, "and still does not");
                    break;
                case SyncStart.This:
                    Eq("0|1", $"{r.Projects}|{r.Sent}", "took nothing, sent mine");
                    False(Has(pa), "theirs not here");
                    Eq(0, b.Run(files).Projects, "and still not taken");
                    break;
                default:
                    Eq("1|1", $"{r.Projects}|{r.Sent}", "both");
                    True(Has(pa) && Has(pb) && !Archived(pb), "both here");
                    Eq(1, a.Run(files).Projects, "and the other computer gets mine");
                    break;
            }
        }
    }

    /// <summary>T933 (P5, P7 A): the project sync is off until ticked; a computer with no projects makes no catalog when nothing comes;
    /// a note open with changes not saved is left for next time.</summary>
    private static void T933ProjectsOffAndUnsaved()
    {
        var sync = new ProjectsSync(NewDir("t933-data"));
        False(sync.Load().On, "off by default");
        var files = new FolderProvider(NewDir("t933-remote"));
        var empty = S683wComputer("t933empty");
        var r = empty.Run(files);
        Eq("0|0", $"{r.Sent}|{r.Projects}", "nothing either way");
        False(File.Exists(empty.Catalog), "no catalog made");

        var a = S683wComputer("t933a");
        var b = S683wComputer("t933b");
        var (p, n, _) = S683wProject(a, "p");
        a.Run(files);
        b.Run(files);
        using (var s = a.Open())
        {
            var note = s.Notes.Open(n).Value;
            True(s.Notes.Save(n, note.Revision, [NoteEditing.Paragraph(null, "第三版")]).Ok, "a third version there");
        }
        a.Run(files);
        b.Sync.Unsaved = () => new HashSet<Guid> { n.Value };
        var held = b.Run(files);
        True(held.Skipped > 0, "the open note is left: " + held);
        using (var s = b.Open()) Eq(2, s.Notes.History(n).Value.Count, "not written");
        b.Sync.Unsaved = () => new HashSet<Guid>();
        var later = b.Run(files);
        Eq(1, later.Notes, "written next time");
        using (var s = b.Open()) Eq("第三版", s.Notes.TextOf(n).Value, "the third version");
        _ = p;
    }

    /// <summary>T934 (P7 A, screen): 同步內容 has 專案, off by default, with what goes; ticked and 同意, the sync says what came; the
    /// 專案 page lists the folder not linked yet with 連結資料夾…; no network.</summary>
    private static void T934ProjectsScreen()
    {
        var w = S683rOpen("t934", otherSide: false);
        try
        {
            var other = S683wComputer("t934other");
            var (p, _, _) = S683wProject(other, "從另一台來的");
            other.Run(new FolderProvider(w.Remote));

            Click415(w.Panel, SyncNames.Folder);
            var consent = Wait415(w.Panel, SyncNames.ContentsWindow);
            var projects = Need415<CheckBox>(consent, SyncNames.Projects);
            Eq(false, projects.IsChecked, "專案 off by default");
            projects.IsChecked = true;
            Click415(consent, SyncNames.Agree);
            string said = Message415(w.Panel);
            True(said.Contains("專案：送出 0 個；收到 1 個專案、1 篇專案筆記、1 個檔案。", StringComparison.Ordinal), "says what came: " + said);
            True(w.Vm.Sync!.Projects.Load().On, "ticked");
            using (var s = WorkspaceService.Open(w.Hooks.LeafBase!, w.Hooks.LeafTemp!).Value)
                Eq("從另一台來的", s.Content(p).Value.Overview.Project.Name, "the project is here");
            Eq(0, w.Hooks.Http.Calls.Count, "no network");
        }
        finally { Close(w.Window, w.Vm); }
    }

    /// <summary>T935 (P1 A): the 專案 page shows a folder from another computer as not linked yet, with 連結資料夾… (the folder picker
    /// answers); linked, it is a folder of the project.</summary>
    private static void T935ProjectsPageUnlinked()
    {
        string leaf = NewDir("t935-leaf");
        var other = S683wComputer("t935other");
        var (p, _, _) = S683wProject(other, "外來的");
        var files = new FolderProvider(NewDir("t935-remote"));
        other.Run(files);
        var here = new S683wPc(leaf, NewDir("t935-temp"), NewDir("t935-data"), new ProjectsSync(NewDir("t935-sync"))
        {
            Open = _ => WorkspaceService.Open(leaf, NewDir("t935-temp2")),
        });
        here.Run(files);

        string link = NewDir("t935-這台的");
        var (window, vm, view) = OpenS69(leaf);
        try
        {
            var (page, pvm) = ShowProjects(vm, view);
            S69Select(page, ProjectsPage.Names.Tree, S69TreeIndex(pvm, "外來的"));
            page.PickFolder = () => Task.FromResult<string?>(link);
            var unlinked = Named<Control>(page, ProjectsPage.Names.Unlinked);
            Pump(() => unlinked.IsVisible, 10);
            var label = Named<TextBlock>(page, ProjectsPage.Names.Unlinked + "_0");
            True(label.Text!.Contains("外來的-資料夾", StringComparison.Ordinal) && label.Text.Contains("還沒連結", StringComparison.Ordinal), "the folder by its name: " + label.Text);
            S69Click(page, ProjectsPage.Names.LinkFolder + "_0");
            Pump(() => pvm.Content is { } c && c.Roots.Count == 1 && c.Unlinked.Count == 0, 10);
            Eq(link, pvm.Content!.Roots.Single().Path, "linked to this computer's folder");
            Pump(() => !unlinked.IsVisible, 5);
        }
        finally { Close(window, vm); }
    }
}
