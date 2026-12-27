using System.Numerics;
using System.Runtime.InteropServices;
using Duxel.Core;

namespace Duxel.Game.PathTracing;

/// <summary>Tells which places of a mesh lie near a sharp edge. Only there a path must look for the surfaces around it.</summary>
/// <remarks>The space is divided into cells as wide as the rounding. A hash table holds the cells near an edge.</remarks>
internal static class PathEdges
{
    private const int MostCells = 1 << 21, Tries = 24;

    /// <summary>The table, whose length is a power of two. Null if it would get too large. Empty if there is no sharp edge.</summary>
    public static int[]? Find(UiMeshGeometry mesh, float cell)
    {
        var places = new Dictionary<Vector3, int>();
        var ids = new int[mesh.Vertices.Length];
        for (int i = 0; i < ids.Length; i++)
        {
            ref int id = ref CollectionsMarshal.GetValueRefOrAddDefault(places, mesh.Vertices[i].Position, out bool known);
            if (!known) id = places.Count - 1;
            ids[i] = id;
        }
        // For every edge the first triangle that has it, as two vertices, and the number of triangles. A sharp one gets a negative number.
        var edges = new Dictionary<(int, int), (uint A, uint B, int Count)>();
        var indices = mesh.Indices;
        for (int i = 0; i < indices.Length; i++)
        {
            uint a = indices[i], b = indices[i % 3 == 2 ? i - 2 : i + 1];
            if (ids[a] == ids[b]) continue;
            if (ids[a] > ids[b]) (a, b) = (b, a);
            ref var edge = ref CollectionsMarshal.GetValueRefOrAddDefault(edges, (ids[a], ids[b]), out bool known);
            if (!known) edge = (a, b, 1);
            else if (edge.Count > 0) edge.Count = Alike(mesh, edge.A, a) && Alike(mesh, edge.B, b) ? edge.Count + 1 : -1;
        }
        var cells = new HashSet<(int, int, int)>();
        foreach (var (a, b, count) in edges.Values)
        {
            if (count == 2) continue;
            Vector3 from = mesh.Vertices[(int)a].Position / cell, to = mesh.Vertices[(int)b].Position / cell;
            float length = Vector3.Distance(from, to);
            if (!(length < MostCells)) return null;
            int steps = (int)(length * 2) + 1;
            (int, int, int) last = (int.MinValue, 0, 0);
            for (int s = 0; s <= steps; s++)
            {
                var at = Vector3.Lerp(from, to, s / (float)steps);
                if (MathF.Abs(at.X) + MathF.Abs(at.Y) + MathF.Abs(at.Z) > 1e9f) return null;
                var here = ((int)MathF.Floor(at.X), (int)MathF.Floor(at.Y), (int)MathF.Floor(at.Z));
                if (here == last) continue;
                last = here;
                for (int k = 0; k < 27; k++) cells.Add((here.Item1 + k % 3 - 1, here.Item2 + k / 3 % 3 - 1, here.Item3 + k / 9 - 1));
                if (cells.Count > MostCells) return null;
            }
        }
        if (cells.Count == 0) return [];
        for (int size = (int)BitOperations.RoundUpToPowerOf2((uint)cells.Count * 2); ; size *= 2)
        {
            var table = new int[size];
            bool fits = true;
            foreach (var (x, y, z) in cells)
            {
                uint hash = Hash(x, y, z);
                int key = Key(hash), at = (int)(hash & (uint)(size - 1)), tries = 0;
                while (table[at] != 0 && table[at] != key && tries++ < Tries) at = (at + 1) & (size - 1);
                if (tries > Tries) { fits = false; break; }
                table[at] = key;
            }
            if (fits) return table;
        }
    }

    private static bool Alike(UiMeshGeometry mesh, uint a, uint b)
    {
        Vector3 one = mesh.Vertices[(int)a].Normal, other = mesh.Vertices[(int)b].Normal;
        return Vector3.Dot(one, other) > .9995f * one.Length() * other.Length();
    }

    private static uint Hash(int x, int y, int z) => PathRandom.Mix((uint)x * 73856093u ^ PathRandom.Mix((uint)y * 19349663u ^ PathRandom.Mix((uint)z * 83492791u)));

    /// <summary>What a cell leaves in the table. Two cells may leave the same. Then a path looks around once too often.</summary>
    private static int Key(uint hash) => (int)(hash | 1);

    /// <param name="first">Where the table begins.</param>
    /// <param name="length">Negative if there is no table, so that every place counts as near.</param>
    public static bool Near(GpuArray<int> tables, int first, int length, Vector3 cell)
    {
        if (length <= 0) return length < 0;
        uint hash = Hash((int)MathF.Floor(cell.X), (int)MathF.Floor(cell.Y), (int)MathF.Floor(cell.Z));
        int key = Key(hash), at = (int)(hash & (uint)(length - 1));
        for (int i = 0; i <= Tries; i++)
        {
            int found = tables[first + at];
            if (found == key) return true;
            if (found == 0) return false;
            at = (at + 1) & (length - 1);
        }
        return false;
    }
}
