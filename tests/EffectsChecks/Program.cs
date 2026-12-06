using System.Text;
using System.Text.Json;
using ProAtmos.Direct;

if (args is ["--headphone-apo-fixtures", var directory])
{
    HeadphoneVoicingChecks.WriteNativeFixtures(directory);
    return;
}

RewChecks.Run();
ResponseChecks.Run();
RoomChecks.Run();
EffectPlanChecks.Run();
HeadphoneVoicingChecks.Run();
SetupConfigChecks.Run();
VerifyConfiguration();
VerifyMasterGain();
Console.WriteLine("REW, АЧХ, общий запас уровня, ранние отражения и изоляция профилей проверены.");

static void VerifyConfiguration()
{
    var directory = Directory.CreateTempSubdirectory("proatmos-eq-");
    try
    {
        var root = Path.Combine(directory.FullName, "config.txt");
        var managed = Path.Combine(directory.FullName, "pro-atmos-effect.txt");
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        const string marker = "# Pro-Atmos managed endpoint effect";
        const string metadata = "# Pro-Atmos profiles ";
        var legacy = $$"""[{"Guid":"{{first}}","SampleRate":96000,"Settings":{"Spatial":false,"GainDb":0,"BassDb":3,"MidDb":4,"TrebleDb":5,"Crossfeed":false},"Version":2}]""";
        const string userConfig = "Preamp: -1 dB\r\nDevice: all\r\nInclude: pro-atmos-effect.txt\r\n";
        File.WriteAllText(root, userConfig, Encoding.Unicode);
        File.WriteAllLines(managed, [marker, metadata + legacy]);
        var rootBytes = File.ReadAllBytes(root);
        var peq = new DirectEffectSettings(Spatial: false, BassDb: 2, Bands:
        [
            new(EqBandType.LowShelf, 80.125, -3, 0.7, EqChannel.Left),
            new(EqBandType.HighPass, 120, 0, 0.7, EqChannel.TopFrontLeft),
            new(EqBandType.LowPass, 8000, 0, 0.7, EqChannel.TopBackRight, Enabled: false)
        ], UseLegacyHeadroom: false);
        const int mask = 0x2d63f;
        DirectWindowsEffect.UpdateConfig(directory.FullName, second, 96000, peq, mask);
        var text = File.ReadAllText(managed);
        Require(text.Contains("Preamp: -3 dB") && text.Contains("Preamp: -4 dB")
            && text.Contains("Preamp: -5 dB"), "При настройке второго выхода изменился прежний запас.");
        Require(text.Contains("Channel: L") && text.Contains("Fc 80.1250 Hz")
            && text.Contains("Channel: 9") && text.Contains("If: outputChannelCount == 12")
            && text.Contains("HPQ Fc 120 Hz") && !text.Contains("LPQ Fc 8000"), "Изменился формат или канал полосы.");
        Require(rootBytes.SequenceEqual(File.ReadAllBytes(root)), "Потерян исходный пользовательский config.txt.");
        DirectWindowsEffect.UpdateConfig(directory.FullName, second, 96000, peq, mask);
        Require(File.ReadAllText(managed) == text, "Повторная настройка меняет результат.");
        Require(DirectWindowsEffect.RefreshConfigLayout(directory.FullName, second, 96000, 3)
            && !File.ReadAllText(managed).Contains("HPQ Fc 120 Hz"), "После смены формата осталась высотная полоса.");
        Require(!DirectWindowsEffect.RefreshConfigLayout(directory.FullName, second, 96000, 3),
            "Повторное уведомление не должно записывать профиль.");
        Require(DirectWindowsEffect.RefreshConfigLayout(directory.FullName, second, 96000, mask)
            && File.ReadAllText(managed).Contains("Channel: 9"), "Высотная полоса не восстановилась.");
        var update = new DirectEffectSettings(Spatial: false, BassDb: 6, MidDb: 6, TrebleDb: 6, UseLegacyHeadroom: false);
        DirectWindowsEffect.UpdateConfig(directory.FullName, first, 96000, update, 3);
        text = File.ReadAllText(managed);
        Require(!text.Contains("Preamp: -3 dB") && text.Contains("Filter: ON PK Fc 1000 Hz Gain 6 dB Q 1"),
            "Явное обновление не заменило прежнее суммирование усиления.");
        DirectWindowsEffect.UpdateConfig(directory.FullName, first, 0, null);
        Require(!File.ReadAllText(managed).Contains(first.ToString()) && File.ReadAllText(managed).Contains(second.ToString()),
            "Отключение выхода изменило чужой профиль.");
        File.WriteAllText(managed, marker + "\n" + metadata + "{malformed");
        var broken = File.ReadAllBytes(managed);
        try { DirectWindowsEffect.UpdateConfig(directory.FullName, first, 96000, update, 3); }
        catch (InvalidDataException) when (File.ReadAllBytes(managed).SequenceEqual(broken)) { return; }
        throw new Exception("Повреждённые настройки должны оставаться доступными для восстановления.");
    }
    finally { directory.Delete(recursive: true); }
}

