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
        Console.WriteLine("PASS Windows configuration readback distinguishes disabled, absent, malformed and locked profiles.");
    }

    private static void MustFail<TException>(Action operation, string condition) where TException : Exception
    {
        try { operation(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Expected {typeof(TException).Name} for {condition}.");
    }
}
