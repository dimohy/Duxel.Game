using System.Numerics;

namespace Duxel.Game;

/// <summary>Bodies for .NET functions that shaders do not offer, or not exactly enough. The polynomials are those of the Cephes
/// library. A name is made of the .NET type and the function.</summary>
internal static class KernelMath
{
    private const float HalfPi = MathF.PI / 2, QuarterPi = MathF.PI / 4;

    internal static float MathF_CopySign(float x, float y) =>
        BitConverter.UInt32BitsToSingle(BitConverter.SingleToUInt32Bits(x) & 0x7FFFFFFF | BitConverter.SingleToUInt32Bits(y) & 0x80000000);

    internal static double Math_CopySign(double x, double y) =>
        BitConverter.UInt64BitsToDouble(BitConverter.DoubleToUInt64Bits(x) & long.MaxValue | BitConverter.DoubleToUInt64Bits(y) & 1ul << 63);

    /// <summary>The rest of a division, as the operator in C# gives it. Shaders only have an estimate.</summary>
    internal static double Remainder(double x, double y)
    {
        const double large = 1L << 51;
        double a = Math.Abs(x), b = Math.Abs(y);
        if (!(b > 0 && a < double.PositiveInfinity)) return double.NaN;
        if (a < b || b == double.PositiveInfinity) return x;
        double step = b;
        while (a / step > large) step *= large / 2;
        while (true)
        {
            // The product has few enough digits to be taken away without loss.
            a = Math.FusedMultiplyAdd(-Math.Truncate(a / step), step, a);
            if (a < 0) a += step;
            else if (a >= step) a -= step;
            if (step == b) return Math.CopySign(a, x);
            step /= large / 2;
        }
    }

    /// <inheritdoc cref="Remainder(double, double)"/>
    internal static float Remainder(float x, float y)
    {
        const float large = 4194304;
        float a = MathF.Abs(x), b = MathF.Abs(y);
        if (!(b > 0 && a < float.PositiveInfinity)) return float.NaN;
        if (a < b || b == float.PositiveInfinity) return x;
        float step = b;
        while (a / step > large) step *= large / 2;
        while (true)
        {
            // The product has few enough digits to be taken away without loss.
            a = MathF.FusedMultiplyAdd(-MathF.Truncate(a / step), step, a);
            if (a < 0) a += step;
            else if (a >= step) a -= step;
            if (step == b) return MathF.CopySign(a, x);
            step /= large / 2;
        }
    }

    internal static (float Sin, float Cos) MathF_SinCos(float x)
    {
        float r;
        int quarter;
        if (MathF.Abs(x) is >= 262144 and < float.PositiveInfinity)
        {
            // Only whole numbers hold enough digits so far from zero. These are the ones of 2/pi that decide the angle.
            uint bits = BitConverter.SingleToUInt32Bits(x);
            int at = (int)(bits >> 23 & 255) - 144;
            ulong first = at < 64 ? 0x00A2F9836E4E4415ul : 0x29FC2757D1F534DDul, second = at < 64 ? 0x29FC2757D1F534DDul : 0xC0DB6295993C4390ul;
            ulong turns = (bits & 0x7FFFFF | 0x800000) * (first << (at & 63) | second >> 1 >> 63 - (at & 63));
            quarter = (int)(turns + (1ul << 61) >> 62);
            r = (long)(turns << 2) * (HalfPi / 18446744073709551616f);
            if (x < 0) (quarter, r) = (-quarter, -r);
        }
        else
        {
            // Take whole quarter turns away in steps so that nothing is lost. The first three make up HalfPi. Their few digits keep
            // the products exact on adapters that round twice.
            float turns = MathF.Floor(x * (2 / MathF.PI) + .5f);
            r = MathF.FusedMultiplyAdd(-turns, 1.5625f, x);
            r = MathF.FusedMultiplyAdd(-turns, 17f / 2048, r);
            r = MathF.FusedMultiplyAdd(turns, 37f / 8388608, r);
            r = MathF.FusedMultiplyAdd(turns, 4.371138828673793e-8f, r);
            r = MathF.FusedMultiplyAdd(turns, 1.7151245100058819e-15f, r);
            quarter = (int)turns;
        }
        float s = r * r;
        float sin = r + r * s * (-1.6666654611e-1f + s * (8.3321608736e-3f - s * 1.9515295891e-4f));
        float cos = 1 - .5f * s + s * s * (4.166664568298827e-2f + s * (-1.388731625493765e-3f + s * 2.443315711809948e-5f));
        float a = (quarter & 1) == 0 ? sin : cos, b = (quarter & 1) == 0 ? cos : sin;
        return ((quarter & 2) == 0 ? a : -a, (quarter + 1 & 2) == 0 ? b : -b);
    }

