using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ProAtmos.Core;
using ProAtmos.Direct;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Platform.Linux;

internal static class FilterChain
{
    private static readonly JsonSerializerOptions ConfigJson = new() { WriteIndented = true };
    private static readonly string[] SpeakerPositions =
        ["FL", "FR", "FC", "LFE", "RL", "RR", "FLC", "FRC", "RC", "SL", "SR", "TC",
         "TFL", "TFC", "TFR", "TRL", "TRC", "TRR"];
    private static readonly int[] CommonRates =
        [8000, 11025, 16000, 22050, 24000, 32000, 44100, 48000, 88200, 96000, 176400, 192000, 352800, 384000];

    internal static EqChannel Channel(string position)
    {
        int index = position == "MONO" ? 2 : Array.IndexOf(SpeakerPositions, position);
        return index < 0 ? EqChannel.All : (EqChannel)(1 << index);
    }

    internal static string Build(OutputDevice output, DirectEffectSettings settings, string profileToken,
        string? assetDirectory = null, IReadOnlyList<string>? positions = null, ComparisonMode preview = ComparisonMode.None)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(output.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(profileToken);
        if (output.Channels is < 1 or > 64)
            throw new NotSupportedException(Text("Linux.ChannelRange"));
        settings.Validate();
        string[] layout = ResolveLayout(output, positions);
        int left = Array.IndexOf(layout, "FL"), right = Array.IndexOf(layout, "FR");
        if ((settings.Spatial || settings.Crossfeed || settings.HasHeadphoneTuning) &&
            (output.Channels != 2 || left < 0 || right < 0))
            throw new NotSupportedException(Text("Linux.FilterStereo"));
        if (layout.Length == 0 && settings.GetBands().Any(band => band.IsActive && band.Channel != EqChannel.All))
            throw new NotSupportedException(Text("Linux.ChannelOrder"));
        int mask = layout.Aggregate(0, (bits, name) => bits | (int)Channel(name));
        if (settings.GetBands().Any(band => band.IsActive && band.Channel != EqChannel.All &&
            (mask & (int)band.Channel) == 0))
            throw new NotSupportedException(Text("Linux.ChannelMissing"));
        var plan = EffectPlan.Create(settings, output.SampleRate, output.Channels, mask, preview);
        var graph = new Graph(output.Channels);
        graph.AddStage(plan.InputBands, plan.InputGainDb - (plan.Crossfeed ? 2.7 : 0), layout, output.SampleRate);
        if (plan.Room is { } room)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(assetDirectory);
            string impulsePath = WriteImpulse(assetDirectory, output.SampleRate, room);
            graph.ConvolveRoom(impulsePath, left, right);
        }
        if (plan.Crossfeed) graph.Crossfeed(output.SampleRate, left, right);
        graph.AddStage(plan.OutputBands, plan.OutputGainDb, layout, output.SampleRate);

