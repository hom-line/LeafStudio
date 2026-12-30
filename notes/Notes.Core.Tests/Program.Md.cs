// LN1 tests: Markdown notes (spec _handoff/LN1_MD_NOTE_CORE_SPEC_zh_TW.md, M1-M9 all A). Every file is made here,
// in the test's own temp folder.
using System.Diagnostics;
using System.Text;
using DuplexScanPDF.Notes.Edit;
using DuplexScanPDF.Notes.Index;
using DuplexScanPDF.Notes.Links;
using DuplexScanPDF.Notes.Markdown;
using TestNotes.DocumentCore;

namespace DuplexScanPDF.Notes.Tests;

internal static partial class Program
{
    private static readonly UTF8Encoding Utf8NoBomMd = new(false);

    private static void RunMarkdown()
    {
        Run("md-parse-frontmatter", MdParseFrontmatter);
        Run("md-parse-links", MdParseLinks);
        Run("md-parse-tags-headings-blocks", MdParseTagsHeadingsBlocks);
        Run("md-leafnote-reference", MdLeafnoteReference);
        Run("md-index-incremental", MdIndexIncremental);
        Run("md-shared-titles", MdSharedTitles);
        Run("md-write-safe", MdWriteSafe);
        Run("md-rename-dry-run", MdRenameDryRun);
        Run("md-watch", MdWatch);
        Run("md-limits", MdLimits);
    }

    private static string WriteMd(string dir, string name, string text, bool bom = false)
    {
        string path = Path.Combine(dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, MdParser.Encode(text, bom));
        return path;
    }

    private static void MdParseFrontmatter()
    {
        string md = "---\ntitle: \"Hello: world\"\naliases: [甲, 'B b']\ntags:\n  - leafnote\n  - dev/ts\ncreated: 2026-12-26\nstatus: idea # 註解\n" +
                    "nested:\n  a: 1\n  b: 2\nquote: 'it''s'\nflag: true\nempty:\nblock: |\n  line 1\n  line 2\n---\n\n# Body\ntext";
        var doc = MdParser.Parse(md);
        var fm = doc.Frontmatter;
        Eq("Hello: world", fm.Get("title"), "quoted scalar with colon");
        True(fm.List("aliases").SequenceEqual(["甲", "B b"]), "flow list");
        True(fm.List("tags").SequenceEqual(["leafnote", "dev/ts"]), "block list");
        Eq("2026-12-26", fm.Get("created"), "date kept as text");
        Eq("idea", fm.Get("status"), "comment removed");
        Eq("it's", fm.Get("quote"), "single quotes");
        Eq("true", fm.Get("flag"), "bool as text");
        Eq("", fm.Get("empty"), "empty value");
        Eq("line 1\nline 2", fm.Get("block"), "block scalar");
        var nested = fm.Field("nested")!;
        Eq(0, nested.Values.Count, "nested map has no values");
        Eq("nested:\n  a: 1\n  b: 2", nested.Raw, "nested map kept as written");
        Eq("\n# Body\ntext", doc.Body, "body starts after the closing ---");
        True(doc.Aliases.SequenceEqual(["甲", "B b"]) && doc.Tags.SequenceEqual(["leafnote", "dev/ts"]), "aliases and tags");

        // a write changes only its own line (M5 A)
        string set = MdFrontmatter.SetField(md, "status", "done");
        Eq(md.Replace("status: idea # 註解", "status: done", StringComparison.Ordinal), set, "only the status line changed");
        string added = MdFrontmatter.SetField(md, "stage", "seed");
        Eq(md.Replace("\n---\n\n# Body", "\nstage: seed\n---\n\n# Body", StringComparison.Ordinal), added, "a new key goes before the closing ---");
        string crlf = "---\r\na: 1\r\n---\r\nx";
        Eq("---\r\na: 2\r\n---\r\nx", MdFrontmatter.SetField(crlf, "a", "2"), "CRLF kept");
        Eq("---\nk: \"a: b\"\n---\nplain", MdFrontmatter.SetField("plain", "k", "a: b"), "new frontmatter, quoted value");
        Throws<NotSupportedException>(() => MdFrontmatter.SetField(md, "tags", "x"), "lists are not set this way");

        // broken YAML never throws and keeps the body
        foreach (string bad in new[] { "---\n: : :\n\t- [\n---\nbody", "---\nno end", "---\n\"unclosed: x\n---\nb", "--- \n---\n" })
        {
            var d = MdParser.Parse(bad);
            True(d.Text == bad, "text kept for " + bad.Replace("\n", "\\n", StringComparison.Ordinal));
        }
        Eq("---\nno end", MdParser.Parse("---\nno end").Body, "no closing line: no frontmatter");
    }

