using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using NAudio.Wave;
using ProAtmos.Audio;
using ProAtmos.Diagnostics;
using ProAtmos.Direct;
using ProAtmos.Dsp;
using ProAtmos.Media;
using ProAtmos.Verification;

namespace ProAtmos;

public partial class MainWindow : Window
{
    private enum SpatialMode { Off, Room, Crossfeed }

    private sealed record ModeChoice(SpatialMode Value, string Label)
    {
        public override string ToString() => Label;
    }

    private static readonly ModeChoice[] Modes =
    [
        new(SpatialMode.Off, "Выключено"),
        new(SpatialMode.Room, "Виртуальная комната"),
        new(SpatialMode.Crossfeed, "Crossfeed")
    ];

    private readonly CancellationTokenSource lifetime = new();
    private readonly DispatcherTimer monitor;
    private readonly DispatcherTimer applyTimer;
    private sealed record EffectEdit(DirectEffectSettings? Settings, EffectPreview Preview = EffectPreview.None);
    private sealed record EditResult(string Id, (DirectEffectSettings Settings, EffectPreview Preview)? Applied,
        string? Error);
    private sealed record ProfileChange(bool Existed, HeadphoneProfile? Previous);
    private readonly Dictionary<string, DirectEffectSettings> profiles = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EffectEdit> pending = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DirectEffectSettings Settings, EffectPreview Preview)?> readback = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> applyErrors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ProfileChange> profileUndo = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> speakerOutputs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HeadphoneProfile?> headphoneProfiles = new(StringComparer.Ordinal);
    private readonly HashSet<string> openedProfiles = new(StringComparer.Ordinal);
    private UIElement? secondaryPage;
    private readonly Preferences saved;
    private PlaybackDeviceWatcher? watcher;
    private string? preferredOutputId;
    private AudioEndpoint? editorEndpoint;
    private DirectEffectSettings? activeSettings => (Output is { } output ? readback.GetValueOrDefault(output.Id) : null)?.Settings;
    private EffectPreview activePreview => (Output is { } output ? readback.GetValueOrDefault(output.Id) : null)?.Preview ?? EffectPreview.None;
    private EffectPreview comparison;
    private bool installed;
    private bool outdated;
    private bool? enhancementsDisabled;
    private bool? equalizerAttached;
    private bool startupReadFailed;
    private WindowsEffectsStatus? windowsEffects;
    private Process? player;
    private string? playerTempFile;
    private int playerGeneration;
    private int diagnosticsGeneration;
    private int windowsEffectsGeneration;
    private CancellationTokenSource? codecObservation;
    private bool updatingControls = true;
    private bool effectBusy;
    private bool writing;
    private bool closeAfterWrites;
    private bool effectReady;
    private bool mediaReady;
    private bool mediaBusy;
    private bool refreshPending;
    private bool layoutRefreshBusy;
    private bool layoutRefreshPending;
    private bool modalSettingsOpen;
    private bool closing;

    public MainWindow()
    {
        InitializeComponent();
        try { saved = Preferences.Load(); }
        catch (Exception error)
        {
            saved = new();
            startupReadFailed = true;
            StatusLine.Text = $"Используются начальные настройки. {error.Message}";
        }
        foreach (var (id, settings) in saved.EffectProfiles ?? new())
            profiles[id] = settings;
        foreach (var (id, speakers) in saved.SpeakerOutputs ?? new())
            speakerOutputs[id] = speakers;
        foreach (var (id, profile) in saved.HeadphoneProfiles ?? new())
            headphoneProfiles[id] = profile;

        applyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(130) };
        applyTimer.Tick += ApplyPending;
        Equalizer.SettingsChanged += EditEqualizer;
        Equalizer.HistoryChanged += UpdateUndo;
        PreviewKeyDown += MainKeyboard;
        monitor = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        monitor.Tick += Monitor;
        ExclusiveBox.IsChecked = saved.ExclusivePlayback;
        MovieStatus.Text = "Первое открытие подготовит компоненты плеера.";
        preferredOutputId = saved.Output;
        try { ScanEndpoints(); }
        catch (Exception error) { StatusLine.Text = $"Не удалось прочитать устройства Windows. {error.Message}"; }
        updatingControls = false;
        LoadSelectedProfile();
        Loaded += StartMonitoring;
    }

    private AudioEndpoint? Output => OutputBox.SelectedItem as AudioEndpoint;

    private void StartMonitoring(object sender, RoutedEventArgs args)
    {
        Loaded -= StartMonitoring;
        try
        {
            watcher = new PlaybackDeviceWatcher(() => Dispatcher.BeginInvoke(() => refreshPending = true));
        }
        catch (COMException) { }
        Activated += (_, _) =>
        {
            RefreshApplied();
            ReadWindowsEffects();
        };
        monitor.Start();
        layoutRefreshPending = true;
    }

    private void ScanEndpoints()
    {
        var devices = PlaybackDevices.GetOutputs();
        var windowsDefault = PlaybackDevices.DefaultOutput();
        var selected = PlaybackDevices.FindSelection(devices, preferredOutputId, windowsDefault?.Id);
        OutputBox.ItemsSource = devices;
        OutputBox.SelectedItem = selected;
        preferredOutputId ??= selected?.Id;
    }

    private void RefreshEndpoints(object sender, RoutedEventArgs args) => RefreshDevices();


    private void RefreshDevices()
    {
        if (effectBusy || mediaBusy || modalSettingsOpen)
        {
            refreshPending = true;
            return;
        }
        refreshPending = false;
        Equalizer.Flush();
        var prior = editorEndpoint;
        updatingControls = true;
        try { ScanEndpoints(); }
        catch (Exception error) { StatusLine.Text = $"Не удалось обновить устройства. {error.Message}"; }
        finally { updatingControls = false; }
        if (prior?.Id != Output?.Id)
            FinishComparison(prior);
        LoadSelectedProfile(preserveHistory: prior?.Id == Output?.Id);
        layoutRefreshPending = true;
    }

    private void EndpointChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs args)
    {
        if (updatingControls || Output is not { } selected)
            return;
        Equalizer.Flush();
        FinishComparison(editorEndpoint);
        preferredOutputId = selected.Id;
        LoadSelectedProfile();
        if (!startupReadFailed)
        {
            try { SavePreferences(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                StatusLine.Text = $"Выход выбран на этот сеанс. Не удалось сохранить выбор. {error.Message}";
            }
        }
    }

    private void LoadSelectedProfile(bool preserveHistory = false)
    {
        codecObservation?.Cancel();
        var endpoint = Output;
        editorEndpoint = endpoint;
        RefreshApplied(render: false);
        var proposed = endpoint is null ? new DirectEffectSettings(Spatial: false)
            : pending.GetValueOrDefault(endpoint.Id)?.Settings ?? profiles.GetValueOrDefault(endpoint.Id)
                ?? MigrateLegacy(endpoint.Id);
        if (endpoint is not null)
        {
            if (openedProfiles.Add(endpoint.Id) && activeSettings is { } active &&
                saved.DraftOutputs?.Contains(endpoint.Id, StringComparer.Ordinal) != true)
                proposed = active;
            proposed = WithHeadphoneCorrection(endpoint, proposed);
            profiles[endpoint.Id] = proposed;
        }

        ShowEffectSettings(endpoint, proposed, preserveHistory);
        OutputDetail.Text = endpoint?.Format ?? (preferredOutputId is null
            ? "Подключите устройство воспроизведения."
            : "Подключите выбранное устройство или выберите другое в списке.");
        if (endpoint is not null && PlaybackDevices.DefaultOutput() is { } system && endpoint.Id != system.Id)
            OutputDetail.Text += $" · Выход по умолчанию в Windows: {system.Name}";
        UpdateDirectControls();
        DiagnosticsText.Clear();
        ++diagnosticsGeneration;
        ReadWindowsEffects();
        if (DiagnosticsPanel.Visibility == Visibility.Visible)
            ShowDiagnostics();
    }

    private void ShowEffectSettings(AudioEndpoint? endpoint, DirectEffectSettings settings, bool preserveHistory)
    {
        updatingControls = true;
        try
        {
            TargetBox.SelectedIndex = endpoint is not null && IsSpeakerOutput(endpoint) ? 1 : 0;
            var mode = settings.Spatial ? SpatialMode.Room : settings.Crossfeed ? SpatialMode.Crossfeed : SpatialMode.Off;
            SetModeChoices(endpoint, mode);
            RoomKindBox.SelectedIndex = settings.RoomStyle == RoomStyle.Wide ? 1 : 0;
            DepthSlider.Value = settings.DepthPercent;
            Equalizer.SetContext(endpoint, settings, false, preserveHistory);
            Equalizer.SetAppliedCorrection(AppliedCorrection());
        }
        finally { updatingControls = false; }
        UpdateLabels();
    }

    private bool IsSpeakerOutput(AudioEndpoint endpoint) =>
        speakerOutputs.TryGetValue(endpoint.Id, out bool speakers) ? speakers : endpoint.Channels > 2;

    private bool HasStereoHeadphones(AudioEndpoint? endpoint) =>
        endpoint is { Channels: 2 } && !IsSpeakerOutput(endpoint);

    private void SetModeChoices(AudioEndpoint? endpoint, SpatialMode mode)
    {
        var choices = HasStereoHeadphones(endpoint) ? Modes : Modes[..1];
        ModeBox.ItemsSource = choices;
        ModeBox.SelectedItem = choices.FirstOrDefault(item => item.Value == mode) ?? choices[0];
    }

    private void TargetChanged(object sender, RoutedEventArgs args)
    {
        if (updatingControls || Output is not { } output)
            return;
        Equalizer.Flush();
        FinishComparison(output);
        ForgetProfileTransferUndo(output.Id);
        speakerOutputs[output.Id] = TargetBox.SelectedIndex == 1;
        var proposed = profiles[output.Id];
        if (IsSpeakerOutput(output))
            proposed = proposed with { Spatial = false, Crossfeed = false };
        proposed = WithHeadphoneCorrection(output, proposed);
        ShowEffectSettings(output, proposed, preserveHistory: true);
        QueueEdit(output, proposed);
    }

    private DirectEffectSettings MigrateLegacy(string endpointId)
    {
        if (saved.DeviceProfiles is not { } olderProfiles || !olderProfiles.TryGetValue(endpointId, out var previous))
            return new(Spatial: false);
        return new(previous.Mode is RenderMode.Game or RenderMode.MusicSpeakers,
            previous.GainDb, previous.BassDb, previous.MidDb, previous.TrebleDb, previous.Mode == RenderMode.MusicCrossfeed);
    }

    private DirectEffectSettings WithHeadphoneCorrection(AudioEndpoint output, DirectEffectSettings settings) =>
        settings with
        {
            HeadphoneCorrection = HasStereoHeadphones(output)
                ? headphoneProfiles.TryGetValue(output.Id, out var profile) ? profile?.Correction : settings.HeadphoneCorrection
                : null
        };

    private void SettingsChanged(object sender, RoutedEventArgs args)
    {
        if (updatingControls || Output is not { } output)
            return;
        Equalizer.Flush();
        var mode = (ModeBox.SelectedItem as ModeChoice)?.Value;
        var settings = profiles[output.Id] with
        {
            Spatial = mode == SpatialMode.Room,
            Crossfeed = mode == SpatialMode.Crossfeed,
            RoomStyle = RoomKindBox.SelectedIndex == 1 ? RoomStyle.Wide : RoomStyle.Natural,
            DepthPercent = (int)DepthSlider.Value
        };
        if (!settings.Spatial && comparison == EffectPreview.WithoutRoom)
            comparison = EffectPreview.None;
        if (!Matches(settings, profiles[output.Id]))
            ForgetProfileTransferUndo(output.Id);
        QueueEdit(output, settings);
        UpdateLabels();
    }

    private void EditEqualizer(DirectEffectSettings settings)
    {
        if (updatingControls || editorEndpoint is not { } output || !profiles.TryGetValue(output.Id, out var prior))
            return;
        ForgetProfileTransferUndo(output.Id);
        profileUndo.Remove(output.Id);
        QueueEdit(output, prior with
        {
            GainDb = settings.GainDb, BassDb = settings.BassDb, MidDb = settings.MidDb, TrebleDb = settings.TrebleDb,
            QuickBands = settings.QuickBands, Bands = settings.Bands, UseLegacyHeadroom = settings.UseLegacyHeadroom,
            UsePostProcessingGain = settings.UsePostProcessingGain
        }, immediate: true);
    }

    private void EditHeadphoneProfile(object sender, RoutedEventArgs args)
    {
        if (Output is not { } output || !HasStereoHeadphones(output))
            return;
        Equalizer.Flush();
        FinishComparison(output);
        var editor = new HeadphoneProfileWindow(output.Name, headphoneProfiles.GetValueOrDefault(output.Id),
            output.SampleRate, processingActive: effectReady && activeSettings is not null) { Owner = this };
        modalSettingsOpen = true;
        bool confirmed;
        try { confirmed = editor.ShowDialog() == true; }
        finally { modalSettingsOpen = false; }
        if (confirmed)
            ChangeHeadphoneProfile(output, editor.Result);
    }

    private void ToggleHeadphoneCorrection(object sender, RoutedEventArgs args)
    {
        if (Output is not { } output || headphoneProfiles.GetValueOrDefault(output.Id) is not { } profile)
            return;
        if (profile.Correction is not null)
            ChangeHeadphoneProfile(output, profile.WithoutCorrection());
        else if (HeadphonePresets.GetMatchingPreset(profile) is { } matching)
            ChangeHeadphoneProfile(output, profile.WithCorrection(matching));
    }

    private void ChangeHeadphoneProfile(AudioEndpoint output, HeadphoneProfile? profile, bool undo = false, bool remove = false)
    {
        Equalizer.Flush();
        bool hadProfile = headphoneProfiles.TryGetValue(output.Id, out var previous);
        if (remove)
            headphoneProfiles.Remove(output.Id);
        else
            headphoneProfiles[output.Id] = profile;
        var priorSettings = profiles[output.Id];
        var settings = WithHeadphoneCorrection(output, priorSettings with { HeadphoneCorrection = profile?.Correction });
        profiles[output.Id] = settings;
        try { SavePreferences(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (hadProfile)
                headphoneProfiles[output.Id] = previous;
            else
                headphoneProfiles.Remove(output.Id);
            profiles[output.Id] = priorSettings;
            StatusLine.Text = $"Не удалось сохранить профиль наушников. {error.Message}";
            return;
        }
        ForgetProfileTransferUndo(output.Id);
        if (undo)
            profileUndo.Remove(output.Id);
        else
            profileUndo[output.Id] = new(hadProfile, previous);
        comparison = EffectPreview.None;
        QueueEdit(output, settings, immediate: true, force: activePreview != EffectPreview.None || writing);
        UpdateLabels();
    }

    private void UndoEq(object sender, RoutedEventArgs args)
    {
        if (TryUndoImportedProfile())
            return;
        if (Output is { } output && profileUndo.TryGetValue(output.Id, out var change))
            ChangeHeadphoneProfile(output, change.Previous, undo: true, remove: !change.Existed);
        else
            Equalizer.Undo();
    }

    private void MainKeyboard(object sender, KeyEventArgs args)
    {
        var key = args.Key == Key.System ? args.SystemKey : args.Key;
        if (secondaryPage is not null && !OverflowMenu.IsOpen && !OutputBox.IsDropDownOpen && !TargetBox.IsDropDownOpen &&
            (Keyboard.Modifiers == ModifierKeys.Alt && key == Key.Left ||
            Keyboard.Modifiers == ModifierKeys.None && key is Key.Escape or Key.BrowserBack))
        {
            GoBack();
            args.Handled = true;
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.Control || args.OriginalSource is TextBox ||
            EffectsPanel.Visibility != Visibility.Visible)
            return;
        if (args.Key == Key.Z)
        {
            UndoEq(sender, args);
            args.Handled = true;
        }
        else if (args.Key == Key.Y)
        {
            RedoEq(sender, args);
            args.Handled = true;
        }
    }

    private void RedoEq(object sender, RoutedEventArgs args) => Equalizer.Redo();
    private void ImportEq(object sender, RoutedEventArgs args)
    {
        ShowSecondary(null);
        Equalizer.ImportRew();
    }

    private void UpdateUndo() => UndoButton.IsEnabled =
        CanUndoImportedProfile || Equalizer.CanUndo || Output is { } output && profileUndo.ContainsKey(output.Id);

    private void OpenOverflow(object sender, RoutedEventArgs args)
    {
        OverflowMenu.PlacementTarget = MoreActions;
        OverflowMenu.IsOpen = true;
    }

    private void CompareEffects(object sender, RoutedEventArgs args)
    {
        if (comparison != EffectPreview.None)
        {
            FinishComparison(Output);
            return;
        }
        if (CompareRoomItem.IsEnabled != CompareHeadphoneItem.IsEnabled)
        {
            StartComparison(CompareRoomItem.IsEnabled ? EffectPreview.WithoutRoom : EffectPreview.WithoutHeadphones);
            return;
        }
        CompareMenu.PlacementTarget = CompareToggle;
        CompareMenu.IsOpen = true;
    }

    private void CompareRoom(object sender, RoutedEventArgs args) => StartComparison(EffectPreview.WithoutRoom);
    private void CompareHeadphone(object sender, RoutedEventArgs args) => StartComparison(EffectPreview.WithoutHeadphones);

    private void StartComparison(EffectPreview preview)
    {
        if (Output is not { } output || !effectReady || activeSettings is not { } active || outdated)
            return;
        Equalizer.Flush();
        var settings = profiles[output.Id];
        if (!Matches(settings, active) || preview == EffectPreview.WithoutRoom && !settings.Spatial ||
            preview == EffectPreview.WithoutHeadphones && settings.HeadphoneCorrection is null)
            return;
        comparison = preview;
        QueueEdit(output, settings, immediate: true, force: true);
    }

    private void FinishComparison(AudioEndpoint? output)
    {
        if (output is null || comparison == EffectPreview.None)
            return;
        comparison = EffectPreview.None;
        if (pending.TryGetValue(output.Id, out var edit) && edit.Settings is not null)
            pending[output.Id] = edit with { Preview = EffectPreview.None };
        else
            pending[output.Id] = new(null);
        applyTimer.Start();
        if (Output?.Id == output.Id)
            UpdateDirectControls();
    }

    private HeadphoneCorrection? AppliedCorrection() => effectReady &&
        activePreview != EffectPreview.WithoutHeadphones ? activeSettings?.HeadphoneCorrection : null;

    private void QueueEdit(AudioEndpoint output, DirectEffectSettings settings, bool immediate = false, bool force = false)
    {
        profiles[output.Id] = settings;
        var applied = readback.GetValueOrDefault(output.Id);
        if ((Output?.Id != output.Id || effectReady && !outdated) && applied is { } prior)
        {
            var preview = output.Id == editorEndpoint?.Id ? comparison : EffectPreview.None;
            if (preview == EffectPreview.WithoutRoom && !settings.Spatial ||
                preview == EffectPreview.WithoutHeadphones && settings.HeadphoneCorrection is null)
                preview = EffectPreview.None;
            if (!force && !writing && prior.Preview == preview && Matches(settings, prior.Settings))
                pending.Remove(output.Id);
            else
                pending[output.Id] = new(settings, preview);
            applyErrors.Remove(output.Id);
        }
        if (pending.Count != 0)
        {
            if (immediate && !writing && !effectBusy)
                ApplyPending(null, EventArgs.Empty);
            else if (!applyTimer.IsEnabled)
                applyTimer.Start();
        }
        UpdateDirectControls();
    }

    private static bool Matches(DirectEffectSettings candidate, DirectEffectSettings active) =>
        (candidate with { Bands = null, QuickBands = null, HeadphoneCorrection = null }) ==
        (active with { Bands = null, QuickBands = null, HeadphoneCorrection = null }) &&
        (candidate.Bands ?? []).SequenceEqual(active.Bands ?? []) &&
        (candidate.QuickBands ?? []).SequenceEqual(active.QuickBands ?? []) &&
        SameCorrection(candidate.HeadphoneCorrection, active.HeadphoneCorrection);

    private static bool SameCorrection(HeadphoneCorrection? a, HeadphoneCorrection? b) =>
        a is null ? b is null : b is not null && a.Id == b.Id && a.Revision == b.Revision &&
            a.PreampDb == b.PreampDb && a.Bands.SequenceEqual(b.Bands);

    private void UpdateLabels()
    {
        DepthLabel.Content = $"Глубина · {(int)DepthSlider.Value}%";
        bool room = (ModeBox.SelectedItem as ModeChoice)?.Value == SpatialMode.Room;
        DepthPanel.Visibility = room ? Visibility.Visible : Visibility.Collapsed;
        RoomKindBox.Visibility = DepthPanel.Visibility;
        UpdateUndo();
    }

    private async void ApplyPending(object? sender, EventArgs args)
    {
        applyTimer.Stop();
        if (pending.Count == 0 || writing || effectBusy)
            return;
        var work = pending.ToArray();
        pending.Clear();
        writing = true;
        UpdateDirectControls();
        var results = await Task.Run(() => work.Select(job => ApplyEdit(job.Key, job.Value)).ToArray());
        writing = false;
        foreach (var result in results)
        {
            readback[result.Id] = result.Applied;
            if (result.Error is { } error && !pending.ContainsKey(result.Id))
            {
                applyErrors[result.Id] = error;
                if (Output?.Id == result.Id)
                    comparison = result.Applied?.Preview ?? EffectPreview.None;
            }
            else
                applyErrors.Remove(result.Id);
        }
        UpdateDirectControls();
        if (pending.Count != 0)
            applyTimer.Start();
        else if (closeAfterWrites)
            Close();
    }

    private static EditResult ApplyEdit(string id, EffectEdit edit)
    {
        string? error = null;
        (DirectEffectSettings Settings, EffectPreview Preview)? state = null;
        try
        {
            if (edit.Settings is null)
                DirectWindowsEffect.RestorePreview(id);
            else if (!DirectWindowsEffect.Apply(id, edit.Settings,
                compareWithoutCorrection: edit.Preview == EffectPreview.WithoutHeadphones,
                compareWithoutRoom: edit.Preview == EffectPreview.WithoutRoom, requireEnabled: true))
                error = "Обработка была отключена. Настройки остались в черновике.";
        }
        catch (Exception failure)
        {
            error = $"Не удалось применить изменения. {failure.Message}";
        }
        try { state = DirectWindowsEffect.ReadApplied(id); }
        catch (Exception failure)
        {
            error ??= $"Не удалось проверить сохранённый профиль. {failure.Message}";
        }
        if (error is null && edit.Settings is { } desired && (state is null ||
            !Matches(desired, state.Value.Settings) || state.Value.Preview != edit.Preview))
            error = "Windows не подтвердила запись профиля.";
        return new(id, state, error);
    }

    private void RefreshApplied(bool render = true)
    {
        var output = Output;
        installed = DirectWindowsEffect.InstallDirectory() is not null;
        var attachment = output is null ? null : DirectEffectProbe.ReadAttachment(output.Id);
        equalizerAttached = attachment?.EqualizerAttached;
        enhancementsDisabled = attachment?.EnhancementsDisabled;
        effectReady = attachment is { EqualizerPostMixAttached: true, EnhancementsDisabled: not true };
        outdated = output is not null && DirectWindowsEffect.IsOutdated(output.Id);
        if (output is not null)
            readback[output.Id] = DirectWindowsEffect.ReadApplied(output.Id);
        if (output is not null && activePreview != EffectPreview.None && comparison == EffectPreview.None &&
            !writing && !pending.ContainsKey(output.Id))
        {
            pending[output.Id] = new(null);
            applyTimer.Start();
        }
        if (render)
            UpdateDirectControls();
    }

    private void UpdateDirectControls()
    {
        var output = Output;
        var draft = output is null ? null : profiles.GetValueOrDefault(output.Id);
        var active = activeSettings;
        var error = output is null ? null : applyErrors.GetValueOrDefault(output.Id);
        bool draftDiffers = draft is not null && active is not null && !Matches(draft, active);
        bool editWaiting = output is not null && (pending.ContainsKey(output.Id) || writing && draft is not null &&
            (active is null || draftDiffers || activePreview != comparison));
        bool canEdit = !effectBusy && output is not null;
        bool hasHeadphones = HasStereoHeadphones(output);
        bool enabled = active is not null && effectReady;
        ProcessingToggle.IsChecked = enabled;
        ProcessingToggle.IsEnabled = canEdit && !writing && effectReady;
        DirectAttachButton.Visibility = installed && output is not null && !effectReady && enhancementsDisabled != true
            ? Visibility.Visible : Visibility.Collapsed;
        DirectInstallButton.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
        DirectInstallButton.IsEnabled = !effectBusy && !writing;
        DirectAttachButton.IsEnabled = !effectBusy;
        EnableWindowsEffectsButton.Visibility = enhancementsDisabled == true ? Visibility.Visible : Visibility.Collapsed;
        WindowsOutputButton.IsEnabled = output is not null;
        EffectsPanel.IsEnabled = canEdit;
        ImportSettingsItem.IsEnabled = canEdit && !startupReadFailed;
        ExportSettingsItem.IsEnabled = canEdit;
        ImportRewItem.IsEnabled = canEdit;
        HeadphoneProfileButton.IsEnabled = canEdit && hasHeadphones;
        ModeBox.IsEnabled = hasHeadphones;
        UpdateOutputPicker();
        UpdateHeader();
        UpdateHeadphoneState(output, hasHeadphones, enabled, editWaiting);
        Equalizer.SetAppliedCorrection(AppliedCorrection());

        CompareRoomItem.IsEnabled = enabled && !outdated && active?.Spatial == true;
        CompareHeadphoneItem.IsEnabled = enabled && !outdated && active?.HeadphoneCorrection is not null;
        CompareToggle.IsEnabled = comparison != EffectPreview.None || (!editWaiting &&
            draft is not null && active is not null && !draftDiffers &&
            (CompareRoomItem.IsEnabled || CompareHeadphoneItem.IsEnabled));
        CompareToggle.Content = comparison != EffectPreview.None ? "Вернуть обработку" : "Сравнить";
        bool needsApply = enabled && !editWaiting && error is null && !outdated && draftDiffers;
        CompareToggle.ToolTip = needsApply && !CompareToggle.IsEnabled ? "Сначала примените изменения" : null;
        RetryEffectButton.Visibility = enabled && !editWaiting && (error is not null || outdated || draftDiffers)
            ? Visibility.Visible : Visibility.Collapsed;
        RetryEffectButton.Content = error is not null ? "Повторить" : outdated ? "Обновить профиль" : "Применить изменения";

        DirectStateText.Text = output is null ? (preferredOutputId is null ? "Нет активного выхода" : "Выбранный выход недоступен")
            : !installed ? "Установите компонент обработки"
            : enhancementsDisabled == true ? "Улучшения звука отключены Windows"
            : !effectReady ? "Выход требует подключения"
            : error ?? (editWaiting ? "Применяю изменения…"
            : outdated ? "Доступно обновление профиля"
            : needsApply ? "Есть неприменённые изменения"
            : activePreview == EffectPreview.WithoutRoom ? "Сравнение · комната в обходе"
            : activePreview == EffectPreview.WithoutHeadphones ? "Сравнение · коррекция в обходе"
            : enabled ? "Применено к выходу" : "Обработка выключена");
        DirectHelp.Text = !effectReady && enhancementsDisabled != true && equalizerAttached == true
            ? "Подключите Equalizer APO после микширования."
            : "";
        CompareStatus.Text = activePreview switch
        {
            EffectPreview.WithoutRoom => "Для выравнивания громкости использован расчётный уровень комнаты.",
            EffectPreview.WithoutHeadphones => "Для выравнивания громкости использован расчётный уровень коррекции.",
            _ => ""
        };
    }

    private void UpdateHeadphoneState(AudioEndpoint? output, bool headphones, bool enabled, bool waiting)
    {
        var profile = output is null ? null : headphoneProfiles.GetValueOrDefault(output.Id);
        var wanted = output is null ? null : profiles.GetValueOrDefault(output.Id)?.HeadphoneCorrection;
        var actual = AppliedCorrection();
        string suffix = "";
        if (profile?.LeftSlider is int left && profile.RightSlider is int right)
            suffix = $" · {left}/{right}";
        HeadphoneProfileButton.Content = profile is null ? "Профиль наушников…" : profile.Model + suffix;
        HeadphoneProfileDetail.Text = !headphones ? "" : activePreview == EffectPreview.WithoutHeadphones ? "Коррекция в обходе"
            : waiting && !SameCorrection(actual, wanted) ? "Применяю коррекцию…"
            : actual is not null ? "Коррекция включена"
            : wanted is not null ? enabled ? "Коррекция ещё не применена" : "Коррекция сохранена"
            : profile is not null ? "Коррекция выключена" : "";
        bool hasMatch = profile is not null && (profile.Correction is not null || HeadphonePresets.HasMatchingPreset(profile));
        CorrectionToggle.Visibility = headphones && hasMatch ? Visibility.Visible : Visibility.Collapsed;
        CorrectionToggle.Content = profile?.Correction is not null ? "Выключить коррекцию" : "Включить коррекцию";
    }

    private void UpdateOutputPicker()
    {
        OutputBox.IsEnabled = !effectBusy && !mediaBusy && player is null;
        if (!mediaBusy)
        {
            MovieButton.IsEnabled = Output is not null;
            MusicButton.IsEnabled = Output is not null;
        }
    }

    private void UpdateHeader()
    {
        StateLabel.Text = ExclusiveBox.IsChecked == true ? "Плеер · эксклюзивный WASAPI" : "Плеер запущен";
        StateLabel.Visibility = player is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void ToggleDirectEffect(object sender, RoutedEventArgs args)
    {
        if (Output is not { } output || writing)
            return;
        Equalizer.Flush();
        if (writing)
        {
            UpdateDirectControls();
            return;
        }
        pending.Remove(output.Id);
        comparison = EffectPreview.None;
        var settings = profiles[output.Id];
        if (activeSettings is not null)
            await ApplyEffectChange(output.Id, () => DirectWindowsEffect.DisableConfigured(output.Id));
        else
            await ApplyEffectChange(output.Id, () => DirectWindowsEffect.Apply(output.Id, settings));
    }

    private async void RetryEffect(object sender, RoutedEventArgs args)
    {
        if (Output is not { } output || writing || !effectReady)
            return;
        var settings = profiles[output.Id];
        if (outdated && MessageBox.Show(this, "После обновления старого профиля уровень может измениться.",
            "Обновление профиля", MessageBoxButton.OKCancel, MessageBoxImage.Information) != MessageBoxResult.OK)
            return;
        if (outdated)
            await ApplyEffectChange(output.Id, () => DirectWindowsEffect.Apply(output.Id, settings, requireEnabled: true));
        else
            QueueEdit(output, settings, immediate: true, force: true);
    }

    private async Task ApplyEffectChange(string endpointId, Action action)
    {
        effectBusy = true;
        UpdateDirectControls();
        try
        {
            await Task.Run(action);
            applyErrors.Remove(endpointId);
        }
        catch (Exception error)
        {
            applyErrors[endpointId] = $"Не удалось изменить системный профиль. {error.Message}";
        }
        finally
        {
            effectBusy = false;
            if (!closing)
            {
                RefreshApplied();
                if (pending.Count != 0)
                    applyTimer.Start();
            }
        }
    }

    private void AttachDirectEffect(object sender, RoutedEventArgs args)
    {
        try { DirectWindowsEffect.ChooseDevice(); }
        catch (Exception error) { StatusLine.Text = $"Не удалось открыть Device Selector. {error.Message}"; }
    }

    private async void InstallDirectEffect(object sender, RoutedEventArgs args)
    {
        if (effectBusy || MessageBox.Show(this,
            "Открыть сторонний установщик Equalizer APO? Он меняет параметры проверки подписей аудиоэффектов Windows и может перезапустить службу звука.",
            "Установить Equalizer APO", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;
        effectBusy = true;
        UpdateDirectControls();
        try
        {
            await EqualizerApoSetup.RunAsync(new Progress<string>(message => StatusLine.Text = message), lifetime.Token);
            StatusLine.Text = "Выберите выход в Device Selector.";
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223) { StatusLine.Text = "Запуск установщика отменён."; }
        catch (Exception error) { StatusLine.Text = $"Equalizer APO недоступен. {error.Message}"; }
        finally
        {
            effectBusy = false;
            if (!closing)
                RefreshApplied();
        }
    }

    private void Monitor(object? sender, EventArgs args)
    {
        if (player is { HasExited: true } exited)
        {
            MovieStatus.Text = exited.ExitCode == 0 ? "Воспроизведение завершилось."
                : $"Плеер завершился с кодом {exited.ExitCode}. Проверьте журнал.";
            exited.Dispose();
            player = null;
            ClosePlayerButton.IsEnabled = false;
            RemovePlayerTempFile();
            UpdateOutputPicker();
            UpdateHeader();
        }
        if (refreshPending)
            RefreshDevices();
        if (layoutRefreshPending && !layoutRefreshBusy && !effectBusy && pending.Count == 0)
        {
            if (BackgroundAudioMonitor.IsRunning)
                layoutRefreshPending = false;
            else
                RefreshLayouts();
        }
    }

    private async void RefreshLayouts()
    {
        layoutRefreshBusy = true;
        layoutRefreshPending = false;
        var outputs = OutputBox.Items.Cast<AudioEndpoint>().ToArray();
        try
        {
            await Task.Run(() =>
            {
                foreach (var output in outputs)
                    if (DirectEffectProbe.ReadAttachment(output.Id) is
                        { EqualizerPostMixAttached: true, EnhancementsDisabled: not true })
                        DirectWindowsEffect.RefreshChangedLayout(output.Id);
            });
        }
        catch (IOException error) when ((error.HResult & 0xFFFF) == 32)
        {
            layoutRefreshPending = true;
        }
        catch (Exception error) when (error is COMException or InvalidOperationException or
            UnauthorizedAccessException or IOException or InvalidDataException)
        {
            if (!closing)
                StatusLine.Text = $"Не удалось проверить раскладку системного профиля. {error.Message}";
        }
        finally
        {
            layoutRefreshBusy = false;
        }
    }

    private void RefreshDiagnostics(object sender, RoutedEventArgs args) => ShowDiagnostics();

    private async void ObserveBluetoothCodec(object sender, RoutedEventArgs args)
    {
        if (Output is not { } output || codecObservation is not null)
            return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        codecObservation = request;
        var generation = ++diagnosticsGeneration;
        CodecButton.IsEnabled = false;
        DiagnosticsText.Text = "Проверяю кодек Bluetooth. Запустите и остановите воспроизведение на выбранном выходе.";
        try
        {
            var report = await OutputDiagnostics.ObserveBluetoothCodecAsync(output.Id, request.Token);
            if (!closing && generation == diagnosticsGeneration)
                DiagnosticsText.Text = report;
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!closing && generation == diagnosticsGeneration)
                DiagnosticsText.Text = $"Не удалось проверить кодек. {error.Message}";
        }
        finally
        {
            codecObservation = null;
            CodecButton.IsEnabled = true;
        }
    }

    private void ShowHome(object sender, RoutedEventArgs args) => ShowSecondary(null);
    private void ShowPlayerPanel(object sender, RoutedEventArgs args) => ShowSecondary(PlayerPanel);
    private void ShowDiagnosticsPanel(object sender, RoutedEventArgs args) => ShowSecondary(DiagnosticsPanel);
    private void ShowSettingsPanel(object sender, RoutedEventArgs args) => ShowSecondary(SettingsPanel);

    private void BackClicked(object sender, RoutedEventArgs args) => GoBack();
    private void GoBack() => ShowSecondary(secondaryPage == PlayerPanel ? SettingsPanel : null);

    private void ShowSecondary(UIElement? panel)
    {
        if (secondaryPage == panel)
            return;
        var previous = secondaryPage;
        if (previous is null)
        {
            Equalizer.Flush();
            FinishComparison(Output);
        }
        if (previous == DiagnosticsPanel)
        {
            ++diagnosticsGeneration;
            codecObservation?.Cancel();
        }
        secondaryPage = panel;
        PlayerPanel.Visibility = panel == PlayerPanel ? Visibility.Visible : Visibility.Collapsed;
        DiagnosticsPanel.Visibility = panel == DiagnosticsPanel ? Visibility.Visible : Visibility.Collapsed;
        SettingsPanel.Visibility = panel == SettingsPanel ? Visibility.Visible : Visibility.Collapsed;
        EffectsPanel.Visibility = panel is null ? Visibility.Visible : Visibility.Collapsed;
        PageHeader.Visibility = panel is null ? Visibility.Collapsed : Visibility.Visible;
        BackLabel.Text = panel == PlayerPanel ? "Назад" : "На главную";
        PageTitle.Text = panel == SettingsPanel ? "Устройство" : panel == DiagnosticsPanel ? "Диагностика" : "Файловый плеер";
        HomeItem.IsChecked = panel is null;
        SettingsItem.IsChecked = panel == SettingsPanel;
        DiagnosticsItem.IsChecked = panel == DiagnosticsPanel;
        if (panel == DiagnosticsPanel)
            ShowDiagnostics();
        var focus = panel is null ? MoreActions : panel == SettingsPanel && previous == PlayerPanel ? PlayerLink : BackButton;
        Dispatcher.InvokeAsync(() =>
        {
            if (secondaryPage == panel && IsActive && focus.IsVisible)
                focus.Focus();
        }, DispatcherPriority.Input);
    }

    private async void ShowDiagnostics()
    {
        int generation = ++diagnosticsGeneration;
        DiagnosticsText.Text = "Читаю форматы и эффекты Windows…";
        try
        {
            string report = Output is { } output ? await OutputDiagnostics.GetReportAsync(output.Id)
                : "Нет выбранного устройства.";
            if (!closing && generation == diagnosticsGeneration)
                DiagnosticsText.Text = report;
        }
        catch (Exception error)
        {
            if (!closing && generation == diagnosticsGeneration)
                DiagnosticsText.Text = $"Не удалось прочитать отчёт. {error.Message}";
        }
    }

    private async void ReadWindowsEffects()
    {
        int generation = ++windowsEffectsGeneration;
        windowsEffects?.Dispose();
        windowsEffects = null;
        if (Output is not { } output)
        {
            SpatialStateText.Text = "";
            return;
        }
        SpatialStateText.Text = "Проверяю пространственный звук Windows…";
        try
        {
            var report = await OutputDiagnostics.GetWindowsEffectsAsync(output.Id,
                () => Dispatcher.BeginInvoke(() =>
                {
                    if (!closing && generation == windowsEffectsGeneration)
                        ReadWindowsEffects();
                }));
            if (!closing && generation == windowsEffectsGeneration)
            {
                windowsEffects = report;
                SpatialStateText.Text = report.SpatialSummary;
            }
            else
                report.Dispose();
        }
        catch (Exception)
        {
            if (!closing && generation == windowsEffectsGeneration)
                SpatialStateText.Text = "Формат пространственного звука Windows неизвестен.";
        }
    }

    private void OpenWindowsOutput(object sender, RoutedEventArgs args)
    {
        if (Output is { } output)
            OpenAddress($"ms-settings:sound-properties?endpointId={Uri.EscapeDataString(output.Id)}");
    }

    private void OpenWindowsBluetooth(object sender, RoutedEventArgs args) =>
        OpenAddress("https://learn.microsoft.com/en-us/windows-hardware/drivers/bluetooth/bluetooth-classic-audio");

    private void OpenBlueCaster(object sender, RoutedEventArgs args) =>
        OpenAddress("https://github.com/SeiyaFunaokaJP/BlueCaster");

    private void OpenAddress(string address)
    {
        try { using var process = Process.Start(new ProcessStartInfo(address) { UseShellExecute = true }); }
        catch (Win32Exception error) { StatusLine.Text = $"Windows не открыла ссылку. {error.Message}"; }
    }

    private async void PreparePlayer(object sender, RoutedEventArgs args) => await EnsurePlayer();

    private async Task<bool> EnsurePlayer()
    {
        if (mediaReady)
            return true;
        bool allowDownload = !MoviePlayer.IsInstalled;
        if (allowDownload && MessageBox.Show(this, ProAtmos.Localization.UiLanguage.Text("Tools.Player.SetupPrompt"),
                ProAtmos.Localization.UiLanguage.Text("Tools.Player.SetupTitle"), MessageBoxButton.OKCancel,
                MessageBoxImage.Question, MessageBoxResult.Cancel) != MessageBoxResult.OK)
            return false;
        SetMediaButtons(false);
        MovieStatus.Text = "Проверяются компоненты плеера…";
        try
        {
            await MoviePlayer.EnsureInstalledAsync(new Progress<string>(message => MovieStatus.Text = message), lifetime.Token, allowDownload);
            mediaReady = true;
            MovieStatus.Text = "Плеер готов.";
            return true;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception exception)
        {
            MovieStatus.Text = $"Плеер недоступен. {exception.Message}";
            return false;
        }
        finally
        {
            if (!lifetime.IsCancellationRequested)
                SetMediaButtons(true);
        }
    }

    private void SetMediaButtons(bool enabled)
    {
        mediaBusy = !enabled;
        InstallButton.IsEnabled = enabled;
        MovieButton.IsEnabled = enabled && Output is not null;
        MusicButton.IsEnabled = enabled && Output is not null;
        UpdateOutputPicker();
    }

    private async void OpenMovie(object sender, RoutedEventArgs args) => await OpenFile(spatial: true);
    private async void OpenMusic(object sender, RoutedEventArgs args) => await OpenFile(spatial: false);

    private async Task OpenFile(bool spatial)
    {
        if (Output is not { } output)
            return;
        var dialog = new OpenFileDialog
        {
            Title = spatial ? "Открыть файл с пространственным звуком" : "Открыть музыкальный файл",
            Filter = "Видео и аудио|*.mkv;*.mp4;*.m4v;*.mov;*.webm;*.wav;*.flac;*.mp3;*.m4a;*.ogg;*.opus;*.aac;*.eac3;*.ac3;*.thd;*.mlp;*.iamf|Все файлы|*.*"
        };
        if (dialog.ShowDialog(this) != true || !await EnsurePlayer())
            return;
        SetMediaButtons(false);
        try
        {
            StopPlayer();
            PlayerLog.Clear();
            var generation = ++playerGeneration;
            var file = dialog.FileName;
            bool speakers = IsSpeakerOutput(output);
            bool wave = Path.GetExtension(file).Equals(".wav", StringComparison.OrdinalIgnoreCase);
            bool renderPcm = !speakers && spatial && wave && IsMultichannelWave(file);
            if (renderPcm)
            {
                var rendered = Path.Combine(Path.GetTempPath(), $"proatmos-{Guid.NewGuid():N}.wav");
                MovieStatus.Text = "Многоканальный WAV преобразуется в бинауральное стерео…";
                playerTempFile = rendered;
                await Task.Run(() =>
                {
                    OfflineRender.Run(file, rendered, lifetime.Token);
                    if (lifetime.IsCancellationRequested)
                        File.Delete(rendered);
                }, lifetime.Token);
                lifetime.Token.ThrowIfCancellationRequested();
                file = rendered;
                AppendPlayerLog(generation, "Вход · многоканальный WAV · бинауральный рендер Pro-Atmos");
            }
            var exclusive = ExclusiveBox.IsChecked == true;
            var id = MoviePlayer.WasapiDeviceId(output.Id);
            var mode = speakers ? (spatial && !wave ? MovieMode.Speakers : MovieMode.SpeakerDirect)
                : spatial && !renderPcm ? MovieMode.Spatial : MovieMode.Bypass;
            player = MoviePlayer.Play(file, id, exclusive,
                line => Dispatcher.BeginInvoke(() => AppendPlayerLog(generation, line)),
                mode, speakerChannels: output.Channels, speakerMask: output.ChannelMask);
            MovieStatus.Text = $"{Path.GetFileName(dialog.FileName)} · {output.Name}";
            if (!speakers && spatial && !exclusive)
            {
                if (activeSettings is { } system && (system.Spatial || system.Crossfeed))
                    MovieStatus.Text += " · Пространственный профиль Pro-Atmos также сохранён в системе.";
                if (windowsEffects?.SpatialActive == true)
                    MovieStatus.Text += " · Пространственный формат Windows активен.";
            }
            ClosePlayerButton.IsEnabled = true;
            UpdateOutputPicker();
            UpdateHeader();
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
        {
            RemovePlayerTempFile();
        }
        catch (Exception exception)
        {
            RemovePlayerTempFile();
            MovieStatus.Text = $"Не удалось открыть файл. {exception.Message}";
        }
        finally
        {
            if (!lifetime.IsCancellationRequested)
                SetMediaButtons(true);
        }
    }

    private static bool IsMultichannelWave(string path)
    {
        using var source = new WaveFileReader(path);
        return source.WaveFormat.Channels > 2;
    }

    private void AppendPlayerLog(int generation, string line)
    {
        if (generation != playerGeneration)
            return;
        if (PlayerLog.Text.Length > 16000)
            PlayerLog.Text = PlayerLog.Text[^8000..];
        PlayerLog.AppendText(line + Environment.NewLine);
        PlayerLog.ScrollToEnd();
    }

    private void ClosePlayer(object sender, RoutedEventArgs args)
    {
        StopPlayer();
        MovieStatus.Text = "Плеер закрыт.";
        UpdateOutputPicker();
        UpdateHeader();
    }

    private void StopPlayer()
    {
        var old = player;
        player = null;
        ClosePlayerButton.IsEnabled = false;
        if (old is null)
        {
            RemovePlayerTempFile();
            return;
        }
        using (old)
        {
            try
            {
                if (!old.HasExited && (!old.CloseMainWindow() || !old.WaitForExit(600)))
                {
                    old.Kill(entireProcessTree: true);
                    old.WaitForExit(1500);
                }
            }
            catch (InvalidOperationException) when (old.HasExited)
            {
            }
        }
        RemovePlayerTempFile();
    }

    private void RemovePlayerTempFile()
    {
        var path = playerTempFile;
        playerTempFile = null;
        if (path is not null)
        {
            try { File.Delete(path); }
            catch (IOException error) { MovieStatus.Text = $"Не удалось удалить временный WAV. {error.Message}"; }
            catch (UnauthorizedAccessException error) { MovieStatus.Text = $"Не удалось удалить временный WAV. {error.Message}"; }
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        Equalizer.Flush();
        FinishComparison(Output);
        if (effectBusy)
        {
            e.Cancel = true;
            StatusLine.Text = "Дождитесь завершения настройки аудиовыхода.";
            return;
        }
        if (writing || pending.Count != 0)
        {
            closeAfterWrites = true;
            e.Cancel = true;
            if (!writing)
                ApplyPending(null, EventArgs.Empty);
            return;
        }
        closing = true;
        try
        {
            lifetime.Cancel();
            monitor.Stop();
            applyTimer.Stop();
            watcher?.Dispose();
            windowsEffects?.Dispose();
            StopPlayer();
            if (!startupReadFailed)
                SavePreferences();
        }
        catch (Exception error)
        {
            MessageBox.Show(this, error.Message, "Завершение Pro-Atmos", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            base.OnClosing(e);
        }
    }

    private void SavePreferences()
    {
        if (startupReadFailed)
            throw new InvalidDataException("Сначала восстановите читаемость сохранённых настроек.");
        var drafts = profiles
            .Where(item => readback.TryGetValue(item.Key, out var state)
                ? state is not null && !Matches(item.Value, state.Value.Settings)
                : saved.DraftOutputs?.Contains(item.Key, StringComparer.Ordinal) == true)
            .Select(item => item.Key).ToArray();
        new Preferences(Output: preferredOutputId, ExclusivePlayback: ExclusiveBox.IsChecked == true,
            EffectProfiles: profiles, DeviceProfiles: saved.DeviceProfiles, SpeakerOutputs: speakerOutputs,
            HeadphoneProfiles: headphoneProfiles, DraftOutputs: drafts.Length > 0 ? drafts : null).Save();
    }
}
