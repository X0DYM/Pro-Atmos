using System.Text.Json;
using System.Text;
using ProAtmos.Core;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Platform.Linux;

internal sealed record PipeWireOutput(OutputDevice Device, string[] Positions);
internal sealed record FilterNode(int Id, string Target, string Token, bool IsInput);

internal sealed class PipeWireSnapshot
{
    internal readonly Dictionary<string, PipeWireOutput> Outputs = new(StringComparer.Ordinal);
    internal readonly List<FilterNode> Filters = [];
    internal readonly HashSet<(int From, int To)> Links = [];
    internal readonly Dictionary<string, int> NodeIds = new(StringComparer.Ordinal);
    internal bool WirePlumber { get; private set; }
    internal int GraphRate { get; private set; }

    internal static PipeWireSnapshot Parse(string json)
    {
        using var document = ParseDocument(json);
        var snapshot = new PipeWireSnapshot();
        var objects = document.RootElement.EnumerateArray().ToArray();
        string? defaultName = null;
        var devices = new Dictionary<int, JsonElement>();
        foreach (var item in objects)
        {
            var info = Get(item, "info");
            var props = Get(info, "props");
            switch (Value(item, "type"))
            {
                case "PipeWire:Interface:Client":
                    snapshot.WirePlumber |= Value(props, "application.process.binary") == "wireplumber"
                        || Value(props, "application.name") == "WirePlumber";
                    break;
                case "PipeWire:Interface:Device":
                    devices[Number(item, "id")] = props;
                    break;
                case "PipeWire:Interface:Link":
                    if (Value(info, "state") is "active" or "paused")
                        snapshot.Links.Add((Number(info, "output-node-id"), Number(info, "input-node-id")));
                    break;
                case "PipeWire:Interface:Metadata":
                    string? metadataName = Value(Get(item, "props"), "metadata.name");
                    foreach (var entry in Array(Get(item, "metadata")))
                    {
                        if (Number(entry, "subject") != 0) continue;
                        if (metadataName == "default" && Value(entry, "key") == "default.audio.sink")
                            defaultName = Value(Get(entry, "value"), "name");
                        if (metadataName == "settings" && Value(entry, "key") == "clock.rate")
                            snapshot.GraphRate = Number(entry, "value");
                    }
                    break;
            }
        }
        foreach (var item in objects.Where(x => Value(x, "type") == "PipeWire:Interface:Node"))
        {
            var info = Get(item, "info");
            var props = Get(info, "props");
            var name = Value(props, "node.name");
            if (string.IsNullOrWhiteSpace(name)) continue;
            int id = Number(item, "id");
            string? mediaClass = Value(props, "media.class");
            if (string.Equals(Value(props, "pro-atmos.owned"), "true", StringComparison.OrdinalIgnoreCase))
            {
                string? target = Value(props, "pro-atmos.target");
                string? token = Value(props, "pro-atmos.profile");
                if (target is not null && token is not null)
                    snapshot.Filters.Add(new(id, target, token, mediaClass == "Audio/Sink"));
                continue;
            }
            if (mediaClass != "Audio/Sink") continue;
            var format = Array(Get(Get(info, "params"), "Format")).FirstOrDefault();
            var positions = Positions(Get(format, "position"));
            if (positions.Length == 0) positions = Positions(Get(props, "audio.position"));
            int channels = Number(format, "channels");
            if (channels <= 0) channels = Number(props, "audio.channels");
            if (channels <= 0) channels = positions.Length;
            if (positions.Length != channels) positions = [];
            int rate = Number(format, "rate");
            if (rate <= 0) rate = Number(props, "audio.rate");
            devices.TryGetValue(Number(props, "device.id"), out var device);
            string display = Value(props, "node.description") ?? Value(props, "node.nick") ?? name;
            string? codec = Value(props, "api.bluez5.codec");
            string? profile = Value(props, "api.bluez5.profile");
            bool bluetooth = name.StartsWith("bluez_", StringComparison.Ordinal)
                || Value(device, "device.api") == "bluez5" || codec is not null || profile is not null;
            var detail = new List<string>();
            string? interfaceName = Value(device, "device.description");
            if (!string.IsNullOrEmpty(interfaceName) && interfaceName != display) detail.Add(interfaceName);
            if (bluetooth)
                detail.Add("Bluetooth · " + (codec ?? Text("Linux.UnknownCodec")) + (profile is null ? "" : $" · {profile}"));
            else if (Value(device, "device.bus") == "usb") detail.Add("USB Audio");
            if (rate <= 0) detail.Add(Text("Linux.UnknownRate"));
            bool available = Value(info, "state") != "error";
            if (!available) detail.Add(Text("Linux.NodeError"));
            var output = new OutputDevice(name, display, Math.Max(0, rate), Math.Max(0, channels),
                ChannelMask(positions), name == defaultName, available, string.Join(" · ", detail));
            if (!snapshot.Outputs.TryAdd(name, new(output, positions)))
            {
                var existing = snapshot.Outputs[name];
                snapshot.Outputs[name] = existing with { Device = existing.Device with { IsAvailable = false,
                    Detail = Text("Linux.DuplicateNodeNames") } };
                snapshot.NodeIds.Remove(name);
                continue;
            }
            snapshot.NodeIds.Add(name, id);
        }
        foreach (var group in snapshot.Outputs.Values.GroupBy(x => x.Device.Name, StringComparer.CurrentCultureIgnoreCase)
                     .Where(g => g.Count() > 1).ToArray())
            foreach (var item in group)
                snapshot.Outputs[item.Device.Id] = item with { Device = item.Device with
                    { Name = $"{item.Device.Name} · {item.Device.Id}" } };
        return snapshot;
    }