    private static void MdParseLinks()
    {
        string md = string.Join("\n",
            "見 [[數學]]、[[物理|力學]]、[[筆記#第二節]]、[[筆記#^abc-1]]、[[筆記^xyz]]、![[圖.png]]、[[資料夾/子 筆記.md]]、[[#只有標題]]",
            "`[[行內程式碼]]` 不算，``雙 `[[反引號]]` 也不算``",
            "```md", "[[區塊裡]]", "```",
            "~~~", "[[波浪]]", "~~~",
            "結尾 [[最後]]");
        var links = MdParser.Parse(md).Links;
        True(links.Select(l => l.Target).SequenceEqual(["數學", "物理", "筆記", "筆記", "筆記", "圖.png", "資料夾/子 筆記", "最後"]),
            "targets: " + string.Join(",", links.Select(l => l.Target)));
        Eq("力學", links[1].Alias, "alias");
        Eq("第二節", links[2].Heading, "heading");
        Eq("abc-1", links[3].Block, "block after #^");
        Eq("xyz", links[4].Block, "block after ^");
        True(links[5].Embed && !links[0].Embed, "embed");
        True(links[6].IsPath && !links[0].IsPath, "path link");
        Eq("[[數學]]", md.Substring(links[0].Index, links[0].Length), "position of the link");
        Eq("![[圖.png]]", md.Substring(links[5].Index, links[5].Length), "position of an embed includes !");
        True(MdParser.Parse("---\nx: \"[[在 YAML]]\"\n---\n[[正文]]").Links.Select(l => l.Target).SequenceEqual(["正文"]), "links in frontmatter are not links");
        Eq(1000, MdParser.Parse(string.Concat(Enumerable.Repeat("[[t]] ", 1200))).Links.Count, "1,000 links per note");
        string unclosed = "```\n[[未關閉的區塊]]";
        Eq(0, MdParser.Parse(unclosed).Links.Count, "an unclosed fence runs to the end");
        string ctx = MdParser.Context(MdParser.Parse(md), links[^1]);
        Eq("結尾 [[最後]]", ctx, "context is the line around the link");
    }

    private static void MdParseTagsHeadingsBlocks()
    {
        string md = "---\ntags: [pkm]\n---\n# 標題一\n## Section 2 ##\n####### 不是標題\n#不是標題\n" +
                    "內容 #work/project/alpha 和 #知識庫。顏色 #fff #a1b2c3 數字 #123 程式 `#code`\n" +
                    "- [ ] 待辦一\n- [x] 完成\n* [X] 也完成\n1. [ ] 編號待辦\n一段文字 ^block-1\n```\n# 區塊裡不是標題 #tag2 ^b2\n- [ ] 不算\n```\n[[連結#不是標籤]]";
        var doc = MdParser.Parse(md);
        True(doc.Headings.Select(h => (h.Level, h.Text)).SequenceEqual([(1, "標題一"), (2, "Section 2")]),
            "headings: " + string.Join(",", doc.Headings.Select(h => h.Level + ":" + h.Text)));
        Eq(3, doc.Headings[0].Line, "heading line (from 0, frontmatter counted)");
        True(doc.Tags.SequenceEqual(["pkm", "不是標題", "work/project/alpha", "知識庫"], StringComparer.Ordinal),
            "tags: " + string.Join(",", doc.Tags));
        True(doc.Blocks.SequenceEqual(["block-1"]), "blocks: " + string.Join(",", doc.Blocks));
        Eq(2, doc.TasksOpen, "open tasks");
        Eq(2, doc.TasksDone, "done tasks");
        Eq(7, MdParser.Parse("中文測試 hello world 2026").Words, "4 CJK characters + 3 words");
    }

