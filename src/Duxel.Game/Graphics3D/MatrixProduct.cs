using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Wasm;

namespace Duxel.Game;

internal static class MatrixProduct
{
    // Recheck against the framework operator once the web compiler includes dotnet/runtime#140020.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static Matrix4x4 Multiply(in Matrix4x4 left, in Matrix4x4 right)
    {
        if (!PackedSimd.IsSupported) return left * right;

        Matrix4x4 result = default;
        result[0] = Row(left[0], right);
        result[1] = Row(left[1], right);
        result[2] = Row(left[2], right);
        result[3] = Row(left[3], right);
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector4 Row(Vector4 row, in Matrix4x4 right)
    {
        var value = right[0].AsVector128() * PackedSimd.Splat(row.X);
        value = Vector128.MultiplyAddEstimate(right[1].AsVector128(), PackedSimd.Splat(row.Y), value);
        value = Vector128.MultiplyAddEstimate(right[2].AsVector128(), PackedSimd.Splat(row.Z), value);
        return Vector128.MultiplyAddEstimate(right[3].AsVector128(), PackedSimd.Splat(row.W), value).AsVector4();
    }
}
