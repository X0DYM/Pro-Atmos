using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Direct;

internal sealed record PortableOutputProfile(
    [property: JsonRequired] int Version,
    [property: JsonRequired] DirectEffectSettings Effects,
    [property: JsonRequired] HeadphoneProfile? Headphones)
{
    internal const string Extension = ".proatmos.json";
    private const int CurrentVersion = 2;
    private const int MaximumBytes = 512 * 1024;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 24
    };

    internal static PortableOutputProfile Create(DirectEffectSettings effects, HeadphoneProfile? headphones) =>
        new(CurrentVersion, effects with { HeadphoneCorrection = null }, headphones);

    internal static PortableOutputProfile Read(string path)
    {
        try
        {
            using var input = File.OpenRead(path);
            if (input.Length is <= 0 or > MaximumBytes)
                throw new InvalidDataException(Text("Profile.Size"));
            var bytes = new byte[(int)input.Length];
            input.ReadExactly(bytes);
            var json = bytes.AsMemory();
            if (json.Span.StartsWith(new byte[] { 0xef, 0xbb, 0xbf }))
                json = json[3..];
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = JsonOptions.MaxDepth });
            CheckUniqueProperties(document.RootElement);
            var result = document.Deserialize<PortableOutputProfile>(JsonOptions)
                ?? throw new InvalidDataException(Text("Profile.Empty"));
            result.Validate();
            var effects = document.RootElement.GetProperty(nameof(Effects));
            string[] required = [nameof(Effects.Spatial), nameof(Effects.Crossfeed), nameof(Effects.GainDb),
                nameof(Effects.BassDb), nameof(Effects.MidDb), nameof(Effects.TrebleDb), nameof(Effects.Bands),
                nameof(Effects.DepthPercent), nameof(Effects.UseLegacyHeadroom)];
            if (required.Any(key => !effects.TryGetProperty(key, out _)))
                throw new InvalidDataException(Text("Profile.Properties"));
            if (result.Version == 1 && (effects.TryGetProperty(nameof(Effects.HeadphoneBassDb), out _) ||
                HasVoicingFields(document.RootElement.GetProperty(nameof(Headphones)))))
                throw new InvalidDataException(Text("Profile.VersionRequired"));
            return result;
        }
        catch (Exception error) when (error is JsonException or ArgumentException)
        {
            throw new InvalidDataException(Text("Profile.Invalid"), error);
        }
    }

    internal void Write(string path)
    {
        Validate();
        string destination = Path.GetFullPath(path);
        string staging = Path.Combine(Path.GetDirectoryName(destination)!, $".pro-atmos-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(output, this, JsonOptions);
                output.Flush(flushToDisk: true);
            }
            File.Move(staging, destination, overwrite: true);
        }
        finally
        {
            File.Delete(staging);
        }
    }

    private void Validate()
    {
        if (Version is < 1 or > CurrentVersion)
            throw new InvalidDataException(Text("Profile.Version"));
        if (Effects is null || Effects.HeadphoneCorrection is not null)
            throw new InvalidDataException(Text("Profile.CorrectionLocation"));
        if (Version == 1 && (Effects.HeadphoneBassDb != 0 ||
            (Headphones?.Correction ?? Headphones?.RememberedCorrection) is { } stored &&
            (stored.StrengthPercent is not null || stored.ApproximateMatch)))
            throw new InvalidDataException(Text("Profile.VersionRequired"));
        Effects.Validate();
        Headphones?.Validate();
    }

    private static void CheckUniqueProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new InvalidDataException(Text("Profile.DuplicateProperties"));
                CheckUniqueProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                CheckUniqueProperties(item);
        }
    }

    private static bool HasVoicingFields(JsonElement headphones) =>
        headphones.ValueKind == JsonValueKind.Object &&
        new[] { nameof(HeadphoneProfile.Correction), nameof(HeadphoneProfile.RememberedCorrection) }
            .Any(property => headphones.TryGetProperty(property, out var correction) && correction.ValueKind == JsonValueKind.Object &&
                (correction.TryGetProperty(nameof(HeadphoneCorrection.StrengthPercent), out _) ||
                 correction.TryGetProperty(nameof(HeadphoneCorrection.ApproximateMatch), out _)));
}
