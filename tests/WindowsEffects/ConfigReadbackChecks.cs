using ProAtmos;
using ProAtmos.Core;
using ProAtmos.Direct;

internal static class ConfigReadbackChecks
{
    internal static void Run()
    {
        var target = Guid.NewGuid();
        var directory = Directory.CreateTempSubdirectory("proatmos-readback-").FullName;
        try
        {
            string main = Path.Combine(directory, "config.txt");
            string managed = Path.Combine(directory, "pro-atmos-effect.txt");
            DirectEffectSettings? Read() => DirectWindowsEffect.ReadSettingsStrict(directory, target);

            MustFail<FileNotFoundException>(() => Read(), "missing main configuration");
            File.WriteAllText(main, "Device: all\n");
            if (Read() is not null) throw new InvalidOperationException("Unconfigured output appeared active.");
            DirectWindowsEffect.UpdateConfig(directory, target, 48000, new(Spatial: false, GainDb: -3), 3);
            if (Read()?.GainDb != -3 || DirectWindowsEffect.ReadSettingsStrict(directory, Guid.NewGuid()) is not null)
                throw new InvalidOperationException("Readback must match the requested endpoint.");
            var commands = File.ReadAllLines(managed);
            var expected = File.ReadAllText(managed);
            foreach (string truncated in new[]
            {
                string.Join("\n", commands.Take(2)),
                expected.Replace("Stage: post-mix", "Stage: pre-mix"),
                expected.Replace("Preamp: -3 dB", "Preamp: +1 dB"),
                expected.Replace($"Device: {target:B}", $"Device: {Guid.NewGuid():B}"),
                string.Join("\n", commands.SkipLast(1))
            })
            {
                File.WriteAllText(managed, truncated);
                MustFail<InvalidDataException>(() => Read(), "edited or incomplete managed commands");
                if (File.ReadAllText(managed) != truncated)
                    throw new InvalidOperationException("Readback must not modify a damaged profile.");
            }
            File.WriteAllText(managed, expected.Replace("\r\n", "\n"));
            if (Read()?.GainDb != -3)
                throw new InvalidOperationException("Readback rejected an unchanged profile with LF line endings.");
            var root = File.ReadAllText(main);
            File.AppendAllText(main, "Include: pro-atmos-effect.txt\n");
            MustFail<InvalidDataException>(() => Read(), "duplicate include");
            File.WriteAllText(main, root);
            CheckStatus(directory, target);
            CheckCrossfeed(directory, target, managed);
            CheckRoom(directory, target, managed);
            using (File.Open(main, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                MustFail<IOException>(() => Read(), "locked main configuration");
            File.WriteAllText(managed, "# Pro-Atmos managed endpoint effect\n# Pro-Atmos profiles [invalid]");
            MustFail<InvalidDataException>(() => Read(), "malformed managed metadata");
            File.Delete(managed);
            MustFail<FileNotFoundException>(() => Read(), "missing included profile");
            File.WriteAllText(main, "Device: all\n");
            if (Read() is not null) throw new InvalidOperationException("Unlinked profile appeared active.");
        }
        finally { Directory.Delete(directory, recursive: true); }

        MustFail<InvalidOperationException>(
            () => DirectWindowsEffect.DisableConfigured("pro-atmos-absent-" + target.ToString("N")), "missing endpoint");
        Console.WriteLine("PASS APO command integrity, attachment states, legacy room readback and isolated crossfeed preview recovery.");
    }

    private static void CheckStatus(string directory, Guid target)
    {
        DirectEffectSettings? Read(Guid id) => DirectWindowsEffect.ReadSettingsStrict(directory, id);
        var attachment = new DirectEffectAttachment(true, false, true, target);
        if (WindowsAudioPlatform.ReadStatus(attachment, Read) is not
                { Available: true, Applied.GainDb: -3, Connection: EffectConnection.Configured } ||
            WindowsAudioPlatform.ReadStatus(attachment with { EnhancementsDisabled = null }, Read) is not
                { Applied.GainDb: -3, Connection: EffectConnection.Unknown } ||
            WindowsAudioPlatform.ReadStatus(attachment with { EnhancementsDisabled = true }, Read) is not
                { Available: false, Applied: null, Connection: EffectConnection.Disabled } ||
            WindowsAudioPlatform.ReadStatus(attachment with { EqualizerPostMixAttached = false }, Read) is not
                { Available: false, Connection: EffectConnection.Disconnected } ||
            WindowsAudioPlatform.ReadStatus(attachment with { DeviceGuid = Guid.NewGuid() }, Read) is not
                { Available: true, Applied: null, Connection: EffectConnection.Disabled } ||
            WindowsAudioPlatform.ReadStatus(attachment, _ => throw new InvalidDataException()) is not
                { Available: false, Applied: null, Connection: EffectConnection.Invalid })
            throw new InvalidOperationException("The read status lost the distinction between disabled, unreadable and configured.");
    }

    private static void CheckCrossfeed(string directory, Guid target, string managed)
    {
        using var owner = System.Diagnostics.Process.GetCurrentProcess();
        long started = owner.StartTime.ToUniversalTime().Ticks;
        var settings = new DirectEffectSettings(Spatial: false, GainDb: -2, Crossfeed: true,
            UsePostProcessingGain: true, HeadphoneBassDb: 2, HeadphoneCorrection: HeadphonePresets.OfflinePresets()[4]);
        var other = Guid.NewGuid();
        DirectWindowsEffect.UpdateConfig(directory, other, 48000, new(Spatial: false, GainDb: -1), 3);
        DirectWindowsEffect.UpdateConfig(directory, target, 96000, settings, 3);
        var original = File.ReadAllText(managed);
        bool Bypass(long time) => DirectWindowsEffect.UpdateConfig(directory, target, 96000, settings with { GainDb = 7 },
            3, owner.Id, time, requireEnabled: true, previewWithoutCrossfeed: true);
        if (!Bypass(started) || !original.Contains("Copy: PROATMOSDIFF="))
            throw new InvalidOperationException("Crossfeed A/B could not start.");
        const string mixing = "Copy: PROATMOSDIFF=R+-1*L\r\nChannel: PROATMOSDIFF\r\nFilter: ON LPQ Fc 700 Hz Q 0.5\r\n" +
            "Delay: 0.25 ms\r\nCopy: L=L+0.18*PROATMOSDIFF R=R+-0.18*PROATMOSDIFF\r\nChannel: all\r\n";
        string preview = File.ReadAllText(managed);
        if (preview.Contains("PROATMOSDIFF") || !preview.Contains("Preamp: -2.7 dB") ||
            !preview.Split('\n').Skip(2).SequenceEqual(original.Replace(mixing, "").Split('\n').Skip(2)) ||
            DirectWindowsEffect.ReadSettingsStrict(directory, target) is not { Crossfeed: true, GainDb: -2, HeadphoneBassDb: 2 } ||
            DirectWindowsEffect.ReadSettingsStrict(directory, other)?.GainDb != -1)
            throw new InvalidOperationException("Crossfeed A/B changed the gain, headphone filters or another output.");
        if (DirectWindowsEffect.RefreshConfigLayout(directory, target, 96000, 3) ||
            !DirectWindowsEffect.RestorePreview(directory, target) || File.ReadAllText(managed) != original ||
            DirectWindowsEffect.RestorePreview(directory, target))
            throw new InvalidOperationException("A live crossfeed preview did not restore exactly once.");
        if (!Bypass(1) || !DirectWindowsEffect.RefreshConfigLayout(directory, target, 96000, 3) ||
            File.ReadAllText(managed) != original)
            throw new InvalidOperationException("An orphaned crossfeed preview did not restore the full profile.");
        MustFail<ArgumentException>(() => DirectWindowsEffect.UpdateConfig(directory, target, 96000, settings,
            3, owner.Id, started, previewWithoutRoom: true, previewWithoutCrossfeed: true), "conflicting bypass modes");
        if (!Bypass(started) || !DirectWindowsEffect.RefreshConfigLayout(directory, target, 96000, 63) ||
            File.ReadAllText(managed).Contains("PreviewWithoutCrossfeed"))
            throw new InvalidOperationException("Crossfeed preview survived the loss of the stereo output.");
        DirectWindowsEffect.UpdateConfig(directory, target, 0, null);
        if (Bypass(started) || DirectWindowsEffect.ReadSettingsStrict(directory, target) is not null)
            throw new InvalidOperationException("A stale crossfeed request re-enabled an output.");
    }

    private static void CheckRoom(string directory, Guid target, string managed)
    {
        DirectWindowsEffect.UpdateConfig(directory, target, 48000, new(Spatial: true), 3);
        string relative = HeadphoneApoProfile.AssetDirectory(48000, RoomStyle.Natural, false);
        File.WriteAllLines(managed, ["# Pro-Atmos managed endpoint effect", $"Device: {target:B}",
            $"Include: {relative}\\{HeadphoneApoProfile.FileName}", "Device: all"]);
        if (DirectWindowsEffect.ReadSettingsStrict(directory, target) is not { Spatial: true })
            throw new InvalidOperationException("Legacy room configuration did not load.");
        DirectWindowsEffect.UpdateConfig(directory, target, 48000, new(Spatial: true), 3);
        File.Delete(Path.Combine(directory, relative, "rr-48000.wav"));
        MustFail<InvalidDataException>(() => DirectWindowsEffect.ReadSettingsStrict(directory, target), "missing room response");
    }

    private static void MustFail<TException>(Action operation, string condition) where TException : Exception
    {
        try { operation(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name} for {condition}.");
    }
}
