using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ProAtmos.Core;
using ProAtmos.Direct;
using ProAtmos.Dsp;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Desktop;

internal sealed partial class StudioWindow : Window
{
    private sealed record OutputRow(OutputDevice Device, string? Disambiguator = null, bool IsSaved = false)
    {
        public override string ToString() => (IsSaved ? Text("Studio.SavedOutput") : Device.Name) +
            (Disambiguator is null ? "" : $" · {Disambiguator}") +
            (!Device.IsAvailable ? $" · {Text("Studio.DisconnectedSuffix")}" :
                Device.IsDefault ? $" · {Text("Studio.DefaultSuffix")}" : "");
    }

    private sealed record Edit(DirectEffectSettings Effects, HeadphoneProfile? Headphones, bool Speakers);

    private readonly IAudioPlatform platform;
    private readonly CancellationTokenSource lifetime = new();
    private readonly SemaphoreSlim operations = new(1, 1);
    private readonly Stack<Edit> history = new();
    private readonly DispatcherTimer settling = new() { Interval = TimeSpan.FromMilliseconds(240) };
    private readonly DispatcherTimer hotplug = new() { Interval = TimeSpan.FromMilliseconds(280) };
    private readonly Dictionary<string, DirectEffectSettings> profiles;
    private readonly Dictionary<string, HeadphoneProfile?> headphones;
    private readonly Dictionary<string, bool> speakers;
    private readonly HashSet<string> drafts;
    private readonly HashSet<string> pendingEdits = new(StringComparer.Ordinal);
    private string? disabling;
    private Preferences saved;
    private readonly Action<Preferences> persist;
    private OutputDevice? output;
    private EffectStatus? status;
    private string? comparisonOutput;
    private ComparisonMode comparison;
    private ComparisonMode CurrentComparison => output?.Id == comparisonOutput ? comparison : ComparisonMode.None;
    private string? preferred;
    private Guid? installerOutput;
    private int refreshVersion;
    private int statusVersion;
    private int revision;
    private Avalonia.Input.IPointer? gesturePointer;
    private bool editingGesture;
    private bool ready;
    private bool rendering;
    private bool busy;
    private bool refreshPending;
    private bool closing;
    private bool canClose;
    private bool prefsWritable = true;
    private bool preferencesDirty;
    private string? notice;
    private (string Key, string Detail)? persistenceError;
    private string? selectionNotice;

    private DirectEffectSettings Effects => output is null ? new(Spatial: false) : profiles[output.Id];
    private bool IsHeadphoneRoute => output is { Channels: 2, ChannelMask: 0 or 3 } target &&
        !speakers.GetValueOrDefault(target.Id);

    private DirectEffectSettings AudioSettings(DirectEffectSettings settings) => IsHeadphoneRoute
        ? settings
        : settings with { Spatial = false, Crossfeed = false, HeadphoneCorrection = null, HeadphoneBassDb = 0 };

    public StudioWindow() : this(CreatePlatform(), null, preferences => preferences.Save(), VariantStore.DefaultPath) { }

