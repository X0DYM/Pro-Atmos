using NAudio.Dsp;

namespace ProAtmos.Audio;

internal static class SpectrumAnalysis
{
    private const int FftOrder = 12;
    internal const float FloorDbfs = -120;

    internal const int FftLength = 1 << FftOrder;
    internal const int BinCount = FftLength / 2 + 1;

    private static readonly float[] Window = Enumerable.Range(0, FftLength)
        .Select(index => (float)FastFourierTransform.HannWindow(index, FftLength)).ToArray();
    private static readonly float CoherentGain = Window.Average();

    internal static bool Calculate(ReadOnlySpan<float> samples, int channels,
        Complex[] transform, Span<float> bins)
    {
        bins.Clear();
        bool hasSignal = false;
        for (int channel = 0; channel < channels; channel++)
        {
            bool nonzero = false;
            for (int index = 0, position = channel; index < FftLength; index++, position += channels)
            {
                float sample = samples[position] * Window[index];
                transform[index] = new Complex { X = sample };
                nonzero |= sample != 0;
            }
            if (!nonzero)
                continue;

            hasSignal = true;
            FastFourierTransform.FFT(true, FftOrder, transform);
            for (int bin = 0; bin < BinCount; bin++)
            {
                float real = transform[bin].X;
                float imaginary = transform[bin].Y;
                bins[bin] = Math.Max(bins[bin], real * real + imaginary * imaginary);
            }
        }

        for (int bin = 0; bin < BinCount; bin++)
        {
            float scale = (bin is 0 or BinCount - 1 ? 1f : 2f) / CoherentGain;
            bins[bin] = Math.Max(FloorDbfs, 10 * MathF.Log10(bins[bin] * scale * scale));
        }
        return hasSignal;
    }
}
