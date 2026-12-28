extern alias leafcore;

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Controls;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Notes.Engine;
using DuplexScanPDF.Shell.UI;
using DuplexScanPDF.Shell.UI.Search;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Search;
using leafcore::Leaf.Workspace;
using SN = DuplexScanPDF.Shell.UI.Search.SearchPanel.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.33 T483-T488 (spec _handoff/S6_33_SEARCH_TEXT_SPEC_zh_TW.md, F1-F6 A): 搜尋全部 looks inside artifacts and sources.</summary>
internal static partial class Program
{
    /// <summary>Takes a text file as a PDF: \f parts the pages; LOCKED at the start is an encrypted one, BAD one it cannot read.</summary>
    private sealed class S633Pdf(Action? opened = null) : IPdfEngine, IDisposable
    {
        public static int Open;
        private readonly int _open = Interlocked.Increment(ref Open);
        public PdfFacts Inspect(string pdfPath)
        {
            opened?.Invoke();
            string text = File.ReadAllText(pdfPath);
            if (text.StartsWith("BAD", StringComparison.Ordinal)) throw new EngineException("WORKER_CRASHED");
            return new PdfFacts(Sha(pdfPath).ToUpperInvariant(), false, text.StartsWith("LOCKED", StringComparison.Ordinal), text.Split('\f').Length, []);
        }
        public RenderedPage Render(string pdfPath, int page, int width, int height) => throw new EngineException("NO_RENDER");
        public string PageText(string pdfPath, int page) => File.ReadAllText(pdfPath).Split('\f')[page];
        public void Dispose() => Interlocked.Decrement(ref Open);
    }

    private static FoundList S633Content(ShellViewModel vm) => vm.Search.Found[FoundGroup.Content];

    private static (WorkspaceService Service, ProjectId Project, leafcore::Leaf.Registry.RootInfo Root) S633Project(string leaf, string files, string name)
    {
        var s = WorkspaceService.Open(leaf, NewDir("s633-temp")).Value;
        var ws = s.CreateWorkspace("群組").Value;
        var p = s.CreateProject(ws.Id, null, name).Value;
        return (s, p.Id, s.AddFolder(p.Id, files).Value);
    }

