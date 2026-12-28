using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>S6.47: 匯出 (P1-P3 A), 分支 (P4 A), 壓縮 (P5 A), 備份 (P6 A), 朗讀 (P7 A).</summary>
public sealed partial class HomeChatView
{
    public static partial class Names
    {
        public const string ExportSheet = "HomeChatExportSheet", ExportNoTable = "HomeChatExportNoTable", BranchFrom = "HomeChatBranchFrom", BranchMenu = "HomeChatBranchMenu",
            CompactCard = "HomeChatCompactCard", CompactUndo = "HomeChatCompactUndo", CompactOld = "HomeChatCompactOld", CompactSheet = "HomeChatCompactSheet",
            CompactGo = "HomeChatCompactGo", Compacting = "HomeChatCompacting", BackupExport = "HomeChatBackupExport", BackupImport = "HomeChatBackupImport",
            BackupSheet = "HomeChatBackupSheet", BackupCounts = "HomeChatBackupCounts", BackupSettings = "HomeChatBackupSettings", BackupGo = "HomeChatBackupGo",
            SlashCompact = "HomeChatSlashCompact", LineBranchUser = "HomeChatLineBranchUser";
        public static string ExportAs(string format) => "HomeChatExportAs_" + format;
        public static string LineBranches(int i) => "HomeChatLineBranches" + i.ToString(CultureInfo.InvariantCulture);
        public static string BranchItem(int k) => "HomeChatBranchItem" + k.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Where to save (the suggested name in, the path out; null: not chosen). Tests give their own; null: Windows' save dialog.</summary>
    internal Func<string, Task<string?>>? SavePath { get; set; }

    /// <summary>Which backup file to read; tests give their own; null: Windows' open dialog.</summary>
    internal Func<Task<string?>>? OpenPath { get; set; }

