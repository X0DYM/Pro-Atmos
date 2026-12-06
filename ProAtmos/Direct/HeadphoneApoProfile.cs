using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using NAudio.Wave;
using ProAtmos.Dsp;

namespace ProAtmos.Direct;

internal static class HeadphoneApoProfile
{
    public const string FileName = "profile.txt";
    private static readonly int[] CommonRates = [44100, 48000, 88200, 96000, 176400, 192000, 352800, 384000];
    private static readonly string[] Paths = ["ll", "lr", "rl", "rr", "cross"];

    private const string Depth = "proAtmosRoomK";

    public static void WriteProfile(string directory, int sampleRate, string? endpointGuid = null)
        => WriteAssets(directory, sampleRate, false, RoomStyle.Natural, endpointGuid);

    public static void WriteAdjustableProfile(string directory, int sampleRate, RoomStyle style = RoomStyle.Natural)
        => WriteAssets(directory, sampleRate, true, style, null);

    public static void AppendAdjustable(StringBuilder output, int sampleRate, int depthPercent,
        RoomStyle style = RoomStyle.Natural)
    {
        HeadphoneRoom.ValidateRate(sampleRate);
        HeadphoneRoom.ValidateDepth(depthPercent);
        output.AppendLine(FormattableString.Invariant($"Eval: {Depth} = {depthPercent / 50d:0.00}"));
        output.AppendLine(FormattableString.Invariant($"Include: {AssetDirectory(sampleRate, style, adjustable: true)}\\{FileName}"));
    }

    internal static string AssetDirectory(int sampleRate, RoomStyle style, bool adjustable)
    {
        string prefix = style == RoomStyle.Wide ? "pro-atmos-room-wide-v1-" :
            adjustable ? "pro-atmos-room-v3-" : "pro-atmos-v2-";
        return FormattableString.Invariant($"{prefix}{sampleRate}");
    }

    internal static IEnumerable<int> Rates(int sampleRate) => CommonRates.Append(sampleRate).Distinct().Order();

