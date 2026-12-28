// From Leaf Stem v5.4.0 (3cade0c), S6.60.
namespace LeafStem.Core.Actions;

/// <summary>
/// Unified lightweight action definition shared across the PyCharm-style Top Main Menu
/// and the Ctrl+K Command Palette / Search Everywhere overlay.
/// </summary>
public sealed record LeafActionDefinition(
    string Id,
    string Category,
    string Title,
    string? ShortcutGesture,
    Action Execute,
    string Subtitle = "",
    bool IsCheckable = false,
    Func<bool>? IsCheckedProvider = null,
    Func<bool>? IsEnabledProvider = null)
{
    public bool IsChecked => IsCheckedProvider?.Invoke() ?? false;
    public bool IsEnabled => IsEnabledProvider?.Invoke() ?? true;

    public string DisplayTitleWithShortcut =>
        string.IsNullOrWhiteSpace(ShortcutGesture)
            ? Title
            : $"{Title} ({ShortcutGesture})";
}

/// <summary>
/// Central thread-safe registry of IDE actions grouped by PyCharm top-menu categories
/// (File, Edit, View, Navigate, Code, Refactor, Run, Tools, VCS, Window, Help) plus auxiliary categories.
/// </summary>
public sealed class LeafActionRegistry
{
    public static readonly IReadOnlyList<string> StandardMenuCategories =
    [
        "File",
        "Edit",
        "View",
        "Navigate",
        "Code",
        "Refactor",
        "Run",
        "Tools",
        "VCS",
        "Window",
        "Help"
    ];

    private readonly object _gate = new();
    private readonly List<LeafActionDefinition> _ordered = new();
    private readonly Dictionary<string, LeafActionDefinition> _byId = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<LeafActionDefinition> AllActions
    {
        get
        {
            lock (_gate)
            {
                return _ordered.ToList();
            }
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _ordered.Count;
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _ordered.Clear();
            _byId.Clear();
        }
    }

    public void Register(LeafActionDefinition action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (string.IsNullOrWhiteSpace(action.Id))
        {
            throw new ArgumentException("Action Id cannot be empty.", nameof(action));
        }

        if (string.IsNullOrWhiteSpace(action.Category))
        {
            throw new ArgumentException("Action Category cannot be empty.", nameof(action));
        }

        if (string.IsNullOrWhiteSpace(action.Title))
        {
            throw new ArgumentException("Action Title cannot be empty.", nameof(action));
        }

        lock (_gate)
        {
            if (_byId.TryGetValue(action.Id, out var existing))
            {
                int idx = _ordered.IndexOf(existing);
                if (idx >= 0)
                {
                    _ordered[idx] = action;
                }
                else
                {
                    _ordered.Add(action);
                }
            }
            else
            {
                _ordered.Add(action);
            }

            _byId[action.Id] = action;
        }
    }

    public void RegisterRange(IEnumerable<LeafActionDefinition> actions)
    {
        ArgumentNullException.ThrowIfNull(actions);
        foreach (var action in actions)
        {
            Register(action);
        }
    }

    public bool TryGet(string id, out LeafActionDefinition? action)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            action = null;
            return false;
        }

        lock (_gate)
        {
            return _byId.TryGetValue(id, out action);
        }
    }

    public LeafActionDefinition? GetById(string id) =>
        TryGet(id, out var action) ? action : null;

    public bool TryExecute(string id)
    {
        if (!TryGet(id, out var action) || action is null || !action.IsEnabled)
        {
            return false;
        }

        action.Execute();
        return true;
    }

    public IReadOnlyList<LeafActionDefinition> GetByCategory(string category)
    {
        if (string.IsNullOrWhiteSpace(category))
        {
            return Array.Empty<LeafActionDefinition>();
        }

        lock (_gate)
        {
            return _ordered
                .Where(a => string.Equals(a.Category, category, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
    }

    public IReadOnlyList<string> GetCategories()
    {
        lock (_gate)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<string>();
            foreach (var a in _ordered)
            {
                if (seen.Add(a.Category))
                {
                    list.Add(a.Category);
                }
            }

            return list;
        }
    }

    public IReadOnlyList<LeafActionDefinition> Search(string? query)
    {
        string q = query?.Trim() ?? string.Empty;
        lock (_gate)
        {
            if (q.Length == 0)
            {
                return _ordered.ToList();
            }

            return _ordered
                .Where(a =>
                    a.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    a.Category.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    a.Id.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    a.Subtitle.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrWhiteSpace(a.ShortcutGesture) && a.ShortcutGesture.Contains(q, StringComparison.OrdinalIgnoreCase)))
                .ToList();
        }
    }
}