    /// <summary>T483 (F1, F5 A): the words in PDF, text and Office files; the page; several words; parts of words; what was typed
    /// is not kept; the files stay as they are.</summary>
    private static void T483SearchText()
    {
        string leaf = NewDir("s633-leaf"), files = NewDir("s633-files");
        S621Write(Path.Combine(files, "報告.pdf"), "%PDF-1.7 封面\f目錄\f這是第一次訪\r\n談的重點 Interview\f3月5日 開會\n%%EOF\n");
        S621Write(Path.Combine(files, "會議.txt"), "ＡＢＣ full width，還有 Budget 2026");
        S621Write(Path.Combine(files, "清單.csv"), "品名,數量\n螺絲起子,3");
        S621Write(Path.Combine(files, "設定.json"), "{\"city\": \"臺中\"}");
        S621Write(Path.Combine(files, "字幕.srt"), "1\n00:00:01,000 --> 00:00:02,000\n大家好");
        S621Write(Path.Combine(files, "圖.svg"), "<svg>訪談</svg>");
        foreach (string kind in new[] { "docx", "xlsx", "pptx" }) File.Copy(Path.Combine(_repo, "tests", "fixtures", "office", "sample." + kind), Path.Combine(files, "office." + kind));
        var (s, project, root) = S633Project(leaf, files, "論文");
        foreach (string f in Directory.GetFiles(files)) True(s.RegisterSource(project, root.Id, Path.GetFileName(f)).Ok, "a source: " + f);
        var pdf = s.Content(project).Value.Sources.Single(x => x.Source.RelativePath == "報告.pdf").Source;
        True(s.Snapshots.Snapshot(pdf.Id).Ok, "its copy among the artifacts");
        s.Dispose();
        var before = Directory.GetFiles(files).ToDictionary(f => f, Sha);
        var (window, vm, view) = OpenS69(leaf, searchEngine: () => new S633Pdf());
        S630Only(vm, null);
        try
        {
            S630Find(vm, "訪");
            True(S633Content(vm).Items.Count == 0 && !File.Exists(vm.Texts!.CachePath), "one character: names only, and nothing is read");
            S630Find(vm, "訪談");
            var hit = S633Content(vm).Items.Single();
            Eq((FoundKind.Source, "報告.pdf", "論文", 3), (hit.Kind, hit.Title, hit.Place, hit.Page), "over the end of a line, with its page; the copy is not listed again, an SVG is not looked into");
            True(hit.Snippet.Contains("第一次訪談的重點 Interview", StringComparison.Ordinal), "the words around it, as written: " + hit.Snippet);
            Pump(() => S621Has(view, SN.RowPrefix + "0"));
            True(Texts(Named<Button>(view, SN.RowPrefix + "0")).Any(t => t.Contains("論文　第 3 頁「", StringComparison.Ordinal)), "the row shows the page");
            foreach (var (words, file) in new[]
                     {
                         ("inter", "報告.pdf"), ("3月5日", "報告.pdf"), ("封面 開會", "報告.pdf"), ("報告 interview", "報告.pdf"), ("abc", "會議.txt"), ("budget 2026 ＦＵＬＬ", "會議.txt"),
                         ("螺絲起子", "清單.csv"), ("臺中", "設定.json"), ("大家好", "字幕.srt"), ("螺絲起子 封面", ""), ("---", ""), ("\"訪談", "報告.pdf"),
                     })
            {
                S630Find(vm, words);
                Eq(file, S630Titles(vm, FoundGroup.Content), "found by " + words);
            }
            S630Find(vm, "報告.pdf");
            Eq("報告.pdf,報告.pdf", S630Titles(vm, FoundGroup.Content), "by name, the source and its copy, as before");
            foreach (string kind in new[] { "docx", "xlsx", "pptx" })
            {
                byte[] bytes = File.ReadAllBytes(Path.Combine(files, "office." + kind));
                string text = ContentText.Read("x." + kind, bytes, () => true).Value.Text;
                string word = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Where(w => w.All(char.IsLetter)).MaxBy(w => w.Length)!;
                S630Find(vm, word);
                True(S633Content(vm).Items.Any(i => i.Title == "office." + kind && i.Snippet.Contains(word, StringComparison.OrdinalIgnoreCase)), kind + " by " + word);
            }
            Eq(0, S633Content(vm).Reading!.Unread, "everything was read");
            S630Find(vm, "沒有人打過這句");
            Eq(0, S633Content(vm).Items.Count, "not there");
        }
        finally { Close(window, vm); }
        True(before.All(f => Sha(f.Key) == f.Value) && before.Count == Directory.GetFiles(files).Length, "the files are as they were");
        Eq(0, S633Pdf.Open, "the engine was closed");
        foreach (string f in Directory.GetFiles(leaf, "*", SearchOption.AllDirectories))
            True(File.ReadAllBytes(f).AsSpan().IndexOf(Encoding.UTF8.GetBytes("沒有人打過這句")) < 0, "what was typed is not in " + f);
        True(!Directory.Exists(Path.Combine(leaf, "work", "search")) || Directory.GetFiles(Path.Combine(leaf, "work", "search")).Length == 0, "no copy is left");
    }

