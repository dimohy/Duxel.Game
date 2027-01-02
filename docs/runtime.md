# Using Duxel.Game from C#

[한국어](runtime.ko.md) · [Package list](../README.md#pick-a-package) · [Game Studio](studio.md)

## First game

Run `dotnet run --file samples/fba/LightTrail.cs` from the repository root with .NET 11. Use the arrow keys or WASD to collect five lights and **R** to start again. [LightTrail.cs](../samples/fba/LightTrail.cs) contains the simulation, an interactive camera view and the desktop entry point.

For a project, reference `Duxel.Game` and the relevant desktop host (`Duxel.Windows.App`, `Duxel.Linux.App` or both). Use 0.7.5 for the game packages and 0.7.17 for Duxel host packages. Add `Duxel.Game.Content` for scene files and glTF, or `Duxel.Scenes` to embed [Moonlake or Windpost](../src/Duxel.Scenes). The Duxel Gallery references the runtime and scenes directly. The game libraries depend on the UI host, so a normal Duxel app can omit all game packages.

## Test the macOS host from source

On a Mac, build Studio 0.7.5 from source to include `Duxel.MacOS.App` for the editor and its players. Use the .NET SDK selected by `global.json` and the Xcode Command Line Tools. Run these commands from the repository root on a Mac.

```bash
dotnet run --project tools/Duxel.GameStudio -c Release -- --project samples/Studio/voxel --build-test
dotnet run --project tests/Duxel.Game.Tests -c Release -- --mesh-batch
dotnet run --project tests/Duxel.Game.Tests -c Release -- --audio-device
```

Use `--build-test --native` to check a NativeAOT player. Keep the player with its output files, including `libDuxelMac.dylib`. A test player accepts control commands. Build a separate player for distribution.

Games that use `GameConnection` also need [MsQuic for macOS](https://learn.microsoft.com/dotnet/fundamentals/networking/quic/quic-overview). If you installed it with `brew install libmsquic`, run the player from a terminal with `DYLD_FALLBACK_LIBRARY_PATH="$(brew --prefix)/lib${DYLD_FALLBACK_LIBRARY_PATH:+:$DYLD_FALLBACK_LIBRARY_PATH}" ./MyGame`. Replace `./MyGame` with the path to the executable. Check `GameConnection.Supported` before connecting. A Finder launch does not inherit this terminal setting.

AppKit applies display changes on its main queue. Check `Display.AppliedMode` on a later presentation pass. `FullWindow` fills the work area, `Fullscreen` uses a borderless window on the current display and `Windowed` restores the original window. For right-button camera motion and keyboard focus in borderless mode, use the macOS host from Duxel 0.7.17 or later. On macOS the player plays sound effects, music and incoming voice through Audio Queue Services. Microphone capture is unavailable on macOS.

Build Studio with `-p:DuxelRuntimeVersion=<version>` to select a host package. The default is 0.7.17. With this runtime, `GameScript.Show` stops advancing the local game clock when the host suspends drawing for a hidden window. Restoring the window resumes at the current tick. A server clock can continue to run independently. Build `Duxel.Game.Tests` against the same version and run `--live-clock` to check both a restored window and a slow visible frame.

## Studio projects

[Build a C# game with Studio and MCP](agent-games.md) for the full workflow. The [GameScript](../src/Duxel.Game.Content/Runtime/GameScript.cs) and [play-test](../src/Duxel.Game.Content/Runtime/GamePlayTest.cs) APIs ship in `Duxel.Game.Content` under the `Duxel.Game` namespace. Studio compiles only the required runtime sources into each player. The test driver is included solely in verification builds. The game does not need the YAML, glTF, MCP or editor assemblies at startup. Use a custom .NET project if your own imports or packages need additional build steps.

In 0.7.3, `GameScript.ContinuousRendering` defaults to true. Return false while idle to wait for input or a scheduled update. In `Draw`, use `ui.RequestFrameAt(ui.GetTime() + 0.1)` for a deadline 100 ms away. Switch VSync with `ui.SetVSync`. Pass the intervals between successful presentations in seconds to `GameFrameHistory`. It reports mean FPS and separate 95th and 99th percentiles for FPS and frame times. Call `Reset()` when changing modes.

## Display settings

In version 0.7.3, each `GameScript` owns a [GameDisplay](../src/Duxel.Game/Runtime/GameDisplay.cs). Set `Display.Mode` to `GameWindowMode.Windowed`, `FullWindow` (work area), or `Fullscreen` (entire current monitor). Bind `Display.CycleMode()` and `Display.VSync = !Display.VSync` to your own actions. The defaults are a window and VSync on. Switching does not change the monitor resolution or require exclusive GPU access. Windows restores the previous placement. On Linux, the X11 window manager handles maximization and fullscreen requests. In a custom screen, use `display.Bind(options)` before launch and call `display.Apply(ui)` on presentation passes. To collect performance data, enable `Display.CollectFrameMetrics` in `Start`.

From 0.7.2, `Display.TargetFrameRate` tells Duxel how many frames per second are enough. CPU and GPU use fall almost in proportion. You can change it during play. For example, use 60 while the player moves and 30 while the scene is calm. Duxel leaves out whole refreshes and never draws fewer frames than the target, so 60 gives 60 frames per second on a 60 Hz or 120 Hz display and 72 on a 144 Hz display. `0`, the default, draws at every refresh. [How Duxel spaces the frames](https://github.com/dimohy/Duxel/blob/main/docs/rendering.md#limit-the-frame-rate)

```csharp
public override void Draw(UiImmediateContext ui, UiRect viewport)
{
    Display.TargetFrameRate = _playerMoved ? 60 : 30;
    // ...
}
```

## Composing objects

[ObjectHierarchy](../src/Duxel.Game/Runtime/ObjectHierarchy.cs) composes transforms in parent order, independently of the order of the source nodes. Keep a stable object key for each mesh or cell. Only the rotor spins. The house moves the mill and both of its parts. The neighboring lamp stays put.

```csharp
var angle = MathF.PI / 4;
var pivot = new Vector3(0, 4, 0);
var tree = new ObjectHierarchy([
    new("house"), new("mill", "house"), new("tower", "mill"),
    new("rotor", "mill"), new("lamp")
]);
var poses = Enumerable.Repeat(Matrix4x4.Identity, tree.Count).ToArray();
poses[tree.IndexOf("house")] = Matrix4x4.CreateTranslation(3, 0, 0);
poses[tree.IndexOf("rotor")] = Matrix4x4.CreateRotationZ(angle, pivot);
tree.Compose(poses, poses);
```

Allocate buffers once and reset local transforms before each composition. Use the same world transforms for rendering and collision. The constructor rejects cycles, unknown parents and duplicate keys.

## Animating a group of blocks

Version 0.7.3 includes [MotionTrack](../src/Duxel.Game/Runtime/MotionTrack.cs). Keep the model at rest in its own coordinate space. Sample the track with the same clock as its state. A server can replicate only the start, phase and target. The client computes the transform locally, even when it joins late.

```csharp
var hinge = new MotionTrack(MotionPlayback.Switch, 650,
    pivot: new Vector3(0, 0, .5f), axis: Vector3.UnitY, radians: MathF.PI / 2);
var state = new MotionState(1000, Phase: 0, Enabled: false);
state = hinge.SetEnabled(state, 1500, true);
var transform = hinge.Transform(state, 1825);
movingBlocks.Draw(batch, transform * world);
```

Use `Switch` for reversible movement, `Loop` for constant speed and `PingPong` for a full round trip. Use `MotionTrack.Wrap` for repeated elements such as ripples or lights with different starting offsets. Times and `DurationMilliseconds` use milliseconds. Apply the transform to rendering and collision and reuse the original mesh.

## Time and input

- Keep the simulation in `IGameSimulation.Update`. Move by speed multiplied by `tick.DeltaSeconds`. Return `false` to end on that tick.
- In `UiScreen.Render`, call `GameInputMap.Read` on every pass with the view rectangle. Supply `GamepadDevice.Poll()` for optional controller input. Configure bindings through `GameInputMap.Keys`. After reading, return early when `!ui.IsPresentationPass`. This preserves a quick press and release in the same batch.
- Once per presented frame, call `GameSession.Advance` with elapsed seconds. Draw all cameras from the resulting state. [Moonlake](../samples/Duxel.Moonlake) shows two views of the same race. The defaults are 120 ticks per second and at most 16 steps per frame. `Clock.DroppedTicks` counts excess whole steps after a stall.
- Dispose the session when the screen closes. `Load` disposes the old simulation if it implements `IDisposable`. Replace worlds between frames.

## Record and replay

Save this as `Replay.cs` in the repository root and run `dotnet run --file Replay.cs`. The program loads [FirstSteps.yaml](../samples/scenes/FirstSteps.yaml), drives Pip for a second at 60 frames per second and replays at 30. It prints `120 ticks, 360 -> 480`. This example runs without a window.

```csharp
#:property TargetFramework=net11.0
#:property PublishAot=false
#:package Duxel.Game.Content@0.7.5

using System.Numerics;
using Duxel.Game;
using Duxel.Game.Content;

var document = SceneYaml.Parse(File.ReadAllText("samples/scenes/FirstSteps.yaml"));
GameScene Create() => document.Instantiate(new Dictionary<string, Func<SceneNode, GameBehavior>>
{
    ["Walk"] = _ => new Walk()
});
using var session = new GameSession(Create());
Vector2 Pip() => ((GameScene)session.Simulation).Find("Pip")!.WorldMatrix.Translation;
var start = Pip();
var tape = session.StartRecording();
for (int i = 0; i < 60; ++i)
    session.Advance(1.0 / 60, new GameInput(Move: Vector2.UnitX));
var end = Pip();

session.Load(Create(), tape);
for (int i = 0; i < 30; ++i)
    session.Advance(1.0 / 30);
if (!session.Finished || Pip() != end || end.X - start.X != 120)
    throw new InvalidOperationException("Replay diverged");
Console.WriteLine($"{tape.Count} ticks, {start.X} -> {end.X}");

sealed class Walk : GameBehavior
{
    public override void Update(GameObject entity, GameTick tick, GameInput input)
    {
        var local = entity.Transform;
        entity.Transform = local with { Position = local.Position + 120 * tick.DeltaSeconds * input.Move };
    }
}
```

Start recording before the first tick. Replay needs the same starting state, simulation rate and random seed. The tape stores inputs. If game logic consults a separate clock or an unseeded random generator, the result can differ.

### Trace motion and cue effects

Create one [`GameMotionHistory`](../src/Duxel.Game/Runtime/GameMotionHistory.cs) per tracked actor. In the draw callback, call `history.Submit(ui, pose)` with the input tick, drawn position, camera and optional `RemoteMotion.ServerMilliseconds`. Pass the renderer's frame metrics to `history.Record(metrics)` on the same thread. Inspect indexed frames or call `Read()`. Each successful presentation is matched once by draw ID. A displayed-sequence callback can lag behind. The trace cannot measure physical input latency. Mark teleports and origin changes. Set `ExpectedVelocity` only during constant-speed travel and keep `StopTarget` set until the stop ends. A missing interval or evicted start can leave the stop time unknown.

Use [`MotionCueCursor`](../src/Duxel.Game/Runtime/MotionCueCursor.cs) to catch effects between updates. Pass a `MotionTrack` and increasing millisecond offsets, then call `Start(state)` and `Advance(nowMilliseconds, emit)`. Repeating tracks use the end of a cycle for the wrap. Supply a join time to skip earlier events. The default maximum age is 250 ms. Call `Cancel()` when interrupted. Keep rewards and damage on the server.

### Switch scenes and update regions

In 0.7.5, [`RegionWorkQueue`](../src/Duxel.Game/Runtime/RegionWorkQueue.cs) accepts a complete snapshot per key. Use a single key for the entire scene or one key per affected region. Return a task promptly from the preparation callback. Attach a resource with an independent lifetime on the render thread. The queue releases disposable preparation data after use.

Call `Request` on that thread, then `Process(budget)` each frame. The budget caps starts and completions separately. Occlusion comes first, followed by visible and background work. A newer snapshot supersedes older work. Draw `Visible(key)` during a load or after an error. Only `Current(key)` can supply current collision and selection data. Inspect `LastError(key)`, retry with a fresh request and call `Remove(key)` when leaving a region. On shutdown, poll `TryClose()` on the render thread until it returns true before disposing the queue and renderer. See [scene and grid tests](../tests/Duxel.Game.Tests/RegionTests.cs).

## Scenes and assets

Use `SceneYaml.Parse` to validate a document. Give objects unique names and declare a parent before its children. Transform keys use seconds, and rotation in the file uses degrees. `Transform2D` uses radians. `SceneDocument.Instantiate` creates a 2D hierarchy and resolves behavior names through the caller's factories. `GameBehavior` receives `Enter`, `Update` and `Exit`. The application supplies drawing, animation sampling and gameplay rules. See [the Studio games](../tools/Duxel.GameStudio.Shared/Games) for examples.

`SceneEditor` supports undo, redo, save and reopen. Paths for textures, models and sounds are relative to the scene folder. Keep them below that folder, without `..`. Use `SceneEditor.Open` to reopen a file for editing so changes made on disk can be detected before saving.

## Voxel worlds

Use [VoxelWorld](../src/Duxel.Game/Voxels/VoxelWorld.cs) from `Duxel.Game` for solid blocks. Coordinates are integers. Y points up. The world allocates 16 × 16 × 16 chunks on demand, including at negative coordinates. The palette has 1 to 255 materials. Zero denotes air.

```csharp
using Duxel.Core;
using Duxel.Game;

var world = new VoxelWorld([new VoxelMaterial(new UiColor(67, 166, 106))]);
for (int z = 0; z < 16; z++)
    for (int y = 0; y < 16; y++)
        for (int x = 0; x < 16; x++)
            world[x, y, z] = 1;

var mesh = world.GetMesh(new VoxelCoord(0, 0, 0));
Console.WriteLine($"{world.BlockCount} blocks, {mesh.Faces} faces, {mesh.Quads} quads");
```

This solid chunk prints `4096 blocks, 1536 faces, 6 quads`. The [mesher](../src/Duxel.Game/Voxels/VoxelMesher.cs) skips internal faces and combines adjacent faces of the same material and orientation into rectangles. Patterns with holes or different materials need more quads. The renderer uses opaque vertex colors. You can specify separate top, side and bottom colors.

- Call `world.Draw(batch)` inside `MeshBatch.Begin` and `End`. The camera and shadow passes determine visibility before mesh generation. Changes invalidate the edited chunk and any neighboring chunk with an affected face. Inspect `RebuiltChunks`, `Faces` and `Quads` in the returned statistics.
- [Raycast](../src/Duxel.Game/Voxels/VoxelPicking.cs) reports the first solid cell. Clear `hit.Cell` or place a block at `hit.Adjacent` when the normal is nonzero. [MoveBox](../src/Duxel.Game/Voxels/VoxelCollision.cs) slides a box along the terrain. Supply a non-overlapping center, half extents and displacement, all in the grid's local coordinates.
- [Save and Load](../src/Duxel.Game/Voxels/VoxelStorage.cs) use a run-length encoded DXV1 stream and leave it open. The default load budget is 16,384 chunks. Streaming, transparent fluids and multiplayer synchronization are up to the game.

See [Tidekeep's rules](../samples/Studio/voxel/Scripts/Game.cs) and [how to edit a world through MCP](agent-games.md#create-voxel-terrain).

## Graphics and audio

See [proximity voice and game audio](voice.md) for input device selection, distance attenuation, effects and music changes.

| Component | Usage |
| --- | --- |
| `SpriteBatch`, `TextureStore`, `TileMap` | Cache images, draw visible tiles and sprites, and check collisions when moving. Create and release textures during a presentation pass. |
| `PhysicsWorld2D` | Simulate circles, rotated boxes and sensors at fixed intervals. See [Starfall Circuit](../tools/Duxel.GameStudio.Shared/Games/MarbleGame.cs). |
| `Camera3D`, `MeshBatch` | Use a right-handed world with +Y up. Reuse immutable mesh geometry across frames. Group instances by geometry and material. Use projection or a picking ray to connect the camera to the UI. |
| `Lighting3D` | Set the sun, fog, shadows and effects of a `MeshBatch`. For many lamps and rooms, add a [light grid](#light-a-world-with-lamps-and-rooms). |
| `GltfModel` | Load triangle meshes from `.gltf` or `.glb`. Use PNG, JPEG or single-frame WebP (`EXT_texture_webp`) for embedded or external textures. Each texture can contain up to 16,777,216 pixels. Call `CreatePose()` for each animated actor. A skin supports up to 256 joints and four influences per vertex. Use [OPAQUE or MASK materials](https://registry.khronos.org/glTF/specs/2.0/glTF-2.0.html#alpha-coverage). The importer rejects BLEND. Update the same pose each frame. Skinning and alpha masks also affect the shadow map. |
| `SoundClip`, `AudioMixer`, `GameAudioDevice` | Mix mono or stereo WAV clips with 8/16/24/32-bit PCM or 32-bit float samples. The output device uses WaveOut on Windows or PulseAudio on Linux. Dispose devices when finished. |

## Reuse drawing data across frames

- [SpriteBatch](../src/Duxel.Game/Graphics/SpriteBatch.cs) groups consecutive sprites that use the same texture. It passes rotated images through `AddSpriteQuadInstances` too. The GPU expands the triangles in input order, preserving transparent overlaps.
- Keep a [TileLayer](../src/Duxel.Game/Graphics/TileLayer.cs) with your map and call `Draw(camera)` each frame. Chunks default to 16 × 16 tiles. Editing a tile invalidates its chunk. Panning reuses the overlapping chunks. Call `Invalidate()` after changing a palette or painter setting. Check `Rebuilt`, `Reused` and `ResidentChunks` to see how much work the layer did.
- [ParticleField2D](../src/Duxel.Game/Graphics/ParticleField2D.cs) keeps positions on the GPU. Call `Draw(camera, deltaSeconds)` for each camera. They share one simulation step per frame. Pass zero while paused. Each step advances decorative effects by at most 50 ms. Particle collisions default to off. Dispose of tile layers and particle fields with the scene.
- [MeshBatch](../src/Duxel.Game/Graphics3D/MeshBatch.cs) uses `SubmitMeshBuffer` for instances that share geometry, texture and pose. The frame takes the instance data and leaves the buffer ready for the next group. Set the shadow region with `Lighting3D.SunShadows`. Objects inside that volume can cast shadows from outside the camera view. For a separate planar projection, use `MeshBatch.Shadow`.
- `MeshBatch` sends each object only to the passes that need it. The shadow map skips an object whose shadow cannot reach the picture, and the color pass skips one that only casts a shadow. With `NearestFirst = true`, `End` also draws the nearest groups first, so the GPU does not shade surfaces that are covered later. Groups with a texture cutout follow the solid ones, and projected shadows keep the call order. Compare the pictures before you keep this setting. Where two surfaces lie in exactly the same plane, the order decides which one shows.

## Light a world with lamps and rooms

From 0.7.3, set `Lighting3D.LightGrid` to light the meshes of a `MeshBatch` with a [light grid](https://github.com/dimohy/Duxel/blob/main/docs/light-grid.md). The grid keeps the light of lamps and rooms and the view of the sky in cells around the viewer. A new lamp changes only the cells near it. Dusk and weather change a few values of `UiLightGridView`, so no chunk needs new vertex colors.

- To spread the light of a lamp, copy the blocks around it with [`VoxelWorld.CopyTo`](../src/Duxel.Game/Voxels/VoxelWorld.cs). It reads a whole box at once, and another thread can then work on the copy.
- `UiMeshShader.Unlit` materials keep their color. Use them for the glass of a lamp.
- `MeshBatch.End` for an offscreen surface draws the same light on the CPU. `FilmPainter` does not support a grid.

### Water and animated meshes

Use [`EnvironmentFrame3D`](../src/Duxel.Game/Graphics3D/EnvironmentFrame3D.cs) to sample sun, moon, wind, wave time and the regional origin once. Supply a separate shadow direction to reuse the shadow map while the sun moves. Build water vertices with `WaterUv(localXZ)` and use `Water(color, fullStrengthSpeed)`. The origin wraps every 32 metres. `Lighting(settings)` keeps the existing shadow map and updates the sky direction.

Check `Material3D.SupportsWater` for glints. If `Material3D.SupportsReflectiveWater` is available, supply the texture from Core's `UiWaterReflection` to `ReflectiveWater(color, fullStrengthSpeed, texture)`. Use its quad in fixed scene coordinates. That patch has normalized UVs. Submit transparent layers from back to front. Where the reflection texture is transparent, the near surface has the same wave motion as plain water at the same world XZ. Set the horizon color even when direct sunlight is weak.

To move a floating object, call `material.TrySampleWater(frame.WaterUv(localXZ), out float height, out Vector3 normal)` on the material returned by `frame.Water(...)`. Add the height in metres to the still level and use the normal for tilt. The sample uses the material's strength and phase. Both `ReflectiveWater` and `RefractiveWater` take world XZ directly for this query. If the runtime lacks `Material3D.SupportsWaterHeight`, the call returns false, zero height and an upward normal.

For a wake, build one [`WaterDisturbance3D`](../src/Duxel.Game/Graphics3D/WaterDisturbance3D.cs) per simulation time and share it across patches and floating objects. `WaterImpulse3D(Center, Height, Radius, Age, Speed, Lifetime)` takes a fixed scene XZ centre, signed height and initial half-width in metres, age in seconds, radial speed in metres per second and lifetime in seconds. Leave past centres in place while the emitter moves. On a change of origin, shift the centres and the mesh translation together.

```csharp
var surface = original;
var material = frame.Water(tint, fullStrengthSpeed);
#if DUXEL_DISTURBED_WATER
if (Material3D.SupportsDisturbedWater)
{
    var field = new WaterDisturbance3D(impulses);
    surface = field.Deform(original, translation);
    if (!ReferenceEquals(surface, original))
        material = Material3D.DisturbedWater(tint, material.Roughness, frame.WavePhase);

    var sceneXZ = localXZ + translation;
    if (material.TrySampleWater(frame.WaterUv(sceneXZ), field, sceneXZ, out var height, out var normal))
        PlaceFloat(level + height, normal);
}
#endif
```

In this one-patch example, `PlaceFloat` positions the object in your application. Move field construction outside the loop for multiple patches. `Deform` takes the original level rectangles and an XZ translation. Store each rectangle's four vertices in order from minimum XZ along +Z, +X, then −Z, with indices `012, 023`. Use continuous metre UVs. The default spacing is 0.125 m. Flat gaps stay coarse and untouched geometry can be reused. For custom grids use `field.Displace(vertex, translation, refractive: true)` with `RefractiveWater` to adjust a positive bed depth as well.

The desktop and web templates in Studio 0.7.5 set `DUXEL_DISTURBED_WATER` for runtime versions 0.7.17 and later. Check `SupportsDisturbedWater` with the loaded Core as well. In a standalone project, enable the symbol when building against a Game assembly that contains these APIs. An older runtime can keep the original mesh and material.

When `Material3D.SupportsRefractiveWater` is true, draw a subdivided horizontal grid with `frame.RefractiveWater(color, fullStrengthSpeed, bed)`. Set the vertex UVs to the depth in metres below still water and a wave multiplier from 0 at a fixed bank to 1 in open water. Supply a separate premultiplied RGBA8 view of submerged objects from the same camera. Clear texels preserve the background. The grid moves vertically and refracts this view. Older runtimes ignore the texture and draw a still sheet.

For a crowd of differently posed instances, set `MeshBatch.BatchPoses = true` when `MeshBatch.SupportsPoseBatching` is true. The default keeps separate poses. The latest Core and renderer can draw compatible opaque or cutout instances together. Leave each joint array unchanged until `End`. Reuse the same array for identical poses. Compare shadows, frame times and uploads with separate draws using the [pose tests](../tests/Duxel.Game.Tests/PoseBatchTests.cs).

## Save effects with a scene

[SceneEffects](../src/Duxel.Game/Graphics/SceneEffects.cs) stores the settings independently of camera matrices. Older scenes can omit `effects`. Try these top-level settings in a Windpost scene.

```yaml
effects:
  sunAngle: 35
  pointIntensity: 0.7
  shadowResolution: 512
  exposure: 0.15
  vignette: 0.2
```

Choose 256, 512, 1024 or 2048 for `shadowResolution`. Use `shadows: false` or `postProcessing: false` to disable individual passes. For 2D, use `night` and `edgeShade`. Grove also uses `particles`, `particleCount` (0–512), `particleSize` and `particleSpeed`. Call `SceneEditor.SetEffects` to record an undoable change. The writer saves only settings that differ from the defaults. [Edit effects in Studio](studio.md#edit-effects).

## Verification

Run these commands from the root. The first test run covers logic, scene round trips, replay and editor input. The second also opens a native window, checks rendered pixels and sends silent audio to an output device. It needs Vulkan, a desktop session and audio output. On Linux use X11 or Xwayland and `libpulse-simple.so.0`. `--gpu-loops` and `--gpu-rays` run without a window and compare [loops and rays on the graphics adapter](gpu-loops.md) with the CPU. `--mesh-scenes` draws small 3D scenes and checks that leaving out hidden objects and shadows keeps every pixel.

```sh
dotnet build Duxel.Game.slnx -c Release -warnaserror
dotnet run --project tests/Duxel.Game.Tests -c Release
dotnet run --project tests/Duxel.Game.Tests -c Release -- --graphics --audio
dotnet run --project tests/Duxel.Game.Tests -c Release -- --gpu-loops
dotnet run --project tests/Duxel.Game.Tests -c Release -- --gpu-rays
dotnet run --project tests/Duxel.Game.Tests -c Release -- --mesh-scenes
dotnet run --project tools/Duxel.GameStudio -c Release -- --verify artifacts/check
dotnet run --project tools/Duxel.GameStudio -c Release -- --benchmark 1800 --scene City
dotnet run --project tools/Duxel.GameStudio -c Release -- --benchmark 1800 --scene Windpost
```

Give `--verify` a new or empty directory. It writes five YAML files, an editor and play PNG per template, and `result.txt`. Inspect the images as well as the test results. Benchmark runs warm up for 60 frames and accept 120 to 10,000 measured presentations. City also posts key taps to its own window. Timing ends at the presentation call and excludes display scanout. Compare runs with the same driver, window size, rendering settings and workload.

To keep the editor window open, run with `--scene Windpost` alone. The `--verify` command renders both modes for each scene and exits automatically. [DuxelFrameCapture](https://github.com/dimohy/Duxel/blob/main/src/Duxel.App/DuxelFrameCapture.cs) reads RGBA pixels from the app's Vulkan frame and saves them as PNG. Other windows and the desktop are outside the capture.

### Check the renderer and WebP packages

Use PowerShell 7.4 or later and a new output directory. The [rendering checks](../tests/Test-Rendering.ps1) build the solution in Release mode, test external glTF and embedded GLB WebP textures with alpha, inspect the packaged codec DLLs and license, and run the CPU film tests when a font is available.

```powershell
./tests/Test-Rendering.ps1 -OutputDirectory ./artifacts/render-check
```

On Windows the script uses Malgun Gothic if installed. Elsewhere pass a font file with `-Font`. Use `-Blender` for the Blender executable and `-Oidn` for the Open Image Denoise library, or set `DUXEL_BLENDER` and `DUXEL_OIDN`. The script also looks for Blender on PATH. Use `-SkipGpu` to run without GPU tests. Each entry in `results.json` reports `passed`, `failed` or `skipped`. A missing optional dependency skips that check. An invalid path you supply fails it. Add `-RequireAll` to fail on skips as well.

For an existing Release build, use `-NoBuild` and pass the original `--artifacts-path` as `-ArtifactsPath` if you used one. For packages alone, run `./tests/Test-StudioMcp.ps1 -Output ./artifacts/package-check -PackagesOnly`.
