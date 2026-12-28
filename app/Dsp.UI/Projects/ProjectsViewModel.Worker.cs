extern alias leafcore;

using System.Globalization;
using DuplexScanPDF.Dsp;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Registry;
using leafcore::Leaf.Worker;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Projects;

/// <summary>S6.13 (B2, B3, B8 A; ADR-0032): the local worker on the 專案 page. The worker is made and started the first
/// time the Leaf database is opened (it opens its own connection on its own thread) and stopped when the page's view
/// model is disposed (the program closes). The right column's first line says what it does; the switch
/// 讓本機工作程式在這個專案工作 asks first, then gives it the project (a grant and the role) or takes it back. Every
/// database call runs on a pool thread; the worker's status is a snapshot, read with the tasks every two seconds.</summary>
public sealed partial class ProjectsViewModel
{
    private LocalWorker? _worker;

    /// <summary>Makes the worker for the Leaf folder (null = none: the line says it is not started). Set by the shell.</summary>
    public Func<string, LocalWorker?>? CreateWorker { get; init; }

    /// <summary>The worker's last status (null = there is no worker).</summary>
    public WorkerStatus? WorkerNow { get; private set; }
    /// <summary>The open project's switch (null = no project, or it could not be read).</summary>
    public WorkerSetting? WorkerHere { get; private set; }
    /// <summary>Turning it on: the explanation is shown with 打開 and 不要打開.</summary>
    public bool AskingWorker { get; private set; }
    /// <summary>The tools the role will list (while asking).</summary>
    public IReadOnlyList<string> WorkerTools { get; private set; } = [];

    /// <summary>The worker itself (tests).</summary>
    internal LocalWorker? Worker => _worker;

    private void StartWorker()
    {
        if (_worker is not null || _baseFolder is null || CreateWorker is null) return;
        try { _worker = CreateWorker(_baseFolder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Diagnostics.Record(e);
            _worker = null;
        }
        _worker?.Start();
        WorkerNow = _worker?.Status;
    }

    private void StopWorker()
    {
        var w = _worker;
        _worker = null;
        w?.Stop(TimeSpan.FromSeconds(5));
    }

    /// <summary>Reads the worker's status and the open project's switch.</summary>
    private async Task LoadWorker(bool quiet = true)
    {
        WorkerNow = _worker?.Status;
        if (_service is not { } s || Selected?.Project is not { } p)
        {
            WorkerHere = null;
            return;
        }
        var id = p.Id;
        WorkerHere = await Call(() => s.Worker.Get(id), quiet);
    }

    /// <summary>The switch was turned on: explain first (B3 A).</summary>
    public Task AskWorkerOn() => Working(async () =>
    {
        if (_service is not { } s || Project is null) return;
        WorkerTools = await Task.Run(() => s.Worker.Tools());
        AskingWorker = true;
    });

    public void CancelWorkerAsk()
    {
        AskingWorker = false;
        WorkerTools = [];
        Notify();
    }

    /// <summary>打開: the grant and the role, then the worker looks at once.</summary>
    public Task ConfirmWorkerOn() => Working(async () =>
    {
        AskingWorker = false;
        WorkerTools = [];
        await SwitchWorker(on: true);
    });

    /// <summary>The switch was turned off: no question (it only takes back).</summary>
    public Task WorkerOff() => Working(() => SwitchWorker(on: false));

    private async Task SwitchWorker(bool on)
    {
        if (_service is not { } s || Project is not { } p) return;
        var id = p.Id;
        var r = await Task.Run(() => on ? s.Worker.Enable(id) : s.Worker.Disable(id));
        if (r.Ok)
        {
            WorkerHere = r.Value;
            SetMessage(_t(on ? "projects.worker.done.on" : "projects.worker.done.off"));
            if (on) _worker?.Nudge();
        }
        else SetMessage(ErrorText(r.Failure!));
        WorkerNow = _worker?.Status;
    }

    /// <summary>The right column's first line (B8 A).</summary>
    public string WorkerLine
    {
        get
        {
            if (WorkerNow is not { } w) return _t("projects.worker.none");
            string line = w.State switch
            {
                WorkerState.Working => string.Format(CultureInfo.InvariantCulture, _t("projects.worker.working"),
                    w.Task is { } t ? LeafIds.Format(t)[..8] : "", w.Tool ?? ""),
                WorkerState.Idle => _t("projects.worker.idle"),
                _ => _t("projects.worker.stopped"),
            };
            if (w.Engine is { } engine) line += "\n" + string.Format(CultureInfo.InvariantCulture, _t("projects.worker.engine"), engine);
            if (w.Completed + w.Failed > 0) line += "\n" + string.Format(CultureInfo.InvariantCulture, _t("projects.worker.counts"), w.Completed, w.Failed);
            if (w.LastError is { } code)
            {
                string key = "projects.error." + code.ToLowerInvariant();
                string text = _t(key);
                if (text == key) text = string.Format(CultureInfo.InvariantCulture, _t("projects.error.other"), code);
                line += "\n" + string.Format(CultureInfo.InvariantCulture, _t("projects.worker.last_error"), text,
                    (w.LastErrorAt ?? default).ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture));
            }
            return line;
        }
    }

    /// <summary>What turning it on allows (B3 A), with the tools.</summary>
    public string WorkerConfirmText => string.Format(CultureInfo.InvariantCulture, _t("projects.worker.confirm"), string.Join(", ", WorkerTools));

    /// <summary>The switch's own line under it: on until when.</summary>
    public string WorkerSwitchNote => WorkerHere is { Enabled: true, Until: { } until }
        ? string.Format(CultureInfo.InvariantCulture, _t("projects.worker.on_until"), until.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
        : "";
}
