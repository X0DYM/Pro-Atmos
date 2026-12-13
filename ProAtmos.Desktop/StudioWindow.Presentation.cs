using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using ProAtmos.Core;
using ProAtmos.Direct;
using ProAtmos.Localization;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Desktop;

internal sealed partial class StudioWindow
{
    private static readonly IBrush ActiveBrush = Brush.Parse("#28AB9D");
    private static readonly IBrush InactiveBrush = Brush.Parse("#3A5065");
    private readonly List<(Slider Slider, TextBlock Frequency, TextBlock Value)> quickControls = [];
    private PresentationPreferences? presentation;

    internal void ApplyPresentation(PresentationPreferences settings)
    {
        if (presentation is null)
        {
            if ((Screens.ScreenFromWindow(this) ?? Screens.Primary) is { } display)
                FitToWorkArea(display.WorkingArea, display.Scaling);
            UiLanguage.Changed += RefreshPresentationText;
            Closed += (_, _) => UiLanguage.Changed -= RefreshPresentationText;
        }
        presentation = settings;
        UiLanguage.Set(settings.Language);
    }

    internal void FitToWorkArea(PixelRect area, double scaling)
    {
        if (area.Width <= 0 || area.Height <= 0 || scaling <= 0) return;
        const double frameAndMargins = 64;
        double availableWidth = Math.Floor(area.Width / scaling) - frameAndMargins;
        double availableHeight = Math.Floor(area.Height / scaling) - frameAndMargins;
        Width = Math.Clamp(availableWidth, MinWidth, Width);
        Height = Math.Clamp(availableHeight, MinHeight, Height);
        if (availableWidth < MinWidth || availableHeight < MinHeight)
            WindowState = WindowState.Maximized;
    }

    private async void ShowPresentationSettings(object? sender, RoutedEventArgs args)
    {
        var dialog = new PresentationDialog(presentation ?? new PresentationPreferences(UiLanguage.Language));
        var chosen = await dialog.ShowDialog<PresentationPreferences?>(this);
        if (chosen is not null) ApplyPresentation(chosen);
        MenuButton.Focus();
    }

    private void SetupHome()
    {
        HomeTab.Click += (_, _) => ShowEditor(false);
        EqTab.Click += (_, _) => ShowEditor(true);
        QuickGraph.IsCompact = true;
        ZoomIn.Click += (_, _) => Graph.ZoomIn();
        ZoomReset.Click += (_, _) => Graph.ResetZoom();
        ZoomOut.Click += (_, _) => Graph.ZoomOut();
        Graph.ZoomChanged += ShowZoom;
        ShowZoom();
        RoomView.Changed += value => DepthSlider.Value = value;
        LevelDetails.Click += (_, _) => ShowLevels();
        for (int i = 0; i < QuickKeys.Length; i++) AddQuickControl(i);
        Strength.PropertyChanged += (_, e) =>
        {
            if (rendering || e.Property != RangeBase.ValueProperty || output is null || !IsHeadphoneRoute ||
                headphones.GetValueOrDefault(output.Id) is not { Correction: { ApproximateMatch: false } correction } model)
                return;
            int value = (int)Math.Round(Strength.Value);
            var updated = correction with { StrengthPercent = value == 100 ? null : value };
            Commit(new Edit(Effects with { HeadphoneCorrection = updated }, model.WithCorrection(updated), false));
        };
        DeepBass.PropertyChanged += (_, e) =>
        {
            if (!rendering && e.Property == RangeBase.ValueProperty && IsHeadphoneRoute)
                Commit(Effects with { HeadphoneBassDb = DeepBass.Value });
        };
        CompareBefore.Click += async (_, _) =>
        {
            if (comparison == ComparisonMode.None && CompareTarget.SelectedItem is Choice<ComparisonMode> item) await CompareAsync(item.Value);
        };
        CompareAfter.Click += async (_, _) =>
        {
            if (comparison != ComparisonMode.None) await CompareAsync(ComparisonMode.None);
        };
        SizeChanged += (_, _) => AdaptLayout();
        AdaptLayout();
    }