/// <summary>
/// Callback bindings used to wire the 11 PyCharm-style top menu categories into <see cref="LeafActionRegistry"/>.
/// </summary>
public sealed class LeafWorkbenchActionHandlers
{
    public Action OpenProjectFolder { get; init; } = static () => { };
    public Action NewFile { get; init; } = static () => { };
    public Action NewScratchFile { get; init; } = static () => { };
    public Action OpenFile { get; init; } = static () => { };
    public Action SaveFile { get; init; } = static () => { };
    public Action SaveAllFiles { get; init; } = static () => { };
    public Action SaveFileAs { get; init; } = static () => { };
    public Action CloseProject { get; init; } = static () => { };
    public Action OpenSettings { get; init; } = static () => { };
    public Action ShowLocalHistory { get; init; } = static () => { };
    public Action ReloadAllFromDisk { get; init; } = static () => { };
    public Action RepairIde { get; init; } = static () => { };
    public Action InvalidateCaches { get; init; } = static () => { };
    public Action TogglePowerSaveMode { get; init; } = static () => { };
    public Func<bool> IsPowerSaveMode { get; init; } = static () => false;
    public Action ExitApplication { get; init; } = static () => { };

    public Action Undo { get; init; } = static () => { };
    public Action Redo { get; init; } = static () => { };
    public Action Cut { get; init; } = static () => { };
    public Action Copy { get; init; } = static () => { };
    public Action Paste { get; init; } = static () => { };
    public Action Find { get; init; } = static () => { };
    public Action Replace { get; init; } = static () => { };
    public Action FindInFiles { get; init; } = static () => { };
    public Action ToggleReadOnlyEditMode { get; init; } = static () => { };

    public Action SwitchToAgentMode { get; init; } = static () => { };
    public Func<bool> IsAgentMode { get; init; } = static () => false;
    public Action SwitchToEditorMode { get; init; } = static () => { };
    public Func<bool> IsEditorMode { get; init; } = static () => true;
    public Action SwitchToCompanionMode { get; init; } = static () => { };
    public Func<bool> IsCompanionMode { get; init; } = static () => false;
    public Action ToggleLeftSidebar { get; init; } = static () => { };
    public Action ToggleStructurePanel { get; init; } = static () => { };
    public Func<bool> IsStructurePanelOpen { get; init; } = static () => false;
    public Action ToggleTestExplorerPanel { get; init; } = static () => { };
    public Func<bool> IsTestExplorerPanelOpen { get; init; } = static () => false;
    public Action ToggleRightPanel { get; init; } = static () => { };
    public Action ToggleBottomTerminal { get; init; } = static () => { };
    public Action ToggleTheme { get; init; } = static () => { };
    public Action ZoomInFont { get; init; } = static () => { };
    public Action ZoomOutFont { get; init; } = static () => { };
    public Action ResetFontZoom { get; init; } = static () => { };
    public Action ToggleTopMenuPinned { get; init; } = static () => { };
    public Func<bool> IsTopMenuPinned { get; init; } = static () => true;

    public Action SearchEverywhere { get; init; } = static () => { };
    public Action GoToFile { get; init; } = static () => { };
    public Action GoToDefinition { get; init; } = static () => { };
    public Action SwitchTab { get; init; } = static () => { };

