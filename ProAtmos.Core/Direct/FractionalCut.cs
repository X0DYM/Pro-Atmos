namespace ProAtmos.Direct;

internal readonly record struct FractionalCut(double Constant, double Damping, double Quadratic)
{
    internal static FractionalCut From(EqBand band)
    {
        double residual = 1 - band.CutStrengthPercent / 100d;
        double damping = Math.Sqrt(residual * residual / (band.Q * band.Q) + 2 * residual * (1 - residual));
        return band.Type == EqBandType.LowPass ? new(1, damping, residual) : new(residual, damping, 1);
    }

    internal double[] Coefficients(EqBand band, int rate)
    {
        double warped = Math.Tan(Math.PI * band.FrequencyHz / rate);
        double squared = warped * warped;
        double numeratorConstant = Constant * squared;
        double numeratorDamping = Damping * warped;
        double denominatorDamping = warped / band.Q;
        double a0 = squared + denominatorDamping + 1;
        return [
            (numeratorConstant + numeratorDamping + Quadratic) / a0,
            2 * (numeratorConstant - Quadratic) / a0,
            (numeratorConstant - numeratorDamping + Quadratic) / a0,
            2 * (squared - 1) / a0,
            (squared - denominatorDamping + 1) / a0
        ];
    }
}
