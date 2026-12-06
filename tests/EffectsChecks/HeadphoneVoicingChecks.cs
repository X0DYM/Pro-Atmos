using System.Numerics;
using System.Text.Json;
using ProAtmos.Core;
using ProAtmos.Direct;

internal static class HeadphoneVoicingChecks
{
    private static readonly Guid Target = Guid.Parse("d8883336-79c8-4155-91d2-d97ca126b881");
    private static readonly HeadphoneCorrection Correction = new("test", "1", -2,
        [new(EqBandType.LowPass, 8000, 0, 0.7), new(EqBandType.Peak, 1400, 3, 1)]);

    internal static void Run()
    {
        var untouched = new DirectEffectSettings(Spatial: true, GainDb: 4, BassDb: 3, MidDb: 2, RoomStyle: RoomStyle.Wide);
        const int rate = 48000;
        var baseline = EffectPlan.Create(untouched, rate, 2, 3);
        var zero = EffectPlan.Create(untouched with { HeadphoneCorrection = Correction with { StrengthPercent = 0 } }, rate, 2, 3);
        Require(zero.OutputBands.Length == 0 && zero.InputBands.SequenceEqual(baseline.InputBands) &&
            zero.InputGainDb == baseline.InputGainDb && zero.Room?.LL.SequenceEqual(baseline.Room!.LL) == true,
            "Zero strength must bypass headphone bands and preamp without changing the existing room.");
        var legacy = EffectPlan.Create(untouched with { HeadphoneCorrection = Correction }, rate, 2, 3);
        var full = EffectPlan.Create(untouched with { HeadphoneCorrection = Correction with { StrengthPercent = 100 } }, rate, 2, 3);
        Require(full.OutputBands.SequenceEqual(legacy.OutputBands) && full.InputGainDb == legacy.InputGainDb,
            "100% must reproduce the original correction and author preamp.");
        var bassOnly = EffectPlan.Create(new(Spatial: false, HeadphoneBassDb: 4), rate, 2, 3);
        Require(bassOnly.OutputBands is [{ Type: EqBandType.LowShelf, FrequencyHz: 80, GainDb: 4 }] &&
            bassOnly.InputGainDb <= -4 && bassOnly.InputGainDb > -4.1,
            "Standalone taste bass must reach the output with digital headroom.");

        var measured = HeadphonePresets.OfflinePresets()[4];
        double correctionDb = EqResponse.GainAt(measured.Bands, 96000, 149.26, EqChannel.Left);
        Require(Math.Abs(correctionDb - (-5.279)) <= 0.02 && Math.Abs(3.99 + correctionDb - (-1.96)) < 0.7,
            "Bundled filters must correct toward, and not away from, the published AutoEq stock step 4 target.");
        foreach (var sampleRate in new[] { 44100, 48000, 50000, 96000, 192000 })
        foreach (int strength in new[] { 25, 50, 75 })
        foreach (var type in new[] { EqBandType.LowPass, EqBandType.HighPass })
        foreach (double q in new[] { 0.1, 0.7, 1.24, 5 })
        {
            double r = 1 - strength / 100d;
            var band = new EqBand(type, 8000, 0, q);
            var derived = band with { CutStrengthPercent = strength };
            double[] c = FractionalCut.From(derived).Coefficients(derived, sampleRate);
            var response = new EqResponse([derived], sampleRate);
            var original = new EqResponse([band], sampleRate);
            foreach (double hz in new[] { 0, 80, 1400, 8000, 14000, sampleRate * 0.5 })
            {
                var z = Complex.FromPolarCoordinates(1, -2 * Math.PI * hz / sampleRate);
                var z2 = z * z;
                var h = (c[0] + c[1] * z + c[2] * z2) / (1 + c[3] * z + c[4] * z2);
                double expected = 10 * Math.Log10(r * r + (1 - r * r) *
                    Math.Pow(10, original.GainAt(hz, EqChannel.Left) / 10));
                Require(Math.Abs(20 * Math.Log10(h.Magnitude) - expected) < 1e-8 &&
                    Math.Abs(response.GainAt(hz, EqChannel.Left) - expected) < 1e-8, "Fractional cut or graph response mismatch.");
                Require(response.HeadroomDb() + 1e-8 >= expected, "Partial cut headroom missed a resonance.");
            }
        }

        var candidate = new DirectEffectSettings(Spatial: true, DepthPercent: 70, GainDb: -1,
            Bands: [new(EqBandType.Peak, 350, 4, 1.2, EqChannel.Right)],
            HeadphoneCorrection: Correction with { StrengthPercent = 50 }, HeadphoneBassDb: 6);
        var a = EffectPlan.Create(candidate, rate, 2, 3, ComparisonMode.WithoutHeadphoneCandidate);
        var b = EffectPlan.Create(candidate, rate, 2, 3, ComparisonMode.HeadphoneCandidate);
        double mix = EffectPlan.RelativePinkLevel(new(a.InputBands, rate), new([.. b.InputBands, .. b.OutputBands], rate), rate);
        Require(a.OutputBands.Length == 0 && b.OutputBands.Length == 3 && a.Room!.LR.SequenceEqual(b.Room!.LR) &&
            a.InputBands.SequenceEqual(b.InputBands) && Math.Abs(a.InputGainDb - b.InputGainDb - mix) <= 0.011,
            "Temporary comparison changed the room or user EQ, or its digital A/B levels do not match.");
        VerifyWindowsRestore(candidate);
        Console.WriteLine("PASS 0/25/50/75/100% headphone correction, original AutoEq sign, low shelf, fractional cuts, digital A/B match and APO restore.");
    }

