using System.IO;

namespace ProAtmos.Direct;

internal static class HeadphonePresets
{
    internal const string DemoModel = "beyerdynamic CUSTOM ONE PRO";
    internal const string DemoProductId = "beyerdynamic::custom_one_pro";
    internal const string Snapshot = "0b88ecd4e2bef7cf69fd5d50f1d06fb586c10865";
    private const string StepPrefix = "beyerdynamic:custom_one_pro::autoeq_innerfidelity_step_";
    private static readonly Lazy<HeadphoneCatalog> Initial = new(HeadphoneCatalogStore.Load);
    private static readonly SemaphoreSlim RefreshLock = new(1, 1);
    private static HeadphoneCatalog? refreshed;

    internal static HeadphoneCatalog Catalog => Volatile.Read(ref refreshed) ?? Initial.Value;
    internal static Task<HeadphoneCatalog> LoadCatalogAsync(CancellationToken cancellation) =>
        Task.Run(() => Catalog, cancellation);

    internal static async Task<HeadphoneCatalog> RefreshCatalogAsync(CancellationToken cancellation)
    {
        await RefreshLock.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            var next = await HeadphoneCatalogStore.RefreshAsync(cancellation).ConfigureAwait(false);
            Volatile.Write(ref refreshed, next);
            return next;
        }
        finally { RefreshLock.Release(); }
    }

    internal static string StepId(int position) => StepPrefix + position;
    internal static int? MatchingPosition(string model, HeadphonePads pads, int? left, int? right) =>
        model == DemoModel && pads == HeadphonePads.Stock && left is >= 1 and <= 4 && left == right ? left : null;

    internal static bool RequiresPhysicalSettings(string id) =>
        id == DemoProductId || ProductPosition(id) is not null;

    private static int? ProductPosition(string id) =>
        id.Length == DemoProductId.Length + "_step_1".Length && id.StartsWith(DemoProductId + "_step_", StringComparison.Ordinal)
            && id[^1] is >= '1' and <= '4' ? id[^1] - '0' : null;

    internal static int? RequiredPosition(string productId, string presetId)
    {
        if (ProductPosition(productId) is int position)
            return position;
        if (productId != DemoProductId || presetId.Length == 0)
            return null;
        return presetId[^1] is >= '1' and <= '4' && presetId.EndsWith("_step_" + presetId[^1], StringComparison.Ordinal)
            ? presetId[^1] - '0' : null;
    }

    internal static bool IsCompatible(string productId, string presetId, HeadphonePads pads, int? left, int? right)
    {
        if (!TryGetProductId(presetId, out var owner) || owner != productId)
            return false;
        if (!RequiresPhysicalSettings(owner))
            return true;
        return RequiredPosition(owner, presetId) is int position && pads == HeadphonePads.Stock &&
               left == position && right == position;
    }

    internal static bool CanTryApproximate(string productId, string presetId, HeadphonePads pads, int? left, int? right)
    {
        if (!TryGetProductId(presetId, out var owner) || owner != productId)
            return false;
        return !RequiresPhysicalSettings(owner) || (pads is HeadphonePads.Unknown or HeadphonePads.Replacement &&
            RequiredPosition(owner, presetId) is int position && left == position && right == position);
    }

    internal static bool TryGetProductId(string presetId, out string productId)
    {
        productId = "";
        int vendor = presetId.IndexOf(':');
        int preset = presetId.IndexOf("::", StringComparison.Ordinal);
        if (vendor < 1 || preset <= vendor + 1 || preset + 2 >= presetId.Length)
            return false;
        productId = presetId[..vendor] + ":" + presetId[vendor..preset];
        return true;
    }

    internal static bool CanUsePreset(HeadphoneProfile profile, CatalogPreset preset)
    {
        string? product = profile.CatalogProductId ?? (profile.Model == DemoModel ? DemoProductId : null);
        return product == preset.ProductId && IsCompatible(product, preset.Id, profile.Pads, profile.LeftSlider, profile.RightSlider);
    }

    private static string? DesiredPreset(HeadphoneProfile profile) =>
        profile.SelectedPresetId ?? (MatchingPosition(profile.Model, profile.Pads, profile.LeftSlider, profile.RightSlider)
            is int position ? StepId(position) : null);

    internal static bool HasMatchingPreset(HeadphoneProfile profile)
    {
        if (profile.Correction is not null || CompatibleMemory(profile) is not null)
            return true;
        if (profile.CatalogProductId is null or DemoProductId && profile.SelectedPresetId is null)
            return MatchingPosition(profile.Model, profile.Pads, profile.LeftSlider, profile.RightSlider) is not null;
        var loaded = Volatile.Read(ref refreshed) ?? (Initial.IsValueCreated ? Initial.Value : null);
        return loaded is not null && FindCandidate(profile, loaded) is not null;
    }

    internal static HeadphoneCorrection? GetMatchingPreset(HeadphoneProfile profile)
    {
        if (CompatibleMemory(profile) is { } stored)
            return stored.Copy();
        if (DesiredPreset(profile) is null)
            return null;
        try { return FindCandidate(profile, Catalog)?.Correction; }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    private static HeadphoneCorrection? CompatibleMemory(HeadphoneProfile profile)
    {
        var stored = profile.RememberedCorrection;
        string? owner = profile.CatalogProductId ?? (profile.Model == DemoModel ? DemoProductId : null);
        return stored is not null && owner is not null && stored.Id == DesiredPreset(profile) &&
            (stored.ApproximateMatch ? CanTryApproximate(owner, stored.Id, profile.Pads, profile.LeftSlider, profile.RightSlider)
                : IsCompatible(owner, stored.Id, profile.Pads, profile.LeftSlider, profile.RightSlider)) ? stored : null;
    }

    private static CatalogPreset? FindCandidate(HeadphoneProfile profile, HeadphoneCatalog catalog)
    {
        if (DesiredPreset(profile) is not string id)
            return null;
        var candidate = catalog.FindProduct(profile.CatalogProductId ?? DemoProductId)?.Presets.FirstOrDefault(p => p.Id == id);
        return candidate is not null && CanUsePreset(profile, candidate) ? candidate : null;
    }

    internal static IReadOnlyDictionary<int, HeadphoneCorrection> OfflinePresets() =>
        Enumerable.Range(1, 4).ToDictionary(position => position, position => HeadphoneCatalogStore.Bundled.FindProduct(DemoProductId)!
            .Presets.Single(p => p.Id == StepId(position)).Correction);
}