static void Require(bool good, string message)
{
    if (!good) throw new InvalidDataException(message);
}

static void VerifyMasterGain()
{
    var directory = Directory.CreateTempSubdirectory("proatmos-master-gain-");
    try
    {
        var endpoint = Guid.NewGuid();
        File.WriteAllText(Path.Combine(directory.FullName, "config.txt"), "Device: all\n");
        string path = Path.Combine(directory.FullName, "pro-atmos-effect.txt");
        var old = JsonSerializer.Deserialize<DirectEffectSettings>("""{"Spatial":false,"GainDb":6,"Crossfeed":true}""");
        Require(old is { GainDb: 6, UsePostProcessingGain: false },
            "Открытие профиля 0.7 с положительным уровнем незаметно включило новое усиление.");
        var correction = new HeadphoneCorrection("test", "1", -2, [new(EqBandType.Peak, 1200, 5, 1)]);
        var settings = new DirectEffectSettings(Spatial: false, Crossfeed: true, HeadphoneCorrection: correction);
        foreach (var (profile, mask, preview) in new (DirectEffectSettings, int, EffectPreview)[]
        {
            (settings, 3, EffectPreview.None),
            (settings, 3, EffectPreview.WithoutHeadphones),
            (settings with { Crossfeed = false, Spatial = true, RoomStyle = RoomStyle.Wide }, 3, EffectPreview.WithoutRoom),
            (settings with { Crossfeed = false, Spatial = true, RoomStyle = RoomStyle.Wide,
                HeadphoneCorrection = null }, 3, EffectPreview.None),
            (settings with { Crossfeed = false, Bands = [new(EqBandType.Peak, 300, -4, 1, EqChannel.Left)] },
                0x3f, EffectPreview.None)
        })
        {
            string[] Commands(DirectEffectSettings candidate)
            {
                DirectWindowsEffect.UpdateConfig(directory.FullName, endpoint, 96000, candidate, mask,
                    previewProcessId: preview == EffectPreview.None ? 0 : Environment.ProcessId,
                    previewWithoutRoom: preview == EffectPreview.WithoutRoom);
                return File.ReadAllLines(path).Where(line => !line.StartsWith('#')).ToArray();
            }

            var baseline = Commands(profile);
            Require(!File.ReadAllText(path).Contains("UsePostProcessingGain", StringComparison.Ordinal),
                "Старый профиль должен сохранить прежнюю схему без автоматического изменения уровня.");
            foreach (double gain in new[] { -6d, 0.5d, 3d, 6d })
            {
                var commands = Commands(profile with { GainDb = gain, UsePostProcessingGain = true });
                string[] expected = [.. baseline[..^1], "Channel: all", FormattableString.Invariant($"Preamp: {gain} dB"), "Device: all"];
                Require(commands.SequenceEqual(expected), "При изменении общего уровня изменился фильтр или его запас.");
                Require(File.ReadAllText(path).Contains("\"UsePostProcessingGain\":true", StringComparison.Ordinal),
                    "Общий уровень должен сохранять новый режим при повторном открытии профиля.");
            }
        }
    }
    finally { directory.Delete(recursive: true); }
}