    private static void VerifyWindowsRestore(DirectEffectSettings candidate)
    {
        var directory = Directory.CreateTempSubdirectory("pro-atmos-headphone-");
        try
        {
            string path = Path.Combine(directory.FullName, "config.txt");
            string managed = Path.Combine(directory.FullName, "pro-atmos-effect.txt");
            File.WriteAllText(path, "Device: all\n");
            var saved = new DirectEffectSettings(Spatial: false, GainDb: -2);
            var other = Guid.NewGuid();
            DirectWindowsEffect.UpdateConfig(directory.FullName, Target, 48000, saved, 3);
            DirectWindowsEffect.UpdateConfig(directory.FullName, other, 48000, saved with { GainDb = -3 }, 3);
            byte[] baseline = File.ReadAllBytes(managed);
            using var owner = System.Diagnostics.Process.GetCurrentProcess();
            foreach (bool bypass in new[] { true, false })
            {
                var audition = new HeadphoneAudition(candidate.HeadphoneCorrection, candidate.HeadphoneBassDb, bypass);
                Require(DirectWindowsEffect.UpdateConfig(directory.FullName, Target, 48000, saved with { GainDb = 7 },
                    3, owner.Id, owner.StartTime.ToUniversalTime().Ticks, requireEnabled: true, audition: audition),
                    "Audition update failed.");
                Require(DirectWindowsEffect.ReadSettingsStrict(directory.FullName, Target)?.GainDb == -2 &&
                    DirectWindowsEffect.ReadSettingsStrict(directory.FullName, other)?.GainDb == -3 &&
                    File.ReadAllText(managed).Contains("Coefficients", StringComparison.Ordinal) == !bypass,
                    "Audition changed permanent settings or applied the wrong filters.");
            }
            Require(DirectWindowsEffect.RestorePreview(directory.FullName, Target) &&
                baseline.AsSpan().SequenceEqual(File.ReadAllBytes(managed)), "Cancel did not restore original APO commands and metadata.");
            var orphan = new HeadphoneAudition(candidate.HeadphoneCorrection, candidate.HeadphoneBassDb, false);
            Require(DirectWindowsEffect.UpdateConfig(directory.FullName, Target, 48000, saved,
                3, owner.Id, 1, requireEnabled: true, audition: orphan) &&
                DirectWindowsEffect.RefreshConfigLayout(directory.FullName, Target, 48000, 3) &&
                baseline.AsSpan().SequenceEqual(File.ReadAllBytes(managed)), "Orphaned comparison was not restored.");
        }
        finally { directory.Delete(recursive: true); }
    }

    internal static void WriteNativeFixtures(string directory)
    {
        Directory.CreateDirectory(directory);
        int[] rates = [44100, 48000, 50000, 96000, 192000];
        double[] frequencies = [40, 80, 350, 1400, 5000, 8000, 14000, 20000];
        var plots = new List<object>();
        foreach (int rate in rates)
        foreach (int strength in new[] { 0, 25, 50, 100 })
        {
            var folder = Path.Combine(directory, $"{rate}-{strength}");
            Directory.CreateDirectory(folder);
            var settings = new DirectEffectSettings(Spatial: false,
                HeadphoneCorrection: Correction with { StrengthPercent = strength }, HeadphoneBassDb: strength == 0 ? 0 : 3);
            File.WriteAllText(Path.Combine(folder, "config.txt"), "Device: all\n");
            DirectWindowsEffect.UpdateConfig(folder, Target, rate, settings, 3);
            var plan = EffectPlan.Create(settings, rate, 2, 3);
            var response = new EqResponse(plan.OutputBands, rate);
            plots.Add(new { rate, strength, frequencies,
                levels = frequencies.Select(hz => plan.InputGainDb + response.GainAt(hz, EqChannel.Left)).ToArray() });
        }
        File.WriteAllText(Path.Combine(directory, "expected.json"), JsonSerializer.Serialize(plots));
    }

    private static void Require(bool assertion, string details)
    {
        if (!assertion)
            throw new InvalidDataException(details);
    }
}