    internal static JsonDocument ParseDocument(string raw)
    {
        try { return JsonDocument.Parse(raw); }
        catch (JsonException)
        {
            const string opening = "\n        \"PropInfo\": [\n";
            const string closing = "\n        ]";
            string text = raw.ReplaceLineEndings("\n");
            int start = text.IndexOf(opening, StringComparison.Ordinal);
            if (start < 0) throw;
            var clean = new StringBuilder(text.Length);
            int copied = 0;
            do
            {
                int end = text.IndexOf(closing, start + opening.Length, StringComparison.Ordinal);
                if (end < 0) throw;
                clean.Append(text, copied, start - copied).Append("\n        \"PropInfo\": []");
                copied = end + closing.Length;
                start = text.IndexOf(opening, copied, StringComparison.Ordinal);
            } while (start >= 0);
            clean.Append(text, copied, text.Length - copied);
            return JsonDocument.Parse(clean.ToString());
        }
    }

    internal bool HasFilter(string target, string token) =>
        Filters.Any(n => n.IsInput && n.Target == target && n.Token == token)
        && Filters.Any(n => !n.IsInput && n.Target == target && n.Token == token);

    internal bool HasLink(string target, string token) =>
        NodeIds.TryGetValue(target, out int id)
        && Filters.Any(n => !n.IsInput && n.Target == target && n.Token == token && Links.Contains((n.Id, id)));

    private static int ChannelMask(string[] positions)
    {
        int mask = 0;
        foreach (string position in positions)
        {
            int bit = (int)FilterChain.Channel(position);
            if (bit == 0 || (mask & bit) != 0) return 0;
            mask |= bit;
        }
        return mask;
    }

    private static string[] Positions(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array => value.EnumerateArray().Select(p => p.ToString()).ToArray(),
        JsonValueKind.String => value.GetString()!.Split([' ', ',', '\t', '\r', '\n', '[', ']', '"'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
        _ => []
    };

    private static IEnumerable<JsonElement> Array(JsonElement element) =>
        element.ValueKind == JsonValueKind.Array ? element.EnumerateArray() : [];

    private static JsonElement Get(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) ? value : default;

    private static int Number(JsonElement element, string key) => int.TryParse(Value(element, key), out int n) ? n : -1;

    private static string? Value(JsonElement element, string key)
    {
        var value = Get(element, key);
        return value.ValueKind is JsonValueKind.Number or JsonValueKind.String
            or JsonValueKind.True or JsonValueKind.False ? value.ToString() : null;
    }
}
