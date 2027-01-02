# Export a web game from Studio

[한국어](web.ko.md) · [Studio guide](studio.md) · [Connect an MCP client](agent-games.md)

**Web** builds your C# game, scene and assets with CoreCLR NativeAOT and opens the game in a browser. [Duxel](https://github.com/dimohy/Duxel/blob/main/docs/browser.md) selects WebGPU first and falls back to WebGL 2 if initialization fails. Compare [Moatteul](https://moa.slogs.dev/play/) with its [WebGL 2 compatibility mode](https://moa.slogs.dev/play/?renderer=webgl2).

Run `dotnet tool install Duxel.GameStudio --version 0.7.5 --tool-path ./.tools` and start `./.tools/duxel-studio`. For web export, use Windows x64 and .NET SDK 11.0.101. Run `dotnet workload install wasm-tools` with that SDK to install the 11.0.1 tools. Games target `net11.0`. Only the final web compilation uses the .NET 12 development compiler and NativeAOT runtime from Microsoft’s public development feed. The first build needs network access.

Alternatively, extract the [Studio 0.6.0 ZIP](https://github.com/dimohy/Duxel.Game/releases/download/v0.6.0/Duxel.Studio-0.6.0.zip) and run `dotnet Duxel.GameStudio.dll` on a machine with the .NET 11 SDK. Keep the bundled `PlayerPackages` folder next to Studio for desktop and web exports.

## Try a game

1. Start Studio, press **Ctrl+N** and choose **Tidekeep**. Use **Ctrl+O** for an existing C# project.
2. Save with **Ctrl+S**, then select **Web** on the toolbar. Look for the globe icon in a narrow window. Studio opens a loopback preview in your default browser. The server stops when you close the project.
3. Left-click to remove a block and right-click to place one. Press **X** to walk with **WASD** and jump with **Space**. From 0.7.2, press **F8** to save the map, refresh the page and press **F9** to restore it. In an earlier version, [change the save key](#browser-requirements-and-tests) first.

On touchscreens, drag the left stick to move and tap an action on the right. In games with camera controls, drag an empty area to look around. Configure movement, camera input, labels and actions per screen with [GameTouchLayout](../src/Duxel.Game/Runtime/GameTouchControls.cs). Extra actions appear in the expandable menu.

| Goal | Files |
| --- | --- |
| Open or share a single file | Double-click `preview.html`. It includes the runtime, game, assets and notices. Copy it to another folder and play offline. |
| Serve a website | Publish only the `wwwroot` directory returned as `directoryPath`. Start at `index.html`. Relative URLs support hosting under a subpath. You can omit `preview.html` on the server. |
| Distribute a desktop game | Select **NativeAOT** or use `--publish`. Distribute the whole output folder with the executable. |

Opening the published `index.html` from disk redirects to the adjacent `preview.html`. Configure the web server to send `.wasm` as `application/wasm` and `.js` as `text/javascript`. If you serve precompressed files, include the corresponding `Content-Encoding`.

## Build Studio from source

Use the .NET 11 SDK selected by [global.json](../global.json) and the [Duxel 0.7.17 source](https://github.com/dimohy/Duxel/tree/v0.7.17). This example assumes the latter is at `../Duxel`. Run these commands in PowerShell 7 at the Duxel.Game repository root. See the [editor prerequisites](../README.md#try-the-editor) for platform requirements.

```powershell
$ErrorActionPreference = "Stop"
$feed = (New-Item -ItemType Directory -Force artifacts/duxel-0.7.17).FullName
$studio = "artifacts/studio-browser/Studio"
foreach ($id in "Duxel.App", "Duxel.Windows.App", "Duxel.Linux.App", "Duxel.Browser.App", "Duxel.Speech") {
    dotnet pack "../Duxel/src/$id" -c Release -o $feed
    if ($LASTEXITCODE) { throw $id }
}
dotnet publish tools/Duxel.GameStudio -c Release -o $studio "-p:RestoreAdditionalProjectSources=$feed"
if ($LASTEXITCODE) { throw "Studio" }
New-Item -ItemType Directory -Force "$studio/PlayerPackages" | Out-Null
Copy-Item "$feed/Duxel.*.0.7.17.nupkg" "$studio/PlayerPackages/"
dotnet "$studio/Duxel.GameStudio.dll"
```

Studio adds its adjacent `PlayerPackages` directory to the NuGet sources for player builds only. Your machine's NuGet configuration stays unchanged. The SDK may need network access for the first restore. Use only trusted projects and packages. Build and test commands can execute code under your account.

## CLI and MCP

This example creates a new project and prints the paths for preview and hosting. Open the `url` printed by the last command. Press Enter or Ctrl+C to stop serving the game.

```powershell
$cli = "artifacts/studio-browser/Studio/Duxel.GameStudio.dll"
dotnet $cli --new Games/Harbor --starter voxel
$game = dotnet $cli --project Games/Harbor --publish-web | ConvertFrom-Json
$game.previewHtml
$game.directoryPath
dotnet $cli --project Games/Harbor --play-web
```

Choose `blank`, `relay`, `voxel` or `survival` for `--starter`. Use `--publish-web` to build the files and `--play-web` to serve them on loopback. Studio reuses a build only when the project and tool versions match and the output files are intact.

In a trusted MCP workspace started with `--allow-code`, use `game_read` to get the current revision. Pass the following arguments to `game_publish`. The result includes `previewHtml`, `indexHtml` and `directoryPath`. This tool neither uploads files nor starts a server. Omit `target` for NativeAOT.

```json
{ "project": "Harbor", "revision": "<revision from game_read>", "target": "web" }
```

## Browser requirements and tests

With `Display.VSync` enabled, the player follows the browser’s animation frames. In 0.7.3, turning it off schedules the next frame through `MessageChannel`. WebGPU limits the number of pending submissions while the GPU catches up. In this mode FPS counts submitted frames per second. The browser and display refresh rate determine how many you see. From 0.7.2, [`Display.TargetFrameRate`](runtime.md#display-settings) also works in the player. It leaves out animation frames when fewer are enough.

- Use a modern browser with WebAssembly and either WebGPU or WebGL 2. The standalone file requires `DecompressionStream` and modules loaded from blob URLs. Browser policy can restrict pointer lock and gamepads.
- The player persists files in `SaveDirectory` to IndexedDB for the browser profile, origin and project name. It displays a warning if storage is unavailable. Use a stable web origin to keep saves between visits.
- The browser keeps **F5**, **F6**, **F11**, **F12** and shortcuts such as **Ctrl+S**, **Ctrl+F** and **Alt+Left**. They never reach the game, so choose other keys for the web. On a Mac, players usually hold **Fn** to press a function key. From 0.7.2, Tidekeep and Emberwatch save with **F8** in a browser and with **F5** on the desktop. In a project made from them with an earlier version, replace every `F5` with `F8` in `Scripts/Game.cs` and `Scripts/Views/Hud.cs`. **F8** then saves on the web and on the desktop, and the hints on screen match.
- Wait for the saving indicator to disappear before closing the tab. When supported, the player keeps a temporary copy of files up to 256 KiB in `localStorage` until IndexedDB commits the write. If the tab closes early, the next launch recovers the pending changes. Larger files go straight to IndexedDB.
- Visitors can inspect the published files and embedded assets. Keep private data and keys out of projects. Windows updates and desktop-only native APIs are unavailable in the browser. Use [the optional web endpoint](server.md) for browser players to join a QUIC game over WSS.
- To run the [browser checks](../tests/Test-StudioBrowser.cjs), install Node.js, `playwright-core` and Chrome. Run `node tests/Test-StudioBrowser.cjs artifacts/studio-browser/Studio/Duxel.GameStudio.dll artifacts/browser-check` with a fresh output directory. The test checks that `--publish-web` omits the inspection exports. Use `--build-test --web` to create a separate verification player or `--play-web --verify` to serve it locally. Only those builds expose `Observe` values with `?inspect=1`. Public players retain frame statistics at `window.duxel.stats`. To check the same exported files across browsers, set `DUXEL_BROWSER=chrome,msedge,firefox,webkit`. Install Chrome, Edge and the Firefox and WebKit builds for your Playwright version first. Set `DUXEL_WEBGL=software` for a separate Chromium run using SwiftShader. Set `DUXEL_RENDERER=webgpu` to check automatic selection and `DUXEL_RENDERER=webgl2` for the compatibility path.
