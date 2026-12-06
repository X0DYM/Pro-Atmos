using System.IO;
using System.Runtime.InteropServices;
using ProAtmos.Audio;
using Windows.Foundation;
using Windows.Media;
using Windows.Media.Audio;
using Windows.Media.Effects;
using Windows.Media.Render;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Diagnostics;

public sealed class WindowsEffectsStatus : IDisposable
{
    public string SpatialSummary => spatialError is { } error
        ? Text("WinEffects.SpatialQueryFailed", error)
        : SpatialSupported switch
        {
            true => Text("WinEffects.SpatialFormats", FormatName(activeFormat, out _),
                FormatName(selectedFormat, out _)),
            false => Text("WinEffects.SpatialUnsupported"),
            null => Text("WinEffects.SpatialUnknown")
        };
    public string EffectsSummary => effectsError is { } error
        ? Text("WinEffects.MediaQueryFailed", error)
        : mediaEffects switch
        {
            null => Text("WinEffects.MediaUnknown"),
            { Length: 0 } => Text("WinEffects.MediaEmpty"),
            _ => Text("WinEffects.MediaList", string.Join(Text("WinEffects.ListSeparator"),
                mediaEffects.Select(EffectName)))
        };
    public bool? SpatialActive { get; private set; }
    public bool? SpatialSupported { get; private set; }
    private string? activeFormat, selectedFormat;
    private AudioEffectType[]? mediaEffects;
    private int? spatialError, effectsError;
    private Action? detachSpatial;
    private Action? detachEffects;

    internal static async Task<WindowsEffectsStatus> ReadAsync(string endpointId, Action? changed)
    {
        var result = new WindowsEffectsStatus();
        try
        {
            if (!EndpointIdentity.TryGetGuid(endpointId, out var guid)) return result;
            var interfaceId = await EndpointIdentity.GetInterfaceIdAsync(guid).ConfigureAwait(false);
            if (interfaceId is null) return result;
            result.ReadSpatial(interfaceId, changed);
            result.ReadEffects(interfaceId, changed);
        }
        catch (Exception error) when (Unavailable(error))
        {
            result.Dispose();
        }
        return result;
    }

    private void ReadSpatial(string interfaceId, Action? changed)
    {
        try
        {
            var spatial = SpatialAudioDeviceConfiguration.GetForDeviceId(interfaceId);
            if (spatial is null) return;
            if (changed is not null)
            {
                TypedEventHandler<SpatialAudioDeviceConfiguration, object> handler = (_, _) => changed();
                spatial.ConfigurationChanged += handler;
                detachSpatial = () => spatial.ConfigurationChanged -= handler;
            }
            var supported = spatial.IsSpatialAudioSupported;
            activeFormat = spatial.ActiveSpatialAudioFormat;
            selectedFormat = spatial.DefaultSpatialAudioFormat;
            SpatialSupported = supported;
            SpatialActive = Guid.TryParse(activeFormat, out var active) ? active != Guid.Empty : null;
        }
        catch (Exception error) when (Unavailable(error))
        {
            spatialError = error.HResult;
        }
    }

    private void ReadEffects(string interfaceId, Action? changed)
    {
        try
        {
            var effects = AudioEffectsManager.CreateAudioRenderEffectsManager(interfaceId, AudioRenderCategory.Media,
                AudioProcessing.Default);
            if (effects is null) return;
            if (changed is not null)
            {
                TypedEventHandler<AudioRenderEffectsManager, object> handler = (_, _) => changed();
                effects.AudioRenderEffectsChanged += handler;
                detachEffects = () => effects.AudioRenderEffectsChanged -= handler;
            }
            mediaEffects = effects.GetAudioRenderEffects().Select(effect => effect.AudioEffectType).ToArray();
        }
        catch (Exception error) when (Unavailable(error))
        {
            effectsError = error.HResult;
        }
    }

    internal static string FormatName(string? value, out bool? enabled)
    {
        enabled = null;
        if (!Guid.TryParse(value, out var guid)) return Text("WinEffects.FormatUnknown");
        enabled = guid != Guid.Empty;
        if (guid == Guid.Empty) return Text("WinEffects.FormatOff");
        var names = KnownFormatNames.Value;
        return names.GetValueOrDefault(guid) ?? guid.ToString("B");
    }

    private static readonly Lazy<Dictionary<Guid, string>> KnownFormatNames = new(() => new()
    {
        [Guid.Parse(SpatialAudioFormatSubtype.WindowsSonic)] = "Windows Sonic",
        [Guid.Parse(SpatialAudioFormatSubtype.DolbyAtmosForHeadphones)] = "Dolby Atmos for Headphones",
        [Guid.Parse(SpatialAudioFormatSubtype.DolbyAtmosForHomeTheater)] = "Dolby Atmos for Home Theater",
        [Guid.Parse(SpatialAudioFormatSubtype.DolbyAtmosForSpeakers)] = "Dolby Atmos for Speakers",
        [Guid.Parse(SpatialAudioFormatSubtype.DTSHeadphoneX)] = "DTS Headphone:X",
        [Guid.Parse(SpatialAudioFormatSubtype.DTSXUltra)] = "DTS:X Ultra",
        [new Guid("10201b4a-3322-4967-bf40-2caa9bafca44")] = "DTS:X for Home Theater"
    });

    private static string EffectName(AudioEffectType type) => type switch
    {
        AudioEffectType.Other => Text("WinEffects.TypeOther"),
        AudioEffectType.AcousticEchoCancellation => Text("WinEffects.TypeEchoCancellation"),
        AudioEffectType.NoiseSuppression => Text("WinEffects.TypeNoiseSuppression"),
        AudioEffectType.AutomaticGainControl => Text("WinEffects.TypeAutomaticGain"),
        AudioEffectType.BeamForming => Text("WinEffects.TypeBeamForming"),
        AudioEffectType.ConstantToneRemoval => Text("WinEffects.TypeConstantToneRemoval"),
        AudioEffectType.Equalizer => Text("WinEffects.TypeEqualizer"),
        AudioEffectType.LoudnessEqualizer => Text("WinEffects.TypeLoudness"),
        AudioEffectType.BassBoost => Text("WinEffects.TypeBassBoost"),
        AudioEffectType.VirtualSurround => Text("WinEffects.TypeVirtualSurround"),
        AudioEffectType.VirtualHeadphones => Text("WinEffects.TypeVirtualHeadphones"),
        AudioEffectType.SpeakerFill => Text("WinEffects.TypeSpeakerFill"),
        AudioEffectType.RoomCorrection => Text("WinEffects.TypeRoomCorrection"),
        AudioEffectType.BassManagement => Text("WinEffects.TypeBassManagement"),
        AudioEffectType.EnvironmentalEffects => Text("WinEffects.TypeEnvironment"),
        AudioEffectType.SpeakerProtection => Text("WinEffects.TypeSpeakerProtection"),
        AudioEffectType.SpeakerCompensation => Text("WinEffects.TypeSpeakerCompensation"),
        AudioEffectType.DynamicRangeCompression => Text("WinEffects.TypeDynamicRange"),
        _ => Text("WinEffects.TypeUnknown", (int)type)
    };

    private static bool Unavailable(Exception error) => error is COMException or ArgumentException
        or InvalidOperationException or UnauthorizedAccessException or IOException or NotSupportedException;

    public void Dispose()
    {
        Detach(ref detachSpatial);
        Detach(ref detachEffects);
    }

    private static void Detach(ref Action? callback)
    {
        try { Interlocked.Exchange(ref callback, null)?.Invoke(); }
        catch (Exception error) when (Unavailable(error)) { }
    }
}
