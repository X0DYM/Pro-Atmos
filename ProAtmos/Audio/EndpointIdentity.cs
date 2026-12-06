using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using Windows.Devices.Enumeration;
using Windows.Media.Devices;

namespace ProAtmos.Audio;

internal static class EndpointIdentity
{
    private const string AudioEndpointGuid = "{1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E} 4";

    public static bool TryGetGuid(string endpointId, out Guid guid)
    {
        guid = Guid.Empty;
        if (string.IsNullOrWhiteSpace(endpointId)) return false;
        try
        {
            using var devices = new MMDeviceEnumerator();
            using var device = devices.GetDevice(endpointId);
            return TryGetGuid(device, out guid);
        }
        catch (Exception error) when (error is COMException or ArgumentException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static bool TryGetGuid(MMDevice device, out Guid guid)
    {
        guid = Guid.Empty;
        return device.DataFlow == DataFlow.Render
            && device.Properties[PropertyKeys.PKEY_AudioEndpoint_GUID]?.Value is string value
            && Guid.TryParse(value, out guid) && guid != Guid.Empty;
    }

    internal static async Task<string?> GetInterfaceIdAsync(Guid endpointGuid)
    {
        if (endpointGuid == Guid.Empty) return null;
        var devices = await DeviceInformation.FindAllAsync(MediaDevice.GetAudioRenderSelector(), [AudioEndpointGuid]);
        string? match = null;
        foreach (var device in devices)
        {
            if (!device.Properties.TryGetValue(AudioEndpointGuid, out var value)
                || value is not string id || !Guid.TryParse(id, out var guid) || guid != endpointGuid)
                continue;
            if (match is not null) return null;
            match = device.Id;
        }
        return match;
    }
}
