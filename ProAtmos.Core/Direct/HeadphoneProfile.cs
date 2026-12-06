using System.Text.Json.Serialization;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Direct;

public enum HeadphoneDriverType { Unknown, Dynamic, PlanarMagnetic, BalancedArmature, Electrostatic, Hybrid, Other }

public enum HeadphonePads { Unknown, Stock, Replacement }

public sealed record HeadphoneCorrection(string Id, string Revision, double PreampDb, EqBand[] Bands,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Author = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Details = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SourceUrl = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? StrengthPercent = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ApproximateMatch = false)
{
    [JsonIgnore]
    public int EffectiveStrengthPercent => StrengthPercent ?? 100;

    [JsonIgnore]
    public double EffectivePreampDb => PreampDb * (EffectiveStrengthPercent / 100d);

    internal HeadphoneCorrection Copy() => this with { Bands = [.. Bands] };

    public EqBand[] GetAppliedBands()
    {
        int strength = EffectiveStrengthPercent;
        if (strength == 0)
            return [];
        return Bands.Where(band => band.IsActive)
            .Select(band => strength == 100 ? band : band.Type is EqBandType.LowPass or EqBandType.HighPass
                ? band with { CutStrengthPercent = strength }
                : band with { GainDb = band.GainDb * (strength / 100d) }).ToArray();
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Id) || Id.Length > 120 ||
            string.IsNullOrWhiteSpace(Revision) || Revision.Length > 100 ||
            !(PreampDb is >= -32 and <= 6) || StrengthPercent is < 0 or > 100 ||
            Bands is not { Length: > 0 and <= DirectEffectSettings.MaximumBands })
            throw new ArgumentException(Text("Model.InvalidPreset"));
        if (Author is { Length: > 512 } || Details is { Length: > 512 } || Author?.Any(char.IsControl) == true ||
            Details?.Any(char.IsControl) == true || (SourceUrl is not null &&
            (SourceUrl.Length > 2048 || !Uri.TryCreate(SourceUrl, UriKind.Absolute, out var uri) ||
             uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length != 0)))
            throw new ArgumentException(Text("Model.InvalidSource"));
        foreach (var band in Bands)
        {
            if (band is null || band.Channel != EqChannel.All)
                throw new ArgumentException(Text("Model.CommonBands"));
            band.Validate();
        }
    }
}

public sealed record HeadphoneProfile(string Model, double? ImpedanceOhms, double? DriverDiameterMm,
    HeadphoneDriverType DriverType, HeadphonePads Pads, int? LeftSlider, int? RightSlider,
    HeadphoneCorrection? Correction,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CatalogProductId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SelectedPresetId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] HeadphoneCorrection? RememberedCorrection = null)
{
    internal HeadphoneProfile WithoutCorrection() => this with
    {
        SelectedPresetId = Correction?.Id ?? SelectedPresetId,
        RememberedCorrection = Correction ?? RememberedCorrection,
        Correction = null
    };

    internal HeadphoneProfile WithCorrection(HeadphoneCorrection correction) =>
        this with { SelectedPresetId = correction.Id, Correction = correction, RememberedCorrection = null };

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Model) || Model.Length > 120 || Model.Any(char.IsControl))
            throw new ArgumentException(Text("Model.NameRequired"));
        if (ImpedanceOhms.HasValue && !(ImpedanceOhms.Value > 0 && double.IsFinite(ImpedanceOhms.Value)))
            throw new ArgumentException(Text("Model.Impedance"));
        if (DriverDiameterMm.HasValue && !(DriverDiameterMm.Value > 0 && double.IsFinite(DriverDiameterMm.Value)))
            throw new ArgumentException(Text("Model.Diameter"));
        if (!Enum.IsDefined(DriverType) || !Enum.IsDefined(Pads) ||
            LeftSlider is < 1 or > 4 || RightSlider is < 1 or > 4)
            throw new ArgumentException(Text("Model.DriverFit"));
        if (CatalogProductId is { } product && (string.IsNullOrWhiteSpace(product) || product.Length > 120 || product.Any(char.IsControl)))
            throw new ArgumentException(Text("Model.InvalidId"));
        if (Correction is not null && RememberedCorrection is not null)
            throw new ArgumentException(Text("Model.DuplicateCorrection"));
        var stored = Correction ?? RememberedCorrection;
        stored?.Validate();
        string? selected = SelectedPresetId ?? stored?.Id;
        if (selected is null)
            return;
        string? owner = CatalogProductId ?? (Model == HeadphonePresets.DemoModel ? HeadphonePresets.DemoProductId : null);
        if (owner is null || selected.Length > 120 || selected.Any(char.IsControl) ||
            (stored is not null && selected != stored.Id) ||
            !(stored?.ApproximateMatch == true
                ? HeadphonePresets.CanTryApproximate(owner, selected, Pads, LeftSlider, RightSlider)
                : HeadphonePresets.IsCompatible(owner, selected, Pads, LeftSlider, RightSlider)))
            throw new ArgumentException(Text("Model.PresetMismatch"));
    }
}
