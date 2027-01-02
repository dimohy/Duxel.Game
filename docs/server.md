# Install a QUIC server for each game

[한국어](server.ko.md) · [Studio games](agent-games.md) · [Repository](../README.md)

The .NET 11 [Duxel.GameHost](../tools/Duxel.GameHost/Program.cs) runs one game per process. It owns QUIC and optional WebSocket connections, player identities, storage and backup. A [game module](../src/Duxel.Game.Server/GameHost.cs) defines game rules, data formats and optional HTTP services. Run these examples from the 0.7.3 checkout.

## Start a match

Use a POSIX shell on a system with QUIC support. Replace both PEM paths with a certificate and key for the server name. The tests create a temporary certificate of their own. These commands run [Stones](../tests/Duxel.Game.Server.Tests/Stones.cs). Run `init` once in an empty directory. On restart, run only the last command. To host a second match, start another process with its own instance ID, directory and ports.

```sh
dotnet build Duxel.Game.slnx -c Release
dotnet run --no-build --project tests/Duxel.Game.Server.Tests -c Release -- ./artifacts/stone-tests
stone_host() {
  dotnet run --no-build --project tools/Duxel.GameHost -c Release -- \
    --game tests/Duxel.Game.Server.Tests/bin/Release/net11.0/Duxel.Game.Server.Tests.dll \
    --instance one "$@"
}
stone_host --operation init --data ./artifacts/one
stone_host --data ./artifacts/one --bind 127.0.0.1 --port 32781 --services 32782 \
  --cert /path/to/server.pem --key /path/to/private.key
```

Install with `dotnet tool install Duxel.GameHost --version 0.7.5 --tool-path ./.tools` to use `./.tools/duxel-gamehost` with the same options. IDs contain 1–40 lowercase ASCII letters, digits or hyphens. Keep the module's dependencies and its .deps.json together. Native dependencies must match the server OS and architecture. Third-party modules have the server process's permissions.

### Register a game module

Reference `Duxel.Game.Server` 0.7.5 from a .NET 11 project and implement `IServerGame`. Starting in 0.5.0, [register one factory](../src/Duxel.Game.Server/ServerGameModule.cs) in a module initializer. To upgrade a previous module, replace `MyGame` with the implementation from your module and rebuild. The host calls the factory directly. Missing or duplicate registrations stop startup.

```csharp
using Duxel.Game.Server;

internal static class GameEntry
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2255", Justification = "Server module entry point")]
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Register() => ServerGameModule.Register(static () => new MyGame());
}
```

## Save state and maps

Call `Read` on [GameInstance.Database](../src/Duxel.Game.Server/GameDatabase.cs) for a snapshot. Pass the same partition number to `Update` for all mutations that can affect the same keys. For example, use zero for claims and the plot ID for edits to that plot. Check ownership and revisions inside the callback. An exception discards staged changes. The callback is synchronous and the view expires on return.

- RocksDB stores state and metadata. Keys starting with byte zero belong to the host.
- [Map pages](../src/Duxel.Game.Server/GameMap.cs) live in one `.dgm` file per region. Send compressed bytes to `PutPage(slot, revision, data)`. The host flushes the file before committing location and state together. Each page can contain up to 16 MiB. Empty bytes mark a deletion for subsequent delta reads.
- Use `GetPage` for one slot or `ScanPages` to filter by range, revision and slot before reading payloads.

### Retry a request after losing its reply

Duxel.Game.Server 0.7.5 includes [`GameRequestJournal`](../src/Duxel.Game.Server/GameRequestJournal.cs). Use the authenticated player and a stable command byte. Assign strictly increasing positive request numbers per player and command. Keep the same number and request bytes for retries. Serialize all edits to the same player state using `GameRequestJournal.Partition(player)`. The handler may update that partition only. It must have no external side effects.

`Apply` saves the state, version and reply in one database update. An exception cancels it. A retry returns `Replayed` with the stored result. `Find` checks without applying. A retained number with different bytes returns `Conflict`. A number at or below the high watermark cannot run the handler again, even after expiry. Reload authoritative state on `Unknown` or `Conflict`.

Each player and command retains up to 16 replies for ten minutes. Requests are limited to 1,024 bytes and replies to 4,096. Expired entries are pruned on the next successful write. The highest number survives pruning and restart. See [rollback, retries and recovery](../tests/Duxel.Game.Server.Tests/RequestJournalTests.cs).

### Back up and restore

