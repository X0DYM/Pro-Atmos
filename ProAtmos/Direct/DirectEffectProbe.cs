using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using NAudio.CoreAudioApi;
using ProAtmos.Audio;

namespace ProAtmos.Direct;

public sealed record DirectEffectAttachment(bool? EqualizerAttached, bool? EnhancementsDisabled,
    bool? EqualizerPostMixAttached = null, Guid? DeviceGuid = null);

public static class DirectEffectProbe
{
    private const string RenderKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render";
    private const string EffectPropertySet = "{d04e05a6-594b-4fb6-a80d-01af5eed7d1d}";
    private const string DisableEnhancements = "{1da5d803-d492-4edd-8c23-e0c0ffee7f0e},5";
    private static readonly Guid PreMix = new("eacd2258-fcac-4ff4-b36d-419e924a6d79");
    private static readonly Guid PostMix = new("ec1cc9ce-faed-4822-828a-82a81a6f018f");
    private static readonly int[] StreamEffectIndices = [1, 5, 13];
    private static readonly int[] OutputEffectIndices = [2, 6, 7, 14, 15];

    public static DirectEffectAttachment ReadAttachment(string? endpointId = null)
    {
        Guid? deviceGuid = null;
        bool? disabled = null;
        try
        {
            using var devices = new MMDeviceEnumerator();
            using var device = endpointId is null
                ? devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
                : devices.GetDevice(endpointId);
            if (!EndpointIdentity.TryGetGuid(device, out var guidValue))
                return new(null, null);

            var properties = device.Properties;
            deviceGuid = guidValue;
            if (properties.Contains(PropertyKeys.PKEY_AudioEndpoint_Disable_SysFx))
                disabled = ToDisabled(properties[PropertyKeys.PKEY_AudioEndpoint_Disable_SysFx]?.Value);

            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var render = machine.OpenSubKey($@"{RenderKey}\{guidValue:B}");
            if (render is null)
                return new(null, disabled, DeviceGuid: deviceGuid);
            using var effects = render.OpenSubKey("FxProperties");
            if (effects is null)
                return new(false, disabled, false, deviceGuid);

            disabled = ToDisabled(effects.GetValue(DisableEnhancements)) ?? disabled;
            var registration = MatchRegistration(index => effects.GetValue($"{EffectPropertySet},{index}"));
            return new(registration.Attached, disabled, registration.PostMix, deviceGuid);
        }
        catch (Exception error) when (error is COMException or SecurityException or IOException
            or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            return new(null, disabled, DeviceGuid: deviceGuid);
        }
    }

    internal static (bool Attached, bool PostMix) MatchRegistration(Func<int, object?> readProperty)
    {
        bool attached = false;
        foreach (int index in OutputEffectIndices)
        {
            var value = readProperty(index);
            if (Contains(value, PostMix)) return (true, true);
            attached |= Contains(value, PreMix);
        }
        foreach (int index in StreamEffectIndices)
        {
            var value = readProperty(index);
            if (Contains(value, PreMix) || Contains(value, PostMix)) return (true, false);
        }
        return (attached, false);
    }

    private static bool Contains(object? value, Guid expected) => value switch
    {
        string entry => Guid.TryParse(entry, out var guid) && guid == expected,
        string[] entries => entries.Any(entry => Guid.TryParse(entry, out var guid) && guid == expected),
        _ => false
    };

    private static bool? ToDisabled(object? value) => value switch
    {
        0 or 0u => false,
        1 or 1u => true,
        _ => null
    };
}