    /// <summary>T484 (F4 A): what is not read, and the panel says how many; the others are read; a limit keeps what was read.</summary>
    private static void T484SearchUnread()
    {
        string leaf = NewDir("s633-leaf"), files = NewDir("s633-files");
        S621Write(Path.Combine(files, "加密.pdf"), "LOCKED 祕密文字");
        S621Write(Path.Combine(files, "壞掉.pdf"), "BAD 祕密文字");
        S621Write(Path.Combine(files, "改過.txt"), "祕密文字一");
        S621Write(Path.Combine(files, "雲端.txt"), "祕密文字二");
        S621Write(Path.Combine(files, "不見.txt"), "祕密文字三");
        S621Write(Path.Combine(files, "太大.txt"), "祕密文字四" + new string('x', 2 << 20));
        S621Write(Path.Combine(files, "壞掉.docx"), "祕密文字五");
        File.WriteAllBytes(Path.Combine(files, "密碼.xlsx"), [0xd0, 0xcf, 0x11, 0xe0, 0xa1, 0xb1, 0x1a, 0xe1, 1, 2, 3]);
        S621Write(Path.Combine(files, "正常.txt"), "公開文字，祕密文字也有");
        S621Write(Path.Combine(files, "很長.pdf"), "公開文字\f" + new string('長', ContentText.MaxChars) + "最後的字\f第三頁的字");
        var (s, project, root) = S633Project(leaf, files, "論文");
        foreach (string f in Directory.GetFiles(files)) True(s.RegisterSource(project, root.Id, Path.GetFileName(f)).Ok, "a source: " + f);
        s.Dispose();
        S621Write(Path.Combine(files, "改過.txt"), "祕密文字六");
        File.Delete(Path.Combine(files, "不見.txt"));
        var (window, vm, view) = OpenS69(leaf, searchEngine: () => new S633Pdf());
        S630Only(vm, null);
        int read = 0;
        vm.Texts!.Reading = _ => read++;
        vm.Texts.Attributes = p => p.EndsWith("雲端.txt", StringComparison.Ordinal) ? (FileAttributes)0x00400000 : File.GetAttributes(p);
        try
        {
            S630Find(vm, "祕密文字");
            Eq(("正常.txt", 9), (S630Titles(vm, FoundGroup.Content), S633Content(vm).Reading!.Unread), "only what is certain is read");
            Pump(() => S621Has(view, SN.Unread));
            Eq("有 9 個檔案的內容沒有讀完，檔名還是找得到。", Named<TextBlock>(view, SN.Unread).Text, "and it says so");
            int once = read;
            S630Find(vm, "公開文字");
            Eq((S630Sorted("很長.pdf", "正常.txt"), once), (S630Titles(vm, FoundGroup.Content), read), "what was read before the limit is found; nothing is read again");
            foreach (string gone in new[] { "最後的字", "第三頁的字" })
            {
                S630Find(vm, gone);
                Eq("", S630Titles(vm, FoundGroup.Content), "after the limit: " + gone);
            }
            S630Find(vm, "雲端");
            Eq("雲端.txt", S630Titles(vm, FoundGroup.Content), "the name is found");
            // the new version is registered
            using (var now = WorkspaceService.Open(leaf, NewDir("s633-temp")).Value) True(now.RegisterSource(project, root.Id, "改過.txt").Ok, "registered again");
            S630Find(vm, "祕密文字六");
            Eq(("改過.txt", 8), (S630Titles(vm, FoundGroup.Content), S633Content(vm).Reading!.Unread), "then it is read");
        }
        finally { Close(window, vm); }

        // the whole cache has a limit too, and one file a time limit
        string small = NewDir("s633-leaf");
        (s, project, root) = S633Project(small, files, "小");
        True(s.RegisterSource(project, root.Id, "正常.txt").Ok && s.RegisterSource(project, root.Id, "很長.pdf").Ok, "two sources");
        s.Dispose();
        (window, vm, view) = OpenS69(small, searchEngine: () => new S633Pdf());
        S630Only(vm, null);
        vm.Texts!.MaxCacheBytes = 1;
        try
        {
            S630Find(vm, "公開文字");
            Eq((0, 2), (S633Content(vm).Items.Count, S633Content(vm).Reading!.Unread), "full: nothing more is kept");
            vm.Texts.MaxCacheBytes = 1L << 30;
            vm.Texts.MaxTime = TimeSpan.Zero;
            S630Find(vm, "公開文字 ");
            Eq((S630Sorted("很長.pdf", "正常.txt"), 1), (S630Titles(vm, FoundGroup.Content), S633Content(vm).Reading!.Unread), "no time left: the first page of the PDF is there");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T485 (F2 A): what is read comes in while the rest is still being read, with the count; closing the panel does
    /// not stop it, closing the program does, and the next search goes on; other work does not wait.</summary>
    private static void T485SearchReading()
    {
        string leaf = NewDir("s633-leaf"), files = NewDir("s633-files");
        var (s, project, root) = S633Project(leaf, files, "論文");
        for (int i = 1; i <= 4; i++)
        {
            S621Write(Path.Combine(files, i + ".txt"), "共同的字 第" + i + "份");
            True(s.RegisterSource(project, root.Id, i + ".txt").Ok, "a source");
        }
        s.Dispose();
        using var go = new SemaphoreSlim(0);
        var seen = new List<string>();
        void Wait(string name)
        {
            lock (seen) seen.Add(name);
            go.Wait(TimeSpan.FromSeconds(30));
        }
        int Seen() { lock (seen) return seen.Count; }
        var (window, vm, view) = OpenS69(leaf);
        S630Only(vm, null);
        vm.Texts!.Reading = Wait;
        try
        {
            vm.Search.Open();
            vm.Search.SetQuery("共同的字");
            Pump(() => Seen() == 1 && vm.Search.Reading is { All: 4 }, 20);
            Eq((0, false), (S633Content(vm).Items.Count, S633Content(vm).Done), "nothing read yet");
            True(!S621Has(view, SN.Nothing), "so not: nothing found");
            go.Release();
            Pump(() => S633Content(vm).Items.Count == 1 && vm.Search.Reading!.Read == 1, 20);
            Pump(() => S621Has(view, SN.SayPrefix + FoundGroup.Content));
            Eq("正在讀檔案內容 1／4", Named<TextBlock>(view, SN.SayPrefix + FoundGroup.Content).Text, "one is there, and how far it is");
            var watch = Stopwatch.StartNew();
            using (var other = WorkspaceService.Open(leaf, NewDir("s633-temp")).Value) True(other.Notes.Create(project, "同時").Ok, "another connection writes meanwhile");
            True(watch.Elapsed.TotalSeconds < 3, "without waiting: " + watch.Elapsed);
            vm.Search.Close();
            go.Release();
            Pump(() => Seen() == 3, 20);
            Eq(3, Seen(), "it goes on when the panel is closed");
            vm.Search.Open();
            Pump(() => S633Content(vm).Items.Count == 2, 20);
            Eq(2, S633Content(vm).Items.Count, "the same words again: what came since is there");
        }
        finally
        {
            go.Release();
            Close(window, vm);
        }
        lock (seen) seen.Clear();
        (window, vm, view) = OpenS69(leaf);
        S630Only(vm, null);
        vm.Texts!.Reading = n => { lock (seen) seen.Add(n); };
        try
        {
            S630Find(vm, "共同的字");
            Eq(4, S633Content(vm).Items.Count, "all of them");
            True(Seen() is 1 or 2, "only what was left is read: " + Seen());
        }
        finally { Close(window, vm); }
    }

    /// <summary>T486 (F3 A): the setting; off deletes what was kept and names are still found; on reads again; what is archived
    /// or cancelled goes out of the cache; a cache that is no database is made anew; no Leaf folder is made.</summary>
    private static void T486SearchSetting()
    {
        string leaf = NewDir("s633-leaf"), files = NewDir("s633-files"), shell = NewDir("s633-shell");
        S621Write(Path.Combine(files, "甲.txt"), "獨特的甲字");
        S621Write(Path.Combine(files, "乙.txt"), "獨特的乙字");
        S621Write(Path.Combine(files, "丙.txt"), "獨特的丙字");
        var (s, project, root) = S633Project(leaf, files, "一");
        True(s.RegisterSource(project, root.Id, "甲.txt").Ok && s.RegisterSource(project, root.Id, "乙.txt").Ok, "two sources");
        var second = s.CreateProject(s.Tree().Value.Single().Workspace.Id, null, "二").Value;
        string other = NewDir("s633-other");
        File.Copy(Path.Combine(files, "丙.txt"), Path.Combine(other, "丙.txt"));
        True(s.RegisterSource(second.Id, s.AddFolder(second.Id, other).Value.Id, "丙.txt").Ok, "one in another project");
        var (window, vm, view) = OpenS69(leaf, shellData: shell);
        S630Only(vm, null);
        string cache = Path.Combine(leaf, "search-text.sqlite");
        bool Kept(string text) => Directory.GetFiles(leaf, "search-text*").Any(f =>
        {
            using var open = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var bytes = new MemoryStream();
            open.CopyTo(bytes);
            return bytes.ToArray().AsSpan().IndexOf(Encoding.UTF8.GetBytes(text)) >= 0;
        });
        try
        {
            S630Find(vm, "獨特的");
            Eq(S630Sorted("甲.txt", "乙.txt", "丙.txt"), S630Titles(vm, FoundGroup.Content), "three");
            True(Kept("獨特的甲字") && Kept("獨特的丙字"), "the text is kept");
            S630Archive(s, second.Id.Value);
            True(s.FileOps.CancelSource(s.Content(project).Value.Sources.Single(x => x.Source.RelativePath == "乙.txt").Source.Id).Ok, "one cancelled");
            S630Find(vm, "獨特的 ");
            Eq("甲.txt", S630Titles(vm, FoundGroup.Content), "one is left");
            True(Kept("獨特的甲字") && !Kept("獨特的乙字") && !Kept("獨特的丙字") && !Kept("的乙"), "the text of the others is gone from the disk");

            vm.Search.Close();
            vm.Navigate(ShellViewModel.SettingsKey);
            Pump(() => S621Has(view, "SearchText_off"));
            True(Named<RadioButton>(view, "SearchText_on").IsChecked == true, "on at first");
            Named<RadioButton>(view, "SearchText_off").IsChecked = true;
            Pump(() => !File.Exists(cache), 20);
            Eq((0, false), (Directory.GetFiles(leaf, "search-text*").Length, new ShellSettings { DataDirectory = shell }.LoadSearchText()), "off: deleted, and remembered");
            S630Find(vm, "獨特的");
            Eq((0, true), (S633Content(vm).Items.Count, S633Content(vm).Reading is null), "the text is not searched");
            S630Find(vm, "甲 txt");
            Eq(("甲.txt", false), (S630Titles(vm, FoundGroup.Content), File.Exists(cache)), "the name is, and nothing is kept");
            Named<RadioButton>(view, "SearchText_on").IsChecked = true;
            S630Find(vm, "獨特的");
            Eq("甲.txt", S630Titles(vm, FoundGroup.Content), "on again: read again");
        }
        finally
        {
            Close(window, vm);
            s.Dispose();
        }
        File.WriteAllText(cache, "this is not a database");
        (window, vm, _) = OpenS69(leaf);
        S630Only(vm, null);
        try
        {
            S630Find(vm, "獨特的");
            Eq(("甲.txt", false), (S630Titles(vm, FoundGroup.Content), S633Content(vm).Failed), "a broken cache is made anew");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T487 (F1 A): a real PDF with the real engine; an artifact too; all pages are read from one copy.</summary>
    private static void T487SearchRealPdf()
    {
        if (Worker46c() is null) throw new InvalidOperationException("engine\\bin is missing");
        string leaf = NewDir("s633-leaf"), files = NewDir("s633-files");
        using (var make = Engine46c("s633"))
        {
            TextPdf46c(make, files, "one.pdf", (595, 842, "Nothing here", 0), (595, 842, "The Quokka smiles", 0));
            TextPdf46c(make, files, "two.pdf", (595, 842, "A lonely Wombat", 0));
        }
        var (s, project, root) = S633Project(leaf, files, "動物");
        var one = s.RegisterSource(project, root.Id, "one.pdf");
        var two = s.RegisterSource(project, root.Id, "two.pdf");
        True(one.Ok && two.Ok && s.Snapshots.Snapshot(two.Value.Id).Ok && s.FileOps.CancelSource(two.Value.Id).Ok, "a source, and an artifact whose source is cancelled");
        s.Dispose();
        var (window, vm, _) = OpenS69(leaf, searchEngine: () => Engine46c("s633-search"));
        S630Only(vm, null);
        try
        {
            S630Find(vm, "quokka");
            var hit = S633Content(vm).Items.Single();
            Eq(("one.pdf", 2, FoundKind.Source, 0), (hit.Title, hit.Page, hit.Kind, S633Content(vm).Reading!.Unread), "the page of a real PDF");
            True(hit.Snippet.Contains("The Quokka smiles", StringComparison.Ordinal), hit.Snippet);
            S630Find(vm, "wombat");
            hit = S633Content(vm).Items.Single();
            Eq(("two.pdf", 1, FoundKind.Artifact), (hit.Title, hit.Page, hit.Kind), "an artifact");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T488 (F6 A): two hundred files are read while the window goes on.</summary>
    private static void T488SearchMany()
    {
        string leaf = NewDir("s633-leaf"), files = NewDir("s633-files");
        var (s, project, root) = S633Project(leaf, files, "很多");
        string filler = string.Concat(Enumerable.Range(0, 4000).Select(i => (char)('一' + i * 7 % 18000)));
        for (int i = 0; i < 200; i++)
        {
            S621Write(Path.Combine(files, i + ".txt"), filler + " 目標文字 " + i + " " + filler);
            True(s.RegisterSource(project, root.Id, i + ".txt").Ok, "a source");
        }
        s.Dispose();
        var (window, vm, _) = OpenS69(leaf);
        S630Only(vm, null);
        try
        {
            vm.Search.Open();
            vm.Search.SetQuery("目標文字");
            double longest = 0;
            var all = Stopwatch.StartNew();
            while (!(vm.Search.Done && vm.Search.Found.Count > 0) && all.Elapsed.TotalSeconds < 120)
            {
                var one = Stopwatch.StartNew();
                Pump(() => true);
                longest = Math.Max(longest, one.Elapsed.TotalSeconds);
            }
            Console.WriteLine($"  note: T488 200 files in {all.Elapsed.TotalSeconds:0.0}s, longest pause {longest:0.000}s, cache {new FileInfo(vm.Texts!.CachePath).Length >> 20} MB");
            Eq(200, S633Content(vm).Items.Count, "all found");
            True(longest < 1.5, "the window stays responsive");
        }
        finally { Close(window, vm); }
    }
}
