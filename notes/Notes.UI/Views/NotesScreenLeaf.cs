using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Notes.UI.Views;

/// <summary>Small shared pieces for the notes screens built in code: Leaf buttons and other controls whose texts come
/// from <see cref="NotesText"/> keys and change in place with the language (S4.10 R6).</summary>
internal static class NotesScreenLeaf
{
    internal static UiPrefs? Prefs(Control view) => view.GetVisualAncestors().OfType<MainView>().FirstOrDefault()?.Prefs;

    internal static string Lang(UiPrefs? prefs) => prefs?.Language ?? DuplexScanPDF.Dsp.ShellText.Zh;

    /// <summary>S4.10 R6: the <see cref="NotesText"/> key of a control's text (a LeafButton's text, a
    /// ContentControl's content, a TextBlock's text; also its accessible name) and of its tooltip.</summary>
    internal static readonly AttachedProperty<string?> TextKeyProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>("TextKey", typeof(NotesScreenLeaf));
    internal static readonly AttachedProperty<string?> TipKeyProperty =
        AvaloniaProperty.RegisterAttached<Control, string?>("TipKey", typeof(NotesScreenLeaf));

    /// <summary>Gives <paramref name="control"/> its text from <paramref name="key"/> now and on every language change
    /// (<see cref="Relabel"/>).</summary>
    internal static T Keyed<T>(T control, string key, string lang, string? tipKey = null) where T : Control
    {
        control.SetValue(TextKeyProperty, key);
        if (tipKey is not null) control.SetValue(TipKeyProperty, tipKey);
        Apply(control, lang);
        return control;
    }

    /// <summary>LN2: a control's text key changes (源碼 / 閱讀).</summary>
    internal static void Rekey(Control control, string key, string lang)
    {
        control.SetValue(TextKeyProperty, key);
        Apply(control, lang);
    }

    /// <summary>Re-labels every keyed control under <paramref name="root"/> (visual and logical trees, so flyout
    /// content is included).</summary>
    internal static void Relabel(Control root, string lang)
    {
        var seen = new HashSet<Control>();
        foreach (var c in root.GetVisualDescendants().OfType<Control>().Concat(root.GetLogicalDescendants().OfType<Control>()))
            if (seen.Add(c)) Apply(c, lang);
    }

    private static void Apply(Control c, string lang)
    {
        bool english = DuplexScanPDF.Dsp.ShellText.EnglishBase(lang);
        // every Leaf icon and state icon names itself in the interface language (tooltip, accessible name)
        if (c is LeafIcon icon) icon.English = english;
        if (c is StateIcon state) state.English = english;
        if (c.GetValue(TextKeyProperty) is { } key)
        {
            string text = NotesText.Get(lang, key);
            switch (c)
            {
                case LeafButton b: b.SetText(text, english); break;
                case ContentControl cc: cc.Content = text; Avalonia.Automation.AutomationProperties.SetName(cc, text); break;
                case TextBlock tb: tb.Text = text; break;
            }
        }
        if (c.GetValue(TipKeyProperty) is { } tip) ToolTip.SetTip(c, NotesText.Get(lang, tip));
    }

    /// <summary>A Leaf button with its text from <paramref name="textKey"/> (a key missing from the tables shows as
    /// itself) and optionally its tooltip from <paramref name="tipKey"/>.</summary>
    internal static LeafButton Add(Panel host, LeafButtonKind kind, string name, string textKey, string glyph,
        UiPrefs? prefs, string? command = null, string? visible = null, string? tipKey = null)
    {
        string lang = Lang(prefs);
        var button = new LeafButton(kind, NotesText.Get(lang, textKey), glyph, prefs, DuplexScanPDF.Dsp.ShellText.EnglishBase(lang)) { Name = name };
        Keyed(button, textKey, lang, tipKey);
        if (command is not null) button.Bind(Button.CommandProperty, new Binding(command));
        if (visible is not null) button.Bind(Visual.IsVisibleProperty, new Binding(visible));
        host.Children.Add(button);
        return button;
    }

    internal static LeafButton Back(Panel host, string prefix, UiPrefs? prefs, string command) =>
        Add(host, LeafButtonKind.Icon, NotesNames.BackOf(prefix), "notes.back", "back", prefs,
            command, tipKey: "notes.back");
}
