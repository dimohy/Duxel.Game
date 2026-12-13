# Using Duxel.Game from C#

[한국어](runtime.ko.md) · [Package list](../README.md#pick-a-package) · [Game Studio](studio.md)

## First game

Run `dotnet run --file samples/fba/LightTrail.cs` from the repository root with .NET 11. Use the arrow keys or WASD to collect five lights and **R** to start again. [LightTrail.cs](../samples/fba/LightTrail.cs) contains the simulation, an interactive camera view and the desktop entry point.

For a project, reference `Duxel.Game` and the relevant desktop host (`Duxel.Windows.App`, `Duxel.Linux.App` or both). Use version 0.4.782 throughout. Add `Duxel.Game.Content` for scene files and glTF, or `Duxel.Scenes` to embed [Moonlake or Windpost](../src/Duxel.Scenes). The Duxel Gallery references the runtime and scenes directly. The game libraries depend on the UI host, so a normal Duxel app can omit all game packages.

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
#:package Duxel.Game.Content@0.4.782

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

## Scenes and assets

Use `SceneYaml.Parse` to validate a document. Give objects unique names and declare a parent before its children. Transform keys use seconds, and rotation in the file uses degrees. `Transform2D` uses radians. `SceneDocument.Instantiate` creates a 2D hierarchy and resolves behavior names through the caller's factories. `GameBehavior` receives `Enter`, `Update` and `Exit`. The application supplies drawing, animation sampling and gameplay rules. See [the Studio games](../tools/Duxel.GameStudio.Shared/Games) for examples.

`SceneEditor` supports undo, redo, save and reopen. Paths for textures, models and sounds are relative to the scene folder. Keep them below that folder, without `..`. Use `SceneEditor.Open` to reopen a file for editing so changes made on disk can be detected before saving.

## Graphics and audio

| Component | Usage |
| --- | --- |
| `SpriteBatch`, `TextureStore`, `TileMap` | Cache images, draw visible tiles and sprites, and check collisions when moving. Create and release textures during a presentation pass. |
| `PhysicsWorld2D` | Simulate circles, rotated boxes and sensors at fixed intervals. See [Starfall Circuit](../tools/Duxel.GameStudio.Shared/Games/MarbleGame.cs). |
| `Camera3D`, `MeshBatch` | Use a right-handed world with +Y up. Reuse immutable mesh geometry across frames. Group instances by geometry and material. Use projection or a picking ray to connect the camera to the UI. |
| `GltfModel` | Load triangle meshes from `.gltf` or `.glb`. Call `CreatePose()` for each animated actor. A skin supports up to 256 joints and four influences per vertex. Use [OPAQUE or MASK materials](https://registry.khronos.org/glTF/specs/2.0/glTF-2.0.html#alpha-coverage). The importer rejects BLEND and morph targets. Shadows use planar projection. |
| `SoundClip`, `AudioMixer`, `GameAudioDevice` | Mix mono or stereo WAV clips with 8/16/24/32-bit PCM or 32-bit float samples. The output device uses WaveOut on Windows or PulseAudio on Linux. Dispose devices when finished. |

## Verification

Run these commands from the root. The first test run covers logic, scene round trips, replay and editor input. The second also opens a native window, checks rendered pixels and sends silent audio to an output device. It needs Vulkan, a desktop session and audio output. On Linux use X11 or Xwayland and `libpulse-simple.so.0`.

```sh
dotnet build Duxel.Game.slnx -c Release -warnaserror
dotnet run --project tests/Duxel.Game.Tests -c Release
dotnet run --project tests/Duxel.Game.Tests -c Release -- --graphics --audio
dotnet run --project tools/Duxel.GameStudio -c Release -- --verify artifacts/check
dotnet run --project tools/Duxel.GameStudio -c Release -- --benchmark 1800 --scene City
dotnet run --project tools/Duxel.GameStudio -c Release -- --benchmark 1800 --scene Windpost
```

Give `--verify` a new or empty directory. It writes five YAML files, an editor and play PNG per template, and `result.txt`. Inspect the images as well as the test results. Benchmark runs warm up for 60 frames and accept 120 to 10,000 measured presentations. City also posts key taps to its own window. Timing ends at the presentation call and excludes display scanout. Compare runs with the same driver, window size, rendering settings and workload.
