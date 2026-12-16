using System.Numerics;

namespace Approval.Analysis;

internal static class DecimalDomain
{
    private static readonly BigInteger MaxCoefficient = (BigInteger.One << 96) - 1;

    public static decimal? Next(decimal value)
    {
        var bits = decimal.GetBits(value);
        var numerator = unchecked(((BigInteger)(uint)bits[2] << 64) | ((BigInteger)(uint)bits[1] << 32) | (uint)bits[0]);
        if (bits[3] < 0) numerator = -numerator;
        var denominator = BigInteger.Pow(10, (bits[3] >> 16) & 0xff);

        // Every decimal belongs to one of these 29 grids. The least strict successor
        // across the grids is the next decimal, even where the 96-bit limit changes scale.
        decimal? best = null;
        for (byte scale = 0; scale <= 28; scale++, numerator *= 10)
        {
            // floor(value * 10^scale) + 1. DivRem already rounds a negative fraction up.
            var coefficient = BigInteger.DivRem(numerator, denominator, out var remainder);
            if (remainder.Sign >= 0) coefficient++;
            if (coefficient > MaxCoefficient) break;
            coefficient = BigInteger.Max(coefficient, -MaxCoefficient);

            var magnitude = BigInteger.Abs(coefficient);
            var candidate = new decimal(LowWord(magnitude), LowWord(magnitude >> 32), LowWord(magnitude >> 64),
                coefficient.Sign < 0, scale);
            if (best is null || candidate < best.Value) best = candidate;
        }
        return best;
    }

    private static int LowWord(BigInteger value) => unchecked((int)(uint)(value & uint.MaxValue));
}
