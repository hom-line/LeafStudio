using System.Diagnostics;
using System.Globalization;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Update;

namespace DuplexScanPDF.Shell.UI.Update;

/// <summary>S6.83q (spec _handoff/S6_83q_UPDATE_INSTALL_SPEC_zh_TW.md, Q1-Q12 all A, the user 2026-12-27): Leaf's side of installing.
/// It says whether 立即安裝 and 回到上一版 can be done here, and makes the request LeafUpdate.exe carries out once Leaf has closed.
/// It never installs while Leaf runs and never closes Leaf by itself (U5 A): the window's own closing does that.</summary>
public sealed class UpdateInstaller
{
    private readonly AutoUpdater _up;
    private readonly string _state;
    private readonly Func<UpdateRequest, bool> _launch;
    private readonly Func<string, string> _t;
    private readonly Func<bool> _rtl;

    /// <summary><paramref name="rtl"/>: Leaf's language is written right to left (V1.0.1, U7 A: so is LeafUpdate's window).</summary>
    public UpdateInstaller(AutoUpdater up, string app, string state, Func<UpdateRequest, bool>? launch, Func<string, string> t, Func<bool>? rtl = null)
    {
        _rtl = rtl ?? (() => false);
        _up = up;
        App = AppFolder.Normal(app);
        _state = state;
        _launch = launch ?? LaunchReal;
        _t = t;
    }

    /// <summary>The program folder.</summary>
    public string App { get; }

    /// <summary>"portable", "setup", or null (a build folder: never changed).</summary>
    public string? Kind => AppFolder.Kind(App);

    /// <summary>The version kept in .previous, or null (回到上一版 is not offered).</summary>
    public string? PreviousVersion => Kind is null ? null : AppFolder.PreviousVersion(App);

    /// <summary>Why 立即安裝 cannot be pressed (a text key), or null.</summary>
    public string? WhyNotInstall()
    {
        if (_up.Found is not { Downloaded: { } file } f || !File.Exists(file)) return "update.install.none";
        if (!_up.HasKey) return "update.problem.nokey.short";
        if (Kind is null) return "update.install.problem.notpackaged";
        if (!AutoUpdater.Newer(f.Version, _up.Current)) return "update.install.problem.older";
        return AppFolder.NotWritable(App);          // Q11 A: not here; the downloaded file stays
    }

    public string? WhyNotRollback()
    {
        if (Kind is null) return "update.install.problem.notpackaged";
        if (PreviousVersion is null) return "update.install.problem.noprevious";
        return AppFolder.NotWritable(App);
    }

    /// <summary>The request for installing what was downloaded.</summary>
    public UpdateRequest Install(bool restart)
    {
        var f = _up.Found ?? throw new InvalidOperationException("nothing found");
        return new UpdateRequest
        {
            Mode = UpdateRequest.InstallMode, App = App, State = _state, Package = f.Downloaded, Version = f.Version, File = f.File, Size = f.Size, Sha256 = f.Sha256,
            Signature = f.Signature, DataChange = f.DataChange, PublicKey = _up.PublicKey, WaitPid = Environment.ProcessId, Restart = restart, Texts = Texts(),
        };
    }

    public UpdateRequest Rollback(bool restart, bool auto = false) => new()
    {
        Mode = UpdateRequest.RollbackMode, App = App, State = _state, WaitPid = Environment.ProcessId, Restart = restart, Auto = auto, Texts = Texts(),
    };

    public bool Launch(UpdateRequest request) => _launch(request);

    /// <summary>LeafUpdate's texts in the language Leaf shows.</summary>
    public Dictionary<string, string> Texts()
    {
        var texts = new Dictionary<string, string>
        {
            ["working"] = _t("update.run.working"), ["holders"] = _t("update.run.holders"), ["done"] = _t("update.run.done"), ["back"] = _t("update.run.back"),
            ["failed"] = _t("update.run.failed"), ["cancelled"] = _t("update.run.cancelled"),
        };
        foreach (string why in Reasons) texts["why." + why] = _t("update.install.problem." + why);
        // V1.0.1 (U7 A): the window's title, steps and the line after a failure
        foreach (string key in WindowTexts) texts[key] = _t("update.run." + key);
        if (_rtl()) texts["dir"] = "rtl";
        return texts;
    }

