using System.IO;
using ProAtmos.Direct;
using ProAtmos.Localization;

public static class RewChecks
{
    public static void Run()
    {
        const string export = """
            Filter Settings file

            Room EQ V5,01
            Dated: 03.02.2020 16:00
            Notes: правый канал
            Equaliser: Generic
            Feb 3 16:00:15
            Filter  1: ON  PK     Fc    41,0 Hz  Gain -4,0 dB Q  1,20
            Filter  2: OFF PEQ    Fc   410.5 Hz  Gain  2.5 dB Q  1.07
            Filter  3: ON None
            Filter  4: OFF None
            Filter  5: ON LPQ     Fc   12000 Hz  Q  0,400
            """;
        var parsed = RewFilterImporter.Parse(export, EqChannel.Right);
        if (parsed.Length != 3 || parsed[0] != new EqBand(EqBandType.Peak, 41, -4, 1.2, EqChannel.Right) ||
            parsed[1] != new EqBand(EqBandType.Peak, 410.5, 2.5, 1.07, EqChannel.Right, false) ||
            parsed[2] != new EqBand(EqBandType.LowPass, 12000, 0, 0.4, EqChannel.Right))
            throw new Exception("Потеряны параметры или состояние полос REW.");

        var shelves = RewFilterImporter.Parse("""
            Filter: ON LS 12dB Fc 400 Hz Gain 8 dB
            Filter: ON HSC Fc 800 Hz Gain -8 dB Q 1
            Filter: ON HS 6dB Fc 400 Hz Gain -8 dB
            Filter: ON LSC 6 dB Fc 100 Hz Gain 8 dB
            Filter: ON HP Fc 20 Hz
            Filter: ON Modal Fc 150 Hz Gain 3 dB Q 4 T60 target 100 ms
            """);
        Near(shelves[0].FrequencyHz, 503.570164717667);
        Near(shelves[0].Q, Math.Sqrt(0.5));
        Near(shelves[1].FrequencyHz, 800);
        Near(shelves[1].Q, 1);
        Near(shelves[2].FrequencyHz, 252.382937792077);
        Near(shelves[2].Q, 0.4870318879967054);
        Near(shelves[3].FrequencyHz, 100);
        Near(shelves[3].Q, shelves[2].Q);
        Near(shelves[4].Q, Math.Sqrt(0.5));
        if (shelves[5] != new EqBand(EqBandType.Peak, 150, 3, 4))
            throw new Exception("Не сохранены частота, усиление или Q полосы Modal.");
        var fractional = RewFilterImporter.Parse("\ufeffFilter: ON HP Fc 10\u202f000 H z\r\n" +
            "Filter 2: ON PK Fc 1.2305e2 Hz Gain -1dB Q 0.6\n" +
            "Filter: ON HP Fc 12\u00a0345,125 Hz\nFilter: ON HP Fc 80.1250 Hz\nFilter: ON HP Fc 80125 Hz");
        Near(fractional[0].FrequencyHz, 10000);
        Near(fractional[1].FrequencyHz, 123.05);
        Near(fractional[2].FrequencyHz, 12345.125);
        Near(fractional[3].FrequencyHz, 80.125);
        Near(fractional[4].FrequencyHz, 80125);

        const string valid = "Filter: ON PK Fc 750 Hz Gain -3 dB Q 2";
        Reject(valid + "\nFilter: ON AP Fc 400 Hz Q 1", 2);
        Reject(valid + "\nInclude: external.txt", 2);
        Reject("Filter Settings file\nRoom EQ V5.20\nDevice: all\n" + valid, 3);
        Reject("Channel: L\n" + valid, 1);
        Reject("Equaliser: DSP1124P\n" + valid, 1);
        Reject("Filter: ON PK Fc NaN Hz Gain 0 dB Q 1", 1);
        Reject("Filter: ON LS 12dB Fc 900 Hz Gain 7 dB Q 1", 1);
        Reject("Filter: ON None", 1);
        Reject(valid + "\nFilter: ON HP Fc 80.125 Hz", 2);
        Reject(valid + "\nFilter: ON HP Fc 80,125 Hz", 2);
        Reject("Filter: ON HP Fc 0.125 Hz", 1);
        Reject("Filter: ON HP Fc 8.000 Hz", 1);
        Reject("Filter: ON HP Fc 80\u00a012 Hz", 1);
        Reject(valid + "\nFilter: ON LPQ Fc 750 Hz Q 0", 2);
        Reject(valid + "\nFilter: ON PK Fc 750 Hz Gain -3 dB Q 1 ignored", 2);
        Reject(string.Join('\n', Enumerable.Repeat(valid, DirectEffectSettings.MaximumBands + 1)),
            DirectEffectSettings.MaximumBands + 1);

        string previousLanguage = UiLanguage.Language;
        try
        {
            foreach (var (language, prefix) in new[]
            {
                ("en-US", "Line 2 — unknown command"),
                ("ru-RU", "Строка 2 — неизвестная команда"),
                ("zh-Hans", "第 2 行 · 无法识别的命令")
            })
            {
                UiLanguage.Set(language);
                Reject(valid + "\nInclude: external.txt", 2, prefix);
                Near(RewFilterImporter.Parse("Filter: ON HP Fc 123,25 Hz")[0].FrequencyHz, 123.25);
            }
        }
        finally { UiLanguage.Set(previousLanguage); }
    }

    private static void Near(double value, double expected)
    {
        if (!double.IsFinite(value) || Math.Abs(value - expected) > 1e-8)
            throw new Exception($"Полка REW. Получено {value}, ожидалось {expected}.");
    }

    private static void Reject(string text, int line, string? expectedPrefix = null)
    {
        try { RewFilterImporter.Parse(text); }
        catch (InvalidDataException error) when (error.Message.StartsWith(
            expectedPrefix ?? UiLanguage.Text("Rew.Line", line, ""), StringComparison.Ordinal)) { return; }
        throw new Exception($"Ожидалась ошибка импорта в строке {line}.");
    }
}
