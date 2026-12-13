using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using ProAtmos.Direct;
using ProAtmos.Localization;
using ProAtmos.Core;
#if WINDOWS
using ProAtmos.Audio;
#endif

namespace ProAtmos.Desktop;

internal sealed partial class StudioWindow
{
    private sealed record Choice<T>(T Value, string Label)
    {
        public override string ToString() => Label;
    }

    private static readonly string[] QuickKeys = ["Editor.Bass", "Editor.Mids", "Editor.Treble"];
    private static readonly string[] FilterKeys = ["Editor.Peak", "Editor.LowShelf", "Editor.HighShelf",
        "Editor.HighPass", "Editor.LowPass"];
    private int selectedBand;
    private EqChannel selectedChannel;
    private string? editorLanguage;
#if WINDOWS
    private EndpointSpectrum? spectrum;
    private readonly float[] bins = new float[EndpointSpectrum.BinCount];
#else
    private LinuxSpectrum? spectrum;
#endif
    private readonly DispatcherTimer spectrumTicks = new() { Interval = TimeSpan.FromMilliseconds(85) };
    private string? spectrumOutput;

    private void SetupEditor()
    {
        BandBox.SelectionChanged += (_, _) =>
        {
            if (!rendering && BandBox.SelectedItem is Choice<int> band) SelectBand(band.Value);
        };
        ChannelBox.SelectionChanged += (_, _) =>
        {
            if (!rendering && ChannelBox.SelectedItem is Choice<EqChannel> channel)
            {
                selectedChannel = channel.Value;
                PaintEditor();
            }
        };
        FilterBox.SelectionChanged += (_, _) =>
        {
            if (rendering || FilterBox.SelectedIndex < 0) return;
            var type = (EqBandType)FilterBox.SelectedIndex;
            ChangeBand(selectedBand, band => band with { Type = type, GainDb = HasGain(type) ? band.GainDb : 0 });
        };
        BandEnabled.IsCheckedChanged += (_, _) =>
        {
            if (!rendering) ChangeBand(selectedBand, band => band with { Enabled = BandEnabled.IsChecked == true });
        };
        foreach (var field in new[] { FrequencyInput, BandGainInput, QualityInput })
        {
            field.KeyDown += (_, args) =>
            {
                if (args.Key == Key.Enter) { ApplyField(field); args.Handled = true; }
                if (args.Key == Key.Escape) { PaintEditor(); args.Handled = true; }
            };
            field.LostFocus += (_, _) =>
            {
                if (!rendering && ready && !closing) ApplyField(field);
            };
        }
        OutputGain.PropertyChanged += (_, args) =>
        {
            if (!rendering && args.Property == RangeBase.ValueProperty)
                Commit(Effects with { GainDb = Math.Round(OutputGain.Value, 1), UsePostProcessingGain = true });
        };
        GainValue.KeyDown += (_, args) =>
        {
            if (args.Key == Key.Enter) { ApplyOutputGain(); args.Handled = true; }
            if (args.Key == Key.Escape) { PaintEditor(); args.Handled = true; }
        };
        GainValue.LostFocus += (_, _) => { if (!rendering && ready && !closing) ApplyOutputGain(); };
        RoomBox.SelectionChanged += (_, _) =>
        {
            if (!rendering && RoomBox.SelectedIndex is >= 0 and <= 3)
                Commit(Effects with { Spatial = RoomBox.SelectedIndex is 1 or 2, Crossfeed = RoomBox.SelectedIndex == 3,
                    RoomStyle = RoomBox.SelectedIndex == 2 ? RoomStyle.Wide : RoomStyle.Natural });
        };
        DepthSlider.PropertyChanged += (_, args) =>
        {
            if (!rendering && args.Property == RangeBase.ValueProperty)
                Commit(Effects with { DepthPercent = (int)Math.Round(DepthSlider.Value) });
        };
        Destination.SelectionChanged += (_, _) =>
        {
            if (rendering || output is null || Destination.SelectedIndex < 0) return;
            bool useSpeakers = Destination.SelectedIndex == 1;
            var model = headphones.GetValueOrDefault(output.Id);
            var settings = !useSpeakers && Effects.HeadphoneCorrection is null
                ? Effects with { HeadphoneCorrection = model?.Correction } : Effects;
            Commit(new Edit(settings, model, useSpeakers));
        };
        Graph.BandSelected += SelectBand;
        Graph.BandAdded += AddBand;
        Graph.BandMoved += (index, hz, db) => ChangeBand(index, band => band with { FrequencyHz = hz, GainDb = HasGain(band.Type) ? db : 0 });
        Graph.QualityAdjusted += (index, q) => ChangeBand(index, band => band with { Q = q });
        Graph.AddDefaultRequested += AddDefault;
        Graph.DeleteRequested += RemoveBand;
        AddButton.Click += (_, _) => AddDefault();
        RemoveButton.Click += (_, _) => RemoveBand();
        UndoButton.Click += (_, _) => Undo();
        ResetButton.Click += async (_, _) =>
        {
            var id = output?.Id;
            if (id is null || !await ConfirmAsync(UiLanguage.Text("Editor.ResetTitle"), UiLanguage.Text("Home.Reset"),
                UiLanguage.Text("Editor.Reset")) || output?.Id != id)
                return;
            selectedBand = 0;
            Commit(Effects with { BassDb = 0, MidDb = 0, TrebleDb = 0, Bands = null,
                QuickBands = null, UseLegacyHeadroom = false });
        };
        SpectrumSwitch.IsCheckedChanged += (_, _) => UpdateSpectrum();
        PropertyChanged += (_, args) => { if (args.Property == WindowStateProperty) UpdateSpectrum(); };
        spectrumTicks.Tick += (_, _) => ReadSpectrum();
    }

