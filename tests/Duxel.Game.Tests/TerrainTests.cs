using Duxel.Game;

internal static partial class Program
{
    private static void TerrainTests()
    {
        var hill = new HeightField(16);
        Check(hill.Sculpt(TerrainBrush.Raise, new(8, 8), 4, 2) > 0 &&
            hill.Height(8, 8) == 2 && hill.Height(10, 8) == 1 && hill.Height(12, 8) == 0, "Brush tapers over a curved slope");
        hill.Sculpt(TerrainBrush.Lower, new(0, 8), 4, 1, minimum: -25);
        Check(hill.Height(0, 8) == 0 && hill.Height(1, 8) == -.25f, "Leave the shared border fixed and clamp height");
        var mesh = hill.Mesh((_, _, _) => new(100, 140, 110));
        Check(mesh.Vertices.Length == 289 && mesh.Indices.Length == 1536 &&
            mesh.Vertices.ToArray().All(v => v.Normal.Y > 0) &&
            Math.Abs(hill.Height(8.5f, 8.5f) - (hill.Height(9, 8) + hill.Height(8, 9)) * .5f) < .00001f,
            "Walking follows the visible terrain triangles");
        var copy = new HeightField(16, hill.Centimetres);
        copy.Sculpt(TerrainBrush.Flatten, new(8, 8), 4, 1, 1, editable: (x, _) => x != 7);
        Check(copy.Height(8, 8) == 1 && copy.Height(7, 8) == hill.Height(7, 8) && hill.Height(8, 8) == 2,
            "Level the selected area with protected vertices");
        Check(copy.Sculpt(TerrainBrush.Smooth, new(8, 8), 5, .8f) > 0, "Blend adjacent heights from a snapshot");
        Throws<ArgumentOutOfRangeException>(() => copy.Sculpt(TerrainBrush.Raise, new(-1, 4), 3, 1), "Reject outside brush");
    }
}
