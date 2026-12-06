using NAudio.CoreAudioApi;
using ProAtmos.Audio;
using ProAtmos.Diagnostics;
using ProAtmos.Direct;
using ProAtmos.Localization;
using Windows.Devices.Enumeration;
using Windows.Media;
using Windows.Media.Audio;
using Windows.Media.Devices;
using Windows.Media.Effects;
using Windows.Media.Render;

if (args is not ([] or ["--hardware"]))
    throw new ArgumentException("Usage: WindowsEffects [--hardware]");

UiLanguage.Set("ru-RU");

Require(PlaybackHardware.GetUsbReceiver(@"USB\VID_046D&PID_0AB6&MI_00\fixture") == "Logitech G733 LIGHTSPEED" &&
        PlaybackHardware.GetUsbReceiver(@"usb\vid_1532&pid_1014\fixture") == "Razer BlackShark V2 Pro for PlayStation" &&
        PlaybackHardware.GetUsbReceiver(@"USB\VID_1532&PID_0529\fixture") is null &&
        PlaybackHardware.GetUsbReceiver(@"USB\VID_046D&PID_0AB60\fixture") is null &&
        PlaybackHardware.GetUsbReceiver(@"BTHENUM\USB\VID_046D&PID_0AB6\fixture") is null,
    "USB wireless identification must require the complete device VID/PID on the USB bus.");
Require(BluetoothCodecTrace.NameCodec(0x02, null, null) == "AAC" &&
        BluetoothCodecTrace.NameCodec(0x03, null, null) == "MPEG-D USAC" &&
        BluetoothCodecTrace.NameCodec(0xff, 0x0000000a, 0x0001) == "FastStream" &&
        BluetoothCodecTrace.NameCodec(0xff, 0x0000000a, 0x0002) == "aptX Low Latency" &&
        BluetoothCodecTrace.NameCodec(0xff, 0x0000000b, 0x0002).Contains("неизвестный", StringComparison.Ordinal),
    "A2DP decoder returned the wrong codec or guessed a missing vendor mapping.");
Console.WriteLine("PASS USB radio identity and negotiated A2DP codec identifiers.");

const string preMix = "{EACD2258-FCAC-4FF4-B36D-419E924A6D79}";
const string postMix = "{EC1CC9CE-FAED-4822-828A-82A81A6F018F}";
const string unrelated = "{4ad347ad-3d46-442b-94ad-85a2468ed979}";
var cases = new (string Name, Dictionary<int, object?> Values, bool Attached, bool PostMix)[]
{
    ("No registration", new(), false, false),
    ("Legacy stream effect", new() { [1] = preMix }, true, false),
    ("Legacy post-mix effect", new() { [2] = postMix }, true, true),
    ("Mode effect", new() { [6] = postMix }, true, true),
    ("Endpoint effect", new() { [7] = postMix }, true, true),
    ("Post-mix class in a stream slot", new() { [5] = postMix }, true, false),
    ("Pre-mix class in an endpoint slot", new() { [7] = preMix }, true, false),
    ("Composite stream", new() { [13] = new[] { unrelated, preMix } }, true, false),
    ("Composite mode", new() { [14] = new[] { unrelated, postMix } }, true, true),
    ("Composite endpoint", new() { [15] = new[] { postMix, unrelated } }, true, true),
    ("Unparseable and unrelated classes", new() { [5] = 4, [15] = new[] { "", unrelated } }, false, false),
    ("Offload registration only", new() { [19] = new[] { postMix } }, false, false)
};

foreach (var entry in cases)
{
    var actual = DirectEffectProbe.MatchRegistration(index => entry.Values.GetValueOrDefault(index));
    Require(actual == (entry.Attached, entry.PostMix), $"Registration mismatch in {entry.Name}: got {actual}.");
}
Console.WriteLine($"PASS {cases.Length} APO registration cases.");

string unknownFormat = Guid.NewGuid().ToString("B");
var formats = new (string? Value, bool? Active, string Name)[]
{
    (null, null, "формат неизвестен"),
    ("invalid", null, "формат неизвестен"),
    (Guid.Empty.ToString("B"), false, "выключен"),
    (SpatialAudioFormatSubtype.WindowsSonic, true, "Windows Sonic"),
    ("{10201B4A-3322-4967-BF40-2CAA9BAFCA44}", true, "DTS:X for Home Theater"),
    (unknownFormat, true, unknownFormat)
};
foreach (var entry in formats)
{
    string label = WindowsEffectsStatus.FormatName(entry.Value, out var active);
    Require(active == entry.Active && label == entry.Name, "Spatial format lost its native identifier or state.");
}
Console.WriteLine($"PASS {formats.Length} spatial format states.");

