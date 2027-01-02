# Build a C# game with Studio and MCP

[한국어](agent-games.ko.md) · [Editor controls](studio.md) · [C# runtime](runtime.md) · [Film and Blender](film.md) · [All examples](../README.md)

Start from an empty game, a circuit puzzle or a voxel island. Your C# code defines the rules, the cameras, the UI and what counts as a win. Duxel Studio and an AI agent can work on the same files and replay the same inputs.

## Play and edit

Install the .NET 11 SDK and a Vulkan driver. On Linux, see the [desktop requirements](../README.md#try-the-editor). From a writable folder, run the following commands once to install Studio, create the island and open its editor.

```sh
dotnet tool install Duxel.GameStudio --version 0.7.5 --tool-path ./.tools
./.tools/duxel-studio --new Games/Tidekeep --starter voxel
./.tools/duxel-studio --project Games/Tidekeep
```

![Duxel Studio showing the NativeAOT island after 11 test steps](images/studio-project.png)

- **Run** or **F5** builds your saved C# code and starts a separate player. Close the player to end that run. **Capture** runs one tick and shows the rendered frame in **Game**. **Test** replays the saved inputs and shows the final frame. A frame marked **Earlier revision** shows a previous build.
- **Scene** edits the layout and properties. In Tidekeep, change the **Landing** node to move the starting point for walking. Save with **Ctrl+S**. **Reload** reads the scene from disk.
- **C#** opens `Scripts/Game.cs`. Select another script under **Project files**. Save before switching between the scene and code. If someone else saved first, copy your changes before reloading and merging them.
- **Ctrl+N** offers the installed C# starters alongside the [five built-in scenes](studio.md#play-the-included-games). **Ctrl+O** accepts a project folder or its `scene.yaml`. Opening a project leaves its scripts idle.

![The C# editor showing input bindings and the initial world load](images/studio-script.png)

| Starter | Try it |
| --- | --- |
| [`blank`](../samples/Studio/blank) | `./.tools/duxel-studio --new Games/Drift`. The player displays the project name. After 60 ticks the test expects `ticks = 60`. Replace the rules and the test together. |
| [`relay`](../samples/Studio/relay) | `./.tools/duxel-studio --new Games/SignalGarden --starter relay`. Connect the sun to the lamp. Click a tile or use the arrows and **Space** to rotate it. **R** resets the puzzle. [Selector.cs](../samples/Studio/relay/Scripts/Selector.cs) moves the selection. [The saved solution](../samples/Studio/relay/playtest.json) powers seven tiles in five turns. |
| [`voxel`](../samples/Studio/voxel) | **WASD** or arrows move, right drag turns, wheel zooms in build mode. Select a material with **Q/E** or a swatch. Left-click removes a block, right-click places one. **Z/Y** undo and redo. **X** switches between building and walking. **Space** jumps, **R** resets the camera. In the player, **F5/F9** save and load the island. In a browser, use **F8/F9**. |
| [`survival`](../samples/Studio/survival) | In 0.7.3 gather six blocks, place three and keep three for fuel. Press **P** to skip to dusk. |

Studio generates the island once from [Island.cs](../samples/Studio/voxel/Island.cs) when you create the project. Changes made during play go to `Duxel/Games/<project>/Harbor.dxv` under the current user's local application data, or to [browser storage](web.md#browser-requirements-and-tests) on the web. The starter asset stays in `Assets/World.dxv`. Automated play tests get their own temporary save directory.

## Connect an agent

In the **Game** tab, press **MCP** to copy settings for a client that accepts `mcpServers` JSON. The first option enables editing. The second also permits building and running C#. You can print either configuration from the terminal.

```sh
./.tools/duxel-studio --mcp-config --workspace ./Games
./.tools/duxel-studio --mcp-config --workspace ./Games --allow-code
```

Copy the desired entry into your client's MCP settings. Clients that use another format need the same `command` and individual `args`. Regenerate the settings if the installation moves or its version changes. The client starts Studio over standard input and output. The graphical editor can be open or closed.

The workspace is the **parent** of the project directories. Choose a dedicated folder. The command `./.tools/duxel-studio --mcp --workspace ./Games` exposes nine tools, including [three film tools](film.md#work-through-studio-mcp). A trusted server with code execution exposes twenty. Add `--allow-code` only for trusted workspaces. **Scripts run with the local user's permissions.** Building can restore NuGet packages. The test save directory and project lock do not isolate user code from the machine.

| Tool | Inputs and result |
| --- | --- |
| `game_workspace` | List projects, starters, permitted operations, actions and default keys. |
| `game_reference` | Omit `type` to list installed types. Try `{"type":"VoxelWorld","member":"Raycast"}` to see the actual C# signature. |
| `game_create` | Create a new `project` with an optional `starter`. Returns a file list and `revision`. |
| `game_read` | Read the scene summary and revision. Supply `paths` for UTF-8 source text. Check `voice` and `music` after changing the [audio settings](voice.md). |
| `game_edit` | Save a revision-checked batch of file edits, palette colors and blocks. This can save a C# draft before it compiles. |
| `game_voxels` | Read the palette and up to 4,096 cells, with X varying first, then Y and Z. |
| `game_apply` | With code execution enabled, build and test a candidate. Save the edited files only if the expectations pass. |
| `game_build` | Build a managed player. Returns `executable`, `directoryPath`, `projectFile`, SHA-256, cache status and elapsed time. |
| `game_test` | Run a fresh player and compare observations. Set `capture` to receive the final PNG. |
| `game_play`, `game_replay` | Control a running game or compare checkpoints and rendered frames in 0.7.3. |
| `game_publish` | Publish the selected revision for NativeAOT by default. Studio 0.7.3 also accepts [`target: "web"`](web.md#cli-and-mcp) and returns `previewHtml`, `indexHtml` and `directoryPath`. |

### Check an edit before saving

1. Call `game_create` with `{"project":"Drift","starter":"blank"}` in a new workspace. For an existing project, call `game_read` with `{"project":"Drift","paths":["Scripts/Game.cs","playtest.json"]}`.
2. Use the returned `revision` in the `game_apply` arguments below. The script increases the counter by three on each tick while Right is held. The same call replaces the test.

```json
{
  "project": "Drift",
  "revision": "<revision>",
  "edits": [
    {
      "path": "Scripts/Game.cs",
      "find": "_ticks++;",
      "text": "_ticks += input.IsDown(GameButtons.Right) ? 3 : 1;"
    },
    {
      "path": "playtest.json",
      "text": "[{\"buttons\":\"Right\",\"ticks\":5,\"expect\":{\"ticks\":15}}]"
    }
  ],
  "capture": true
}
```

3. Expect `applied: true` and `ticks = 15` after five simulation ticks. Pass the **new** revision to `game_test` with `native: true` to check the NativeAOT build. Both `game_test` and `game_apply` accept inline `steps` or use the project's `playtest.json`. For a native check before saving, use `native: true` on `game_apply` itself.
4. On `revision_conflict`, read the current text and reapply the intended change. On `build_failed`, inspect `diagnostics` for a file, line, column and compiler code. For a mismatch, look under `report.result.mismatches` for the step, key, expected value and actual value. A failed candidate can still return its own image. Its frame does not replace the project's last capture.

A file edit has `path` plus `text` for replacement, `find` and `text` for one exact match, `delete: true` for removal, or `base64` for a binary asset. A batch accepts up to 256 file edits and block boxes in total. Keep project IDs to 64 ASCII letters, digits, underscores or hyphens, starting with a letter. Use forward slashes. Each project can contain up to 1,024 input files and 128 MiB. Read at most 512 KiB of text per call.

## Inspect an active game and compare builds

Run the stdio server with `--allow-code` only for a trusted workspace. Use `game_read` to get the current revision. Each call below also takes `project` and `revision`.

1. Call `game_play` with `{"action":"start","graphics":true}`. Add `"native":true` to run a NativeAOT build. The player starts paused. Include the returned `session` in all further calls.
2. Send `{"action":"step","steps":[{"buttons":"Up","ticks":30}],"capture":true}`. Inspect the observed values, world coordinates and PNG. Use `inspect` without steps to read the same state again.
3. Use `resume` with `buttons:"Right,Primary"` for real time. Send `input` with no buttons to release them. After `pause`, request `inspect` with `capture:true`. The player reports memory, update time and available frame measurements. A missing timing sample does not mean zero. Use `stop` before editing. Each MCP connection owns at most one player.
4. Call `game_replay` with `{"captureSteps":[1,3]}` for the first and third checkpoints of the saved test. After an edit, pass the new revision, the returned `baseline` and the same input sequence and capture points. The result compares observations and rendered pixels. Use up to eight increasing, one-based checkpoint numbers. For repeatable results, compare on the same machine, window size and graphics backend. A live network world can change between two runs.

On Windows, minimizing the graphics player suspends the clock. You can still inspect, pause, step without a capture, or stop. A capture request while minimized returns an error and the current state without applying the command. If the window was minimized during a capture, check the returned tick before retrying. Restore the window and use `inspect` with `capture:true` in the same session.

Create Emberwatch with `--new Games/Emberwatch --starter survival`. Run [the saved test](../samples/Studio/survival/playtest.json) to cover building, saving, the night and rescue. A live online game can also use [the shared QUIC host](server.md).

## Identify the Studio and player builds

In Studio 0.7.5, select **MCP → Copy Studio and player build details**. The clipboard contains the host and the most recent player built in this project session. Before the first build, `lastPlayer` is `null`. The status line shows a short commit ID. A trailing `*` means the checkout had local changes, and `?` means the build did not record that state.

Run `./.tools/duxel-studio --build-info` to inspect the installed tool without opening a project. The MCP tool `game_workspace` returns the same information under `host`, even in edit-only mode.

| Result | What to compare |
| --- | --- |
| `buildInfo.host` | The Studio, Game, Content and Duxel.Core assemblies used by the editor. `runtimePackageVersion` is the package version requested for the player. |
| `buildInfo.player` | The Duxel.Game and Duxel.Core files selected by the player build, including NativeAOT and web builds. Compare each file's `sha256` when versions or commits match. |
| `sha256` and `buildInfo.outputSha256` | The executable (or web `index.html`) and the full output directory, respectively. Changing an asset can change only the second hash. |

Read these fields on `game_build`, `game_publish`, `game_play` (start or inspect) and `game_replay`. For `game_test`, look under `build`. Each assembly reports its version, commit, local changes and SHA-256. A missing commit or unknown working tree state appears as `null`. Studio stores `build-info.json` beside the generated `Game.csproj` and checks the record and output before reusing a cached build. If either changed, move the affected build folder aside and build again.

## Write the rules

- Put a parameterless global `class Game : GameScript` in [Scripts/Game.cs](../samples/Studio/blank/Scripts/Game.cs). Keep helper classes under `Scripts/`. For `behavior: Selector`, define a global `Selector : GameBehavior` in `Scripts/Selector.cs`. Studio generates direct constructor calls at build time.
- `Start` initializes state. Scene behaviors run before `Update` on every fixed tick. Return `false` to finish. The default script rate is 60 ticks per second. Use `Draw` for presentation and `Stop` for cleanup. Use `Document` for authored data and `Scene` for live objects.
- Set `Input.Keys` or override `ReadInput` to customize live input. A browser [keeps some keys](web.md#browser-requirements-and-tests) for itself, such as **F5** and **Ctrl+S**. Use `OperatingSystem.IsBrowser()` to choose another key there, as [Tidekeep](../samples/Studio/voxel/Scripts/Game.cs) does for saving. Implement `Command(string)` for actions such as planting a tree or choosing a dialogue response. Call the same logic from live controls. Report named, finite numbers through `Observe`.
- A test step holds `buttons` for `ticks`, with optional pointer `x` and `y`, `wheel`, `command` and numeric `expect` values. Commands run once before the first tick. An empty step releases held buttons. Use one to separate repeated presses. Pointer coordinates are relative to the initial 1280 × 720 viewport. Use 1–256 steps and at most 36,000 ticks. The test compares each expected number with an absolute tolerance of 0.000001.
- `game_apply` needs at least one expectation. Capture renders the last state. Tests check only what the script reports. Keep timing and game decisions in simulated ticks, and check the image for layout and lighting.

## Create voxel terrain

Create `Plateau` with the blank starter. Use `game_edit` with its revision to create a two-material world and place 67 blocks. Material IDs start at 1. ID 0 clears cells. The bottom color defaults to the side color, and the side defaults to the top.

```json
{
  "project": "Plateau",
  "revision": "<revision>",
  "palette": [
    { "top": "#6ED89C", "side": "#975438" },
    { "top": "#E4CF99" }
  ],
  "blocks": [
    { "x": -4, "y": 0, "z": -4, "width": 8, "depth": 8, "material": 1 },
    { "x": 0, "y": 1, "z": 0, "height": 3, "material": 2 }
  ]
}
```

Read the platform with `game_voxels` and `{"project":"Plateau","x":-4,"y":0,"z":-4,"width":8,"depth":8}`. Each box may span up to 256 blocks per axis. A batch may touch up to 262,144 cells. Palette changes preserve block IDs. Clear blocks before removing a material they use.

A blank script still draws its title until you add rendering. Load `World.dxv` from `AssetDirectory` in `Start`. In `Draw`, call `world.Draw(batch)` between `MeshBatch.Begin` and `End`. See [the island renderer](../samples/Studio/voxel/Scripts/Views/Landscape.cs) and [the voxel API](runtime.md#voxel-worlds).

## Build and distribute

```sh
./.tools/duxel-studio --project Games/Tidekeep --play
./.tools/duxel-studio --project Games/Tidekeep --build
./.tools/duxel-studio --project Games/Tidekeep --test --capture
./.tools/duxel-studio --project Games/Tidekeep --publish
./.tools/duxel-studio --project Games/Tidekeep --test --native --capture
```

Both builds compile the same scripts. Studio embeds the validated scene and a typed JSON reader. It stores disposable builds and captures in `Games/.duxel`, outside the projects. An unchanged revision can reuse a verified build. Keep the project files under source control and ignore `.duxel/`.

For NativeAOT, install the [platform build tools](https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/), including **Desktop development with C++** on Windows. Build on each target platform. Write code that can be compiled ahead of time. Runtime C# compilation and loading new script DLLs are outside this workflow. Test the actual native output after changing the code.

Studio and `--test` create a separate verification player. To get an executable for a test harness, use `--build-test` or `--build-test --native`. Keep all output marked `verification: true` out of deployments. Studio caches verification and production outputs separately. Guard game-specific test helpers with `#if DUXEL_PLAYER_VERIFICATION`.

Distribute the entire `directoryPath` printed by `--publish`. Keep assets, native libraries and notices beside the executable. The player runs independently of Studio. A test returns exit code 0 on success or 2 for mismatched expectations.

## Reproduce the agent workflow

From a source checkout with PowerShell 7.4 or later, use a new output folder. The test installs Studio from locally packed packages, launches a C# MCP client with the exported settings, creates the games and compares managed and native observations. [Orchard](../tests/Duxel.GameStudio.Mcp.Tests/Candidate.cs) is the turn-based game the client writes from scratch. **Space** harvests apples and **X** spends two to plant a tree.

```powershell
pwsh ./tests/Test-StudioMcp.ps1 -Output ./artifacts/StudioCheck -NativeAot -Graphics
./artifacts/StudioCheck/tools/duxel-studio --project "./artifacts/StudioCheck/Studio workspace/Orchard" --play
```