    /// <summary>Leafnote's own test cases (tests/markdownUtils.test.ts, tests/vaultIndex.test.ts), rewritten in C#. The
    /// expected values are what our code gives; they agree with Leafnote's where the syntax is the same. Not ported:
    /// templates, fuzzy search, tag tree and full-text search (later segments), and path-form renames (LN1 leaves
    /// [[資料夾/筆記]] alone when a .tnote is renamed).</summary>
    private static void MdLeafnoteReference()
    {
        // parses and updates YAML frontmatter cleanly
        string md = "---\ntitle: 測試筆記\ntags:\n  - leafnote\n  - dev/ts\n---\n\n# Hello\nBody text";
        var fm = MdParser.Parse(md).Frontmatter;
        Eq("測試筆記", fm.Get("title"), "ref: title");
        True(fm.List("tags").SequenceEqual(["leafnote", "dev/ts"]), "ref: tags");
        string updated = MdFrontmatter.SetField(md, "status", "done");
        Eq("done", MdParser.Parse(updated).Frontmatter.Get("status"), "ref: status set");
        True(updated.Contains("# Hello\nBody text", StringComparison.Ordinal), "ref: body kept");
        // extracts WikiLinks and skips links inside code blocks
        string l = string.Join("\n", "Check [[Note A]] and [[Folder/Note B#Heading|Custom Alias]] and ![[diagram.png]].",
            "Inline `[[Ignored Inline]]` should be skipped.", "```md", "[[Ignored Block]]", "```");
        var links = MdParser.Parse(l).Links;
        Eq(3, links.Count, "ref: 3 links");
        True(links[0] is { Target: "Note A", Embed: false }, "ref: Note A");
        True(links[1] is { Target: "Folder/Note B", Heading: "Heading", Alias: "Custom Alias", Embed: false }, "ref: Folder/Note B");
        True(links[2] is { Target: "diagram.png", Embed: true }, "ref: embed");
        // rewrites WikiLinks on rename (name links; the path link stays)
        var (text, n) = MdLinks.RewriteTarget("See [[Old Note]] and [[Old Note#Section|Ref]] and [[Projects/Old Note]].", "Old Note", "New Note");
        Eq("See [[New Note]] and [[New Note#Section|Ref]] and [[Projects/Old Note]].", text, "ref: rename");
        Eq(2, n, "ref: 2 rewritten");
        // frontmatter + inline tags while ignoring hex colours and code
        var tags = MdParser.Parse("---\ntags: [pkm]\n---\nColor #ffffff and `#codeTag` ignored, keep #知識庫 and #project/leafnote.").Tags;
        True(tags.Order(StringComparer.Ordinal).SequenceEqual(new[] { "pkm", "project/leafnote", "知識庫" }.Order(StringComparer.Ordinal)), "ref: tags " + string.Join(",", tags));
        // headings, CJK + Latin words, tasks
        var h = MdParser.Parse("# 標題一\n## Section 2\n- [x] Done\n- [ ] Todo\n中文測試 hello world");
        True(h.Headings.Count == 2 && h.Headings[0] is { Level: 1, Text: "標題一", Line: 0 } && h.Headings[1] is { Level: 2, Text: "Section 2", Line: 1 }, "ref: headings");
        True(h.TasksOpen + h.TasksDone == 2 && h.TasksDone == 1, "ref: tasks");
        True(h.Words >= 8, "ref: words " + h.Words);

        // VaultIndex: links by name, path and alias; backlinks; unlinked mentions; graph
        string root = NewDir("md-ref-vault");
        WriteMd(root, "Home.md", "---\naliases: [Index]\ntags: [root/main]\n---\n# Home\nGo to [[Guide]] and [[Missing Note]].");
        WriteMd(root, Path.Combine("Docs", "Guide.md"), "# Guide\nBack to [[Index]]! Also mentioning Orphan Note without brackets. #root/sub");
        WriteMd(root, "Orphan Note.md", "# Orphan Note\nStandalone ideas here.");
        var entries = NotesIndexer.Refresh([root], null).Entries;
        True(entries.All(e => e.IsMarkdownNote), "ref: all are Markdown notes");
        var g = LinkGraph.Build(entries);
        var byTitle = entries.ToDictionary(e => e.Title, e => e.DocumentId);
        True(g.Outgoing(byTitle["Home"]).Select(x => x.Title).SequenceEqual(["Guide"]), "ref: [[Guide]] by name");
        True(g.Outgoing(byTitle["Guide"]).Select(x => x.Title).SequenceEqual(["Home"]), "ref: [[Index]] by alias");
        True(g.Unresolved.Select(u => u.Target).SequenceEqual(["Missing Note"]), "ref: missing note");
        True(g.Backlinks(byTitle["Home"]).Select(b => b.Source.Title).SequenceEqual(["Guide"]), "ref: backlinks of Home");
        var mentions = UnlinkedMentions.Find(g, entries, entries.Single(e => e.Title == "Orphan Note"));
        True(mentions.Select(m => m.Source.Title).SequenceEqual(["Guide"]), "ref: unlinked mention");
        Eq(2, g.Edges.Count, "ref: 2 edges + 1 unresolved");
        var local = g.Neighborhood(byTitle["Home"], 1);
        True(local.Nodes.Select(x => x.Title).Order(StringComparer.Ordinal).SequenceEqual(["Guide", "Home"]), "ref: local graph");
        Eq(1, g.Orphans().Count, "ref: one orphan");
        True(entries.Single(e => e.Title == "Guide").Tags.SequenceEqual(["root/sub"]), "ref: inline hierarchical tag");
    }

