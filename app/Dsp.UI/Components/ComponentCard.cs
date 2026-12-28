using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using DuplexScanPDF.Dsp;
using DuplexScanPDF.Shell.UI.Design;

namespace DuplexScanPDF.Shell.UI.Components;

internal sealed class ComponentCard
{
    private readonly ShellViewModel _shell;
    private readonly ComponentCenter _center;
    private readonly string? _data;
    private readonly NotesBridge? _bridge;
    private readonly TextBlock _message = Line(HandoffNames.Message);
    private readonly TextBlock _missing = Line(ComponentNames.OcrMissing);
    private readonly Button _give, _open, _launch;
    private int _ocrCheck;
    private bool _handingOff, _testNotesFound;

    internal ComponentCard(ShellViewModel shell, StackPanel body)
    {
        _shell = shell;
        _center = shell.Components;
        _data = shell.Services.TkDataDir;
        _bridge = _data is null ? null : new NotesBridge(_data);
        _give = Button(HandoffNames.GiveToTestNotes, "handoff.testnotes");
        _open = Button(HandoffNames.OpenFolder, "handoff.folder");
        _launch = Button("HandoffLaunchTestNotes", "handoff.launch");
        _launch.IsVisible = false;
        _give.Click += async (_, _) => await Give();
        _open.Click += async (_, _) => await OpenFolder();
        _launch.Click += async (_, _) => await LaunchManually();
        body.Children.Add(Line(text: T("component.note")));
        // S6.78 (R1 A, user 2026-12-23): test_notes and the hand-off to it are no longer shown (a step on the way, not needed now);
        // their code and checks stay (ComponentCenter still knows all six, as the Tk version did)
        foreach (var status in _center.CheapAll().Where(s => Shown(s.Key))) body.Children.Add(BuildRow(status));
        _open.IsEnabled = _bridge is not null;
        body.Children.Add(OcrPicker());
    }

    /// <summary>S6.78 (R1 A): the components shown on the page.</summary>
    internal static bool Shown(string key) => key != "test_notes";

    private string T(string key) => _shell.T(key);
    private bool English => ShellText.EnglishBase(_shell.Language);