    public static readonly IReadOnlyList<string> WindowTexts =
        ["title", "step.check", "step.wait", "step.backup", "step.swap", "step.restart", "step.finish", "step.back", "kept"];

    public static readonly IReadOnlyList<string> Reasons =
        ["notpackaged", "package", "older", "signature", "readonly", "io", "busy", "check", "zip", "link", "path", "space", "manifest", "version", "noprevious"];

    /// <summary>Copies LeafUpdate (exe, dll, runtimeconfig, deps) out of the program folder into updates\run (so the program folder
    /// can be renamed), writes the request beside it and starts it.</summary>
    public static bool LaunchReal(UpdateRequest request)
    {
        try
        {
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture), run = Path.Combine(request.State, "run");
            if (Directory.Exists(run))
                foreach (string old in Directory.GetDirectories(run))
                    try { Directory.Delete(old, recursive: true); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            string to = Path.Combine(run, stamp);
            Directory.CreateDirectory(to);
            foreach (string name in new[] { "LeafUpdate.exe", "LeafUpdate.dll", "LeafUpdate.runtimeconfig.json", "LeafUpdate.deps.json" })
            {
                string from = Path.Combine(AppContext.BaseDirectory, name);
                if (File.Exists(from)) File.Copy(from, Path.Combine(to, name));
            }
            string exe = Path.Combine(to, "LeafUpdate.exe");
            if (!File.Exists(exe)) return false;
            string file = Path.Combine(to, "request.json");
            File.WriteAllText(file, request.ToJson());
            var info = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = to };
            info.ArgumentList.Add("--request");
            info.ArgumentList.Add(file);
            using var p = Process.Start(info);
            return p is not null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>S6.83q (spec 5, Q9 A): before the window. Waits while LeafUpdate works (its small window says so); a version that did
    /// not start twice in a row goes back to the previous one now (true: Leaf ends here, LeafUpdate starts it again).</summary>
    public static bool BeforeWindow(string? state, string app, string version, bool watch = true)
    {
        if (OperatingSystem.IsWindows() && UpdateLock.Held())
        {
            var window = new StatusWindow();
            window.Show("正在更新 Leaf Studio，請稍候… / Updating Leaf Studio, please wait…");
            var until = DateTime.UtcNow.AddMinutes(10);
            while (UpdateLock.Held() && DateTime.UtcNow < until) Thread.Sleep(300);
            window.Close();
        }
        if (!watch || state is null || AppFolder.Kind(app) is null) return false;          // only the main window counts (not 快速編輯, not a self-test)
        if (UpdateHealth.OnStart(state, version) != UpdateHealth.Start.GoBack || AppFolder.PreviousVersion(app) is null) return false;
        var request = new UpdateRequest
        {
            Mode = UpdateRequest.RollbackMode, App = AppFolder.Normal(app), State = state, WaitPid = Environment.ProcessId, Restart = true, Auto = true,
            Texts = new Dictionary<string, string>(),          // the settings are not read yet: LeafUpdate's own two-language texts
        };
        return LaunchReal(request);
    }

    /// <summary>What LeafUpdate did last time, as a sentence (said once), and what it means for 自動更新.</summary>
    public string? TakeResult()
    {
        if (UpdateResult.Take(_state) is not { } r) return null;
        string Why() => r.Reason is { } k ? _t(k) : "";
        switch (r.Kind)
        {
            case UpdateResult.Installed:
                _up.SetInstallOnClose(false);
                return string.Format(CultureInfo.CurrentCulture, _t("update.result.installed"), r.Version);
            case UpdateResult.RolledBack:
                _up.Skip(r.From);
                return string.Format(CultureInfo.CurrentCulture, _t(r.Auto ? "update.result.autoback" : "update.result.back"), r.From, r.Version);
            case UpdateResult.Cancelled:
                _up.SetInstallOnClose(false);
                return string.Format(CultureInfo.CurrentCulture, _t("update.result.cancelled"), _up.Current);
            default:
                _up.SetInstallOnClose(false);
                return string.Format(CultureInfo.CurrentCulture, _t("update.result.failed"), _up.Current, Why());
        }
    }
}