    private void AdaptLayout()
    {
        bool compact = Bounds.Width < 950 || Bounds.Height < 650;
        StudioTitle.IsVisible = Bounds.Width >= 910;
        ProfileEditor.Spacing = compact ? 7 : 18;
        ProfileEditor.Margin = compact ? new(14, 11) : new(24, 23);
        Scene.Margin = compact ? new(15, 8, 15, 10) : new(24, 16, 24, 17);
        RoomBox.FontSize = compact ? 18 : 22;
        HeadphoneName.FontSize = compact ? 15 : 18;
        QuickPanel.ColumnSpacing = compact ? 9 : 20;
        CompareTarget.MaxWidth = compact ? 213 : 260;
    }

    private void ShowEditor(bool editor)
    {
        if (editor == EqualizerSurface.IsVisible) return;
        SoundPage.IsVisible = !editor;
        EqualizerSurface.IsVisible = editor;
        HomeTab.Classes.Set("chosen", !editor);
        EqTab.Classes.Set("chosen", editor);
        PaintEditor();
        UpdateSpectrum();
    }

    private void ShowZoom()
    {
        ZoomReset.Content = Text("Editor.Percent", Math.Round(Graph.ZoomFactor * 100));
        ZoomOut.IsEnabled = ZoomReset.IsEnabled = Graph.CanZoomOut;
        ZoomIn.IsEnabled = Graph.CanZoomIn;
    }

