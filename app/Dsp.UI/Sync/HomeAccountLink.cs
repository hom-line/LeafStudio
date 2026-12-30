using Avalonia.Controls;
using DuplexScanPDF.Shell.UI.HomeChat;

namespace DuplexScanPDF.Shell.UI.Sync;

/// <summary>ACCOUNT_MENU (A1-A4 A): Leaf Chat's account row from <see cref="AccountSync"/>. One per program (the home page may be
/// made again; this stays). What the menu picks opens 帳號與同步 with that step started (the same questions and messages as there).</summary>
internal static class HomeAccountLink
{
    public static HomeAccount Make(ShellViewModel shell, AccountSync sync)
    {
        int conflicts = 0;
        HomeAccountLook Look()
        {
            var s = sync.Settings;
            string kind = s.Provider switch { "google" => "google", "folder" => "folder", _ => "guest" };
            string dot = kind == "guest" ? "off"
                : sync.Running ? "busy"
                : s.LastError.Length > 0 || conflicts > 0 ? "conflict"
                : s.LastSync > 0 ? "synced" : "off";
            return new HomeAccountLook(kind, kind == "google" ? s.Account : "", dot);
        }
        HomeAccount? account = null;
        account = new HomeAccount(Look, (what, from) => _ = Open(shell, sync, what, from));
        sync.Changed += account.RaiseChanged;
        sync.Finished += outcome =>
        {
            // orange until a sync with no copies saved beside (a failed one says so through LastError)
            if (outcome.Report is not null)
                conflicts = (outcome.Notes?.Conflicts ?? 0) + (outcome.Chats?.Conflicts ?? 0) + (outcome.Projects?.Copies ?? 0);
            account.RaiseChanged();
        };
        return account;
    }

    private static async Task Open(ShellViewModel shell, AccountSync sync, string what, Control from)
    {
        if (TopLevel.GetTopLevel(from) is not Window owner) return;
        await new AccountSyncWindow(shell, sync, what).ShowDialog(owner);
    }
}