    internal static float MathF_Sin(float x) => MathF.SinCos(x).Sin;
    internal static float MathF_Cos(float x) => MathF.SinCos(x).Cos;

    internal static float MathF_Tan(float x)
    {
        var (sin, cos) = MathF.SinCos(x);
        return sin / cos;
    }

    internal static float MathF_Atan(float x)
    {
        float a = MathF.Abs(x), y = 0;
        if (a > 2.414213562373095f) (a, y) = (-1 / a, HalfPi);
        else if (a > .4142135623730950f) (a, y) = ((a - 1) / (a + 1), QuarterPi);
        float z = a * a;
        y += (((8.05374449538e-2f * z - 1.38776856032e-1f) * z + 1.99777106478e-1f) * z - 3.33329491539e-1f) * z * a + a;
        return MathF.CopySign(y, x);
    }

    internal static float MathF_Atan2(float y, float x)
    {
        float a = MathF.Abs(x), b = MathF.Abs(y), high = MathF.Max(a, b);
        float angle = high == 0 ? 0 : MathF.Atan(MathF.Min(a, b) / high);
        if (b > a) angle = HalfPi - angle;
        if (BitConverter.SingleToInt32Bits(x) < 0) angle = MathF.PI - angle;
        return MathF.CopySign(angle, y);
    }

    internal static float MathF_Asin(float x)
    {
        float a = MathF.Abs(x);
        bool far = a > .5f;
        float z = far ? .5f * (1 - a) : a * a, s = far ? MathF.Sqrt(z) : a;
        float p = ((((4.2163199048e-2f * z + 2.4181311049e-2f) * z + 4.5470025998e-2f) * z + 7.4953002686e-2f) * z + 1.6666752422e-1f) * z * s + s;
        return MathF.CopySign(far ? HalfPi - 2 * p : p, x);
    }

    internal static float MathF_Acos(float x) =>
        x < -.5f ? MathF.PI - 2 * MathF.Asin(MathF.Sqrt(.5f * (1 + x))) : x > .5f ? 2 * MathF.Asin(MathF.Sqrt(.5f * (1 - x))) : HalfPi - MathF.Asin(x);

    internal static float MathF_Pow(float x, float y)
    {
        if (y == 0 || x == 1) return 1;
        float size = MathF.Abs(x), power = size == 0 ? y > 0 ? 0 : float.PositiveInfinity : KernelMath.Exp2(y * MathF.Log2(size));
        if (x >= 0) return power;
        float half = y * .5f;
        if (MathF.Floor(y) != y) return float.NaN;
        return MathF.Floor(half) == half ? power : -power;
    }

    /// <summary>Shaders have a function for it.</summary>
    internal static float Exp2(float x) => MathF.Exp(x * .69314718f);

    internal static float MathF_Exp2(float x) => KernelMath.Exp2(x);
    internal static float MathF_Log10(float x) => MathF.Log2(x) * .30103f;
    internal static float MathF_Log(float x, float b) =>
        b == 1 || x != 1 && (b == 0 || b == float.PositiveInfinity) ? float.NaN : MathF.Log2(x) / MathF.Log2(b);

    internal static float MathF_Cbrt(float x)
    {
        float a = MathF.Abs(x);
        if (a == 0 || a == float.PositiveInfinity) return x;
        float root = KernelMath.Exp2(MathF.Log2(a) / 3);
        root -= (root - a / (root * root)) / 3;
        return MathF.CopySign(root, x);
    }

    internal static float MathF_Sinh(float x)
    {
        float a = MathF.Abs(x);
        if (a < 1)
        {
            float z = x * x;
            return ((2.03721912945e-4f * z + 8.33028376239e-3f) * z + 1.66667160211e-1f) * z * x + x;
        }
        float e = MathF.Exp(a);
        return MathF.CopySign(.5f * (e - 1 / e), x);
    }