With the server stopped, run these commands in the same shell. Restore into a new directory. The host checks the instance, game kind and checksums. For online backups on Linux, start the server with `--backup-directory` and send that process SIGHUP. Restrict access to archives as they contain player data.

```sh
stone_host --operation backup --data ./artifacts/one --archive ./artifacts/one.zip
stone_host --operation restore --data ./artifacts/recovered --archive ./artifacts/one.zip
```

## Connect a Studio player

[GameConnection](../src/Duxel.Game/Network/GameConnection.cs) is included in the .NET 11 game library. Supply a cancellation token, the player's private save folder and the SHA-256 fingerprint of the certificate in hexadecimal. A changed certificate needs a corresponding client update. The player profile persists between launches.

```csharp
using Duxel.Game;

var profile = GameProfile.Open(saveDirectory, host, "one");
await using var client = await GameConnection.ConnectAsync(host, 32781, "one", profile, certificateSha256, ct);
var move = await client.RequestAsync(1, new byte[] { 2 }, ct);
```

Connection setup checks the instance ID. Subsequent commands multiplex across up to 16 bidirectional streams on one connection. The server passes an authenticated player ID and a distinct connection ID to the module. Limit requests to 512 KiB and responses to 4 MiB. Return a short `GameError` code for a rule violation. Concurrent calls may arrive in any order. Serialize mutations or check revisions in the module. Save durable data in `GameInstance.Database` and clear temporary state in `Disconnected`.

## Join the same instance from a browser

Pass `--web-origin https://game.example.com` at startup to enable `/games/one/socket` on the loopback service listener. The endpoint stays disabled by default. Proxy `/socket` to that path over HTTPS, preserving the Origin and WebSocket upgrade headers. Substitute your instance ID for `one`. Only loopback tests may use unencrypted WS.

```csharp
var profile = GameProfile.Open(saveDirectory, "game.example.com", "one");
await using var game = OperatingSystem.IsBrowser()
    ? await GameConnection.ConnectWebSocketAsync(new Uri("wss://game.example.com/socket"), "one", profile)
    : await GameConnection.ConnectAsync("game.example.com", 32781, "one", profile, certificateSha256);
```

Web clients use one binary WebSocket. Desktop clients keep their QUIC streams. Both transports share the player identity check, module protocol version, command dispatch and permissions. Each browser profile and desktop installation retains its own saved identity.

The `duxel-game.v1` subprotocol sends a 4-byte request ID, a 1-byte command or response status, a 4-byte body length and the payload in one message. Integers are little-endian. Up to 16 requests can be in flight with replies matched by ID. Movement can proceed during a map query. Bytes already on the wire remain subject to TCP ordering. MCP uses its own HTTPS path.

## Deploy

Studio ships Windows NativeAOT players with `msquic.dll` and notices from the target architecture’s .NET runtime pack. Distribute the entire `out` directory and test a connection from that copy. On Linux, install `libmsquic` on both the player and host systems.

The game port is UDP. The optional service endpoint listens on loopback TCP. For a remote MCP interface, map the module's own authenticated service under a unique path such as `/games/one/mcp`. Publish only the intended path through an HTTPS reverse proxy. The Studio stdio MCP edits trusted local project files and is a separate tool. Keep private keys and player profiles out of packages.

For a streamed voxel world, use `VoxelWorld.ReplaceChunk(chunk, cells)` for a complete 16³ chunk. Pass 4,096 palette IDs ordered by X, then Y, then Z or an empty span to unload it. The method updates mesh visibility at the six shared faces.

## Keep movement independent of world updates

`IServerGame.ProtocolVersion` defaults to 1. When changing game messages, pass the matching number to the client overload of `ConnectAsync` immediately after the certificate fingerprint. A mismatch returns `protocol_mismatch` during connection setup.

Command zero is reserved for connection and stream setup. For a recurring command, use `await using var poses = await client.OpenChannelAsync(2, ct);` followed by `await poses.ExchangeAsync(payload, ct)`. Await one reply before reusing the channel. Other streams can use `RequestAsync` for chunk reads or chat. Close and reopen a channel interrupted by cancellation.

[RemoteMotion](../src/Duxel.Game/Network/RemoteMotion.cs) estimates velocity from server sample times and predicts at most 120 ms by default. Pass a collision constraint to `Advance`. [HeightField](../src/Duxel.Game/Voxels/HeightField.cs) raises, lowers, levels or smooths terrain with a fixed perimeter. Its `Height` and `Mesh` methods use the same triangles.