    private void AddQuickControl(int index)
    {
        var frequency = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center };
        var value = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, Classes = { "label" } };
        var slider = new Slider { Minimum = -24, Maximum = 24, SmallChange = .5, TickFrequency = .5,
            IsSnapToTickEnabled = true, HorizontalAlignment = HorizontalAlignment.Stretch };
        var column = new StackPanel { Children = { frequency, slider, value } };
        Grid.SetColumn(column, index);
        QuickPanel.Children.Add(column);
        quickControls.Add((slider, frequency, value));
        slider.PropertyChanged += (_, e) =>
        {
            if (rendering || e.Property != RangeBase.ValueProperty || !slider.IsEnabled) return;
            selectedChannel = EqChannel.All;
            ChangeBand(index, band => band with { GainDb = slider.Value });
        };
    }

    private static string Signed(double db) => db.ToString("+0.##;−0.##;0", UiLanguage.Culture);

    private bool IncludeHeadphoneCurve => IsHeadphoneRoute && CurrentComparison != ComparisonMode.WithoutHeadphones;

    private void PaintHome(HeadphoneProfile? profile, bool speaker)
    {
        var effects = Effects;
        bool stereo = IsHeadphoneRoute;
        bool room = stereo && effects.Spatial;
        RoomView.IsVisible = room;
        RoomBox.IsVisible = stereo;
        DepthControls.IsVisible = room;
        QuickGraph.IsVisible = QuickPanel.IsVisible = !room;
        SceneHint.Text = Text(output is not { IsAvailable: true } ? "Studio.Output" :
            speaker ? "Home.Speakers" : !stereo ? "Home.Stereo" :
            room ? "Home.Room" : effects.Crossfeed ? "Home.Crossfeed" : "Home.Flat");
        if (room)
            RoomView.Update(effects.DepthPercent, effects.RoomStyle);
        else
        {
            QuickGraph.Update(effects, output?.SampleRate ?? 0, -1, EqChannel.All, IncludeHeadphoneCurve, output?.ChannelMask ?? 0);
            var bands = effects.GetQuickBands();
            for (int index = 0; index < bands.Length; index++)
            {
                var (slider, frequency, value) = quickControls[index];
                var band = bands[index];
                frequency.Text = band.FrequencyHz >= 1000 ? Text("Home.KHz", Number(band.FrequencyHz / 1000)) :
                    Text("Home.Hertz", Number(band.FrequencyHz));
                slider.IsEnabled = output is not null && band.Enabled && HasGain(band.Type);
                slider.Value = band.GainDb;
                value.Text = !band.Enabled ? Text("Editor.Off") : HasGain(band.Type)
                    ? Text("Home.Db", Signed(band.GainDb)) : Text(FilterKeys[(int)band.Type]);
                string caption = $"{frequency.Text} · {Text(FilterKeys[(int)band.Type])}";
                AutomationProperties.SetName(slider, caption);
                ToolTip.SetTip(slider, caption);
            }
        }
        ProfileSection.IsVisible = !speaker;
        ProfileHint.Text = profile is null || !stereo ? "" :
            profile.Correction is null ? Text("Home.Disabled") :
            profile.Correction.ApproximateMatch ? Text("Home.Approximate") : "";
        ProfileHint.IsVisible = ProfileHint.Text.Length != 0;
        Strength.Value = profile?.Correction?.EffectiveStrengthPercent ?? 0;
        StrengthText.Text = Text("Editor.Percent", Strength.Value);
        CorrectionRow.IsVisible = stereo && profile?.Correction is not null;
        Strength.IsEnabled = profile?.Correction?.ApproximateMatch == false;
        BassRow.IsVisible = stereo;
        DeepBass.Value = effects.HeadphoneBassDb;
        BassText.Text = Text("Home.Db", Signed(effects.HeadphoneBassDb));
        LevelDetails.IsEnabled = output is { SampleRate: >= 1000, Channels: > 0 };
    }

    private void ShowLevels()
    {
        if (output is not { SampleRate: >= 1000, Channels: > 0 } device) return;
        try
        {
            var settings = AudioSettings(Effects);
            var plan = EffectPlan.Create(settings, device.SampleRate, device.Channels, device.ChannelMask, CurrentComparison);
            double total = plan.InputGainDb + plan.CrossfeedGainDb + plan.OutputGainDb;
            double correction = plan.InputGainDb - (settings.UsePostProcessingGain ? 0 : settings.GainDb);
            LevelBreakdown.Text = Text("Home.Levels", device.SampleRate, Signed(correction),
                Signed(plan.CrossfeedGainDb), Signed(settings.GainDb), Signed(total)) +
                (settings.GainDb > 0 ? "\n\n" + Text("Home.VolumeWarning") : "");
        }
        catch (Exception error) { LevelBreakdown.Text = error.Message; }
    }

    private void PaintComparison(bool readyForPreview)
    {
        var applied = status?.Applied;
        var choices = new List<Choice<ComparisonMode>>(3);
        if (IsHeadphoneRoute && applied is not null)
        {
            if (applied.Spatial) choices.Add(new(ComparisonMode.WithoutRoom, Text("Home.CompareRoom")));
            if (applied.Crossfeed) choices.Add(new(ComparisonMode.WithoutCrossfeed, Text("Home.CompareFeed")));
            if (applied.HasHeadphoneTuning) choices.Add(new(ComparisonMode.WithoutHeadphones, Text("Home.ComparePhones")));
        }
        bool dry = comparison != ComparisonMode.None;
        bool recovering = dry && comparisonOutput != output?.Id;
        if (recovering)
        {
            CompareBar.IsVisible = CompareAfter.IsVisible = true;
            FixedTarget.IsVisible = CompareTarget.IsVisible = CompareBefore.IsVisible = false;
            CompareAfter.IsEnabled = !busy;
            CompareAfter.Content = Text("Home.Restore");
            CompareAfter.Classes.Set("chosen", false);
            return;
        }
        CompareAfter.Content = Text("Phones.After");
        CompareBefore.IsVisible = true;
        var selected = dry ? comparison : (CompareTarget.SelectedItem as Choice<ComparisonMode>)?.Value;
        if (CompareTarget.ItemsSource is not List<Choice<ComparisonMode>> current || !current.SequenceEqual(choices))
            CompareTarget.ItemsSource = choices;
        CompareTarget.SelectedIndex = choices.Count == 0 ? -1 : Math.Max(0, choices.FindIndex(item => item.Value == selected));
        CompareBar.IsVisible = platform is IAudioComparison && (choices.Count > 0 || dry);
        CompareTarget.IsVisible = !dry && choices.Count > 1;
        CompareTarget.IsEnabled = !busy;
        FixedTarget.IsVisible = !CompareTarget.IsVisible;
        FixedTarget.Text = (CompareTarget.SelectedItem as Choice<ComparisonMode>)?.Label;
        FixedTarget.MaxWidth = CompareTarget.MaxWidth;
        CompareBefore.IsEnabled = !busy && (readyForPreview || dry);
        CompareAfter.IsEnabled = !busy && (readyForPreview || dry);
        CompareBefore.Classes.Set("chosen", dry);
        CompareAfter.Classes.Set("chosen", !dry);
        string hint = Text("Home.CompareTip");
        if (!Equals(ToolTip.GetTip(CompareBar), hint)) ToolTip.SetTip(CompareBar, hint);
    }
}
