using System.Text.Json;
using System.Text.Json.Serialization;
using ProAtmos.Direct;

namespace ProAtmos.Desktop;

internal readonly record struct HeadphoneReferencePoint(double Hz, double MeasuredDb, double TargetDb);

internal static class HeadphoneReference
{
    private sealed record Source(string Id, string SourceUrl, EqBand[] Bands, double[][] Points);

    private sealed record Reference(string SourceUrl, EqBand[] Bands, HeadphoneReferencePoint[] Points);

    private static readonly Lazy<Dictionary<string, Reference>> References = new(Load);

    internal static HeadphoneReferencePoint[]? Find(string presetId, EqBand[] originalBands) =>
        References.Value.TryGetValue(presetId, out var reference) && reference.Bands.SequenceEqual(originalBands)
            ? reference.Points : null;

    internal static string? SourceUrl(string presetId) => References.Value.GetValueOrDefault(presetId)?.SourceUrl;

    private static Dictionary<string, Reference> Load()
    {
        using var stream = typeof(HeadphoneReference).Assembly.GetManifestResourceStream("ProAtmos.HeadphoneReference.CustomOnePro.json");
        if (stream is null)
            return [];

        var options = new JsonSerializerOptions { Converters = { new JsonStringEnumConverter<EqBandType>() } };
        var sources = JsonSerializer.Deserialize<Source[]>(stream, options) ?? [];
        return sources.ToDictionary(source => source.Id, source => new Reference(source.SourceUrl, source.Bands,
            source.Points.Select(point => new HeadphoneReferencePoint(point[0], point[1], point[2])).ToArray()),
            StringComparer.Ordinal);
    }
}
