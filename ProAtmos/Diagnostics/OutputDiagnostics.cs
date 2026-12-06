using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using NAudio.Wave;
using ProAtmos.Audio;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Diagnostics;

public static class OutputDiagnostics
{
    private static readonly ConcurrentDictionary<string, BluetoothCodecTrace.CodecObservation> LastCodec =
        new(StringComparer.OrdinalIgnoreCase);

    public static Task<WindowsEffectsStatus> GetWindowsEffectsAsync(string endpointId, Action? changed = null) =>
        Task.Run(() => WindowsEffectsStatus.ReadAsync(endpointId, changed));

    public static async Task<string> GetReportAsync(string endpointId)
    {
        var format = Task.Run(() => GetReport(endpointId));
        using var effects = await GetWindowsEffectsAsync(endpointId).ConfigureAwait(false);
        var registration = Direct.DirectEffectProbe.ReadAttachment(endpointId);
        string apo = registration.EqualizerPostMixAttached switch
        {
            true => Text("Windows.ApoPostMix"),
            false when registration.EqualizerAttached == true => Text("Windows.ApoOtherStage"),
            false => Text("Windows.ApoNotRegistered"),
            _ => Text("Windows.ApoRegistrationUnknown")
        };
        string enhancements = registration.EnhancementsDisabled switch
        {
            true => Text("Windows.EnhancementsOff"), false => Text("Windows.EnhancementsAllowed"),
            _ => Text("Windows.EnhancementStateUnknown")
        };
        return string.Join(Environment.NewLine, await format.ConfigureAwait(false), Text("Windows.ApoSummary", apo),
            Text("Windows.EnhancementSummary", enhancements), effects.SpatialSummary, effects.EffectsSummary,
            "", ApoConfigDiagnostics.Describe());
    }

