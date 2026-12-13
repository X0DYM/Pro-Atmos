using System.Diagnostics;
using System.Reflection;
using System.Text.Json.Nodes;
using ProAtmos.Core;
using ProAtmos.Direct;
using ProAtmos.Platform.Linux;

internal static class ComparisonChecks
{
    internal static async Task HoldAsync(string target)
    {
        RequireTestOutput(target);
        using var platform = new LinuxAudioPlatform();
        await platform.CompareAsync(target, ComparisonMode.WithoutRoom);
        Console.WriteLine("preview-ready");
        await Task.Delay(TimeSpan.FromMinutes(1));
    }

    internal static async Task RunServiceAsync(LinuxAudioPlatform platform, string target)
    {
        RequireTestOutput(target);
        await platform.ApplyAsync(target, new(Spatial: false, Crossfeed: true));
        await platform.CompareAsync(target, ComparisonMode.WithoutCrossfeed);
        await platform.CompareAsync(target, ComparisonMode.None);
        if ((await platform.GetStatusAsync(target)).Applied?.Crossfeed != true)
            throw new InvalidDataException("Crossfeed was not restored after preview.");
        await platform.ApplyAsync(target, new(HeadphoneCorrection: new("test", "1", -3,
            [new(EqBandType.Peak, 1400, 3, 1)])));
        var configHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrEmpty(configHome) || !Path.IsPathFullyQualified(configHome))
            configHome = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        var config = Path.Combine(configHome, "pro-atmos", "filter-chain.conf");
        byte[] permanent = await File.ReadAllBytesAsync(config);
        foreach (var mode in new[] { ComparisonMode.WithoutRoom, ComparisonMode.WithoutHeadphones })
        {
            await platform.CompareAsync(target, mode);
            if ((await platform.GetStatusAsync(target)).Applied is null)
                throw new InvalidDataException("Потерян статус загруженного фильтра при сравнении.");
            await platform.CompareAsync(target, ComparisonMode.None);
            if ((await platform.GetStatusAsync(target)).Applied is null)
                throw new InvalidDataException("Основной профиль не восстановлен.");
        }
        var candidate = new DirectEffectSettings(HeadphoneCorrection: new("test", "1", -2,
            [new(EqBandType.LowPass, 8000, 0, 1)], StrengthPercent: 50), HeadphoneBassDb: 3);
        foreach (bool bypass in new[] { true, false })
        {
            await platform.CompareHeadphoneCandidateAsync(target, candidate, bypass);
            if ((await platform.GetStatusAsync(target)).Applied?.HeadphoneBassDb != 0)
                throw new InvalidDataException("Temporary candidate replaced the saved profile.");
        }
        await platform.CompareAsync(target, ComparisonMode.None);
        var start = new ProcessStartInfo(Environment.ProcessPath!)
            { UseShellExecute = false, RedirectStandardOutput = true };
        if (Path.GetFileName(start.FileName) == "dotnet") start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("--hold-preview");
        start.ArgumentList.Add(target);
        using var owner = Process.Start(start) ?? throw new IOException("Не удалось запустить проверку A/B.");
        try
        {
            if (await owner.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(20)) != "preview-ready")
                throw new IOException("Тестовый процесс не подтвердил загрузку временного профиля.");
        }
        finally
        {
            if (!owner.HasExited) owner.Kill();
            await owner.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
        }
        var timeout = Stopwatch.StartNew();
        while ((await platform.GetStatusAsync(target)).Applied is null)
        {
            if (timeout.Elapsed > TimeSpan.FromSeconds(8))
                throw new IOException("После аварийного выхода не восстановился сохранённый фильтр.");
            await Task.Delay(150);
        }
        if (!permanent.AsSpan().SequenceEqual(File.ReadAllBytes(config)))
            throw new InvalidDataException("Временное сравнение перезаписало основной профиль.");
    }

    private static void RequireTestOutput(string target)
    {
        if (!OperatingSystem.IsLinux() || !target.StartsWith("proatmos-test-", StringComparison.Ordinal))
            throw new ArgumentException("Для проверки требуется временный тестовый выход PipeWire.");
    }

    internal static void Run()
    {
        var target = new OutputDevice("alsa.front", "Передний выход", 48000, 2, 3);
        var other = target with { Id = "alsa.rear" };
        var settings = new DirectEffectSettings(HeadphoneCorrection: new HeadphoneCorrection("test", "1",
            -3, [new(EqBandType.Peak, 1400, 3, 1)]));
        var selected = new SavedProfile(target, settings, new string('A', 64), ["FL", "FR"], 48000);
        var adjacent = new SavedProfile(other, new(Spatial: false), new string('B', 64), ["FL", "FR"], 48000);
        var profiles = new Dictionary<string, SavedProfile> { [target.Id] = selected, [other.Id] = adjacent };
        var directory = Directory.CreateTempSubdirectory("pro-atmos-comparison-");
        try
        {
            JsonObject Module(SavedProfile profile) => JsonNode.Parse(FilterChain.Build(profile.Output,
                profile.Settings, profile.Token, directory.FullName, profile.Positions))!.AsObject();
            var persistent = LinuxAudioPlatform.ReplaceModule(null, Module(selected), target.Id, profiles)!;
            persistent = LinuxAudioPlatform.ReplaceModule(persistent, Module(adjacent), other.Id, profiles)!;
            string previous = persistent.ToJsonString();
            var crossfeed = selected with { Settings = settings with { Spatial = false, Crossfeed = true } };
            JsonArray CrossfeedNodes(ComparisonMode preview) =>
                LinuxAudioPlatform.BuildComparisonGraph(persistent, profiles, crossfeed, preview, "preview-x", directory.FullName)
                    ["context.modules"]!.AsArray().Single(n =>
                        (string?)n?["args"]?["capture.props"]?["pro-atmos.profile"] == "preview-x")!["args"]!
                    ["filter.graph"]!["nodes"]!.AsArray();
            var wet = CrossfeedNodes(ComparisonMode.None);
            var dry = CrossfeedNodes(ComparisonMode.WithoutCrossfeed);
            double[] Gains(JsonArray nodes) => nodes.Where(n => (string?)n?["label"] == "linear")
                .Select(n => (double)n!["control"]!["Mult"]!).Take(2).ToArray();
            if (!wet.Any(n => (string?)n?["label"] == "delay") || dry.Any(n => (string?)n?["label"] == "delay") ||
                dry.Count(n => (string?)n?["label"] == "bq_peaking") != 2 || Gains(dry).Length != 2 ||
                !Gains(dry).SequenceEqual(Gains(wet)) || Math.Abs(20 * Math.Log10(Gains(dry)[0]) + 5.7) > 0.011)
                throw new InvalidDataException("Crossfeed bypass must preserve EQ and -3 dB correction plus -2.7 dB trim.");
            foreach (var mode in new[] { ComparisonMode.WithoutHeadphones, ComparisonMode.WithoutRoom })
            {
                var preview = LinuxAudioPlatform.BuildComparisonGraph(persistent, profiles, selected,
                    mode, "test-preview", directory.FullName);
                var modules = preview["context.modules"]!.AsArray();
                JsonNode? Props(JsonNode? n) => n?["args"]?["capture.props"];
                var changed = modules.Single(n => Props(n)?["pro-atmos.target"]?.GetValue<string>() == target.Id)!;
                var unchanged = modules.Single(n => Props(n)?["pro-atmos.target"]?.GetValue<string>() == other.Id)!;
                var filters = changed["args"]!["filter.graph"]!["nodes"]!.AsArray();
                bool hasRoom = filters.Any(n => n?["label"]?.GetValue<string>() == "convolver");
                bool hasHeadphones = filters.Any(n => n?["label"]?.GetValue<string>() == "bq_peaking");
                if (Props(changed)?["pro-atmos.profile"]?.GetValue<string>() != "test-preview" ||
                    Props(unchanged)?["pro-atmos.profile"]?.GetValue<string>() != adjacent.Token ||
                    hasRoom != (mode == ComparisonMode.WithoutHeadphones) ||
                    hasHeadphones != (mode == ComparisonMode.WithoutRoom) || previous != persistent.ToJsonString())
                    throw new InvalidDataException("Сравнение изменило соседний выход, сохранённый профиль или неверный фильтр.");
            }
            var candidate = new HeadphoneCorrection("test", "1", -2,
                [new(EqBandType.LowPass, 8000, 0, 1)], StrengthPercent: 50);
            foreach (bool bypass in new[] { true, false })
            {
                var audition = new HeadphoneAudition(candidate, 3, bypass);
                var preview = LinuxAudioPlatform.BuildComparisonGraph(persistent, profiles, selected,
                    audition.Mode, "test-voicing", directory.FullName, audition);
                var nodes = preview["context.modules"]!.AsArray().Single(n =>
                    n?["args"]?["capture.props"]?["pro-atmos.profile"]?.GetValue<string>() == "test-voicing")!["args"]!
                    ["filter.graph"]!["nodes"]!.AsArray();
                var raw = nodes.Where(n => n?["label"]?.GetValue<string>() == "bq_raw").ToArray();
                if (raw.Length != (bypass ? 0 : 2) || nodes.Count(n => n?["label"]?.GetValue<string>() == "bq_lowshelf") != (bypass ? 0 : 2) ||
                    nodes.Count(n => n?["label"]?.GetValue<string>() == "convolver") != 4 ||
                    JsonNode.DeepEquals(preview["pro-atmos.profiles"], persistent["pro-atmos.profiles"]) == false)
                    throw new InvalidDataException("Graph applies the wrong candidate filters or changed the room or saved profile.");
                if (!bypass)
                {
                    var coefficients = raw[0]!["config"]!["coefficients"]!.AsArray().Single(n => n!["rate"]!.GetValue<int>() == 48000)!;
                    double numerator = coefficients["b0"]!.GetValue<double>() - coefficients["b1"]!.GetValue<double>() +
                        coefficients["b2"]!.GetValue<double>();
                    double denominator = 1 - coefficients["a1"]!.GetValue<double>() + coefficients["a2"]!.GetValue<double>();
                    if (Math.Abs(numerator / denominator - 0.5) > 1e-10)
                        throw new InvalidDataException("Configured PipeWire numerator does not give the expected high-frequency attenuation.");
                }
            }
        }
        finally { directory.Delete(recursive: true); }
    }
}
