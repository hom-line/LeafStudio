using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using DuplexScanPDF.Notes.UI.Controls;
using DuplexScanPDF.Notes.UI.ViewModels;

namespace DuplexScanPDF.Notes.UI.Views;

/// <summary>S4.6d1 control names (tests find the controls by these).</summary>
public static class InkAudioNames
{
    public const string Record = "InkRecord", RecordPause = "InkRecordPause", RecordStop = "InkRecordStop", RecordStatus = "InkRecordStatus",
        ConsentAsk = "InkRecordConsent", ConsentYes = "InkRecordConsentYes", ConsentNo = "InkRecordConsentNo", NeverAsk = "InkRecordNeverAsk",
        Timeline = "InkTimeline", Dock = "InkTimelineDock", Sessions = "InkAudioSessions", Refresh = "InkAudioRefresh",
        Play = "InkAudioPlay", Pause = "InkAudioPause", Stop = "InkAudioStop", Time = "InkAudioTime", Speed = "InkAudioSpeed",
        SpeedInfo = "InkAudioSpeedInfo", Replay = "InkAudioReplay", Snap = "InkAudioSnap", ZoomIn = "InkAudioZoomIn", ZoomOut = "InkAudioZoomOut",
        ZoomFit = "InkAudioZoomFit", Window = "InkAudioWindow", PreviousAnchor = "InkAudioPrevious", NextAnchor = "InkAudioNext",
        Filter = "InkAudioFilter", Wave = "InkAudioWave", Scroll = "InkAudioScroll", Slider = "InkAudioSlider", Status = "InkAudioStatus",
        Notice = "InkAudioNotice", CueInfo = "InkAudioCueInfo", Cues = "InkAudioCues", CueCount = "InkAudioCueCount";
}

