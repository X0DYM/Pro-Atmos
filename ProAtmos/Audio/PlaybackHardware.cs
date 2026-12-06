using System.Runtime.InteropServices;
using System.Text;
using NAudio.CoreAudioApi;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace ProAtmos.Audio;

internal enum PlaybackTransport { Unknown, Usb, Bluetooth, HdAudio, Pci, Virtual }

internal sealed record PlaybackHardware(PlaybackTransport Transport, string? DeviceName, string? Manufacturer,
    string? Provider, string? Version, string? Service, ulong? BluetoothAddress, Guid? BluetoothContainer)
{
    internal string? UsbReceiver { get; init; }
    private static readonly Guid DeviceProperties = new("a45c254e-df1c-4efd-8020-67d146a850e0");
    private static readonly Guid DriverProperties = new("a8b865dd-2e3d-4094-ad97-e593a70c75d6");
    private static readonly Guid ContainerProperties = new("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c");
    private static readonly Guid MediaClass = new("4d36e96c-e325-11ce-bfc1-08002be10318");
    private static readonly PlaybackHardware Unknown = new(PlaybackTransport.Unknown, null, null, null, null, null, null, null);

    public static PlaybackHardware Read(string? instanceId, string? controllerId)
    {
        if (controllerId?.StartsWith("{1}.", StringComparison.Ordinal) == true)
            controllerId = controllerId[4..];
        if (!Locate(instanceId, out uint node) && !Locate(controllerId, out node))
            return Unknown;

        PlaybackHardware result = Unknown;
        uint? hardwareNode = null;
        byte[] buffer = new byte[1024];
        for (int depth = 0; depth < 16; depth++)
        {
            string? enumerator = GetString(node, DeviceProperties, 24, buffer)?.ToUpperInvariant();
            var transport = enumerator switch
            {
                "BTHENUM" or "BTHHFENUM" or "BTHLEDEVICE" or "BTHLE" or "BTH" => PlaybackTransport.Bluetooth,
                "USB" => PlaybackTransport.Usb,
                "HDAUDIO" or "INTELAUDIO" => PlaybackTransport.HdAudio,
                "PCI" => PlaybackTransport.Pci,
                "ROOT" when depth > 0 => PlaybackTransport.Virtual,
                _ => PlaybackTransport.Unknown
            };
            if (hardwareNode is null && (ReadGuid(node, DeviceProperties, 10, buffer) == MediaClass ||
                                         transport != PlaybackTransport.Unknown))
                hardwareNode = node;
            if (result.Transport == PlaybackTransport.Unknown && transport != PlaybackTransport.Unknown)
                result = result with
                {
                    Transport = transport,
                    UsbReceiver = transport == PlaybackTransport.Usb ? GetUsbReceiver(ReadInstanceId(node)) : null
                };
            if (result.Transport == PlaybackTransport.Bluetooth && result.BluetoothAddress is null &&
                transport == PlaybackTransport.Bluetooth)
            {
                string? currentId = ReadInstanceId(node);
                result = result with
                {
                    BluetoothAddress = GetBluetoothAddress(currentId),
                    BluetoothContainer = result.BluetoothContainer ?? ReadGuid(node, ContainerProperties, 2, buffer)
                };
            }
            if (result.Transport is not (PlaybackTransport.Bluetooth or PlaybackTransport.Unknown) ||
                result.BluetoothAddress is not null || CM_Get_Parent(out node, node, 0) != 0)
                break;
        }

        return hardwareNode is { } hardware
            ? result with
            {
                DeviceName = GetString(hardware, DeviceProperties, 14, buffer) ??
                             GetString(hardware, DeviceProperties, 2, buffer),
                Manufacturer = GetString(hardware, DeviceProperties, 13, buffer),
                Provider = GetString(hardware, DriverProperties, 9, buffer),
                Version = GetString(hardware, DriverProperties, 3, buffer),
                Service = GetString(hardware, DeviceProperties, 6, buffer)
            }
            : result;
    }

    public async Task<ulong?> ResolveBluetoothAddressAsync(CancellationToken cancellationToken)
    {
        if (BluetoothAddress is not null) return BluetoothAddress;
        if (BluetoothContainer is not { } container || container == Guid.Empty) return null;

        const string addressKey = "System.Devices.Aep.DeviceAddress";
        const string containerKey = "System.Devices.Aep.ContainerId";
        try
        {
            string selector = BluetoothDevice.GetDeviceSelectorFromPairingState(true);
            var matches = await DeviceInformation.FindAllAsync(selector, [addressKey, containerKey],
                    DeviceInformationKind.AssociationEndpoint)
                .AsTask(cancellationToken).ConfigureAwait(false);
            ulong? match = null;
            foreach (var device in matches)
            {
                if (!device.Properties.TryGetValue(containerKey, out var value) || value is not Guid id || id != container ||
                    !device.Properties.TryGetValue(addressKey, out value) || value is not string addressText)
                    continue;
                string hex = addressText.Replace(":", "", StringComparison.Ordinal);
                if (hex.Length != 12 || !TryParseAddress(hex, out ulong address))
                    continue;
                if (match is not null && match != address) return null;
                match = address;
            }
            return match;
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool Locate(string? id, out uint node)
    {
        node = 0;
        return !string.IsNullOrEmpty(id) && CM_Locate_DevNodeW(out node, id, 0) == 0;
    }

    private static string? ReadInstanceId(uint node)
    {
        var buffer = new StringBuilder(512);
        return CM_Get_Device_IDW(node, buffer, buffer.Capacity, 0) == 0 ? buffer.ToString() : null;
    }

    internal static ulong? GetBluetoothAddress(string? instanceId)
    {
        if (instanceId is null) return null;
        const string prefix = "BTHENUM\\Dev_";
        if (!instanceId.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
            instanceId.Length <= prefix.Length + 12 || instanceId[prefix.Length + 12] != '\\')
            return null;
        return TryParseAddress(instanceId.AsSpan(prefix.Length, 12), out ulong address) ? address : null;
    }

    internal static string? GetUsbReceiver(string? instanceId)
    {
        const int hardwareIdLength = 21;
        if (instanceId is null || instanceId.Length <= hardwareIdLength ||
            instanceId[hardwareIdLength] is not ('&' or '\\'))
            return null;
        return instanceId[..hardwareIdLength].ToUpperInvariant() switch
        {
            @"USB\VID_046D&PID_0A66" => "Logitech G533",
            @"USB\VID_046D&PID_0AC4" => "Logitech G535 LIGHTSPEED",
            @"USB\VID_046D&PID_0AB6" => "Logitech G733 LIGHTSPEED",
            @"USB\VID_1532&PID_1014" => "Razer BlackShark V2 Pro for PlayStation",
            _ => null
        };
    }

    private static bool TryParseAddress(ReadOnlySpan<char> hex, out ulong address) =>
        ulong.TryParse(hex, System.Globalization.NumberStyles.AllowHexSpecifier,
            System.Globalization.CultureInfo.InvariantCulture, out address) && address != 0;

    private static Guid? ReadGuid(uint node, Guid category, int id, byte[] buffer)
    {
        var key = new PropertyKey(category, id);
        uint size = (uint)buffer.Length;
        return CM_Get_DevNode_PropertyW(node, ref key, out uint type, buffer, ref size, 0) == 0 &&
               type == 0x0d && size == 16 ? new Guid(buffer.AsSpan(0, 16)) : null;
    }

    private static string? GetString(uint node, Guid category, int id, byte[] buffer)
    {
        var key = new PropertyKey(category, id);
        uint size = (uint)buffer.Length;
        if (CM_Get_DevNode_PropertyW(node, ref key, out uint type, buffer, ref size, 0) != 0 ||
            type != 0x12 || size > buffer.Length)
            return null;
        string value = Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd('\0');
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Locate_DevNodeW(out uint node, string instanceId, uint flags);
    [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint CM_Get_Device_IDW(uint node, StringBuilder buffer, int capacity, uint flags);
    [DllImport("cfgmgr32.dll", ExactSpelling = true)]
    private static extern uint CM_Get_DevNode_PropertyW(uint node, ref PropertyKey key, out uint type,
        [Out] byte[] buffer, ref uint size, uint flags);
    [DllImport("cfgmgr32.dll")]
    private static extern uint CM_Get_Parent(out uint parent, uint node, uint flags);
}
