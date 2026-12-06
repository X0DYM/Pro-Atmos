using NAudio.Dsp;
using ProAtmos.Audio;

internal static class SpectrumChecks
{
    public static void Run()
    {
        var frames = new float[EndpointSpectrum.FftLength * 2];
        var transform = new Complex[EndpointSpectrum.FftLength];
        var bins = new float[EndpointSpectrum.BinCount];

        const int toneBin = 85;
        for (int frame = 0; frame < EndpointSpectrum.FftLength; frame++)
        {
            var sample = 0.1f * (float)Math.Sin(2 * Math.PI * toneBin * frame / EndpointSpectrum.FftLength);
            frames[2 * frame] = sample;
            frames[2 * frame + 1] = -sample;
        }
        Require(EndpointSpectrum.Calculate(frames, 2, transform, bins) == EndpointSpectrumState.Available &&
            bins[toneBin] == bins.Max() && Math.Abs(bins[toneBin] + 20) < 0.02,
            "Opposite-phase stereo tones must retain their frequency and amplitude.");

        for (int frame = 0; frame < EndpointSpectrum.FftLength; frame++)
        {
            frames[2 * frame] = 0.5f;
            frames[2 * frame + 1] = frame % 2 == 0 ? 0.5f : -0.5f;
        }
        Require(EndpointSpectrum.Calculate(frames, 2, transform, bins) == EndpointSpectrumState.Available &&
            Math.Abs(bins[0] + 6.0206) < 0.02 && Math.Abs(bins[^1] + 6.0206) < 0.02,
            "DC and Nyquist bins must not receive the two-sided amplitude correction.");

        Array.Clear(frames);
        Require(EndpointSpectrum.Calculate(frames, 2, transform, bins) == EndpointSpectrumState.Silence &&
            bins.All(value => value == -120), "Digital silence should report its own state and display floor.");
        Console.WriteLine("PASS spectrum amplitude, opposite-phase stereo and silence.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
