using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using DuplexScanPDF.Notes.UI.ViewModels;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Notes.UI.Views;

/// <summary>S6.29 (F5 A): 新增… and its panel above the filters.</summary>
public partial class MainView
{
    private TextBox? _newTitle;
    private ComboBox? _newProject;

    private void BuildNew(AllNotesViewModel vm)
    {
        string lang = NotesScreenLeaf.Lang(Prefs);
        var open = NotesScreenLeaf.Add(ImportPdfHost, LeafButtonKind.Secondary, NotesNames.New, "notes.new", "add", Prefs, visible: nameof(AllNotesViewModel.HasProjectNotes));
        open.Click += (_, _) =>
        {
            if (vm.IsNewOpen && vm.IsGridOpen)
            {
                vm.CloseNew();
                return;
            }
            vm.Graph?.BackCommand.Execute(null);
            vm.Boards?.BackCommand.Execute(null);
            vm.OpenNew();
            Dispatcher.UIThread.Post(() => _newTitle?.Focus(), DispatcherPriority.Input);
        };

        var hand = NotesScreenLeaf.Keyed(new RadioButton { Name = NotesNames.NewHandwritten, GroupName = "NotesNewKind", IsChecked = !vm.NewIsDocument }, "notes.new.handwritten", lang);
        var document = NotesScreenLeaf.Keyed(new RadioButton { Name = NotesNames.NewDocument, GroupName = "NotesNewKind", IsChecked = vm.NewIsDocument }, "notes.new.document", lang);
        document.IsCheckedChanged += (_, _) => vm.NewIsDocument = document.IsChecked == true;
        _newTitle = new TextBox { Name = NotesNames.NewTitle, MinWidth = 200, MaxLength = 200, VerticalAlignment = VerticalAlignment.Center };
        _newTitle.Bind(TextBox.TextProperty, new Binding(nameof(AllNotesViewModel.NewTitle)) { Mode = BindingMode.TwoWay });
        _newProject = new ComboBox { Name = NotesNames.NewProject, MinWidth = 160, MaxWidth = 280, VerticalAlignment = VerticalAlignment.Center };
        _newProject.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(AllNotesViewModel.NewProjects)));
        _newProject.Bind(Avalonia.Controls.Primitives.SelectingItemsControl.SelectedItemProperty, new Binding(nameof(AllNotesViewModel.NewProject)) { Mode = BindingMode.TwoWay });
        _newProject.Bind(IsVisibleProperty, new Binding(nameof(AllNotesViewModel.ShowNewProject)));
        var row = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 8, LineSpacing = 6 };
        row.Children.Add(LeafSegments.Group(hand, document));
        row.Children.Add(_newTitle);
        row.Children.Add(_newProject);
        var make = NotesScreenLeaf.Add(row, LeafButtonKind.Primary, NotesNames.NewMake, "detail.create", "add", Prefs);
        make.Bind(IsEnabledProperty, new Binding(nameof(AllNotesViewModel.CanMakeNew)));
        make.Click += (_, _) => _ = vm.MakeNewAsync();
        var cancel = NotesScreenLeaf.Add(row, LeafButtonKind.Secondary, NotesNames.NewCancel, "notes.new.cancel", "close", Prefs);
        cancel.Click += (_, _) => vm.CloseNew();

        var hint = new TextBlock { Name = NotesNames.NewHint, [!TextBlock.FontSizeProperty] = LeafType.Of(12), TextWrapping = TextWrapping.Wrap };
        hint.Classes.Add("muted");
        hint.Bind(TextBlock.TextProperty, new Binding(nameof(AllNotesViewModel.NewHint)));
        var problem = new TextBlock { Name = NotesNames.NewProblem, [!TextBlock.FontSizeProperty] = LeafType.Of(13), TextWrapping = TextWrapping.Wrap };
        problem[!TextBlock.ForegroundProperty] = Leaf.Res("Warn");
        problem.Bind(TextBlock.TextProperty, new Binding(nameof(AllNotesViewModel.NewProblem)));
        problem.Bind(IsVisibleProperty, new Binding(nameof(AllNotesViewModel.HasNewProblem)));
        NewNoteHost.Children.Add(row);
        NewNoteHost.Children.Add(hint);
        NewNoteHost.Children.Add(problem);
        NewNoteHost.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) vm.CloseNew();
            else if (e.Key == Key.Enter && _newTitle.IsKeyboardFocusWithin) _ = vm.MakeNewAsync();
            else return;
            e.Handled = true;
        };
        LanguageChanged += NameNew;
        NameNew(lang);
    }

    private Button? _newQuick;

    /// <summary>S6.83l (K10 A): the round 新筆記 at the lower right of 所有筆記. One click opens a blank note (K11 A);
    /// 新增… stays for handwritten notes, 文件筆記 and PDF. The keyboard reaches it; its name is 新筆記.</summary>
    private void BuildNewQuick(AllNotesViewModel vm)
    {
        var icon = new Controls.NewNoteIcon { Name = NotesNames.NewQuickIcon, AnimationsEnabled = () => Prefs?.AnimationsEnabled ?? true };
        _newQuick = new Button
        {
            Name = NotesNames.NewQuick, Width = 56, Height = 56, CornerRadius = new CornerRadius(28), Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center, Content = icon,
        };
        _newQuick[!Button.BackgroundProperty] = Leaf.Res("PrimaryFill");
        _newQuick.PointerEntered += (_, _) => icon.Play();
        _newQuick.GotFocus += (_, e) => { if (e.NavigationMethod == NavigationMethod.Tab) icon.Play(); };
        _newQuick.Click += (_, _) => vm.StartDraft();
        NewQuickHost.Children.Add(new Border { CornerRadius = new CornerRadius(28), BoxShadow = BoxShadows.Parse("0 3 10 0 #40000000"), Child = _newQuick });
    }

    private void NameNew(string lang)
    {
        if (_newQuick is not null)
        {
            AutomationProperties.SetName(_newQuick, NotesText.Get(lang, "notes.new.quick"));
            ToolTip.SetTip(_newQuick, NotesText.Get(lang, "notes.new.quick.tip"));
        }
        _newTitle!.PlaceholderText = NotesText.Get(lang, "notes.new.title");
        AutomationProperties.SetName(_newTitle, NotesText.Get(lang, "notes.new.title"));
        AutomationProperties.SetName(_newProject!, NotesText.Get(lang, "notes.new.project"));
    }
}
