using System.Globalization;
using System.Text;

namespace NexoConverter.Core;

/// <summary>Java-compatible number formatting (Nexo runs on Java 21, where Double.toString is shortest-repr).</summary>
public static class JavaFormat
{
    /// <summary>Java Double.toString: 1.0, 0.5, -0.09999999999999998, 1.0E-4, 1.0E7, NaN, Infinity.</summary>
    public static string Double(double d)
    {
        if (double.IsNaN(d)) return "NaN";
        if (double.IsPositiveInfinity(d)) return "Infinity";
        if (double.IsNegativeInfinity(d)) return "-Infinity";
        if (d == 0) return double.IsNegative(d) ? "-0.0" : "0.0";

        // shortest round-trip digits and decimal exponent: value = 0.d1d2d3... * 10^pointPos
        string r = Math.Abs(d).ToString("R", CultureInfo.InvariantCulture);
        int exp10 = 0;
        int ei = r.IndexOfAny(new[] { 'E', 'e' });
        if (ei >= 0) { exp10 = int.Parse(r[(ei + 1)..], CultureInfo.InvariantCulture); r = r[..ei]; }
        int dot = r.IndexOf('.');
        string intPart = dot >= 0 ? r[..dot] : r;
        string frac = dot >= 0 ? r[(dot + 1)..] : "";
        string digits = (intPart + frac).TrimStart('0');
        int lead = (intPart + frac).Length - digits.Length;             // leading zeros removed
        int pointPos = intPart.Length - lead + exp10;                    // position of decimal point in digits
        digits = digits.TrimEnd('0');
        if (digits.Length == 0) digits = "0";

        var sb = new StringBuilder();
        if (d < 0) sb.Append('-');
        double a = Math.Abs(d);
        if (a >= 1e-3 && a < 1e7)
        {
            if (pointPos <= 0)
            {
                sb.Append("0.").Append('0', -pointPos).Append(digits);
            }
            else if (pointPos >= digits.Length)
            {
                sb.Append(digits).Append('0', pointPos - digits.Length).Append(".0");
            }
            else
            {
                sb.Append(digits, 0, pointPos).Append('.').Append(digits, pointPos, digits.Length - pointPos);
            }
        }
        else
        {
            sb.Append(digits[0]).Append('.');
            sb.Append(digits.Length > 1 ? digits[1..] : "0");
            sb.Append('E').Append((pointPos - 1).ToString(CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    /// <summary>Java Float.toString for a float value.</summary>
    public static string Float(float f) =>
        Double(double.Parse(f.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));
}