    internal StudioWindow(IAudioPlatform platform, Preferences? initial, Action<Preferences> save, string? variantsPath = null)
    {
        this.platform = platform;
        persist = save;
        InitializeComponent();
        try { saved = initial ?? Preferences.Load(); }
        catch (Exception error)
        {
            saved = new();
            prefsWritable = false;
            persistenceError = ("Studio.SettingsReadError", error.Message);
        }
        profiles = saved.EffectProfiles ?? [];
        headphones = saved.HeadphoneProfiles ?? [];
        speakers = saved.SpeakerOutputs ?? [];
        drafts = (saved.DraftOutputs ?? []).ToHashSet(StringComparer.Ordinal);
        preferred = saved.Output;
        SetupVariants(variantsPath);
        SetupEditor();
        SetupHome();
        ProcessButton.Click += async (_, _) => await ChangeProcessingAsync(disable: status?.Applied is not null);
        ApplyButton.Click += async (_, _) => await ChangeProcessingAsync(disable: false);
        SetupButton.Click += async (_, _) => await ConfigureOutputAsync();
        Outputs.SelectionChanged += async (_, _) =>
        {
            if (ready && !rendering && Outputs.SelectedItem is OutputRow row)
                await SelectAsync(row.Device, true);
        };
        settling.Tick += async (_, _) =>
        {
            settling.Stop();
            SaveChangedPreferences();
            if (!busy && !closing && status is { Available: true, Applied: not null } &&
                output is { IsAvailable: true } target && pendingEdits.Contains(target.Id))
                await ChangeProcessingAsync(disable: false);
        };
        hotplug.Tick += async (_, _) =>
        {
            hotplug.Stop();
            if (busy) refreshPending = true;
            else await RefreshAsync();
        };
        platform.OutputsChanged += OutputsChanged;
        Opened += async (_, _) => { ready = true; await RefreshAsync(); };
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            ready = false;
            platform.OutputsChanged -= OutputsChanged;
            lifetime.Cancel();
            hotplug.Stop();
            settling.Stop();
            StopSpectrum();
            platform.Dispose();
            lifetime.Dispose();
        };
        AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                gesturePointer = e.Pointer;
                editingGesture = false;
            }
        }, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (e.Pointer == gesturePointer) { gesturePointer = null; editingGesture = false; }
        }, RoutingStrategies.Bubble, handledEventsToo: true);
        KeyDown += StudioKeyDown;
        PaintEditor();
        PaintState();
    }

    private static IAudioPlatform CreatePlatform()
    {
#if WINDOWS
        return new WindowsAudioPlatform();
#else
        return new ProAtmos.Platform.Linux.LinuxAudioPlatform();
#endif
    }

    internal void ActivateFrom(string[] args)
    {
        if (args is ["--output-guid", var text] && Guid.TryParse(text, out var guid))
        {
            installerOutput = guid;
            if (ready) OutputsChanged();
        }
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        if (IsVisible) Activate();
    }

    private void OutputsChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!ready || closing) return;
        hotplug.Stop();
        hotplug.Start();
    });

    private async void RefreshOutputs(object? sender, RoutedEventArgs args) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        if (closing) return;
        int generation = ++refreshVersion;
        try
        {
            var outputs = await platform.GetOutputsAsync(lifetime.Token);
            if (generation != refreshVersion || closing) return;
            if (busy) { refreshPending = true; return; }
            var rows = outputs.ToList();
            bool installerSelection = false;
            if (installerOutput is Guid requested)
            {
                var matching = rows.Where(device => device.PersistentGuid == requested).Take(2).ToArray();
                if (matching.Length == 1)
                {
                    preferred = matching[0].Id;
                    installerOutput = null;
                    installerSelection = true;
                }
                selectionNotice = matching.Length == 1 ? null : Text("Studio.InstallerOutputUnavailable");
            }
            string? missing = null;
            if (preferred is not null && rows.All(device => device.Id != preferred))
            {
                string? name = output?.Id == preferred && Outputs.SelectedItem is OutputRow { IsSaved: false }
                    ? output.Name : null;
                missing = name is null ? preferred : null;
                rows.Add(new(preferred, name ?? Text("Studio.SavedOutput"), 0, 0, 0, IsAvailable: false));
            }
            var next = installerOutput.HasValue ? null : preferred is null ? rows.FirstOrDefault(device => device.IsDefault && device.IsAvailable)
                ?? rows.FirstOrDefault(device => device.IsAvailable) ?? rows.FirstOrDefault()
                : rows.FirstOrDefault(device => device.Id == preferred);
            rendering = true;
            try
            {
                var repeated = rows.GroupBy(device => device.Name, StringComparer.CurrentCultureIgnoreCase)
                    .Where(group => group.Count() > 1).SelectMany(group => group)
                    .ToDictionary(device => device.Id, device => Convert.ToHexString(
                        System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(device.Id)))[..6], StringComparer.Ordinal);
                var items = rows.Select(device => new OutputRow(device, repeated.GetValueOrDefault(device.Id),
                    device.Id == missing)).ToArray();
                if (Outputs.ItemsSource is not OutputRow[] previous || !previous.SequenceEqual(items))
                    Outputs.ItemsSource = items;
                var displayed = (OutputRow[])Outputs.ItemsSource!;
                Outputs.SelectedItem = displayed.FirstOrDefault(item => item.Device.Id == next?.Id);
            }
            finally { rendering = false; }
            await SelectAsync(next, installerSelection);
        }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception error)
        {
            if (generation == refreshVersion && !closing)
            {
                status = null;
                notice = Text("Studio.OutputRefreshError", error.Message);
                PaintState();
            }
        }
    }

    private async Task SelectAsync(OutputDevice? next, bool persistSelection)
    {
        var old = output;
        bool switched = old?.Id != next?.Id;
        bool routeChanged = next?.IsAvailable != true || old?.SampleRate != next.SampleRate ||
            old?.Channels != next.Channels || old?.ChannelMask != next.ChannelMask;
        if (!switched && routeChanged)
        {
            StopSpectrum();
            if (old is not null && pendingEdits.Remove(old.Id))
            {
                settling.Stop();
                SaveChangedPreferences();
            }
        }
        if (switched)
        {
            if (settling.IsEnabled || old is not null && pendingEdits.Contains(old.Id))
            {
                settling.Stop();
                SaveChangedPreferences();
                if (old is { IsAvailable: true } && status?.Applied is not null && pendingEdits.Contains(old.Id) && !busy)
                    await ChangeProcessingAsync(disable: false);
            }
            ++revision;
            settling.Stop();
            history.Clear();
            selectedBand = 0;
            selectedChannel = EqChannel.All;
            notice = null;
            status = null;
            StopSpectrum();
        }
        output = next;
        if (next is not null && !profiles.ContainsKey(next.Id))
        {
            profiles[next.Id] = saved.DeviceProfiles?.GetValueOrDefault(next.Id) is { } legacy ?
                new(legacy.Mode is RenderMode.Game or RenderMode.MusicSpeakers, legacy.GainDb,
                    legacy.BassDb, legacy.MidDb, legacy.TrebleDb, legacy.Mode == RenderMode.MusicCrossfeed) :
                new(Spatial: false);
        }
        if (next is not null) LoadOutputVariants(next);
        if (persistSelection)
        {
            installerOutput = null;
            preferred = next?.Id;
            selectionNotice = null;
            preferencesDirty = true;
            SaveChangedPreferences();
        }
        int generation = ++statusVersion;
        ToolTip.SetTip(Outputs, next?.Name);
        if (switched || next?.IsAvailable != true || old != next) PaintEditor();
        PaintState();
        if ((switched || routeChanged) && comparisonOutput is not null)
            await EndComparisonAsync();
        if (next?.IsAvailable != true)
        {
            status = null;
            PaintState();
            return;
        }
        try
        {
            var observed = await platform.GetStatusAsync(next.Id, lifetime.Token);
            if (generation != statusVersion || closing || output?.Id != next.Id) return;
            status = observed;
            if (!observed.Available || observed.Applied is null) pendingEdits.Remove(next.Id);
            bool appliedChanged = observed.Applied is { } applied && !drafts.Contains(next.Id) &&
                !SameSettings(AudioSettings(profiles[next.Id]), applied);
            if (appliedChanged && IsHeadphoneRoute && !switched &&
                (old?.Channels != next.Channels || old?.ChannelMask != next.ChannelMask || old?.IsAvailable != true) &&
                profiles[next.Id] is { } stored && (stored.HasHeadphoneTuning || stored.Spatial || stored.Crossfeed) &&
                observed.Applied is { Spatial: false, Crossfeed: false, HasHeadphoneTuning: false })
            {
                appliedChanged = false;
                drafts.Add(next.Id);
                preferencesDirty = true;
            }
            if (appliedChanged)
                profiles[next.Id] = IsHeadphoneRoute ? observed.Applied! : observed.Applied! with
                {
                    Spatial = profiles[next.Id].Spatial,
                    Crossfeed = profiles[next.Id].Crossfeed,
                    HeadphoneCorrection = profiles[next.Id].HeadphoneCorrection,
                    HeadphoneBassDb = profiles[next.Id].HeadphoneBassDb
                };
            if (appliedChanged) ObserveVariantAudio(next.Id);
            if (appliedChanged) PaintEditor();
            PaintState();
            UpdateSpectrum();
        }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception error)
        {
            if (generation != statusVersion || closing) return;
            pendingEdits.Remove(next.Id);
            status = new(false, null, error.Message);
            PaintState();
        }
    }

    private async Task ChangeProcessingAsync(bool disable, bool finalWrite = false)
    {
        if (busy || (closing && !finalWrite) || output is not { IsAvailable: true } device || status?.Available != true) return;
        settling.Stop();
        SaveChangedPreferences();
        pendingEdits.Remove(device.Id);
        disabling = disable ? device.Id : null;
        int submitted = revision;
        var effects = AudioSettings(Effects);
        ++statusVersion;
        busy = true;
        notice = Text(disable ? "Studio.Disabling" : "Studio.Applying");
        PaintState();
        await operations.WaitAsync();
        try
        {
            await RestoreComparisonCoreAsync();
            await platform.ApplyAsync(device.Id, disable ? null : effects, lifetime.Token);
            var observed = await platform.GetStatusAsync(device.Id, lifetime.Token);
            bool matches = observed.Available && (disable ? observed.Applied is null : observed.Applied is not null &&
                SameSettings(observed.Applied, effects));
            if (matches && submitted == revision && !disable) drafts.Remove(device.Id);
            if (matches && !disable && submitted != revision && output?.Id == device.Id)
                pendingEdits.Add(device.Id);
            if (output?.Id == device.Id)
            {
                status = observed;
                notice = matches ? null : Text("Studio.Unconfirmed");
            }
            preferencesDirty = true;
            SaveChangedPreferences();
        }
        catch (Exception error)
        {
            if (output?.Id == device.Id)
            {
                notice = Text("Studio.ApplyError", error.Message);
                try { status = await platform.GetStatusAsync(device.Id, lifetime.Token); }
                catch { status = null; }
            }
        }
        finally
        {
            operations.Release();
            disabling = null;
            FinishOperation();
        }
    }

    private void FinishOperation()
    {
        busy = false;
        if (!closing && output is { IsAvailable: true } target && pendingEdits.Contains(target.Id) &&
            status is { Available: true, Applied: not null }) Schedule();
        PaintState();
        if (refreshPending && !closing)
        {
            refreshPending = false;
            OutputsChanged();
        }
    }

    private static bool SameSettings(DirectEffectSettings left, DirectEffectSettings right) =>
        ReferenceEquals(left, right) || JsonSerializer.Serialize(left) == JsonSerializer.Serialize(right);

    private async Task ConfigureOutputAsync()
    {
#if WINDOWS
        if (platform is not WindowsAudioPlatform windows || output is not { IsAvailable: true } device || busy) return;
        if (!await ConfirmAsync(Text("Studio.Configure"), Text("Studio.ConfigureConfirm", device.Name), Text("Studio.Connect")))
            return;
        busy = true;
        PaintState();
        await operations.WaitAsync();
        try
        {
            bool restart = await windows.ConfigureAsync(device.Id, new Progress<string>(message => { notice = message; PaintState(); }), lifetime.Token);
            notice = Text(restart ? "Studio.ConfigureRestart" : "Studio.Configured");
        }
        catch (Exception error) { notice = error.Message; }
        finally { operations.Release(); FinishOperation(); }
        await RefreshAsync();
#else
        await OutputTools.ShowAsync(this, platform, output);
#endif
    }

    private async Task CompareAsync(ComparisonMode mode)
    {
        if (busy || output is not { } target || platform is not IAudioComparison preview || closing) return;
        busy = true;
        PaintState();
        await operations.WaitAsync();
        try
        {
            if (comparisonOutput is not null)
                await RestoreComparisonCoreAsync();
            if (mode != ComparisonMode.None)
            {
                if (output?.Id != target.Id || closing) return;
                await preview.CompareAsync(target.Id, mode, lifetime.Token);
                comparison = mode;
                comparisonOutput = target.Id;
            }
            notice = null;
            PaintEditor();
        }
        catch (Exception error) { notice = error.Message; }
        finally { operations.Release(); FinishOperation(); }
    }

    private async Task RestoreComparisonCoreAsync()
    {
        if (comparisonOutput is not { } id || platform is not IAudioComparison preview) return;
        await preview.CompareAsync(id, ComparisonMode.None);
        comparisonOutput = null;
        comparison = ComparisonMode.None;
        if (!closing) PaintEditor();
    }

    private async Task EndComparisonAsync()
    {
        await operations.WaitAsync();
        try { await RestoreComparisonCoreAsync(); }
        catch (Exception error) { notice = Text("Studio.ComparisonError", error.Message); }
        finally { operations.Release(); if (!closing) PaintState(); }
    }

    private void SaveChangedPreferences()
    {
        FlushVariants();
        if (!preferencesDirty || !prefsWritable) return;
        try
        {
            saved = saved with { Output = preferred, EffectProfiles = profiles, HeadphoneProfiles = headphones,
                SpeakerOutputs = speakers, DraftOutputs = drafts.Count == 0 ? null : drafts.ToArray(),
                UnsyncedVariants = unsyncedVariants.Count == 0 ? null : unsyncedVariants.ToArray() };
            persist(saved);
            preferencesDirty = false;
            persistenceError = null;
        }
        catch (Exception error) { persistenceError = ("Studio.SettingsSaveError", error.Message); }
        PaintState();
    }

    private void Schedule()
    {
        settling.Stop();
        settling.Start();
    }

    private async void OnClosing(object? sender, WindowClosingEventArgs args)
    {
        if (canClose) return;
        args.Cancel = true;
        if (closing) return;
        settling.Stop();
        hotplug.Stop();
        closing = true;
        await variantOperation;
        await EndComparisonAsync();
        if (output is { IsAvailable: true } device && status?.Applied is not null && pendingEdits.Contains(device.Id))
            await ChangeProcessingAsync(disable: false, finalWrite: true);
        SaveChangedPreferences();
        canClose = true;
        Dispatcher.UIThread.Post(Close);
    }

    private void RefreshPresentationText()
    {
        if (Outputs.ItemsSource is OutputRow[] rows)
        {
            var selected = Outputs.SelectedItem;
            rendering = true;
            try
            {
                Outputs.ItemsSource = rows.ToArray();
                Outputs.SelectedItem = selected;
            }
            finally { rendering = false; }
        }
        if (installerOutput.HasValue) selectionNotice = Text("Studio.InstallerOutputUnavailable");
        PaintEditor();
        PaintState();
        _ = RefreshRouteTextAsync();
    }

    private async Task RefreshRouteTextAsync()
    {
        if (!ready || closing || busy || output is not { IsAvailable: true } current)
            return;
        int generation = statusVersion;
        string language = Language;
        try
        {
            var outputs = await platform.GetOutputsAsync(lifetime.Token);
            var observed = await platform.GetStatusAsync(current.Id, lifetime.Token);
            if (closing || busy || generation != statusVersion || Language != language || output?.Id != current.Id)
                return;
            if (outputs.FirstOrDefault(device => device.Id == current.Id) is { } device)
                output = output with { Detail = device.Detail };
            if (status is not null)
                status = status with { Detail = observed.Detail };
            PaintState();
        }
        catch (OperationCanceledException) when (closing) { }
        catch (Exception error)
        {
            System.Diagnostics.Trace.WriteLine(error);
        }
    }

    private void PaintState()
    {
        bool connected = output?.IsAvailable == true;
        bool active = status?.Applied is not null;
        bool changed = output is not null && drafts.Contains(output.Id);
        AutomationProperties.SetName(ProcessButton, Text(active ? "Studio.DisableProcessing" : "Studio.EnableProcessing"));
        ProcessTrack.Background = active ? ActiveBrush : InactiveBrush;
        ProcessKnob.HorizontalAlignment = active ? Avalonia.Layout.HorizontalAlignment.Right : Avalonia.Layout.HorizontalAlignment.Left;
        ProcessButton.IsEnabled = connected && status?.Available == true && !busy;
        Workspace.IsEnabled = !switchingVariant;
        Outputs.IsEnabled = !busy && !switchingVariant;
        Destination.IsEnabled = output is not null && !switchingVariant;
        ImportAction.IsEnabled = output is not null && !busy;
        ExportAction.IsEnabled = output is not null;
        ApplyButton.IsVisible = active && changed && !busy && !pendingEdits.Contains(output!.Id);
        ApplyButton.IsEnabled = ProcessButton.IsEnabled;
#if WINDOWS
        SetupButton.IsVisible = connected && status is { Available: false, Connection: EffectConnection.Disconnected };
#else
        SetupButton.IsVisible = false;
#endif
        SetupButton.IsEnabled = !busy;
        UndoButton.IsEnabled = history.Count != 0 && !busy;
        string state = output is null ? Text("Studio.NoOutputs") :
            !connected ? Text("Studio.OutputDisconnected") :
            busy ? Text("Studio.PleaseWait") : status is null ? Text("Studio.CheckingOutput") :
            !status.Available ? status.Detail :
            CurrentComparison == ComparisonMode.WithoutRoom ? Text("Studio.DryRoom") :
            CurrentComparison == ComparisonMode.WithoutHeadphones ? Text("Home.DryProfile") :
            CurrentComparison == ComparisonMode.WithoutCrossfeed ? Text("Home.DryFeed") :
            active && changed ? Text("Studio.Unapplied") :
            active && status.Connection == EffectConnection.Pending ? status.Detail :
            active && status.Connection != EffectConnection.Configured ? Text("Home.Unverified") :
            active ? Text("Home.Verified") :
            changed ? Text("Studio.DraftSaved") : Text("Studio.ProcessingOff");
        StatusLine.Text = persistenceError is { } problem ? Text(problem.Key, problem.Detail) :
            notice ?? selectionNotice ?? state;
        if (output is null) RouteDetails.Text = "";
        else
        {
            bool includeFormat = true;
#if WINDOWS
            includeFormat = platform is not WindowsAudioPlatform || string.IsNullOrWhiteSpace(output.Detail);
#endif
            RouteDetails.Text = string.Join(" · ", new[] {
                includeFormat && output.SampleRate > 0 ? Text("Studio.SampleRate", output.SampleRate) : null,
                includeFormat && output.Channels > 0 ? Text("Studio.ChannelCount", output.Channels) : null,
                output.Detail
            }.Where(value => !string.IsNullOrWhiteSpace(value)));
        }
        if (active && !changed && !busy && output is not null && Effects.GainDb > 0 && comparison == ComparisonMode.None &&
            status?.Connection == EffectConnection.Configured && persistenceError is null && notice is null && selectionNotice is null)
            StatusLine.Text = Text("Home.VolumeWarning");
        if (!Equals(ToolTip.GetTip(StatusLine), StatusLine.Text)) ToolTip.SetTip(StatusLine, StatusLine.Text);
        PaintComparison(connected && active && !changed);
        PaintVariants();
    }
}
