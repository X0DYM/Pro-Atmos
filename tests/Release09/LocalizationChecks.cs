using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Media;
using ProAtmos.Desktop;
using ProAtmos.Localization;

internal static partial class LocalizationChecks
{
    internal static void Run()
    {
        var catalog = UiLanguage.TranslationTable;
        foreach (var (key, values) in catalog)
        {
            Require(values.All(value => !string.IsNullOrWhiteSpace(value)), key);
            var placeholders = FindPlaceholders(values[0]);
            foreach (string value in values)
            {
                Require(placeholders.SequenceEqual(FindPlaceholders(value)), key);
                if (placeholders.Length > 0)
                    _ = CompositeFormat.Parse(value);
            }
        }

        var font = new Typeface(DesktopFonts.Chinese).GlyphTypeface;
        Require(font.FamilyName == "Noto Sans SC", $"unexpected CJK family {font.FamilyName}");
        var characters = catalog.Values.SelectMany(values => values[2].EnumerateRunes())
            .Select(rune => rune.Value).Where(code => code >= 0x3000).Distinct();
        foreach (int code in characters)
            Require(font.CharacterToGlyphMap.TryGetGlyph(code, out ushort glyph) && glyph != 0,
                $"bundled CJK font lacks U+{code:X}");
        Console.WriteLine($"PASS {catalog.Count} locale keys, format placeholders and offline CJK glyphs.");
    }

    private static string[] FindPlaceholders(string value) => Placeholder().Matches(value)
        .Select(match => match.Groups[1].Value).Distinct().Order().ToArray();

    private static void Require(bool condition, string detail)
    {
        if (!condition)
            throw new InvalidOperationException($"Locale verification failed: {detail}");
    }

    [GeneratedRegex(@"\{(\d+)(?:[,:][^}]*)?\}")]
    private static partial Regex Placeholder();
}
