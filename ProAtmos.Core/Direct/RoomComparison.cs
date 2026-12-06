using ProAtmos.Dsp;

namespace ProAtmos.Direct;

internal static class RoomComparison
{
    private static readonly object CacheLock = new();
    private static (int Rate, int Depth, RoomStyle Style, double TrimDb) cached;

    internal static double BypassTrimDb(int sampleRate, int depthPercent, RoomStyle style)
    {
        lock (CacheLock)
        {
            if ((cached.Rate, cached.Depth, cached.Style) != (sampleRate, depthPercent, style))
                cached = (sampleRate, depthPercent, style, EstimateTrimDb(sampleRate, depthPercent, style));
            return cached.TrimDb;
        }
    }

    private static double EstimateTrimDb(int sampleRate, int depthPercent, RoomStyle style)
    {
        var (ll, lr, rl, rr) = HeadphoneRoom.Response(sampleRate, depthPercent, style);
        const int bins = 96;
        double maximum = Math.Min(20000, sampleRate * 0.499);
        double power = 0;
        for (int bin = 0; bin < bins; bin++)
        {
            double frequency = 20 * Math.Pow(maximum / 20, (bin + 0.5) / bins);
            var (sinStep, cosStep) = Math.SinCos(2 * Math.PI * frequency / sampleRate);
            double cos = 1, sin = 0;
            double nearLeftReal = 0, nearLeftImaginary = 0, farLeftReal = 0, farLeftImaginary = 0;
            double nearRightReal = 0, nearRightImaginary = 0, farRightReal = 0, farRightImaginary = 0;
            for (int frame = 0; frame < ll.Length; frame++)
            {
                nearLeftReal += ll[frame] * cos;
                nearLeftImaginary += ll[frame] * sin;
                farLeftReal += rl[frame] * cos;
                farLeftImaginary += rl[frame] * sin;
                nearRightReal += rr[frame] * cos;
                nearRightImaginary += rr[frame] * sin;
                farRightReal += lr[frame] * cos;
                farRightImaginary += lr[frame] * sin;
                (cos, sin) = (cos * cosStep - sin * sinStep, sin * cosStep + cos * sinStep);
            }

            double independent = Power(nearLeftReal, nearLeftImaginary) + Power(farLeftReal, farLeftImaginary) +
                Power(nearRightReal, nearRightImaginary) + Power(farRightReal, farRightImaginary);
            double centered = Power(nearLeftReal + farLeftReal, nearLeftImaginary + farLeftImaginary) +
                Power(nearRightReal + farRightReal, nearRightImaginary + farRightImaginary);
            power += (independent + centered) / 4;
        }
        return Math.Min(0, 10 * Math.Log10(power / bins));
    }

    private static double Power(double real, double imaginary) => real * real + imaginary * imaginary;
}
