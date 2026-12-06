using System.Text.Json;
using ProAtmos.Core;
using ProAtmos.Direct;
using ProAtmos.Platform.Linux;

internal static class GraphChecks
{
    internal static void Run()
    {
        var stereo = new OutputDevice("~test!\"usb\\monitor", "Контрольный выход", 48000, 2, 3);
        var flat = new DirectEffectSettings(Spatial: false);
        using var bare = Arguments(stereo, flat);
        var input = bare.RootElement.GetProperty("capture.props");
        var playback = bare.RootElement.GetProperty("playback.props");
        Require(input.GetProperty("filter.smart.target").GetProperty("node.name").GetString() == stereo.Id);
        Require(input.GetProperty("node.link-group").GetString() == playback.GetProperty("node.link-group").GetString());
        Require(input.GetProperty("pro-atmos.owned").GetBoolean() && playback.GetProperty("pro-atmos.owned").GetBoolean());
        Require(playback.GetProperty("node.dont-fallback").GetBoolean() && playback.GetProperty("node.linger").GetBoolean());
        Require(Graph(bare).GetProperty("outputs").GetArrayLength() == stereo.Channels);
        using var other = Arguments(stereo with { Id = "other", Name = stereo.Name }, flat);
        Require(other.RootElement.GetProperty("capture.props").GetProperty("node.link-group").GetString()
            != input.GetProperty("node.link-group").GetString());

        var band = new EqBand(EqBandType.Peak, 1200, -3, 0.8, EqChannel.Left);
        using var reversed = Arguments(stereo, flat with { Bands = [band] }, positions: ["FR", "FL"]);
        var reversedGraph = Graph(reversed);
        var left = reversedGraph.GetProperty("nodes").EnumerateArray().Single(n => Label(n) == "bq_peaking");
        Require(left.GetProperty("control").GetProperty("Freq").GetDouble() == 1200);
        var feeds = reversedGraph.GetProperty("links").EnumerateArray().Single();
        Require(feeds.GetProperty("output").GetString() == "copy1:Out");
        Require(feeds.GetProperty("input").GetString() == left.GetProperty("name").GetString() + ":In");
        using var aux = Arguments(stereo, flat, positions: ["AUX5", "AUX6"]);
        Require(aux.RootElement.GetProperty("capture.props").GetProperty("audio.position")[0].GetString() == "AUX5");
        try
        {
            Arguments(stereo, flat with { Bands = [band] }, positions: ["AUX5", "AUX6"]).Dispose();
            throw new InvalidDataException("AUX without a channel mapping was accepted as FL.");
        }
        catch (NotSupportedException) { }

        using var crossfeed = Arguments(stereo, flat with { Crossfeed = true });
        var crossNodes = Graph(crossfeed).GetProperty("nodes").EnumerateArray().ToArray();
        Require(crossNodes.Single(n => Label(n) == "bq_lowpass").GetProperty("control").GetProperty("Q").GetDouble() == 0.5);
        var delay = crossNodes.Single(n => Label(n) == "delay").GetProperty("control").GetProperty("Delay (s)");
        Require((int)(delay.GetSingle() * stereo.SampleRate) == 12);

        string directory = Directory.CreateTempSubdirectory("pro-atmos-graph-").FullName;
        try
        {
            var spatial = flat with { Spatial = true, DepthPercent = 75, RoomStyle = RoomStyle.Wide };
            using var room = Arguments(stereo, spatial, directory, ["FR", "FL"]);
            var graph = Graph(room);
            var convolvers = graph.GetProperty("nodes").EnumerateArray().Where(n => Label(n) == "convolver").ToArray();
            Require(convolvers.Length == 4);
            var links = graph.GetProperty("links").EnumerateArray().ToArray();
            foreach (var filter in convolvers)
            {
                var config = filter.GetProperty("config");
                int channel = config.GetProperty("channel").GetInt32();
                var link = links.Single(item => item.GetProperty("input").GetString() == filter.GetProperty("name").GetString() + ":In");
                Require(link.GetProperty("output").GetString() == (channel < 2 ? "copy1:Out" : "copy0:Out"));
            }
            string path = convolvers[0].GetProperty("config").GetProperty("filename").GetString()!;
            var reference = EffectPlan.Create(spatial, stereo.SampleRate, 2, 3).Room!;
            using var reader = new BinaryReader(File.OpenRead(path));
            Require(new string(reader.ReadChars(4)) == "RIFF");
            Require(reader.ReadInt32() + 8 == reader.BaseStream.Length);
            reader.BaseStream.Position = 20;
            Require(reader.ReadInt16() == 3 && reader.ReadInt16() == 4 && reader.ReadInt32() == stereo.SampleRate);
            reader.BaseStream.Position = 50;
            Require(new string(reader.ReadChars(4)) == "data");
            Require(reader.ReadInt32() == 16 * reference.LL.Length);
            for (int i = 0; i < reference.LL.Length; i++)
                Require(reader.ReadSingle() == reference.LL[i] && reader.ReadSingle() == reference.LR[i]
                    && reader.ReadSingle() == reference.RL[i] && reader.ReadSingle() == reference.RR[i]);
            Require(reader.BaseStream.Position == reader.BaseStream.Length);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static JsonDocument Arguments(OutputDevice device, DirectEffectSettings settings,
        string? assets = null, IReadOnlyList<string>? positions = null)
    {
        using var config = JsonDocument.Parse(FilterChain.Build(device, settings, "test", assets, positions));
        var module = config.RootElement.GetProperty("context.modules").EnumerateArray()
            .Single(value => value.GetProperty("name").GetString() == "libpipewire-module-filter-chain");
        return JsonDocument.Parse(module.GetProperty("args").GetRawText());
    }

    private static JsonElement Graph(JsonDocument arguments) => arguments.RootElement.GetProperty("filter.graph");
    private static string? Label(JsonElement node) => node.GetProperty("label").GetString();
    private static void Require(bool condition)
    {
        if (!condition) throw new InvalidDataException("The generated PipeWire filter graph did not match its contract.");
    }
}
