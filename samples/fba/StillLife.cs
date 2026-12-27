#:property TargetFramework=net11.0
#:property PublishAot=false
#:project ../../src/Duxel.Game.PathTracing/Duxel.Game.PathTracing.csproj

// Glass, gold and varnish in soft light. Shapes, materials and lamps are C#. The picture goes to still-life.png.
// dotnet run --file samples/fba/StillLife.cs [samples]
using System.Diagnostics;
using System.Numerics;
using Duxel.App;
using Duxel.Core;
using Duxel.Game;
using Duxel.Game.PathTracing;

int samples = args.Length > 0 ? int.Parse(args[0]) : 1024;
var ball = Lathe(96, [.. Enumerable.Range(0, 49).Select(i => { var (r, y) = MathF.SinCos(MathF.PI * i / 48); return new Vector2(r, y); })]);
var vase = Lathe(128, [.. Enumerable.Range(0, 81).Select(i =>
{
    float t = i / 80f;
    return new Vector2(i is 0 or 80 ? 0 : .34f + .2f * MathF.Sin(t * 5.6f + 3.5f) * (1 - .35f * t), 2.1f * (1 - t));
})]);

using var picture = new FilmPathTracer(1280, 720, (tracer, seconds) =>
{
    tracer.Begin();
    tracer.Add(MeshBuilder.Cube(), Matrix4x4.CreateScale(30, .2f, 30) * Matrix4x4.CreateTranslation(0, -.1f, 0), new(new(.36f, .2f, .11f), .45f) { Kind = 1, Coat = .6f, CoatRoughness = .12f });
    tracer.Add(vase, Matrix4x4.CreateTranslation(-1.5f, 0, -.5f), new(new(.05f, .2f, .32f), .5f) { Kind = 2, Coat = 1, CoatRoughness = .04f });
    tracer.Add(ball, Matrix4x4.CreateScale(.62f) * Matrix4x4.CreateTranslation(-.15f, .62f, .55f), new(new(.93f, .98f, .95f), 0) { Transmission = 1 });
    tracer.Add(ball, Matrix4x4.CreateScale(.8f) * Matrix4x4.CreateTranslation(1.35f, .8f, -.5f), new(new(1, .72f, .32f), .16f, 1));
    tracer.Add(MeshBuilder.Cube(), Matrix4x4.CreateScale(.7f) * Matrix4x4.CreateRotationY(.5f) * Matrix4x4.CreateTranslation(1.25f, .35f, .85f), new(new(.72f, .06f, .05f), .35f) { Coat = 1, Edge = .05f });
    for (int i = 0; i < 9; i++)
        tracer.Add(ball, Matrix4x4.CreateScale(.09f) * Matrix4x4.CreateTranslation(-2.4f + i * .42f, .09f, 1.5f + .2f * MathF.Sin(i * 2.1f)), new(Vector3.One, .1f) { Emission = i % 3 == 0 ? new Vector3(6, 2.6f, .7f) : default });
    tracer.End();
}) { Samples = samples, View = light => FilmView.AgX(light, 1.2f) };

var tracer = picture.Tracer;
tracer.Camera = PathCamera.Lens(new(.3f, 1.9f, 6.4f), new(0, .75f, 0), 45, 2, focus: new(0, .6f, .9f), meter: 8);
tracer.Lights =
[
    new(new(-4, 5, 3), new(0, .5f, 0), 2.5f, 2.5f, new(1, .93f, .84f), 900),
    new(new(5, 3, -2), new(0, .8f, 0), 1.2f, 3, new(.6f, .78f, 1), 420) { IsRound = true }
];
tracer.Sky = PathTracer.Gradient(new(.05f, .045f, .04f), new(.16f, .2f, .3f), -.1f, .7f);
tracer.Surface = (point, material) =>
{
    if (material.Kind == 1)
    {
        // Wood: rings that noise bends, and pores along the grain.
        var at = point.Position;
        float ring = at.Z * 2.4f + 2.2f * SurfaceNoise.Perlin(new(at.X * .22f, 0, at.Z * .9f)), pores = SurfaceNoise.Layers(new(at.X * 2, 0, at.Z * 60), 3);
        material.Color *= .55f + .55f * MathF.Abs(2 * (ring - MathF.Floor(ring)) - 1) + .5f * (pores - .5f);
        material.Roughness += .3f * (pores - .5f);
    }
    else if (material.Kind == 2) material.Bump = SurfaceNoise.Rise(point.Local * 9, 3) * .16f;
    return material;
};

var clock = Stopwatch.StartNew();
var target = new UiOffscreenSurface(tracer.Width, tracer.Height);
picture.Draw(target, 0, 0);
File.Delete("still-life.png");
DuxelFrameCapture.SavePng("still-life.png", new(target.Width, target.Height, target.RgbaPixels.ToArray()));
Console.WriteLine($"{Gpu.Adapter}: {tracer.AverageSamples:F0} samples per pixel, {clock.Elapsed.TotalSeconds:F1} s with preparation");

// Turn an outline, from the top to the bottom, around the upright axis.
static UiMeshGeometry Lathe(int columns, Vector2[] outline)
{
    var vertices = new List<UiMeshVertex>();
    var indices = new List<uint>();
    for (int r = 0; r < outline.Length; r++)
    {
        var along = outline[Math.Min(r + 1, outline.Length - 1)] - outline[Math.Max(r - 1, 0)];
        var side = Vector2.Normalize(new Vector2(-along.Y, along.X));
        for (int c = 0; c <= columns; c++)
        {
            var (sin, cos) = MathF.SinCos(2 * MathF.PI * c / columns);
            vertices.Add(new(new(outline[r].X * cos, outline[r].Y, outline[r].X * sin), Vector3.Normalize(new(side.X * cos, side.Y, side.X * sin)),
                new((float)c / columns, (float)r / outline.Length), new UiColor(255, 255, 255)));
            if (r == 0 || c == 0) continue;
            uint here = (uint)vertices.Count - 1, above = here - (uint)columns - 1;
            indices.AddRange([above - 1, above, here - 1, above, here, here - 1]);
        }
    }
    return new([.. vertices], [.. indices]);
}
