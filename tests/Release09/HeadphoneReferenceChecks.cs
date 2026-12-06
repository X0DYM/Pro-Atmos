using ProAtmos.Desktop;
using ProAtmos.Direct;

internal static class HeadphoneReferenceChecks
{
    internal static void Run()
    {
        var presets = HeadphonePresets.OfflinePresets();
        foreach (var (position, preset) in presets)
        {
            var points = HeadphoneReference.Find(preset.Id, preset.Bands);
            if (points is not { Length: 695 } || points[0].Hz != 20 ||
                points.Zip(points.Skip(1)).Any(pair => pair.First.Hz >= pair.Second.Hz))
                throw new InvalidOperationException($"Missing or unordered InnerFidelity points for position {position}.");

            var changed = preset.Bands.ToArray();
            changed[0] = changed[0] with { Q = changed[0].Q + 0.1 };
            if (HeadphoneReference.Find(preset.Id, changed) is not null)
                throw new InvalidOperationException("The graph must omit the measurement when filter definitions differ.");
        }

        var step4 = presets[4];
        var points4 = HeadphoneReference.Find(step4.Id, step4.Bands)!;
        var point = points4.Single(point => point.Hz == 149.26);
        if (point.MeasuredDb != 3.99 || point.TargetDb != -1.96)
            throw new InvalidOperationException("The published response and target must preserve their signs.");

        var response = new EqResponse(step4.Bands, 96000);
        var evaluation = points4.Where(point => point.Hz <= 8000).ToArray();
        double error(double multiplier) => Math.Sqrt(evaluation.Average(point =>
            Math.Pow(point.MeasuredDb + multiplier * response.GainAt(point.Hz, EqChannel.All) - point.TargetDb, 2)));
        if (error(1) >= 1.0 || error(0) <= 3.5 || error(-1) <= 6.5)
            throw new InvalidOperationException("The measured reference must match the correction with its original sign.");
    }
}