    public Action ReformatCode { get; init; } = static () => { };
    public Action FoldAll { get; init; } = static () => { };
    public Action UnfoldAll { get; init; } = static () => { };
    public Action FoldCurrentBlock { get; init; } = static () => { };
    public Action UnfoldCurrentBlock { get; init; } = static () => { };
    public Action ToggleLineComment { get; init; } = static () => { };
    public Action DuplicateLine { get; init; } = static () => { };
    public Action AutoIndentSelection { get; init; } = static () => { };

    public Action RenameSymbol { get; init; } = static () => { };
    public Action RenameFile { get; init; } = static () => { };
    public Action RequestAiRefactorReview { get; init; } = static () => { };

    public Action RunActiveFile { get; init; } = static () => { };
    public Action EditRunConfigurations { get; init; } = static () => { };
    public Action StopProcess { get; init; } = static () => { };
    public Action SelectPythonInterpreter { get; init; } = static () => { };
    public Action ViewInstalledPackages { get; init; } = static () => { };

    public Action LaunchQuickEdit { get; init; } = static () => { };
    public Action RescanPythonCondaAndAiApps { get; init; } = static () => { };
    public Action OpenWindowsContextMenuSettings { get; init; } = static () => { };
    public Action OpenMcpStatus { get; init; } = static () => { };

    public Action OpenGitChangesPanel { get; init; } = static () => { };
    public Action CreateGitWorktree { get; init; } = static () => { };
    public Action RefreshGitStatus { get; init; } = static () => { };

    public Action EnterAmbientPillMode { get; init; } = static () => { };
    public Action ResetWindowLayout { get; init; } = static () => { };

    public Action ShowKeyboardShortcuts { get; init; } = static () => { };
    public Action OpenCrashLogDirectory { get; init; } = static () => { };
    public Action ShowAboutDialog { get; init; } = static () => { };
}

