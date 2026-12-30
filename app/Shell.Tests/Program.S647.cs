using System.IO.Compression;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.HomeChat;
using HN = DuplexScanPDF.Shell.UI.HomeChat.HomeChatView.Names;

namespace DuplexScanPDF.Shell.Tests;

/// <summary>S6.47 (spec _handoff/S6_47_EXPORT_BRANCH_SPEC_zh_TW.md, P1-P9 A): 匯出, 分支, 壓縮, 備份, 朗讀.</summary>
internal static partial class Program
{
    /// <summary>A task's result, the window's jobs run meanwhile (never .Result alone on the window's thread).</summary>
    private static T S647Get<T>(Task<T> task)
    {
        Wait(task, 60);
        return task.Result;
    }

    private static Dictionary<string, string> S647Parts(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return zip.Entries.ToDictionary(e => e.FullName, e => { using var r = new StreamReader(e.Open()); return r.ReadToEnd(); });
    }

    /// <summary>A model that answers each question with its own words: call n says "答案 n" (and a table on the first).</summary>
    private static S643Model S647Model() => new()
    {
        Wait = 5,
        Part = (call, i) => i == 0 ? new ChatPart(call == 1 ? "## 結果\n\n| 參數 | 值 |\n|---|---|\n| lr | 5e-5 |\n\n說明 **重點**。" : "答案 " + call, false) : null,
    };

