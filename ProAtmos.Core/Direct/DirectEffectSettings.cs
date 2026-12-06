using System.Text.Json.Serialization;
using static ProAtmos.Localization.UiLanguage;

namespace ProAtmos.Direct;

public sealed record DirectEffectSettings(
    bool Spatial = true,
    double GainDb = 0,
    double BassDb = 0,
    double MidDb = 0,
    double TrebleDb = 0,
    bool Crossfeed = false,
    EqBand[]? Bands = null,
    int DepthPercent = 50,
    bool UseLegacyHeadroom = true,
    HeadphoneCorrection? HeadphoneCorrection = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] RoomStyle RoomStyle = RoomStyle.Natural,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] EqBand[]? QuickBands = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool UsePostProcessingGain = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] double HeadphoneBassDb = 0)
{
    public const double MinimumDb = -12;
    public const double MaximumDb = 12;
    public const int MaximumBands = 32;
    public const double MaximumHeadphoneBassDb = 6;

    public EqBand[] GetHeadphoneBands()
    {
        var correction = HeadphoneCorrection?.GetAppliedBands() ?? [];
        return HeadphoneBassDb == 0 ? correction :
            [.. correction, new(EqBandType.LowShelf, 80, HeadphoneBassDb, 0.7071067811865476)];
    }

    [JsonIgnore]
    public bool HasHeadphoneTuning => HeadphoneCorrection is { EffectiveStrengthPercent: > 0 } || HeadphoneBassDb != 0;

    public EqBand[] GetQuickBands() => QuickBands ??
    [
        new(EqBandType.Peak, 125, BassDb, 0.7),
        new(EqBandType.Peak, 1000, MidDb, 1),
        new(EqBandType.Peak, 6000, TrebleDb, 0.7)
    ];

    public EqBand[] GetBands() => [.. GetQuickBands(), .. Bands ?? []];

    internal void Validate()
    {
        if (Spatial && Crossfeed)
            throw new ArgumentException(Text("Effects.RoomCrossfeed"));
        if (!IsValidGain(GainDb) || !IsValidGain(BassDb) ||
            !IsValidGain(MidDb) || !IsValidGain(TrebleDb))
            throw new ArgumentOutOfRangeException(nameof(GainDb), Text("Effects.GainRange"));
        if (!(HeadphoneBassDb is >= -MaximumHeadphoneBassDb and <= MaximumHeadphoneBassDb))
            throw new ArgumentOutOfRangeException(nameof(HeadphoneBassDb), Text("Effects.BassRange"));
        if (DepthPercent is < 0 or > 100)
            throw new ArgumentOutOfRangeException(nameof(DepthPercent), Text("Effects.DepthRange"));
        if (!Enum.IsDefined(RoomStyle))
            throw new ArgumentOutOfRangeException(nameof(RoomStyle), Text("Effects.RoomUnknown"));
        if (QuickBands is { } quick)
        {
            if (quick.Length != 3 || quick.Any(band => band is null || band.Channel != EqChannel.All))
                throw new ArgumentException(Text("Effects.QuickBands"));
            foreach (var band in quick)
                band.Validate();
        }
        HeadphoneCorrection?.Validate();
        if (Bands is null)
            return;
        if (Bands.Any(band => band is null))
            throw new ArgumentException(Text("Effects.EmptyBand"));
        foreach (var band in Bands)
            band.Validate();
        if (Bands.GroupBy(band => band.Channel).Any(group => group.Count() > MaximumBands))
            throw new ArgumentException(Text("Effects.MaxBands", MaximumBands));
    }

    private static bool IsValidGain(double value) => value is >= MinimumDb and <= MaximumDb;
}

public enum EqBandType { Peak, LowShelf, HighShelf, HighPass, LowPass }

public enum EqChannel
{
    All = 0, Left = 1, Right = 2, Center = 4, Lfe = 8, BackLeft = 16, BackRight = 32,
    FrontLeftOfCenter = 64, FrontRightOfCenter = 128, BackCenter = 256, SideLeft = 512,
    SideRight = 1024, TopCenter = 2048, TopFrontLeft = 4096, TopFrontCenter = 8192,
    TopFrontRight = 16384, TopBackLeft = 32768, TopBackCenter = 65536, TopBackRight = 131072
}

public sealed record EqBand(EqBandType Type, double FrequencyHz, double GainDb, double Q,
    EqChannel Channel = EqChannel.All, bool Enabled = true)
{
    [JsonIgnore]
    internal int CutStrengthPercent { get; init; } = 100;

    public void Validate()
    {
        if (!Enum.IsDefined(Type) || !Enum.IsDefined(Channel))
            throw new ArgumentException(Text("Effects.UnknownFilter"));
        if (!(FrequencyHz is >= 1 and <= 384000) || !(Q is >= 0.1 and <= 30) ||
            !(GainDb is >= -24 and <= 24))
            throw new ArgumentException(Text("Effects.BandRange"));
        if ((Type is EqBandType.HighPass or EqBandType.LowPass) && GainDb != 0)
            throw new ArgumentException(Text("Effects.CutGain"));
    }

    internal bool IsActive => Enabled && (GainDb != 0 || Type is EqBandType.HighPass or EqBandType.LowPass);
}
