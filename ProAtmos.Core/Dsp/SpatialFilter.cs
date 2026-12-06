using System;
using System.Buffers.Binary;
using System.Numerics;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Dsp;

internal readonly record struct Speaker(int Elevation, int Azimuth, float Weight, float LeftMix, float RightMix)
{
    public static Speaker[] Layout(int channels, int mask)
    {
        if (mask == 0)
            mask = channels switch
            {
                1 => 0x4, 2 => 0x3, 3 => 0x7, 4 => 0x33, 5 => 0x37,
                6 => 0x3f, 7 => 0x70f, 8 => 0x63f, 12 => 0x2d63f,
                _ => throw new ArgumentException(Text("Renderer.MaskRequired"), nameof(channels))
            };
        if ((mask & ~0x3ffff) != 0 || channels <= 0 || BitOperations.PopCount((uint)mask) != channels)
            throw new ArgumentException(Text("Renderer.MaskMismatch"), nameof(mask));

        var result = new Speaker[channels];
        int index = 0;
        bool hasSides = (mask & 0x600) != 0;
        bool hasBacks = (mask & 0x30) != 0;
        const float side = 0.70710678f;
        for (int bit = 1; bit <= 0x20000; bit <<= 1)
        {
            if ((mask & bit) == 0) continue;
            result[index++] = bit switch
            {
                0x1 => new(0, -30, 1, 1, 0), 0x2 => new(0, 30, 1, 0, 1),
                0x4 => new(0, 0, 1, channels == 1 ? 1 : side, channels == 1 ? 1 : side),
                0x8 => new(0, 0, 0.5f, 0.5f, 0.5f),
                0x10 => new(0, hasSides ? -150 : -110, 1, side, 0),
                0x20 => new(0, hasSides ? 150 : 110, 1, 0, side),
                0x40 => new(0, -15, 1, side, 0), 0x80 => new(0, 15, 1, 0, side),
                0x100 => new(0, 180, 1, 0.5f, 0.5f),
                0x200 => new(0, hasBacks ? -90 : -110, 1, side, 0),
                0x400 => new(0, hasBacks ? 90 : 110, 1, 0, side),
                0x800 => new(90, 0, 1, 0.5f, 0.5f),
                0x1000 => new(40, -45, 1, side, 0), 0x2000 => new(40, 0, 1, 0.5f, 0.5f),
                0x4000 => new(40, 45, 1, 0, side),
                0x8000 => new(40, -135, 1, side, 0), 0x10000 => new(40, 180, 1, 0.5f, 0.5f),
                0x20000 => new(40, 135, 1, 0, side),
                _ => throw new ArgumentOutOfRangeException(nameof(mask))
            };
        }
        return result;
    }

    public (float[] Left, float[] Right) Impulse(int rate)
    {
        byte[] raw = Convert.FromBase64String(KemarData.Get(Elevation, Math.Abs(Azimuth)));
        int taps = raw.Length / 4;
        var left = new float[taps];
        var right = new float[taps];
        int leftOffset = Azimuth < 0 ? 2 : 0;
        for (int i = 0; i < taps; i++)
        {
            left[i] = BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(i * 4 + leftOffset)) * (Weight / 32768);
            right[i] = BinaryPrimitives.ReadInt16LittleEndian(raw.AsSpan(i * 4 + 2 - leftOffset)) * (Weight / 32768);
        }
        return rate == 44100 ? (left, right) : (Resample(left, rate), Resample(right, rate));
    }

    private static float[] Resample(float[] source, int rate)
    {
        double ratio = rate / 44100.0;
        double cutoff = Math.Min(1, ratio);
        double radius = 12 / cutoff;
        int padding = (int)Math.Ceiling(radius * ratio);
        int length = (int)Math.Ceiling(source.Length * ratio) + 2 * padding;
        var output = new float[length];
        for (int n = 0; n < length; n++)
        {
            double position = (n - padding) / ratio;
            int first = Math.Max(0, (int)Math.Ceiling(position - radius));
            int last = Math.Min(source.Length - 1, (int)Math.Floor(position + radius));
            double sum = 0;
            for (int k = first; k <= last; k++)
            {
                double distance = position - k;
                double x = Math.PI * cutoff * distance;
                double sinc = Math.Abs(x) < 1e-10 ? 1 : Math.Sin(x) / x;
                double window = 0.5 + 0.5 * Math.Cos(Math.PI * distance / radius);
                sum += source[k] * sinc * window;
            }
            output[n] = (float)(sum * cutoff / ratio);
        }
        return output;
    }
}

internal sealed class SpatialFilter
{
    private readonly float[][] leftIr, rightIr, filterReal, filterImag;
    private readonly float[] inputReal, inputImag, mixReal, mixImag, overlapLeft, overlapRight;
    private readonly FftPlan fft;
    private readonly int channels;
    public int Taps { get; }
    public int BlockSize { get; }

