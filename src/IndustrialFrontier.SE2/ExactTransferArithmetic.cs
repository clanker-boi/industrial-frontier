using System.Numerics;

namespace IndustrialFrontier.SE2;

// A reverse decimal division is not an exactness proof: multiplication and division can both
// round to the same value. Compare integer coefficients at explicit scales instead.
// Decimal layout: https://learn.microsoft.com/dotnet/api/system.decimal.getbits
internal static class ExactTransferArithmetic
{
    private static (BigInteger Coefficient, int Scale) Parts(decimal value)
    {
        var bits = decimal.GetBits(value);
        var coefficient = (BigInteger)(uint)bits[0] | ((BigInteger)(uint)bits[1] << 32) | ((BigInteger)(uint)bits[2] << 64);
        if ((bits[3] & int.MinValue) != 0) coefficient = -coefficient;
        return (coefficient, (bits[3] >> 16) & 0xff);
    }
    internal static bool Product(decimal left, decimal right, decimal result)
    {
        var a = Parts(left); var b = Parts(right); var r = Parts(result);
        return a.Coefficient * b.Coefficient * BigInteger.Pow(10, r.Scale) ==
            r.Coefficient * BigInteger.Pow(10, a.Scale + b.Scale);
    }
    internal static bool Sum(decimal left, decimal right, decimal result)
    {
        var a = Parts(left); var b = Parts(right); var r = Parts(result);
        var scale = Math.Max(Math.Max(a.Scale, b.Scale), r.Scale);
        return a.Coefficient * BigInteger.Pow(10, scale - a.Scale) + b.Coefficient * BigInteger.Pow(10, scale - b.Scale) ==
            r.Coefficient * BigInteger.Pow(10, scale - r.Scale);
    }
}
