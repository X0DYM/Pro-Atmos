using ProAtmos.Direct;

internal static class NewProfileChecks
{
    internal static void Run()
    {
        double[] preamps = [-6.7, -6.1, -6.5, -6.4];
        var presets = HeadphonePresets.OfflinePresets();
        for (int position = 1; position <= preamps.Length; position++)
        {
            var preset = presets[position];
            Require(preset.Id == HeadphonePresets.StepId(position) &&
                preset.Revision == HeadphonePresets.Snapshot &&
                preset.Bands.Length == 10 && preset.PreampDb == preamps[position - 1],
                $"Wrong CUSTOM ONE PRO measurement for position {position}.");
            var valid = new HeadphoneProfile(HeadphonePresets.DemoModel, 16, null, HeadphoneDriverType.Dynamic,
                HeadphonePads.Stock, position, position, preset);
            valid.Validate();
            var passport = valid with { Correction = null };
            Require(HeadphonePresets.HasMatchingPreset(passport), "Measured preset missing for a matching passport.");
            var offered = HeadphonePresets.GetMatchingPreset(passport);
            Require(offered?.Id == preset.Id, "Inline activation offered the wrong measured preset.");
            offered!.Bands[0] = offered.Bands[0] with { Enabled = false };
            Require(HeadphonePresets.GetMatchingPreset(passport)?.Bands[0] == preset.Bands[0],
                "Editing a returned preset changed the bundled catalog.");
            Require(!HeadphonePresets.HasMatchingPreset(passport with { Model = passport.Model + " PLUS" }) &&
                    !HeadphonePresets.HasMatchingPreset(passport with { Pads = HeadphonePads.Replacement }) &&
                    !HeadphonePresets.HasMatchingPreset(passport with { RightSlider = null }) &&
                    HeadphonePresets.GetMatchingPreset(passport with { RightSlider = position % preamps.Length + 1 }) is null,
                "Inline activation offered a measurement for an incompatible or unknown variant.");
            Reject(() => (valid with { Model = HeadphonePresets.DemoModel + " PLUS" }).Validate());
            Reject(() => (valid with { Pads = HeadphonePads.Replacement }).Validate());
            Reject(() => (valid with { RightSlider = null }).Validate());
            Reject(() => (valid with { RightSlider = position % preamps.Length + 1 }).Validate());
            Reject(() => (valid with { ImpedanceOhms = double.NaN }).Validate());
            (valid with { Pads = HeadphonePads.Unknown, LeftSlider = null, RightSlider = null, Correction = null }).Validate();
        }

        var settings = new DirectEffectSettings(Spatial: false, UseLegacyHeadroom: false, HeadphoneCorrection: presets[2]);
        string directory = Directory.CreateTempSubdirectory("proatmos-headphone-test-").FullName;
        string configPath = Path.Combine(directory, "config.txt");
        string effectPath = Path.Combine(directory, "pro-atmos-effect.txt");
        var endpoint = Guid.NewGuid();
        try
        {
            File.WriteAllText(configPath, "Device: all\n");
            DirectWindowsEffect.UpdateConfig(directory, endpoint, 96000, settings, 3);
            string stereo = File.ReadAllText(effectPath);
            Require(stereo.Contains("Fc 105 Hz", StringComparison.Ordinal), "Stereo EQ did not use the headphone profile.");
            Require(stereo.Contains("inputChannelCount == 2 and outputChannelCount == 2", StringComparison.Ordinal),
                "Headphone EQ must be guarded by the runtime stereo layout.");

            foreach (var (mask, preview) in new[] { (3, 1), (4, 0), (0x63f, 0), (0, 0) })
            {
                DirectWindowsEffect.UpdateConfig(directory, endpoint, 96000, settings, mask, preview);
                Require(!File.ReadAllText(effectPath).Contains("Filter: ON", StringComparison.Ordinal),
                    "Headphone filters leaked into bypass or a non-stereo layout.");
            }
        }
        finally
        {
            File.Delete(effectPath);
            File.Delete(configPath);
            File.Delete(Path.Combine(directory, "pro-atmos-profile.lock"));
            Directory.Delete(directory);
        }

        Console.WriteLine("PASS four measured CUSTOM ONE PRO presets, valid physical variants and stereo-only correction.");
        HeadphoneCatalogChecks.Run();
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("Accepted an incompatible headphone measurement or invalid metadata.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
