using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NAudio.Wave;
using ProAtmos.Direct;

internal static class RoomChecks
{
    private static readonly string[] Paths = ["ll", "lr", "rl", "rr"];
    private static readonly int[] Rates = [32000, 44100, 48000, 88200, 96000, 176400, 192000, 352800, 384000];

    public static void Run()
    {
        var temporary = Directory.CreateTempSubdirectory("proatmos-room-");
        try
        {
            string oldDirectory = Path.Combine(temporary.FullName, "v2");
            string roomDirectory = Path.Combine(temporary.FullName, "pro-atmos-room-v3-32000");
            HeadphoneApoProfile.WriteProfile(oldDirectory, 32000);
            HeadphoneApoProfile.WriteAdjustableProfile(roomDirectory, 32000);
            Require(HeadphoneApoProfile.HasCompleteAssets(roomDirectory, 32000), "The generated room is incomplete");
            VerifyApoProgram(roomDirectory);
            foreach (int rate in Rates)
            {
                foreach (string path in Paths)
                {
                    string name = $"{path}-{rate}.wav";
                    var legacy = File.ReadAllBytes(Path.Combine(oldDirectory, name));
                    var current = File.ReadAllBytes(Path.Combine(roomDirectory, name));
                    Require(legacy.AsSpan().SequenceEqual(current), $"50% WAV changed: {name}");
                }
                Require(File.Exists(Path.Combine(roomDirectory, $"cross-{rate}.wav")), $"Missing base at {rate} Hz");
            }

            var oldHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(oldDirectory, "ll-44100.wav"))));
            Require(oldHash == "321D1C6B152D8104C46D6E3456D839DB126D2E0AD3EAF1AD47F47D293CFC20C3",
                "The 44.1 kHz reference differs from the shipped x64 v2 impulse");
            foreach (int rate in new[] { 32000, 44100, 96000 })
                VerifyDepth(rate, oldDirectory);
            foreach (int rate in new[] { 44100, 48000, 96000, 192000, 384000 })
                VerifyWideRoom(rate);

            var configurations = new HashSet<string>();
            foreach (int depth in new[] { 0, 25, 50, 75, 100 })
            {
                var config = new StringBuilder();
                HeadphoneApoProfile.AppendAdjustable(config, 32000, depth);
                Require(config.ToString().Contains("pro-atmos-room-v3-32000", StringComparison.Ordinal),
                    $"Incorrect room asset directory at {depth}%");
                string firstLine = config.ToString().Split('\n')[0].TrimEnd();
                double weight = double.Parse(firstLine.Split('=')[1], CultureInfo.InvariantCulture);
                Near(weight, depth / 50d, 1e-12, "APO room coefficient");
                Require(configurations.Add(config.ToString()), $"Duplicate room setting at {depth}%");
            }
            File.WriteAllBytes(Path.Combine(roomDirectory, "cross-32000.wav"), [0]);
            Require(!HeadphoneApoProfile.HasCompleteAssets(roomDirectory, 32000), "A truncated base impulse was accepted");
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    private static void VerifyApoProgram(string directory)
    {
        var commands = File.ReadAllLines(Path.Combine(directory, HeadphoneApoProfile.FileName));
        int[] starts = Enumerable.Range(0, commands.Length)
            .Where(i => commands[i].StartsWith("If: sampleRate == ", StringComparison.Ordinal)).ToArray();
        Require(starts.Length == Rates.Length, "Wrong number of rate branches");
        for (int i = 0; i < starts.Length; i++)
        {
            int rate = Rates[i];
            var branch = commands[starts[i]..(i + 1 == starts.Length ? commands.Length : starts[i + 1])];
            Require(branch[0] == $"If: sampleRate == {rate} and inputChannelCount == 2 and outputChannelCount == 2",
                "Room impulses must be applied at their own rate on stereo only");
            var convolved = branch.Where(line => line.StartsWith("Convolution: ", StringComparison.Ordinal))
                .Select(line => line["Convolution: ".Length..]).ToHashSet(StringComparer.Ordinal);
            Require(convolved.SetEquals(Paths.Append("cross").Select(p => $"{p}-{rate}.wav")), "Wrong rate or missing room convolver");
            var delay = branch.Single(line => line.StartsWith("Delay: ", StringComparison.Ordinal)).Split(' ');
            Require(delay[^1] == "samples", "APO delay must preserve the exact arrival sample");
            int arrival = int.Parse(delay[1], CultureInfo.InvariantCulture);
            const string baseMix = "Copy: PROATMOSBL=";
            string mix = branch.Single(line => line.StartsWith(baseMix, StringComparison.Ordinal));
            double scale = double.Parse(mix[baseMix.Length..mix.IndexOf('*')], CultureInfo.InvariantCulture);
            var cross = ReadImpulse(Path.Combine(directory, $"cross-{rate}.wav"), rate);
            var baseline = Matrix(rate, 0);
            double trim = (baseline[0][arrival] + (double)baseline[2][arrival]) / scale;
            Require(trim is > 0 and <= 1.000001, "Invalid common trim for base");
            for (int sample = 0; sample < cross.Length; sample++)
            {
                double opposite = trim * cross[sample];
                double direct = trim * (sample == arrival ? scale : 0) - opposite;
                Near(baseline[0][sample], direct, 1e-6, "APO delay, gain or cross asset differs from the base response");
                Near(baseline[2][sample], opposite, 1e-6, "APO opposite-ear impulse differs from the base response");
            }
        }
    }

    private static void VerifyDepth(int rate, string oldDirectory)
    {
        float[][] old = Paths.Select(path => ReadImpulse(Path.Combine(oldDirectory, $"{path}-{rate}.wav"), rate)).ToArray();
        int direct = Array.IndexOf(old[0], old[0].Max());
        var baseRoom = Matrix(rate, 0);
        var midpoint = Matrix(rate, 50);
        for (int path = 0; path < Paths.Length; path++)
            Require(midpoint[path].AsSpan().SequenceEqual(old[path]), $"50% midpoint changed {Paths[path]} at {rate} Hz");

        double baseGain = baseRoom[0][direct] + baseRoom[2][direct];
        double midpointGain = midpoint[0][direct] + midpoint[2][direct];
        Require(baseGain > 0 && midpointGain > 0, "Room direct sound is missing");
        for (int i = 0; i < baseRoom[0].Length; i++)
        {
            double expectedMono = i == direct ? baseGain : 0;
            Near(baseRoom[0][i] + baseRoom[2][i], expectedMono, 1e-6, "Base left center response");
            Near(baseRoom[1][i] + baseRoom[3][i], expectedMono, 1e-6, "Base right center response");
        }

        double[] earlyMs = [6.7, 4.8, 5.5, 7.3];
        for (int path = 0; path < Paths.Length; path++)
        {
            int arrival = (int)Math.Round(earlyMs[path] * rate / 1000);
            double dc = 0;
            string arrivalError = $"Early arrival on {Paths[path]}";
            for (int i = 0; i < midpoint[path].Length; i++)
            {
                double reflection = midpoint[path][i] / midpointGain - baseRoom[path][i] / baseGain;
                dc += reflection;
                if (i < arrival) Near(reflection, 0, 1e-6, arrivalError);
                if (i == arrival) Require(Math.Abs(reflection) > 1e-5, $"Missing reflection on {Paths[path]}");
            }
            Near(dc, 0, 3e-6, $"Reflections changed DC on {Paths[path]}");
        }

        foreach (int depth in new[] { 0, 25, 50, 75, 100 })
        {
            var room = Matrix(rate, depth);
            double directGain = room[0][direct] + room[2][direct];
            double strength = depth / 50d;
            for (int path = 0; path < Paths.Length; path++)
            {
                for (int i = 0; i < room[path].Length; i++)
                {
                    double baseline = baseRoom[path][i] / baseGain;
                    double reflected = midpoint[path][i] / midpointGain - baseline;
                    Near(room[path][i] / directGain, baseline + strength * reflected, 1e-6,
                        "Unexpected change to the direct field or early reflection amplitude");
                }
            }
            double maxRow = Math.Max(AbsSum(room[0]) + AbsSum(room[2]), AbsSum(room[1]) + AbsSum(room[3]));
            Require(maxRow <= Math.Pow(10, -1d / 20) + 1e-6, $"Peak bound exceeds −1 dB at {rate} Hz, {depth}%");
        }
    }

    private static float[][] Matrix(int rate, int depth)
    {
        var (ll, lr, rl, rr) = HeadphoneApoProfile.RoomResponse(rate, depth);
        return [ll, lr, rl, rr];
    }

    private static void VerifyWideRoom(int rate)
    {
        int lateStart = (int)Math.Round(0.004 * rate);
        foreach (int depth in new[] { 0, 50, 100 })
        {
            var natural = Matrix(rate, depth);
            var (ll, lr, rl, rr) = HeadphoneApoProfile.RoomResponse(rate, depth, RoomStyle.Wide);
            int arrival = Array.IndexOf(natural[0], natural[0].Max());
            double naturalCenter = natural[0][arrival] + (double)natural[2][arrival];
            double wideCenter = ll[arrival] + (double)rl[arrival];
            double naturalLateEnergy = 0, wideLateEnergy = 0;
            for (int i = 0; i < ll.Length; i++)
            {
                Near((ll[i] + (double)rl[i]) / wideCenter,
                    (natural[0][i] + (double)natural[2][i]) / naturalCenter, 1e-6, "Wide room shifted mono left");
                Near((lr[i] + (double)rr[i]) / wideCenter,
                    (natural[1][i] + (double)natural[3][i]) / naturalCenter, 1e-6, "Wide room shifted mono right");
                if (i < lateStart)
                    continue;
                naturalLateEnergy += StereoDifferenceEnergy(natural[0][i], natural[1][i],
                    natural[2][i], natural[3][i], naturalCenter);
                wideLateEnergy += StereoDifferenceEnergy(ll[i], lr[i], rl[i], rr[i], wideCenter);
            }

            if (depth != 0)
                Require(10 * Math.Log10(wideLateEnergy / naturalLateEnergy) >= 3,
                    $"Wide late reflection energy is too close to Natural at {rate} Hz, {depth}%");
            double peak = Math.Max(AbsSum(ll) + AbsSum(rl), AbsSum(lr) + AbsSum(rr));
            Require(peak <= Math.Pow(10, -1d / 20) + 1e-6, $"Wide room peak exceeds −1 dB at {rate} Hz, {depth}%");
            double trim = RoomComparison.BypassTrimDb(rate, depth, RoomStyle.Wide);
            Require(trim is > -10 and < 0, "Room comparison trim did not match the approximate room level");
        }
    }

    private static double StereoDifferenceEnergy(float ll, float lr, float rl, float rr, double direct)
    {
        double left = (ll - (double)rl) / direct, right = (lr - (double)rr) / direct;
        return left * left + right * right;
    }

    private static float[] ReadImpulse(string path, int rate)
    {
        using var reader = new WaveFileReader(path);
        Require(reader.WaveFormat.Encoding == WaveFormatEncoding.IeeeFloat && reader.WaveFormat.Channels == 1
            && reader.WaveFormat.BitsPerSample == 32 && reader.WaveFormat.SampleRate == rate, "Invalid FIR format");
        byte[] bytes = new byte[checked((int)reader.Length)];
        reader.ReadExactly(bytes);
        float[] impulse = new float[bytes.Length / sizeof(float)];
        Buffer.BlockCopy(bytes, 0, impulse, 0, bytes.Length);
        return impulse;
    }

    private static double AbsSum(float[] values) => values.Sum(x => Math.Abs((double)x));

    private static void Near(double a, double b, double tolerance, string message)
    {
        if (!(Math.Abs(a - b) <= tolerance)) throw new InvalidDataException($"{message}: {a:R} vs {b:R}");
    }

    private static void Require(bool ok, string error)
    {
        if (!ok) throw new InvalidDataException(error);
    }
}
