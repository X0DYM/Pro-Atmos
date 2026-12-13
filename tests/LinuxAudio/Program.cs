using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using ProAtmos.Core;
using ProAtmos.Direct;
using ProAtmos.Platform.Linux;

if (args is ["--voicing-fixture", var path, var sink, var percent] &&
    sink.StartsWith("proatmos-test-", StringComparison.Ordinal))
{
    int strength = int.Parse(percent, CultureInfo.InvariantCulture);
    const int rate = 48000;
    var settings = new DirectEffectSettings(Spatial: false, HeadphoneBassDb: strength == 0 ? 0 : 3,
        HeadphoneCorrection: new("test", "1", -2,
            [new(EqBandType.LowPass, 8000, 0, 0.7), new(EqBandType.Peak, 1400, 3, 1)],
            StrengthPercent: strength));
    File.WriteAllText(path, FilterChain.Build(new(sink, sink, rate, 2, 3), settings, "voicing-fixture"));
    var plan = EffectPlan.Create(settings, rate, 2, 3);
    var response = new EqResponse(plan.OutputBands, rate);
    Console.WriteLine(JsonSerializer.Serialize(new[] { 40, 80, 1400, 8000, 14000 }.Select(frequency =>
        plan.InputGainDb + response.GainAt(frequency, EqChannel.Left))));
    return;
}

if (args.Length is 4 or 5 && args[0] == "--fixture")
{
    string mode = args.Length == 5 ? args[4] : "gain";
    if (mode is not ("gain" or "room" or "crossfeed" or "crossfeed-bypass")) throw new ArgumentException("Unknown test mode.");
    var config = FilterChain.Build(new(args[2], args[2], 48000, 2, 3),
        new(Spatial: mode == "room", Crossfeed: mode is "crossfeed" or "crossfeed-bypass",
            GainDb: double.Parse(args[3], CultureInfo.InvariantCulture), UsePostProcessingGain: true),
        "test-profile", Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[1]))!, "test-impulse"),
        preview: mode == "crossfeed-bypass" ? ComparisonMode.WithoutCrossfeed : ComparisonMode.None);
    File.WriteAllText(args[1], config);
    return;
}

if (args is ["--hold-preview", var previewTarget] && previewTarget.StartsWith("proatmos-test-", StringComparison.Ordinal))
{
    await ComparisonChecks.HoldAsync(previewTarget);
    return;
}

if (args is ["--service", var first, var second])
{
    if (!OperatingSystem.IsLinux() || !first.StartsWith("proatmos-test-", StringComparison.Ordinal)
        || !second.StartsWith("proatmos-test-", StringComparison.Ordinal) || first == second)
        throw new ArgumentException("Expected two named test outputs in a disposable Linux desktop.");
    using var platform = new LinuxAudioPlatform();
    var outputs = await platform.GetOutputsAsync();
    Check(outputs.Any(x => x.Id == first) && outputs.Any(x => x.Id == second), "Missing test sinks");
    foreach (var id in new[] { first, second })
        Check((await platform.GetStatusAsync(id)) is { Available: true, Applied: null }, "Need fresh installed user unit");
    try
    {
        await platform.ApplyAsync(first, new(Spatial: false, GainDb: -6));
        await platform.ApplyAsync(second, new(Spatial: false, GainDb: -2));
        using var reopened = new LinuxAudioPlatform();
        Check((await reopened.GetStatusAsync(first)).Applied?.GainDb == -6, "First profile was replaced");
        Check((await reopened.GetStatusAsync(second)).Applied?.GainDb == -2, "Second profile missing");
        await platform.ApplyAsync(first, null);
        Check((await reopened.GetStatusAsync(second)).Applied?.GainDb == -2, "Disabling first disabled second");
        await ComparisonChecks.RunServiceAsync(platform, first);
    }
    finally
    {
        await platform.ApplyAsync(first, null);
        await platform.ApplyAsync(second, null);
    }
    Console.WriteLine("Installed Linux user service applied, reopened and removed independent filters.");
    return;
}

