namespace DuplexScanPDF.Notes.UI.Views;

/// <summary>S4.10 R5 contract (spec `_handoff/S4_10_R5_NOTES_SPEC_zh_TW.md` 2-3, dispatch
/// `_handoff/S4_10_R5_CODEX_DISPATCH_zh_TW.md`): the control names of the notes centre's flow layout. Shell.Tests T89-T93
/// find the controls by these names. Written by Claude before the screens; the implementing branches do not rename or
/// remove any of them. The names marked "old" existed before R5 and are kept (Notes.UI.Tests and smoke scenarios).</summary>
public static class NotesNames
{
    // ------------------------------------------------------------------ 所有筆記 (part A)
    /// <summary>The one header row: title, count, 匯入 PDF, search, view pills.</summary>
    public const string Header = "NotesHeader";
    public const string Title = "NotesTitle";
    /// <summary>old: the number of notes (TextBlock).</summary>
    public const string Count = "CountLabel";
    /// <summary>Primary LeafButton, runs ImportPdfCommand.</summary>
    public const string ImportPdf = "ImportPdfButton";
    /// <summary>Icon LeafButton (glyph "search"): opens the search box; Esc in the box closes it.</summary>
    public const string SearchToggle = "SearchToggle";
    /// <summary>old: the search TextBox.</summary>
    public const string SearchBox = "SearchBox";

    /// <summary>The view pills (LeafSegments group of RadioButtons) 所有筆記｜關係圖｜白板, shown on all three screens.</summary>
    public const string ViewPills = "ViewPills";
    public const string ViewAll = "ViewAllNotes";
    public const string ViewGraph = "ViewGraph";
    /// <summary>The 白板 pill keeps the old name of the ☰ menu's 白板 button (now a RadioButton).</summary>
    public const string ViewBoards = "BoardsButton";
    public static readonly string[] ViewItems = [ViewAll, ViewGraph, ViewBoards, KnowledgeNames.ViewTasks, KnowledgeNames.ViewTable];

    /// <summary>Filter chips (ToggleButtons, as before): 全部、有錄音、PDF、最近 7 天.</summary>
    public const string FilterAll = "FilterAll", FilterRecording = "FilterRecording", FilterPdf = "FilterPdf", FilterRecent = "FilterRecent";
    public static readonly string[] FilterItems = [FilterAll, FilterRecording, FilterPdf, FilterRecent];

    /// <summary>S6.29: shown only in Leaf Studio: the two kinds of notes, 新增… and its panel, and the line that says the
    /// projects' notes could not be read.</summary>
    public const string FilterHandwritten = "FilterHandwritten", FilterDocument = "FilterDocument", New = "NewNoteButton", NewPanel = "NewNoteHost",
        NewHandwritten = "NewNoteHandwritten", NewDocument = "NewNoteDocument", NewTitle = "NewNoteTitle", NewProject = "NewNoteProject",
        NewMake = "NewNoteMake", NewCancel = "NewNoteCancel", NewHint = "NewNoteHint", NewProblem = "NewNoteProblem", DocumentsProblem = "DocumentsProblem";

    /// <summary>S6.83l (K10, K11 A): the round 新筆記 button (paper and pen) at the lower right of 所有筆記, and the new
    /// note it opens: header (Draft + Header), back (Draft + Back), tools (Draft + Tools) with 手寫, the title box, the
    /// line saying where it is kept, the reason a save failed and the text.</summary>
    public const string NewQuick = "NewNoteQuick", NewQuickIcon = "NewNoteQuickIcon", DraftPrefix = "Draft", DraftTitle = "DraftTitleBox",
        DraftFolder = "DraftFolder", DraftProblem = "DraftProblem", DraftHandwrite = "DraftHandwrite", DraftBody = "DraftBody", DraftView = "DraftView";
    /// <summary>S6.83l (K9 A): a card's group colour strip and its ⋯ (pages, links, where it is).</summary>
    public const string CardStrip = "CardStrip", CardMore = "CardMore";

    /// <summary>The bottom rail (ActionRail) with two segments.</summary>
    public const string Rail = "NotesRail";
    public const int RailView = 0, RailFolders = 1;
    /// <summary>The ViewStateIcon on the view segment's chip.</summary>
    public const string ViewIcon = "NotesViewIcon";
    /// <summary>View segment: cards / list pills, modified / title pills (RadioButtons), rescan (icon LeafButton).</summary>
    public const string LayoutCards = "LayoutCards", LayoutList = "LayoutList", SortModified = "SortModified", SortTitle = "SortTitle", Rescan = "RescanButton";
    /// <summary>Folder segment: the list of roots (ItemsControl); each row's remove button is named RemoveRootPrefix + its
    /// index (0, 1, ...); old "add folder" button (LeafButton) and the old message line.</summary>
    public const string RootList = "RootList";
    public const string RemoveRootPrefix = "RemoveRoot";
    public const string AddRoot = "AddRootButton";
    public const string RootMessage = "RootMessage";
    /// <summary>Which rail segment each always-visible control lives in (the root message, hidden until there is a
    /// problem, and the per-folder remove buttons are in the folder segment too and are checked separately).</summary>
    public static readonly (string Name, int Segment)[] SegmentOf =
    [
        (LayoutCards, RailView), (LayoutList, RailView), (SortModified, RailView), (SortTitle, RailView), (Rescan, RailView),
        (RootList, RailFolders), (AddRoot, RailFolders),
    ];
    /// <summary>The card grid and list (old).</summary>
    public const string CardRows = "CardRows";

