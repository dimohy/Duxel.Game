# Duxel.Game 0.5.0

Create C# games, test scenes and publish players with .NET 11. Use the [Studio guide](https://github.com/dimohy/Duxel.Game/blob/v0.5.0/docs/studio.md), [examples](https://github.com/dimohy/Duxel.Game/tree/v0.5.0/samples) or [한국어 안내](https://github.com/dimohy/Duxel.Game/blob/v0.5.0/README.ko.md).

## Choose a library

- [Duxel.Game](https://www.nuget.org/packages/Duxel.Game/0.5.0) handles simulation, keyboard, touch and gamepad input, replay, cameras, physics and voxel worlds.
- [Duxel.Game.Content](https://www.nuget.org/packages/Duxel.Game.Content/0.5.0) adds editable scenes, C# behaviors and glTF assets.
- [Duxel.Scenes](https://www.nuget.org/packages/Duxel.Scenes/0.5.0) brings Moonlake and Windpost into a Duxel screen.
- [Duxel.Game.Server](https://www.nuget.org/packages/Duxel.Game.Server/0.5.0) provides game instances, QUIC, browser connections, storage and backups.

## Install a tool

```sh
dotnet tool install Duxel.GameStudio --version 0.5.0 --tool-path ./.tools
dotnet tool install Duxel.GameHost --version 0.5.0 --tool-path ./.tools
```

**Studio** creates and edits games, exposes [MCP tools](https://github.com/dimohy/Duxel.Game/blob/v0.5.0/docs/agent-games.md) and publishes desktop NativeAOT or [native WebAssembly](https://github.com/dimohy/Duxel.Game/blob/v0.5.0/docs/web.md). The web export preview uses Windows x64, SDK 11.0.101 and wasm-tools 11.0.1. Only the final web compilation uses the .NET 12 development NativeAOT toolchain.

**GameHost** runs one trusted server module per process. The module registers its game with `ServerGameModule.Register` and defines game rules. Each instance has separate ports and data. See [server setup and module registration](https://github.com/dimohy/Duxel.Game/blob/v0.5.0/docs/server.md) before starting your first server.

[Apache License 2.0](https://github.com/dimohy/Duxel.Game/blob/v0.5.0/LICENSE) · [NOTICE](https://github.com/dimohy/Duxel.Game/blob/v0.5.0/NOTICE)