    public static string GetReport(string? endpointId = null)
    {
        IEndpointEnumerator? enumerator = null;
        IEndpoint? endpoint = null;
        IProperties? properties = null;
        IAudioClient? client = null;
        try
        {
            var classId = new Guid("bcde0395-e52f-467c-8e3d-c4579291692e");
            Guid enumeratorId = typeof(IEndpointEnumerator).GUID;
            Marshal.ThrowExceptionForHR(CoCreateInstance(ref classId, IntPtr.Zero, 1, ref enumeratorId, out var identity));
            try { enumerator = (IEndpointEnumerator)Marshal.GetUniqueObjectForIUnknown(identity); }
            finally { Marshal.Release(identity); }
            if (string.IsNullOrEmpty(endpointId))
                enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out endpoint);
            else
                enumerator.GetDevice(endpointId, out endpoint);
            endpoint.OpenPropertyStore(0, out properties);
            string name = ReadProperty(properties, PropertyKeys.PKEY_Device_FriendlyName) as string ?? Text("Windows.UnnamedDevice");
            var report = new StringBuilder().AppendLine(name);
            var hardware = ReadHardware(properties);
            AppendHardware(report, hardware);
            var configured = ReadProperty(properties, PropertyKeys.PKEY_AudioEngine_DeviceFormat) as byte[];
            report.AppendLine(Text("Windows.DeviceFormat", DescribeConfigured(configured)));
            Guid iid = typeof(IAudioClient).GUID;
            endpoint.Activate(ref iid, 23, IntPtr.Zero, out client);
            Marshal.ThrowExceptionForHR(client.GetMixFormat(out IntPtr pointer));
            WaveFormat mix;
            try { mix = WaveFormat.MarshalFromPtr(pointer); }
            finally { Marshal.FreeCoTaskMem(pointer); }
            report.AppendLine(Text("Windows.MixFormat", DescribeFormat(mix)));
            report.AppendLine(ProbeExclusive(client, mix.SampleRate));
            if (hardware.Transport == PlaybackTransport.Bluetooth)
            {
                report.Append(Text("Windows.BluetoothCodecUnknown"));
                if (endpointId is not null && LastCodec.TryGetValue(endpointId, out var previous))
                    report.AppendLine().Append(DescribeObservation(previous));
            }
            return report.ToString();
        }
        catch (Exception e) when (e is COMException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            return Text("Windows.RetryOutputProbe", e.HResult);
        }
        finally
        {
            if (client != null) Marshal.ReleaseComObject(client);
            if (properties != null) Marshal.ReleaseComObject(properties);
            if (endpoint != null) Marshal.ReleaseComObject(endpoint);
            if (enumerator != null) Marshal.ReleaseComObject(enumerator);
        }
    }

    public static async Task<string> ObserveBluetoothCodecAsync(string endpointId,
        CancellationToken cancellationToken = default)
    {
        var hardware = await Task.Run(() => ReadHardware(endpointId), cancellationToken).ConfigureAwait(false);
        if (hardware?.UsbReceiver is { } receiver)
            return Text("Windows.RadioUsbLink", receiver);
        if (hardware?.Transport == PlaybackTransport.Usb)
            return Text("Windows.UsbLink");
        if (hardware?.Transport != PlaybackTransport.Bluetooth)
            return Text("Windows.NoBluetoothLink");
        using var addressTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        addressTimeout.CancelAfter(TimeSpan.FromSeconds(2));
        ulong? address;
        try { address = await hardware.ResolveBluetoothAddressAsync(addressTimeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Text("Windows.BluetoothIdentityTimeout");
        }
        if (address is null)
            return Text("Windows.BluetoothIdentityUnavailable");

        var (observation, error) = await BluetoothCodecTrace.ObserveAsync(address.Value, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (observation is null) return error ?? Text("Windows.BluetoothCodecUnknown");
        LastCodec[endpointId] = observation;
        return DescribeObservation(observation);
    }

    private static string DescribeObservation(BluetoothCodecTrace.CodecObservation observation) =>
        Text("Windows.PreviousCodecObservation", observation.Name, observation.ObservedAt.ToLocalTime());

    private static PlaybackHardware? ReadHardware(string endpointId)
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var endpoint = enumerator.GetDevice(endpointId);
            return PlaybackHardware.Read(endpoint.Properties[PropertyKeys.PKEY_Device_InstanceId]?.Value as string,
                endpoint.Properties[PropertyKeys.PKEY_Device_ControllerDeviceId]?.Value as string);
        }
        catch (Exception error) when (error is COMException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static PlaybackHardware ReadHardware(IProperties properties) =>
        PlaybackHardware.Read(ReadProperty(properties, PropertyKeys.PKEY_Device_InstanceId) as string,
            ReadProperty(properties, PropertyKeys.PKEY_Device_ControllerDeviceId) as string);

    private static void AppendHardware(StringBuilder report, PlaybackHardware hardware)
    {
        string bus = hardware.Transport switch
        {
            PlaybackTransport.Usb when hardware.UsbReceiver is { } receiver => Text("Windows.UsbReceiver", receiver),
            PlaybackTransport.Usb => Text("Windows.UsbAudio"),
            PlaybackTransport.Bluetooth => "Bluetooth",
            PlaybackTransport.HdAudio => "HD Audio",
            PlaybackTransport.Pci => "PCI",
            PlaybackTransport.Virtual => Text("Windows.RootPnpDevice"),
            _ => Text("Windows.TransportUnknown")
        };
        report.AppendLine(Text("Windows.Connection", bus));
        if (hardware.UsbReceiver is not null)
            report.AppendLine(Text("Windows.RadioCodecUnknown"));
        if (hardware.DeviceName is not null) report.AppendLine(Text("Windows.AudioDevice", hardware.DeviceName));
        if (hardware.Manufacturer is not null)
            report.AppendLine(Text("Windows.PnpManufacturer", hardware.Manufacturer));
        var driverFields = new[] { hardware.Provider, hardware.Version, hardware.Service };
        var driver = string.Join(" · ", driverFields.Where(field => field is not null));
        report.AppendLine(driver.Length == 0 ? Text("Windows.DriverUnknown") : Text("Windows.Driver", driver));
    }

    private static object? ReadProperty(IProperties store, PropertyKey key)
    {
        store.GetValue(ref key, out var value);
        try { return value.DataType == VarEnum.VT_EMPTY ? null : value.Value; }
        finally { PropVariantClear(ref value); }
    }

    private static string DescribeConfigured(byte[]? blob)
    {
        if (blob == null || blob.Length < 16) return Text("Windows.DeviceFormatUnknown");
        try
        {
            using var reader = new BinaryReader(new MemoryStream(blob, false));
            return DescribeFormat(WaveFormat.FromFormatChunk(reader, blob.Length));
        }
        catch (Exception e) when (e is IOException or NotSupportedException or ArgumentException)
        {
            return Text("Windows.DeviceFormatUnreadable");
        }
    }

    private static string DescribeFormat(WaveFormat format)
    {
        try { return PcmFormat.Describe(format); }
        catch (Exception error) when (error is InvalidDataException or NotSupportedException)
        {
            return Text("Windows.DeviceFormatUnreadable");
        }
    }

    private static string ProbeExclusive(IAudioClient client, int mixRate)
    {
        int[] standardRates = [44100, 48000, 88200, 96000, 176400, 192000, 352800, 384000, 705600, 768000];
        var sampleRates = standardRates.Append(mixRate).Distinct().Order().ToArray();
        var rows = new List<string>();
        foreach (var (container, valid, floating, label) in new[] {
            (16, 16, false, "PCM 16"), (24, 24, false, "PCM 24"),
            (32, 24, false, Text("Windows.Pcm24In32")), (32, 32, false, "PCM 32"), (32, 32, true, "float32") })
        {
            var accepted = new List<int>();
            foreach (int rate in sampleRates)
            {
                var format = StereoFormat(rate, container, valid, floating);
                int hr = client.IsFormatSupported(AudioClientShareMode.Exclusive, format, IntPtr.Zero);
                if (hr == unchecked((int)0x8889000E)) return Text("Windows.ExclusiveDisabled");
                if (hr == 0) accepted.Add(rate);
                else if (hr != unchecked((int)0x88890008) && hr != 1)
                    return Text("Windows.ExclusiveProbeUnavailable", hr);
            }
            if (accepted.Count > 0) rows.Add(Text("Windows.ExclusiveFormats", label, string.Join(", ", accepted)));
        }
        return rows.Count == 0
            ? Text("Windows.NoExclusiveStereoFormats")
            : Text("Windows.DriverConfirmedExclusiveFormats") + Environment.NewLine +
              string.Join(Environment.NewLine, rows);
    }

    private static WaveFormat StereoFormat(int rate, int container, int valid, bool floating)
    {
        var format = new WaveFormatExtensible(rate, container, 2);
        IntPtr pointer = WaveFormat.MarshalToPtr(format);
        try
        {
            Marshal.WriteInt16(pointer, 18, (short)valid);
            Marshal.StructureToPtr(floating ? FloatGuid : PcmGuid, pointer + 24, false);
            return WaveFormat.MarshalFromPtr(pointer);
        }
        finally { Marshal.FreeHGlobal(pointer); }
    }

    private static readonly Guid PcmGuid = new("00000001-0000-0010-8000-00aa00389b71");
    private static readonly Guid FloatGuid = new("00000003-0000-0010-8000-00aa00389b71");

    [DllImport("ole32.dll")] private static extern int CoCreateInstance(ref Guid classId, IntPtr outer, uint context,
        ref Guid interfaceId, out IntPtr instance);
    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PropVariant value);

    [ComImport, Guid("a95664d2-9614-4f35-a746-de8db63617e6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpointEnumerator
    {
        void EnumAudioEndpoints(DataFlow flow, uint mask, out IntPtr collection);
        void GetDefaultAudioEndpoint(DataFlow flow, Role role, out IEndpoint endpoint);
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IEndpoint endpoint);
    }
    [ComImport, Guid("d666063f-1587-4e43-81f1-b948e807363f"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpoint
    {
        void Activate(ref Guid iid, uint context, IntPtr parameters, out IAudioClient client);
        void OpenPropertyStore(uint mode, out IProperties store);
    }
    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IProperties
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
    }
}
