using System;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Dsp;

public enum RenderMode { Game, MusicDirect, MusicCrossfeed, MusicSpeakers }

public sealed record RenderSettings(RenderMode Mode = RenderMode.Game, float GainDb = 0,
    float BassDb = 0, float MidDb = 0, float TrebleDb = 0);

public sealed class HeadphoneRenderer
{
    public const string DataCredit = "KEMAR HRTF © 1994 MIT Media Laboratory. Bill Gardner and Keith Martin. https://sound.media.mit.edu/resources/KEMAR.html";
    private readonly Speaker[] speakers;
    private readonly bool normalStereo;
    private readonly float crossfeedAlpha;
    private readonly double limiterRelease;
    private readonly float[] crossfeedDelay;
    private readonly PeakingFilter[] eq = new PeakingFilter[3];
    private SpatialFilter? spatial;
    private RenderSettings? current;
    private float gain;
    private double limiterGain = 1, crossfeedLow;
    private int delayPosition;

    public int SampleRate { get; }
    public int Channels => speakers.Length;
    public int FilterTailFrames => UsesHrtf(current!.Mode) ? spatial!.Taps - 1 : 0;

    public HeadphoneRenderer(int sampleRate, int channels, int channelMask, RenderSettings? settings = null)
    {
        if (sampleRate is < 1000 or > 1536000)
            throw new ArgumentOutOfRangeException(nameof(sampleRate), Text("Renderer.Rate"));
        SampleRate = sampleRate;
        speakers = Speaker.Layout(channels, channelMask);
        normalStereo = channels == 2 && channelMask is 0 or 3;
        crossfeedDelay = new float[Math.Max(1, (int)Math.Round(sampleRate * 0.00025))];
        crossfeedAlpha = (float)(1 - Math.Exp(-2 * Math.PI * 700 / sampleRate));
        limiterRelease = 1 - Math.Exp(-1.0 / (0.06 * sampleRate));
        SetSettings(settings ?? new RenderSettings());
    }

    public void SetSettings(RenderSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings == current) return;
        if (!Enum.IsDefined(settings.Mode) || !InRange(settings.GainDb, -60, 24) ||
            !InRange(settings.BassDb, -12, 12) || !InRange(settings.MidDb, -12, 12) ||
            !InRange(settings.TrebleDb, -12, 12))
            throw new ArgumentOutOfRangeException(nameof(settings), Text("Renderer.Settings"));

        if (UsesHrtf(settings.Mode))
            spatial ??= new SpatialFilter(SampleRate, speakers);
        if (settings.Mode != current?.Mode) Reset();
        if (settings.BassDb != current?.BassDb) eq[0] = new PeakingFilter(SampleRate, 125, 0.7, settings.BassDb);
        if (settings.MidDb != current?.MidDb) eq[1] = new PeakingFilter(SampleRate, 1000, 1, settings.MidDb);
        if (settings.TrebleDb != current?.TrebleDb) eq[2] = new PeakingFilter(SampleRate, 6000, 0.7, settings.TrebleDb);
        gain = MathF.Pow(10, settings.GainDb / 20);
        current = settings;
    }

    private static bool InRange(float value, float min, float max) => value >= min && value <= max;
    private static bool UsesHrtf(RenderMode mode) => mode is RenderMode.Game or RenderMode.MusicSpeakers;

    public void Reset()
    {
        spatial?.Reset();
        foreach (ref var filter in eq.AsSpan()) filter.Reset();
        Array.Clear(crossfeedDelay);
        delayPosition = 0;
        crossfeedLow = 0;
        limiterGain = 1;
    }

    public void Process(ReadOnlySpan<float> input, Span<float> stereoOutput)
    {
        int frames = input.Length / Channels;
        if (input.Length % Channels != 0 || frames > stereoOutput.Length / 2)
            throw new ArgumentException(Text("Renderer.Buffer"));
        if (frames == 0) return;
        var output = stereoOutput[..(frames * 2)];
        if (input.Overlaps(output)) throw new ArgumentException(Text("Renderer.Overlap"));
        var mode = current!.Mode;
        if (UsesHrtf(mode))
        {
            int position = 0;
            while (position < frames)
            {
                int count = Math.Min(frames - position, spatial!.BlockSize);
                spatial.Process(input.Slice(position * Channels, count * Channels), output.Slice(position * 2, count * 2));
                position += count;
            }
        }
        else if (normalStereo)
            input.CopyTo(output);
        else
            Downmix(input, output);

        for (int i = 0; i < frames; i++)
        {
            float left = Finite(output[2 * i]), right = Finite(output[2 * i + 1]);
            if (mode == RenderMode.MusicCrossfeed)
            {
                crossfeedLow += crossfeedAlpha * (((double)right - left) - crossfeedLow);
                float difference = 0.18f * crossfeedDelay[delayPosition];
                crossfeedDelay[delayPosition] = (float)Math.Clamp(crossfeedLow, -float.MaxValue, float.MaxValue);
                if (++delayPosition == crossfeedDelay.Length) delayPosition = 0;
                left += difference;
                right -= difference;
            }
            foreach (ref var filter in eq.AsSpan())
                filter.Process(ref left, ref right);
            left = Finite(left * gain);
            right = Finite(right * gain);
            float peak = Math.Max(Math.Abs(left), Math.Abs(right));
            double ceiling = peak > 1 ? 1d / peak : 1;
            if (ceiling < limiterGain) limiterGain = ceiling;
            else if (limiterGain < 1)
            {
                limiterGain += (ceiling - limiterGain) * limiterRelease;
                if (ceiling == 1 && limiterGain > 0.99999f) limiterGain = 1;
            }
            output[2 * i] = (float)(left * limiterGain);
            output[2 * i + 1] = (float)(right * limiterGain);
        }
    }

    private void Downmix(ReadOnlySpan<float> input, Span<float> output)
    {
        for (int i = 0; i < input.Length / Channels; i++)
        {
            float left = 0, right = 0;
            for (int c = 0; c < Channels; c++)
            {
                float sample = Finite(input[i * Channels + c]);
                left += sample * speakers[c].LeftMix;
                right += sample * speakers[c].RightMix;
            }
            output[2 * i] = left;
            output[2 * i + 1] = right;
        }
    }

    private static float Finite(float v) => float.IsFinite(v) ? v : 0;
}

internal struct PeakingFilter
{
    private readonly double b0, b1, b2, a1, a2;
    private readonly bool active;
    private double zl1, zl2, zr1, zr2;

    public PeakingFilter(int rate, double frequency, double q, float gainDb)
    {
        this = default;
        if (gainDb == 0 || frequency >= rate / 2.0) return;
        double omega = 2 * Math.PI * frequency / rate;
        double amplitude = Math.Pow(10, gainDb / 40);
        double alpha = Math.Sin(omega) / (2 * q);
        double a0 = 1 + alpha / amplitude;
        b0 = (1 + alpha * amplitude) / a0;
        b1 = -2 * Math.Cos(omega) / a0;
        b2 = (1 - alpha * amplitude) / a0;
        a1 = b1;
        a2 = (1 - alpha / amplitude) / a0;
        active = true;
    }

    public void Reset() => zl1 = zl2 = zr1 = zr2 = 0;

    public void Process(ref float left, ref float right)
    {
        if (!active) return;
        double yl = b0 * left + zl1, yr = b0 * right + zr1;
        zl1 = b1 * left - a1 * yl + zl2; zl2 = b2 * left - a2 * yl;
        zr1 = b1 * right - a1 * yr + zr2; zr2 = b2 * right - a2 * yr;
        left = (float)yl; right = (float)yr;
    }
}