    /// <summary>T543 (P1-P3 A): 匯出 an answer and a conversation: the four formats, Excel only with a table (it says why), written where the person chose.</summary>
    private static void T543Export()
    {
        string chat = NewDir("s647-export"), files = NewDir("s647-export-files");
        var model = S647Model();
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var home = S644Home(view);
            var asked = new List<string>();
            string? next = null;
            home.SavePath = name => { asked.Add(name); return Task.FromResult(next); };
            S642Say(view, "實驗結果");
            Pump(() => !vm.HomeChat.Answering && S621Has(view, HN.LineExport(1)));
            S642Say(view, "再說一次");
            Pump(() => !vm.HomeChat.Answering && S621Has(view, HN.LineExport(3)));

            // an answer with a table: all four
            S643Click(view, HN.LineExport(1));
            Pump(() => S621Has(view, HN.ExportSheet));
            True(ChatExport.Formats.All(f => Named<Button>(view, HN.ExportAs(f)).IsEnabled) && !S621Has(view, HN.ExportNoTable), "four formats");
            foreach (string f in ChatExport.Formats)
            {
                if (!S621Has(view, HN.ExportSheet)) { S643Click(view, HN.LineExport(1)); Pump(() => S621Has(view, HN.ExportSheet)); }
                next = Path.Combine(files, "answer." + f);
                S643Click(view, HN.ExportAs(f));
                Pump(() => File.Exists(next));
            }
            True(asked[0].EndsWith(".md", StringComparison.Ordinal) && asked.Count == 4, "a suggested name: " + string.Join(",", asked));
            True(File.ReadAllText(Path.Combine(files, "answer.md")).Contains("| lr | 5e-5 |", StringComparison.Ordinal), "Markdown as it is");
            True(S647Parts(Path.Combine(files, "answer.docx"))["word/document.xml"].Contains("重點", StringComparison.Ordinal), "Word");
            True(S647Parts(Path.Combine(files, "answer.xlsx"))["xl/workbook.xml"].Contains("結果", StringComparison.Ordinal), "Excel: the table's sheet");
            True(S647Parts(Path.Combine(files, "answer.pptx")).Keys.Count(k => k.StartsWith("ppt/slides/slide", StringComparison.Ordinal)) >= 2, "PowerPoint");

            // an answer without a table: no Excel, and why
            S643Click(view, HN.LineExport(3));
            Pump(() => S621Has(view, HN.ExportSheet));
            True(!Named<Button>(view, HN.ExportAs("xlsx")).IsEnabled && S621Has(view, HN.ExportNoTable), "no table: no Excel, says why");
            next = null;
            S643Click(view, HN.ExportAs("md"));
            Pump(() => !home.OverlayOpen);
            True(Directory.GetFiles(files).Length == 4, "not chosen: nothing written");

            // the whole conversation from the side bar's ⋯
            Pump(() => S621Has(view, HN.ItemMenu(0)));
            S643Click(view, HN.ItemMenu(0));
            Pump(() => S621Has(view, HN.MenuExport));
            S643Click(view, HN.MenuExport);
            Pump(() => S621Has(view, HN.ExportSheet));
            next = Path.Combine(files, "all.docx");
            S643Click(view, HN.ExportAs("docx"));
            Pump(() => File.Exists(next));
            string doc = S647Parts(next)["word/document.xml"];
            True(doc.Contains("實驗結果", StringComparison.Ordinal) && doc.Contains("答案 2", StringComparison.Ordinal) && doc.Contains(vm.T("chat.compact.user"), StringComparison.Ordinal),
                "both questions and answers, who said them");

            // the whole conversation as PowerPoint: no empty text body (agy647 #1)
            S643Click(view, HN.ItemMenu(0));
            Pump(() => S621Has(view, HN.MenuExport));
            S643Click(view, HN.MenuExport);
            Pump(() => S621Has(view, HN.ExportSheet));
            next = Path.Combine(files, "all.pptx");
            S643Click(view, HN.ExportAs("pptx"));
            Pump(() => File.Exists(next));
            System.Xml.Linq.XNamespace pns = "http://schemas.openxmlformats.org/presentationml/2006/main", ans = "http://schemas.openxmlformats.org/drawingml/2006/main";
            True(S647Parts(next).Where(kv => kv.Key.StartsWith("ppt/slides/slide", StringComparison.Ordinal))
                .All(kv => System.Xml.Linq.XDocument.Parse(kv.Value).Descendants(pns + "txBody").All(b => b.Elements(ans + "p").Any())), "every text body has a paragraph");

            // what is written, and what is not (agy647 #8, #13)
            Eq("a_b.md", ChatExport.FileName("a/b", "md"), "a file name without characters Windows refuses");
            Eq("Leaf Chat.md", ChatExport.FileName(" . ", "md"), "never empty");
            Eq("_CON.md", ChatExport.FileName("CON", "md"), "not a device name");
            string cut = ChatExport.FileName(new string('字', 59) + "😀尾", "md");
            True(cut == new string('字', 59) + ".md", "a surrogate pair never cut: " + cut);
            True(!ChatExport.Write(Path.Combine(files, "no-folder", "x.md"), [1]) && !ChatExport.Write("C:\\bad<name>.md", [1]) && !ChatExport.Write("", [1]),
                "a folder not there, a name Windows refuses, nothing: false, never thrown");
            string real = Path.Combine(files, "real.md"), link = Path.Combine(files, "link.md");
            File.WriteAllText(real, "原來的");
            bool linked;
            try { File.CreateSymbolicLink(link, real); linked = true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { linked = false; }
            if (linked) True(!ChatExport.Write(link, [1, 2]) && File.ReadAllText(real) == "原來的", "a link is not written through");
            else Console.WriteLine("T543: no right to make a link here: the link case was not run");
            True(Directory.GetFiles(files, "*.tmp").Length == 0, "no temporary file left");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T544 (P4 A): 分支 from an answer and from a question: the turns up to it, "⎇ 從〈…〉分出來", the parent's "有 n 個分支", the side bar's ⎇;
    /// the parent deleted; files without it still read.</summary>
    private static void T544Branch()
    {
        string chat = NewDir("s647-branch");
        var model = S647Model();
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var c = vm.HomeChat;
            S642Say(view, "第一題");
            Pump(() => !c.Answering && c.Lines.Count == 2);
            S642Say(view, "第二題");
            Pump(() => !c.Answering && c.Lines.Count == 4 && S621Has(view, HN.LineBranch(1)));
            Guid parent = c.Id;
            string parentTitle = c.Title;
            S643Click(view, HN.LineBranch(1));
            Pump(() => c.Id != parent && c.From is not null && S621Has(view, HN.BranchFrom));
            True(c.Lines.Count == 2 && c.Lines[1].Text.Contains("結果", StringComparison.Ordinal) && c.From!.Parent == parent && c.From.Turn == 2, "the turns up to the answer");
            True(c.Title == parentTitle + " ⎇", "titled …⎇: " + c.Title);
            Pump(() => S621Text(view, HN.BranchFrom).Contains(parentTitle, StringComparison.Ordinal));
            Guid child = c.Id;
            Pump(() => Enumerable.Range(0, 4).Any(k => S621Has(view, HN.Item(k)) && S621Text(view, HN.Item(k)).StartsWith("⎇", StringComparison.Ordinal)));

            // the child goes on by itself
            S642Say(view, "分支裡的問題");
            Pump(() => !c.Answering && c.Lines.Count == 4);
            var saved = new ChatHistory(chat).Load(child)!;
            True(saved.From == new ChatBranch(parent, 2) && saved.Turns.Count == 4, "saved with where it came from");
            Eq(4, new ChatHistory(chat).Load(parent)!.Turns.Count, "the parent is as it was");

            // back to the parent: the marker under the first answer, and its menu
            S643Click(view, HN.BranchFrom);
            Pump(() => c.Id == parent && S621Has(view, HN.LineBranches(1)));
            True(!S621Has(view, HN.LineBranches(3)), "only where it branched");
            S643Click(view, HN.LineBranches(1));
            Pump(() => S621Has(view, HN.BranchItem(0)));
            S643Click(view, HN.BranchItem(0));
            Pump(() => c.Id == child);

            // from a question
            S643Click(view, HN.BranchFrom);
            Pump(() => c.Id == parent && S621Has(view, HN.LineBranch(2)));
            S643Click(view, HN.LineBranch(2));
            Pump(() => c.Id != parent && c.Id != child && c.From is { Turn: 3 });
            True(c.Lines.Count == 3 && c.Lines[2].Role == "user", "a question: up to it");

            // the parent deleted: the branch stays, its link is grey
            Wait(c.Delete(new ChatHistory(chat).Load(parent)!));
            True(S647Get(c.OpenSaved(child)), "opened");
            Pump(() => c.Id == child && c.ParentGone && S621Has(view, HN.BranchFrom));
            Pump(() => !Named<Button>(view, HN.BranchFrom).IsEnabled);
            True(new ChatHistory(chat).Load(child) is not null, "the branch stays");

            // a file with an odd branch field still reads
            string path = Path.Combine(chat, child.ToString("D") + ".json");
            var o = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            o["branch"] = new JsonObject { ["parent"] = 5, ["turn"] = "x" };
            File.WriteAllText(path, o.ToJsonString());
            var odd = new ChatHistory(chat).Load(child);
            True(odd is { From: null, Turns.Count: 4 }, "an odd branch field is left out");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T545 (P5 A): 壓縮: asked first; the turns before the last 2 rounds written short; the card and the folded turns; what the model is
    /// sent after; 還原; 停止 changes nothing; too few rounds; kept in the file.</summary>
    private static void T545Compact()
    {
        string chat = NewDir("s647-compact");
        var model = new S643Model { Wait = 5 };
        model.Part = (call, i) =>
        {
            var ask = model.Asks[call - 1];
            bool summary = ask.Thinking == ChatThinking.Off && ask.Turns.Count == 1 && ask.Tools is null && ask.Turns[0].Text.Contains("摘要", StringComparison.Ordinal);
            return i == 0 ? new ChatPart(summary ? "- 學習率 5e-5\n- 決定用 WGAN" : "答案 " + call, false) : null;
        };
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var c = vm.HomeChat;
            S642Say(view, "第一題");
            Pump(() => !c.Answering && c.Lines.Count == 2);
            S642Say(view, "第二題");
            Pump(() => !c.Answering && c.Lines.Count == 4);
            var tooFew = c.Compact();
            Pump(() => tooFew.IsCompleted);
            Eq("chat.compact.none", tooFew.Result, "2 rounds: nothing to compact");
            S642Say(view, "第三題");
            Pump(() => !c.Answering && c.Lines.Count == 6);

            // /compact asks first
            int asks = model.Asks.Count;
            Named<TextBox>(view, HN.Input).Text = "/com";   // the only command that fits (agy647 #11)
            S643Click(view, HN.Send);
            Pump(() => S621Has(view, HN.CompactSheet));
            Pump(() => true);
            True(model.Asks.Count == asks && c.Summary is null && !c.Compacting, "asked first: nothing sent to the model before 壓縮 (agy647 #13)");
            S643Click(view, HN.CompactGo);
            Pump(() => c.Summary is not null && S621Has(view, HN.CompactCard));
            var s = c.Summary!;
            True(s.Turns == 2 && s.Text.Contains("5e-5", StringComparison.Ordinal), "the first round written short, the last 2 kept");
            var ask = model.Asks[asks];
            True(ask.Turns[0].Text.Contains("第一題", StringComparison.Ordinal) && !ask.Turns[0].Text.Contains("第三題", StringComparison.Ordinal) && ask.Tools is null && ask.Knowledge.Length == 0,
                "the model was given only the turns to write short, no tools, no 📖");
            var fold = Named<Expander>(view, HN.CompactOld);
            True(!fold.IsExpanded && fold.Content is Panel old && old.Children.Any(x => x.Name == HN.Line(0)) && !old.Children.Any(x => x.Name == HN.Line(2)), "the first round folded");

            // what the model is sent after
            S642Say(view, "第四題");
            Pump(() => !c.Answering && c.Lines.Count == 8);
            var sent = model.Asks[^1].Turns;
            True(sent[0].Text.Contains("5e-5", StringComparison.Ordinal) && sent[0].Text.StartsWith(vm.T("chat.compact.intro"), StringComparison.Ordinal) && sent[1].Role == "assistant"
                 && sent[2].Text == "第二題" && !sent.Any(t => t.Text == "第一題"), "the summary stands for the first round");
            var saved = new ChatHistory(chat).Load(c.Id)!;
            True(saved.Summary == s && saved.Turns.Count == 8, "kept in the file with all the turns");

            // 還原
            S643Click(view, HN.CompactUndo);
            Pump(() => c.Summary is null && !S621Has(view, HN.CompactCard));
            S642Say(view, "第五題");
            Pump(() => !c.Answering && c.Lines.Count == 10);
            True(model.Asks[^1].Turns.Any(t => t.Text == "第一題"), "after 還原: the turns themselves");

            // 停止 while it writes: nothing changes
            model.Wait = 2000;
            var stopped = c.Compact();
            Pump(() => c.Compacting && S621Has(view, HN.Compacting));
            c.Stop();
            Pump(() => stopped.IsCompleted);
            True(stopped.Result == "chat.compact.stopped" && c.Summary is null && !c.Compacting, "stopped: nothing changed");
        }
        finally { Close(window, vm); }
    }

    /// <summary>T546 (P6 A): 備份: exported and imported again; merged by id (the same skipped, other words kept as a copy); presets kept; the settings
    /// only when chosen; a broken, unknown or too big file changes nothing.</summary>
    private static void T546Backup()
    {
        string chat = NewDir("s647-backup"), files = NewDir("s647-backup-files");
        var model = S647Model();
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        string backup = Path.Combine(files, "backup.json");
        Guid first;
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var c = vm.HomeChat;
            S642Say(view, "備份的對話");
            Pump(() => !c.Answering && c.Lines.Count == 2);
            first = c.Id;
            c.Prefs.CustomPresets.Add(new ChatPreset("mine", "我的", "你是助理", 0.5, ChatThinking.Low));
            c.Prefs.Context = 16384;
            Wait(c.SavePrefs());
            var bytes = S647Get(c.Backup());
            File.WriteAllBytes(backup, bytes);
            var o = JsonNode.Parse(bytes)!.AsObject();
            True((string?)o["schema"] == ChatBackup.Schema && (int)o["counts"]!["conversations"]! == 1 && (int)o["counts"]!["presets"]! == 1, "the counts at the top");
            True(!o.ToJsonString().Contains("pairing", StringComparison.OrdinalIgnoreCase), "no bridge grants");
        }
        finally { Close(window, vm); }

        // another computer: the backup is imported through 設定 → 備份
        string other = NewDir("s647-backup-other");
        var (window2, vm2, view2) = S642Open(other, () => runtime);
        try
        {
            Pump(() => S621Has(view2, HN.Bar));
            var home = S644Home(view2);
            string? pick = backup;
            home.OpenPath = () => Task.FromResult<string?>(pick);
            var c = vm2.HomeChat;
            c.Prefs.CustomPresets.Add(new ChatPreset("own", "自己的", "x", 0.5, ChatThinking.Low));
            Wait(c.SavePrefs());
            Am2Settings(view2, vm2, home, "general");          // ACCOUNT_MENU segment 2 (B7 A): 設定 → Leaf Chat · 一般 → 備份
            Pump(() => S621Has(view2, HN.BackupImport));
            home = Am2Ask(view2, vm2, HN.BackupImport, h => h.OpenPath = () => Task.FromResult<string?>(pick));
            Pump(() => S621Has(view2, HN.BackupSheet));
            True((Named<TextBlock>(view2, HN.BackupCounts).Text ?? "").Contains('1', StringComparison.Ordinal) && Named<CheckBox>(view2, HN.BackupSettings).IsChecked == false, "what it holds; settings not chosen");
            S643Click(view2, HN.BackupGo);
            Pump(() => new ChatHistory(other).Load(first) is not null && c.Prefs.CustomPresets.Any(p => p.Id == "mine") && !c.Importing);
            True(c.Prefs.Context == 8192 && c.Prefs.CustomPresets.Any(p => p.Id == "own"), "settings kept; own presets kept, the backup's added");

            // again: the same skipped; changed words: a copy
            var again = S647Get(c.Import(ChatBackup.Read(backup).Content!, false))!;
            True(again is { Added: 0, Same: 1, Copied: 0 }, "the same: skipped");
            var changed = new ChatHistory(other).Load(first)! with { Title = "改過的" };
            True(new ChatHistory(other).Save(changed), "changed here");
            var copy = S647Get(c.Import(ChatBackup.Read(backup).Content!, false))!;
            True(copy is { Copied: 1 } && new ChatHistory(other).All().Count == 2 && new ChatHistory(other).Load(first)!.Title == "改過的", "other words: kept as a copy, this one not replaced");
            Guid mine = Guid.NewGuid();
            c.Prefs.Pinned.Add(mine);
            var withSettings = S647Get(c.Import(ChatBackup.Read(backup).Content!, true))!;
            True(withSettings.Settings && c.Prefs.Context == 16384 && c.Prefs.CustomPresets.Any(p => p.Id == "own") && c.Prefs.CustomPresets.Count(p => p.Id == "mine") == 1,
                "settings when chosen; own presets still kept, not twice");
            True(c.Prefs.Pinned.Contains(mine), "own pinned conversations stay pinned (agy647 #2)");
            var settingsless = new JsonObject { ["schema"] = ChatBackup.Schema, ["settings"] = new JsonObject(), ["conversations"] = new JsonArray() };
            File.WriteAllText(Path.Combine(files, "nosettings.json"), settingsless.ToJsonString());
            Eq("chat.backup.bad", ChatBackup.Read(Path.Combine(files, "nosettings.json")).Problem, "settings that are not Leaf Chat's: refused (agy647 #2)");

            // what cannot be read changes nothing
            string bad = Path.Combine(files, "bad.json"), newer = Path.Combine(files, "newer.json");
            File.WriteAllText(bad, "{ not json");
            File.WriteAllText(newer, new JsonObject { ["schema"] = "leaf.chat-backup/9", ["settings"] = new JsonObject(), ["conversations"] = new JsonArray() }.ToJsonString());
            Eq("chat.backup.bad", ChatBackup.Read(bad).Problem, "broken");
            Eq("chat.backup.schema", ChatBackup.Read(newer).Problem, "a schema not known");
            string big = Path.Combine(files, "big.json");
            using (var f = new FileStream(big, FileMode.CreateNew)) f.SetLength(ChatBackup.MaxBytes + 1);
            Eq("chat.backup.toobig", ChatBackup.Read(big).Problem, "over 200 MB: refused before it is read (agy647 #13)");
            File.Delete(big);
            Eq("chat.backup.bad", ChatBackup.Read(Path.Combine(files, "missing.json")).Problem, "a file not there");
            int count = new ChatHistory(other).All().Count;
            pick = bad;
            Am2Settings(view2, vm2, home, "general");
            Pump(() => S621Has(view2, HN.BackupImport));
            home = Am2Ask(view2, vm2, HN.BackupImport, h => h.OpenPath = () => Task.FromResult<string?>(pick));
            Pump(() => Named<TextBlock>(view2, HN.Status).Text == vm2.T("chat.backup.bad"));   // waited for (agy647 #13)
            True(!S621Has(view2, HN.BackupSheet) && new ChatHistory(other).All().Count == count, "a broken file: nothing changed");
        }
        finally { Close(window2, vm2); }
    }

    /// <summary>A voice for tests: what it was given; it reads until stopped.</summary>
    private sealed class S647Voice : IChatVoice
    {
        public bool Any = true, Chinese = true;
        public List<(string Text, string Language)> Said = [];
        public int Count { get { lock (Said) return Said.Count; } }
        public (string Text, string Language) At(int i) { lock (Said) return Said[i]; }
        public bool Available => Any;
        public bool Has(string language) => language == "zh" ? Chinese : true;

        private int _running;
        public int Running => Volatile.Read(ref _running);

        public void Speak(string text, string language, CancellationToken stop)
        {
            lock (Said) Said.Add((text, language));
            Interlocked.Increment(ref _running);
            try { stop.WaitHandle.WaitOne(TimeSpan.FromSeconds(20)); }
            finally { Interlocked.Decrement(ref _running); }
        }
    }

    /// <summary>T547 (P7 A): 朗讀: the words without Markdown, code or addresses; one at a time; again stops it; no voice; another language; 新對話 stops it.</summary>
    private static void T547Speak()
    {
        string chat = NewDir("s647-speak");
        var model = new S643Model { Wait = 5, Part = (call, i) => i == 0 ? new ChatPart("# 標題\n\n**重點**：見 https://example.invalid/x 和 [說明](https://example.invalid/y)。\n\n```py\nx=1\n```\n\n- 第一點", false) : null };
        var runtime = new S642Runtime(() => new ChatStart(model, null));
        var (window, vm, view) = S642Open(chat, () => runtime);
        var voice = new S647Voice();
        vm.HomeChat.Voice = voice;
        try
        {
            Pump(() => S621Has(view, HN.Bar));
            var c = vm.HomeChat;
            S642Say(view, "說說看");
            Pump(() => !c.Answering && S621Has(view, HN.LineSpeak(1)));
            S643Click(view, HN.LineSpeak(1));
            Pump(() => c.Speaking is not null && voice.Count == 1);
            string said = voice.At(0).Text;
            True(said.Contains("標題", StringComparison.Ordinal) && said.Contains("重點", StringComparison.Ordinal) && said.Contains("說明", StringComparison.Ordinal)
                 && said.Contains(vm.T("chat.speak.code"), StringComparison.Ordinal) && said.Contains("第一點", StringComparison.Ordinal), "the words: " + said);
            True(!said.Contains('#') && !said.Contains("**", StringComparison.Ordinal) && !said.Contains("example", StringComparison.Ordinal) && !said.Contains("x=1", StringComparison.Ordinal),
                "no symbols, addresses or code: " + said);
            Eq("zh", voice.At(0).Language, "the screen's language");
            Pump(() => Avalonia.Automation.AutomationProperties.GetName(Named<Button>(view, HN.LineSpeak(1)))!.StartsWith(vm.T("chat.speak.stop"), StringComparison.Ordinal));
            S643Click(view, HN.LineSpeak(1));
            Pump(() => c.Speaking is null);

            // one at a time: another answer stops the first (agy647 #13)
            S642Say(view, "再說一個");
            Pump(() => !c.Answering && S621Has(view, HN.LineSpeak(3)));
            S643Click(view, HN.LineSpeak(1));
            Pump(() => ReferenceEquals(c.Speaking, c.Lines[1]) && voice.Count == 2);
            S643Click(view, HN.LineSpeak(3));
            Pump(() => ReferenceEquals(c.Speaking, c.Lines[3]) && voice.Count == 3);
            True(voice.Running == 1, "only one voice reading: " + voice.Running);
            c.StopSpeaking();
            Pump(() => voice.Running == 0);

            // another language: the default voice reads, it says so
            Eq("chat.speak.otherlang", ChatSpeakNote(c, voice, chinese: false), "no Chinese voice");

            // 新對話 stops it
            voice.Chinese = true;
            S643Click(view, HN.LineSpeak(1));
            Pump(() => c.Speaking is not null);
            c.New();
            Pump(() => c.Speaking is null && voice.Running == 0);

            // no voice: nothing is read, the button grey with why
            S642Say(view, "說說看");
            Pump(() => !c.Answering && S621Has(view, HN.LineSpeak(1)));
            voice.Any = false;
            int before = voice.Count;
            Eq("chat.speak.novoice", ChatSpeakNote(c, voice, chinese: true), "no voice at all");
            Eq(before, voice.Count, "nothing read");
            True(c.NoVoice, "no voice: known from then on");
            Pump(() => !Named<Button>(view, HN.LineSpeak(1)).IsEnabled && (string?)ToolTip.GetTip(Named<Button>(view, HN.LineSpeak(1))) == vm.T("chat.speak.novoice"));
            True(ChatSpeech.Words(new string('字', 30_000), "") is { Length: ChatSpeech.MaxChars }, "at most MaxChars");
            Eq("", ChatSpeech.Words("```\ncode only\n```", ""), "only code: nothing but the word for it");
        }
        finally { Close(window, vm); }
    }

    private static string? ChatSpeakNote(HomeChatViewModel c, S647Voice voice, bool chinese)
    {
        voice.Chinese = chinese;
        c.StopSpeaking();
        var line = c.Lines.Last(l => l.Role == "assistant");
        var t = c.Speak(line);
        Pump(() => t.IsCompleted);
        return t.Result;
    }

    /// <summary>T548 (S6.47): every new word in Chinese and English, the same blanks.</summary>
    private static void T548Texts()
    {
        string[] prefixes = ["chat.export.", "chat.branch.", "chat.compact.", "chat.backup.", "chat.speak.", "chat.v10.cancel"];
        var zh = ShellText.ZhTable.Keys.Where(k => prefixes.Any(p => k.StartsWith(p, StringComparison.Ordinal))).ToHashSet();
        var en = ShellText.EnTable.Keys.Where(k => prefixes.Any(p => k.StartsWith(p, StringComparison.Ordinal))).ToHashSet();
        True(zh.Count >= 40 && zh.SetEquals(en), "the same keys: " + string.Join(",", zh.Except(en).Concat(en.Except(zh))));
        foreach (string k in zh)
        {
            int Blanks(string lang) => System.Text.RegularExpressions.Regex.Matches(ShellText.Get(lang, k), @"\{\d\}").Count;
            Eq(Blanks(ShellText.Zh), Blanks(ShellText.En), "blanks of " + k);
        }
    }
}