MonitorChecks.Run();
GraphChecks.Run();
ComparisonChecks.Run();
string dump = """
[
  {"id":5,"type":"PipeWire:Interface:Client","info":{"props":{"application.process.binary":"wireplumber"}}},
  {"id":8,"type":"PipeWire:Interface:Metadata","props":{"metadata.name":"default"},"metadata":[{"subject":0,"key":"default.audio.sink","value":{"name":"usb-a"}}]},
  {"id":9,"type":"PipeWire:Interface:Metadata","props":{"metadata.name":"settings"},"metadata":[{"subject":0,"key":"clock.rate","value":96000}]},
  {"id":10,"type":"PipeWire:Interface:Node","info":{"props":{"node.name":"usb-a","node.description":"Same name","media.class":"Audio/Sink","audio.position":"[ FL FR ]","audio.channels":2}}},
  {"id":11,"type":"PipeWire:Interface:Node","info":{"props":{"node.name":"usb-b","node.description":"Same name","media.class":"Audio/Sink","audio.channels":2,"audio.position":"[ FL FR ]","audio.rate":48000}}},
  {"id":12,"type":"PipeWire:Interface:Node","info":{"props":{"node.name":"bluez_x","node.description":"Apple","media.class":"Audio/Sink","api.bluez5.codec":"aac","api.bluez5.profile":"a2dp-sink"},"params":{"Format":[{"position":["FL","FR"],"rate":44100,"channels":2}]}}},
  {"id":13,"type":"PipeWire:Interface:Node","info":{"props":{"node.name":"mic","media.class":"Audio/Source"}}}
]
""";
var snapshot = PipeWireSnapshot.Parse(dump);
string brokenControl = """
[
  {"id":22,"type":"PipeWire:Interface:Node",
    "info":{"props":{"node.name":"real","media.class":"Audio/Sink"},"params":{
        "PropInfo": [
          {"name":"linear3:Add","type": "": true}
        ],
        "Format": [{"rate":48000,"channels":2,"position":["FL","FR"]}]
    }}}
]
""";
Check(PipeWireSnapshot.Parse(brokenControl).Outputs["real"].Device.SampleRate == 48000, "Invalid PipeWire control metadata hid output");
try
{
    PipeWireSnapshot.Parse(brokenControl.Replace("\"rate\":48000", "\"rate\": INVALID"));
    throw new Exception("Corrupt audio format silently ignored");
}
catch (JsonException) { }
Check(snapshot.Outputs.Count == 3 && snapshot.Outputs["usb-a"].Device.IsDefault, "Sink selection or duplicate names");
Check(snapshot.Outputs["usb-a"].Device.Name != snapshot.Outputs["usb-b"].Device.Name, "Same labels cannot be distinguished");
var conflicting = JsonNode.Parse(dump)!.AsArray();
var duplicateTarget = conflicting.Single(i => (int?)i?["id"] == 10)!.DeepClone();
duplicateTarget["id"] = 20;
conflicting.Add(duplicateTarget);
var conflict = PipeWireSnapshot.Parse(conflicting.ToJsonString());
Check(!conflict.Outputs["usb-a"].Device.IsAvailable && conflict.Outputs["usb-b"].Device.IsAvailable,
    "Conflicting node.name hid unrelated outputs or could route to wrong device");
Check(snapshot.Outputs["usb-a"].Device.SampleRate == 0 && snapshot.GraphRate == 96000, "Configured vs observed rate");
var idle = JsonNode.Parse(dump)!.AsArray();
idle.Single(n => (int?)n?["id"] == 10)!["info"]!["props"]!["audio.position"] = "[\n  \"FL\",\n  \"FR\"\n]";
Check(PipeWireSnapshot.Parse(idle.ToJsonString()).Outputs["usb-a"].Device.ChannelMask == 3,
    "Idle PipeWire sink with serialized multiline SPA positions lost its stereo map");
Check(snapshot.Outputs["bluez_x"].Device is { SampleRate: 44100, ChannelMask: 3 } bluetooth &&
    bluetooth.Detail!.Contains("aac"), "Negotiated codec/format");
