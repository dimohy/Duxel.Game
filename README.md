# Duxel.Game

[한국어](https://github.com/dimohy/Duxel.Game/blob/main/README.ko.md) · [Game Studio guide](https://github.com/dimohy/Duxel.Game/blob/main/docs/studio.md) · [C# guide](https://github.com/dimohy/Duxel.Game/blob/main/docs/runtime.md) · [Duxel](https://github.com/dimohy/Duxel)

Build a 2D or 3D game in C# on Windows or Linux. Edit a scene, run a copy in the same window and stop to return to the original. Game Studio and the Duxel Gallery use the same engine packages.

![Lantern Grove in Game Studio with scene hierarchy, transform handles, inspector and timeline](https://raw.githubusercontent.com/dimohy/Duxel.Game/main/docs/images/grove-editor.png)

## Try the editor

Install the .NET 11 SDK and a Vulkan driver. On Linux use X11 or Xwayland, DejaVu fonts and a PulseAudio-compatible service for sound. Run these commands in a writable directory.

```sh
dotnet tool install Duxel.GameStudio --version 0.4.782 --tool-path ./.tools
./.tools/duxel-studio
```

Select **Pip** and drag an arrow. Press **Ctrl+Z** to undo the move. Press **F5** to start the game and **Esc** to return to editing. Save with **Ctrl+S**.

To fly the Windpost route without the editor panels, run the following command.

```sh
./.tools/duxel-studio --scene Windpost --play
```

![Flying through a mail ring in Windpost, with the running game inside Game Studio](https://raw.githubusercontent.com/dimohy/Duxel.Game/main/docs/images/windpost-play.png)

## Pick a package

| NuGet | Use it for |
| --- | --- |
| [Duxel.Game](https://www.nuget.org/packages/Duxel.Game/0.4.782) | Fixed-step simulation, recording and replay, gamepads, 2D physics, sound, sprites, cameras and 3D meshes |
| [Duxel.Game.Content](https://www.nuget.org/packages/Duxel.Game.Content/0.4.782) | YAML scenes, undo and redo, glTF 2.0 meshes and skeletal animation |
| [Duxel.Scenes](https://www.nuget.org/packages/Duxel.Scenes/0.4.782) | Reusable scenes including the Moonlake race and the Windpost islands |
| [Duxel.GameStudio](https://www.nuget.org/packages/Duxel.GameStudio/0.4.782) | .NET 11 editor and player installed as a local tool |

The libraries target .NET 8 through 11. Reference `Duxel.Windows.App`, `Duxel.Linux.App` or both in a desktop game. The [one-file Light Trail game](https://github.com/dimohy/Duxel.Game/blob/main/samples/fba/LightTrail.cs) shows how to use the engine without the editor.

## Run from this repository

Use a .NET 11 SDK matching `global.json`. The solution restores the Duxel hosts from NuGet. Run these commands from the repository root.

```sh
dotnet build Duxel.Game.slnx -c Release
dotnet run --project tests/Duxel.Game.Tests -c Release
dotnet run --project tools/Duxel.GameStudio -c Release -- --scene samples/scenes/FirstSteps.yaml
dotnet run --project samples/Duxel.Moonlake -c Release -- --split
dotnet run --file samples/fba/LightTrail.cs
```

The solution builds the sources under `src`. The file-based game uses the released packages pinned at the top of its file. See [runtime checks](https://github.com/dimohy/Duxel.Game/blob/main/docs/runtime.md#verification) for the GPU, audio, replay and editor checks.

## License

[Apache License 2.0](https://github.com/dimohy/Duxel.Game/blob/main/LICENSE) · [NOTICE](https://github.com/dimohy/Duxel.Game/blob/main/NOTICE) · Copyright 2026 dimohy. See the [third-party notices](https://github.com/dimohy/Duxel.Game/tree/main/tools/Duxel.GameStudio/ThirdParty) bundled with Game Studio.
