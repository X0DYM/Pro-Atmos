using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using ProAtmos.Core;
using ProAtmos.Direct;
using static Meter;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Length != 3) throw new ArgumentException("Use Measure.ps1.");
string lab = Path.GetFullPath(args[0]), ffmpeg = args[1];
string probe = Path.Combine(lab, "NativeProbe.exe");
string apo = @"C:\Program Files\EqualizerAPO\EqualizerAPO.dll";
string source = Path.Combine(lab, "input.f32");
string speech = Path.Combine(lab, "speech.f32");
Guid target = Guid.Parse("d8883336-79c8-4155-91d2-d97ca126b881");
using var owner = Process.GetCurrentProcess();
var meter = new Meter(ffmpeg, lab);
meter.Calibrate();
Run(ffmpeg, "-nostdin", "-v", "error", "-i", Path.Combine(lab, "speech.wav"),
    "-ar", "48000", "-ac", "1", "-f", "f32le", speech);
const int seconds = 12, window = (seconds + 1) * Rate, marker = Rate / 4;
string[] names = ["speech", "bass", "wide"];
float[] samples = Generate(MemoryMarshal.Cast<byte, float>(File.ReadAllBytes(speech)));
File.WriteAllBytes(source, MemoryMarshal.AsBytes<float>(samples));
Console.WriteLine($"Input SHA-256 {Hash(source)}");