    public static bool HasCompleteAssets(string directory, int sampleRate, bool adjustable = true)
    {
        HeadphoneRoom.ValidateRate(sampleRate);
        var profilePath = Path.Combine(directory, FileName);
        if (!File.Exists(profilePath)) return false;
        var configuration = File.ReadAllText(profilePath);
        if (!configuration.TrimEnd().EndsWith("EndIf:", StringComparison.Ordinal)) return false;
        var commands = configuration.Split('\n', StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        foreach (int rate in Rates(sampleRate))
        {
            if (!commands.Contains(FormattableString.Invariant($"If: sampleRate == {rate} and inputChannelCount == 2 and outputChannelCount == 2")))
                return false;
            long? expectedSamples = null;
            foreach (string prefix in adjustable ? Paths : Paths[..4])
            {
                string name = FormattableString.Invariant($"{prefix}-{rate}.wav");
                if (!commands.Contains($"Convolution: {name}")) return false;
                var file = new FileInfo(Path.Combine(directory, name));
                if (!file.Exists || file.Length < 44L + HeadphoneRoom.Frames(rate, 27) * sizeof(float)) return false;
                try
                {
                    using var wav = new WaveFileReader(file.FullName);
                    if (wav.WaveFormat.Encoding != WaveFormatEncoding.IeeeFloat || wav.WaveFormat.BitsPerSample != 32 ||
                        wav.WaveFormat.Channels != 1 || wav.WaveFormat.SampleRate != rate ||
                        wav.SampleCount < HeadphoneRoom.Frames(rate, 27) || wav.SampleCount > HeadphoneRoom.Frames(rate, 100) ||
                        wav.Length > file.Length - 44L)
                        return false;
                    expectedSamples ??= wav.SampleCount;
                    if (wav.SampleCount != expectedSamples) return false;
                }
                catch (Exception error) when (error is IOException or FormatException or ArgumentException)
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static void WriteAssets(string directory, int sampleRate, bool adjustable, RoomStyle style,
        string? endpointGuid)
    {
        HeadphoneRoom.ValidateRate(sampleRate);
        Guid? device = endpointGuid is null ? null : Guid.Parse(endpointGuid);
        Directory.CreateDirectory(directory);

        var lines = new List<string>
        {
            "# KEMAR HRTF (c) 1994 MIT Media Laboratory, Bill Gardner and Keith Martin",
            "Stage: post-mix"
        };
        if (device is { } guid)
            lines.Add($"Device: {guid:B}");
        foreach (int rate in Rates(sampleRate))
            WriteRate(directory, rate, lines, adjustable, style);
        File.WriteAllLines(Path.Combine(directory, FileName), lines, new UTF8Encoding(false));
    }

    private static void WriteRate(string directory, int sampleRate, List<string> lines, bool adjustable, RoomStyle style)
    {
        var room = HeadphoneRoom.Create(sampleRate, style);
        string rate = sampleRate.ToString(CultureInfo.InvariantCulture);
        WriteImpulse(directory, $"ll-{rate}.wav", sampleRate, room.LL);
        WriteImpulse(directory, $"lr-{rate}.wav", sampleRate, room.LR);
        WriteImpulse(directory, $"rl-{rate}.wav", sampleRate, room.RL);
        WriteImpulse(directory, $"rr-{rate}.wav", sampleRate, room.RR);
        lines.Add($"If: sampleRate == {rate} and inputChannelCount == 2 and outputChannelCount == 2");
        if (adjustable)
        {
            WriteImpulse(directory, $"cross-{rate}.wav", sampleRate, room.Cross);
            lines.AddRange([
                $"If: {Depth} != 1",
                "Copy: PROATMOSDL=L PROATMOSDR=R PROATMOSD=R+-1*L",
                "Channel: PROATMOSDL PROATMOSDR",
                FormattableString.Invariant($"Delay: {room.Arrival} samples"),
                "Channel: PROATMOSD",
                $"Convolution: cross-{rate}.wav",
                FormattableString.Invariant($"Copy: PROATMOSBL={room.Scale:G17}*PROATMOSDL+PROATMOSD PROATMOSBR={room.Scale:G17}*PROATMOSDR+-1*PROATMOSD"),
                "EndIf:",
                $"If: {Depth} != 0"
            ]);
        }
        lines.AddRange([
            "Copy: PROATMOSLL=L PROATMOSLR=L PROATMOSRL=R PROATMOSRR=R",
            "Channel: PROATMOSLL",
            $"Convolution: ll-{rate}.wav",
            "Channel: PROATMOSLR",
            $"Convolution: lr-{rate}.wav",
            "Channel: PROATMOSRL",
            $"Convolution: rl-{rate}.wav",
            "Channel: PROATMOSRR",
            $"Convolution: rr-{rate}.wav",
            "Copy: L=PROATMOSLL+PROATMOSRL R=PROATMOSLR+PROATMOSRR"
        ]);
        if (adjustable)
        {
            lines.AddRange([
                "EndIf:",
                $"If: {Depth} != 1",
                FormattableString.Invariant($"Eval: proAtmosBound = {Depth} < 1 ? (1-{Depth})*{room.BaseBound:G17}+{Depth}*{HeadphoneRoom.Ceiling:G17} : (2-{Depth})*{HeadphoneRoom.Ceiling:G17}+({Depth}-1)*{room.DeepBound:G17}"),
                FormattableString.Invariant($"Eval: proAtmosTrim = min(1.0,{HeadphoneRoom.Ceiling:G17}/proAtmosBound)"),
                $"If: {Depth} == 0",
                "Copy: L=`proAtmosTrim`*PROATMOSBL R=`proAtmosTrim`*PROATMOSBR",
                "Else:",
                $"Copy: L=`proAtmosTrim*(1-{Depth})`*PROATMOSBL+`proAtmosTrim*{Depth}`*L R=`proAtmosTrim*(1-{Depth})`*PROATMOSBR+`proAtmosTrim*{Depth}`*R",
                "EndIf:",
                "EndIf:"
            ]);
        }
        lines.Add(adjustable ? "Channel: all" : "Channel: L R");
        lines.Add("EndIf:");
    }


    internal static (float[] LL, float[] LR, float[] RL, float[] RR) RoomResponse(int sampleRate, int depthPercent,
        RoomStyle style = RoomStyle.Natural) => HeadphoneRoom.Response(sampleRate, depthPercent, style);

    private static void WriteImpulse(string directory, string file, int rate, float[] impulse)
    {
        using var output = new WaveFileWriter(Path.Combine(directory, file), WaveFormat.CreateIeeeFloatWaveFormat(rate, 1));
        output.Write(MemoryMarshal.AsBytes(impulse.AsSpan()));
    }
}
