using System.Security.Cryptography;
using System.Text;
using ProAtmos.Diagnostics;
using ProAtmos.Localization;

internal static class ApoDiagnosticsChecks
{
    internal static void Run()
    {
        var fixture = Directory.CreateTempSubdirectory("proatmos-apo-diagnostics-");
        string language = UiLanguage.Language;
        try
        {
            string directory = Directory.CreateDirectory(Path.Combine(fixture.FullName, "config")).FullName;
            string nested = Directory.CreateDirectory(Path.Combine(directory, "custom")).FullName;
            string main = Path.Combine(directory, "config.txt");
            string filters = Path.Combine(nested, "бас.txt");
            File.WriteAllText(main, """
                # Filter: ON PK Fc 1 Hz Gain 10 dB Q 1
                Preamp: -6 dB
                Device: {799b8529-4531-4503-badf-507bd8eddc42}
                Include: custom\бас.txt
                Include: pro-atmos-effect.txt
                GraphicEQ: 20 0; 100 -0.00; 1000 0
                Include: ..\outside.txt
                Include: missing.txt
                """, Encoding.Unicode);
            File.WriteAllText(filters, """
                Filter  1: ON PK Fc 20,0 Hz Gain 4,0 dB Q 1,00
                Filter  2: OFF PK Fc 80 Hz Gain 5 dB Q 1
                Preamp: +0.0 dB
                If: sampleRate == 96000
                Filter: ON PK Fc 45 Hz Gain 2 dB Q 1
                EndIf:
                Include: ..\config.txt
                """);
            File.WriteAllText(Path.Combine(directory, "pro-atmos-effect.txt"), "Preamp: -30 dB");
            File.WriteAllText(Path.Combine(fixture.FullName, "outside.txt"), "Preamp: -29 dB");
            string[] paths = Directory.GetFiles(fixture.FullName, "*", SearchOption.AllDirectories);
            byte[][] before = paths.Select(path => SHA256.HashData(File.ReadAllBytes(path))).ToArray();

            var report = ApoConfigDiagnostics.Inspect(directory);
            Require(!report.Truncated && report.Directives.Count == 3 && report.Unreadable.Count == 2,
                "The inspection did not distinguish processing, disabled or flat settings, and unreadable includes.");
            Require(report.Directives[0] == new ApoConfigDiagnostics.Directive("config.txt", 2, "Preamp: -6 dB") &&
                report.Directives[1] == new ApoConfigDiagnostics.Directive(@"custom\бас.txt", 1, "Filter  1: ON PK Fc 20,0 Hz Gain 4,0 dB Q 1,00") &&
                report.Directives[2] == new ApoConfigDiagnostics.Directive(@"custom\бас.txt", 5, "Filter: ON PK Fc 45 Hz Gain 2 dB Q 1") &&
                report.Unreadable.SequenceEqual(["config.txt:7", "missing.txt"]),
                "The inspection lost directive provenance, followed a restricted include or did not guard against cycles.");

            foreach (var (culture, lineLabel) in new[] { ("en-US", "line 2"), ("ru-RU", "строка 2"), ("zh-Hans", "第 2 行") })
            {
                UiLanguage.Set(culture);
                var displayed = ApoConfigDiagnostics.Describe(report);
                Require(displayed.Contains(lineLabel, StringComparison.Ordinal) &&
                    displayed.Contains(@"custom\бас.txt", StringComparison.Ordinal) &&
                    !displayed.Contains(fixture.FullName, StringComparison.OrdinalIgnoreCase),
                    $"The {culture} report lost an attribution or exposed the absolute path.");
            }

            Require(paths.Select((path, index) => SHA256.HashData(File.ReadAllBytes(path)).SequenceEqual(before[index])).All(same => same),
                "Inspecting Equalizer APO changed configuration files.");
            File.WriteAllText(main, string.Concat(Enumerable.Repeat("Preamp: -1 dB\n", 128)));
            report = ApoConfigDiagnostics.Inspect(directory);
            Require(report.Truncated && report.Directives.Count == 32, "Long configurations must have bounded output.");
        }
        finally
        {
            UiLanguage.Set(language);
            fixture.Delete(recursive: true);
        }
        Console.WriteLine("PASS read-only Equalizer APO diagnostics with localized file and line attribution.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
