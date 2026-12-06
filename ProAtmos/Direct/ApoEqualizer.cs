using System.Globalization;
using System.Numerics;
using System.Text;

namespace ProAtmos.Direct;

internal static class ApoEqualizer
{
    internal static readonly int[] Rates = [8000, 16000, 22050, 24000, 32000, 44100, 48000, 88200,
        96000, 176400, 192000, 352800, 384000];

    internal static void Append(StringBuilder output, DirectEffectSettings settings, int sampleRate, int channelMask)
    {
        var bands = settings.GetBands().Where(band => band.IsActive &&
            (band.Channel == EqChannel.All || (channelMask & (int)band.Channel) != 0)).ToArray();
        if (bands.Length == 0)
            return;

        AppendHeadroom(output, bands, sampleRate);
        AppendFilters(output, bands, channelMask);
    }

    internal static void AppendFilters(StringBuilder output, IEnumerable<EqBand> bands, int channelMask)
    {
        foreach (var group in bands.GroupBy(band => band.Channel))
        {
            if (group.Key != EqChannel.All)
            {
                var channels = BitOperations.PopCount((uint)channelMask);
                output.AppendLine(FormattableString.Invariant($"If: outputChannelCount == {channels}"));
                output.AppendLine($"Channel: {ChannelName(group.Key, channelMask)}");
            }
            foreach (var band in group)
                AppendBand(output, band);
            if (group.Key != EqChannel.All)
                output.AppendLine("Channel: all").AppendLine("EndIf:");
        }
    }

    private static void AppendHeadroom(StringBuilder output, EqBand[] bands, int sampleRate)
    {
        var fallback = RoundUp(EqResponse.FallbackHeadroomDb(bands));
        if (fallback == 0)
            return;
        var groups = Rates.Append(sampleRate).Distinct()
            .GroupBy(rate => RoundUp(EqResponse.HeadroomDb(bands, rate)))
            .Where(group => group.Key != fallback);
        bool conditional = false;
        foreach (var group in groups)
        {
            var condition = string.Join(" or ", group.Select(rate =>
                FormattableString.Invariant($"sampleRate == {rate}")));
            output.AppendLine((conditional ? "ElseIf: " : "If: ") + condition);
            if (group.Key > 0)
                output.AppendLine($"Preamp: -{Number(group.Key)} dB");
            conditional = true;
        }
        if (conditional)
            output.AppendLine("Else:");
        output.AppendLine($"Preamp: -{Number(fallback)} dB");
        if (conditional)
            output.AppendLine("EndIf:");
    }

    private static string ChannelName(EqChannel channel, int channelMask) => channel switch
    {
        EqChannel.Left => "L",
        EqChannel.Right => "R",
        EqChannel.Center => "C",
        EqChannel.Lfe => "LFE",
        EqChannel.BackLeft => "RL",
        EqChannel.BackRight => "RR",
        EqChannel.BackCenter => "RC",
        EqChannel.SideLeft => "SL",
        EqChannel.SideRight => "SR",
        _ => (1 + BitOperations.PopCount((uint)(channelMask & ((int)channel - 1))))
            .ToString(CultureInfo.InvariantCulture)
    };

    internal static void AppendBand(StringBuilder output, EqBand band)
    {
        if (band.CutStrengthPercent < 100)
        {
            AppendFractionalCut(output, band);
            return;
        }
        var type = band.Type switch
        {
            EqBandType.Peak => "PK", EqBandType.LowShelf => "LSC", EqBandType.HighShelf => "HSC",
            EqBandType.HighPass => "HPQ", EqBandType.LowPass => "LPQ",
            _ => throw new ArgumentOutOfRangeException(nameof(band))
        };
        var gain = band.Type is EqBandType.HighPass or EqBandType.LowPass ? "" : $" Gain {Number(band.GainDb)} dB";
        var frequency = Number(band.FrequencyHz);
        if (frequency.IndexOf('.') == frequency.Length - 4 && frequency.Contains('.'))
            frequency += "0";
        output.AppendLine($"If: sampleRate > {Number(2 * band.FrequencyHz)}")
            .AppendLine($"Filter: ON {type} Fc {frequency} Hz{gain} Q {Number(band.Q)}")
            .AppendLine("EndIf:");
    }

    private static void AppendFractionalCut(StringBuilder output, EqBand band)
    {
        var cut = FractionalCut.From(band);
        output.AppendLine($"If: sampleRate > {Number(2 * band.FrequencyHz)}")
            .AppendLine($"Eval: proatmos_x=tan(pi*{Number(band.FrequencyHz)}/sampleRate)")
            .AppendLine("Eval: proatmos_x2=proatmos_x^2")
            .AppendLine($"Eval: proatmos_d=proatmos_x/{Number(band.Q)}")
            .AppendLine($"Eval: proatmos_b={Number(cut.Constant)}*proatmos_x2")
            .AppendLine($"Eval: proatmos_m={Number(cut.Damping)}*proatmos_x")
            .AppendLine($"Filter: ON IIR Order 2 Coefficients `proatmos_b+proatmos_m+{Number(cut.Quadratic)}` " +
                $"`2*(proatmos_b-{Number(cut.Quadratic)})` `proatmos_b-proatmos_m+{Number(cut.Quadratic)}` " +
                "`proatmos_x2+proatmos_d+1` `2*(proatmos_x2-1)` `proatmos_x2-proatmos_d+1`")
            .AppendLine("EndIf:");
    }

    private static string Number(double value) => value.ToString("0.###############", CultureInfo.InvariantCulture);

    private static double RoundUp(double value) => Math.Ceiling(value * 100) / 100;
}
