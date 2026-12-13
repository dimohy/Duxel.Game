# Game Studio

[한국어](studio.ko.md) · [Install the editor](../README.md#try-the-editor) · [Use the C# runtime](runtime.md)

Run `./.tools/duxel-studio` from the folder where you want to keep your scenes. The installed tool opens **Lantern Grove**. The scene tree on the left selects an object, the center shows its position, and the inspector on the right edits its properties.

![Lantern Grove with Pip selected in the editor](images/grove-editor.png)

## Make your first change

1. Select **Pip**. Press **F** to center the view. Press **W** and drag either arrow to move along one axis. Drag a number in the inspector for finer control, or double-click it to type a value.
2. Press **Ctrl+S**, choose a new YAML path and press **Enter**. Use **Ctrl+O** to open the saved scene. To keep an earlier version, use **Ctrl+Shift+S** and a new file name.
3. Press **F5**, move with **WASD** and hold **Space** to run. **P** pauses or resumes. **R** restarts. **Esc** stops the game and restores your edited scene. Progress in the running game is temporary.
4. Choose **Ctrl+N** to start another scene. When you close, open or create a scene with unsaved changes, the default choice is **Keep editing**. Choose **Save and close** to save before exiting. If a file has changed on disk, save the current work under a different name.

## Animate a child object

Open [FirstSteps.yaml](../samples/scenes/FirstSteps.yaml) from the repository root.

```sh
./.tools/duxel-studio --scene samples/scenes/FirstSteps.yaml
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

Use a template name or a YAML path with `--scene`. Add `--play` to start in the player. **Esc** exits the player.

```sh
./.tools/duxel-studio --scene Windpost --play
```

| Template | Goal and controls |
| --- | --- |
| `Grove` | Light the four lanterns and return to the cabin. Move with WASD or the arrows. Hold Space to run. |
| `Marble` | Collect the three stars and reach the gate. Steer with the arrows or drag in the view. Space brakes. Avoid the void. |
| `City` | Grow Tidepool to 100 residents within 30 days. Connect roads to the plaza and provide homes, shops and power. Pan with WASD and zoom with the wheel. Q and E cycle tools. Click to build and right-click to clear. |
| `Windpost` | Guide the courier through eight mail rings. Steer with WASD or drag in the view. Space boosts speed. Three misses end the flight. |
| `Canvas` | Start with an empty 2D scene and add objects from the palette. |

![A courier flying the Windpost route](images/windpost-play.png)

For an example that shares one simulation between two camera views, run [Moonlake](../samples/Duxel.Moonlake) with `--split`. The [Duxel Gallery](https://github.com/dimohy/Duxel) also includes Moonlake and an interactive 3D view of Windpost.