public static class LeafWorkbenchActionCatalog
{
    public static void RegisterStandardIdeActions(LeafActionRegistry registry, LeafWorkbenchActionHandlers? handlers = null)
    {
        ArgumentNullException.ThrowIfNull(registry);
        var h = handlers ?? new LeafWorkbenchActionHandlers();

        registry.RegisterRange(
        [
            // 1. File
            new("file.open_project", "File", "New Project / 開啟資料夾...", null, h.OpenProjectFolder, "唯讀載入專案資料夾樹狀結構並同步索引與 .idea 組態"),
            new("file.new_file", "File", "New File", "Ctrl+N", h.NewFile, "建立新的空白暫存頁籤並直接進入原色編輯"),
            new("file.new_scratch", "File", "New Scratch File...", "Ctrl+Alt+Shift+Insert", h.NewScratchFile, "選擇 21+ 語言於本機 scratches 目錄建立持久化草稿檔"),
            new("file.open_file", "File", "Open...", "Ctrl+O", h.OpenFile, "開啟單一檔案至中央多分頁檢視器"),
            new("file.save", "File", "Save", "Ctrl+S", h.SaveFile, "透過人類寫入通道儲存目前檔案並記錄 Local History"),
            new("file.save_all", "File", "Save All", "Ctrl+Shift+S", h.SaveAllFiles, "儲存所有已修改的編輯中分頁"),
            new("file.save_as", "File", "Save As...", null, h.SaveFileAs, "將目前分頁另存至指定路徑"),
            new("file.close_project", "File", "Close Project", null, h.CloseProject, "關閉目前開啟的專案資料夾"),
            new("file.settings", "File", "Settings...", "Ctrl+Alt+S", h.OpenSettings, "開啟模型引擎與工作台環境設定"),
            new("file.local_history", "File", "Show Local History...", null, h.ShowLocalHistory, "開啟獨立於 Git 的本機時間軸歷史快照與差異還原視窗"),
            new("file.reload_from_disk", "File", "Reload All from Disk", "Ctrl+Alt+Y", h.ReloadAllFromDisk, "重新載入檔案樹與所有未修改分頁的最新磁碟內容"),
            new("file.repair_ide", "File", "Repair IDE...", null, h.RepairIde, "執行本機健康診斷（Python/Conda、FileWatcher、127.0.0.1 引擎、crash.log）"),
            new("file.invalidate_caches", "File", "Invalidate Caches...", null, h.InvalidateCaches, "清除並重建 BM25 索引、Python 套件快取與暫存快取"),
            new("file.power_save_mode", "File", "Power Save Mode", null, h.TogglePowerSaveMode, "暫停背景檔案自動重索引與週期模型探測以節省系統資源", IsCheckable: true, IsCheckedProvider: h.IsPowerSaveMode),
            new("file.exit", "File", "Exit", "Alt+F4", h.ExitApplication, "安全關閉 Leaf Stem 視窗"),

            // 2. Edit
            new("edit.undo", "Edit", "Undo", "Ctrl+Z", h.Undo, "復原目前編輯器中的上一步修改"),
            new("edit.redo", "Edit", "Redo", "Ctrl+Y", h.Redo, "重做目前編輯器中的下一步修改"),
            new("edit.cut", "Edit", "Cut", "Ctrl+X", h.Cut, "剪下選取文字（限人類編輯模式）"),
            new("edit.copy", "Edit", "Copy", "Ctrl+C", h.Copy, "複製選取文字至剪貼簿"),
            new("edit.paste", "Edit", "Paste", "Ctrl+V", h.Paste, "從剪貼簿貼上文字（限人類編輯模式）"),
            new("edit.find", "Edit", "Find", "Ctrl+F", h.Find, "於目前分頁內搜尋文字或正規表達式"),
            new("edit.replace", "Edit", "Replace", "Ctrl+H", h.Replace, "於目前分頁內執行搜尋與取代"),
            new("edit.find_in_files", "Edit", "Find in Files", "Ctrl+Shift+F", h.FindInFiles, "展開跨檔精準／正規表達式／BM25 全文搜尋"),
            new("edit.toggle_edit_mode", "Edit", "Toggle Read-Only / Edit Mode", "Ctrl+E", h.ToggleReadOnlyEditMode, "切換目前分頁之唯讀保護或人類直接編輯模式"),

            // 3. View
            new("view.mode_agent", "View", "視角：Agent 寬幅協作", null, h.SwitchToAgentMode, "切換至寬敞置中 LEAF SQUAD 多代理協作視角", IsCheckable: true, IsCheckedProvider: h.IsAgentMode),
            new("view.mode_editor", "View", "視角：Editor 經典工作台", null, h.SwitchToEditorMode, "切換至經典三欄式 IDE 編輯器視角", IsCheckable: true, IsCheckedProvider: h.IsEditorMode),
            new("view.mode_companion", "View", "視角：副手協作模式", null, h.SwitchToCompanionMode, "切換至外部 AI 應用副手監聽與交接包視角", IsCheckable: true, IsCheckedProvider: h.IsCompanionMode),
            new("view.toggle_left_sidebar", "View", "開關左側邊欄", "Ctrl+B", h.ToggleLeftSidebar, "顯示或隱藏左側檔案總管／搜尋／Git 側邊欄"),
            new("view.toggle_structure", "View", "Structure (結構大綱)", "Alt+7", h.ToggleStructurePanel, "開啟或收合 PyCharm 風格程式碼符號階層大綱視圖", IsCheckable: true, IsCheckedProvider: h.IsStructurePanelOpen),
            new("view.toggle_test_explorer", "View", "Test Explorer (Alt+8)", "Alt+8", h.ToggleTestExplorerPanel, "開啟或收合原生測試總管（C# xUnit/NUnit/MSTest 與 Python pytest/unittest 離線探索與執行）", IsCheckable: true, IsCheckedProvider: h.IsTestExplorerPanelOpen),
        new("view.toggle_right_panel", "View", "開關右側 AI 面板", null, h.ToggleRightPanel, "顯示或隱藏右側 LEAF SQUAD 協作面板"),
            new("view.toggle_terminal", "View", "開關底部終端機", "Ctrl+`", h.ToggleBottomTerminal, "顯示或收合底部終端機與問題清單面板"),
            new("view.toggle_theme", "View", "切換深淺主題", null, h.ToggleTheme, "於溫潤葉紙（淺色）與深林苔蘚（深色）雙主題間切換"),
            new("view.zoom_in", "View", "放大編輯器字體", "Ctrl++", h.ZoomInFont, "放大中央程式碼編輯器字級"),
            new("view.zoom_out", "View", "縮小編輯器字體", "Ctrl+-", h.ZoomOutFont, "縮小中央程式碼編輯器字級"),
            new("view.zoom_reset", "View", "重設編輯器字體大小", "Ctrl+0", h.ResetFontZoom, "還原編輯器預設 12px 字級"),
            new("view.toggle_menu_pin", "View", "常駐展開頂部主選單列", null, h.ToggleTopMenuPinned, "在頂部標題列常駐展開 11 組選單或收合至漢堡圖示", IsCheckable: true, IsCheckedProvider: h.IsTopMenuPinned),

            // 4. Navigate
            new("navigate.search_everywhere", "Navigate", "Search Everywhere / Command Palette", "Ctrl+K", h.SearchEverywhere, "全域模糊搜尋並執行所有註冊動作與指令"),
            new("navigate.go_to_file", "Navigate", "Go to File...", "Ctrl+P", h.GoToFile, "依檔名快速跳轉開啟專案檔案"),
            new("navigate.go_to_definition", "Navigate", "Go to Definition", "F12", h.GoToDefinition, "跳轉至游標所在類別、函式、方法或變數之同檔／跨檔定義位置 (亦支援 Ctrl+Click)"),
            new("navigate.switch_tab", "Navigate", "Switch Tab", "Ctrl+Tab", h.SwitchTab, "循環切換目前開啟的工作台分頁"),

            // 5. Code
            new("code.reformat_code", "Code", "Reformat Code (一鍵格式化)", "Ctrl+Alt+L", h.ReformatCode, "依語言自動選用 ruff / black / dotnet format / System.Text.Json 或內建智慧縮排整理"),
            new("code.fold_all", "Code", "Fold All (全部收合)", "Ctrl+Shift+-", h.FoldAll, "收合目前檔案中所有可折疊的類別、函式、區塊與多行註解"),
            new("code.unfold_all", "Code", "Unfold All (全部展開)", "Ctrl+Shift+=", h.UnfoldAll, "展開目前檔案中所有已折疊的程式碼區塊"),
            new("code.fold_current", "Code", "Fold Current Block (收合目前區塊)", "Ctrl+-", h.FoldCurrentBlock, "收合游標所在最內層之可折疊程式碼區塊"),
            new("code.unfold_current", "Code", "Unfold Current Block (展開目前區塊)", "Ctrl+=", h.UnfoldCurrentBlock, "展開游標所在之已折疊程式碼區塊"),
            new("code.toggle_line_comment", "Code", "Toggle Line Comment (切換行註解)", "Ctrl+/", h.ToggleLineComment, "依目前語言自動為所在行或選取區塊加上／移除單行註解"),
            new("code.duplicate_line", "Code", "Duplicate Line (複製目前行)", "Ctrl+D", h.DuplicateLine, "於下一行快速複製目前游標所在程式碼行"),
            new("code.auto_indent", "Code", "Auto-Indent Selection (自動縮排選取區塊)", "Ctrl+Alt+I", h.AutoIndentSelection, "依語言語法區塊自動整理選取範圍縮排"),

            // 6. Refactor
            new("refactor.rename_symbol", "Refactor", "Rename Symbol...", "Shift+F6", h.RenameSymbol, "透過 AST / 詞法掃描預覽符號重命名（排除字串與註解，確認後才經人類通道寫入並記錄 Local History）"),
            new("refactor.rename_file", "Refactor", "Rename File...", "F2", h.RenameFile, "安全重新命名目前選取或開啟的專案檔案並同步分頁"),
            new("refactor.request_ai_review", "Refactor", "呼叫 AI 唯讀重構提案 (Request Review)", null, h.RequestAiRefactorReview, "將目前檔案唯讀送交審查代理產出 Diff 重構提案（絕不覆寫原檔）"),

            // 7. Run
            new("run.active_file", "Run", "Run Active File", "F5", h.RunActiveFile, "以目前執行組態或選定的 Conda / Python 解譯器執行"),
            new("run.edit_configurations", "Run", "Edit / Select Run Configuration...", null, h.EditRunConfigurations, "管理命名執行組態與檢視唯讀匯入之 .idea/runConfigurations"),
            new("run.stop_process", "Run", "Stop Process", "Ctrl+F2", h.StopProcess, "立即終止目前終端機執行中的子程序樹"),
            new("run.select_interpreter", "Run", "Select Python Interpreter...", null, h.SelectPythonInterpreter, "切換本機專案 Venv、Anaconda / Conda 或系統 Python 解譯器"),
            new("run.view_packages", "Run", "View Installed Packages...", null, h.ViewInstalledPackages, "離線秒讀目前 Python / Conda 環境已安裝套件清單"),

            // 8. Tools
            new("tools.quick_edit", "Tools", "Leaf QuickEdit 獨立快編視窗", null, h.LaunchQuickEdit, "開啟極速獨立原色語法著色編輯視窗"),
            new("tools.rescan_environments", "Tools", "重新掃描本機 Python / Conda / AI 應用", null, h.RescanPythonCondaAndAiApps, "深度重掃本機 Python、Conda 環境與外部 AI 工具設定"),
            new("tools.windows_context_menu", "Tools", "Windows 右鍵選單整合設定...", null, h.OpenWindowsContextMenuSettings, "管理免系統管理員權限 (HKCU) 檔案總管右鍵快編選單"),
            new("tools.mcp_status", "Tools", "MCP 工具狀態 (/mcp)", null, h.OpenMcpStatus, "開啟本機 stdio MCP 安全沙盒與唯讀攔截狀態面板"),

            // 9. VCS
            new("vcs.git_changes", "VCS", "Git Changes 面板", null, h.OpenGitChangesPanel, "開啟左側本機 Git 變更樹與 HEAD 差異檢視"),
            new("vcs.create_worktree", "VCS", "Create Git Worktree...", null, h.CreateGitWorktree, "建立隔離實驗分支 Git Worktree 資料夾"),
            new("vcs.refresh_git", "VCS", "Refresh Git Status", null, h.RefreshGitStatus, "立即重新整理目前專案本機 Git 狀態"),

            // 10. Window
            new("window.ambient_pill", "Window", "精簡浮動膠囊模式", null, h.EnterAmbientPillMode, "縮小為置頂葉脈浮動膠囊微件持續監看進度"),
            new("window.reset_layout", "Window", "重置視窗版面", null, h.ResetWindowLayout, "還原預設 Editor 三欄寬度、收合抽屜並重設字級"),

            // 11. Help
            new("help.shortcuts", "Help", "快捷鍵與功能速查", "F1", h.ShowKeyboardShortcuts, "檢視 Leaf Stem v5.4.0 完整鍵盤快捷鍵與工作流"),
            new("help.open_crash_log_dir", "Help", "開啟 crash.log 目錄", null, h.OpenCrashLogDirectory, "於檔案總管開啟 %LOCALAPPDATA%\\LeafStem 診斷日誌目錄"),
            new("help.about", "Help", "關於 Leaf Stem", null, h.ShowAboutDialog, "檢視版本資訊、預設離線與原檔唯讀架構保證")
        ]);
    }
}
