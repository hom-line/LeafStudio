using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using DuplexScanPDF.Dsp;
using LeafStem.UI.Controls;
using DuplexScanPDF.Shell.UI.Design;
using Avalonia.VisualTree;
using LeafStem.Engine.Binary;
using LeafStem.UI.Workbench;
using Microsoft.Win32.SafeHandles;
using SkiaSharp;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.80 T720-T725 (spec _handoff/S6_80_VIEWERS_SPEC_zh_TW.md, V1 and F1-F5 A): the viewers of the 工作台. Every file is made
/// here; the large ones are sparse, so they take no room on the disk.</summary>
internal static partial class Program
{
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint code, IntPtr inBuffer, uint inSize, IntPtr outBuffer, uint outSize, out uint returned, IntPtr overlapped);

    /// <summary>A sparse file of <paramref name="size"/> bytes, with the bytes given at their places.</summary>
    private static string S680Sparse(string path, long size, params (long At, byte[] Bytes)[] parts)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        True(DeviceIoControl(file.SafeFileHandle, 0x900C4, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero), "sparse: " + Marshal.GetLastWin32Error());
        file.SetLength(size);
        foreach (var (at, bytes) in parts)
        {
            file.Seek(at, SeekOrigin.Begin);
            file.Write(bytes);
        }
        return path;
    }

    /// <summary>Opens the file and waits until its viewer has shown it.</summary>
    private static FileViewerView S680Open(S662Bench b, string name)
    {
        S661Do(b.W, b.W.OpenFile(b.Path(name)));
        return S680Shown(b, b.Path(name));
    }

    private static FileViewerView S680Shown(S662Bench b, string path)
    {
        var v = b.Page.Viewer;
        Pump(() => v.IsVisible && v.Path == Path.GetFullPath(path) && v.Loading.IsCompleted && v.Kind != ViewerKind.None
            && (v.Kind != ViewerKind.Hex || v.Hex.Text.Length > 0 || new FileInfo(path).Length == 0), 30);
        Pump(() => true);
        True(v.IsVisible && v.Path == Path.GetFullPath(path), "shown: " + path + " / " + v.Path + " " + v.Kind);
        return v;
    }

    private static T S680Find<T>(Control parent, string name) where T : Control
        => parent.GetVisualDescendants().OfType<T>().FirstOrDefault(c => c.Name == name) ?? throw new InvalidOperationException("no " + name);

    private static void S680Fell(FileViewerView v, string path, string why, string key, params object[] values)
    {
        Eq(ViewerKind.Hex, v.Kind, why + ": shown as its bytes");
        True(v.FellBack(Path.GetFullPath(path)), why + ": fell back");
        string said = string.Format(System.Globalization.CultureInfo.InvariantCulture, S680T(key), values);
        True(v.Note.StartsWith(said.Split('（', '(')[0], StringComparison.Ordinal), why + ": the reason is said: " + v.Note);
    }

    private static string S680T(string key) => ShellText.Get(ShellText.Zh, key);

    // ------------------------------------------------------------------ T720 Hex (F1 A, F2 A)

    /// <summary>T720: a 1 GB file opens as its bytes at once; to the end, 跳到, 找 bytes and the 64 MB step, SHA-256 cancelled and computed;
    /// it is not locked while shown and a change is seen; a text shown as Hex and back; not with something unsaved.</summary>
    private static void T720Hex()
    {
        string dir = NewDir("s680-hex");
        const long Gb = 1L << 30;
        string big = S680Sparse(Path.Combine(dir, "big.bin"), Gb, (0, "MZ"u8.ToArray()), (0x1F00, "LEAF"u8.ToArray()), (0x3FFFFFD, "ACROSS"u8.ToArray()), (Gb - 4, "TAIL"u8.ToArray()));
        File.WriteAllText(Path.Combine(dir, "a.txt"), "abc\n", new UTF8Encoding(false));
        var b = S662Open(dir);
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var v = S680Open(b, "big.bin");
            True(clock.Elapsed.TotalSeconds < 10, "1 GB opens at once: " + clock.Elapsed);
            Eq(ViewerKind.Hex, v.Kind, "an unknown binary is shown as its bytes (F1 A)");
            True(!v.FellBack(big) && v.Note.Length == 0, "no reason to say");
            True(!b.Page.HexToggle.IsVisible, "nothing to switch to");
            True(!b.Page.Code.IsVisible && !b.Page.Notebook.IsVisible, "no text");
            Eq(Gb / 4096, v.Hex.Pages, "pages of 4 KB");
            True(v.Hex.Text.StartsWith("00000000  4D 5A 00", StringComparison.Ordinal), "offset, bytes: " + v.Hex.Text[..40]);
            True(v.Hex.Text.Split('\n')[0].EndsWith("MZ..............", StringComparison.Ordinal), "and as text");
            True(v.Hex.Format.Contains("PE", StringComparison.Ordinal), "the kind its first bytes say: " + v.Hex.Format);
            True(v.Hex.Editor.IsReadOnly, "only read");

            var offset = S680Find<TextBox>(v.Hex, HexView.OffsetName);
            var findBox = S680Find<TextBox>(v.Hex, HexView.FindName);
            double S680X(Control c) => c.TranslatePoint(new Point(0, 0), v.Hex)!.Value.X;
            double findAt = S680X(findBox);
            offset.Text = "0x3FFFFFFC";
            Click(S680Find<Button>(v.Hex, HexView.GoName));
            Pump(() => v.Hex.PageAt == Gb / 4096 - 1 && v.Hex.Working.IsCompleted, 10);
            var settle = System.Diagnostics.Stopwatch.StartNew();
            Pump(() => settle.ElapsedMilliseconds > 300, 5);
            Eq(findAt, S680X(findBox), "the buttons stay where they are on the last page (S6.80 manual check)");
            True(v.Hex.Text.Contains("54 41 49 4C", StringComparison.Ordinal) && v.Hex.Editor.SelectionLength == 2, "the last page, the place chosen: " + v.Hex.Editor.SelectedText);
            True(!S680Find<Button>(v.Hex, HexView.NextName).IsEnabled, "no page after the last");
            offset.Text = "0x40000000";
            Click(S680Find<Button>(v.Hex, HexView.GoName));
            True(v.Hex.Said.Length > 0 && v.Hex.PageAt == Gb / 4096 - 1, "past the end is said, nothing moves");
            offset.Text = "0";
            Click(S680Find<Button>(v.Hex, HexView.GoName));
            Pump(() => v.Hex.PageAt == 0 && v.Hex.Working.IsCompleted, 10);

            var find = S680Find<TextBox>(v.Hex, HexView.FindName);
            find.Text = "4C 45 41 46";
            Click(S680Find<Button>(v.Hex, HexView.FindBytesName));
            Pump(() => v.Hex.Said.Contains("0x1F00", StringComparison.Ordinal) && v.Hex.Working.IsCompleted, 20);
            Eq(1L, v.Hex.PageAt, "the page where it is");
            Eq("4C", v.Hex.Editor.SelectedText, "and chosen");
            double line = v.Hex.Editor.TextArea.TextView.DefaultLineHeight;          // S6.80 manual check: the row found is whole, one row below the top
            var scrolled = System.Diagnostics.Stopwatch.StartNew();
            Pump(() => Math.Abs(v.Hex.Editor.VerticalOffset - 239 * line) < 1 || scrolled.ElapsedMilliseconds > 3000, 10);
            True(Math.Abs(v.Hex.Editor.VerticalOffset - 239 * line) < 1, $"row 240 shown whole: {v.Hex.Editor.VerticalOffset} / {239 * line}, extent {v.Hex.Editor.ExtentHeight}, view {v.Hex.Editor.ViewportHeight}, bounds {v.Hex.Editor.Bounds}, caret line {v.Hex.Editor.TextArea.Caret.Line}");
            Eq(findAt, S680X(findBox), "and on page 2");
            Click(S680Find<Button>(v.Hex, HexView.PrevName));          // back a page: at its end, where it goes on from
            Pump(() => v.Hex.PageAt == 0 && v.Hex.Working.IsCompleted, 10);
            Pump(() => v.Hex.Editor.VerticalOffset + v.Hex.Editor.ViewportHeight >= v.Hex.Editor.ExtentHeight - 1, 5);
            Click(S680Find<Button>(v.Hex, HexView.NextName));
            Pump(() => v.Hex.PageAt == 1 && v.Hex.Working.IsCompleted, 10);
            Pump(() => v.Hex.Editor.VerticalOffset == 0, 5);
            Eq(("GGUF", "BIN", "BIN"), (LanguageGrammarRegistry.GetFileBadge("m.gguf").BadgeText, LanguageGrammarRegistry.GetFileBadge("big.bin").BadgeText, LanguageGrammarRegistry.GetFileBadge("x.onnx").BadgeText), "no TXT in the list for them");
            find.Text = "EAF";          // other bytes: from the page shown again
            Click(S680Find<Button>(v.Hex, HexView.FindTextName));
            Pump(() => v.Hex.Said.Contains("0x1F01", StringComparison.Ordinal) && v.Hex.Working.IsCompleted, 20);
            True(v.Hex.Said.Contains("0x1F01", StringComparison.Ordinal), "text too: " + v.Hex.Said);
            find.Text = "DE AD BE EF 99";
            Click(S680Find<Button>(v.Hex, HexView.FindBytesName));
            Pump(() => v.Hex.Said.Contains("64 MB", StringComparison.Ordinal), 30);
            True(v.Hex.Said.Contains("64 MB", StringComparison.Ordinal), "64 MB at a time, then it says where it stopped: " + v.Hex.Said);
            find.Text = "4D 5";
            Click(S680Find<Button>(v.Hex, HexView.FindBytesName));
            Eq(S680T("workbench.hex.badbytes"), v.Hex.Said, "half a byte is said");

            var sha = S680Find<Button>(v.Hex, HexView.ShaName);
            Click(sha);
            True(v.Hex.Hashing, "hashing in the background");
            File.Move(big, big + ".moved");          // codex680 #12: not locked while it is read whole
            File.Move(big + ".moved", big);
            find.Text = "4D 5A";          // codex680 #10: a search meanwhile leaves the SHA-256 and its button alone
            Click(S680Find<Button>(v.Hex, HexView.FindBytesName));
            Pump(() => v.Hex.Working.IsCompleted && !v.Hex.Hashing, 60);
            Eq(S680T("workbench.hex.sha"), ((LeafButton)sha).Text, "the button is itself again after both");
            Click(sha);
            True(v.Hex.Hashing, "it can be started again");
            Click(sha);
            Pump(() => !v.Hex.Hashing, 30);
            Eq(S680T("workbench.hex.cancelled"), v.Hex.Said, "and cancelled");

            // codex680 #11: bytes that lie across a step of 64 MB are found
            offset.Text = "0";
            Click(S680Find<Button>(v.Hex, HexView.GoName));
            Pump(() => v.Hex.PageAt == 0 && v.Hex.Working.IsCompleted, 10);
            find.Text = "ACROSS";
            Click(S680Find<Button>(v.Hex, HexView.FindTextName));
            Pump(() => v.Hex.Said.Contains("64 MB", StringComparison.Ordinal) && v.Hex.Working.IsCompleted, 30);
            Click(S680Find<Button>(v.Hex, HexView.FindTextName));
            Pump(() => v.Hex.Said.Contains("0x3FFFFFD", StringComparison.Ordinal) && v.Hex.Working.IsCompleted, 30);
            True(v.Hex.Said.Contains("0x3FFFFFD", StringComparison.Ordinal), "found across the step: " + v.Hex.Said);

            // not locked: another program writes it and moves it while it is shown; the change is seen even with the same size and time (codex680 #9)
            offset.Text = "0";
            Click(S680Find<Button>(v.Hex, HexView.GoName));
            Pump(() => v.Hex.PageAt == 0 && v.Hex.Working.IsCompleted, 10);
            var was = b.W.Active!.File!;
            using (var other = new FileStream(big, FileMode.Open, FileAccess.Write, FileShare.ReadWrite)) other.Write("NZ"u8);
            File.Move(big, big + ".moved");
            File.Move(big + ".moved", big);
            File.SetLastWriteTimeUtc(big, was.WrittenUtc);
            Pump(() => !ReferenceEquals(b.W.Active!.File, was) && v.Hex.Text.StartsWith("00000000  4E 5A", StringComparison.Ordinal), 30);
            True(v.Hex.Text.StartsWith("00000000  4E 5A", StringComparison.Ordinal), $"the change is shown: {v.Hex.Text[..20]}, read again {!ReferenceEquals(b.W.Active!.File, was)}");
            Eq(was.WrittenUtc, b.W.Active!.File!.WrittenUtc, "the same time");

            // a text, as its bytes and back (F1 A)
            S661Do(b.W, b.W.OpenFile(b.Path("a.txt")));
            var tab = b.W.Active!;
            True(b.Page.Code.IsVisible && b.Page.HexToggle.IsVisible && !b.Page.Viewer.IsVisible, "a text, with 用 Hex 看");
            Click(b.Page.HexToggle);
            v = S680Shown(b, b.Path("a.txt"));
            True(tab.Hex && !b.Page.Code.IsVisible && v.Hex.Text.Contains("61 62 63 0A", StringComparison.Ordinal), "its bytes");
            Eq(("", ""), (S680Find<TextBox>(v.Hex, HexView.OffsetName).Text ?? "", S680Find<TextBox>(v.Hex, HexView.FindName).Text ?? ""), "nothing typed for big.bin is kept (S6.80 manual check)");
            True(!S680Find<Button>(b.Page, WorkbenchPage.Names.Edit).IsVisible, "no 編輯 while it is bytes");
            Click(S680Find<Button>(v.Hex, HexView.ShaName));
            Pump(() => v.Hex.Said.StartsWith("SHA-256", StringComparison.Ordinal), 10);
            Eq("SHA-256  " + Convert.ToHexString(SHA256.HashData("abc\n"u8)).ToLowerInvariant(), v.Hex.Said, "the SHA-256 of the whole file");
            Click(b.Page.HexToggle);
            Pump(() => b.Page.Code.IsVisible, 10);
            True(!tab.Hex && !b.Page.Viewer.IsVisible, "back to the text");
            S661Do(b.W, b.W.SetEditing(tab, true));
            tab.Document!.Insert(0, "x");
            b.W.SetHex(tab, true);
            True(!tab.Hex && b.W.Message == S680T("workbench.hex.dirty"), "not with something unsaved: " + b.W.Message);
            tab.Document.UndoStack.Undo();
            True(!tab.Dirty, "as it was");
        }
        finally { S662Close(b); }
    }

    // ------------------------------------------------------------------ T721 .gguf

    private static void S680Gguf(string path)
    {
        using var w = new BinaryWriter(File.Create(path), Encoding.UTF8, leaveOpen: false);
        void Str(string s)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(s);
            w.Write((ulong)bytes.Length);
            w.Write(bytes);
        }
        w.Write("GGUF"u8);
        w.Write(3u);
        w.Write(2UL);
        w.Write(5UL);
        Str("general.architecture"); w.Write(8u); Str("llama");
        Str("general.name"); w.Write(8u); Str("葉-測試-2B");
        Str("general.file_type"); w.Write(4u); w.Write(7u);
        Str("llama.context_length"); w.Write(4u); w.Write(8192u);
        Str("llama.block_count"); w.Write(4u); w.Write(26u);
        Str("token_embd.weight"); w.Write(2u); w.Write(2304UL); w.Write(256000UL); w.Write(8u); w.Write(0UL);
        Str("blk.0.attn_q.weight"); w.Write(2u); w.Write(2304UL); w.Write(2048UL); w.Write(8u); w.Write(4096UL);
    }

    /// <summary>T721: a .gguf made here: its header and tensors, as text that can be chosen; 用 Hex 看 and back; a bad header falls back.</summary>
    private static void T721Gguf()
    {
        string dir = NewDir("s680-gguf");
        S680Gguf(Path.Combine(dir, "model.gguf"));
        using (var deep = new BinaryWriter(File.Create(Path.Combine(dir, "deep.gguf"))))          // codex680 #1: arrays in arrays, 100,000 deep
        {
            deep.Write("GGUF"u8);
            deep.Write(3u);
            deep.Write(0UL);
            deep.Write(1UL);
            deep.Write(4UL);
            deep.Write("deep"u8);
            deep.Write(9u);
            for (int i = 0; i < 100_000; i++) { deep.Write(9u); deep.Write(1UL); }
            deep.Write(4u);
            deep.Write(1UL);
            deep.Write(7u);
        }
        File.WriteAllBytes(Path.Combine(dir, "bad.gguf"), [.. "GGUF"u8, 3, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0x7F, 1]);
        var b = S662Open(dir);
        try
        {
            var v = S680Open(b, "model.gguf");
            Eq(ViewerKind.Gguf, v.Kind, "its own viewer");
            string text = v.PartsShown.Text;
            foreach (string part in new[] { "葉-測試-2B", "llama", GgufMetadataReader.MapGgufFileType(7), "8,192", "26", "token_embd.weight", "[2304 × 256000]", "blk.0.attn_q.weight" })
                True(text.Contains(part, StringComparison.Ordinal), "shows " + part + ": " + text[..Math.Min(300, text.Length)]);
            True(v.PartsShown.Editor.IsReadOnly, "only read");
            v.PartsShown.Editor.SelectAll();
            True(v.PartsShown.Editor.SelectedText.Length == text.Length, "can be chosen to be copied (F5 A)");
            True(v.Head.Contains("model.gguf", StringComparison.Ordinal) && v.Head.Contains("GGUF", StringComparison.Ordinal), "name and kind above: " + v.Head);
            True(b.Page.HexToggle.IsVisible, "用 Hex 看");
            Click(b.Page.HexToggle);
            Pump(() => v.Kind == ViewerKind.Hex && v.Hex.Text.StartsWith("00000000  47 47 55 46", StringComparison.Ordinal), 10);
            True(v.Hex.Text.StartsWith("00000000  47 47 55 46", StringComparison.Ordinal), "its bytes");
            Click(b.Page.HexToggle);
            Pump(() => v.Kind == ViewerKind.Gguf && v.Loading.IsCompleted, 10);
            Eq(ViewerKind.Gguf, v.Kind, "and back");

            v = S680Open(b, "deep.gguf");
            S680Fell(v, b.Path("deep.gguf"), "arrays nested too deep", "workbench.view.bad", "");
            v = S680Open(b, "bad.gguf");
            S680Fell(v, b.Path("bad.gguf"), "a bad header", "workbench.view.bad", "");
            True(!b.Page.HexToggle.IsVisible, "nothing else to switch to");
        }
        finally { S662Close(b); }
    }

    // ------------------------------------------------------------------ T722 .zip

    /// <summary>T722: 10,000 files listed at once; one taken out, (2) the second time; ..\, absolute paths, a bomb, a folder and a place
    /// outside the open folder refused with the reason; a broken .zip falls back.</summary>
    private static void T722Zip()
    {
        string dir = NewDir("s680-zip");
        using (var zip = ZipFile.Open(Path.Combine(dir, "many.zip"), ZipArchiveMode.Create))
            for (int i = 0; i < 10_000; i++)
                using (var s = zip.CreateEntry($"f/{i}.txt", CompressionLevel.NoCompression).Open()) s.Write("x"u8);
        using (var zip = ZipFile.Open(Path.Combine(dir, "odd.zip"), ZipArchiveMode.Create))
        {
            foreach (string name in new[] { "../evil.txt", "/abs.txt", "C:/abs2.txt", "sub/ok.txt" })
                using (var s = zip.CreateEntry(name).Open()) s.Write("hello"u8);
            using (var s = zip.CreateEntry("bomb.bin", CompressionLevel.Optimal).Open()) s.Write(new byte[3 << 20]);
            zip.CreateEntry("folder/");
        }
        using (var zip = ZipFile.Open(Path.Combine(dir, "same.zip"), ZipArchiveMode.Create))
        {
            foreach (string text in new[] { "one", "two" })
                using (var w = new StreamWriter(zip.CreateEntry("dup.txt", CompressionLevel.NoCompression).Open())) w.Write(text);
            using (var w = new StreamWriter(zip.CreateEntry("CON.txt").Open())) w.Write("device");
            using (var w = new StreamWriter(zip.CreateEntry("sub/aux").Open())) w.Write("device");
            using (var s = zip.CreateEntry("small.bin", CompressionLevel.Optimal).Open()) s.Write(new byte[512 << 10]);
        }
        File.WriteAllBytes(Path.Combine(dir, "bad.zip"), [.. "PK"u8, 3, 4, 1, 2, 3, 4, 5, 6, 7, 8]);
        var b = S662Open(dir);
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var v = S680Open(b, "many.zip");
            Eq(ViewerKind.Zip, v.Kind, "its own viewer");
            Eq(10_000, v.Zip.Shown!.Total, "every file listed");
            True(clock.Elapsed.TotalSeconds < 15, "at once: " + clock.Elapsed);
            int drawn = v.Zip.List.GetRealizedContainers().Count();
            True(drawn is > 0 and < 200, "only the rows that can be seen are drawn: " + drawn);
            Eq(string.Format(System.Globalization.CultureInfo.InvariantCulture, S680T("workbench.zip.count"), 10_000), v.Zip.Count, "the count");

            v = S680Open(b, "odd.zip");
            var items = v.Zip.Shown!.Items.ToDictionary(i => i.Name);
            string zipPath = b.Path("odd.zip");
            foreach (var (name, key) in new[] { ("../evil.txt", "workbench.zip.unsafe"), ("/abs.txt", "workbench.zip.unsafe"), ("C:/abs2.txt", "workbench.zip.unsafe"),
                ("bomb.bin", "workbench.zip.bomb"), ("folder/", "workbench.zip.folder") })
            {
                Eq(null, S672Wait(b.W.Unzip(zipPath, items[name], dir)), name + " is not taken out");
                Eq(string.Format(System.Globalization.CultureInfo.InvariantCulture, S680T(key), name), b.W.Message, name + ": the reason");
            }
            Eq("workbench.zip.toolarge", FileViewers.ZipRefusal(items["sub/ok.txt"] with { Size = 2L << 30, Packed = 1L << 30 }), "more than 1 GB unpacked");
            True(!File.Exists(Path.Combine(dir, "evil.txt")) && !File.Exists(Path.Combine(Path.GetDirectoryName(dir)!, "evil.txt")) && !File.Exists(Path.Combine(dir, "bomb.bin")), "nothing was written");
            Eq(null, S672Wait(b.W.Unzip(zipPath, items["sub/ok.txt"], NewDir("s680-elsewhere"))), "not outside the open folder");
            Eq(S680T("workbench.zip.outside"), b.W.Message, "and said");

            string? first = S672Wait(b.W.Unzip(zipPath, items["sub/ok.txt"], dir));
            Eq(Path.Combine(dir, "ok.txt"), first, "taken out, without its folders");
            Eq("hello", File.ReadAllText(first!), "what it held");
            Eq(Path.Combine(dir, "ok (2).txt"), S672Wait(b.W.Unzip(zipPath, items["sub/ok.txt"], dir)), "never over a file: (2)");
            Eq("hello", File.ReadAllText(first!), "the first stays");
            v.Zip.List.SelectedItems!.Add(items["sub/ok.txt"]);
            True(v.Zip.CopyText().StartsWith("sub/ok.txt\t5\t", StringComparison.Ordinal), "a row can be copied: " + v.Zip.CopyText());

            // codex680 #5: two of one name: the one chosen; #8: a small bomb too; Windows' devices are no files
            v = S680Open(b, "same.zip");
            var same = v.Zip.Shown!.Items;
            string samePath = b.Path("same.zip");
            Eq(Path.Combine(dir, "dup.txt"), S672Wait(b.W.Unzip(samePath, same[1], dir)), "the second dup.txt");
            Eq("two", File.ReadAllText(Path.Combine(dir, "dup.txt")), "its own content, not the first one's");
            foreach (var (item, key) in new[] { (same[2], "workbench.zip.unsafe"), (same[3], "workbench.zip.unsafe"), (same[4], "workbench.zip.bomb") })
            {
                Eq(null, S672Wait(b.W.Unzip(samePath, item, dir)), item.Name + " is not taken out");
                Eq(string.Format(System.Globalization.CultureInfo.InvariantCulture, S680T(key), item.Name), b.W.Message, item.Name + ": the reason");
            }
            // a .zip changed after it was listed is not trusted
            File.Delete(samePath);
            using (var zip = ZipFile.Open(samePath, ZipArchiveMode.Create))
                using (var w = new StreamWriter(zip.CreateEntry("other-name.txt", CompressionLevel.NoCompression).Open())) w.Write("xxx");
            Eq(null, S672Wait(b.W.Unzip(samePath, same[0], dir)), "changed since it was listed");
            True(b.W.Message.Length > 0 && !File.Exists(Path.Combine(dir, "dup (2).txt")), "said, nothing written: " + b.W.Message);
            Eq(0, Directory.GetFiles(dir, "*.leaf-part").Length, "nothing half written is left");

            v = S680Open(b, "bad.zip");
            S680Fell(v, b.Path("bad.zip"), "a broken .zip", "workbench.view.bad", "");
        }
        finally { S662Close(b); }
    }

    // ------------------------------------------------------------------ T723 .mat

    private static byte[] S680MatElement(int kind, byte[] data)
    {
        var e = new MemoryStream();
        e.Write(BitConverter.GetBytes(kind));
        e.Write(BitConverter.GetBytes(data.Length));
        e.Write(data);
        if (data.Length % 8 != 0) e.Write(new byte[8 - data.Length % 8]);
        return e.ToArray();
    }

    private static byte[] S680Mat(params (string Name, int Rows, int Cols, Func<int, int, double> Value)[] arrays)
    {
        var mat = new MemoryStream();
        var head = new byte[128];
        Encoding.ASCII.GetBytes("MATLAB 5.0 MAT-file, made by T723").CopyTo(head, 0);
        (head[124], head[125], head[126], head[127]) = (0, 1, (byte)'I', (byte)'M');
        mat.Write(head);
        foreach (var (name, rows, cols, value) in arrays)
        {
            var body = new MemoryStream();
            body.Write(S680MatElement(6, [6, 0, 0, 0, 0, 0, 0, 0]));
            body.Write(S680MatElement(5, [.. BitConverter.GetBytes(rows), .. BitConverter.GetBytes(cols)]));
            body.Write(S680MatElement(1, Encoding.ASCII.GetBytes(name)));
            var values = new byte[rows * cols * 8];
            for (int c = 0; c < cols; c++)
                for (int r = 0; r < rows; r++) BitConverter.GetBytes(value(r, c)).CopyTo(values, (c * rows + r) * 8);
            body.Write(S680MatElement(9, values));
            mat.Write(S680MatElement(14, body.ToArray()));
        }
        return mat.ToArray();
    }

    /// <summary>T723: a v5 .mat made here: the variables on the left, the first 100 rows and 30 columns; more than 200 MB and a bad file fall back.</summary>
    private static void T723Mat()
    {
        string dir = NewDir("s680-mat");
        File.WriteAllBytes(Path.Combine(dir, "data.mat"), S680Mat(("grid", 150, 40, (r, c) => r * 1000 + c), ("small", 2, 3, (r, c) => r + c / 10.0)));
        File.WriteAllBytes(Path.Combine(dir, "wide.mat"), S680Mat(("wide", 10_000, 30, (r, c) => c + 1)));          // codex680 #7: 300,000 numbers
        S680Sparse(Path.Combine(dir, "big.mat"), (200L << 20) + 1, (0, "MATLAB 5.0"u8.ToArray()));
        File.WriteAllBytes(Path.Combine(dir, "bad.mat"), "not a mat"u8.ToArray());
        var b = S662Open(dir);
        try
        {
            var v = S680Open(b, "data.mat");
            Eq(ViewerKind.Mat, v.Kind, "its own viewer");
            var parts = v.PartsShown.Parts!.Parts;
            Eq(2, parts.Count, "two variables");
            True(parts[0].Title.StartsWith("grid  150×40", StringComparison.Ordinal), "name, size, kind: " + parts[0].Title);
            True(v.PartsShown.List.IsVisible && v.PartsShown.List.Width == 240, "a list on the left");
            string text = v.PartsShown.Text;
            True(text.Contains("99029", StringComparison.Ordinal), "row 100, column 30 is the last shown");
            True(!text.Contains("99030", StringComparison.Ordinal) && !text.Contains("100029", StringComparison.Ordinal), "nothing past them");
            True(text.Contains(string.Format(System.Globalization.CultureInfo.InvariantCulture, S680T("workbench.mat.cut"), 100, 30), StringComparison.Ordinal), "and said");
            v.PartsShown.List.SelectedIndex = 1;
            Pump(() => v.PartsShown.Text.Contains("small", StringComparison.Ordinal), 5);
            True(v.PartsShown.Text.Contains("1.2", StringComparison.Ordinal), "the other variable: " + v.PartsShown.Text);

            v = S680Open(b, "wide.mat");
            string firstRow = v.PartsShown.Text.Split('\n').First(l => l.StartsWith("1 ", StringComparison.Ordinal));
            True(firstRow.TrimEnd().EndsWith(" 30", StringComparison.Ordinal) && !firstRow.Contains("NaN", StringComparison.Ordinal), "column 30 is read where it is: " + firstRow);
            True(v.PartsShown.Text.Contains("max 30", StringComparison.Ordinal), "every number is counted");
            v = S680Open(b, "big.mat");
            S680Fell(v, b.Path("big.mat"), "more than 200 MB", "workbench.view.toolarge", "200 MB");
            v = S680Open(b, "bad.mat");
            S680Fell(v, b.Path("bad.mat"), "a bad file", "workbench.view.bad", "");
        }
        finally { S662Close(b); }
    }

    // ------------------------------------------------------------------ T724 Office

    private static void S680Zip(string path, Dictionary<string, string> entries, params (string Name, byte[] Bytes)[] more)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
            using (var w = new StreamWriter(zip.CreateEntry(name).Open(), new UTF8Encoding(false))) w.Write(content.Trim());
        foreach (var (name, bytes) in more)
            using (var s = zip.CreateEntry(name).Open()) s.Write(bytes);
    }

    private const string S680W = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"", S680P = "xmlns:p=\"http://schemas.openxmlformats.org/presentationml/2006/main\" xmlns:a=\"http://schemas.openxmlformats.org/drawingml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"",
        S680Rels = "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">", S680Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/";

    /// <summary>T724: Word, Excel (a tab for each sheet), PowerPoint and Visio (two pages, a connector) made here; the pictures are counted,
    /// not shown; a bad file and one over 100 MB fall back.</summary>
    private static void T724Office()
    {
        string dir = NewDir("s680-office");
        S680Zip(Path.Combine(dir, "doc.docx"), new()
        {
            ["word/document.xml"] = $"""<w:document {S680W}><w:body><w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>葉的說明</w:t></w:r></w:p><w:p><w:r><w:t>第一段文字。</w:t></w:r></w:p><w:tbl><w:tr><w:tc><w:p><w:r><w:t>模組</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>狀態</w:t></w:r></w:p></w:tc></w:tr><w:tr><w:tc><w:p><w:r><w:t>Engine</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>OK</w:t></w:r></w:p></w:tc></w:tr></w:tbl></w:body></w:document>""",
        }, ("word/media/image1.png", [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10]));
        S680Zip(Path.Combine(dir, "book.xlsx"), new()
        {
            ["xl/workbook.xml"] = """<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="摘要" sheetId="1" r:id="rId1"/><sheet name="Metrics" sheetId="2" r:id="rId2"/></sheets></workbook>""",
            ["xl/_rels/workbook.xml.rels"] = $"""{S680Rels}<Relationship Id="rId1" Type="{S680Rel}worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="{S680Rel}worksheet" Target="worksheets/sheet2.xml"/></Relationships>""",
            ["xl/worksheets/sheet1.xml"] = """<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>指標名稱</t></is></c><c r="B1"><v>42.5</v></c></row></sheetData></worksheet>""",
            ["xl/worksheets/sheet2.xml"] = """<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>SecondSheet</t></is></c><c r="ZZZZZZ1" t="inlineStr"><is><t>far</t></is></c></row></sheetData></worksheet>""",          // codex680 #2
        });
        S680Zip(Path.Combine(dir, "deck.pptx"), new()
        {
            ["ppt/presentation.xml"] = $"""<p:presentation {S680P}><p:sldIdLst><p:sldId id="256" r:id="rId1"/><p:sldId id="257" r:id="rId2"/></p:sldIdLst></p:presentation>""",
            ["ppt/_rels/presentation.xml.rels"] = $"""{S680Rels}<Relationship Id="rId1" Type="{S680Rel}slide" Target="slides/slide1.xml"/><Relationship Id="rId2" Type="{S680Rel}slide" Target="slides/slide2.xml"/></Relationships>""",
            ["ppt/slides/slide1.xml"] = $"""<p:sld {S680P}><p:cSld><p:spTree><p:sp><p:nvSpPr><p:nvPr><p:ph type="ctrTitle"/></p:nvPr></p:nvSpPr><p:txBody><a:p><a:r><a:t>第一張標題</a:t></a:r></a:p></p:txBody></p:sp><p:sp><p:nvSpPr><p:nvPr/></p:nvSpPr><p:txBody><a:p><a:r><a:t>投影片內文</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>""",
            ["ppt/slides/_rels/slide1.xml.rels"] = $"""{S680Rels}<Relationship Id="rId1" Type="{S680Rel}notesSlide" Target="../notesSlides/notesSlide1.xml"/></Relationships>""",
            ["ppt/notesSlides/notesSlide1.xml"] = $"""<p:notes {S680P}><p:cSld><p:spTree><p:sp><p:txBody><a:p><a:r><a:t>講者備忘</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:notes>""",
            ["ppt/slides/slide2.xml"] = $"""<p:sld {S680P}><p:cSld><p:spTree><p:sp><p:nvSpPr><p:nvPr><p:ph type="title"/></p:nvPr></p:nvSpPr><p:txBody><a:p><a:r><a:t>第二張</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>""",
        });
        const string V = "xmlns=\"http://schemas.microsoft.com/office/visio/2012/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"";
        S680Zip(Path.Combine(dir, "flow.vsdx"), new()
        {
            ["visio/pages/pages.xml"] = $"""<Pages {V}><Page ID="0" NameU="流程"><Rel r:id="rId1"/></Page><Page ID="1" NameU="Second"><Rel r:id="rId2"/></Page></Pages>""",
            ["visio/pages/_rels/pages.xml.rels"] = $"""{S680Rels}<Relationship Id="rId1" Type="http://schemas.microsoft.com/visio/2010/relationships/page" Target="page1.xml"/><Relationship Id="rId2" Type="http://schemas.microsoft.com/visio/2010/relationships/page" Target="page2.xml"/></Relationships>""",
            ["visio/pages/page1.xml"] = $"""<PageContents {V}><Shapes><Shape ID="1" NameU="開始"><Cell N="PinX" V="1"/><Cell N="PinY" V="1"/><Text>開始</Text></Shape><Shape ID="2" NameU="結束"><Cell N="PinX" V="3"/><Cell N="PinY" V="1"/><Text>結束</Text></Shape><Shape ID="3" NameU="Dynamic connector"><Cell N="BeginX" V="1"/><Cell N="BeginY" V="1"/><Cell N="EndX" V="3"/><Cell N="EndY" V="1"/><Text>下一步</Text></Shape></Shapes><Connects><Connect FromSheet="3" FromCell="BeginX" ToSheet="1"/><Connect FromSheet="3" FromCell="EndX" ToSheet="2"/></Connects></PageContents>""",
            ["visio/pages/page2.xml"] = $"""<PageContents {V}><Shapes><Shape ID="1" NameU="Alone"><Text>只有一個</Text></Shape></Shapes></PageContents>""",
        });
        File.WriteAllBytes(Path.Combine(dir, "bad.docx"), "not a zip at all"u8.ToArray());
        S680Sparse(Path.Combine(dir, "big.xlsx"), (100L << 20) + 1, (0, "PK"u8.ToArray()));
        var b = S662Open(dir);
        try
        {
            var v = S680Open(b, "doc.docx");
            Eq(ViewerKind.Office, v.Kind, "Word");
            foreach (string part in new[] { "# 葉的說明", "第一段文字。", "模組", "Engine" })
                True(v.PartsShown.Text.Contains(part, StringComparison.Ordinal), "shows " + part + ": " + v.PartsShown.Text);
            Eq(string.Format(System.Globalization.CultureInfo.InvariantCulture, S680T("workbench.office.pictures"), 1), v.PartsShown.Note, "the pictures are counted, not shown (F3 A)");
            True(!S680Find<Button>(b.Page, WorkbenchPage.Names.Edit).IsVisible, "no 編輯");

            v = S680Open(b, "book.xlsx");
            Eq(2, v.PartsShown.Parts!.Parts.Count, "a tab for each sheet");
            Eq("摘要", v.PartsShown.Parts.Parts[0].Title, "named as in the file");
            True(v.PartsShown.List.IsVisible && double.IsNaN(v.PartsShown.List.Width), "the tabs above");
            True(v.PartsShown.Text.Contains("指標名稱", StringComparison.Ordinal) && v.PartsShown.Text.Contains("42.5", StringComparison.Ordinal), "the first sheet: " + v.PartsShown.Text);
            v.PartsShown.List.SelectedIndex = 1;
            Pump(() => v.PartsShown.Text.Contains("SecondSheet", StringComparison.Ordinal), 5);
            True(v.PartsShown.Text.Contains("SecondSheet", StringComparison.Ordinal), "the second");

            v = S680Open(b, "deck.pptx");
            foreach (string part in new[] { "第一張標題", "投影片內文", "講者備忘", "第二張" })
                True(v.PartsShown.Text.Contains(part, StringComparison.Ordinal), "shows " + part + ": " + v.PartsShown.Text);

            v = S680Open(b, "flow.vsdx");
            var pages = v.PartsShown.Parts!.Parts;
            Eq(2, pages.Count, "two pages");
            Eq("流程", pages[0].Title, "named as in the file");
            True(pages[0].Text.Contains("開始", StringComparison.Ordinal) && pages[0].Text.Contains("1 → 2", StringComparison.Ordinal) && pages[0].Text.Contains("下一步", StringComparison.Ordinal),
                "the shapes and the connector: " + pages[0].Text);
            True(pages[1].Text.Contains("只有一個", StringComparison.Ordinal), "the second page: " + pages[1].Text);

            v = S680Open(b, "bad.docx");
            S680Fell(v, b.Path("bad.docx"), "a bad file", "workbench.view.bad", "");
            v = S680Open(b, "big.xlsx");
            S680Fell(v, b.Path("big.xlsx"), "more than 100 MB", "workbench.view.toolarge", "100 MB");
        }
        finally { S662Close(b); }
    }

    // ------------------------------------------------------------------ T725 pictures

    private static byte[] S680Encode(SKEncodedImageFormat format, int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap)) canvas.Clear(new SKColor(30, 140, 80));
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(format, 90);
        return data.ToArray();
    }

    private static byte[] S680Bmp(int width, int height)
    {
        int row = (width * 3 + 3) / 4 * 4, size = 54 + row * height;
        var bmp = new byte[size];
        "BM"u8.CopyTo(bmp);
        BitConverter.GetBytes(size).CopyTo(bmp, 2);
        BitConverter.GetBytes(54).CopyTo(bmp, 10);
        BitConverter.GetBytes(40).CopyTo(bmp, 14);
        BitConverter.GetBytes(width).CopyTo(bmp, 18);
        BitConverter.GetBytes(height).CopyTo(bmp, 22);
        BitConverter.GetBytes((short)1).CopyTo(bmp, 26);
        BitConverter.GetBytes((short)24).CopyTo(bmp, 28);
        for (int i = 54; i < size; i++) bmp[i] = 200;
        return bmp;
    }

    /// <summary>Two pictures of 1 × 1 one after the other: only the first is shown.</summary>
    private static readonly byte[] S680Gif = Convert.FromHexString(
        "474946383961" + "0100" + "0100" + "800000" + "000000FFFFFF"
        + "2C" + "00000000" + "01000100" + "00" + "02" + "024401" + "00"
        + "2C" + "00000000" + "01000100" + "00" + "02" + "024401" + "00" + "3B");

    /// <summary>T725: PNG, JPEG, BMP, GIF (its first picture), WebP; 適合視窗, 放大, 原尺寸, Ctrl+wheel; more than 100 million pixels and a bad
    /// picture fall back.</summary>
    private static void T725Images()
    {
        string dir = NewDir("s680-image");
        File.WriteAllBytes(Path.Combine(dir, "a.png"), S680Encode(SKEncodedImageFormat.Png, 640, 480));
        File.WriteAllBytes(Path.Combine(dir, "b.jpg"), S680Encode(SKEncodedImageFormat.Jpeg, 320, 200));
        File.WriteAllBytes(Path.Combine(dir, "c.webp"), S680Encode(SKEncodedImageFormat.Webp, 120, 90));
        File.WriteAllBytes(Path.Combine(dir, "d.bmp"), S680Bmp(7, 5));
        File.WriteAllBytes(Path.Combine(dir, "e.gif"), S680Gif);
        // a PNG that says it is 20,000 × 20,000: never drawn
        var huge = S680Encode(SKEncodedImageFormat.Png, 4, 4);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(16), 20_000);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(20), 20_000);
        File.WriteAllBytes(Path.Combine(dir, "huge.png"), huge);
        File.WriteAllBytes(Path.Combine(dir, "bad.png"), [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R', 0, 0, 0, 9, 0, 0, 0, 9, 8, 2, 0, 0, 0]);
        var b = S662Open(dir);
        try
        {
            foreach (var (name, width, height, format) in new[] { ("a.png", 640, 480, "PNG"), ("b.jpg", 320, 200, "JPEG"), ("c.webp", 120, 90, "WebP"), ("d.bmp", 7, 5, "BMP"), ("e.gif", 1, 1, "GIF") })
            {
                var v = S680Open(b, name);
                Eq(ViewerKind.Image, v.Kind, name + ": a picture");
                var shown = v.Image.Shown!;
                Eq((width, height, format), (shown.Width, shown.Height, shown.Format), name + ": its size and kind");
                Eq(new Avalonia.PixelSize(width, height), shown.Bitmap.PixelSize, name + ": drawn");
            }
            var pic = S680Open(b, "a.png").Image;
            True(pic.Fitted && pic.Scale <= 1, "fitted at first, never larger than its size: " + pic.Scale);
            Click(S680Find<Button>(pic, ImageView.RealName));
            Eq(1.0, pic.Scale, "原尺寸");
            Click(S680Find<Button>(pic, ImageView.InName));
            True(Math.Abs(pic.Scale - 1.25) < 1e-9 && !pic.Fitted, "放大");
            Click(S680Find<Button>(pic, ImageView.OutName));
            True(Math.Abs(pic.Scale - 1) < 1e-9, "縮小");
            var picture = S680Find<Image>(pic, ImageView.PictureName);
            Pump(() => true);
            b.Window.MouseWheel(picture.TranslatePoint(new Avalonia.Point(5, 5), b.Window)!.Value, new Avalonia.Vector(0, 1), Avalonia.Input.RawInputModifiers.Control);
            Pump(() => true);
            True(Math.Abs(pic.Scale - 1.1) < 1e-9, "Ctrl+wheel: " + pic.Scale);
            Click(S680Find<Button>(pic, ImageView.FitName));
            True(pic.Fitted, "適合視窗");

            var huge2 = S680Open(b, "huge.png");
            S680Fell(huge2, b.Path("huge.png"), "more than 100 million pixels", "workbench.image.pixels", 20_000, 20_000);
            var bad = S680Open(b, "bad.png");
            S680Fell(bad, b.Path("bad.png"), "a bad picture", "workbench.view.bad", "");
        }
        finally { S662Close(b); }
    }
}