    /// <param name="start">S6.48: the folder the dialog opens in (a path, or "downloads"); null: the dialog's own choice.</param>
    private async Task<string?> AskSavePath(string suggested, string? start = null)
    {
        if (SavePath is { } given) return await given(suggested);
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanSave: true } storage) return null;
        string ext = System.IO.Path.GetExtension(suggested).TrimStart('.');
        Avalonia.Platform.Storage.IStorageFolder? folder = null;
        try
        {
            folder = start == "downloads" ? await storage.TryGetWellKnownFolderAsync(Avalonia.Platform.Storage.WellKnownFolder.Downloads)
                : start is not null && Directory.Exists(start) ? await storage.TryGetFolderFromPathAsync(start) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions { SuggestedFileName = suggested, DefaultExtension = ext, ShowOverwritePrompt = true, SuggestedStartLocation = folder });
        return file?.TryGetLocalPath();
    }

    private async Task<string?> AskOpenPath()
    {
        if (OpenPath is { } given) return await given();
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { CanOpen: true } storage) return null;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = _t("chat.backup.import"), FileTypeFilter = [new FilePickerFileType("Leaf Chat") { Patterns = ["*.json"] }],
        });
        return files.Count > 0 ? files[0].TryGetLocalPath() : null;
    }

    // ---------------------------------------------------------------- 匯出 (P1-P3 A)

    /// <summary>The four formats; Excel only with a table (it says why otherwise).</summary>
    internal void ShowExport(string title, string markdown) => Run(async () =>
    {
        // a long conversation is read off the window's thread (agy647 #10)
        bool table = await Task.Run(() => ChatExport.HasTable(markdown));
        ShowExport(title, markdown, table);
    });

    private void ShowExport(string title, string markdown, bool table)
    {
        var list = Stack(6);
        foreach (string format in ChatExport.Formats)
        {
            string f = format;
            var b = ChatLook.Button(Names.ExportAs(f), _t("chat.export." + f), ChatLook.IconText(f is "xlsx" ? "table" : f is "md" ? "code" : "file", _t("chat.export." + f), LeafMetrics.Body), "row",
                () => { CloseOverlay(); Run(() => ExportTo(f, title, markdown)); });
            b.IsEnabled = f != "xlsx" || table;
            list.Children.Add(b);
        }
        if (!table)
        {
            var why = ChatLook.Text(_t("chat.export.notable"), LeafMetrics.Small, "Muted", wrap: true);
            why.Name = Names.ExportNoTable;
            list.Children.Add(why);
        }
        Window(Names.ExportSheet, _t("chat.export.title"), Stack(10, ChatLook.Text(title, LeafMetrics.Body, "Text", FontWeight.SemiBold, wrap: true), list), 420);
    }

    private async Task ExportTo(string format, string title, string markdown)
    {
        if (await AskSavePath(ChatExport.FileName(title, format)) is not { } path) return;
        bool ok = await Task.Run(() => ChatExport.Bytes(format, markdown, title) is { } bytes && ChatExport.Write(path, bytes));
        if (ok) Say("chat.export.saved", System.IO.Path.GetFileName(path)); else Say("chat.export.failed");
    }

    private string AnswerTitle(int i) => (_vm.Title.Length > 0 ? _vm.Title : "Leaf Chat") + " " + N(i);

    // ---------------------------------------------------------------- 分支 (P4 A)

    private void BranchAt(ChatLine line) => Run(async () =>
    {
        if (await _vm.Branch(line) is null) Say("chat.branch.failed");
        else { Say("chat.branch.done"); ShowFolders(); }
    });

    /// <summary>Above a branch: "⎇ 從〈原對話〉分出來" (grey when it was deleted).</summary>
    private Control? BranchFromBar()
    {
        if (_vm.From is null) return null;
        string text = _vm.ParentGone ? _t("chat.branch.gone") : string.Format(CultureInfo.CurrentCulture, _t("chat.branch.from"), _vm.ParentTitle ?? "…");
        var b = ChatLook.Button(Names.BranchFrom, text, ChatLook.IconText("branch", text, LeafMetrics.Small, "Muted"), "chip", () => Run(async () =>
        {
            if (_vm.From is { } from && !await _vm.OpenSaved(from.Parent)) Say(_vm.Answering ? "chat.compact.busy" : "chat.branch.gone");
            ShowFolders();
        }));
        b.IsEnabled = !_vm.ParentGone && !_vm.Answering;
        b.HorizontalAlignment = HorizontalAlignment.Left;
        return b;
    }

    /// <summary>Under the turn a branch starts after: "⎇ 有 n 個分支", a menu of them.</summary>
    private Control? BranchMarker(int i, int[] counts)
    {
        if (_vm.Branches.Count == 0) return null;          // S6.68 (F5 A)
        int turns = counts[i];
        if (turns == 0 || (i + 1 < counts.Length && counts[i + 1] == turns)) return null;
        var mine = _vm.Branches.Where(b => b.Turn == turns).ToList();
        if (mine.Count == 0) return null;
        string text = string.Format(CultureInfo.CurrentCulture, _t("chat.branch.count"), mine.Count);
        Button? marker = null;
        marker = ChatLook.Button(Names.LineBranches(i), text, ChatLook.IconText("branch", text, LeafMetrics.Small, "AccentText"), "chip", () =>
        {
            var body = Stack(2);
            for (int k = 0; k < mine.Count; k++)
            {
                var (id, title, _) = mine[k];
                body.Children.Add(ChatLook.Button(Names.BranchItem(k), title, ChatLook.IconText("branch", title.Length > 0 ? title : "…", LeafMetrics.Small + 1), "row", () => Run(async () =>
                {
                    CloseOverlay();
                    if (!await _vm.OpenSaved(id)) Say(_vm.Answering ? "chat.compact.busy" : "chat.branch.gone");
                    ShowFolders();
                })));
            }
            Menu(marker!, Names.BranchMenu, body, 280);
        });
        marker.HorizontalAlignment = HorizontalAlignment.Left;
        marker.IsEnabled = !_vm.Answering;
        return marker;
    }

    // ---------------------------------------------------------------- 壓縮 (P5 A)

    /// <summary>Asks once (the model in use writes it), then writes the summary.</summary>
    internal void ShowCompact()
    {
        var text = ChatLook.Text(string.Format(CultureInfo.CurrentCulture, _t("chat.compact.confirm"), HomeChatViewModel.KeptRounds), LeafMetrics.Body, "Text", wrap: true);
        Window(Names.CompactSheet, _t("chat.v10.ctx.compact"), text, 460, Row(Plain(Names.LaterOk, "chat.v10.cancel", CloseOverlay), Primary(Names.CompactGo, "chat.compact.go", () =>
        {
            CloseOverlay();
            // S6.48 (N6 A): with a cloud model the conversation's turns go out: asked first
            if (CloudReady(() => Run(async () => Say(await _vm.Compact())))) Run(async () => Say(await _vm.Compact()));
        })));
    }

    /// <summary>The summary's card: what stands for the first turns, and 還原.</summary>
    private Control SummaryCard(ChatSummary s)
    {
        var undo = Plain(Names.CompactUndo, "chat.compact.undo", () => { if (_vm.Uncompact()) Say("chat.compact.undone"); });
        undo.IsEnabled = !_vm.Answering;
        var card = new Border
        {
            Name = Names.CompactCard, CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10), BorderThickness = new Thickness(1),
            Child = Stack(6, ChatLook.IconText("bolt", string.Format(CultureInfo.CurrentCulture, _t("chat.compact.card"), s.Turns) + (s.Auto ? _t("chat.compact.auto") : ""), LeafMetrics.Small + 1, "AccentText"),
                ChatLook.Text(s.Text, LeafMetrics.Small + 1, "Text", wrap: true), undo),
        };
        card[!Border.BackgroundProperty] = ChatLook.Res("AccentSoft");
        card[!Border.BorderBrushProperty] = ChatLook.Res("Line");
        AutomationProperties.SetName(card, string.Format(CultureInfo.CurrentCulture, _t("chat.compact.card"), s.Turns) + "：" + s.Text);
        return card;
    }

    // ---------------------------------------------------------------- 備份 (P6 A)

    private Control BackupRow() => Field(_t("chat.v10.set.backup"), Stack(6, ChatLook.Text(_t("chat.backup.about"), LeafMetrics.Small, "Muted", wrap: true),
        Row(Plain(Names.BackupExport, "chat.backup.export", () => Run(ExportBackup)), Plain(Names.BackupImport, "chat.backup.import", () => Run(ImportBackup)))));

    private async Task ExportBackup()
    {
        if (await AskSavePath("leaf-chat-backup-" + DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".json") is not { } path) return;
        var bytes = await _vm.Backup();
        bool ok = await Task.Run(() => ChatExport.Write(path, bytes));
        if (ok) Say("chat.backup.saved", System.IO.Path.GetFileName(path)); else Say("chat.backup.failed");
    }

    private async Task ImportBackup()
    {
        if (await AskOpenPath() is not { } path) return;
        var (content, problem) = await Task.Run(() => ChatBackup.Read(path));
        if (content is null) { Say(problem ?? "chat.backup.bad"); return; }
        var counts = ChatLook.Text(string.Format(CultureInfo.CurrentCulture, _t("chat.backup.counts"), content.Conversations.Count, content.Presets, content.Templates, content.Skills,
            content.Created == DateTimeOffset.MinValue ? "—" : content.Created.LocalDateTime.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)), LeafMetrics.Body, "Text", wrap: true);
        counts.Name = Names.BackupCounts;
        var settings = new CheckBox { Name = Names.BackupSettings, Content = _t("chat.backup.settings"), IsChecked = false };
        AutomationProperties.SetName(settings, _t("chat.backup.settings"));
        Window(Names.BackupSheet, _t("chat.backup.import"), Stack(10, counts, ChatLook.Text(_t("chat.backup.merge"), LeafMetrics.Small, "Muted", wrap: true), settings), 480,
            Row(Plain(Names.LaterOk, "chat.v10.cancel", CloseOverlay), Primary(Names.BackupGo, "chat.backup.go", () =>
            {
                bool use = settings.IsChecked == true;
                CloseOverlay();
                Run(async () =>
                {
                    var r = await _vm.Import(content, use);
                    if (r is null) { Say("chat.compact.busy"); return; }
                    Say("chat.backup.done", r.Added, r.Same, r.Copied, r.Failed);
                    ShowPrefs();
                    ShowFolders();
                });
            })));
    }
}
