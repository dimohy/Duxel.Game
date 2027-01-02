# Duxel.Game

[한국어](https://github.com/dimohy/Duxel.Game/blob/main/README.ko.md) · [Studio MCP](https://github.com/dimohy/Duxel.Game/blob/main/docs/agent-games.md) · [Game Studio guide](https://github.com/dimohy/Duxel.Game/blob/main/docs/studio.md) · [C# guide](https://github.com/dimohy/Duxel.Game/blob/main/docs/runtime.md) · [Duxel](https://github.com/dimohy/Duxel)

Duxel.Game is a C# engine for 2D and 3D games on Windows and Linux. Use **Duxel Studio** to edit a scene, write C# gameplay and run the game. An AI agent can use the same projects through MCP. Try a voxel island or a circuit puzzle, then export a NativeAOT player.

**[Water and wakes in 0.7.5](docs/runtime.md#water-and-animated-meshes)** · Set the wind once per frame, reflect the shore and sample the water height to keep a boat or buoy on the waves.

**[Make a film with Blender and MCP](docs/film.md)** · Use Studio 0.7.5. Inspect a walk from any angle, render a short clip and replace the audio without redrawing the film.

**[Play in a browser](docs/web.md)** · Open a project in [Studio 0.7.5](https://www.nuget.org/packages/Duxel.GameStudio/0.7.5) and choose **Web**. Web export requires Windows x64 and the .NET 11 wasm-tools workload. Players use native WebAssembly with WebGPU or WebGL 2. Join Windows players in the same world in [Moatteul](https://moa.slogs.dev/play/).

![Duxel.Game cover illustration of a Windpost glider carrying mail through a golden ring toward a floating island](https://raw.githubusercontent.com/dimohy/Duxel.Game/main/docs/images/duxel-game.png)

[C# projects and MCP](#make-a-c-game) · [Four games and a blank scene](#four-games-and-a-blank-scene) · [Repository examples](#run-from-this-repository) · [Gallery examples](#explore-the-duxel-gallery) · [Packages](#pick-a-package)

## Try the editor

<img src="https://raw.githubusercontent.com/dimohy/Duxel.Game/main/tools/Duxel.GameStudio/Assets/Studio.png" width="56" height="56" alt="Duxel Studio icon">

Install the .NET 11 SDK and a Vulkan driver. On Linux, use X11 or Xwayland, DejaVu fonts and, for sound, the PulseAudio client library (`libpulse0` on Ubuntu) and a compatible audio server. Install Game Studio once in a writable folder. The tool includes the editable scenes and C# starter projects.

```sh
dotnet tool install Duxel.GameStudio --version 0.7.5 --tool-path ./.tools
./.tools/duxel-studio
```

1. Game Studio opens **Lantern Grove**. Select **Pip** on the left and drag an arrow to change the starting position. Press **Ctrl+Z** to undo the move.
2. Press **F5** to play, **P** to pause or resume and **R** to restart. Press **Esc** to return to editing.
3. Save your scene as YAML with **Ctrl+S**. Game Studio plays a copy. Collecting stars or building houses in play mode leaves the saved scene unchanged. Press **Ctrl+N** in the editor to pick another game.

Adjust lighting and color in **Effects**. While playing, click **Apply** to keep a preview in the editable scene. Expand **Profiler** to inspect frame times, memory and draw counts. [Edit effects and compare frame costs](https://github.com/dimohy/Duxel.Game/blob/main/docs/studio.md#edit-effects).

## Make a C# game

Press **Ctrl+N** in Duxel Studio and choose a C# project, or create one from your terminal. Each command needs an unused project folder. Use **Ctrl+O** to reopen a project. Studio keeps the scene, C# code, assets and test inputs together.

```sh
./.tools/duxel-studio --new Games/Tidekeep --starter voxel
./.tools/duxel-studio --project Games/Tidekeep
```

| [Tidekeep](https://github.com/dimohy/Duxel.Game/tree/main/samples/Studio/voxel) · `voxel` | [Signal Garden](https://github.com/dimohy/Duxel.Game/tree/main/samples/Studio/relay) · `relay` |
| --- | --- |
| ![Voxel island with a lighthouse, a landing stage and a row of block materials](https://raw.githubusercontent.com/dimohy/Duxel.Game/main/docs/images/tidekeep.png) | ![The sun, a grid of rotating wires and an unlit lamp](https://raw.githubusercontent.com/dimohy/Duxel.Game/main/docs/images/signal-garden.png) |
| Drag with the right button to look around. Click to remove a block and right-click to place one. **X** switches to walking. **Space** jumps. **F5** saves the island and **F9** restores it. In a browser, **F8** saves. | Connect the sun to the lamp. Click a tile to turn it, or select one with the arrows and press **Space**. **R** resets the circuit. |

### Host an online game

Run the [Duxel.Game server](docs/server.md) as a separate process for each game. It handles QUIC and backups, stores state in RocksDB and writes map pages to region files.

### Emberwatch · survival

Create [Emberwatch](samples/Studio/survival) with the `survival` starter, or open its example folder in Studio.

```sh
dotnet run -c Release --project tools/Duxel.GameStudio -- --new Games/Emberwatch --starter survival
dotnet run -c Release --project tools/Duxel.GameStudio -- --project Games/Emberwatch --play
```

Left-click to gather six blocks. Right-click to build three and keep three supplies for the beacon. Press **P** to skip to sunset once ready. Survive until dawn. **F5** saves and **F9** restores the island. In a browser, **F8** saves. The [MCP guide](docs/agent-games.md) shows how to play one tick at a time and compare screenshots with `game_play` and `game_replay`.

### Start from scratch

Use `--starter blank` for a [minimal game](https://github.com/dimohy/Duxel.Game/tree/main/samples/Studio/blank). Write the rules in `Scripts/Game.cs`. Choose **Run** for the live player, **Test** to replay `playtest.json` or **NativeAOT** to compile for the current platform. Copy the whole output folder to distribute the game.

### Connect an AI agent

In the **Game** tab, choose **MCP** to copy the client settings. The default lets the agent inspect and edit projects. In a trusted workspace, enable local C# execution to build, run tests, inspect a frame and publish. The command below starts a stdio server for the client.

```sh
./.tools/duxel-studio --mcp --workspace ./Games --allow-code
```

[Create a project, check edits before saving and build a NativeAOT player](https://github.com/dimohy/Duxel.Game/blob/main/docs/agent-games.md) · [See the C# editor](https://raw.githubusercontent.com/dimohy/Duxel.Game/main/docs/images/studio-script.png)

## Four games and a blank scene

The headings below match the **New scene** menu (**Ctrl+N**). Run any command in the folder where you installed the tool. With `--play` the game opens on its own and **Esc** exits. Omit `--play` to edit the scene.

| [Lantern Grove](https://github.com/dimohy/Duxel.Game/blob/main/tools/Duxel.GameStudio.Shared/Games/GroveGame.cs) · 2D adventure | [Starfall Circuit](https://github.com/dimohy/Duxel.Game/blob/main/tools/Duxel.GameStudio.Shared/Games/MarbleGame.cs) · Physics puzzle |
| --- | --- |
| ![Editing Pip’s starting position beside the bridge in Lantern Grove](https://raw.githubusercontent.com/dimohy/Duxel.Game/main/docs/images/grove-editor.png) | ![Three stars and a locked gate in the lower right of the marble board](https://raw.githubusercontent.com/dimohy/Duxel.Game/main/docs/images/starfall-play.png) |
| Light four beacons on both sides of the river, then return to the cabin. Move with **WASD** or the arrow keys. Hold **Space** to run. | Roll the marble through all three stars, then reach the gate at the bottom right. Tilt the board with **WASD** or the arrow keys, or hold the left mouse button to roll toward the pointer. Brake with **Space** to avoid the red holes. |
| `./.tools/duxel-studio --scene Grove --play` | `./.tools/duxel-studio --scene Marble --play` |

| [Tidepool Bay](https://github.com/dimohy/Duxel.Game/blob/main/tools/Duxel.GameStudio.Shared/Games/CityGame.cs) · City builder | [Windpost](https://github.com/dimohy/Duxel.Game/blob/main/tools/Duxel.GameStudio.Shared/Games/WindpostGame.cs) · 3D flight |
| --- | --- |
| ![The town square, solar panels and building tools in Tidepool Bay](https://raw.githubusercontent.com/dimohy/Duxel.Game/main/docs/images/tidepool-play.png) | ![Aster approaching a mail ring between floating islands](https://raw.githubusercontent.com/dimohy/Duxel.Game/main/docs/images/windpost-play.png) |
| Reach 100 residents in 30 days. Try adding shops and solar panels beside roads connected to the plaza. Press **Q/E** to cycle tools. Click to build and right-click to clear. Pan with **WASD** and zoom with the wheel. | Fly Aster along a route of eight mail rings. Three misses end the flight. Steer with **WASD**, the arrow keys or a mouse drag. Hold **Space** to boost. |
| `./.tools/duxel-studio --scene City --play` | `./.tools/duxel-studio --scene Windpost --play` |

For a blank 2D scene, select **Untitled** in **New scene** or use `Canvas` on the command line. Click **Scout** under **Assets** at the bottom left. Press **F5** and move the character with the arrow keys. The [Game Studio guide](https://github.com/dimohy/Duxel.Game/blob/main/docs/studio.md) suggests edits for each game and lists keyboard shortcuts.

```sh
./.tools/duxel-studio --scene Canvas
```

## Run from this repository

Install the .NET 11 SDK specified in `global.json` and open PowerShell at the root of your [checkout](https://github.com/dimohy/Duxel.Game). This branch uses Duxel 0.7.17. Follow the [local package setup](docs/film.md#prepare-the-source-build) if your feed does not have that version.

```powershell
dotnet run --project tools/Duxel.GameStudio -c Release
```

The examples below have their own launch commands. They do not appear in the editor’s **New scene** menu.

### [First Steps](https://github.com/dimohy/Duxel.Game/blob/main/samples/scenes/FirstSteps.yaml) · YAML scene

```sh
dotnet run --project tools/Duxel.GameStudio -c Release -- --scene samples/scenes/FirstSteps.yaml
```

Select **Pip → Lantern** and scrub the timeline from 0 to 4 seconds. Press **F5** and walk with the arrow keys. The lantern bobs up and down as it follows Pip.

### [Moonlake](https://github.com/dimohy/Duxel.Game/blob/main/samples/Duxel.Moonlake/Program.cs) · Boat race

```sh
dotnet run --project samples/Duxel.Moonlake -c Release -- --split
```

Steer through eight pairs of buoys with the pointer or the left and right arrow keys. After the finish, press **R** to replay the race or click to race again.

`--split` shows one race on a chart on the left and through a chase camera on the right. Replace it with `--2d` or `--3d` for just one view. Omit the entire `-- --split` suffix for a panorama of the lake.

### [Light Trail](https://github.com/dimohy/Duxel.Game/blob/main/samples/fba/LightTrail.cs) · One-file C# game

```sh
dotnet run --file samples/fba/LightTrail.cs
```

Move the mint green gem with **WASD** or the arrow keys. Collect the gem marked by the gold ring each time. After the fifth gem you’ll see your time. Press **R** to restart.

| Moonlake · One race, two views | Light Trail · Follow the gold ring |
| --- | --- |
| ![An overhead chart on the left and a view from behind the boat on the right](https://raw.githubusercontent.com/dimohy/Duxel.Game/main/docs/images/moonlake-split.png) | ![The mint green gem at the center of the grid and the first target at the top left](https://raw.githubusercontent.com/dimohy/Duxel.Game/main/docs/images/light-trail.png) |

### [Lantern Lake](https://github.com/dimohy/Duxel.Game/blob/main/samples/fba/LanternLake.cs) · C# loop on the graphics adapter

```sh
dotnet run --file samples/fba/LanternLake.cs
```

One C# loop calculates every pixel of a night lake. Press **Space** to switch between the graphics adapter and the CPU and compare the time per picture. [Move your own loops](docs/gpu-loops.md) the same way.

### [Mountain pass](samples/Duxel.Film) · Film

Run `dotnet run --project samples/Duxel.Film -c Release -- preview artifacts/first-still 86` to render the walker at frame 86 in a fresh output directory. Follow the [film guide](docs/film.md) to change the camera, export a clip or remix its audio. The included GLB works without Blender.

## Explore the Duxel Gallery

[Run Gallery on Windows or Linux](https://github.com/dimohy/Duxel/blob/main/README.md#run-the-gallery). NuGet restores both `Duxel.Game` and `Duxel.Scenes` with Gallery.

- **Combined examples → Moonlake** lets you watch a perfect run or race the boat yourself. Switch cameras during the race.
- **Rendering experiments → Windpost 3D** lets you drag the sky to orbit the windmill. Turn off **Turn windmill** and compare **Cast shadows**, **Point light** and **Post-processing** separately. To fly the route yourself, select **Windpost** in Game Studio and press **F5**.
- In **Rendering experiments → Sprite throughput**, select 4,096 stars and enable **GPU instancing** to compare the CPU cost of building the same scene two ways.

![Windpost 3D with shadows, point lighting and post-processing in the English Gallery](https://raw.githubusercontent.com/dimohy/Duxel.Game/main/docs/images/gallery-windpost.png)

See the [Gallery guide](https://github.com/dimohy/Duxel/blob/main/docs/game.md#play-the-gallery-examples) to explore shadows and open the example source files.

## Pick a package

| NuGet | Use it for |
| --- | --- |
| [Duxel.Game](https://www.nuget.org/packages/Duxel.Game/0.7.5) | Fixed-step simulation, recording and replay, gamepads, 2D physics, sound, sprites, cameras, 3D meshes and voxel worlds |
| [Duxel.Game.Content](https://www.nuget.org/packages/Duxel.Game.Content/0.7.5) | C# scripts, play tests, editable YAML scenes, glTF 2.0 meshes and skeletal animation |
| [Duxel.Scenes](https://www.nuget.org/packages/Duxel.Scenes/0.7.5) | Reusable scenes including the Moonlake race and the Windpost islands |
| [Duxel.GameStudio](https://www.nuget.org/packages/Duxel.GameStudio/0.7.5) | .NET 11 editor, MCP server, player and NativeAOT export |
| [Duxel.Game.Server](https://www.nuget.org/packages/Duxel.Game.Server/0.7.5) | A QUIC server per game, browser connections and persistent storage |
| [Duxel.GameHost](https://www.nuget.org/packages/Duxel.GameHost/0.7.5) | Run a game module in the .NET 11 server host |

Duxel.Game, Studio, GameHost and the samples require .NET 11 and use the net11.0 assets from Duxel. Reference `Duxel.Windows.App`, `Duxel.Linux.App` or both in a desktop game. The solution builds the game libraries under `src` and restores the Duxel hosts from NuGet. Light Trail uses the package versions pinned at the top of its file.

```sh
dotnet build Duxel.Game.slnx -c Release
dotnet run --project tests/Duxel.Game.Tests -c Release
```

See the [C# guide](https://github.com/dimohy/Duxel.Game/blob/main/docs/runtime.md) for a [record and replay example](https://github.com/dimohy/Duxel.Game/blob/main/docs/runtime.md#record-and-replay) that runs without a window and for [graphics and audio checks](https://github.com/dimohy/Duxel.Game/blob/main/docs/runtime.md#verification).

## Version history

- [0.7.5](https://www.nuget.org/packages/Duxel.Game/0.7.5) uses Duxel 0.7.17. [Water and wakes](docs/runtime.md#water-and-animated-meshes) share wave timing with floating objects. Meshes can share a draw call across poses.
  - [Track motion and trigger effects](docs/runtime.md#trace-motion-and-cue-effects) between updates. Use `RegionWorkQueue` to replace part of a scene while the current scene remains visible.
  - [Studio and MCP](docs/agent-games.md#identify-the-studio-and-player-builds) report the assemblies used to build a player. A minimized desktop player can process control requests while its local clock is paused.
  - The [server](docs/server.md) can replay a recorded response when a client retries a request. Film rendering supports WebP textures and improved highlights on brushed surfaces.
- [0.7.4](https://www.nuget.org/packages/Duxel.Game/0.7.4) uses Duxel 0.7.11. Web players use WebAssembly SIMD for camera, mesh and voxel transforms. Players exported by Studio read the scene and release metadata directly as UTF-8 bytes.
- [0.7.3](https://www.nuget.org/packages/Duxel.Game/0.7.3) uses Duxel 0.7.2. `Lighting3D.LightGrid` lights a world with [lamps, rooms and the visible sky](docs/runtime.md#light-a-world-with-lamps-and-rooms) from cells that the graphics adapter reads, so dusk and new lamps repaint no mesh. `VoxelWorld.CopyTo` reads a box of blocks at once.
- [0.7.3](https://www.nuget.org/packages/Duxel.Game/0.7.3) uses Duxel 0.7.2. It moves work from the CPU to the graphics adapter and leaves out work that nobody sees.
  - `Gpu.For` [runs C# loops on the graphics adapter](docs/gpu-loops.md) without a separate shader. One 1920 × 1080 picture of the lake film takes 13 ms on an RTX 5070 Ti Laptop and 32 ms on integrated Intel graphics. The CPU took 249 ms.
  - `FilmRelief` casts the paper shadows of `UiRelief` on the graphics adapter with the same pixels. `FilmCanvas.Cutout` looks only at the edges that a line crosses and fills runs of equal coverage at once.
  - Films with `renderQuality` `film` or `reference` [cast their light rays](docs/film.md) on the graphics adapter. A 720 × 1280 frame of the walking Wayfarer took 1.5 seconds on the CPU. It takes about 0.1 seconds on integrated Intel graphics or an RTX 5070 Ti Laptop. `MeshRayScene` works inside `Gpu.For` too.
  - Films with [picture plates](docs/film.md) open in 1 to 3 seconds instead of 10 to 17, because each picture is checked when it is read. A frame needs less than half the CPU time.
  - [`MeshBatch`](docs/runtime.md#reuse-drawing-data-across-frames) leaves out shadows that cannot reach the picture and sends each object only to the passes that need it. With `NearestFirst`, it also draws near objects first. With Duxel 0.7.1, a village scene at 1080p took 5.4 ms of GPU time per frame on integrated Intel graphics instead of 9.1 ms.
  - [`Display.TargetFrameRate`](docs/runtime.md#display-settings) tells Duxel how many frames per second are enough.
  - In a browser, [Tidekeep](samples/Studio/voxel) and [Emberwatch](samples/Studio/survival) save with **F8**. They used **F5**, which only refreshed the page. You can [change the key](docs/web.md#browser-requirements-and-tests) in a project you already made.
  - Web players load their files at once. In Chrome and Edge, starting the sound stopped the page for up to 0.2 seconds in our test. Now it takes about 0.03 seconds.
- [0.7.1](https://www.nuget.org/packages/Duxel.Game/0.7.1) fixes cancellation in Studio. Canceling a film render, a build or a play test on Windows no longer leaves its temporary folder in `.duxel`, and Studio reports the cancellation instead of a file access error. It uses Duxel 0.7.0.
- [0.7.0](https://github.com/dimohy/Duxel.Game/releases/tag/v0.7.0) uses Duxel 0.7.0 and spends less CPU time on repeated work.
  - Studio no longer redraws the editor 60 times a second while a dialog waits for input. Dragging a node in Lantern Grove keeps the terrain layer instead of rebuilding it. An open project checks for a new preview every 400 ms and not in every frame.
  - The audio mixer uses about one third less CPU time for mono sounds. Repeated meshes and long voxel rays also take less time. Audio samples, draw order and ray hits stay the same.
  - The [game server](docs/server.md) sends small QUIC messages in one write and reuses one database iterator for the scans of a read. Backups read map pages in larger blocks while checking them.
  - Film export converts video frames about twice as fast on CPUs with vector instructions. The watercolor finish takes about one third less time.
  - Scene files use YamlDotNet 18.1.2, which fixes [CVE-2026-142212](https://github.com/advisories/GHSA-r5w3-c3gf-w53h).
- [0.6.2](https://www.nuget.org/packages/Duxel.Game/0.6.2) uses Duxel 0.6.4. Rebuild a game with [dictation](docs/voice.md) enabled in Studio to reduce false captions from reverberating claps.
- [0.6.1](https://www.nuget.org/packages/Duxel.Game/0.6.1) uses Duxel 0.6.3. The [film example](docs/film.md) packs animated GLB files. [Dictation](docs/voice.md) ignores isolated taps when waking the model and checks speech confidence before applying the lexicon.
- [0.6.0](https://github.com/dimohy/Duxel.Game/releases/tag/v0.6.0) uses Duxel 0.6.1. In [film projects](docs/film.md), use `FilmCanvas.Cutout` to draw smooth contours with optional depth.

- 0.5.4 uses Duxel 0.5.11. Studio projects can [switch from voice to on-device speech recognition](docs/voice.md#local-dictation). Games choose whether to deliver a caption to nearby players or keep it in an editable draft.

- 0.5.3 uses Duxel 0.5.10. Add [proximity voice, microphone selection, effects and music](docs/voice.md) to Studio games. Silent playtests release completed sounds on the simulation clock.
- Studio 0.5.3 adds [film editing and export](docs/film.md) to Studio. Inspect rigged GLB models, verify Blender frames, preview smaller images with full-size type and replace sound through MCP. Export checks for original-size images. The samples include a rigged walk and three looping landscapes.

- [0.5.2](https://github.com/dimohy/Duxel.Game/releases/tag/v0.5.2) updates Studio and the runtime to Duxel 0.5.2. With VSync off, web players can submit frames between screen refreshes. Only test builds expose playtest commands and state inspection.
- 0.5.0 moved to .NET 11. Studio can export native WebAssembly players with WebGPU and WebGL 2. GameHost connects browser and desktop players to the same game.
- [Changes in the 0.4 series](https://github.com/dimohy/Duxel.Game/releases/tag/v0.4.790)

## License

[Apache License 2.0](https://github.com/dimohy/Duxel.Game/blob/main/LICENSE) · [NOTICE](https://github.com/dimohy/Duxel.Game/blob/main/NOTICE) · Copyright 2026 dimohy. See the [third-party notices](https://github.com/dimohy/Duxel.Game/tree/main/tools/Duxel.GameStudio/ThirdParty) bundled with Game Studio.
