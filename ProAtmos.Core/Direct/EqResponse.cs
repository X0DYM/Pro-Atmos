namespace ProAtmos.Direct;

public sealed class EqResponse
{
    private const double HeadroomToleranceDb = 0.02;
    private readonly int sampleRate;
    private readonly Section[] sections;

    public EqResponse(IReadOnlyList<EqBand> bands, int sampleRate)
    {
        ArgumentNullException.ThrowIfNull(bands);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(sampleRate);
        this.sampleRate = sampleRate;
        foreach (var band in bands)
            band.Validate();
        sections = bands.Where(b => b.IsActive && b.FrequencyHz < sampleRate * 0.5)
            .Select(b => new Section(b, WarpedFrequency(b.FrequencyHz, sampleRate))).ToArray();
    }

    public static double GainAt(IReadOnlyList<EqBand> bands, int sampleRate, double frequencyHz, EqChannel channel) =>
        new EqResponse(bands, sampleRate).GainAt(frequencyHz, channel);

    public double GainAt(double frequencyHz, EqChannel channel)
    {
        if (!(frequencyHz >= 0 && frequencyHz <= sampleRate * 0.5))
            throw new ArgumentOutOfRangeException(nameof(frequencyHz));
        double warped = WarpedFrequency(frequencyHz, sampleRate);
        double gain = 0;
        foreach (var section in sections)
            if (section.Band.Channel == EqChannel.All || section.Band.Channel == channel)
                gain += section.Gain(warped);
        return gain;
    }

    private static double WarpedFrequency(double hz, int rate) => hz == rate * 0.5
        ? double.PositiveInfinity : Math.Tan(Math.PI * (hz / rate));

    public static double HeadroomDb(IReadOnlyList<EqBand> bands, int sampleRate) =>
        new EqResponse(bands, sampleRate).HeadroomDb();

    public static double FallbackHeadroomDb(IReadOnlyList<EqBand> bands)
    {
        const int referenceRate = 1_536_000;
        var response = new EqResponse(bands, referenceRate);
        var channelPeaks = new Dictionary<EqChannel, double>();
        double common = 0;
        foreach (var section in response.sections)
        {
            double peak = new PeakSearch([section], referenceRate).UpperBound();
            if (section.Band.Channel == EqChannel.All)
                common += peak;
            else
                channelPeaks[section.Band.Channel] = channelPeaks.GetValueOrDefault(section.Band.Channel) + peak;
        }
        return common + channelPeaks.Values.DefaultIfEmpty().Max();
    }

    public double HeadroomDb()
    {
        double headroom = 0;
        foreach (var channel in sections.Select(s => s.Band.Channel).Append(EqChannel.All).Distinct())
        {
            var path = new List<Section>();
            foreach (var section in sections)
            {
                var b = section.Band;
                if (b.Channel != EqChannel.All && b.Channel != channel)
                    continue;
                int inverse = b.Type is EqBandType.LowPass or EqBandType.HighPass ? -1 :
                    path.FindIndex(s => s.Band.Type == b.Type && s.Band.FrequencyHz == b.FrequencyHz &&
                        s.Band.Q == b.Q && s.Band.GainDb == -b.GainDb);
                if (inverse >= 0)
                    path.RemoveAt(inverse);
                else
                    path.Add(section);
            }
            if (path.Count != 0)
                headroom = Math.Max(headroom, new PeakSearch(path.ToArray(), sampleRate).UpperBound());
        }
        return headroom;
    }

    private sealed class Section(EqBand band, double cutoff)
    {
        public EqBand Band { get; } = band;
        private readonly double amplitude = Math.Pow(10, band.GainDb / 40);
        private readonly double inverseQ2 = 1 / (band.Q * band.Q);