    private Control BuildRow(ComponentStatus status)
    {
        string key = status.Key;
        var actions = ComponentCenter.Actions(key);
        var dot = Line(text: "●");
        var light = Line(key switch { "engine" => "EngineStatus", "algo" => "AlgoStatus", _ => null });
        var indicator = new StackPanel { Name = ComponentNames.Light, Orientation = Orientation.Horizontal, Spacing = 4, Children = { dot, light } };
        var reason = Line(ComponentNames.Reason);
        var next = Line();
        var version = Line();
        var name = Line(text: T("component.name." + key));
        name.FontWeight = FontWeight.SemiBold;
        var header = new WrapPanel { ItemSpacing = 10, LineSpacing = 3, Children = { name, indicator, version } };
        var set = Button(ComponentNames.Set, "component.set");
        var test = Button(ComponentNames.Test, "component.test");
        var clear = Button(ComponentNames.Clear, "component.clear");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Top, Children = { set, test, clear } };
        var summary = new StackPanel { Spacing = 3, Children = { header, reason, next } };
        var main = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12, Children = { summary, buttons } };
        Grid.SetColumn(buttons, 1);
        var confirm = new StackPanel { Name = ComponentNames.ClearConfirm, IsVisible = false, Spacing = 4 };
        var yes = Button(ComponentNames.ClearYes, "common.yes");
        var no = Button(ComponentNames.ClearNo, "common.no");
        confirm.Children.Add(Line(text: T("component.clear.ask.test_notes")));
        confirm.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { yes, no } });
        var row = new Border
        {
            Name = ComponentNames.RowPrefix + key, Padding = new Thickness(0, 7, 0, 0), BorderThickness = new Thickness(0, 1, 0, 0),
            Child = new StackPanel { Spacing = 5, Children = { main, confirm } },
        };
        row[!Border.BorderBrushProperty] = Leaf.Res("Border");
        bool busy = false;
        Display(status);

        set.Click += async (_, _) =>
        {
            var current = ViewContinuation.Capture(row);
            if (key == "glyphsense") { _shell.OpenHandwriting(); return; }   // S4.14b (D190 A)
            if (key == "sync")                                             // S4.15 (D197 A)
            {
                if (_shell.Sync is { } sync && TopLevel.GetTopLevel(row) is Window owner)
                {
                    await new Sync.AccountSyncWindow(_shell, sync).ShowDialog(owner);
                    if (current()) Display(_center.Cheap(key));
                }
                return;
            }
            await Run(async () =>
            {
                string exe = key == "ocr" ? "tesseract.exe" : "test_notes.exe";
                string title = T(key == "ocr" ? "ocr.pick.title" : "handoff.pick.exe");
                var services = _shell.Services;
                string? file = services.PickExecutable is { } pick
                    ? await pick(exe) : await ShellServices.PickFile(TopLevel.GetTopLevel(row), title, exe);
                if (file is null || _data is null || !current()) return;
                if (key == "ocr")
                {
                    if (!File.Exists(file) || !Path.GetFileName(file).Equals(exe, StringComparison.OrdinalIgnoreCase))
                    {
                        reason.Text = T("component.ocr.NOT_FOUND");
                        return;
                    }
                    OcrSettings.SaveTesseractPath(_data, file);
                }
                else if (_bridge is { } bridge)
                {
                    var detection = bridge.Detect(file);
                    if (!detection.Ok)
                    {
                        reason.Text = T("bridge.code." + detection.Code);
                        return;
                    }
                    bridge.SaveConfig(exe: file);
                }
                Display(_center.Cheap(key));
            });
        };
        test.Click += async (_, _) =>
        {
            var current = ViewContinuation.Capture(row);
            await Run(async () =>
            {
                reason.Text = T("component.testing");
                var status = await Task.Run(() => _center.Full(key));
                if (current()) Display(status);
            });
        };
        clear.Click += (_, _) => confirm.IsVisible = true;
        row.KeyDown += (_, e) =>
        {
            if (e.Key != Avalonia.Input.Key.Escape || !confirm.IsVisible) return;
            confirm.IsVisible = false;
            clear.Focus();
            e.Handled = true;
        };
        no.Click += (_, _) => confirm.IsVisible = false;
        yes.Click += async (_, _) =>
        {
            confirm.IsVisible = false;
            await Run(() =>
            {
                _center.Clear(key);
                _launch.IsVisible = false;
                Display(_center.Cheap(key));
                return Task.CompletedTask;
            });
        };
        if (key == "algo")
        {
            row.AttachedToVisualTree += (_, _) => { _shell.AlgoChecked += AlgoChanged; if (!busy) Display(_center.Cheap(key)); };
            row.DetachedFromVisualTree += (_, _) => _shell.AlgoChecked -= AlgoChanged;
        }
        return row;

        void AlgoChanged(double? _) { if (!busy) Display(_center.Cheap(key)); }

        void Display(ComponentStatus value)
        {
            light.Text = T(value.Level switch
            {
                "ALGO_BUILT_IN" => "about.algo.builtin",
                "ENGINE_NOT_FOUND" => "about.engine.missing",
                "ALGO_NOT_INSTALLED" => "about.algo.notinstalled",
                _ => "component.light." + value.Light,
            });
            dot[!TextBlock.ForegroundProperty] = Leaf.Res(value.Light switch { "ok" => "Success", "partial" => "Warn", _ => "Muted" });
            reason.Text = Localized("component." + key + "." + value.Level, value.Reason);
            next.Text = key == "sync" ? T("component.sync.later") :
                value.NextStep.Length == 0 ? "" : T("component.next") + " " + Localized("component.next." + key + "." + value.Level, value.NextStep);
            next.IsVisible = next.Text.Length > 0;
            version.Text = string.Join("  ", new[]
            {
                value.Version.Length > 0 ? T("component.version") + " " + value.Version : "",
                value.ShortFingerprint.Length > 0 ? T("component.fingerprint") + " " + value.ShortFingerprint : "",
            }.Where(text => text.Length > 0));
            version.IsVisible = version.Text.Length > 0;
            if (value.Details.Count > 0) ToolTip.SetTip(reason, string.Join("\n", value.Details));
            else ToolTip.SetTip(reason, null);
            if (key == "test_notes")
            {
                _testNotesFound = _bridge is not null && value.Light is "ok" or "partial";
                _give.IsEnabled = _testNotesFound && !_handingOff;
            }
            SetActions();
        }

        void SetActions()
        {
            // S6.78 (P4 A): a button that cannot be used here is not shown; while a check runs the shown ones only wait
            set.IsVisible = actions.Set && _data is not null;
            test.IsVisible = actions.Test && (_data is not null || key is "engine" or "algo" or "glyphsense");
            clear.IsVisible = actions.Clear && _data is not null;
            set.IsEnabled = test.IsEnabled = clear.IsEnabled = !busy;
        }

        async Task Run(Func<Task> action)
        {
            if (busy) return;
            busy = true;
            SetActions();
            try { await action(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                reason.Text = string.Format(T("component.test.failed"), ex.GetType().Name);
            }
            finally { busy = false; SetActions(); }
        }
    }

    private Control OcrPicker()
    {
        var settings = _shell.Services.Settings;
        var combo = new ComboBox { Name = ComponentNames.OcrPreset, MaxWidth = 500, HorizontalAlignment = HorizontalAlignment.Left };
        Avalonia.Automation.AutomationProperties.SetName(combo, T("ocr.label"));
        int selected = 0;
        string label = settings.LoadOcrPreset();
        foreach (var preset in OcrSettings.Presets)
        {
            var item = new ComboBoxItem { Content = preset.Shown(English), IsEnabled = OcrSettings.RunsInLeaf(preset) };
            if (!item.IsEnabled) ToolTip.SetTip(item, T("ocr.unavailable"));
            if (preset.Label == label) selected = combo.Items.Count;
            combo.Items.Add(item);
        }
        combo.SelectedIndex = selected;
        combo.SelectionChanged += async (_, _) =>
        {
            if (combo.SelectedIndex < 0) return;
            var preset = OcrSettings.Presets[combo.SelectedIndex];
            if (!OcrSettings.RunsInLeaf(preset)) return;
            int check = ++_ocrCheck;
            try { settings.SaveOcrPreset(preset.Label); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _missing.Text = string.Format(T("component.test.failed"), ex.GetType().Name);
                return;
            }
            _missing.Text = T("ocr.checking");
            try
            {
                string? exe = await Task.Run(_center.TesseractPath);
                if (check != _ocrCheck) return;
                if (exe is null) { _missing.Text = T("component.ocr.NOT_FOUND"); return; }
                var found = await Task.Run(() => _center.OcrLanguages(exe));
                if (check != _ocrCheck) return;
                var missing = OcrSettings.MissingLanguages(preset.Languages!, found);
                _missing.Text = missing.Count == 0 ? "" : string.Format(T("ocr.missing"), string.Join(", ", missing));
            }
            catch (InvalidOperationException) { if (check == _ocrCheck) _missing.Text = T("component.ocr.TESSERACT_FAILED"); }
        };
        return new StackPanel { Spacing = 6, Children = { Line(text: T("ocr.label")), combo, _missing, Line(text: T("ocr.note")) } };
    }

    private async Task Give()
    {
        if (_bridge is null || _handingOff) return;
        _handingOff = true;
        _give.IsEnabled = false;
        _launch.IsVisible = false;
        var current = ViewContinuation.Capture(_give);
        try
        {
            var services = _shell.Services;
            string? pdf = services.PickPdf is { } pick ? await pick() :
                await ShellServices.PickFile(TopLevel.GetTopLevel(_give), T("handoff.pick.title"), "*.pdf");
            if (pdf is null || !current()) return;
            var handoff = await Task.Run(() => _bridge.StartImport(pdf, ShellViewModel.Version, _shell.ReadHandoffPdf,
                services.LaunchTestNotes ?? ShellServices.StartTestNotes, DateTimeOffset.UtcNow, Guid.NewGuid().ToString("N")));
            if (!current()) return;
            if (handoff.Mode == "clipboard" && handoff.Item is { } copy)
            {
                await CopyPath(copy.Copy);
                return;
            }
            if (handoff.Mode == "refused")
            {
                _message.Text = string.Format(T("handoff.refused"), T("handoff.code." + handoff.Code), LimitDetail(handoff));
                return;
            }
            if (handoff.Mode == "unavailable")
            {
                await ShowFallback(handoff, handoff.Code);
                return;
            }
            _message.Text = T("handoff.waiting");
            var clock = Stopwatch.StartNew();
            JsonObject? result = await Task.Run(() => NotesBridge.PollResult(handoff, TimeSpan.FromMinutes(2), TimeSpan.FromMilliseconds(500),
                () => clock.Elapsed, Thread.Sleep, () => DateTimeOffset.UtcNow));
            if (!current()) return;
            string code = TkJson.String(result?["code"]);
            if (result is null) await ShowFallback(handoff, "E_TIMEOUT");
            else _message.Text = T("handoff.code." + (code.Length > 0 ? code : "E_INTERNAL"));
        }
        catch (NotesHandoffException ex) { _message.Text = T("bridge.code." + ex.Code); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _message.Text = T("handoff.code.E_INTERNAL");
        }
        finally
        {
            _handingOff = false;
            _give.IsEnabled = _testNotesFound;
        }
    }

    private async Task ShowFallback(HandoffImport handoff, string code)
    {
        string message = T("handoff.code." + code);
        if (handoff.Item is { } item)
        {
            await CopyPath(item.Copy);
            message += "\n" + _message.Text;
        }
        _message.Text = message;
    }

    private string LimitDetail(HandoffImport handoff)
    {
        var facts = handoff.Facts;
        var (actual, key) = handoff.Code switch
        {
            "E_SIZE_LIMIT" => (facts.Bytes, "max_pdf_bytes"),
            "E_PAGE_LIMIT" => (facts.Pages, "max_pages"),
            _ => (facts.MaxWpf, "max_page_wpf_units"),
        };
        return $"{actual} / {facts.Limits[key]}";
    }

    private async Task CopyPath(string path)
    {
        if (_shell.Services.CopyText is { } copy) await copy(path);
        else if (TopLevel.GetTopLevel(_give)?.Clipboard is { } clipboard) await clipboard.SetTextAsync(path);
        else
        {
            _message.Text = string.Format(T("handoff.clipboard.failed"), path);
            _launch.IsVisible = true;
            return;
        }
        _message.Text = string.Format(T("handoff.clipboard"), path);
        _launch.IsVisible = true;
    }

    private async Task OpenFolder()
    {
        if (_bridge is null) return;
        try
        {
            string folder = await Task.Run(() => Directory.CreateDirectory(_bridge.HandoffDir()).FullName);
            _shell.OpenInSystem(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _message.Text = T("handoff.folder.fail");
        }
    }

    private async Task LaunchManually()
    {
        if (_bridge?.Detect() is not { Ok: true } detected) { _message.Text = T("bridge.code.NOT_CONFIGURED"); return; }
        try { await Task.Run(() => (_shell.Services.LaunchTestNotes ?? ShellServices.StartTestNotes)(detected.Exe, [])); }
        catch (Exception) { _message.Text = T("bridge.code.START_FAILED"); }
    }

    private string Localized(string key, string fallback) => T(key) is { } value && value != key ? value : fallback;

    private Button Button(string name, string key) => new LeafButton(LeafButtonKind.Secondary, T(key), prefs: _shell.Prefs, english: English) { Name = name };
    private static TextBlock Line(string? name = null, string? text = null) =>
        new() { Name = name, Text = text, TextWrapping = TextWrapping.Wrap, [!TextBlock.FontSizeProperty] = LeafType.Of(LeafMetrics.Small) };
}
