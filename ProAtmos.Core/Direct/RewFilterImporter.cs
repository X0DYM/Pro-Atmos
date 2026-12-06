using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Direct;

public static partial class RewFilterImporter
{
    private const string Number = @"[+-]?(?:[0-9]+(?:[.,][0-9]+)?|[.,][0-9]+)(?:[eE][+-]?[0-9]+)?";
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(@"^Filter\s*(?:[0-9]+)?\s*:\s*(ON|OFF)\s+([a-z]+)(?:\s+(.*))?$", Options)]
    private static partial Regex FilterRow();

    [GeneratedRegex(@"^(?:(?<slope>" + Number + @")\s*dB\s+)?Fc\s*(?<frequency>[0-9.,+\-\u00a0\u202f]+(?:[eE][+-]?[0-9]+)?)\s*H\s*z" +
        @"(?:\s+Gain\s*(?<gain>" + Number + @")\s*dB)?(?:\s+Q\s*(?<q>" + Number + @"))?" +
        @"(?:\s+T60\s+target\s+(?<decay>" + Number + @")\s*ms)?$", Options)]
    private static partial Regex Parameters();

    [GeneratedRegex(@"^(?:Dated|Notes|Target level|House curve)\s*:", Options)]
    private static partial Regex HeaderField();

    [GeneratedRegex(@"^Equali[sz]er\s*:\s*(.+)$", Options)]
    private static partial Regex EqualiserHeader();

    [GeneratedRegex(@"^[+-]?[0-9]{1,3}(?:[\u00a0\u202f][0-9]{3})+(?:[.,][0-9]+)?(?:[eE][+-]?[0-9]+)?$")]
    private static partial Regex GroupedFrequency();

    public static EqBand[] Parse(string text, EqChannel channel = EqChannel.All)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (!Enum.IsDefined(channel))
            throw new ArgumentOutOfRangeException(nameof(channel));

        using var reader = new StringReader(text);
        var bands = new List<EqBand>();
        bool rewHeader = false;
        bool startedFilters = false;
        int lineNumber = 0;
        while (reader.ReadLine() is { } raw)
        {
            lineNumber++;
            var line = raw.Trim().TrimStart('\ufeff').TrimStart();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            if (line.Contains('\0'))
                throw Error(lineNumber, Text("Rew.TextFile"));

            var filter = FilterRow().Match(line);
            if (filter.Success)
            {
                startedFilters = true;
                var name = filter.Groups[2].Value.ToUpperInvariant();
                var parameters = filter.Groups[3].Value;
                if (name == "NONE" && parameters.Length == 0)
                    continue;
                if (bands.Count == DirectEffectSettings.MaximumBands)
                    throw Error(lineNumber, Text("Rew.Bands", DirectEffectSettings.MaximumBands));
                var enabled = filter.Groups[1].Value.Equals("ON", StringComparison.OrdinalIgnoreCase);
                bands.Add(ParseBand(name, parameters, channel, enabled, lineNumber));
                continue;
            }

            if (!startedFilters && line.Equals("Filter Settings file", StringComparison.OrdinalIgnoreCase))
            {
                rewHeader = true;
                continue;
            }
            if (!startedFilters && EqualiserHeader().Match(line) is { Success: true } header)
            {
                if (!header.Groups[1].Value.Equals("Generic", StringComparison.OrdinalIgnoreCase)
                    && !header.Groups[1].Value.Equals("Equalizer APO", StringComparison.OrdinalIgnoreCase))
                    throw Error(lineNumber, Text("Rew.Generic"));
                rewHeader = true;
                continue;
            }
            if (rewHeader && !startedFilters && !line.StartsWith("Filter", StringComparison.OrdinalIgnoreCase))
            {
                int colon = line.IndexOf(':');
                if (HeaderField().IsMatch(line) || colon < 0 ||
                    (colon > 0 && char.IsDigit(line[colon - 1]) &&
                     colon + 1 < line.Length && char.IsDigit(line[colon + 1])))
                    continue;
            }
            throw Error(lineNumber, Text("Rew.InvalidLine"));
        }
        if (bands.Count == 0)
            throw Error(Math.Max(1, lineNumber), Text("Rew.NoBands"));
        return [.. bands];
    }

    private static EqBand ParseBand(string name, string parameters, EqChannel channel, bool enabled, int line)
    {
        EqBandType type = name switch
        {
            "PK" or "PEQ" or "MODAL" => EqBandType.Peak,
            "LS" or "LSC" => EqBandType.LowShelf,
            "HS" or "HSC" => EqBandType.HighShelf,
            "LP" or "LPQ" => EqBandType.LowPass,
            "HP" or "HPQ" => EqBandType.HighPass,
            _ => throw Error(line, Text("Rew.UnsupportedType", name))
        };
        var fields = Parameters().Match(parameters);
        if (!fields.Success)
            throw Error(line, Text("Rew.Parameters", name));
        double frequency = Frequency(fields.Groups["frequency"].Value, line);
        double? gain = Read(fields, "gain", line);
        double? q = Read(fields, "q", line);
        double? slope = Read(fields, "slope", line);
        bool shelf = type is EqBandType.LowShelf or EqBandType.HighShelf;
        bool requiresGain = shelf || type == EqBandType.Peak;
        if (gain.HasValue != requiresGain || (type == EqBandType.Peak && !q.HasValue)
            || (slope.HasValue && (!shelf || q.HasValue))
            || (fields.Groups["decay"].Success && name != "MODAL"))
            throw Error(line, Text("Rew.Combination", name));

        if (shelf)
        {
            double amplitude = Math.Pow(10, gain!.Value / 40);
            double s = slope.HasValue ? slope.Value / 12 : q.HasValue
                ? 1 / ((1 / (q.Value * q.Value) - 2) / (amplitude + 1 / amplitude) + 1)
                : 0.9;
            if (slope.HasValue && slope.Value <= 0)
                throw Error(line, Text("Rew.Slope"));
            if ((name is "LS" or "HS") && (slope.HasValue || q.HasValue))
            {
                double offset = Math.Pow(10, Math.Abs(gain.Value) / (80 * s));
                frequency = type == EqBandType.LowShelf ? frequency * offset : frequency / offset;
            }
            q ??= 1 / Math.Sqrt((amplitude + 1 / amplitude) * (1 / s - 1) + 2);
        }
        var band = new EqBand(type, frequency, gain ?? 0, q ?? Math.Sqrt(0.5), channel, enabled);
        try { band.Validate(); }
        catch (ArgumentException error) { throw Error(line, error.Message); }
        return band;
    }

    private static double Frequency(string token, int line)
    {
        bool grouped = token.Contains('\u00a0') || token.Contains('\u202f');
        if (grouped && !GroupedFrequency().IsMatch(token))
            throw Error(line, Text("Rew.FrequencyGrouping", token));
        string value = token.Replace("\u00a0", "").Replace("\u202f", "").Replace(',', '.');
        double result = ReadNumber(value, line);
        if (!grouped && result >= 1 && value.Length >= 5 && value[^4] == '.' &&
            !value.Contains('e', StringComparison.OrdinalIgnoreCase))
            throw Error(line, Text("Rew.FrequencyAmbiguous", token, value.Replace(".", "")));
        return result;
    }

    private static double? Read(Match fields, string key, int line) =>
        fields.Groups[key].Success ? ReadNumber(fields.Groups[key].Value.Replace(',', '.'), line) : null;

    private static double ReadNumber(string token, int line) =>
        double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value)
            ? value : throw Error(line, Text("Rew.Finite"));

    private static InvalidDataException Error(int line, string message) => new(Text("Rew.Line", line, message));
}