    private static void MdIndexIncremental()
    {
        string root = NewDir("md-index");
        string a = WriteMd(root, "甲.md", "第一行 [[乙]]\n第二行");
        WriteMd(root, "乙.md", "---\ntags: [x]\n---\n乙的內容");
        WriteMd(root, Path.Combine(".obsidian", "workspace.md"), "[[甲]]");
        WriteMd(root, Path.Combine(".leafnote", "x.md"), "[[甲]]");
        WriteMd(root, Path.Combine("_to_delete", "old.md"), "[[甲]]");
        WriteMd(root, Path.Combine("node_modules", "pkg", "README.md"), "[[甲]]");
        WriteMd(root, Path.Combine("sub", "丙.md"), "[[甲]]");
        var first = NotesIndexer.Refresh([root], null);
        var notes = first.Entries.Where(e => e.IsMarkdownNote).Select(e => e.Title).Order(StringComparer.Ordinal).ToList();
        True(notes.SequenceEqual(new[] { "丙", "乙", "甲" }.Order(StringComparer.Ordinal)), "notes outside skipped folders: " + string.Join(",", notes));
        Eq(4, first.Entries.Count(e => e.Status == NotesIndexer.ExternalPreviewOnly), "skipped folders stay preview only (M2 A)");
        var ea = first.Entries.Single(e => e.Title == "甲");
        Eq(SafeHash(a), ea.Sha256, "sha of the parsed bytes");
        Eq(NotesIndexer.MarkdownId(a), ea.DocumentId, "stable id from the path");
        Eq("第一行 [[乙]]\n第二行", ea.PreviewText, "preview");
        Eq("乙的內容", first.Entries.Single(e => e.Title == "乙").PreviewText, "preview skips frontmatter");
        Eq("乙", ea.Links.Single().Target, "link");
        var second = NotesIndexer.Refresh([root], first.Entries);
        Eq(0, second.Reloaded, "nothing reread");
        File.WriteAllText(a, "新的 [[丙]]", Utf8NoBomMd);
        File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddMinutes(1));
        var third = NotesIndexer.Refresh([root], second.Entries);
        Eq(1, third.Reloaded, "only the changed file reread");
        Eq("丙", third.Entries.Single(e => e.Title == "甲").Links.Single().Target, "new link");
        // the index cache: format 3; an old /2 file is rebuilt (it is only a cache)
        string store = Path.Combine(NewDir("md-index-store"), "index.json");
        NotesIndexStore.Save(store, third.Entries);
        True(File.ReadAllText(store).Contains("\"dsp.notes-index/3\"", StringComparison.Ordinal), "format 3");
        var back = NotesIndexStore.LoadOrEmpty(store, out _);
        True(back.Single(e => e.Title == "乙").Tags.SequenceEqual(["x"]), "tags kept in the cache");
        File.WriteAllText(store, File.ReadAllText(store).Replace("dsp.notes-index/3", "dsp.notes-index/2", StringComparison.Ordinal));
        Eq(0, NotesIndexStore.LoadOrEmpty(store, out _).Count, "an old cache is not used");
    }

    private static void MdSharedTitles()
    {
        string root = NewDir("md-shared");
        var t1 = Note("共用", "我是手寫筆記 [[只在 md]] [[共用]]");
        var t2 = Note("另一篇", "[[共用]] [[筆記庫/深層]] [[別名甲]]");
        Save(root, t1); Save(root, t2);
        WriteMd(root, "只在 md.md", "連到 [[另一篇]] 和 [[共用]]");
        WriteMd(root, "共用.md", "我和手寫筆記同名");
        WriteMd(root, Path.Combine("筆記庫", "深層.md"), "---\naliases: [別名甲]\n---\n深層 [[另一篇#段落]]");
        var entries = NotesIndexer.Refresh([root], null).Entries;
        var g = LinkGraph.Build(entries);
        Guid Id(string title, string kind) => entries.Single(e => e.Title == title && e.Kind == kind).DocumentId;
        // M3 A: .md links .tnote and back
        True(g.Outgoing(Id("只在 md", ".md")).Select(n => n.Id).SequenceEqual([t2.Id]), ".md → .tnote by title (the shared title is ambiguous)");
        True(g.Outgoing(t1.Id).Select(n => n.Id).SequenceEqual([Id("只在 md", ".md")]), ".tnote → .md by file name");
        True(g.Issues.Contains("Ambiguous WikiLink target: 共用"), "a title shared by a .tnote and a .md is ambiguous");
        True(g.Unresolved.Any(u => u.From == t2.Id && u.Target == "筆記庫/深層"), "path form from a .tnote is not resolved (only .md uses paths)");
        True(g.Outgoing(t2.Id).Select(n => n.Id).SequenceEqual([Id("深層", ".md")]), ".tnote → .md by alias");
        True(g.Outgoing(Id("深層", ".md")).Select(n => n.Id).SequenceEqual([t2.Id]), "heading link resolves to the note");
        // a path link from a .md
        string other = NewDir("md-shared-path");
        WriteMd(other, Path.Combine("a", "同.md"), "a");
        WriteMd(other, Path.Combine("b", "同.md"), "b");
        WriteMd(other, "來源.md", "[[a/同]] [[同]]");
        var pe = NotesIndexer.Refresh([other], null).Entries;
        var pg = LinkGraph.Build(pe);
        var src = pe.Single(e => e.Title == "來源").DocumentId;
        True(pg.Outgoing(src).Select(n => n.Path).SequenceEqual([Path.Combine(other, "a", "同.md")]), "[[a/同]] picks the file by path; [[同]] is ambiguous");
        // the .tnote-only results are what they were (GraphParity checks the .tnote reference too)
        string tonly = NewDir("md-shared-tonly");
        var x = Note("標題#有井號", "[[標題#有井號]] [[Y]]"); var y = Note("Y", "[[標題#有井號]]");
        Save(tonly, x); Save(tonly, y);
        var tg = LinkGraph.Build(NotesIndexer.Refresh([tonly], null).Entries);
        True(tg.Outgoing(y.Id).Select(n => n.Id).SequenceEqual([x.Id]), ".tnote titles with # still link as before");
        // suggestions and rename plan see .md notes
        True(TitleSuggestions.Find(entries, "只在").Any(s => s.Title == "只在 md"), "suggestions include .md");
        True(RenamePlanner.Plan(entries, t2.Id, "只在 md").Problems.Contains("NEW_TITLE_TAKEN"), "a .md file name is taken");
        True(RenamePlanner.Plan(entries, t2.Id, "別名甲").Problems.Contains("NEW_TITLE_TAKEN"), "a .md alias is taken");
        // LN2 (E11 A; the user agreed to change this check on 2026-12-28): a .md can be renamed now; its title is its file name
        var onlyMd = entries.Single(e => e.DocumentId == Id("只在 md", ".md"));
        True(RenamePlanner.Plan(entries, onlyMd.DocumentId, "新").Problems.Count == 0, ".md can be renamed (LN2)");
        True(RenamePlanner.Plan(entries, onlyMd.DocumentId, "甲/乙").Problems.Contains("NEW_TITLE_NOT_FILE"), "a title that cannot be a file name is refused");
        Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(onlyMd.Path)!, "佔用.md"));
        True(RenamePlanner.Plan(entries, onlyMd.DocumentId, "佔用").Problems.Contains("NEW_FILE_EXISTS"), "a file name already there is refused");
    }

    private static void MdWriteSafe()
    {
        string root = NewDir("md-write");
        string text = "---\r\ntitle: 甲\r\n---\r\n看 [[舊]]，`[[舊]]` 不改\r\n```\r\n[[舊]]\r\n```\r\n[[舊#節|顯示]] ![[舊]] [[資料夾/舊]]";
        string a = WriteMd(root, "a.md", text, bom: true);
        string b = WriteMd(root, "b.md", "[[舊]]\n");
        var entries = NotesIndexer.Refresh([root], null).Entries;
        var ea = entries.Single(e => e.Title == "a");
        var store = new RestorePointStore(NewDir("md-write-restore"));
        string before = SafeHash(a);
        var r = MdNoteWriter.Apply(store, "test", [RenameApplier.MdJob(ea, "舊", "新")]);
        True(r.Completed && r.Written == 1, "written: " + string.Join(",", r.Items.Select(i => i.Status + i.Error)));
        byte[] now = File.ReadAllBytes(a);
        True(now.Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF }), "BOM kept");
        Eq(text.Replace("看 [[舊]]", "看 [[新]]", StringComparison.Ordinal).Replace("[[舊#節|顯示]] ![[舊]]", "[[新#節|顯示]] ![[新]]", StringComparison.Ordinal),
            Encoding.UTF8.GetString(now, 3, now.Length - 3), "only the links' names changed; CRLF, code and path link kept");
        Eq(before, SafeHash(a + ".bak"), ".bak holds the old file");
        var point = RestorePointStore.Open(store.List().Single());
        Eq("WRITTEN", point.Manifest.Items.Single().Status, "restore point records the write");
        True(store.Restore(point).Single().Status == "RESTORED" && SafeHash(a) == before, "restore puts it back");
        // the check refuses a job that touches other text
        var eb = NotesIndexer.Refresh([root], null).Entries.Single(e => e.Title == "b");
        var bad = MdNoteWriter.Apply(store, "bad", [new MdTextJob(eb, t => t + "多一行", (o, n) => MdLinks.OnlyRenamed(o, n, "舊", "新"))]);
        True(bad.Items.Single().Status == "FAILED" && bad.Items.Single().Error!.Contains("EDIT_TOUCHED_OTHER_TEXT", StringComparison.Ordinal), "a change outside the links is refused");
        Eq("[[舊]]\n", File.ReadAllText(b), "file unchanged after a refused change");
        // changed since the scan: skipped, nothing written
        var e2 = NotesIndexer.Refresh([root], null).Entries.Single(e => e.Title == "b");
        File.WriteAllText(b, "[[舊]] 別人改的\n", Utf8NoBomMd);
        var changed = MdNoteWriter.Apply(store, "changed", [RenameApplier.MdJob(e2, "舊", "新")]);
        Eq("SKIPPED_CONFLICT", changed.Items.Single().Status, "changed elsewhere: skipped");
        Eq("[[舊]] 別人改的\n", File.ReadAllText(b), "the other program's text stays");
        // open in another program: skipped
        var e3 = NotesIndexer.Refresh([root], null).Entries.Single(e => e.Title == "b");
        using (new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var busy = MdNoteWriter.Apply(store, "busy", [RenameApplier.MdJob(e3, "舊", "新")]);
            Eq("SKIPPED_CONFLICT", busy.Items.Single().Status, "open elsewhere: skipped");
        }
        // changed between the last check and the replace: the other version is kept as a conflict copy
        var e4 = NotesIndexer.Refresh([root], null).Entries.Single(e => e.Title == "b");
        try
        {
            SafeFiles.BeforeReplace = (_, full, _) => File.WriteAllText(full, "[[舊]] 最後一刻\n", Utf8NoBomMd);
            var race = MdNoteWriter.Apply(store, "race", [RenameApplier.MdJob(e4, "舊", "新")]);
            var item = race.Items.Single();
            Eq("SAVED_OTHER_VERSION_AS_COPY", item.Status, "race: other version kept");
            True(item.ConflictCopyPath!.EndsWith(".md", StringComparison.Ordinal) && item.ConflictCopyPath.Contains("（衝突副本 ", StringComparison.Ordinal), "conflict copy is a .md: " + item.ConflictCopyPath);
            Eq("[[舊]] 最後一刻\n", File.ReadAllText(item.ConflictCopyPath), "conflict copy has the other text");
            Eq("[[新]] 別人改的\n", File.ReadAllText(b), "our write is in place");
        }
        finally { SafeFiles.BeforeReplace = null; }
        // not UTF-8 / not a Markdown note: refused before anything
        string big5 = Path.Combine(root, "big5.md");
        File.WriteAllBytes(big5, [0xA4, 0xA4, 0x5B, 0x5B]);
        var eBig5 = NotesIndexer.Refresh([root], null).Entries.Single(e => e.Title == "big5");
        var refused = MdNoteWriter.Apply(store, "x", [RenameApplier.MdJob(eBig5, "舊", "新")]);
        True(refused.Refused.Count == 1 && refused.Items.Count == 0, "a non-UTF-8 .md is refused");
        True(!Directory.GetFiles(root, "*.tmp", SearchOption.AllDirectories).Any(), "no temp files left");
    }

    private static void MdRenameDryRun()
    {
        string root = NewDir("md-rename");
        var b = Note("B", "我是 B");
        string pb = Save(root, b);
        string l0 = Save(root, Note("L0", "看 [[B]]"), "L0");
        string m0 = WriteMd(root, "M0.md", "Markdown 看 [[B]] 和 [[b#節|顯示]]\n");
        string m1 = WriteMd(root, "M1.md", "也看 ![[B]]\n");
        string mx = WriteMd(root, "MX.md", "沒有連到 [[Bee]]\n");
        var entries = NotesIndexer.Refresh([root], null).Entries.ToList();
        var originals = new[] { pb, l0, m0, m1, mx }.ToDictionary(p => p, SafeHash);
        // dry run: the plan lists every note that would change, writes nothing
        var plan = RenamePlanner.Plan(entries, b.Id, "B2");
        True(plan.Notes.Select(n => Path.GetFileName(n.Path)).SequenceEqual(["L0.tnote", "M0.md", "M1.md"]), "plan: " + string.Join(",", plan.Notes.Select(n => Path.GetFileName(n.Path))));
        True(plan.Notes.Single(n => n.Path == m0).Links == 2, "two links in M0");
        True(originals.All(kv => SafeHash(kv.Key) == kv.Value), "planning writes nothing");
        // apply (M4 A): .tnote first, then .md, one restore point
        var store = new RestorePointStore(NewDir("md-rename-restore"));
        var (_, flows) = FlowTextEditor.Read(entries.Single(e => e.Path == pb));
        var r = RenameApplier.Apply(store, plan, entries, FlowTextEditor.Job(entries.Single(e => e.Path == pb), "B2", flows));
        True(r.Completed && r.Written == 4, "4 written: " + string.Join(",", r.Items.Select(i => Path.GetFileName(i.Path) + ":" + i.Status)));
        Eq("Markdown 看 [[B2]] 和 [[B2#節|顯示]]\n", File.ReadAllText(m0), "md links renamed, heading and alias kept");
        Eq("也看 ![[B2]]\n", File.ReadAllText(m1), "embed renamed");
        Eq(originals[mx], SafeHash(mx), "unrelated .md untouched");
        var point = RestorePointStore.Open(store.List().Single());
        Eq(4, point.Manifest.Items.Count, "one restore point for .tnote and .md");
        var g = LinkGraph.Build(NotesIndexer.Refresh([root], null).Entries);
        Eq(3, g.Backlinks(b.Id).Count, "backlinks survive the rename");
        True(store.Restore(point).All(x => x.Status == "RESTORED"), "all restored");
        True(originals.All(kv => SafeHash(kv.Key) == kv.Value), "every file back byte for byte");

        // a failure stops the rest: fail at the first .md (job 2)
        entries = NotesIndexer.Refresh([root], null).Entries.ToList();
        plan = RenamePlanner.Plan(entries, b.Id, "B3");
        var store2 = new RestorePointStore(NewDir("md-rename-restore2"));
        var f = RenameApplier.Apply(store2, plan, entries, beforeFile: i => { if (i == 1) throw new IOException("simulated disk failure"); });
        True(f.Items.Select(i => i.Status).SequenceEqual(["WRITTEN", "FAILED", "NOT_WRITTEN"]), "statuses: " + string.Join(",", f.Items.Select(i => i.Status)));
        Eq(originals[m0], SafeHash(m0), "failed .md unchanged");
        Eq(originals[m1], SafeHash(m1), "later .md not written");
        var p2 = RestorePointStore.Open(store2.List().Single());
        True(store2.Restore(p2).Any(x => x.Status == "RESTORED") && SafeHash(l0) == originals[l0], "restore brings the .tnote back");
        // a .tnote failure stops the .md jobs
        entries = NotesIndexer.Refresh([root], null).Entries.ToList();
        plan = RenamePlanner.Plan(entries, b.Id, "B4");
        var f2 = RenameApplier.Apply(new RestorePointStore(NewDir("md-rename-restore3")), plan, entries, beforeFile: i => { if (i == 0) throw new IOException("simulated"); });
        True(f2.Items.Select(i => i.Status).SequenceEqual(["FAILED", "NOT_WRITTEN", "NOT_WRITTEN"]), "tnote failure: " + string.Join(",", f2.Items.Select(i => i.Status)));
        True(originals.All(kv => SafeHash(kv.Key) == kv.Value), "nothing changed");
        // only .md notes link to it: a .md-only batch has its own restore point
        string root2 = NewDir("md-rename-only");
        var c = Note("C", "x");
        Save(root2, c);
        string mc = WriteMd(root2, "看C.md", "[[C]]");
        var e2 = NotesIndexer.Refresh([root2], null).Entries.ToList();
        var only = RenameApplier.Apply(new RestorePointStore(NewDir("md-rename-only-restore")), RenamePlanner.Plan(e2, c.Id, "C2"), e2);
        True(only.Completed && only.Written == 1 && File.ReadAllText(mc) == "[[C2]]", ".md-only rename");
    }

    private static void MdWatch()
    {
        string root = NewDir("md-watch");
        int calls = 0;
        bool lastFull = false;
        using var signal = new SemaphoreSlim(0);
        using (var w = new MdWatcher([root], full => { Interlocked.Increment(ref calls); lastFull = full; signal.Release(); }, TimeSpan.FromMilliseconds(300)))
        {
            Eq(1, w.WatchedRoots, "one folder watched");
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 5; i++) { WriteMd(root, $"n{i}.md", "x" + i); Thread.Sleep(40); }
            True(signal.Wait(5000), "change reported");
            Measurements["ln1_watch_report_s"] = Math.Round(sw.Elapsed.TotalSeconds, 3);
            True(sw.Elapsed < TimeSpan.FromSeconds(2), "reported within about 1 second of the last change: " + sw.Elapsed.TotalSeconds);
            Thread.Sleep(600);
            Eq(1, calls, "five quick changes are one report");
            False(lastFull, "not a full rescan");
            File.WriteAllText(Path.Combine(root, ".a.md.0123.tmp"), "temp");
            File.WriteAllText(Path.Combine(root, "x.docx"), "other kind");
            Thread.Sleep(800);
            Eq(1, calls, "our temp files and other kinds are ignored");
            w.SimulateOverflow();
            True(signal.Wait(5000) && lastFull, "lost events ask for a full rescan");
        }
        int after = calls;
        WriteMd(root, "late.md", "x");
        Thread.Sleep(800);
        Eq(after, calls, "nothing after Dispose");
        using var none = new MdWatcher([Path.Combine(root, "missing"), "relative"], _ => { });
        Eq(0, none.WatchedRoots, "missing and relative folders are not watched");
    }

    private static void MdLimits()
    {
        Eq(5L * 1024 * 1024, MdParser.MaxBytes, "5 MB (M8 A)");
        Eq(64 * 1024, MdFrontmatter.MaxChars, "64 KB of YAML");
        Eq(10000, NotesIndexer.MaxFiles, "10,000 files");
        string huge = "---\nbig: " + new string('x', 64 * 1024 + 10) + "\n---\n[[正文]]";
        var d = MdParser.Parse(huge);
        True(d.FrontmatterTooLarge && d.Frontmatter.Fields.Count == 0 && d.Links.Single().Target == "正文", "YAML over 64 KB is not read; the body still is");
        Throws<InvalidDataException>(() => MdParser.Load(new byte[MdParser.MaxBytes + 1]), "over 5 MB refused");
        Throws<InvalidDataException>(() => MdParser.Load([0xC3, 0x28]), "bad UTF-8 refused");
        Throws<InvalidDataException>(() => MdParser.Load(Encoding.UTF8.GetBytes("a\0b")), "NUL is not text");
        // 2,000 Markdown notes: index and graph in reasonable time
        string root = NewDir("md-limits-many");
        for (int i = 0; i < 2000; i++) WriteMd(root, $"n{i:0000}.md", $"# 筆記 {i}\n[[n{(i + 1) % 2000:0000}]] #t{i % 10}");
        var sw = Stopwatch.StartNew();
        var entries = NotesIndexer.Refresh([root], null).Entries;
        double index = sw.Elapsed.TotalSeconds;
        var g = LinkGraph.Build(entries);
        Measurements["ln1_index_2000_md_s"] = Math.Round(index, 3);
        Measurements["ln1_graph_2000_md_s"] = Math.Round(sw.Elapsed.TotalSeconds - index, 3);
        Eq(2000, g.Edges.Count, "a ring of 2,000 links");
        True(index < 30, "2,000 .md indexed in " + index.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " s");
    }

    private static void False(bool condition, string what) => True(!condition, what);
}