    internal static float MathF_Cosh(float x)
    {
        float e = MathF.Exp(MathF.Abs(x));
        return .5f * (e + 1 / e);
    }

    internal static float MathF_Tanh(float x)
    {
        float a = MathF.Abs(x);
        if (a < .625f)
        {
            float z = x * x;
            return ((((-5.70498872745e-3f * z + 2.06390887954e-2f) * z - 5.37397155531e-2f) * z + 1.33314422036e-1f) * z - 3.33332819422e-1f) * z * x + x;
        }
        return MathF.CopySign(1 - 2 / (MathF.Exp(2 * MathF.Min(a, 20)) + 1), x);
    }

    // The same order of steps as in .NET, so that both round alike.
    internal static Vector3 Vector3_Cross(Vector3 a, Vector3 b) => new Vector3(a.Y, a.Z, a.X) * new Vector3(b.Z, b.X, b.Y) - new Vector3(a.Z, a.X, a.Y) * new Vector3(b.Y, b.Z, b.X);
    internal static float Vector2_Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    internal static Vector2 Vector2_TransformNormal(Vector2 v, Matrix3x2 m) => Vector2.FusedMultiplyAdd(new(m.M21, m.M22), new(v.Y), new Vector2(m.M11, m.M12) * v.X);
    internal static Vector2 Vector2_Transform(Vector2 v, Matrix3x2 m) => Vector2.TransformNormal(v, m) + new Vector2(m.M31, m.M32);
    internal static Vector2 Vector2_Transform(Vector2 v, Matrix4x4 m) =>
        Vector2.FusedMultiplyAdd(new(m.M21, m.M22), new(v.Y), new Vector2(m.M11, m.M12) * v.X) + new Vector2(m.M41, m.M42);

    internal static Vector3 Vector3_TransformNormal(Vector3 v, Matrix4x4 m) => Vector3.FusedMultiplyAdd(new(m.M31, m.M32, m.M33), new(v.Z),
        Vector3.FusedMultiplyAdd(new(m.M21, m.M22, m.M23), new(v.Y), new Vector3(m.M11, m.M12, m.M13) * v.X));
    internal static Vector3 Vector3_Transform(Vector3 v, Matrix4x4 m) => Vector3.TransformNormal(v, m) + new Vector3(m.M41, m.M42, m.M43);

    internal static Vector3 Vector3_Transform(Vector3 v, Quaternion q)
    {
        var axis = new Vector3(q.X, q.Y, q.Z);
        var t = Vector3.Cross(axis, v) * 2;
        return v + t * q.W + Vector3.Cross(axis, t);
    }

    private static Vector4 Mix(Vector4 v, Matrix4x4 m) => Vector4.FusedMultiplyAdd(new(m.M31, m.M32, m.M33, m.M34), new(v.Z),
        Vector4.FusedMultiplyAdd(new(m.M21, m.M22, m.M23, m.M24), new(v.Y), new Vector4(m.M11, m.M12, m.M13, m.M14) * v.X));
    internal static Vector4 Vector4_Transform(Vector4 v, Matrix4x4 m) => Vector4.FusedMultiplyAdd(new(m.M41, m.M42, m.M43, m.M44), new(v.W), Mix(v, m));
    internal static Vector4 Vector4_Transform(Vector3 v, Matrix4x4 m) => Mix(new(v, 1), m) + new Vector4(m.M41, m.M42, m.M43, m.M44);

    internal static Quaternion Quaternion_op_Multiply(Quaternion a, Quaternion b) => new(
        a.X * b.W + b.X * a.W + (a.Y * b.Z - a.Z * b.Y), a.Y * b.W + b.Y * a.W + (a.Z * b.X - a.X * b.Z),
        a.Z * b.W + b.Z * a.W + (a.X * b.Y - a.Y * b.X), a.W * b.W - (a.X * b.X + a.Y * b.Y + a.Z * b.Z));
    internal static Quaternion Quaternion_Conjugate(Quaternion q) => new(-q.X, -q.Y, -q.Z, q.W);
}