using (var status = new WindowsEffectsStatus())
{
    var codec = new BluetoothCodecTrace.CodecObservation(0xff, 0x0000000b, 0x0002, DateTimeOffset.UnixEpoch);
    foreach (var (language, off, unknown, unknownCodec, unknownSpatial) in new[]
    {
        ("en-US", "off", "format unknown", "unknown codec", "Windows spatial sound"),
        ("ru-RU", "выключен", "формат неизвестен", "неизвестный кодек", "Пространственный звук Windows"),
        ("zh-Hans", "关闭", "格式未知", "未知编解码器", "Windows 空间音效")
    })
    {
        UiLanguage.Set(language);
        Require(WindowsEffectsStatus.FormatName(Guid.Empty.ToString("B"), out var active) == off && active == false,
            "The localized spatial off label must retain the disabled state.");
        Require(WindowsEffectsStatus.FormatName(null, out active) == unknown && active is null &&
                status.SpatialSummary.StartsWith(unknownSpatial, StringComparison.Ordinal),
            "The localized spatial summary must retain the unknown state.");
        Require(WindowsEffectsStatus.FormatName(unknownFormat, out active) == unknownFormat && active == true,
            "The unknown format identifier must remain readable after a language switch.");
        Require(codec.Name.StartsWith(unknownCodec, StringComparison.Ordinal) &&
                codec.Name.Contains("0x0000000B", StringComparison.Ordinal) &&
                codec.Name.Contains("0x0002", StringComparison.Ordinal) &&
                BluetoothCodecTrace.NameCodec(0xff, 0x0000012d, 0x00aa) == "LDAC",
            "Cached observations must be localized without translating or guessing codec identifiers.");
    }
}
UiLanguage.Set("ru-RU");
Console.WriteLine("PASS Windows diagnostics localization and stable spatial and codec identifiers in three languages.");

foreach (string id in new[] { "", "pro-atmos-test-absent-" + Guid.NewGuid().ToString("N") })
{
    using var status = await OutputDiagnostics.GetWindowsEffectsAsync(id);
    Require(status.SpatialActive is null && status.SpatialSupported is null, "Unknown endpoint appeared to have a known state.");
}
Require(await EndpointIdentity.GetInterfaceIdAsync(Guid.NewGuid()) is null, "Absent endpoint resolved to a real output.");
Console.WriteLine("PASS absent endpoint stays unknown.");

ApoDiagnosticsChecks.Run();
SpeakerLayoutChecks.Run();
NewProfileChecks.Run();
SpectrumChecks.Run();
Validation07.Run();
PortableProfileChecks.Run();
PlaybackSelectionChecks.Run();
ConfigReadbackChecks.Run();

if (args.Length == 0)
    return;

const string guidProperty = "{1DA5D803-D492-4EDD-8C23-E0C0FFEE7F0E} 4";
var interfaces = await DeviceInformation.FindAllAsync(MediaDevice.GetAudioRenderSelector(), new[] { guidProperty });
using var devices = new MMDeviceEnumerator();
var listed = PlaybackDevices.GetOutputs();
var nativeIds = new HashSet<string>(StringComparer.Ordinal);
int checkedEndpoints = 0;
foreach (var device in devices.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
{
    using (device)
    {
        nativeIds.Add(device.ID);
        var value = device.Properties[PropertyKeys.PKEY_AudioEndpoint_GUID]?.Value;
        if (value is not string text || !Guid.TryParse(text, out var guid))
            throw new InvalidOperationException("The selected active endpoint did not expose a GUID.");
        var matches = interfaces.Where(entry => entry.Properties.TryGetValue(guidProperty, out var property)
            && property is string identifier && Guid.TryParse(identifier, out var candidate) && candidate == guid).ToArray();
        Require(matches.Length == 1, "The reference enumeration could not uniquely identify this endpoint.");
        string? actualId = await EndpointIdentity.GetInterfaceIdAsync(guid);
        Require(string.Equals(matches[0].Id, actualId, StringComparison.OrdinalIgnoreCase), "Wrong WinRT interface for the selected endpoint.");
        var reference = SpatialAudioDeviceConfiguration.GetForDeviceId(matches[0].Id);
        var fullReportTask = OutputDiagnostics.GetReportAsync(device.ID);
        using var status = await OutputDiagnostics.GetWindowsEffectsAsync(device.ID, () => { });
        string fullReport = await fullReportTask;
        Require(fullReport.Contains(device.FriendlyName, StringComparison.Ordinal)
            && fullReport.Contains(status.SpatialSummary, StringComparison.Ordinal),
            "Concurrent format and effects queries lost the selected endpoint.");
        Require(status.SpatialSupported == reference.IsSpatialAudioSupported, "Spatial support differs from the direct WinRT query.");
        bool expectedActive = Guid.TryParse(reference.ActiveSpatialAudioFormat, out var format) && format != Guid.Empty;
        Require(status.SpatialActive == expectedActive, "Active spatial format differs from the direct WinRT query.");
        var manager = AudioEffectsManager.CreateAudioRenderEffectsManager(matches[0].Id, AudioRenderCategory.Media, AudioProcessing.Default);
        bool windowsReportedNoEffects = manager.GetAudioRenderEffects().Count == 0;
        Require(status.EffectsSummary.Contains("пустой список", StringComparison.Ordinal) == windowsReportedNoEffects,
            "The diagnostics did not distinguish an empty Windows effect list.");
        checkedEndpoints++;
    }
}
Require(checkedEndpoints > 0, "Hardware verification requires an active playback endpoint.");
Require(listed.Count == nativeIds.Count && nativeIds.SetEquals(listed.Select(output => output.Id)),
    "The output picker differs from the Windows list of active render endpoints.");
Console.WriteLine($"PASS selected endpoint matches the native spatial configuration for {checkedEndpoints} active outputs.");

static void Require(bool condition, string message)
{
    if (!condition)
        throw new InvalidOperationException(message);
}
