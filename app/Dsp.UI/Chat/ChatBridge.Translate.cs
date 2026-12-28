extern alias leafcore;

using System.Globalization;
using Avalonia.Threading;
using DuplexScanPDF.Collection;
using DuplexScanPDF.Shell.UI.Translate;
using DuplexScanPDF.Translate;
using leafcore::Leaf.Bridge;
using leafcore::Leaf.Contracts;
using leafcore::Leaf.Workspace;

namespace DuplexScanPDF.Shell.UI.Chat;

/// <summary>S6.41 (spec _handoff/S6_41_CHAT_TRANSLATE_SPEC_zh_TW.md, T1-T6 A): ④ 翻譯 for Leaf Chat. It loads a source of a project it may read,
/// when ④ holds nothing of the person's and nothing goes on; it never translates, never changes the target language and never exports.
/// Its state is told only for what it loaded itself, for this pairing, while ④ still holds that. ④ is shown only once it is loaded.</summary>
public sealed partial class ChatBridge
{
    /// <summary>How long loading may take before the answer is BRIDGE_FAILED (tests make it shorter).</summary>
    internal TimeSpan TranslateLoadTime { get; set; } = TimeSpan.FromSeconds(30);

    private (TranslationWork Work, ProjectId Project, Guid Source, Guid Pairing)? _translated;

    private async Task<TranslateAnswer> PrepareTranslation(ProjectId project, ContentItem source, Guid caller, CancellationToken cancel)
    {
        if (!SourceList.SupportedInputs.Contains(Path.GetExtension(source.Name).ToLowerInvariant())) return new TranslateAnswer(BridgeFault.Unsupported, "kind");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(TranslateLoadTime);
        Task? load = null;
        TranslateViewModel? page = null;
        TranslationWork? before = null;
        try
        {
            // off the window's thread: the very file that was registered
            if (await Task.Run(() => _vm.Texts?.CheckedSource(source, limit.Token), limit.Token).ConfigureAwait(false) is not { } path)
                return new TranslateAnswer(BridgeFault.NotReadable, "file");
            if (await OnWindow(() => Free(_vm.Translate) ? _vm.EnsureTranslate() : null, limit.Token).ConfigureAwait(false) is not { } made)
                return new TranslateAnswer(BridgeFault.Busy);
            page = made;
            // a ④ made just now reads its settings first; nothing is shown meanwhile
            while (await OnWindow(() => page.Busy, limit.Token).ConfigureAwait(false)) await Task.Delay(50, limit.Token).ConfigureAwait(false);
            var started = await OnWindow(() => Free(page) ? (page.Work, page.OpenSources([path])) : ((TranslationWork?, Task)?)null, limit.Token).ConfigureAwait(false);
            if (started is not { } go) return new TranslateAnswer(BridgeFault.Busy);
            (before, load) = go;
            await load.WaitAsync(limit.Token).ConfigureAwait(false);
            // the file ④ read is still the registered one (not changed or swapped for a link meanwhile)
            var loaded = await OnWindow(() => page.Work, limit.Token).ConfigureAwait(false);
            bool same = loaded is not null && !ReferenceEquals(loaded, before) && loaded.Sources.Count == 1
                && string.Equals(loaded.Sources[0].Value, source.Sha256, StringComparison.OrdinalIgnoreCase)
                && await Task.Run(() => _vm.Texts?.CheckedSource(source, limit.Token), limit.Token).ConfigureAwait(false) is not null;
            return await OnWindow(() =>
            {
                // ④ says why when it opened nothing (a PDF whose text may not be copied, a file it cannot read)
                if (page.Work is not { } work || ReferenceEquals(work, before)) return new TranslateAnswer(BridgeFault.NotReadable, "open");
                if (!same || !ReferenceEquals(work, loaded)) return new TranslateAnswer(BridgeFault.NotReadable, "file");
                // agy S6.45 #3: the pairing that asked (Leaf Studio's own Leaf Chat has no pairing on the pipe)
                if (_disposed || !On || !Windows || _host is null || caller == Guid.Empty) return new TranslateAnswer(BridgeFault.Failed, "off");
                _translated = (work, project, source.Id, caller);
                if (_vm.CurrentKey != ShellViewModel.TranslateKey && Free(page)) _vm.Navigate(ShellViewModel.TranslateKey);
                _vm.Say(string.Format(CultureInfo.InvariantCulture, T("chat.translate.opened"), Path.GetFileName(source.Name)));
                return new TranslateAnswer(null, State: StateOf(page, work));
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            Late(page, before, load, source);
            return new TranslateAnswer(BridgeFault.Failed, "time");
        }
        catch (OperationCanceledException)
        {
            Late(page, before, load, source);
            throw;
        }
    }

    /// <summary>Loading cannot be stopped: when it ends after the answer, the person is told what is in ④ (not shown, not Leaf Chat's).</summary>
    private void Late(TranslateViewModel? page, TranslationWork? before, Task? load, ContentItem source)
    {
        if (page is null || load is null) return;
        _ = load.ContinueWith(_ => Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed && page.Work is { } work && !ReferenceEquals(work, before))
                _vm.Say(string.Format(CultureInfo.InvariantCulture, T("chat.translate.late"), Path.GetFileName(source.Name)));
        }), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private static Task<T> OnWindow<T>(Func<T> f, CancellationToken cancel) => Dispatcher.UIThread.InvokeAsync(f, DispatcherPriority.Background, cancel).GetTask();

    /// <summary>The person is not busy and ④ holds nothing of theirs (T3 A); asked again right before loading.</summary>
    private bool Free(TranslateViewModel? page) => !_disposed && On && Asking is null && Pending is null && Code is null && !WorkGoesOn() && PersonBusy?.Invoke() == false
        && page is not { Busy: true } and not { Translating: true } and not { HasUnsaved: true };

    /// <summary>Leaf Chat's ④ work is forgotten when the bridge is turned off or every right is taken back.</summary>
    private void ForgetTranslation() => _translated = null;

    private Task<TranslateState> TranslationState(ProjectId project, Guid caller, CancellationToken cancel) =>
        OnWindow(() => _translated is { } mine && mine.Project == project && caller != Guid.Empty && caller == mine.Pairing
            && _vm.Translate is { Work: { } work } page && ReferenceEquals(work, mine.Work) ? StateOf(page, work) : TranslateState.Closed, cancel);

    private static TranslateState StateOf(TranslateViewModel page, TranslationWork work)
    {
        var (done, total) = work.Progress();
        return new TranslateState(true, work.Pages.Count, done, total, page.Translating, work.TargetLang, page.EngineSettings.Kind);
    }
}