public sealed partial class InkEditorView
{
    /// <summary>錄音、暫停／繼續、停止 and 時間軸 for the first tool row (D234 A).</summary>
    private static IEnumerable<Control> AudioButtons(InkEditorViewModel vm)
    {
        var record = Btn(InkAudioNames.Record, "ink.audio.record", nameof(vm.RecordCommand));
        record.Bind(ToolTip.TipProperty, new Binding("T[ink.audio.record.tip]"));
        yield return record;
        var pause = new Button { Name = InkAudioNames.RecordPause, Padding = new Thickness(10, 4) };
        pause.Bind(ContentProperty, new Binding(nameof(vm.RecordPauseText)));
        pause.Bind(AutomationProperties.NameProperty, new Binding(nameof(vm.RecordPauseText)));
        pause.Bind(Button.CommandProperty, new Binding(nameof(vm.RecordPauseCommand)));
        pause.Bind(IsVisibleProperty, new Binding(nameof(vm.IsRecordingActive)));
        yield return pause;
        var stop = Btn(InkAudioNames.RecordStop, "ink.audio.stop_save", nameof(vm.RecordStopCommand));
        stop.Bind(IsVisibleProperty, new Binding(nameof(vm.IsRecordingActive)));
        yield return stop;
        var timeline = new ToggleButton { Name = InkAudioNames.Timeline, Padding = new Thickness(10, 4) };
        timeline.Bind(ContentProperty, new Binding("T[ink.audio.timeline]"));
        timeline.Bind(AutomationProperties.NameProperty, new Binding("T[ink.audio.timeline]"));
        timeline.Bind(ToolTip.TipProperty, new Binding("T[ink.audio.timeline.tip]"));
        timeline.Bind(Button.CommandProperty, new Binding(nameof(vm.TimelineCommand)));
        timeline.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(vm.TimelineOpen)) { Mode = BindingMode.OneWay });
        yield return timeline;
    }

    /// <summary>The recording line under the tools.</summary>
    private static TextBlock RecordLine(InkEditorViewModel vm)
    {
        var t = Wrapped(InkAudioNames.RecordStatus, new Binding(nameof(vm.RecordStatus)), muted: true);
        t.Bind(IsVisibleProperty, new Binding(nameof(vm.RecordStatus)) { Converter = Avalonia.Data.Converters.StringConverters.IsNotNullOrEmpty });
        return t;
    }

    /// <summary>The first-recording question (D233 A).</summary>
    private static Control ConsentAsk(InkEditorViewModel vm)
    {
        var never = new CheckBox { Name = InkAudioNames.NeverAsk };
        never.Bind(ContentProperty, new Binding("T[ink.audio.never_ask]"));
        never.Bind(AutomationProperties.NameProperty, new Binding("T[ink.audio.never_ask]"));
        never.Bind(ToggleButton.IsCheckedProperty, new Binding(nameof(vm.NeverAskAgain)) { Mode = BindingMode.TwoWay });
        var ask = Ask(InkAudioNames.ConsentAsk, new StackPanel { Spacing = 8, Children = { Label("InkRecordConsentText", nameof(vm.RecordConsentQuestion)), never } },
            Btn(InkAudioNames.ConsentYes, "ink.audio.consent.yes", nameof(vm.RecordConsentYesCommand)),
            Btn(InkAudioNames.ConsentNo, "ink.leave.cancel", nameof(vm.RecordConsentNoCommand)));
        ask.Bind(IsVisibleProperty, new Binding(nameof(vm.AskingRecordConsent)));
        return ask;
    }

    private static ComboBox Combo(string name, string items, string index, string nameKey)
    {
        var c = new ComboBox { Name = name, VerticalAlignment = VerticalAlignment.Center };
        c.Bind(ItemsControl.ItemsSourceProperty, new Binding(items));
        c.Bind(SelectingItemsControl.SelectedIndexProperty, new Binding(index) { Mode = BindingMode.TwoWay });
        c.Bind(AutomationProperties.NameProperty, new Binding("T[" + nameKey + "]"));
        return c;
    }

    private static CheckBox Check(string name, string textKey, string path, string? tipKey = null)
    {
        var c = new CheckBox { Name = name, VerticalAlignment = VerticalAlignment.Center };
        c.Bind(ContentProperty, new Binding("T[" + textKey + "]"));
        c.Bind(AutomationProperties.NameProperty, new Binding("T[" + textKey + "]"));
        c.Bind(ToggleButton.IsCheckedProperty, new Binding(path) { Mode = BindingMode.TwoWay });
        if (tipKey is not null) c.Bind(ToolTip.TipProperty, new Binding("T[" + tipKey + "]"));
        return c;
    }

    /// <summary>The bottom timeline (test_notes DockedAudioTimelineControl), shown with 時間軸.</summary>
    private static Control TimelineDock(InkEditorViewModel vm)
    {
        var sessions = Combo(InkAudioNames.Sessions, nameof(vm.AudioSessions), nameof(vm.SessionIndex), "ink.audio.sessions");
        RestoreSelectionOnRelabel(vm, sessions, () => vm.SessionIndex);
        sessions.MinWidth = 260;
        sessions.MaxWidth = 460;
        var speed = Combo(InkAudioNames.Speed, nameof(vm.SpeedNames), nameof(vm.SpeedIndex), "ink.audio.speed");
        RestoreSelectionOnRelabel(vm, speed, () => vm.SpeedIndex);
        speed.Bind(IsEnabledProperty, new Binding(nameof(vm.SpeedEnabled)));
        var filter = Combo(InkAudioNames.Filter, nameof(vm.FilterNames), nameof(vm.FilterIndex), "ink.audio.filter");
        RestoreSelectionOnRelabel(vm, filter, () => vm.FilterIndex);
        var row1 = new WrapPanel { Orientation = Orientation.Horizontal, ItemSpacing = 6, LineSpacing = 6 };
        row1.Children.Add(sessions);
        var refresh = Btn(InkAudioNames.Refresh, "ink.audio.refresh", nameof(vm.AudioRefreshCommand));
        refresh.Bind(AutomationProperties.NameProperty, new Binding("T[ink.audio.refresh.a11y]"));
        row1.Children.Add(refresh);
        row1.Children.Add(TipBtn(InkSessionNames.Open, "ink.sess.open", nameof(vm.SessionsCommand)));
        row1.Children.Add(Gap());
        row1.Children.Add(Btn(InkAudioNames.Play, "ink.audio.play", nameof(vm.PlayCommand)));
        row1.Children.Add(Btn(InkAudioNames.Pause, "ink.audio.pause_play", nameof(vm.PauseCommand)));
        row1.Children.Add(Btn(InkAudioNames.Stop, "ink.audio.stop", nameof(vm.StopCommand)));
        row1.Children.Add(Label(InkAudioNames.Time, nameof(vm.TimeText)));
        row1.Children.Add(speed);
        row1.Children.Add(Label(InkAudioNames.SpeedInfo, nameof(vm.SpeedInfo), muted: true));
        row1.Children.Add(Gap());
        row1.Children.Add(Check(InkAudioNames.Replay, "ink.audio.replay", nameof(vm.Replay), "ink.audio.replay.tip"));
        row1.Children.Add(Check(InkAudioNames.Snap, "ink.audio.snap", nameof(vm.AnchorSnap), "ink.audio.snap.tip"));
        row1.Children.Add(Gap());
        row1.Children.Add(Btn(InkAudioNames.ZoomOut, "ink.audio.zoom_out", nameof(vm.ZoomOutCommand)));
        row1.Children.Add(Btn(InkAudioNames.ZoomIn, "ink.audio.zoom_in", nameof(vm.ZoomInCommand)));
        row1.Children.Add(Btn(InkAudioNames.ZoomFit, "ink.audio.zoom_fit", nameof(vm.ZoomFitCommand)));
        row1.Children.Add(Label(InkAudioNames.Window, nameof(vm.WindowText), muted: true));
        row1.Children.Add(Gap());
        row1.Children.Add(Btn(InkAudioNames.PreviousAnchor, "ink.audio.previous", nameof(vm.PreviousAnchorCommand)));
        row1.Children.Add(Btn(InkAudioNames.NextAnchor, "ink.audio.next", nameof(vm.NextAnchorCommand)));
        row1.Children.Add(filter);

        var wave = new AudioWaveformControl { Name = InkAudioNames.Wave, Editor = vm };
        wave.Bind(AutomationProperties.NameProperty, new Binding("T[ink.audio.wave]"));
        wave.Bind(ToolTip.TipProperty, new Binding("T[ink.audio.keys_tip]"));
        // S6.58 (L4 A): the scroll bar and the slider run the same way as the waveform above them, also right to left
        var scroll = new ScrollBar { Name = InkAudioNames.Scroll, Orientation = Orientation.Horizontal, Minimum = 0, FlowDirection = Avalonia.Media.FlowDirection.LeftToRight };
        scroll.Bind(RangeBase.MaximumProperty, new Binding(nameof(vm.ViewMaximum)));
        scroll.Bind(ScrollBar.ViewportSizeProperty, new Binding(nameof(vm.ViewVisible)));
        scroll.Bind(RangeBase.ValueProperty, new Binding(nameof(vm.ViewStart)) { Mode = BindingMode.TwoWay });
        scroll.Bind(IsVisibleProperty, new Binding(nameof(vm.CanScrollView)));
        var slider = new Slider { Name = InkAudioNames.Slider, Minimum = 0, FlowDirection = Avalonia.Media.FlowDirection.LeftToRight };
        slider.Bind(RangeBase.MaximumProperty, new Binding(nameof(vm.AudioDuration)));
        slider.Bind(RangeBase.ValueProperty, new Binding(nameof(vm.SliderValue)) { Mode = BindingMode.TwoWay });
        slider.Bind(IsEnabledProperty, new Binding(nameof(vm.AudioReady)));
        slider.Bind(AutomationProperties.NameProperty, new Binding("T[ink.audio.slider]"));
        var left = new StackPanel
        {
            Spacing = 4,
            Children =
            {
                wave, scroll, slider,
                Wrapped(InkAudioNames.Status, new Binding(nameof(vm.TimelineStatus))),
                Wrapped(InkAudioNames.Notice, new Binding(nameof(vm.SnapNotice)), muted: true),
                Wrapped(InkAudioNames.CueInfo, new Binding(nameof(vm.CueInfo)), muted: true),
            },
        };
        var cues = new ListBox { Name = InkAudioNames.Cues, Height = 150 };
        cues.Bind(ItemsControl.ItemsSourceProperty, new Binding(nameof(vm.Cues)));
        cues.Bind(AutomationProperties.NameProperty, new Binding("T[ink.audio.cues]"));
        cues.SelectionChanged += (_, _) =>
        {
            if (cues.SelectedItem is AudioCueRow row)
            {
                cues.SelectedItem = null;
                vm.CueChosen(row);
            }
        };
        var right = new StackPanel { Spacing = 4, Children = { Label(InkAudioNames.CueCount, nameof(vm.VisibleCueText), muted: true), cues } };
        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("*,320"), ColumnSpacing = 10 };
        body.Children.Add(left);
        Grid.SetColumn(right, 1);
        body.Children.Add(right);
        var dock = new Border
        {
            Name = InkAudioNames.Dock, Padding = new Thickness(14, 8), BorderThickness = new Thickness(0, 1, 0, 0),
            Child = new ScrollViewer
            {
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = new StackPanel { Spacing = 6, Children = { row1, body } },
            },
        };
        dock[!Border.BackgroundProperty] = new DynamicResourceExtension("NcCard");
        dock[!Border.BorderBrushProperty] = new DynamicResourceExtension("NcBorder");
        dock.Bind(IsVisibleProperty, new Binding(nameof(vm.TimelineOpen)));
        return dock;
    }

    private sealed class EditorLayout(Control toolbar, Control timeline) : Grid
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            if (!timeline.IsVisible || !double.IsFinite(availableSize.Height))
                timeline.MaxHeight = double.PositiveInfinity;
            else
            {
                toolbar.Measure(new Size(availableSize.Width, double.PositiveInfinity));
                // Reserve at least 40% of the window for the page, plus its horizontal scrollbar.
                double windowHeight = TopLevel.GetTopLevel(this)?.ClientSize.Height ?? availableSize.Height;
                double pageHeight = Math.Max(360, windowHeight * 0.40) + 16;
                double room = availableSize.Height - toolbar.DesiredSize.Height - pageHeight;
                // On very short windows the two scrollable panes must both remain reachable.
                timeline.MaxHeight = Math.Max(96, room);
            }
            return base.MeasureOverride(availableSize);
        }
    }
}