        string suffix = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(output.Id)))[..24];
        string group = $"pro-atmos.{suffix}";
        Dictionary<string, object> NodeProperties(string name) => new()
        {
            ["node.name"] = name,
            ["node.description"] = $"Pro-Atmos · {output.Name}",
            ["node.link-group"] = group,
            ["pro-atmos.owned"] = true,
            ["pro-atmos.profile"] = profileToken,
            ["pro-atmos.target"] = output.Id,
            ["audio.rate"] = output.SampleRate,
            ["audio.channels"] = output.Channels,
            ["stream.dont-remix"] = true
        };
        var capture = NodeProperties($"pro-atmos.input-{suffix}");
        var playback = NodeProperties($"pro-atmos.output-{suffix}");
        if (layout.Length != 0)
            capture["audio.position"] = playback["audio.position"] = layout;
        capture["media.class"] = "Audio/Sink";
        capture["filter.smart"] = true;
        capture["filter.smart.name"] = group;
        capture["filter.smart.target"] = new Dictionary<string, string> { ["node.name"] = output.Id };
        capture["priority.session"] = 0;
        playback["node.passive"] = true;
        playback["node.dont-fallback"] = true;
        playback["node.linger"] = true;
        var arguments = new Dictionary<string, object>
        {
            ["capture.props"] = capture, ["playback.props"] = playback, ["filter.graph"] = graph.Configuration()
        };
        return JsonSerializer.Serialize(new Dictionary<string, object>
        {
            ["context.spa-libs"] = new Dictionary<string, string>
            {
                ["audio.convert.*"] = "audioconvert/libspa-audioconvert", ["support.*"] = "support/libspa-support"
            },
            ["context.modules"] = new object[]
            {
                new { name = "libpipewire-module-rt", flags = new[] { "ifexists", "nofail" } },
                new { name = "libpipewire-module-protocol-native" },
                new { name = "libpipewire-module-client-node" },
                new { name = "libpipewire-module-adapter" },
                new { name = "libpipewire-module-filter-chain", args = arguments }
            }
        }, ConfigJson);
    }

    private static string[] ResolveLayout(OutputDevice output, IReadOnlyList<string>? positions)
    {
        if (positions is { Count: > 0 })
        {
            if (positions.Count != output.Channels || positions.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException(Text("Linux.ChannelCount"));
            return positions.ToArray();
        }
        var known = SpeakerPositions.Where(position => (output.ChannelMask & (int)Channel(position)) != 0).ToArray();
        if (known.Length == output.Channels) return known;
        return output.Channels == 1 ? ["MONO"] : [];
    }

    private static string WriteImpulse(string directory, int sampleRate, StereoImpulse room)
    {
        Directory.CreateDirectory(directory);
        string file = Path.GetFullPath(Path.Combine(directory, "room.wav"));
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        int frames = room.LL.Length;
        int bytes = checked(frames * 4 * sizeof(float));
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var wav = new BinaryWriter(stream))
            {
                wav.Write("RIFF"u8);
                wav.Write(50 + bytes);
                wav.Write("WAVEfmt "u8);
                wav.Write(18);
                wav.Write((short)3);
                wav.Write((short)4);
                wav.Write(sampleRate);
                wav.Write(checked(sampleRate * 16));
                wav.Write((short)16);
                wav.Write((short)32);
                wav.Write((short)0);
                wav.Write("fact"u8);
                wav.Write(4);
                wav.Write(frames);
                wav.Write("data"u8);
                wav.Write(bytes);
                for (int i = 0; i < frames; i++)
                {
                    wav.Write(room.LL[i]);
                    wav.Write(room.LR[i]);
                    wav.Write(room.RL[i]);
                    wav.Write(room.RR[i]);
                }
                stream.Flush(true);
            }
            File.Move(temporary, file, true);
            return file;
        }
        finally { File.Delete(temporary); }
    }

    private sealed class Graph
    {
        private readonly List<object> nodes = [];
        private readonly List<object> links = [];
        private readonly string[] inputs;
        private readonly string[] outputs;

        public Graph(int channels)
        {
            inputs = new string[channels];
            outputs = new string[channels];
            for (int i = 0; i < channels; i++)
            {
                string copy = Add("copy");
                inputs[i] = copy + ":In";
                outputs[i] = copy + ":Out";
            }
        }

        public object Configuration() => new { nodes, links, inputs, outputs };

        private string Add(string label, object? control = null, object? config = null)
        {
            string name = label + nodes.Count;
            var node = new Dictionary<string, object> { ["type"] = "builtin", ["name"] = name, ["label"] = label };
            if (control != null) node["control"] = control;
            if (config != null) node["config"] = config;
            nodes.Add(node);
            return name;
        }

        private string Append(string source, string label, object? control = null, object? config = null)
        {
            string node = Add(label, control, config);
            links.Add(new { output = source, input = node + ":In" });
            return node + ":Out";
        }

        private string Mix(string first, string second)
        {
            string node = Add("mixer");
            links.Add(new { output = first, input = node + ":In 1" });
            links.Add(new { output = second, input = node + ":In 2" });
            return node + ":Out";
        }

        public void AddStage(EqBand[] bands, double gainDb, IReadOnlyList<string> layout, int sampleRate)
        {
            for (int i = 0; i < outputs.Length; i++)
            {
                string port = outputs[i];
                if (gainDb != 0) port = Append(port, "linear", new { Mult = Math.Pow(10, gainDb / 20) });
                foreach (var band in bands)
                {
                    if (band.Channel != EqChannel.All && (layout.Count == 0 || band.Channel != Channel(layout[i])))
                        continue;
                    if (band.CutStrengthPercent < 100)
                    {
                        port = AppendFractionalCut(port, band, sampleRate);
                        continue;
                    }
                    string label = band.Type switch
                    {
                        EqBandType.Peak => "bq_peaking", EqBandType.LowShelf => "bq_lowshelf",
                        EqBandType.HighShelf => "bq_highshelf", EqBandType.LowPass => "bq_lowpass",
                        EqBandType.HighPass => "bq_highpass", _ => throw new ArgumentOutOfRangeException(nameof(bands))
                    };
                    port = Append(port, label, new { Freq = band.FrequencyHz, band.Q, Gain = band.GainDb });
                }
                outputs[i] = port;
            }
        }

        private string AppendFractionalCut(string port, EqBand band, int sampleRate)
        {
            var cut = FractionalCut.From(band);
            var coefficients = CommonRates.Append(sampleRate).Distinct().Select(rate =>
            {
                double[] c = rate > 2 * band.FrequencyHz ? cut.Coefficients(band, rate) : [1, 0, 0, 0, 0];
                return new { rate, b0 = c[0], b1 = c[1], b2 = c[2], a0 = 1, a1 = c[3], a2 = c[4] };
            }).ToArray();
            return Append(port, "bq_raw", config: new { coefficients });
        }

        public void ConvolveRoom(string impulse, int left, int right)
        {
            string Path(string from, int channel) =>
                Append(from, "convolver", config: new { filename = impulse, channel });
            string l = outputs[left], r = outputs[right];
            outputs[left] = Mix(Path(l, 0), Path(r, 2));
            outputs[right] = Mix(Path(l, 1), Path(r, 3));
        }

        public void Crossfeed(int sampleRate, int left, int right)
        {
            string l = outputs[left], r = outputs[right];
            string difference = Mix(r, Append(l, "invert"));
            string low = Append(difference, "bq_lowpass", new { Freq = 700, Q = 0.5 });
            int frames = (int)Math.Round(sampleRate * 0.00025, MidpointRounding.AwayFromZero);
            float delaySeconds = MathF.BitIncrement((float)frames / sampleRate);
            var delay = new Dictionary<string, float> { ["Delay (s)"] = delaySeconds };
            var buffer = new Dictionary<string, double> { ["max-delay"] = 0.002 };
            string delayed = Append(low, "delay", delay, buffer);
            string cross = Append(delayed, "linear", new { Mult = 0.18 });
            outputs[left] = Mix(l, cross);
            outputs[right] = Mix(r, Append(cross, "invert"));
        }
    }
}
