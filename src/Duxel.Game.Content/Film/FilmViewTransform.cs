using System.Numerics;

namespace Duxel.Game.Content;

/// <summary>Apply an RGB display transform sampled by the authoring tool. The same grid works for every
/// camera and pose. Red changes fastest. Each axis covers 0–16 in fourth-root scene-linear steps.</summary>
internal sealed class FilmViewTransform
{
    private const int Size = 33, End = Size - 1, Plane = Size * Size;
    private readonly Vector3[] _grid = new Vector3[Size * Plane];

    public FilmViewTransform(string encoded)
    {
        if (encoded.Length != _grid.Length * 4)
            throw new InvalidDataException("Expected a 33 by 33 by 33 RGB8 display grid.");
        byte[] bytes = Convert.FromBase64String(encoded);
        if (bytes.Length != _grid.Length * 3)
            throw new InvalidDataException("Invalid display grid length.");
        for (int i = 0, k = 0; i < _grid.Length; i++, k += 3)
            _grid[i] = new Vector3(bytes[k], bytes[k + 1], bytes[k + 2]) / 255f;
    }

    public Vector3 Display(Vector3 scene)
    {
        var q = Vector3.SquareRoot(Vector3.SquareRoot(Vector3.Clamp(scene, Vector3.Zero, new(16)))) * (End * .5f);
        int x = Math.Min((int)q.X, End - 1), y = Math.Min((int)q.Y, End - 1), z = Math.Min((int)q.Z, End - 1);
        int k = x + Size * y + Plane * z;
        float r = q.X - x, g = q.Y - y;
        return Vector3.Lerp(Slice(k, r, g), Slice(k + Plane, r, g), q.Z - z);
    }

    private Vector3 Slice(int k, float r, float g) =>
        Vector3.Lerp(Vector3.Lerp(_grid[k], _grid[k + 1], r),
            Vector3.Lerp(_grid[k + Size], _grid[k + Size + 1], r), g);
}