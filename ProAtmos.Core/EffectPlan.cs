using ProAtmos.Direct;
using ProAtmos.Dsp;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Core;

public sealed record StereoImpulse(float[] LL, float[] LR, float[] RL, float[] RR);

public sealed record EffectPlan(EqBand[] InputBands, EqBand[] OutputBands, double InputGainDb,
    double OutputGainDb, StereoImpulse? Room, bool Crossfeed)
{
    public double CrossfeedGainDb { get; private init; }

    public static EffectPlan Create(DirectEffectSettings settings, int sampleRate, int channels, int channelMask,
        ComparisonMode preview = ComparisonMode.None)
    {
        settings.Validate();
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 1000);
        ArgumentOutOfRangeException.ThrowIfLessThan(channels, 1);
        if (channels != 2 && (settings.Spatial || settings.Crossfeed))
            throw new NotSupportedException(Text("Effects.SpatialStereo"));
        if (channels == 2 && channelMask == 0)
            channelMask = 3;

        var inputBands = settings.GetBands()
            .Where(band => band.IsActive && band.FrequencyHz * 2 < sampleRate &&
                (band.Channel == EqChannel.All || (channelMask & (int)band.Channel) != 0))
            .ToArray();
        double inputGain = settings.UsePostProcessingGain ? 0 : settings.GainDb;
        double outputGain = settings.UsePostProcessingGain ? settings.GainDb : 0;
        bool headphoneTuning = channelMask == 3 && channels == 2 && settings.HasHeadphoneTuning;
        EqBand[] outputBands = headphoneTuning
            ? settings.GetHeadphoneBands().Where(band => band.IsActive && band.FrequencyHz * 2 < sampleRate).ToArray() : [];
        double trim = headphoneTuning
            ? HeadphoneInputLevel(inputBands, outputBands, sampleRate, inputGain, settings.HeadphoneCorrection?.EffectivePreampDb ?? 0,
                preview) - inputGain
            : UserTrim(settings, inputBands, sampleRate);
        StereoImpulse? room = null;
        if (settings.Spatial)
        {
            double wideTrim = settings.RoomStyle == RoomStyle.Wide && !headphoneTuning
                ? Math.Max(0, inputGain - 1) : 0;
            if (preview == ComparisonMode.WithoutRoom)
            {
                double roomTrim = RoomComparison.BypassTrimDb(sampleRate, settings.DepthPercent, settings.RoomStyle);
                trim += !headphoneTuning ? Math.Min(roomTrim - wideTrim, -Math.Max(0, inputGain)) : roomTrim;
            }
            else
            {
                var (ll, lr, rl, rr) = HeadphoneRoom.Response(sampleRate, settings.DepthPercent, settings.RoomStyle);
                room = new(ll, lr, rl, rr);
                trim -= wideTrim;
            }
        }

        bool crossfeed = settings.Crossfeed && sampleRate > 1400;
        return new(inputBands, preview is ComparisonMode.WithoutHeadphones or ComparisonMode.WithoutHeadphoneCandidate ? [] : outputBands,
            inputGain + trim, outputGain, room, crossfeed && preview != ComparisonMode.WithoutCrossfeed)
        {
            CrossfeedGainDb = crossfeed ? -2.7 : 0
        };
    }

    private static double UserTrim(DirectEffectSettings settings, EqBand[] bands, int rate)
    {
        if (!settings.HasHeadphoneTuning && settings.UseLegacyHeadroom &&
            settings.QuickBands is null && settings.Bands is not { Length: > 0 })
            return -bands.Sum(band => Math.Max(0, band.GainDb));
        return -Math.Ceiling(EqResponse.HeadroomDb(bands, rate) * 100) / 100;
    }

    internal static double HeadphoneInputLevel(EqBand[] user, EqBand[] model, int rate, double gain, double preamp,
        ComparisonMode preview)
    {
        var corrected = new EqResponse([.. user, .. model], rate);
        double correctedPeak = corrected.HeadroomDb();
        double level = BelowPeak(gain + preamp, correctedPeak);
        if (preview is ComparisonMode.WithoutHeadphones or ComparisonMode.HeadphoneCandidate or ComparisonMode.WithoutHeadphoneCandidate)
        {
            var original = new EqResponse(user, rate);
            double match = RelativePinkLevel(original, corrected, rate);
            double dryPeak = original.HeadroomDb();
            double candidateLimit = -dryPeak - match;
            if (preview != ComparisonMode.WithoutHeadphones && candidateLimit < level)
                level = BelowPeak(candidateLimit, correctedPeak);
            if (preview != ComparisonMode.HeadphoneCandidate)
                level = BelowPeak(level + match, dryPeak);
        }
        return level;
    }

    internal static double BelowPeak(double requested, double peak) =>
        Math.Floor(Math.Min(requested, -peak) * 100) / 100;

    internal static double RelativePinkLevel(EqResponse original, EqResponse corrected, int sampleRate)
    {
        const int samplesPerChannel = 96;
        double upper = Math.Min(20000, sampleRate * 0.499);
        double before = 0, after = 0;
        foreach (var channel in new[] { EqChannel.Left, EqChannel.Right })
        {
            for (int i = 0; i < samplesPerChannel; ++i)
            {
                double frequency = 20 * Math.Pow(upper / 20, (i + 0.5) / samplesPerChannel);
                before += Math.Pow(10, original.GainAt(frequency, channel) / 10);
                after += Math.Pow(10, corrected.GainAt(frequency, channel) / 10);
            }
        }
        return before > 0 && after > 0 ? 10 * Math.Log10(after / before) : 0;
    }
}