        public double Gain(double warped)
        {
            double constant = 1, squaredFrequency = 1;
            if (warped < cutoff)
                squaredFrequency = Square(warped / cutoff);
            else
                constant = Square(cutoff / warped);
            double damping = squaredFrequency * constant * inverseQ2;
            double distance = Square(constant - squaredFrequency);
            double power;
            switch (Band.Type)
            {
                case EqBandType.Peak:
                    power = (distance + damping * Square(amplitude)) / (distance + damping / Square(amplitude));
                    break;
                case EqBandType.LowShelf:
                case EqBandType.HighShelf:
                    double low = Square(amplitude * constant - squaredFrequency) + amplitude * damping;
                    double high = Square(constant - amplitude * squaredFrequency) + amplitude * damping;
                    power = Square(amplitude) * (Band.Type == EqBandType.LowShelf ? low / high : high / low);
                    break;
                case EqBandType.LowPass:
                    power = Square(constant) / (distance + damping);
                    break;
                case EqBandType.HighPass:
                    power = Square(squaredFrequency) / (distance + damping);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(Band.Type));
            }
            if (Band.CutStrengthPercent < 100)
            {
                double residual = 1 - Band.CutStrengthPercent / 100d;
                double residualPower = residual * residual;
                power = residualPower + (1 - residualPower) * power;
            }
            return 10 * Math.Log10(power);
        }

        public void AddTurningPoints(SortedSet<double> frequencies, int rate)
        {
            void Add(double squaredRatio) =>
                frequencies.Add(Math.Min(rate * 0.5, rate * (Math.Atan(cutoff * Math.Sqrt(squaredRatio)) / Math.PI)));
            if (Band.Type == EqBandType.Peak)
            {
                frequencies.Add(Band.FrequencyHz);
                return;
            }
            double resonance = 1 - inverseQ2 / 2;
            if (resonance <= 0)
                return;
            if (Band.Type is EqBandType.HighPass or EqBandType.LowPass)
            {
                Add(Band.Type == EqBandType.LowPass ? resonance : 1 / resonance);
                return;
            }
            double sum = 1 + Square(amplitude);
            double slope = 2 * amplitude * resonance;
            double lower = slope / (sum + Math.Sqrt(Math.Max(0, (sum - slope) * (sum + slope))));
            Add(lower);
            Add(1 / lower);
        }

        private static double Square(double value) => value * value;
    }

    private sealed class PeakSearch(Section[] path, int rate)
    {
        private double observed;
        private readonly List<double[]> midpointGains = [];

        public double UpperBound()
        {
            var edges = new SortedSet<double> { 0, rate * 0.5 };
            foreach (var section in path)
                section.AddTurningPoints(edges, rate);
            var left = new double[path.Length];
            var right = new double[path.Length];
            double previous = 0, upper = 0;
            Evaluate(0, left);
            foreach (var edge in edges)
            {
                if (edge <= previous)
                    continue;
                Evaluate(edge, right);
                upper = Math.Max(upper, Refine(previous, edge, left, right, 0));
                (left, right) = (right, left);
                previous = edge;
            }
            return upper;
        }

        private void Evaluate(double frequency, double[] gains)
        {
            double warped = WarpedFrequency(frequency, rate);
            double total = 0;
            for (int i = 0; i < path.Length; i++)
                total += gains[i] = path[i].Gain(warped);
            observed = Math.Max(observed, total);
        }

        private double Refine(double lo, double hi, double[] left, double[] right, int depth)
        {
            double upper = 0;
            for (int i = 0; i < path.Length; i++)
                upper += Math.Max(left[i], right[i]);
            double mid = (hi + lo) / 2;
            if (upper <= observed + HeadroomToleranceDb || mid <= lo || mid >= hi)
                return upper;
            if (depth == midpointGains.Count)
                midpointGains.Add(new double[path.Length]);
            var center = midpointGains[depth];
            Evaluate(mid, center);
            return Math.Max(Refine(lo, mid, left, center, depth + 1),
                Refine(mid, hi, center, right, depth + 1));
        }
    }
}
