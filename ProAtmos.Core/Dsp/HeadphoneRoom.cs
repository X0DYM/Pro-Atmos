using ProAtmos.Direct;

namespace ProAtmos.Dsp;

public static class HeadphoneRoom
{
    public static readonly double Ceiling = Math.Pow(10, -1.0 / 20);

    internal static void ValidateRate(int sampleRate)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 1000);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sampleRate, 1_536_000);
    }

    internal static void ValidateDepth(int depthPercent)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(depthPercent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(depthPercent, 100);
    }

    public sealed record Kernel(float[] LL, float[] LR, float[] RL, float[] RR, float[] Cross,
        int Arrival, double Scale, double BaseBound, double DeepBound);

    private static readonly object CacheLock = new();
    private static (int Rate, RoomStyle Style, Kernel? Room) displayCache;

    public static (float[] LL, float[] LR, float[] RL, float[] RR) Response(int sampleRate, int depthPercent,
        RoomStyle style = RoomStyle.Natural)
    {
        ValidateRate(sampleRate);
        ValidateDepth(depthPercent);
        Kernel room;
        lock (CacheLock)
        {
            if (displayCache.Rate != sampleRate || displayCache.Style != style)
                displayCache = (sampleRate, style, Create(sampleRate, style));
            room = displayCache.Room!;
        }
        double k = depthPercent / 50d;
        double bound = k < 1 ? (1 - k) * room.BaseBound + k * Ceiling : (2 - k) * Ceiling + (k - 1) * room.DeepBound;
        double trim = k == 1 ? 1 : Math.Min(1, Ceiling / bound);
        float[] Combine(float[] full, bool sameEar)
        {
            var result = new float[full.Length];
            for (int i = 0; i < full.Length; i++)
            {
                double baseline = sameEar ? (i == room.Arrival ? room.Scale : 0) - room.Cross[i] : room.Cross[i];
                result[i] = (float)(trim * ((1 - k) * baseline + k * full[i]));
            }
            return result;
        }
        return (Combine(room.LL, true), Combine(room.LR, false), Combine(room.RL, false), Combine(room.RR, true));
    }

    public static Kernel Create(int rate, RoomStyle style)
    {
        ValidateRate(rate);
        if (!Enum.IsDefined(style))
            throw new ArgumentOutOfRangeException(nameof(style));

        var (measuredNear, measuredFar) = Speaker.Layout(2, 0x3)[0].Impulse(rate);
        int nearArrival = Arrival(measuredNear);
        int farArrival = Arrival(measuredFar);
        int tail = Frames(rate, 12);
        int length = Math.Max(measuredFar.Length + tail, Frames(rate, 27));
        var cross = new float[length];

        AddBand(cross, farArrival, tail, rate, 245, 2200, 0.15);
        double measuredGain = 0.065 / AbsoluteSum(measuredFar);
        for (int i = 0; i < measuredFar.Length; i++)
            cross[i] += (float)(measuredFar[i] * measuredGain);
        AddLowPass(cross, nearArrival, tail, rate, 245,
            -measuredGain * measuredFar.Sum(sample => (double)sample));

        var ll = cross.Select(sample => -sample).ToArray();
        var rr = (float[])ll.Clone();
        ll[nearArrival] += 1;
        rr[nearArrival] += 1;
        var lr = (float[])cross.Clone();
        var rl = (float[])cross.Clone();
        AddBand(ll, Frames(rate, 6.7), tail, rate, 350, 3900, 0.035);
        AddBand(rr, Frames(rate, 7.3), tail, rate, 350, 3900, 0.035);
        AddBand(lr, Frames(rate, 4.8), tail, rate, 350, 4300, 0.046);
        AddBand(rl, Frames(rate, 5.5), tail, rate, 350, 4300, 0.046);
        AddBand(lr, Frames(rate, 10.1), tail, rate, 490, 3600, -0.024);
        AddBand(rl, Frames(rate, 11.4), tail, rate, 490, 3600, -0.024);

        if (style == RoomStyle.Wide)
        {
            AddSideReflection(ll, rl, rate, 7.8, 7, 380, 4200, 0.06);
            AddSideReflection(rr, lr, rate, 9.2, 7, 380, 4200, 0.06);
            AddSideReflection(ll, rl, rate, 12.6, 8, 480, 3400, -0.016);
            AddSideReflection(rr, lr, rate, 15, 8, 480, 3400, -0.016);
        }

        double worstCaseGain = Math.Max(AbsoluteSum(ll) + AbsoluteSum(rl), AbsoluteSum(lr) + AbsoluteSum(rr));
        float scale = (float)(Ceiling / worstCaseGain);
        foreach (float[] impulse in new[] { ll, lr, rl, rr, cross })
            for (int i = 0; i < impulse.Length; i++)
                impulse[i] *= scale;
        double baseBound = 0, deepLeft = 0, deepRight = 0;
        for (int i = 0; i < length; i++)
        {
            double opposite = cross[i];
            double direct = (i == nearArrival ? (double)scale : 0) - opposite;
            baseBound += Math.Abs(direct) + Math.Abs(opposite);
            deepLeft += Math.Abs(2d * ll[i] - direct) + Math.Abs(2d * rl[i] - opposite);
            deepRight += Math.Abs(2d * rr[i] - direct) + Math.Abs(2d * lr[i] - opposite);
        }
        return new(ll, lr, rl, rr, cross, nearArrival, scale, baseBound, Math.Max(deepLeft, deepRight));
    }

    internal static int Frames(int rate, double milliseconds) =>
        Math.Max(1, (int)Math.Round(rate * milliseconds / 1000));

    private static int Arrival(float[] impulse)
    {
        int strongest = 0;
        for (int i = 1; i < impulse.Length; i++)
            if (Math.Abs(impulse[i]) > Math.Abs(impulse[strongest]))
                strongest = i;
        return strongest;
    }

    private static double AbsoluteSum(float[] impulse) => impulse.Sum(sample => Math.Abs((double)sample));

    private static void AddBand(float[] target, int offset, int frames, int rate, double low, double high, double gain)
    {
        AddLowPass(target, offset, frames, rate, high, gain);
        AddLowPass(target, offset, frames, rate, low, -gain);
    }

    private static void AddSideReflection(float[] direct, float[] opposite, int rate, double delayMs,
        double durationMs, double low, double high, double gain)
    {
        int offset = Frames(rate, delayMs);
        int frames = Frames(rate, durationMs);
        AddBand(direct, offset, frames, rate, low, high, gain);
        AddBand(opposite, offset, frames, rate, low, high, -gain);
    }

    private static void AddLowPass(float[] target, int offset, int frames, int rate, double cutoff, double gain)
    {
        double pole = Math.Exp(-2 * Math.PI * Math.Min(cutoff, rate * 0.45) / rate);
        double sample = gain * (1 - pole) / (1 - Math.Pow(pole, frames));
        for (int i = 0; i < frames; i++, sample *= pole)
            target[i + offset] += (float)sample;
    }

}
