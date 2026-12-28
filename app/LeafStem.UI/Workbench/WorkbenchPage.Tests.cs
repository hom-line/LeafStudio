using AvaloniaEdit.Document;
using LeafStem.Core.Models;
using LeafStem.Engine.Terminal;
using LeafStem.Engine.Testing;

namespace LeafStem.UI.Workbench;

/// <summary>S6.74: what the page shows of 測試: the marks at the tests in the text (T5 A), going to a test or a place of its stack.</summary>
public sealed partial class WorkbenchPage
{
    /// <summary>Where the text is being written: the tests found in it, for the marks (until it is saved).</summary>
    private readonly Dictionary<CodeView, (DocumentTab Tab, TextDocument Text, IReadOnlyList<DiscoveredTestCase> Tests)> _liveTests = [];
    private readonly Dictionary<CodeView, int> _liveAsked = [];
    private const int LiveMost = 1_500_000;          // a longer text is not read again while it is written (as the finder skips longer files)

    private IReadOnlyList<DiscoveredTestCase> TestsFor(CodeView view, DocumentTab? tab)
    {
        if (tab?.Document is null || tab.File is not { Look: FileLook.Full } || !LocalTestDiscoveryService.IsCandidateExtension(tab.FullPath)) return [];
        if (tab.Dirty && _liveTests.TryGetValue(view, out var live) && ReferenceEquals(live.Tab, tab) && ReferenceEquals(live.Text, tab.Document)) return live.Tests;
        return _vm.TestsIn(tab.FullPath);
    }

    /// <summary>The text changed: a moment later its tests are found in it again, so that the marks follow (T5 A).</summary>
    private void TypedTests(CodeView view)
    {
        if (view.Shown is not { Document: { } text } tab || text.TextLength > LiveMost || !LocalTestDiscoveryService.IsCandidateExtension(tab.FullPath)) return;
        int mine = _liveAsked[view] = _liveAsked.GetValueOrDefault(view) + 1;
        _ = Find();

        async Task Find()
        {
            await Task.Delay(300);
            if (mine != _liveAsked[view] || !ReferenceEquals(view.Shown, tab) || !ReferenceEquals(tab.Document, text)) return;
            string written = text.Text, path = tab.FullPath;
            string? root = _vm.Root;
            var found = await Task.Run(() => _vm.FindInText(path, written, root));
            if (mine != _liveAsked[view] || !ReferenceEquals(view.Shown, tab) || !ReferenceEquals(tab.Document, text)) return;
            _liveTests[view] = (tab, text, _vm.WithResults(found));
            view.RedrawTests();
        }
    }

    private void ShowTests()
    {
        foreach (var (view, live) in _liveTests.ToList()) _liveTests[view] = live with { Tests = _vm.WithResults(live.Tests) };          // what is known now
        _code.RedrawTests();
        _peer.RedrawTests();
    }

    /// <summary>A mark beside a test: that one runs; its result is shown in 測試.</summary>
    private async Task RunMarked(DiscoveredTestCase test)
    {
        var known = _vm.TestOf(test.Id);
        // copilot674 #3: the file has changes that are not saved: what would run is not what is shown
        if (known is not null && _vm.Tabs.Any(t => t.Dirty && string.Equals(t.FullPath, known.FilePath, StringComparison.OrdinalIgnoreCase)))
        {
            _vm.Say(_vm.T("workbench.tests.save.first"));
            return;
        }
        if (known is null)
        {
            _vm.Say(_vm.T("workbench.tests.unsaved.one"));          // a test that is only in the text: the disk does not have it yet
            return;
        }
        _vm.ChooseTest(known.Id);
        if (await _vm.RunTests([known]) is { } why && why is not ("workbench.run.off" or "workbench.tests.cancelled")) _vm.Say(_vm.T(why));
    }

    /// <summary>Opens the test's file at its line.</summary>
    private Task GoToTest(DiscoveredTestCase test) =>
        GoTo(new TerminalFileLink(0, 0, test.FilePath, test.FilePath, test.FilePath, Math.Max(1, test.Line), 1, "test", false));
}