    private static bool HasGain(EqBandType type) => type is not (EqBandType.HighPass or EqBandType.LowPass);
    private static string Number(double number) => number.ToString("0.###", UiLanguage.Culture);
    private static bool TryNumber(string? text, out double value) =>
        double.TryParse(text?.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private void PaintEditor()
    {
        if (rendering) return;
        rendering = true;
        try
        {
            if (editorLanguage != UiLanguage.Language)
            {
                editorLanguage = UiLanguage.Language;
                FilterBox.ItemsSource = FilterKeys.Select(key => UiLanguage.Text(key)).ToArray();
                RoomBox.ItemsSource = new[] { UiLanguage.Text("Editor.Off"), UiLanguage.Text("Editor.Natural"),
                    UiLanguage.Text("Editor.Wide"), UiLanguage.Text("Editor.Crossfeed") };
                Destination.ItemsSource = new[] { UiLanguage.Text("Editor.Headphones"), UiLanguage.Text("Editor.Speakers") };
            }
            var effects = Effects;
            var bands = effects.GetBands();
            var channelList = Enum.GetValues<EqChannel>()
                .Where(channel => channel == EqChannel.All || ((output?.ChannelMask ?? 0) & (int)channel) > 0 ||
                    (output?.Channels == 2 && channel is EqChannel.Left or EqChannel.Right) ||
                    bands.Any(band => band.Channel == channel))
                .Select(channel => new Choice<EqChannel>(channel, UiLanguage.Text("Editor.Channel." + channel))).ToArray();
            if (!channelList.Any(option => option.Value == selectedChannel)) selectedChannel = EqChannel.All;
            if (ChannelBox.ItemsSource is not Choice<EqChannel>[] channels || !channels.SequenceEqual(channelList))
                ChannelBox.ItemsSource = channelList;
            ChannelBox.SelectedIndex = Array.FindIndex(channelList, item => item.Value == selectedChannel);
            var bandList = bands.Select((band, index) => new Choice<int>(index,
                    index < 3 ? UiLanguage.Text(QuickKeys[index]) :
                    UiLanguage.Text("Editor.NumberedBand", index + 1, Number(band.FrequencyHz))))
                .Where(item => bands[item.Value].Channel == selectedChannel).ToArray();
            if (!bandList.Any(item => item.Value == selectedBand))
                selectedBand = bandList.FirstOrDefault()?.Value ?? -1;
            if (BandBox.ItemsSource is not Choice<int>[] choices || !choices.SequenceEqual(bandList))
                BandBox.ItemsSource = bandList;
            BandBox.SelectedIndex = Array.FindIndex(bandList, item => item.Value == selectedBand);
            BandBox.PlaceholderText = UiLanguage.Text("Home.ChannelEmpty");
            var selected = selectedBand < 0 ? null : bands[selectedBand];
            FrequencyInput.Text = selected is null ? "" : Number(selected.FrequencyHz);
            BandGainInput.Text = selected is null || !HasGain(selected.Type) ? "" : Number(selected.GainDb);
            QualityInput.Text = selected is null ? "" : Number(selected.Q);
            FilterBox.SelectedIndex = selected is null ? -1 : (int)selected.Type;
            BandEnabled.IsChecked = selected?.Enabled == true;
            foreach (var control in new Control[] { FrequencyInput, BandGainInput, QualityInput, FilterBox, BandEnabled })
                control.IsEnabled = selected is not null && output is not null;
            BandGainInput.IsEnabled = selected is not null && HasGain(selected.Type) && output is not null;
            RemoveButton.IsEnabled = selectedBand >= 3 && output is not null;
            OutputGain.Value = effects.GainDb;
            GainValue.Text = Number(effects.GainDb);
            bool speaker = output is not null && speakers.GetValueOrDefault(output.Id);
            Destination.SelectedIndex = speaker ? 1 : 0;
            RoomBox.SelectedIndex = effects.Spatial ? (effects.RoomStyle == RoomStyle.Wide ? 2 : 1) : effects.Crossfeed ? 3 : 0;
            RoomBox.IsEnabled = IsHeadphoneRoute;
            DepthSlider.Value = effects.DepthPercent;
            DepthValue.Text = UiLanguage.Text("Editor.Percent", effects.DepthPercent);
            ProfileButton.IsVisible = !speaker;
            var profile = output is null ? null : headphones.GetValueOrDefault(output.Id);
            HeadphoneName.Text = profile?.Model ?? UiLanguage.Text("Editor.ChooseHeadphones");
            bool hasOutput = output is not null;
            foreach (var control in new Control[] { AddButton, ResetButton, Graph, BandBox, OutputGain, GainValue, ProfileButton, Destination, ChannelBox })
                control.IsEnabled = hasOutput;
            if (EqualizerSurface.IsVisible) Graph.Update(effects, output?.SampleRate ?? 0, selectedBand, selectedChannel, IncludeHeadphoneCurve, output?.ChannelMask ?? 0);
            PlotInfo.Text = UiLanguage.Text(output?.SampleRate is not > 0 ? "Editor.UnknownRate" :
                selected is null ? "Home.NoChannel" :
                IncludeHeadphoneCurve && effects.HasHeadphoneTuning ? "Editor.CorrectedCurve" : "Editor.ResponseCurve");
            if (SoundPage.IsVisible) PaintHome(profile, speaker);
        }
        finally { rendering = false; }
    }

    private void SelectBand(int index) { selectedBand = index; PaintEditor(); }
    private void AddDefault() => AddBand(1000, 0);

    private void AddBand(double hz, double db)
    {
        if (output is null) return;
        var extra = Effects.Bands ?? [];
        if (extra.Count(band => band.Channel == selectedChannel) >= DirectEffectSettings.MaximumBands)
        {
            notice = UiLanguage.Text("Editor.BandLimit");
            PaintState();
            return;
        }
        selectedBand = 3 + extra.Length;
        Commit(Effects with { Bands = [.. extra, new(EqBandType.Peak, hz, db, 1, selectedChannel)], UseLegacyHeadroom = false });
    }

    private void RemoveBand()
    {
        var extras = Effects.Bands ?? [];
        int index = selectedBand - 3;
        if (index < 0 || index >= extras.Length) return;
        selectedBand = Math.Max(0, selectedBand - 1);
        Commit(Effects with { Bands = [.. extras.Where((_, i) => i != index)], UseLegacyHeadroom = false });
    }

    private void ChangeBand(int index, Func<EqBand, EqBand> update)
    {
        if (output is null) return;
        var bands = index < 3 ? Effects.GetQuickBands().ToArray() : (Effects.Bands ?? []).ToArray();
        var at = index < 3 ? index : index - 3;
        if (at < 0 || at >= bands.Length) return;
        if (bands[at].Channel != selectedChannel && EqualizerSurface.IsVisible) return;
        var next = update(bands[at]);
        if (next == bands[at]) return;
        try { next.Validate(); }
        catch (ArgumentException error) { notice = error.Message; PaintState(); return; }
        bands[at] = next;
        selectedBand = index;
        Commit(index < 3 ? Effects with { QuickBands = bands, UseLegacyHeadroom = false } :
            Effects with { Bands = bands, UseLegacyHeadroom = false });
    }

    private void ApplyField(TextBox field)
    {
        if (output is null || selectedBand < 0 || !field.IsEnabled) return;
        if (!TryNumber(field.Text, out double value))
        {
            notice = UiLanguage.Text("Editor.NumberPrompt");
            PaintState();
            return;
        }
        ChangeBand(selectedBand, band => field == FrequencyInput ? band with { FrequencyHz = value } :
            field == BandGainInput ? band with { GainDb = value } : band with { Q = value });
    }

    private void ApplyOutputGain()
    {
        if (output is null) return;
        if (!TryNumber(GainValue.Text, out double gain) || gain < DirectEffectSettings.MinimumDb || gain > DirectEffectSettings.MaximumDb)
        {
            notice = UiLanguage.Text("Editor.GainPrompt");
            PaintState();
            return;
        }
        if (gain != Effects.GainDb) Commit(Effects with { GainDb = gain, UsePostProcessingGain = true });
    }

    private void Commit(DirectEffectSettings next)
    {
        if (output is not null) Commit(new Edit(next, headphones.GetValueOrDefault(output.Id), speakers.GetValueOrDefault(output.Id)));
    }

    private void Commit(Edit next, bool recordHistory = true)
    {
        if (switchingVariant || output is not { } target) return;
        try { next.Effects.Validate(); next.Headphones?.Validate(); }
        catch (ArgumentException error) { notice = error.Message; PaintState(); return; }
        var previous = new Edit(Effects, headphones.GetValueOrDefault(target.Id), speakers.GetValueOrDefault(target.Id));
        if (next == previous) return;
        if (recordHistory && !editingGesture) history.Push(previous);
        if (recordHistory && gesturePointer is not null) editingGesture = true;
        TrackVariantEdit(target.Id, next);
        profiles[target.Id] = next.Effects;
        headphones[target.Id] = next.Headphones;
        speakers[target.Id] = next.Speakers;
        drafts.Add(target.Id);
        if (status?.Applied is not null && disabling != target.Id) pendingEdits.Add(target.Id);
        preferencesDirty = true;
        ++revision;
        notice = null;
        PaintEditor();
        PaintState();
        Schedule();
    }

    private void Undo()
    {
        if (history.TryPop(out var previous)) Commit(previous, false);
    }

    private void StudioKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Z && args.KeyModifiers == KeyModifiers.Control && args.Source is not TextBox)
        {
            Undo();
            args.Handled = true;
        }
    }

    private bool editingHeadphones;

    private async void EditHeadphones(object? sender, RoutedEventArgs args)
    {
        if (editingHeadphones || output is not { } target) return;
        editingHeadphones = true;
        try
        {
            await EndComparisonAsync();
            if (closing || comparisonOutput is not null || output?.Id != target.Id) return;
            PaintState();
            Func<HeadphoneCorrection?, double, bool?, Task>? audition =
                IsHeadphoneRoute && status?.Applied is not null && platform is IAudioHeadphonePreview && platform is IAudioComparison
                    ? (correction, bass, before) => AuditionHeadphonesAsync(target.Id, correction, bass, before) : null;
            HeadphoneDialogResult? result;
            try
            {
                result = await HeadphoneDialog.EditAsync(this, headphones.GetValueOrDefault(target.Id), target.SampleRate,
                    Effects.HeadphoneBassDb, audition);
            }
            finally
            {
                await EndComparisonAsync();
                if (!closing) PaintState();
            }
            if (result is null || output?.Id != target.Id) return;
            Commit(new Edit(Effects with
            {
                HeadphoneCorrection = result.Profile?.Correction,
                HeadphoneBassDb = result.BassDb
            }, result.Profile, speakers.GetValueOrDefault(target.Id)));
        }
        catch (Exception error) { notice = error.Message; PaintState(); }
        finally { editingHeadphones = false; }
    }

    private async Task AuditionHeadphonesAsync(string outputId, HeadphoneCorrection? correction, double bassDb, bool? before)
    {
        if (closing || platform is not IAudioHeadphonePreview preview)
            throw new InvalidOperationException(UiLanguage.Text("Phones.AuditionUnavailable"));
        await operations.WaitAsync(lifetime.Token);
        try
        {
            if (before is null)
            {
                await RestoreComparisonCoreAsync();
                return;
            }
            if (output?.Id != outputId || !output.IsAvailable || !IsHeadphoneRoute || status?.Applied is not { } applied)
                throw new InvalidOperationException(UiLanguage.Text("Phones.AuditionUnavailable"));
            comparisonOutput = outputId;
            var candidate = applied with { HeadphoneCorrection = correction, HeadphoneBassDb = bassDb };
            await preview.CompareHeadphoneCandidateAsync(outputId, candidate, before.Value, lifetime.Token);
        }
        finally { operations.Release(); }
    }

    private async void ImportProfile(object? sender, RoutedEventArgs args)
    {
        if (output is not { } target) return;
        try
        {
            var files = await StorageProvider.OpenFilePickerAsync(new() { Title = UiLanguage.Text("Editor.ImportPicker"),
                FileTypeFilter = [new(UiLanguage.Text("Editor.ProAtmosOrRew")) { Patterns = ["*.json", "*.txt"] }] });
            if (files.FirstOrDefault() is not { } file || output?.Id != target.Id) return;
            var path = file.TryGetLocalPath() ?? throw new IOException(UiLanguage.Text("Editor.ImportLocalPath"));
            Edit transfer;
            if (Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
            {
                if (new FileInfo(path).Length > 512 * 1024) throw new InvalidDataException(UiLanguage.Text("Editor.RewSize"));
                var channel = EqualizerSurface.IsVisible ? selectedChannel : EqChannel.All;
                var imported = RewFilterImporter.Parse(await File.ReadAllTextAsync(path), channel);
                var extra = (Effects.Bands ?? []).Where(band => band.Channel != channel).Concat(imported).ToArray();
                transfer = new(Effects with { Bands = extra, UseLegacyHeadroom = false }, headphones.GetValueOrDefault(target.Id), speakers.GetValueOrDefault(target.Id));
            }
            else
            {
                var imported = PortableOutputProfile.Read(path);
                transfer = new(imported.Effects with { HeadphoneCorrection = imported.Headphones?.Correction },
                    imported.Headphones, speakers.GetValueOrDefault(target.Id));
            }
            if (await ConfirmAsync(UiLanguage.Text("Editor.ImportTitle"), !Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase)
                ? UiLanguage.Text("Home.Import", target.Name, Number(transfer.Effects.GainDb)) : UiLanguage.Text("Editor.ImportPrompt", target.Name),
                UiLanguage.Text("Editor.Import")) && output?.Id == target.Id)
                Commit(transfer);
        }
        catch (Exception error) { notice = error.Message; PaintState(); }
    }

    private async void ExportProfile(object? sender, RoutedEventArgs args)
    {
        if (output is not { } target) return;
        var profile = PortableOutputProfile.Create(Effects, headphones.GetValueOrDefault(target.Id));
        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new() { Title = UiLanguage.Text("Editor.ExportTitle"),
                SuggestedFileName = "Pro-Atmos.proatmos.json",
                FileTypeChoices = [new(UiLanguage.Text("Editor.ProAtmosProfile")) { Patterns = ["*.proatmos.json"] }] });
            if (file is null) return;
            var path = file.TryGetLocalPath() ?? throw new IOException(UiLanguage.Text("Editor.ExportLocalPath"));
            profile.Write(path);
            notice = UiLanguage.Text("Editor.ExportDone");
        }
        catch (Exception error) { notice = error.Message; }
        PaintState();
    }

    private async void ShowMedia(object? sender, RoutedEventArgs args) => await ShowToolsAsync(true);
    private async void ShowDiagnostics(object? sender, RoutedEventArgs args) => await ShowToolsAsync(false);

    private async Task ShowToolsAsync(bool media)
    {
        try { await OutputTools.ShowAsync(this, platform, output, media); }
        catch (Exception error) { notice = error.Message; PaintState(); }
    }

    private Task<bool> ConfirmAsync(string title, string message, string action) =>
        ConfirmationDialog.ShowAsync(this, title, message, action);

    private void UpdateSpectrum()
    {
        string? endpoint = ready && !closing && IsVisible && EqualizerSurface.IsVisible && WindowState != WindowState.Minimized &&
            SpectrumSwitch.IsChecked == true && output is { IsAvailable: true } target ? target.Id : null;
        if (endpoint == spectrumOutput) return;
        StopSpectrum();
        if (endpoint is null) return;
        try
        {
#if WINDOWS
            spectrum = new EndpointSpectrum(endpoint);
#else
            spectrum = new LinuxSpectrum(endpoint);
#endif
            spectrumOutput = endpoint;
            spectrumTicks.Start();
        }
        catch (Exception error) { PlotInfo.Text = error.Message; }
    }

    private void ReadSpectrum()
    {
        if (spectrum is null) return;
#if WINDOWS
        var state = spectrum.Read(bins, out int rate);
        Graph.SetSpectrum(state == EndpointSpectrumState.Available ? bins : [], rate);
        PlotInfo.Text = UiLanguage.Text(state switch { EndpointSpectrumState.Available => "Editor.Spectrum",
            EndpointSpectrumState.Silence => "Editor.Silence", EndpointSpectrumState.Unavailable => "Editor.SpectrumUnavailable",
            _ => "Editor.WaitSignal" });
        if (state == EndpointSpectrumState.Unavailable) StopSpectrum();
#else
        bool available = spectrum.TryRead(out var samples, out int rate, out string message);
        Graph.SetSpectrum(available ? samples : [], rate);
        PlotInfo.Text = message;
#endif
    }

    private void StopSpectrum()
    {
        spectrumTicks.Stop();
        spectrum?.Dispose();
        spectrum = null;
        spectrumOutput = null;
        Graph.SetSpectrum([], 0);
    }
}
