using System.IO;
using System.Security;
using ProAtmos.Audio;
using ProAtmos.Core;
using ProAtmos.Diagnostics;
using ProAtmos.Direct;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos;

public sealed class WindowsAudioPlatform : IAudioPlatform, IAudioComparison, IAudioHeadphonePreview
{
    private readonly PlaybackDeviceWatcher watcher;

    public WindowsAudioPlatform() => watcher = new(() => OutputsChanged?.Invoke());

    public event Action? OutputsChanged;

    public Task<IReadOnlyList<OutputDevice>> GetOutputsAsync(CancellationToken cancellation = default) =>
        Task.Run<IReadOnlyList<OutputDevice>>(() =>
        {
            string? defaultId = PlaybackDevices.DefaultOutput()?.Id;
            return PlaybackDevices.GetOutputs().Select(endpoint =>
            {
                Guid? guid = EndpointIdentity.TryGetGuid(endpoint.Id, out var identity) ? identity : null;
                return new OutputDevice(endpoint.Id, endpoint.Name, endpoint.SampleRate, endpoint.Channels,
                    endpoint.ChannelMask, endpoint.Id == defaultId, Detail: endpoint.Format, PersistentGuid: guid);
            }).ToArray();
        }, cancellation);

    public Task<EffectStatus> GetStatusAsync(string outputId, CancellationToken cancellation = default) =>
        Task.Run(() =>
        {
            if (!PlaybackDevices.IsActive(outputId))
                return new EffectStatus(false, null, Text("Windows.OutputUnavailable")) { Connection = EffectConnection.Disconnected };
            if (DirectWindowsEffect.InstallDirectory() is not { } install)
                return new EffectStatus(false, null, Text("Windows.InstallApo")) { Connection = EffectConnection.Disconnected };
            return ReadStatus(DirectEffectProbe.ReadAttachment(outputId),
                guid => DirectWindowsEffect.ReadSettingsStrict(DirectWindowsEffect.ConfigDirectory(install), guid));
        }, cancellation);

    internal static EffectStatus ReadStatus(DirectEffectAttachment attachment, Func<Guid, DirectEffectSettings?> read)
    {
        if (attachment.DeviceGuid is not { } guid)
            return new(false, null, Text("Windows.OutputUnavailable"));
        if (attachment.EqualizerPostMixAttached is null)
            return new(false, null, Text("Windows.OutputRegistrationUnreadable"));
        if (attachment.EqualizerPostMixAttached is false)
            return new(false, null, Text("Windows.AttachSystemEffect")) { Connection = EffectConnection.Disconnected };
        if (attachment.EnhancementsDisabled == true)
            return new(false, null, Text("Windows.EnableEnhancements")) { Connection = EffectConnection.Disabled };

        try
        {
            var applied = read(guid);
            if (applied is null)
                return new(true, null, Text("Windows.ProcessingOff")) { Connection = EffectConnection.Disabled };
            if (attachment.EnhancementsDisabled is null)
                return new(true, applied, Text("Windows.EnhancementsUnknown"));
            return new(true, applied, Text("Windows.SharedPathAttached")) { Connection = EffectConnection.Configured };
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or SecurityException)
        {
            return new(false, null, Text("Windows.ReadApoFailed", error.Message)) { Connection = EffectConnection.Invalid };
        }
    }

    public Task ApplyAsync(string outputId, DirectEffectSettings? settings, CancellationToken cancellation = default) =>
        Task.Run(() =>
        {
            if (!PlaybackDevices.IsActive(outputId))
                throw new InvalidOperationException(Text("Windows.ReconnectOutput"));
            if (settings is null)
                DirectWindowsEffect.DisableConfigured(outputId);
            else
                DirectWindowsEffect.Apply(outputId, settings);
        }, cancellation);

    public Task CompareAsync(string outputId, ComparisonMode mode, CancellationToken cancellation = default) =>
        Task.Run(() =>
        {
            if (mode == ComparisonMode.None)
            {
                DirectWindowsEffect.RestorePreview(outputId);
                return;
            }
            if (mode is not (ComparisonMode.WithoutHeadphones or ComparisonMode.WithoutRoom or ComparisonMode.WithoutCrossfeed))
                throw new ArgumentOutOfRangeException(nameof(mode), Text("Windows.UnknownComparison"));
            var settings = DirectWindowsEffect.ReadSettings(outputId) ??
                throw new InvalidOperationException(Text("Windows.ApplyBeforeComparison"));
            if (mode == ComparisonMode.WithoutHeadphones && !settings.HasHeadphoneTuning ||
                mode == ComparisonMode.WithoutRoom && !settings.Spatial ||
                mode == ComparisonMode.WithoutCrossfeed && !settings.Crossfeed)
                throw new InvalidOperationException(Text("Windows.EffectInactive"));
            if (!DirectWindowsEffect.Apply(outputId, settings,
                compareWithoutCorrection: mode == ComparisonMode.WithoutHeadphones,
                compareWithoutRoom: mode == ComparisonMode.WithoutRoom, requireEnabled: true,
                compareWithoutCrossfeed: mode == ComparisonMode.WithoutCrossfeed))
                throw new InvalidOperationException(Text("Windows.ProfileDisabledBeforeComparison"));
        }, cancellation);

    public Task CompareHeadphoneCandidateAsync(string outputId, DirectEffectSettings candidate, bool bypass,
        CancellationToken cancellation = default) => Task.Run(() =>
    {
        var settings = DirectWindowsEffect.ReadSettings(outputId) ??
            throw new InvalidOperationException(Text("Windows.EnableBeforeComparison"));
        var audition = new HeadphoneAudition(candidate.HeadphoneCorrection, candidate.HeadphoneBassDb, bypass);
        cancellation.ThrowIfCancellationRequested();
        if (!DirectWindowsEffect.Apply(outputId, settings, requireEnabled: true, audition: audition))
            throw new InvalidOperationException(Text("Windows.ProfileDisabledBeforeComparison"));
    }, cancellation);

    public Task<string> GetDiagnosticsAsync(string outputId, CancellationToken cancellation = default) =>
        OutputDiagnostics.GetReportAsync(outputId).WaitAsync(cancellation);

    public Task<bool> ConfigureAsync(string outputId, IProgress<string> progress, CancellationToken cancellation = default) =>
        EqualizerApoSetup.AttachAsync(outputId, progress, cancellation);

    public void Dispose() => watcher.Dispose();
}
