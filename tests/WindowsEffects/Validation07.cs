using ProAtmos.Direct;

internal static class Validation07
{
    internal static void Run()
    {
        var old = new DirectEffectSettings(Spatial: false, BassDb: 4, MidDb: -2, TrebleDb: 1,
            Bands: [new(EqBandType.Peak, 123, -3, 1, EqChannel.Left)]);
        EqBand[] original = old.GetBands();
        Require(original.Length == 4 && original.Select(b => b.FrequencyHz).SequenceEqual([125d, 1000, 6000, 123]),
            "The 0.6 layout must resolve to three existing anchors and one additional band.");
        var anchors = old.GetQuickBands();
        anchors[0] = anchors[0] with { Type = EqBandType.LowShelf, FrequencyHz = 80, Q = 0.9 };
        var edited = old with { QuickBands = anchors, UseLegacyHeadroom = false };
        edited.Validate();
        Require(edited.GetBands().Length == 4 && edited.GetBands()[0] == anchors[0] &&
            edited.GetBands()[3] == original[3], "Editing an anchor duplicated filters or changed an additional band.");

        string directory = Directory.CreateTempSubdirectory("proatmos-regression-07-").FullName;
        try { VerifyStorage(directory, edited); }
        finally { Directory.Delete(directory, recursive: true); }
        Console.WriteLine("PASS 0.7 anchor migration, two-output write isolation, room bypass/restore and FIR repair.");
    }

    private static void VerifyStorage(string directory, DirectEffectSettings edited)
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        string configPath = Path.Combine(directory, "config.txt");
        string effectPath = Path.Combine(directory, "pro-atmos-effect.txt");
        File.WriteAllText(configPath, "Device: all\n");

        Require(DirectWindowsEffect.UpdateConfig(directory, first, 96000, edited, 3), "Could not enable first device.");
        Require(DirectWindowsEffect.UpdateConfig(directory, second, 96000, edited, 3), "Could not enable second device.");
        Require(DirectWindowsEffect.UpdateConfig(directory, first, 0, null), "Could not disable first device.");
        var bytes = File.ReadAllBytes(effectPath);
        Require(!DirectWindowsEffect.UpdateConfig(directory, first, 96000, edited, 3, requireEnabled: true)
            && bytes.AsSpan().SequenceEqual(File.ReadAllBytes(effectPath)),
            "A late automatic write re-enabled an explicitly disabled profile or touched another device.");
        Require(DirectWindowsEffect.UpdateConfig(directory, second, 96000,
            edited with { GainDb = -3 }, 3, requireEnabled: true), "A stale write on device 1 prevented editing device 2.");
        Require(!File.ReadAllText(effectPath).Contains($"Device: {first:B}", StringComparison.Ordinal),
            "An automatic write restored the removed endpoint.");

        var preset = HeadphonePresets.OfflinePresets()[2];
        var natural = edited with { Spatial = true, HeadphoneCorrection = preset };
        VerifyRoom(directory, effectPath, second, natural, adjustable: false);
        VerifyRoom(directory, effectPath, second, natural with { RoomStyle = RoomStyle.Wide }, adjustable: true);
    }

    private static void VerifyRoom(string directory, string effectPath, Guid endpoint,
        DirectEffectSettings settings, bool adjustable)
    {
        DirectWindowsEffect.UpdateConfig(directory, endpoint, 96000, settings, 3);
        string original = File.ReadAllText(effectPath);
        string roomDirectory = HeadphoneApoProfile.AssetDirectory(96000, settings.RoomStyle, adjustable);
        Require(original.Contains(roomDirectory, StringComparison.Ordinal), "Enabled room has no corresponding asset include.");

        string asset = Path.Combine(directory, roomDirectory, "ll-96000.wav");
        var wave = File.ReadAllBytes(asset);
        File.WriteAllBytes(asset, [11, 12, 13]);
        Require(DirectWindowsEffect.RefreshConfigLayout(directory, endpoint, 96000, 3) &&
            wave.AsSpan().SequenceEqual(File.ReadAllBytes(asset)) && File.ReadAllText(effectPath) == original,
            "A truncated room impulse did not recover without changing profile settings.");
        File.Delete(asset);
        Require(DirectWindowsEffect.RefreshConfigLayout(directory, endpoint, 96000, 3) &&
            wave.AsSpan().SequenceEqual(File.ReadAllBytes(asset)),
            "A missing room impulse did not recover using the saved settings.");

        DirectWindowsEffect.UpdateConfig(directory, endpoint, 96000, settings, 3, Environment.ProcessId, 1,
            previewWithoutRoom: true, requireEnabled: true);
        string preview = File.ReadAllText(effectPath);
        Require(!preview.Contains(roomDirectory, StringComparison.Ordinal) &&
            preview.Contains("Fc 123 Hz", StringComparison.Ordinal) &&
            preview.Contains("Fc 105 Hz", StringComparison.Ordinal) &&
            preview.Contains("\"Spatial\":true", StringComparison.Ordinal),
            "Room comparison bypassed the user/model EQ or overwrote the permanent room setting.");
        Require(DirectWindowsEffect.RefreshConfigLayout(directory, endpoint, 96000, 3) &&
            File.ReadAllText(effectPath) == original, "Orphaned comparison did not recover the permanent room.");

        using var owner = System.Diagnostics.Process.GetCurrentProcess();
        DirectWindowsEffect.UpdateConfig(directory, endpoint, 96000, settings, 3, owner.Id,
            owner.StartTime.ToUniversalTime().Ticks, previewWithoutRoom: true, requireEnabled: true);
        Require(!DirectWindowsEffect.RefreshConfigLayout(directory, endpoint, 96000, 3),
            "Background refresh cleared a comparison that still had a live owner.");
        Require(DirectWindowsEffect.RestorePreview(directory, endpoint) &&
            File.ReadAllText(effectPath) == original, "Explicit comparison close did not restore the permanent room.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