var baseline = new DirectEffectSettings(Spatial: false, GainDb: -2, UsePostProcessingGain: true, UseLegacyHeadroom: false);
var preset = HeadphonePresets.OfflinePresets()[4];
var phones = baseline with { HeadphoneCorrection = preset with { StrengthPercent = 50 }, HeadphoneBassDb = 2 };
var rows = new List<object>();
var reference = new Dictionary<string, string>();
var dry = Render("neutral", baseline with { GainDb = 0 });
if (!dry.Data.AsSpan().SequenceEqual(samples)) throw new InvalidDataException("Neutral control failed.");
Compare("headphones", phones, ComparisonMode.WithoutHeadphones);
Compare("candidate", baseline, ComparisonMode.WithoutHeadphoneCandidate, ComparisonMode.HeadphoneCandidate);
Compare("room", baseline with { Spatial = true, DepthPercent = 65 }, ComparisonMode.WithoutRoom);
Compare("crossfeed", baseline with { Crossfeed = true }, ComparisonMode.WithoutCrossfeed);
var control = Path.Combine(lab, "other-endpoint.f32");
Run(probe, Path.Combine(lab, "headphones-B"), source, control, Guid.NewGuid().ToString("B"));
if (Hash(control) != Hash(source)) throw new InvalidDataException("Wrong-endpoint control failed.");
var results = new
{
    Rate, Stereo = true, SourceSeconds = seconds, MeasurementSeconds = seconds + 1,
    Voice = args[2], Preset = preset.Id, Revision = preset.Revision, InputSha256 = Hash(source),
    Ffmpeg = Run(ffmpeg, "-version").Output.Split('\n')[0].Trim(), FfmpegSha256 = Hash(ffmpeg),
    Apo = FileVersionInfo.GetVersionInfo(apo).FileVersion, ApoSha256 = Hash(apo),
    GeneratorSha256 = Hash(typeof(DirectWindowsEffect).Assembly.Location),
    CoreSha256 = Hash(typeof(DirectEffectSettings).Assembly.Location),
    Rows = rows
};
File.WriteAllText(Path.Combine(lab, "results.json"),
    JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine("PASS calibration, independent loudness meter, dry and wrong-endpoint controls, true peaks and level matching");

static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

void Compare(string test, DirectEffectSettings settings, ComparisonMode before, ComparisonMode after = ComparisonMode.None)
{
    var a = Render(test + "-A", settings, before);
    var b = Render(test + "-B", settings, after);
    for (int i = 0; i < names.Length; ++i)
    {
        float[] Selection((float[] Data, int Delay) render) =>
            render.Data.AsSpan(2 * (Rate + window * i + render.Delay), 2 * window).ToArray();
        var first = Selection(a);
        var second = Selection(b);
        bool changed = !first.AsSpan().SequenceEqual(second);
        bool expectChange = test != "crossfeed" || names[i] == "wide";
        if (changed != expectChange)
            throw new InvalidDataException($"Unexpected signal change for {test}, {names[i]}.");
        var left = meter.Read(first);
        var right = meter.Read(second);
        double delta = Math.Round(right.Lufs - left.Lufs, 3);
        Reading? matched = null;
        if (Math.Abs(delta) > 0.5)
        {
            float[] louder = delta > 0 ? second : first;
            var quieter = delta > 0 ? left : right;
            var level = (float)Math.Pow(10, -Math.Abs(delta) / 20);
            for (int j = 0; j < louder.Length; ++j) louder[j] *= level;
            matched = meter.Read(louder);
            if (Math.Abs(matched.Lufs - quieter.Lufs) > 0.1)
                throw new InvalidDataException("Residual loudness exceeded 0.1 LU.");
        }
        rows.Add(new { Test = test, Clip = names[i], DelayA = a.Delay, DelayB = b.Delay,
            A = left, B = right, DeltaLU = delta, Attenuated = matched });
        Console.WriteLine($"{test,-11} {names[i],-6} {left.Lufs:F3} {right.Lufs:F3} {delta,+7:F3} LU  {left.TrueDbtp:F1} {right.TrueDbtp:F1} dBTP");
    }
}

(float[] Data, int Delay) Render(string name, DirectEffectSettings settings, ComparisonMode mode = ComparisonMode.None)
{
    string directory = Directory.CreateDirectory(Path.Combine(lab, name)).FullName;
    string config = Path.Combine(directory, "config.txt");
    using (var stream = new FileStream(config, FileMode.CreateNew, FileAccess.Write))
        stream.Write("Device: all\r\n"u8);
    if (!DirectWindowsEffect.UpdateConfig(directory, target, Rate, settings, 3))
        throw new InvalidDataException("Cannot create isolated profile.");
    if (mode != ComparisonMode.None)
    {
        HeadphoneAudition? audition = mode is ComparisonMode.HeadphoneCandidate or ComparisonMode.WithoutHeadphoneCandidate
            ? new(phones.HeadphoneCorrection, phones.HeadphoneBassDb, mode == ComparisonMode.WithoutHeadphoneCandidate)
            : null;
        if (!DirectWindowsEffect.UpdateConfig(directory, target, Rate, settings, 3,
            owner.Id, owner.StartTime.ToUniversalTime().Ticks, previewWithoutRoom: mode == ComparisonMode.WithoutRoom,
            requireEnabled: true, audition: audition, previewWithoutCrossfeed: mode == ComparisonMode.WithoutCrossfeed))
            throw new InvalidDataException("Cannot engage comparison.");
    }
    string output = Path.Combine(directory, "output.f32");
    Run(probe, directory, source, output, target.ToString("B"));
    if (name.StartsWith("headphones-", StringComparison.Ordinal)) reference[name] = Hash(output);
    if (name.StartsWith("candidate-", StringComparison.Ordinal) &&
        Hash(output) != reference[name.Replace("candidate-", "headphones-")])
        throw new InvalidDataException("Candidate and saved profile did not produce identical PCM.");
    float[] data = MemoryMarshal.Cast<byte, float>(File.ReadAllBytes(output)).ToArray();
    if (data.Length != samples.Length || !data.All(float.IsFinite))
        throw new InvalidDataException("Invalid APO output.");
    int peak = Enumerable.Range(0, Rate / 2).MaxBy(i => Math.Abs(data[2*i]) + Math.Abs(data[2*i+1]));
    if (peak < marker || peak - marker > Rate / 10 || Math.Abs(data[2*peak]) < 0.0001)
        throw new InvalidDataException("Alignment impulse missing.");
    return (data, peak - marker);
}

float[] Generate(ReadOnlySpan<float> narration)
{
    int frames = seconds * Rate;
    if (narration.Length < frames) throw new InvalidDataException("Synthetic speech is shorter than 12 s.");
    var data = new float[2 * (2 * Rate + names.Length * window)];
    data[2 * marker] = data[2 * marker + 1] = 0.125f;
    double[] notes = [55, 55, 65.406, 49, 41.203, 55, 73.416, 49];
    static double Tone(double frequency, double t) => Math.Sin(Math.Tau * frequency * t);
    for (int clip = 0; clip < names.Length; ++clip)
    {
        var region = data.AsSpan(2 * (Rate + clip * window + Rate / 2), 2 * frames);
        double peak = 0;
        for (int i = 0; i < frames; ++i)
        {
            double t = (double)i / Rate, beat = t % 0.5;
            int k = (int)(2 * t);
            double f = notes[k % notes.Length];
            double envelope = (1 - Math.Exp(-250 * beat)) * Math.Exp(-5 * beat);
            double bass = envelope * (Tone(f, beat) + 0.28 * Tone(2 * f, beat) + 0.1 * Tone(5 * f, beat));
            double kick = Math.Exp(-22 * beat) * Math.Sin(Math.Tau * (46 * beat + 4 * (1 - Math.Exp(-20 * beat))));
            double side = notes[(k + 3) % notes.Length];
            double left = envelope * (Tone(8 * f, beat) + 0.4 * Tone(12 * f, beat) + 0.3 * Tone(f, beat));
            double right = envelope * (Tone(4 * side, beat) + 0.6 * Tone(10 * side, beat) + 0.4 * Tone(2 * side, beat));
            double fade = Math.Min(1, Math.Min(i, frames - 1 - i) / (Rate * 0.02));
            if (clip == 0) left = right = narration[i];
            if (clip == 1) left = right = bass + 0.6 * kick;
            region[2 * i] = (float)(fade * left);
            region[2 * i + 1] = (float)(fade * right);
            peak = Math.Max(peak, fade * Math.Max(Math.Abs(left), Math.Abs(right)));
        }
        if (peak <= 0) throw new InvalidDataException("Empty stimulus.");
        float gain = (float)(Math.Pow(10, -12.0 / 20) / peak);
        for (int i = 0; i < region.Length; ++i) region[i] *= gain;
    }
    return data;
}
