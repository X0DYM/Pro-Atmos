using ProAtmos.Core;
using ProAtmos.Direct;

internal static class EffectPlanChecks
{
    internal static void Run()
    {
        const int rate = 48000;
        var correction = new HeadphoneCorrection("test", "1", -2,
            [new(EqBandType.Peak, 1200, 5, 1)]);
        var settings = new DirectEffectSettings(Spatial: true, GainDb: 3, HeadphoneCorrection: correction,
            Bands: [new(EqBandType.Peak, 300, -6, 2, EqChannel.Right),
                new(EqBandType.Peak, 25000, -4, 1), new(EqBandType.Peak, 800, -4, 1, EqChannel.Center)],
            UsePostProcessingGain: true, RoomStyle: RoomStyle.Wide);
        var active = EffectPlan.Create(settings, rate, 2, 3);
        var comparison = EffectPlan.Create(settings, rate, 2, 3, ComparisonMode.WithoutHeadphones);
        var roomComparison = EffectPlan.Create(settings, rate, 2, 3, ComparisonMode.WithoutRoom);
        if (active.InputBands is not [{ Channel: EqChannel.Right }] || active.OutputBands.Length != 1 ||
            active.OutputGainDb != 3 || active.Room is null || active.Crossfeed ||
            comparison.OutputBands.Length != 0 || comparison.InputGainDb == active.InputGainDb ||
            roomComparison.Room is not null || roomComparison.OutputBands.Length != 1 ||
            !active.InputBands.SequenceEqual(roomComparison.InputBands))
            throw new InvalidDataException("Порядок обработки, каналы, запас или сравнение профиля изменились.");

        var legacy = EffectPlan.Create(new(Spatial: false, GainDb: -1, BassDb: 3, MidDb: 2), rate, 2, 3);
        if (legacy.InputGainDb != -6 || legacy.OutputGainDb != 0 || legacy.InputBands.Length != 2)
            throw new InvalidDataException("Нарушена совместимость сохранённого профиля.");
        var crossfeed = EffectPlan.Create(settings with { Spatial = false, Crossfeed = true }, rate, 2, 3);
        if (!crossfeed.Crossfeed || crossfeed.Room is not null)
            throw new InvalidDataException("Crossfeed и виртуальная комната должны обрабатываться независимо.");
        var studio = new DirectEffectSettings(Spatial: false, UsePostProcessingGain: true,
            UseLegacyHeadroom: false, HeadphoneBassDb: 2,
            HeadphoneCorrection: HeadphonePresets.OfflinePresets()[4] with { StrengthPercent = 10 });
        foreach (var sampleRate in new[] { 44100, 48000, 96000 })
        {
            double Input(ComparisonMode mode) => EffectPlan.Create(studio, sampleRate, 2, 3, mode).InputGainDb;
            if (Input(ComparisonMode.HeadphoneCandidate) != Input(ComparisonMode.None) ||
                Input(ComparisonMode.WithoutHeadphoneCandidate) != Input(ComparisonMode.WithoutHeadphones))
                throw new InvalidDataException($"Предпросмотр повторно изменил уровень сохранённого профиля при {sampleRate} Гц.");
        }
        var surround = EffectPlan.Create(settings with { Spatial = false }, rate, 6, 63);
        if (surround.InputBands is not [{ Channel: EqChannel.Right }, { Channel: EqChannel.Center }] ||
            surround.OutputBands.Length != 0)
            throw new InvalidDataException("Канальный эквалайзер не должен применять стереокоррекцию к колонкам.");
    }
}
