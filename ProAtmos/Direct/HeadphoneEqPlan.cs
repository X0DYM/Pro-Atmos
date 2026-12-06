using System.Text;
using ProAtmos.Core;

namespace ProAtmos.Direct;

internal static class HeadphoneEqPlan
{
    internal static void AppendInput(StringBuilder output, DirectEffectSettings settings, int sampleRate, int channelMask,
        double inputGainDb, ComparisonMode mode)
    {
        EqBand[] stereoBands = settings.GetBands()
            .Where(band => band.IsActive && band.Channel is EqChannel.All or EqChannel.Left or EqChannel.Right)
            .ToArray();
        EqBand[] modelBands = settings.GetHeadphoneBands().Where(band => band.IsActive).ToArray();
        if (channelMask == 3)
        {
            output.AppendLine("Channel: all")
                .AppendLine("If: inputChannelCount == 2 and outputChannelCount == 2");
            AppendLevels(output, stereoBands, modelBands, sampleRate, inputGainDb,
                settings.HeadphoneCorrection?.EffectivePreampDb ?? 0, mode);
            ApoEqualizer.AppendFilters(output, stereoBands, 3);
            output.AppendLine("Channel: all").AppendLine("Else:");
        }
        AppendPreamp(output, inputGainDb);
        ApoEqualizer.Append(output, settings, sampleRate, channelMask);
        if (channelMask == 3)
            output.AppendLine("EndIf:");
    }

    internal static void AppendOutput(StringBuilder output, DirectEffectSettings settings, int channelMask)
    {
        if (channelMask != 3)
            return;
        output.AppendLine("If: inputChannelCount == 2 and outputChannelCount == 2").AppendLine("Channel: L R");
        foreach (var band in settings.GetHeadphoneBands().Where(band => band.IsActive))
            ApoEqualizer.AppendBand(output, band);
        output.AppendLine("Channel: all").AppendLine("EndIf:");
    }

    private static void AppendLevels(StringBuilder output, EqBand[] user, EqBand[] model, int sampleRate,
        double gain, double authorPreamp, ComparisonMode mode)
    {
        bool bypass = mode is ComparisonMode.WithoutHeadphones or ComparisonMode.WithoutHeadphoneCandidate;
        double fallbackPeak = EqResponse.FallbackHeadroomDb(bypass ? user : [.. user, .. model]);
        double fallback = EffectPlan.BelowPeak(gain + Math.Min(0, authorPreamp), fallbackPeak);
        var levels = ApoEqualizer.Rates.Append(sampleRate).Distinct()
            .GroupBy(rate => EffectPlan.HeadphoneInputLevel(user, model, rate, gain, authorPreamp, mode))
            .Where(group => group.Key != fallback).ToArray();
        for (int i = 0; i < levels.Length; ++i)
        {
            string condition = string.Join(" or ", levels[i].Select(rate =>
                FormattableString.Invariant($"sampleRate == {rate}")));
            output.AppendLine((i == 0 ? "If: " : "ElseIf: ") + condition);
            AppendPreamp(output, levels[i].Key);
        }
        if (levels.Length > 0)
            output.AppendLine("Else:");
        AppendPreamp(output, fallback);
        if (levels.Length > 0)
            output.AppendLine("EndIf:");
    }

    private static void AppendPreamp(StringBuilder output, double db)
    {
        if (db != 0)
            output.AppendLine(FormattableString.Invariant($"Preamp: {db:0.##} dB"));
    }

}
