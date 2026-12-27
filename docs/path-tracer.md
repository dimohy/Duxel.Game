# Render films with glass, metal and soft light

[한국어](path-tracer.ko.md) · [Film guide](film.md) · [C# loops on the graphics adapter](gpu-loops.md)

`PathTracer` follows light through your scene as it happens in reality. Shadows are soft, glass bends light, metal mirrors its surroundings, and colors reflect from one object to the next. Shapes, materials, lamps and the camera are C#. The graphics adapter does the work, and you need no other 3D program. 

The path tracer is a package of its own, `Duxel.Game.PathTracing`. A game that references only `Duxel.Game` does not get it. The package is not on NuGet yet. Refer to its project in this repository as the example does.

![A blue vase, a glass ball, a golden ball and a red varnished cube on a wooden table with small lamps](images/still-life.png)

[StillLife.cs](../samples/fba/StillLife.cs) makes this picture. Run it from the repository root. It writes `still-life.png` to the current folder. A number after the file name sets the most samples per pixel.

```sh
dotnet run --file samples/fba/StillLife.cs
```

The camera sees the scene in noisy samples whose average is the picture. Twice as clean needs four times as many samples. A renderer for games such as `MeshBatch` draws hundreds of pictures per second. The path tracer takes seconds for one, so use it for films and stills.

## Describe a scene

```csharp
using var tracer = new PathTracer(1280, 720)
{
    Camera = PathCamera.Lens(eye: new(0, 2, 6), target: new(0, .7f, 0), millimeters: 50, fStop: 2.8f),
    Lights = [new(Position: new(-3, 4, 3), Target: new(0, 0, 0), Width: 2, Height: 2, Color: Vector3.One, Watts: 500)],
    Sky = PathTracer.Gradient(new(.1f, .1f, .1f), new(.3f, .4f, .6f))
};
tracer.Begin();
tracer.Add(MeshBuilder.Cube(), Matrix4x4.CreateScale(20, .1f, 20), new(new(.6f, .55f, .5f), Roughness: .6f));
tracer.Add(MeshBuilder.Torus(), Matrix4x4.CreateTranslation(0, .8f, 0), new(new(1, .72f, .32f), Roughness: .2f, Metallic: 1));
tracer.End();
tracer.Render(256);
var light = new Vector3[1280 * 720];
tracer.CopyTo(light);
```

- Colors are linear light. `UiSrgb.ToLinear` converts a color of the screen.
- `Render` adds samples to the picture. Call `Restart` before the next picture.
- `Render(1024, .02f)` stops at pixels that are already clean. The second number is the noise that may stay.
- Lamps are flat panels that shine to one side. `IsRound` makes an ellipse. Reflections show a lamp, the camera does not. An object with `Emission` glows and lights its surroundings too, but a small one leaves more noise than a lamp.
- `Lens` works like a real camera. A small `fStop` blurs what is out of focus. If one unit of your scene is not a meter, set `meter`.
- Meshes with the same `body` number form one object of several materials.

## Choose materials

| Surface | `PathMaterial` |
| --- | --- |
| Plaster | `new(color, .9f) { Specular = 0 }` |
| Plastic | `new(color, .4f)` |
| Polished gold | `new(new(1, .72f, .32f), .1f, Metallic: 1)` |
| Car paint | `new(color, .5f) { Coat = 1 }` |
| Clear glass | `new(Vector3.One, 0) { Transmission = 1 }` |
| Frosted glass | `new(Vector3.One, .4f) { Transmission = 1 }` |
| Lamp shade | `new(color) { Emission = new(4, 2, .8f) }` |

Glass needs a closed mesh, so that light can enter and leave. A pane needs two sides and a rim. `Edge` shades the sharp edges of a mesh as if they were rounded with this radius. Real edges are never perfectly sharp, and the thin highlight makes metal and plastic look real. It takes additional rays near the edges.

### Change a material from place to place

`Surface` gets each place that light meets and returns the material there. It is a C# function that runs on the graphics adapter under the [rules for loops](gpu-loops.md#what-a-body-can-do). `Kind` tells the materials apart.

```csharp
tracer.Surface = (point, material) =>
{
    if (material.Kind == 1)
    {
        // Brushed metal: stretch the pattern along one axis.
        float grain = SurfaceNoise.Layers(point.Local * new Vector3(4, 4, 90));
        material.Roughness = .15f + .3f * grain;
    }
    else if (material.Kind == 2)
        // Bumps. 9 is the scale of the pattern and .02 the height.
        material.Bump = SurfaceNoise.Rise(point.Local * 9) * 9 * .02f;
    return material;
};
```

`SurfaceNoise.Layers` gives values from 0 to 1 and `Rise` tells how fast they change. Use `point.Local` for a pattern that moves with the object and `point.Position` for one that stays in place. `point.UV` and `point.Color` come from the mesh.

## Draw a film scene

`FilmPathTracer` turns the light into film frames. Give its `Draw` to the project as the renderer of a scene.

```csharp
var picture = new FilmPathTracer(1080, 1920, (tracer, seconds) =>
{
    tracer.Begin();
    tracer.Add(mesh, Matrix4x4.CreateRotationY((float)seconds), material);
    tracer.End();
})
{
    Samples = 256, Shutter = .5f, Denoise = true, View = light => FilmView.AgX(light, 1.2f)
};
picture.Tracer.Lights = lamps;
var film = project.Create(document, (scene, format) => picture.Draw);
```

- `Shutter` is the share of a frame that the shutter is open. Moving objects blur as in a real film. Each frame mixes `Moments` moments around its time and gives all pixels the same number of samples.
- `FilmView.AgX` turns light into colors of the screen like the view AgX in Blender. The second argument is the contrast. 1.2 gives the look "Medium High Contrast". `FilmView.Srgb` cuts off bright light instead.
- `Denoise` removes the rest of the noise with [Open Image Denoise](https://www.openimagedenoise.org/) 2. The library is not part of the package. Set `DUXEL_OIDN` to the full path of its library file, for example `OpenImageDenoise.dll`, and keep the other files next to it. It uses the graphics adapter if it can. `FilmDenoiser` in `Duxel.Game.Content` also works on its own.

Render all frames of a film on one computer, because the last digits depend on the adapter.

## Less noise or less time

- Try 16 to 64 samples while you arrange a scene. Finished frames usually need 128 to 512 with the denoiser.
- Bright spots under glass and next to mirrors, called caustics, are slow to become clean. Turn `Caustics` off if the scene does not need them. Glass then throws a full shadow.
- `Limit` caps the brightness of a single sample of bounced light. It avoids lone bright dots and loses a little light. Zero has no limit.
- `Bounces` and the limits per kind tell how often light may go from surface to surface. Many layers of glass need more.
- A lamp is cleaner than a glowing object of the same size, and a large lamp is softer than a small one.
- `Gpu.Report` lists the time per loop, see [where a loop runs](gpu-loops.md#see-where-a-loop-runs). The first picture also prepares the shader. Without a suitable adapter the CPU draws the same picture much more slowly.

Every mesh is stored once, but each copy adds its triangles to the ray search. Mist, translucent skin and layered transparent sheets are not available.
