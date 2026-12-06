using ProAtmos.Direct;

internal static class ResponseChecks
{
    public static void Run()
    {
        var fixtures = new (EqBand Band, int Rate, double Hz, double ExpectedDb)[]
        {
            (new(EqBandType.Peak, 950, 8, 2), 48000, 1050, 6.7903925438),
            (new(EqBandType.LowShelf, 325, 10, 1.7), 48000, 525, -3.1084070003),
            (new(EqBandType.HighShelf, 8100, -6, 1.7), 44100, 6000, 2.1356780992),
            (new(EqBandType.HighPass, 710, 0, 3.8), 48000, 740, 11.5445884247),
            (new(EqBandType.LowPass, 17000, 0, 4.4), 44100, 16700, 12.2427301359)
        };
        foreach (var (band, rate, hz, expected) in fixtures)
            Near(EqResponse.GainAt([band], rate, hz, EqChannel.All), expected);

        EqBand[] separated = [
            new(EqBandType.Peak, 125, 6, 0.7),
            new(EqBandType.Peak, 1000, 6, 1),
            new(EqBandType.Peak, 6000, 6, 0.7)];
        var reserve = EqResponse.HeadroomDb(separated, 96000);
        if (reserve < 6.5592 || reserve > 6.580)
            throw new Exception($"Three separate +6 dB peaks require about 6.56 dB of headroom, got {reserve}.");
        Near(EqResponse.FallbackHeadroomDb(separated), 18);

        var low = new EqBand(EqBandType.Peak, 125, 6, 0.7);
        Near(EqResponse.HeadroomDb([low, low with { GainDb = -6 }], 48000), 0);
        Near(EqResponse.HeadroomDb([low with { Enabled = false }, low with { FrequencyHz = 4000 }], 8000), 0);
        Near(EqResponse.FallbackHeadroomDb([low with { GainDb = 0 }]), 0);

        EqBand[] channels = [low, low with { Channel = EqChannel.Left }, low with { GainDb = -6, Channel = EqChannel.Lfe }];
        Near(EqResponse.GainAt(channels, 48000, 125, EqChannel.Lfe), 0);
        Near(EqResponse.GainAt(channels, 48000, 125, EqChannel.Left), 12);
        Near(EqResponse.GainAt(channels, 48000, 125, EqChannel.Right), 6);
        Near(EqResponse.HeadroomDb(channels, 48000), 12);
        Near(EqResponse.FallbackHeadroomDb(channels), 12);

        EqBand[] narrow = [new(EqBandType.HighPass, 633.7, 0, 23), new(EqBandType.LowShelf, 625.2, 8, 12),
            new(EqBandType.Peak, 661, -4, 17), new(EqBandType.HighShelf, 600, -6, 14)];
        var response = new EqResponse(narrow, 44100);
        double sampledPeak = 0;
        for (int i = 0; i <= 9000; i++)
            sampledPeak = Math.Max(sampledPeak, response.GainAt(400 + i * 0.08, EqChannel.All));
        double upper = response.HeadroomDb();
        if (upper < sampledPeak - 1e-8 || upper > sampledPeak + 0.025 || upper > EqResponse.FallbackHeadroomDb(narrow))
            throw new Exception($"The cascade bounds {sampledPeak:F5} and {upper:F5} dB disagree.");
    }

    private static void Near(double actual, double expected)
    {
        if (!double.IsFinite(actual) || Math.Abs(actual - expected) > 0.00001)
            throw new Exception($"Expected {expected:F8} dB, got {actual:F8} dB.");
    }
}