    // ------------------------------------------------------------------ the other five screens (part B)
    /// <summary>Sub-screen header parts: each of the note, board and PDF import screens has a header (the screen's
    /// prefix + "Header"), an icon back button (prefix + "Back", glyph "back", tooltip 回到所有筆記) and a tool pill
    /// (prefix + "Tools").</summary>
    public const string DetailPrefix = "Detail", CanvasPrefix = "Canvas", ImportPrefix = "Import";
    public static string HeaderOf(string prefix) => prefix + "Header";
    public static string BackOf(string prefix) => prefix + "Back";
    public static string ToolsOf(string prefix) => prefix + "Tools";
    public static readonly string[] SubScreens = [DetailPrefix, CanvasPrefix, ImportPrefix];

    /// <summary>Note screen: 編輯文字 and 在關係圖中查看 in the tool pill (LeafButtons with text); while editing 取消
    /// (secondary) and 存檔 (primary). The links column and the rename dialog are Leaf cards (old names).</summary>
    public const string Edit = "EditButton", ShowInGraph = "ShowInGraphButton", CancelEdit = "CancelEditButton", SaveNote = "SaveButton";
    public const string SidePanel = "SidePanel", RenameDialog = "RenameDialog";

    /// <summary>Board screen tool pill: undo, redo | add text, add note, add PDF page, add image | group, connect,
    /// delete | align (opens a flyout with the four ways, AlignPrefix + Left / Top / CenterX / CenterY). All icon
    /// LeafButtons. 存檔 (old SaveButton, primary) and 匯出 JSON Canvas (icon LeafButton) on the right.</summary>
    public const string Undo = "UndoButton", Redo = "RedoButton", AddText = "AddTextButton", AddNote = "AddNoteButton", AddPage = "AddPageButton",
        AddImage = "AddImageButton", Group = "GroupButton", Connect = "ConnectButton", Delete = "DeleteButton", Align = "AlignButton";
    public const string AlignPrefix = "Align";
    public static readonly string[] AlignWays = ["Left", "Top", "CenterX", "CenterY"];
    public static readonly string[] CanvasTools = [Undo, Redo, AddText, AddNote, AddPage, AddImage, Group, Connect, Delete, Align];
    public const string SaveBoard = "SaveButton", ExportCanvas = "ExportCanvasButton";
    public const string Surface = "Surface";

    /// <summary>Graph screen: the view pills (as 所有筆記), and a rail with one segment holding the scope pills
    /// (RadioButtons) and the two filter boxes (CheckBoxes); the GraphScopeIcon on its chip; the selected-note card (old).</summary>
    public const string GraphRail = "GraphRail";
    public const string GraphIcon = "GraphScopeIcon";
    public const string ScopeAll = "ScopeAll", ScopeNear1 = "ScopeNear1", ScopeNear2 = "ScopeNear2", RecordingOnly = "RecordingOnly", OrphansOnly = "OrphansOnly";
    public const string SelectedPanel = "SelectedPanel";

    /// <summary>PDF import screen: 變成新筆記 (old ImportButton, primary) and 取消 (secondary).</summary>
    public const string ImportNote = "ImportButton", ImportCancel = "ImportCancel";

    /// <summary>Board list screen: the view pills; 新白板 (old NewBoardButton, primary).</summary>
    public const string NewBoard = "NewBoardButton";

    // ------------------------------------------------------------------ S4.6a
    /// <summary>The note page's 編輯手寫 button (secondary LeafButton, glyph "pen").</summary>
    public const string EditInk = "EditInkButton";
    /// <summary>LN2: a Markdown note's buttons and parts.</summary>
    public const string MdMode = "MdModeButton", MdWorkbench = "MdWorkbenchButton", MdDelete = "MdDeleteButton", MdTemplate = "MdTemplateButton",
        MdReading = "MdReadingView", MdSource = "MdSourceEditor", MdLeave = "MdLeaveDialog", MdDeleteDialog = "MdDeleteDialog",
        Daily = "DailyNoteButton", NewFromTemplate = "NewFromTemplateButton", TemplatesDialog = "TemplatesDialog";
}
