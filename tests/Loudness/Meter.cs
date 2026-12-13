using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

internal sealed record Reading(double Lufs, double SampleDbfs, double TrueDbtp, double ReferenceLufs);

internal sealed class Meter(string ffmpeg, string lab)
{
    internal const int Rate = 48000;

    public static (string Output, string Log) Run(string executable, params string[] arguments)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new IOException("Cannot start probe");
        var output = process.StandardOutput.ReadToEndAsync();
        var log = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException(Path.GetFileName(executable));
        }
        if (process.ExitCode != 0) throw new InvalidDataException(log.Result);
        return (output.Result, log.Result);
    }

    public Reading Read(float[] stereo)
    {
        if (stereo.Length % (2 * Rate / 10) != 0 || !stereo.All(float.IsFinite))
            throw new InvalidDataException("Expected 100 ms multiples of finite stereo PCM.");
        var path = Path.Combine(lab, "measurement.f32");
        File.WriteAllBytes(path, MemoryMarshal.AsBytes<float>(stereo));
        var (data, log) = Run(ffmpeg, "-nostdin", "-hide_banner", "-nostats",
            "-f", "f32le", "-ar", "48000", "-ac", "2", "-i", path, "-af",
            "ebur128=peak=sample+true:metadata=1,ametadata=mode=print:key=lavfi.r128.I:file=-", "-f", "null", "-");
        var levels = Regex.Matches(data, @"lavfi\.r128\.I=(-?\d+\.\d+)");
        var peaks = Regex.Matches(log, @"Peak:\s+(-?\d+\.\d+)\s+dBFS");
        if (levels.Count != stereo.Length / (2 * Rate / 10) || peaks.Count != 2)
            throw new InvalidDataException("Incomplete EBU R128 meter results.");
        double reference = Integrated(stereo);
        var reading = new Reading(double.Parse(levels[^1].Groups[1].Value), double.Parse(peaks[0].Groups[1].Value),
            double.Parse(peaks[1].Groups[1].Value), reference);
        if (!double.IsFinite(reference) || Math.Abs(reading.Lufs - reference) > 0.1 || reading.TrueDbtp >= 0)
            throw new InvalidDataException($"Clipped signal or loudness mismatch. {reading}");
        return reading;
    }

    public void Calibrate()
    {
        var tone = new float[2 * Rate * 5];
        for (int i = 0; i < tone.Length / 2; ++i)
            tone[2 * i] = (float)(0.1 * Math.Sin(Math.Tau * 997 * i / Rate));
        var first = Read(tone);
        for (int i = 0; i < tone.Length / 2; ++i)
        {
            double fade = Math.Min(1, Math.Min(i, tone.Length / 2 - 1 - i) / (Rate * 0.05));
            tone[2 * i] = (float)(0.1 * fade * Math.Sin(Math.PI / 4 + Math.Tau * 12000 * i / Rate));
        }
        var second = Read(tone);
        if (Math.Abs(first.Lufs + 23.01) > 0.1 || Math.Abs(first.TrueDbtp + 20) > 0.1 ||
            Math.Abs(second.SampleDbfs + 23.01) > 0.1 || Math.Abs(second.TrueDbtp + 20) > 0.1)
            throw new InvalidDataException($"Meter calibration failed. {first}, {second}");
        Console.WriteLine($"997 Hz {first.Lufs:F3} LUFS, 12 kHz {second.SampleDbfs:F1} dBFS / {second.TrueDbtp:F1} dBTP");
    }

    // ITU-R BS.1770-5, Annex 1 tables 1 and 2. These coefficients apply only at 48 kHz.
    private static double Integrated(float[] samples)
    {
        const int stride = Rate / 10, block = stride * 4;
        double[] energy = new double[samples.Length / 2 + 1];
        for (int ch = 0; ch < 2; ch++)
        {
            double a = 0, b = 0, c = 0, d = 0;
            for (int i = 0; i < samples.Length / 2; i++)
            {
                double x = samples[2 * i + ch];
                double shelf = 1.53512485958697 * x + a;
                a = -2.69169618940638 * x + 1.69065929318241 * shelf + b;
                b = 1.19839281085285 * x - 0.73248077421585 * shelf;
                double filtered = shelf + c;
                c = -2 * shelf + 1.99004745483398 * filtered + d;
                d = shelf - 0.99007225036621 * filtered;
                energy[i + 1] += filtered * filtered;
            }
        }
        for (int i = 1; i < energy.Length; i++) energy[i] += energy[i - 1];
        static double Level(double power) => -0.691 + 10 * Math.Log10(power);
        var powers = new List<double>();
        for (int i = block; i < energy.Length; i += stride)
        {
            double mean = (energy[i] - energy[i - block]) / block;
            if (Level(mean) > -70) powers.Add(mean);
        }
        double gate = powers.Average() / 10;
        return Level(powers.Where(value => value > gate).Average());
    }
}
