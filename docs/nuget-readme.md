# Duxel.Game 0.7.5

Create C# games, test scenes and publish players with .NET 11. Use the [Studio guide](https://github.com/dimohy/Duxel.Game/blob/main/docs/studio.md), [examples](https://github.com/dimohy/Duxel.Game/tree/main/samples) or [한국어 안내](https://github.com/dimohy/Duxel.Game/blob/main/README.ko.md).

## Choose a library

- [Duxel.Game](https://www.nuget.org/packages/Duxel.Game) handles simulation, input, replay, cameras, physics, voxel worlds and offline film rendering.
- [Duxel.Game.Content](https://www.nuget.org/packages/Duxel.Game.Content) adds editable scenes, C# behaviors, glTF assets, image sequences and film projects.
- [Duxel.Scenes](https://www.nuget.org/packages/Duxel.Scenes) brings Moonlake and Windpost into a Duxel screen.
- [Duxel.Game.Server](https://www.nuget.org/packages/Duxel.Game.Server) provides game instances, QUIC, browser connections, storage and backups.

Use [the film guide](https://github.com/dimohy/Duxel.Game/blob/main/docs/film.md) to render a frame, inspect a Blender rig and edit a soundtrack through Studio MCP. MP4 output uses Windows Media Foundation. A GLB or PNG sequence plays without Blender.

Use Duxel 0.7.17 hosts with Duxel.Game 0.7.5. Follow the [water and wake example](https://github.com/dimohy/Duxel.Game/blob/v0.7.5/docs/runtime.md#water-and-animated-meshes) to move floating objects with the waves. See [voice, effects and music](https://github.com/dimohy/Duxel.Game/blob/main/docs/voice.md) for Studio asset settings and server routing.

## Install a tool

```sh
dotnet tool install Duxel.GameStudio --version 0.7.5 --tool-path ./.tools
dotnet tool install Duxel.GameHost --version 0.7.5 --tool-path ./.tools
```

Run `./.tools/duxel-studio --build-info` to see which engine assemblies the editor uses.

**Studio** creates and edits games, exposes [MCP tools](https://github.com/dimohy/Duxel.Game/blob/main/docs/agent-games.md) and publishes desktop NativeAOT or [native WebAssembly](https://github.com/dimohy/Duxel.Game/blob/main/docs/web.md). The web export preview uses Windows x64, SDK 11.0.101 and wasm-tools 11.0.1. Only the final web compilation uses the .NET 12 development NativeAOT toolchain.

**GameHost** runs one trusted server module per process. The module registers its game with `ServerGameModule.Register` and defines game rules. Each instance has separate ports and data. See [server setup and module registration](https://github.com/dimohy/Duxel.Game/blob/main/docs/server.md) before starting your first server.

[Apache License 2.0](https://github.com/dimohy/Duxel.Game/blob/main/LICENSE) · [NOTICE](https://github.com/dimohy/Duxel.Game/blob/main/NOTICE)
