# Game Studio

[한국어](studio.ko.md) · [Install the editor](../README.md#try-the-editor) · [Use the C# runtime](runtime.md)

Run `./.tools/duxel-studio` from the folder where you installed the tool. Game Studio opens **Lantern Grove**. Select an object in the tree on the left, see its position in the center and edit its properties in the inspector on the right.

![Lantern Grove with Pip selected in the editor](images/grove-editor.png)

## C# projects

Press **Ctrl+N** and choose **Blank project**, **Signal Garden**, **Tidekeep** or **Emberwatch** (the `survival` starter in the 0.4.787 source build) to create a C# project. Open an existing folder with **Ctrl+O**. In a project, **F5** launches a separate player, **Test** replays `playtest.json`, **MCP** copies client settings and **NativeAOT** builds a native game. Only run code you trust. [Edit scripts, connect an agent and test the game](agent-games.md).

In the [0.4.790 source build](web.md), save the project and select **Web** to play in your default browser. The globe button exports both a static site and a standalone `preview.html` file.

The controls below describe the built-in scene editor. You can still open any of its five scenes with **Ctrl+N**.

### Player icon and version

Put a multi-size Windows icon in `Assets/game.ico` for the game window and executable. Set `{"version":"1.0.0"}` in `Assets/release.json` to compile a version into the build. Read `ReleaseInfo?.Version` in a game or override `WindowTitle`. Projects without these assets keep their existing launch behavior.

### Automatic updates on Windows

1. Run `duxel-studio --init-update-key Garden` under the Windows account that will sign releases. Replace `Garden` with the project directory name. This creates a signing key in the Windows key store once and prints its public part on every call. Keep access to the account and key for future releases.
2. Add `feed` and `publicKey` alongside `version` in `release.json`. Use an HTTPS directory ending in a slash, such as `https://example.org/garden/win-x64/`, and the public key from step 1. Omit both fields to disable updates.
3. Increment the version and run `duxel-studio --project Garden --publish` on Windows x64. Create a ZIP containing `Garden/Garden.exe`, `Garden/Assets/release.json` and all required runtime files and notices under the same directory.
4. Run `duxel-studio --update-feed Garden Garden.zip feed` with a fresh output directory. Host `blocks/` at the configured URL before publishing the signed `current.dgu`. Use a unique version for each build.

Opening the downloaded NativeAOT executable compares local files in 1 MiB blocks, downloads changed blocks and verifies the new copy in a separate directory. The first frame confirms the switch. The original game and player saves stay in place. If the update service is offline the player can start a verified local build. Online play still requires access to the game server. Studio development runs and play tests skip updates.

## Use the toolbar and tabs

Hover over a button to see its function and any shortcut in the status bar. To cancel a click, move the pointer outside the button before releasing it.

In edit mode, **Tab** and **Shift+Tab** move between buttons. A bright outline shows which button has keyboard focus. Press **Enter** or press and release **Space** to activate it. During play, the game receives **Space** and **Enter**.

Switch between **Inspector** and **Effects** at the top right, and between **Profiler** and **Console** below. When the window is narrower than 920 or shorter than 595 logical pixels, Studio hides the side panels and timeline. Enlarge the window to restore them. In a larger window, **F11** toggles the expanded viewport.

## Make your first change

1. Select **Pip**. Press **F** to center the view. Press **W** and drag either arrow to move along one axis. Drag a number in the inspector for finer control, or double-click it to type a value.
2. Press **Ctrl+S**, choose a new YAML path and press **Enter**. Use **Ctrl+O** to open the saved scene. To keep an earlier version, use **Ctrl+Shift+S** and a new file name.
3. Press **F5**, move with **WASD** and hold **Space** to run. **P** pauses or resumes. **R** restarts. **Esc** stops the game and restores your edited scene. Progress in the running game is temporary.
4. Choose **Ctrl+N** to start another scene. When you close, open or create a scene with unsaved changes, the default choice is **Keep editing**. Choose **Save and close** to save before exiting. If a file has changed on disk, save the current work under a different name.

## Edit effects

Open the islands with `./.tools/duxel-studio --scene Windpost` and select **Effects** on the right. Drag a slider or click its value to enter a number. **Ctrl+Z** undoes a whole drag.

1. Change **Sun angle** and watch the shadows under the trees and blades. **Sunlight** adjusts the sun, **Ambient** controls the brightness in shade and **Point light** adjusts the moving lantern.
2. Turn on **Sun shadows** and adjust **Strength**. Change **Map size** from 512 to 1024 and compare shadow edges on the island.
3. In **Post-processing**, adjust **Exposure** and **Saturation**. **Vignette** darkens the edges and **Glow** softens bright highlights. These effects apply only to the 3D scene.
4. Press **F5** to try changes while playing. Press **Esc** to discard the preview. To keep the settings, click **Apply** before **Esc**, then save the scene with **Ctrl+S**. In edit mode, **Reset** restores the default effects.

![The Effects tab controls lighting, shadows and post-processing in Windpost](images/windpost-effects.png)

In a 2D scene, use **Night** to tint the scene and **Vignette** to shade the edges. In **Lantern Grove**, turn on **GPU fireflies** and change their count, radius and speed. Changing the count preserves the positions of the remaining fireflies.

## Compare frame costs

Expand **Profiler** at the bottom to see UI and GPU times for up to 120 recent samples. A **p95** value tells you how long it took to finish about 95 out of 100 samples. Pause the chart to inspect the numbers while the game continues.

- Keep the camera still and toggle **Sun shadows**. Compare **Shadow draws** and **Effect targets**. **Post passes** counts 3D composites separately from **Mesh draws**.
- For 2D, inspect **Sprite instances**, **Particles** and **Compute dispatches**. Moving fireflies need no repeated particle uploads while the count and initial state stay the same.
- The profiler matches UI measurements to submitted frame IDs. The latest available GPU timestamp can lag behind. A dash means no measurement is available. **Missed records** counts samples that the profiler could not include.

![Windpost in play mode with the expanded Profiler showing frame times, draw counts and memory](images/windpost-play.png)

## Animate a child object

Open [FirstSteps.yaml](../samples/scenes/FirstSteps.yaml) from the repository root.

```sh
dotnet run --project tools/Duxel.GameStudio -c Release -- --scene samples/scenes/FirstSteps.yaml
```

Expand **Pip** and select **Lantern**. Scrub the timeline from 0 to 4 seconds. The lantern rises and falls relative to Pip. Move it at 1 second to add a key to the existing track. Use the small play button beside the timeline to preview motion while editing. **K** adds or removes a key at the current time. On an object with no keys, set the first key before moving to the next time. **F5** runs the scene with the walking behavior enabled.

## Editing controls

| Action | Control |
| --- | --- |
| Search, rename, duplicate, delete selection | **Ctrl+F**, **F2**, **Ctrl+D**, **Delete** |
| Undo a gesture, redo | **Ctrl+Z**, **Ctrl+Y** or **Ctrl+Shift+Z** |
| Move, rotate, scale | **W**, **E**, **R** while editing |
| Pan in 2D, orbit in 3D, pan in 3D | Right drag, right drag, **Shift** + right drag |
| Zoom, center selection, expand viewport | Mouse wheel, **F**, **F11** |
| Start or stop play, toggle sound | **F5**, **M** |

Add an object from the palette. Use **Texture** for an image, **Sound** for a WAV file, or **Model** in a 3D scene for a glTF file. Place assets in the scene folder or a subdirectory, then enter a relative path such as `art/kite.glb`. Keep external buffers and images beside their glTF file as referenced. Saving a scene writes YAML with asset paths. Copy the assets too when moving it. See the [import limits](runtime.md#graphics-and-audio).

## Play the included games

Press **Ctrl+N** in the editor to open **New scene**. Pick a title and press **F5**. Press **Esc** to return to the scene, change it and try again. The goals below describe each template as it ships.

On the command line, use the key in parentheses after `--scene`, or supply a path to a YAML file. The first command opens the marble puzzle in the editor. The second launches the player, where **Esc** closes the window.

```sh
./.tools/duxel-studio --scene Marble
./.tools/duxel-studio --scene Marble --play
```

### Lantern Grove (`Grove`)

Move Pip with **WASD** or the arrow keys and hold **Space** to run. Walk up to a beacon to light it. Cross the bridges, light all four beacons on both sides of the river and return to **Wayfarer lodge**.

**Try an edit.** Select the **Brook** beacon in **Hierarchy**, press **W** and move it closer to a bridge. Press **F5** and walk over to light it in its new position. Give only **Pip** the `Walk` behavior and leave Pip without a parent. Keep Pip, the cabin and at least one beacon visible.

### Starfall Circuit (`Marble`)

Tilt the board with **WASD** or the arrow keys. You can also hold the left mouse button to roll toward the pointer. Hold **Space** to brake near the red holes. Collect all three stars and reach the gate at the bottom right.

![Stars, bumpers, red holes and the locked gate in Starfall Circuit](images/starfall-play.png)

**Try an edit.** Move the star **Zenith** closer to the marble **Pearl** to change the first leg. The blue bumpers bounce the marble away. Add a star and the gate will require one more pickup.

### Tidepool Bay (`City`)

Grow the town to 100 residents in 30 days. Pan with **WASD** and zoom with the wheel. Click a tool in the bottom bar or cycle with **Q/E**. Click a lot to build or right-click to clear it. For keyboard control, **Space** builds on the lot at the center of the view and **X** clears it.

![The road network, building tools and population and capacity counters in Tidepool Bay](images/tidepool-play.png)

**Grow your first town.** The **Capacity** counter shows how many residents your city can support. Build two **Shop** buildings on empty lots beside roads connected to the plaza and watch **Jobs** rise. Add one **Solar** facility and check **Power** and **Capacity**. In the starting town, capacity grows from 64 to 72 to 106. Residents move in as days pass. Housing, jobs, power and parks can each limit growth.

**Try an edit.** Stop the game, choose **Shop** under **Assets** and place it on an empty lot beside a connected road. Save the scene. Your next game starts with that shop. Buildings added during play last only for that run.

### Windpost (`Windpost`)

Aster flies forward automatically. Steer with **WASD**, the arrow keys or a mouse drag. Aim for the center of each ring and hold **Space** to boost. The route has eight rings. Each successful delivery adds to the score. Missing a third ring ends the flight.

[View the flight and the live Profiler](images/windpost-play.png)

**Try an edit.** Select **Airway 02** and move **X** closer to zero under **Inspector → Position**. The second ring moves toward the center of the route. Keep every ring ahead of Aster at a lower Z coordinate. Keep the rings parallel to the XY plane with no parent or keyframes.

### Untitled (`Canvas`)

Click **Scout** under **Assets**. The **Inspector** shows **Walk** as the character’s **Behavior**. Press **F5** and move with the arrow keys. Press **Esc** to return to the editor, add trees and save with **Ctrl+S**. This blank scene has no built-in win condition.

## Find the other examples

- [Run the repository examples](../README.md#run-from-this-repository) to open the **First Steps** scene, race a boat in **Moonlake** or play **Light Trail**.
- The [Duxel Gallery](https://github.com/dimohy/Duxel/blob/main/docs/game.md#play-the-gallery-examples) also lets you race in **Moonlake**. In **Windpost 3D**, orbit the islands and compare shadows and draw batches. Open **Windpost** in Game Studio to fly the route.
