using System.Numerics;

namespace Duxel.Game;

/// <summary>Center of the moved box and the axes blocked during the move.</summary>
public readonly record struct VoxelMotion(Vector3 Center, bool HitX, bool HitY, bool HitZ);

public sealed partial class VoxelWorld
{
    /// <summary>Slide a nonoverlapping axis-aligned box through solid terrain. Sweep crossed grid planes
    /// in X, Z, Y order, so a fast fall or forward step cannot skip a one-block surface.</summary>
    public VoxelMotion MoveBox(Vector3 center, Vector3 halfSize, Vector3 displacement)
    {
        if (!float.IsFinite(displacement.LengthSquared()) || Vector3.Abs(displacement).Length() > 4096)
            throw new ArgumentOutOfRangeException(nameof(displacement));
        CheckBox(center, halfSize);
        bool x = Slide(ref center, halfSize, displacement.X, 0);
        bool z = Slide(ref center, halfSize, displacement.Z, 2);
        bool y = Slide(ref center, halfSize, displacement.Y, 1);
        return new(center, x, y, z);
    }

    /// <summary>Whether the interior of a box overlaps solid blocks. Touching an edge is allowed.</summary>
    public bool IntersectsBox(Vector3 center, Vector3 halfSize)
    {
        CheckBox(center, halfSize);
        var a = center - halfSize;
        var b = center + halfSize;
        for (int z = FirstCell(a.Z); z <= LastCell(b.Z); z++)
            for (int y = FirstCell(a.Y); y <= LastCell(b.Y); y++)
                for (int x = FirstCell(a.X); x <= LastCell(b.X); x++)
                    if (this[x, y, z] != 0) return true;
        return false;
    }

    private static void CheckBox(Vector3 center, Vector3 half)
    {
        if (!(Math.Abs(center.X) < Limit) || !(Math.Abs(center.Y) < Limit) || !(Math.Abs(center.Z) < Limit))
            throw new ArgumentOutOfRangeException(nameof(center));
        if (!(half.X is > .0001f and <= 16 && half.Y is > .0001f and <= 16 && half.Z is > .0001f and <= 16))
            throw new ArgumentOutOfRangeException(nameof(half));
    }

    private const float Epsilon = .00001f;
    private static int FirstCell(float min) => (int)MathF.Floor(min + Epsilon);
    private static int LastCell(float max) => (int)MathF.Ceiling(max - Epsilon) - 1;

    private bool Slide(ref Vector3 center, Vector3 half, float delta, int axis)
    {
        if (delta == 0) return false;
        int sign = Math.Sign(delta);
        int u = (axis + 1) % 3, v = (axis + 2) % 3;
        int u0 = FirstCell(center[u] - half[u]), u1 = LastCell(center[u] + half[u]);
        int v0 = FirstCell(center[v] - half[v]), v1 = LastCell(center[v] + half[v]);
        float front = center[axis] + half[axis] * sign;
        int first = sign > 0 ? LastCell(front) + 1 : FirstCell(front) - 1;
        int last = sign > 0 ? FirstCell(front + delta) : LastCell(front + delta);
        for (int plane = first; sign > 0 ? plane <= last : plane >= last; plane += sign)
        {
            for (int i = u0; i <= u1; i++)
                for (int j = v0; j <= v1; j++)
                {
                    var id = axis switch { 0 => this[plane, i, j], 1 => this[j, plane, i], _ => this[i, j, plane] };
                    if (id == 0) continue;
                    center[axis] = sign > 0 ? plane - half[axis] : plane + 1 + half[axis];
                    return true;
                }
        }
        center[axis] += delta;
        return false;
    }
}
