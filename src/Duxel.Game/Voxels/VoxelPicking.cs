namespace Duxel.Game;

/// <summary>First solid cell along a ray. Normal is zero for a ray starting inside a block.</summary>
public readonly record struct VoxelHit(VoxelCoord Cell, VoxelCoord Normal, byte Material, float Distance)
{
    public VoxelCoord Adjacent => Cell + Normal;
}

public sealed partial class VoxelWorld
{
    /// <summary>Walk grid planes in order, in world units. At an edge or corner the ray skips
    /// cells it only touches, breaking ties for the hit normal in X, Y, Z order.</summary>
    public bool Raycast(Ray3D ray, float distance, out VoxelHit hit)
    {
        var o = ray.Origin;
        var d = ray.Direction;
        double length = d.Length();
        if (!double.IsFinite(length) || length == 0 || !(Math.Abs(o.X) < Limit) ||
            !(Math.Abs(o.Y) < Limit) || !(Math.Abs(o.Z) < Limit))
            throw new ArgumentException("Expected a finite nonzero ray starting within the world.", nameof(ray));
        if (!float.IsFinite(distance) || distance < 0) throw new ArgumentOutOfRangeException(nameof(distance));

        int sx = Math.Sign(d.X), sy = Math.Sign(d.Y), sz = Math.Sign(d.Z);
        static int Start(float origin, int step) => step < 0 ? (int)MathF.Ceiling(origin) - 1 : (int)MathF.Floor(origin);
        static double First(double origin, int index, int step, double delta) =>
            step == 0 ? double.PositiveInfinity : (step > 0 ? index + 1 - origin : origin - index) * delta;
        int x = Start(o.X, sx), y = Start(o.Y, sy), z = Start(o.Z, sz);
        double dx = length / Math.Abs(d.X), dy = length / Math.Abs(d.Y), dz = length / Math.Abs(d.Z);
        double tx = First(o.X, x, sx, dx), ty = First(o.Y, y, sy, dy), tz = First(o.Z, z, sz, dz);
        VoxelCoord normal =
            sx != 0 && o.X == MathF.Floor(o.X) ? new(-sx, 0, 0) :
            sy != 0 && o.Y == MathF.Floor(o.Y) ? new(0, -sy, 0) :
            sz != 0 && o.Z == MathF.Floor(o.Z) ? new(0, 0, -sz) : default;

        // A ray visits many cells of a chunk in a row, so look the chunk up only when it changes.
        // The first key is outside the world and never matches a cell.
        var chunk = new VoxelCoord(int.MaxValue, 0, 0);
        byte[]? blocks = null;
        double t = 0;
        while (t <= distance && InRange(x) && InRange(y) && InRange(z))
        {
            var cell = new VoxelCoord(x, y, z);
            var key = cell.Chunk;
            if (key != chunk)
            {
                chunk = key;
                blocks = _chunks.TryGetValue(key, out var found) ? found.Blocks : null;
            }
            byte id = blocks == null ? (byte)0 : blocks[Index(cell)];
            if (id != 0)
            {
                hit = new(cell, normal, id, (float)t);
                return true;
            }

            t = Math.Min(tx, Math.Min(ty, tz));
            normal = tx == t ? new(-sx, 0, 0) : ty == t ? new(0, -sy, 0) : new(0, 0, -sz);
            if (tx == t) { x += sx; tx += dx; }
            if (ty == t) { y += sy; ty += dy; }
            if (tz == t) { z += sz; tz += dz; }
        }

        hit = default;
        return false;
    }
}
