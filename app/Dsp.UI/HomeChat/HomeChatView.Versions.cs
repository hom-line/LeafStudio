using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using System.Globalization;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.HomeChat;

/// <summary>CHAT_VERSIONS (V11 A): ‹ 2 / 3 › under an answer answered again, with the model and the time of the one shown.</summary>
public sealed partial class HomeChatView
{
    private void Versions(StackPanel acts, int i, ChatLine line)
    {
        int n = line.Versions.Count, at = line.Shown;
        var prev = ChatLook.Button(Names.VersionPrev(i), _t("chat.version.prev"), ChatIcons.Of("left", 15, "Muted"), "icon", () => _vm.ShowVersion(line, -1));
        var next = ChatLook.Button(Names.VersionNext(i), _t("chat.version.next"), ChatIcons.Of("right", 15, "Muted"), "icon", () => _vm.ShowVersion(line, +1));
        prev.IsEnabled = at > 0 && !_vm.Answering;
        next.IsEnabled = at < n - 1 && !_vm.Answering;
        var label = ChatLook.Text((at + 1).ToString(CultureInfo.InvariantCulture) + " / " + n.ToString(CultureInfo.InvariantCulture), LeafMetrics.Small, "Muted");
        label.Name = Names.VersionLabel(i);
        label.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(label, string.Format(CultureInfo.CurrentCulture, _t("chat.version.of"), at + 1, n));
        acts.Children.Add(prev);
        acts.Children.Add(label);
        acts.Children.Add(next);
        // the model and when, small (nothing when neither is known)
        string when = line.At is { } t ? t.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture) : "";
        string info = string.Join(" · ", new[] { line.Model, when }.Where(s => s.Length > 0));
        if (info.Length == 0) return;
        var small = ChatLook.Text(info, LeafMetrics.Small - 1, "Muted");
        small.Name = Names.VersionInfo(i);
        small.VerticalAlignment = VerticalAlignment.Center;
        small.Margin = new Avalonia.Thickness(4, 0, 8, 0);
        acts.Children.Add(small);
    }
}