var directory = Directory.CreateTempSubdirectory("pro-atmos-linux-");
try
{
    string config = Path.Combine(directory.FullName, "filter-chain.conf");
    bool failNextRestart = false;
    int emptySnapshots = 0;
    JsonArray loaded = [];
    Task<string> Run(string command, string[] arguments, CancellationToken _)
    {
        if (command == "pw-dump")
        {
            var current = JsonNode.Parse(dump)!.AsArray();
            if (emptySnapshots > 0) --emptySnapshots;
            else foreach (var node in loaded) current.Add(node!.DeepClone());
            return Task.FromResult(current.ToJsonString());
        }
        if (arguments.Contains("--property=ActiveState")) return Task.FromResult(loaded.Count == 0 ? "inactive" : "active");
        if (arguments.Contains("show")) return Task.FromResult("loaded");
        if (arguments.Contains("reset-failed")) return Task.FromResult("");
        if (failNextRestart)
        {
            failNextRestart = false;
            throw new IOException("test service failure");
        }
        loaded.Clear();
        if (arguments.Contains("restart"))
        {
            emptySnapshots = 2;
            var graph = JsonNode.Parse(File.ReadAllText(config))!.AsObject();
            foreach (var module in graph["context.modules"]!.AsArray().Where(
                node => (string?)node?["name"] == "libpipewire-module-filter-chain"))
            {
                foreach (var side in new[] { "playback.props", "capture.props" })
                {
                    var props = module!["args"]![side]!.DeepClone();
                    loaded.Add(new JsonObject { ["id"] = 100 + loaded.Count, ["type"] = "PipeWire:Interface:Node",
                        ["info"] = new JsonObject { ["props"] = props } });
                }
            }
        }
        return Task.FromResult("");
    }
    using var platform = new LinuxAudioPlatform(directory.FullName, Run);
    Check((await platform.GetStatusAsync("usb-a")).Connection == EffectConnection.Disabled, "Absent filter not marked off");
    await platform.ApplyAsync("usb-a", new(Spatial: false, GainDb: -6));
    Check((await platform.GetStatusAsync("usb-a")).Connection == EffectConnection.Pending, "Unlinked filter marked connected");
    var linked = JsonNode.Parse(dump)!.AsArray();
    linked.Add(JsonNode.Parse("""
        {"id":125,"type":"PipeWire:Interface:Link","info":{"output-node-id":100,"input-node-id":10,"state":"paused"}}
        """));
    string noLink = dump;
    dump = linked.ToJsonString();
    var paused = await platform.GetStatusAsync("usb-a");
    Check(paused.Connection == EffectConnection.Configured, "Paused link not detected");
    dump = dump.Replace("paused", "active");
    var active = await platform.GetStatusAsync("usb-a");
    Check(active.Connection == EffectConnection.Configured && active.Detail != paused.Detail, "Active and paused links conflated");
    dump = dump.Replace("\"input-node-id\":10", "\"input-node-id\":11");
    Check((await platform.GetStatusAsync("usb-a")).Connection == EffectConnection.Pending, "Wrong target treated as connected");
    dump = noLink;
    try { await platform.CompareAsync("usb-a", ComparisonMode.WithoutCrossfeed); throw new Exception("Inactive Crossfeed compared"); }
    catch (InvalidOperationException) { }
    await platform.ApplyAsync("usb-b", new(Spatial: false, GainDb: -2));
    Check((await platform.GetOutputsAsync()).Count == 3, "Own sinks exposed");
    Check((await platform.GetStatusAsync("usb-a")).Applied?.GainDb == -6, "Second apply lost first");
    Check((await platform.GetStatusAsync("usb-b")).Applied?.GainDb == -2, "Wrong second gain");
    failNextRestart = true;
    try { await platform.ApplyAsync("usb-a", new(Spatial: false, GainDb: -4)); throw new Exception("Service failure hidden"); }
    catch (IOException e) when (e.Message == "test service failure") { }
    Check((await platform.GetStatusAsync("usb-a")).Applied?.GainDb == -6, "Rollback lost previous profile");
    var previous = dump;
    var missing = JsonNode.Parse(dump)!.AsArray();
    missing.Remove(missing.Single(i => (int?)i?["id"] == 10));
    dump = missing.ToJsonString();
    Check((await platform.GetOutputsAsync()).Single(x => x.Id == "usb-a") is { IsAvailable: false },
        "Unplugged selection lost");
    Check((await platform.GetStatusAsync("usb-a")) is { Available: false, Applied: null, Connection: EffectConnection.Disconnected },
        "Unplugged falsely active");
    dump = previous;
    await platform.ApplyAsync("usb-a", null);
    Check((await platform.GetStatusAsync("usb-b")).Applied?.GainDb == -2, "Disable crossed outputs");
    await platform.ApplyAsync("usb-b", null);
    Check(!File.Exists(config), "Autostart config still present");
}
finally { directory.Delete(recursive: true); }
Console.WriteLine("Linux enumeration, routing configuration, persistence, rollback and monitors passed.");

static void Check(bool result, string failure)
{
    if (!result) throw new InvalidOperationException(failure);
}
