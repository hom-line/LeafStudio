using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

// S6.69 (spec 2.2, 2.3; K2, K3, K7 A): parts of the side bar fold away; what is folded is kept in the settings.
public sealed partial class HomeChatView
{
    /// <summary>The keys kept in the settings ("Folded").</summary>
    public static class Folds
    {
        public const string Recent = "chat.recent", Tools = "chat.tools", Footer = "chat.footer",
            // ACCOUNT_MENU A1: the menu above the account row is not kept open (kept open, the default, is as before)
            Unpinned = "chat.footer.unpinned";
    }

    private readonly HashSet<string> _foldedHere = new(StringComparer.Ordinal);

    /// <summary>Folded: from the settings (without them, while this page is shown).</summary>
    private bool Folded(string key) => _prefs?.IsFolded(key) ?? _foldedHere.Contains(key);

    private readonly Dictionary<string, Action> _foldShows = [];

    /// <summary>Folded away: shown again (as its arrow would).</summary>
    private void Unfold(string key)
    {
        if (!Folded(key)) return;
        Fold(key, false);
        if (_foldShows.TryGetValue(key, out var show)) show();
    }

    private void Fold(string key, bool folded)
    {
        // S6.77 (Q3 A #9): not kept: said so (it stays folded for now)
        if (_prefs is not null) { if (!_prefs.Fold(key, folded)) Say("chat.fold.notkept"); }
        else if (folded) _foldedHere.Add(key);
        else _foldedHere.Remove(key);
    }

    /// <summary>A small arrow (with <paramref name="title"/> after it, when given) that folds <paramref name="part"/> away and back.</summary>
    /// <param name="also">S6.77 (Q3 A #1): other parts that fold with it.</param>
    private Button FoldButton(string name, string key, string what, Control? title, Control part, params Control[] also)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var b = ChatLook.Button(name, "", row, "row", () => { });
        b.Padding = new Avalonia.Thickness(2, 2, 4, 2);
        b.HorizontalAlignment = HorizontalAlignment.Left;
        void Show()
        {
            bool folded = Folded(key);
            part.IsVisible = !folded;
            foreach (var c in also) c.IsVisible = !folded;
            row.Children.Clear();
            row.Children.Add(ChatIcons.Of(folded ? "right" : "chevron", 13, "Muted"));
            if (title is not null)
            {
                if (title.Parent is Panel p) p.Children.Remove(title);
                row.Children.Add(title);
            }
            string tip = string.Format(System.Globalization.CultureInfo.CurrentCulture, _t(folded ? "chat.fold.show" : "chat.fold.hide"), what);
            ToolTip.SetTip(b, tip);
            AutomationProperties.SetName(b, tip);
        }
        b.Click += (_, _) =>
        {
            Fold(key, !Folded(key));
            Show();
        };
        Show();
        _foldShows[key] = Show;
        return b;
    }
}