    public SpatialFilter(int rate, Speaker[] speakers)
    {
        channels = speakers.Length;
        leftIr = new float[channels][];
        rightIr = new float[channels][];
        filterReal = new float[channels][];
        filterImag = new float[channels][];
        for (int c = 0; c < channels; c++)
            (leftIr[c], rightIr[c]) = speakers[c].Impulse(rate);
        Taps = leftIr[0].Length;
        BlockSize = (int)BitOperations.RoundUpToPowerOf2((uint)Taps);
        int n = 2 * BlockSize;
        fft = new FftPlan(n);
        inputReal = new float[n]; inputImag = new float[n];
        mixReal = new float[n]; mixImag = new float[n];
        overlapLeft = new float[n]; overlapRight = new float[n];
        for (int c = 0; c < channels; c++)
        {
            filterReal[c] = new float[n]; filterImag[c] = new float[n];
            leftIr[c].CopyTo(filterReal[c], 0);
            rightIr[c].CopyTo(filterImag[c], 0);
            fft.Transform(filterReal[c], filterImag[c], false);
        }
    }

    public void Reset()
    {
        Array.Clear(overlapLeft);
        Array.Clear(overlapRight);
    }

    public void Process(ReadOnlySpan<float> input, Span<float> output)
    {
        int frames = input.Length / channels;
        if (frames <= 8)
        {
            for (int i = 0; i < frames; i++)
            {
                for (int c = 0; c < channels; c++)
                {
                    float sample = input[i * channels + c];
                    if (sample == 0 || !float.IsFinite(sample)) continue;
                    for (int k = 0; k < Taps; k++)
                    {
                        overlapLeft[i + k] += sample * leftIr[c][k];
                        overlapRight[i + k] += sample * rightIr[c][k];
                    }
                }
            }
        }
        else
        {
            Array.Clear(mixReal);
            Array.Clear(mixImag);
            for (int c = 0; c < channels; c++)
            {
                bool audible = false;
                for (int i = 0; i < frames; i++)
                {
                    float v = input[i * channels + c];
                    inputReal[i] = float.IsFinite(v) ? v : 0;
                    audible |= inputReal[i] != 0;
                }
                if (!audible) continue;
                Array.Clear(inputReal, frames, inputReal.Length - frames);
                Array.Clear(inputImag);
                fft.Transform(inputReal, inputImag, false);
                for (int bin = 0; bin < inputReal.Length; bin += Vector<float>.Count)
                {
                    var x = new Vector<float>(inputReal, bin);
                    var y = new Vector<float>(inputImag, bin);
                    var h = new Vector<float>(filterReal[c], bin);
                    var j = new Vector<float>(filterImag[c], bin);
                    (new Vector<float>(mixReal, bin) + (x * h - y * j)).CopyTo(mixReal, bin);
                    (new Vector<float>(mixImag, bin) + (x * j + y * h)).CopyTo(mixImag, bin);
                }
            }
            fft.Transform(mixReal, mixImag, true);
            for (int i = 0; i < frames + Taps - 1; i++)
            {
                overlapLeft[i] += mixReal[i];
                overlapRight[i] += mixImag[i];
            }
        }
        for (int i = 0; i < frames; i++)
        {
            output[i * 2] = overlapLeft[i];
            output[i * 2 + 1] = overlapRight[i];
        }
        int tail = Taps - 1;
        Array.Copy(overlapLeft, frames, overlapLeft, 0, tail);
        Array.Copy(overlapRight, frames, overlapRight, 0, tail);
        Array.Clear(overlapLeft, tail, frames);
        Array.Clear(overlapRight, tail, frames);
    }
}

internal sealed class FftPlan
{
    private readonly int[] reversal;
    private readonly float[] cosine, sine;

    public FftPlan(int size)
    {
        reversal = new int[size];
        cosine = new float[size / 2]; sine = new float[size / 2];
        for (int k = 1; k < size; k++)
            reversal[k] = (reversal[k >> 1] >> 1) | ((k & 1) * (size >> 1));
        for (int k = 0; k < cosine.Length; k++)
        {
            cosine[k] = (float)Math.Cos(2 * Math.PI * k / size);
            sine[k] = (float)Math.Sin(2 * Math.PI * k / size);
        }
    }

    public void Transform(float[] real, float[] imag, bool inverse)
    {
        int size = reversal.Length;
        for (int i = 0; i < size; i++)
        {
            int j = reversal[i];
            if (j <= i) continue;
            (real[i], real[j]) = (real[j], real[i]);
            (imag[i], imag[j]) = (imag[j], imag[i]);
        }
        for (int width = 2; width <= size; width *= 2)
        {
            int half = width / 2;
            int stride = size / width;
            for (int start = 0; start < size; start += width)
                for (int k = 0; k < half; k++)
                {
                    int lo = start + k, hi = lo + half;
                    float wr = cosine[k * stride], wi = inverse ? sine[k * stride] : -sine[k * stride];
                    float r = real[hi] * wr - imag[hi] * wi;
                    float im = real[hi] * wi + imag[hi] * wr;
                    real[hi] = real[lo] - r; imag[hi] = imag[lo] - im;
                    real[lo] += r; imag[lo] += im;
                }
        }
        if (inverse)
            for (int i = 0; i < size; i++) { real[i] /= size; imag[i] /= size; }
    }
}
