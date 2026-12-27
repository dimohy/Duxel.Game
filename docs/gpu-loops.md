# Run C# loops on the graphics adapter

[한국어](gpu-loops.ko.md) · [Film guide](film.md) · [C# guide](runtime.md)

A film script that calculates every pixel in C# keeps all CPU cores busy. From 0.7.2 you can hand such a loop to `Gpu.For` in `Duxel.Game`, and the graphics adapter runs it. The body stays ordinary C#. You write no shader and install nothing besides the graphics driver. Without a suitable adapter the same code runs on the CPU.

One 1920 × 1080 picture of the [lake film](../samples/Duxel.Film/LakeScene.Weather.cs), measured on a notebook with a Core Ultra 9 275HX:

| | Time per picture | CPU time per picture |
| --- | --- | --- |
| CPU | 249 ms | 981 ms |
| Integrated Intel graphics | 32 ms | 12 ms |
| NVIDIA RTX 5070 Ti Laptop | 13 ms | 12 ms |

Eight pictures from the adapter and from the CPU have 66 million color values. 114 of them differ on NVIDIA and 119 on Intel, each by 1 of 255.

## Try a loop

[LanternLake.cs](../samples/fba/LanternLake.cs) calculates every pixel of a night lake in one C# loop. Run it from the repository root and press **Space** to switch between the graphics adapter and the CPU. The window shows the time per picture and the CPU use of each.

```sh
dotnet run --file samples/fba/LanternLake.cs
```

![A night lake with lanterns. The corner names the graphics adapter and shows the time for one picture and the CPU use](images/lantern-lake.png)

For a loop of your own, save this as `Glow.cs` in the repository root and run `dotnet run --file Glow.cs`. The program draws three lamps into `glow.png` and prints the name of the adapter with the time of the loop.

```csharp
#:property TargetFramework=net11.0
#:property PublishAot=false
#:project src/Duxel.Game/Duxel.Game.csproj

using System.Numerics;
using System.Runtime.InteropServices;
using Duxel.App;
using Duxel.Core;
using Duxel.Game;

const int width = 1280, height = 720;
Vector2[] lamps = [new(-.4f, .1f), new(.1f, -.2f), new(.5f, .2f)];
using var picture = new GpuArray<UiColor>(width * height);
Gpu.For(width, height, (x, y) =>
{
    var p = new Vector2(x - width * .5f, y - height * .5f) / height;
    var light = new Vector3(.02f, .03f, .08f);
    foreach (var lamp in lamps)
        light += new Vector3(1, .7f, .4f) * MathF.Exp(-14 * Vector2.Distance(p, lamp));
    picture[y * width + x] = UiOffscreenSurface.Pack(new(light, 1));
});

File.Delete("glow.png");
DuxelFrameCapture.SavePng("glow.png", new(width, height, MemoryMarshal.AsBytes(picture.Values).ToArray()));
Console.WriteLine(Gpu.Adapter);
foreach (var loop in Gpu.Report)
    Console.WriteLine($"{loop.Name}: {loop.Reason ?? $"{loop.Milliseconds / loop.Runs:F2} ms"}");
```

`Gpu.For` returns before the adapter is done. Reading `picture` waits for the result. The first run of a loop also makes its shader. A small loop needs a fraction of a second for that, a very large one several seconds. The graphics driver usually keeps the finished shader for the next start of the program. Measure from the second run on.

## Move an existing loop

Create the arrays once and use them for every frame.

| In the script | With `Gpu` |
| --- | --- |
| `new Vector3[width * height]` for a picture | `new GpuArray<Vector3>(width * height)` |
| `Parallel.For(0, height, y => { for (int x = 0; x < width; x++) … })` | `Gpu.For(width, height, (x, y) => …)` |
| `continue` to skip a pixel | `return` |
| Values that were calculated once per row | Calculate them in the body or in a local function |
| Stars or sparks that add light to the same pixels | `Gpu.For(stars.Length, i => …)` with `Gpu.Add(light, pixel, color)` |
| The nearest of several surfaces | `Gpu.Min(depth, pixel, distance)`. `Gpu.Max` keeps the largest |
| `Array.Copy` and `Array.Clear` | `source.CopyTo(target)` and `array.Clear()` |
| `Vector128` and other CPU instructions | Keep them and add a plain version after `if (Gpu.IsRunning)` |

[LakeScene.Weather.cs](../samples/Duxel.Film/LakeScene.Weather.cs) shows a whole film scene with clouds, water and reflections.

## What a body can do

- Calculate with numbers, vectors, matrices, `Math` and `MathF`. Use enums, tuples, structures, records, your own methods and lambdas.
- Read captured values, fields of your objects and ordinary arrays. Results go to a `GpuArray`.
- Elements run in no fixed order. Let each call write its own elements, and use `Gpu.Add`, `Gpu.Min` or `Gpu.Max` where several calls meet. Put a step that needs its neighbors' results in the next loop. A loop sees everything that the loops before it wrote.
- A body cannot create arrays, build strings, use `try` or `checked`, call itself, or change captured variables. `double` versions of functions such as `Math.Sin` are not available. Such a loop runs on the CPU, and the report says why.
- What throws on the CPU, such as an index outside an array, an object that is null or a division by zero, throws when you read a result or call `Gpu.Finish`, once for each loop. Do not use the results of that loop or of later loops that read them. The other elements are still calculated, and a wrong index may have changed the last element of the array.

## See where a loop runs

`Gpu.Report` lists every loop with its time, or the reason why it stays on the CPU. Without a suitable adapter the list is empty, and `Gpu.Adapter` says why there is none. Set the environment variable `DUXEL_GPU` to `on` to stop with that reason, or to `off` to use the CPU. `Gpu.Mode` does the same in code.

Compare both sides before you replace a finished scene. This command draws the lake on the adapter and on the CPU, saves `adapter.png` and `cpu.png` and prints the times and the largest difference:

```powershell
$compare = Join-Path $PWD "artifacts/lake-$([guid]::NewGuid().ToString('N'))"
dotnet run --project samples/Duxel.Film -c Release -- loop-compare $compare Moonlight
```

The last digits of `Sin`, `Exp` and `Pow` depend on the adapter, and numbers closer to zero than 1.2e-38 may count as zero. Render all frames of a film on one computer.

If the adapter has too little free memory, the loop runs on the CPU and tries the adapter again after ten seconds. When Windows resets the graphics driver, for example during a driver update, the next loop or read throws. Values that only the adapter had are lost then. `IsLost` of such an array is true, and reading it throws until you clear it, copy new values to it, or fill it with a loop that does not read it. Elements that this loop leaves out are 0. After a second reset the program stays on the CPU.

## Keep values on the adapter

- A `GpuArray` stays on the adapter from loop to loop. Read it on the CPU only at the end. `CopyTo` with a span copies the values without keeping another copy.
- Ordinary arrays are compared with what was sent last whenever a loop reads them. That takes about 0.4 ms for 4 MB. Put a large table that stays the same into a `GpuArray`.
- Call `CopyFrom` to replace a whole array, for example with a surface that you painted on the CPU.
- Take `Values` or `Span` again after every loop. Changes in an older span do not reach the next loop.
- One array holds up to 2 GB.

## Cast rays

`MeshRayScene` finds what a ray hits in your meshes. Use it for shadows, reflections or light that bounces. A loop calls the same two methods as the CPU: `Intersect` returns the nearest hit, and `Occluded` tells whether anything is in the way.

```csharp
var scene = new MeshRayScene();
scene.Begin();
scene.Add(0, MeshBuilder.Cube(), Matrix4x4.CreateScale(12, .1f, 12));
scene.Add(1, MeshBuilder.Torus(), Matrix4x4.CreateRotationX(1) * Matrix4x4.CreateTranslation(0, 1.2f, 0));
scene.End();
var camera = Camera3D.Perspective(new(0, 0, width, height), new(0, 3, 5), new(0, .7f, 0));
var sun = Vector3.Normalize(new(1, 2, 1));
Gpu.For(width, height, (x, y) =>
{
    var ray = camera.Ray(new(x + .5f, y + .5f));
    var light = new Vector3(.5f, .7f, .9f);
    if (scene.Intersect(ray, 0, 100, out var hit))
    {
        light = new Vector3(.2f);
        if (!scene.Occluded(new(ray.At(hit.Distance), sun), .001f, 100))
            light += new Vector3(.8f, .7f, .6f) * MathF.Max(0, Vector3.Dot(hit.Normal, sun));
    }
    picture[y * width + x] = UiOffscreenSurface.Pack(new(light, 1));
});
```

- When the meshes move, call `Begin`, `Add` and `End` again. The next loop sends the new triangles once.
- Pass a function as the last argument to let rays through, for example where a leaf texture is transparent.
- Adapters with ray tracing hardware search the triangles there. On others the shader searches the same tree as the CPU, which is slower but still ahead of the CPU.
- For whole pictures with materials and lamps use the [path tracer](path-tracer.md).
- Intel's driver prepares its ray tracing at the first ray loop of a program. That took up to 15 seconds on the notebook above. For a short test run set `DUXEL_GPU` to `off`.

## Paper shadows

[FilmRelief](../src/Duxel.Game/Film/FilmRelief.cs) casts the same shadows as `UiRelief` in Duxel, pixel for pixel. Replace the class name in a script that draws paper layers with `FilmCanvas.Cutout`, and leave out the argument `parallel` if it is there. If the next step is also a loop, pass the arrays of colors and depth directly and skip the way back to the CPU.

## Requirements

- A Vulkan 1.2 driver that supports buffer addresses and 8, 16 and 64-bit integers in shaders. A graphics card comes before integrated graphics. `Gpu.Adapter` names the chosen one.
- The .NET runtime. A NativeAOT program and the browser player run the loops on the CPU, because shaders are made from the instructions that only the runtime keeps.
- Adapters without `double`, such as integrated Intel graphics, calculate with `float` instead. Loops that read or write arrays of `double`, or that end only when a comparison of `double` values says so, run on the CPU there.
