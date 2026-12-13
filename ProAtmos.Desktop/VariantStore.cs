using System.Text.Json;
using System.Text.Json.Serialization;
using ProAtmos.Direct;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Desktop;

internal sealed record VariantTone(DirectEffectSettings Effects, HeadphoneProfile? Headphones)
{
    internal static VariantTone Capture(DirectEffectSettings settings, HeadphoneProfile? headphones) =>
        new(settings with { GainDb = 0, UsePostProcessingGain = false }, headphones);

    internal DirectEffectSettings ForOutput(DirectEffectSettings current) => Effects with
    {
        GainDb = current.GainDb,
        UsePostProcessingGain = current.UsePostProcessingGain
    };

    internal bool Matches(VariantTone other)
    {
        if (this == other) return true;
        var target = other.Effects;
        return Effects with { Bands = target.Bands, QuickBands = target.QuickBands, HeadphoneCorrection = target.HeadphoneCorrection } == target &&
            Effects.Bands.AsSpan().SequenceEqual(target.Bands) &&
            Effects.QuickBands.AsSpan().SequenceEqual(target.QuickBands) &&
            SameCorrection(Effects.HeadphoneCorrection, target.HeadphoneCorrection) &&
            (Headphones == other.Headphones || Headphones is { } left && other.Headphones is { } right &&
             left with { Correction = right.Correction, RememberedCorrection = right.RememberedCorrection } == right &&
             SameCorrection(left.Correction, right.Correction) && SameCorrection(left.RememberedCorrection, right.RememberedCorrection));
    }

    private static bool SameCorrection(HeadphoneCorrection? left, HeadphoneCorrection? right) => left == right ||
        left is not null && right is not null && left with { Bands = right.Bands } == right && left.Bands.AsSpan().SequenceEqual(right.Bands);

    internal void Validate()
    {
        if (Effects is null || Effects.GainDb != 0 || Effects.UsePostProcessingGain)
            throw new InvalidDataException(Text("Variant.Invalid"));
        Effects.Validate();
        Headphones?.Validate();
    }
}

internal sealed record SoundVariant(Guid Id, string? Name, VariantTone Saved, VariantTone? Draft = null)
{
    internal string Title => Name ?? Text("Variant.Main");
    internal VariantTone Current => Draft ?? Saved;
}

internal sealed record OutputVariants(Guid Active, SoundVariant[] Items)
{
    internal SoundVariant Selected => Items.First(item => item.Id == Active);

    internal static OutputVariants Initial(VariantTone tone)
    {
        Guid id = Guid.NewGuid();
        return new(id, [new(id, null, tone)]);
    }

    internal OutputVariants Edit(VariantTone tone)
    {
        var current = Selected;
        if (current.Current == tone) return this;
        return Replace(current with { Draft = current.Saved.Matches(tone) ? null : tone });
    }

    internal OutputVariants Save() => Replace(Selected with { Saved = Selected.Current, Draft = null });
    internal OutputVariants Discard() => Replace(Selected with { Draft = null });
    internal OutputVariants Rename(string name) => Replace(Selected with { Name = name.Trim() });

    private OutputVariants Replace(SoundVariant next) =>
        this with { Items = Items.Select(item => item.Id == next.Id ? next : item).ToArray() };

    internal OutputVariants Add(string name, bool copy)
    {
        var tone = copy ? Selected.Current : new VariantTone(new(Spatial: false), null);
        var id = Guid.NewGuid();
        return new(id, [.. Items, new(id, name.Trim(), tone)]);
    }

    internal OutputVariants Delete()
    {
        if (Items.Length < 2) throw new InvalidOperationException(Text("Variant.Last"));
        var remaining = Items.Where(item => item.Id != Active).ToArray();
        return new(remaining[0].Id, remaining);
    }

    internal const int NameLength = 60;

    internal bool Accepts(string name, bool rename) => name.Trim() is { Length: > 0 and <= NameLength } trimmed &&
        !trimmed.Any(char.IsControl) && Items.All(item => (rename && item.Id == Active) ||
            (item.Name is null
                ? !TranslationTable["Variant.Main"].Contains(trimmed, StringComparer.OrdinalIgnoreCase)
                : !string.Equals(trimmed, item.Name, StringComparison.OrdinalIgnoreCase)));

    internal void Validate()
    {
        var names = new HashSet<string?>(StringComparer.OrdinalIgnoreCase);
        var ids = new HashSet<Guid>();
        if (Items is null) throw new InvalidDataException(Text("Variant.Invalid"));
        foreach (var item in Items)
        {
            if (item is null || item.Id == Guid.Empty || !ids.Add(item.Id) || !names.Add(item.Name) || item.Saved is null ||
                (item.Name is { } name && (name.Length is 0 or > NameLength || name != name.Trim() || name.Any(char.IsControl))))
                throw new InvalidDataException(Text("Variant.Invalid"));
            item.Saved.Validate();
            item.Draft?.Validate();
        }
        if (!ids.Contains(Active)) throw new InvalidDataException(Text("Variant.Invalid"));
    }
}

internal sealed class VariantStore
{
    private sealed record Archive(int Version, Dictionary<string, OutputVariants> Outputs);

    private const int Version = 1;
    private static readonly JsonSerializerOptions Options = new()
    {
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal static string DefaultPath => Path.Combine(Path.GetDirectoryName(PreferenceFile)!, "variants.json");

    private readonly string? path;
    private readonly Dictionary<string, OutputVariants> outputs;
    private bool dirty;

    internal VariantStore(string? path)
    {
        this.path = path;
        if (path is null) { outputs = []; return; }
        try { outputs = Read(path); }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { outputs = []; }
    }

    private static Dictionary<string, OutputVariants> Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var data = JsonSerializer.Deserialize<Archive>(stream, Options);
        if (data is null || data.Version != Version || data.Outputs is null)
            throw new InvalidDataException(Text("Variant.Invalid"));
        foreach (var (id, list) in data.Outputs)
        {
            if (string.IsNullOrWhiteSpace(id) || list is null)
                throw new InvalidDataException(Text("Variant.Invalid"));
            list.Validate();
        }
        return data.Outputs;
    }

    internal OutputVariants? Get(string id) => outputs.GetValueOrDefault(id);

    internal void Seed(string id, VariantTone tone) => outputs.TryAdd(id, OutputVariants.Initial(tone));

    internal void Set(string id, OutputVariants next)
    {
        if (ReferenceEquals(Get(id), next)) return;
        outputs[id] = next;
        dirty = true;
    }

    internal void Flush()
    {
        if (!dirty || path is null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new Archive(Version, outputs), Options);
                stream.Flush(flushToDisk: true);
            }
            Read(temporary);
            File.Move(temporary, path, overwrite: true);
            dirty = false;
        }
        finally { File.Delete(temporary); }
    }
}
