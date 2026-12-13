using ProAtmos.Direct;

namespace ProAtmos.Core;

public sealed record OutputDevice(string Id, string Name, int SampleRate, int Channels, int ChannelMask,
    bool IsDefault = false, bool IsAvailable = true, string? Detail = null, Guid? PersistentGuid = null);

public enum EffectConnection { Unknown, Disconnected, Disabled, Configured, Pending, Invalid }

public sealed record EffectStatus(bool Available, DirectEffectSettings? Applied, string Detail)
{
    public EffectConnection Connection { get; init; }
}

public enum ComparisonMode { None, WithoutHeadphones, WithoutRoom, HeadphoneCandidate, WithoutHeadphoneCandidate, WithoutCrossfeed }

public interface IAudioComparison
{
    Task CompareAsync(string outputId, ComparisonMode mode, CancellationToken cancellation = default);
}

public interface IAudioHeadphonePreview
{
    Task CompareHeadphoneCandidateAsync(string outputId, DirectEffectSettings candidate, bool bypass,
        CancellationToken cancellation = default);
}

internal sealed record HeadphoneAudition(HeadphoneCorrection? Correction, double BassDb, bool Bypass)
{
    internal ComparisonMode Mode => Bypass ? ComparisonMode.WithoutHeadphoneCandidate : ComparisonMode.HeadphoneCandidate;

    internal DirectEffectSettings Overlay(DirectEffectSettings applied) =>
        applied with { HeadphoneCorrection = Correction, HeadphoneBassDb = BassDb };
}

public interface IAudioPlatform : IDisposable
{
    event Action? OutputsChanged;
    Task<IReadOnlyList<OutputDevice>> GetOutputsAsync(CancellationToken cancellation = default);
    Task<EffectStatus> GetStatusAsync(string outputId, CancellationToken cancellation = default);
    Task ApplyAsync(string outputId, DirectEffectSettings? settings, CancellationToken cancellation = default);
}
