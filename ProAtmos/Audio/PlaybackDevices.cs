using System.IO;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Audio;

internal sealed record AudioEndpoint(string Id, string Name, string Format, int Channels,
    int ChannelMask = 0, int SampleRate = 0)
{
    public override string ToString() => Name;
}

internal static class PlaybackDevices
{
    public static IReadOnlyList<AudioEndpoint> GetOutputs()
    {
        using var devices = new MMDeviceEnumerator();
        var result = new List<AudioEndpoint>();
        foreach (var endpoint in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
        {
            using (endpoint)
            {
                try
                {
                    result.Add(Describe(endpoint));
                }
                catch (COMException)
                {
                    continue;
                }
            }
        }
        return result.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(e => e.Id, StringComparer.Ordinal).ToArray();
    }

    internal static AudioEndpoint? FindSelection(IReadOnlyList<AudioEndpoint> outputs, string? preferredId,
        string? defaultId)
    {
        if (preferredId is not null)
            return outputs.FirstOrDefault(endpoint => endpoint.Id == preferredId);
        return outputs.FirstOrDefault(endpoint => endpoint.Id == defaultId) ?? outputs.FirstOrDefault();
    }

    public static (string Id, string Name)? DefaultOutput()
    {
        try
        {
            using var devices = new MMDeviceEnumerator();
            using var endpoint = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            string id = endpoint.ID;
            return (id, ReadName(endpoint, id));
        }
        catch (COMException)
        {
            return null;
        }
    }

    internal static bool IsActive(string id)
    {
        try
        {
            using var devices = new MMDeviceEnumerator();
            using var endpoint = devices.GetDevice(id);
            return endpoint.DataFlow == DataFlow.Render && endpoint.State == DeviceState.Active;
        }
        catch (COMException) { return false; }
    }

    private static AudioEndpoint Describe(MMDevice endpoint)
    {
        var id = endpoint.ID;
        var name = ReadName(endpoint, id);
        try
        {
            using var client = endpoint.AudioClient;
            var format = new PcmFormat(client.MixFormat);
            return new(id, name, format.ToString(), format.Channels, format.ChannelMask, format.SampleRate);
        }
        catch (Exception error) when (error is COMException or InvalidDataException or NotSupportedException
            or UnauthorizedAccessException)
        {
            return new(id, name, Text("WinPlayback.FormatUnknown"), 0);
        }
    }

    private static string ReadName(MMDevice endpoint, string id)
    {
        try
        {
            if (endpoint.Properties[PropertyKeys.PKEY_Device_FriendlyName]?.Value is string name
                && !string.IsNullOrWhiteSpace(name))
                return name;
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException) { }
        return id;
    }
}

internal sealed class PlaybackDeviceWatcher : IMMNotificationClient, IDisposable
{
    private readonly MMDeviceEnumerator devices = new();
    private readonly Action changed;

    public PlaybackDeviceWatcher(Action changed)
    {
        this.changed = changed;
        try { Marshal.ThrowExceptionForHR(devices.RegisterEndpointNotificationCallback(this)); }
        catch { devices.Dispose(); throw; }
    }

    public void OnDefaultDeviceChanged(DataFlow flow, Role role, string deviceId)
    {
        if (flow == DataFlow.Render && role == Role.Multimedia) changed();
    }

    public void OnDeviceAdded(string pwstrDeviceId) => changed();
    public void OnDeviceRemoved(string deviceId) => changed();
    public void OnDeviceStateChanged(string deviceId, DeviceState newState) => changed();
    public void OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
    {
        if (key.Equals(PropertyKeys.PKEY_AudioEngine_DeviceFormat)
            || key.Equals(PropertyKeys.PKEY_AudioEndpoint_Disable_SysFx)
            || key.Equals(PropertyKeys.PKEY_Device_FriendlyName))
            changed();
    }

    public void Dispose()
    {
        try { devices.UnregisterEndpointNotificationCallback(this); }
        finally { devices.Dispose(); }
    }
}
