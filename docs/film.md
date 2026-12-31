# Render a film with Duxel.Game

[한국어](film.ko.md) · [Studio and MCP](agent-games.md) · [Film sample](../samples/Duxel.Film)

Studio 0.7.4 includes an editable ten-second walk, a Blender character and three looping landscapes. Install `Duxel.GameStudio` 0.7.4 for the MCP commands. The examples below also use the assets in this checkout.

## Prepare the source build

Use the .NET 11 SDK selected by `global.json`. Run PowerShell from the Duxel.Game root. If Duxel 0.7.11 is unavailable from your package sources, set `$duxel` to the existing Duxel 0.7.11 source folder and build the local packages once. Keep this shell open for the commands below. Use a fresh package cache when testing different local builds with the same version.

```powershell
$duxel = (Resolve-Path ../Duxel).Path
$feed = Join-Path $PWD 'artifacts/film-feed'
dotnet build "$duxel/Duxel.slnx" -c Release
if ($LASTEXITCODE) { throw 'Duxel build failed' }
foreach ($id in 'Duxel.App','Duxel.Windows.App','Duxel.Linux.App','Duxel.Browser.App') {
    dotnet pack "$duxel/src/$id/$id.csproj" -c Release --no-build -o $feed
    if ($LASTEXITCODE) { throw "$id pack failed" }
}
$env:RestoreAdditionalProjectSources = $feed
```

## Preview a frame

```powershell
$out = Join-Path $PWD "artifacts/film-$([guid]::NewGuid().ToString('N'))"
dotnet run --project samples/Duxel.Film -c Release -- preview "$out/still" 86
```

Open `still/frame.png` under `$out`. The sample draws frame 86 of 240 at 24 fps on a 1080 × 1920 canvas. The console reports the SHA-256 of the RGBA pixels. Windows uses Malgun Gothic for the Korean captions. Linux looks for `/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc`. To use your own font, place a licensed copy in `Assets` and set `font` in [film.json](../samples/Duxel.Film/Assets/film.json) to its relative path.

On Windows with Media Foundation, render a test clip, a full movie and a new mix. No separate FFmpeg installation is required. Choose a fresh or empty directory for each output. The preview and the test clip should have the same poster hash when the assets and font are unchanged.

```powershell
dotnet run --project samples/Duxel.Film -c Release -- range "$out/test" 74 22 86
dotnet run --project samples/Duxel.Film -c Release -- movie "$out/full" 86
dotnet run --project samples/Duxel.Film -c Release -- remix "$out/remixed" "$out/full/movie.mp4"
```

- `range` draws frames 74 through 95 and uses absolute frame 86 for `frame.png`. The clip's `movie.srt` starts on the clip clock. `movie` writes the full `movie.mp4` with a poster and optional SRT.
- `remix` uses the current audio settings. For an audible change, lower `foley` in the JSON before the command. It copies the original video samples, timestamps and any SRT. Match the full film size, rate and duration. Leave the source directory intact.
- To test a copy of the assets, append the absolute path of its folder after the frame, poster or source MP4. Keep the same relative asset paths below it.

## Compress an animated GLB

The source build includes `mesh-pack`. From the Duxel.Game root, reuse the new output folder above and pick an unused filename.

```powershell
dotnet run --project samples/Duxel.Film -c Release -- mesh-pack samples/Duxel.Film/Assets/Wayfarer.glb "$out/Wayfarer-small.glb"
```

The command checks the rest pose and 61 samples per clip. It compares geometry, node transforms and skin palettes before writing a smaller file. It leaves the input and existing files untouched. If the total size does not decrease it reports that result without creating the destination.

`GltfMeshCompression.PackGlb` operates on a self-contained GLB. [GltfModel.Read](../src/Duxel.Game.Content/GltfModel.cs) expands the compressed views at load time. This reduces storage and transfer size. The decoded mesh still has its original vertex count, precision and GPU footprint.

The [codec](../src/Duxel.Game.Content/GltfMeshCompression.cs) supports the [EXT_meshopt_compression](https://github.com/KhronosGroup/glTF/blob/main/extensions/2.0/Vendor/EXT_meshopt_compression/README.md) subset with `ATTRIBUTES` version 0 or `INDICES` version 1 and filter `NONE`. Keep views that need other modes, filters or versions uncompressed. The packed file requires an extension-aware reader. Keep the original GLB for other tools.

## Direct the scene

The [timeline](../samples/Duxel.Film/Assets/film.json) selects the shots. [Production.cs](../samples/Duxel.Film/Scenes/Production.cs) implements `IFilmScript.Create`, reads the document and calls `FilmProject.Create`. Choose a `model`, a PNG `sequence`, an external `plate` or a C# drawing function per shot. Use distinct names and cover the entire film in start order. Frame numbers start at zero and exclude `end`. Overlap two shots for a dissolve. Set `watercolor` on the incoming shot for a painted transition. Avoid gaps and three-way overlaps.

For the mountain pass, edit `scenes[0].parameters`. Use a 9:16 canvas for the landscape. The speed multiplier `walk` accepts 0–1.6, `wind` accepts −1.5–1.5, `lantern` accepts 0–3 and `foley` accepts 0–1. Use `fox` to include the companion and `#RRGGBB` for `coat` and `scarf`.

To check a stride, keep the shot's `name`, `start` and `end` and replace its `parameters` as shown below. Set `captions` to `[]` and remove `oilPaint` for a clear view. The inspection view supports other aspect ratios.

```json
{ "parameters": {
  "actor": "Wayfarer.glb", "walk": 1, "wind": 1, "lantern": 1,
  "fox": true, "foley": 1, "scarf": "#cc432a", "coat": "#16706e",
  "seed": 405, "studyAngle": 90, "showSkeleton": true
} }
```

Set `studyAngle` to 0 for the rear, 90 for the side or 180 for the front. The grid lines stay a quarter metre apart in world space. Look for a steady planted boot, knee clearance and weight transfer across the pelvis. The inspection view omits the fox.

For two synchronized views set `width` to 1440 and `height` to 960 at the top level, then add `"compareAngle": 0` beside `"studyAngle": 90`. You get the side on the left and the rear on the right. Both angles accept −180 to 180 degrees. Choose an even width. To return to the landscape, restore the 9:16 dimensions, remove both angle settings and turn off `showSkeleton`.

To draw the same ten seconds at 60 fps, set `frameRate` to 60, `frames` and the shot's `end` to 600, `encoding.videoBitrate` to 36000000 and `encoding.keyFrameInterval` to 60. Change the two caption ranges to `[30, 283)` and `[303, 578)` and set `fadeOutFrames` to 23 and 30 respectively. Keep `tickRate` at 120 and the audio at its original times. The renderer samples the rig at each new time. Preview frame 215 to compare against frame 86 at 24 fps.

The [editable rig](../samples/Duxel.Film/Assets/Wayfarer.blend) uses a fitted Rigify human metarig with 25 deform bones and a baked slow walk. See [motion credits and usage](../samples/Duxel.Film/Assets/Wayfarer.txt). [Walker.cs](../samples/Duxel.Film/Scenes/Walker.cs) samples the GLB. It expects this rig's named joints, base garments and a single translating clip. Use the `model` starter for an unrelated character. The painted face, hair, hands, outer garments and light are drawn in C#.

## Work through Studio MCP

Use a dedicated workspace. To enable Blender, set `DUXEL_BLENDER` to the absolute executable path in the **server environment** or put Blender on `PATH`. The included GLB works without Blender. Only use `--allow-code` for trusted scripts and assets. They run with your account's permissions.

```powershell
$workspace = (New-Item -ItemType Directory -Path "$out/workspace").FullName
dotnet run --project tools/Duxel.GameStudio -c Release -- --mcp-config --workspace $workspace --allow-code
```

Copy the printed server entry into your MCP client. Omit `--allow-code` for nine workspace and editing tools, including `film_create`. Enabling execution exposes twenty tools in total. Check `game_workspace` and `game_reference` on the connected server.

Send these `tools/call` parameters one call at a time. Replace `R1` with the revision returned by `film_create` or `game_read`, `R2` with the revision after `game_edit` and `FULL_RUN_ID` with the **full** render's `runId`. A clip cannot serve as the source for `film_replace_audio`.

```json
[
  {"name":"film_create","arguments":{"project":"Pass","starter":"lantern"}},
  {"name":"game_read","arguments":{"project":"Pass","paths":["Film/Assets/film.json","Film/Scripts/Production.cs"]}},
  {"name":"film_preview","arguments":{"project":"Pass","revision":"R1","frame":86}},
  {"name":"film_render","arguments":{"project":"Pass","revision":"R1","start":74,"count":22,"poster":86}},
  {"name":"film_render","arguments":{"project":"Pass","revision":"R1","poster":86}},
  {"name":"game_edit","arguments":{"project":"Pass","revision":"R1","edits":[
    {"path":"Film/Assets/film.json","find":"\"foley\": 1","text":"\"foley\": 0.4"}
  ]}},
  {"name":"film_replace_audio","arguments":{"project":"Pass","revision":"R2","runId":"FULL_RUN_ID"}}
]
```

- `film_create` starts a new project with `lantern` (default), `model` or `blank`. Use `game_read` for up to 512 KiB of UTF-8 text per request. Edit `Film/Scripts/*.cs` and `Film/Assets/film.json` with `game_edit`. Supply `base64` for binary assets under `Film/Assets/`. The project limit is 1,024 files and 128 MiB. After a conflict, read the new revision and reconcile the edits.
- `film_preview` compiles the current film and returns a PNG. `game_apply` tests games and rejects film edits. Supply an MCP progress token for frame counts during `film_render`. The server returns a new run directory, output paths and hashes for each export. Keep the run files for later audio replacement.

## Bring in a Blender shot

These calls continue with `R2` above. Substitute the revision returned by the first import for `R3`. The paths are relative to `Film/Assets`. Use a trusted, self-contained project with its textures packed. Blender 4.5.9 LTS was used for the sample.

```json
[
  {"name":"film_blender","arguments":{"project":"Pass","revision":"R2",
    "input":"Wayfarer.blend","destination":"Wayfarer.glb","mode":"glb","replace":true}},
  {"name":"film_blender","arguments":{"project":"Pass","revision":"R3",
    "input":"Wayfarer.blend","destination":"Steps","mode":"sequence",
    "first":1,"last":171,"step":5,"camera":"Side"}}
]
```

- `glb` exports the scene animation, skin and cameras. The export keeps at most four bone weights per vertex and omits Blender lights. `replace:true` updates the named GLB. The source blend file stays intact. For the `model` starter, set `camera` to 0 (Rear) or 1 (Side) and `showSkeleton` directly on the shot.
- `sequence` retains Blender's rendered materials, lights and shape keys. Select a new folder, a camera and an inclusive frame range inside the scene. A step of 5 samples frames 1, 6, …, 171 at 120 fps to produce 35 PNGs at 24 fps, starting with `000001.png`. The resulting rate must be an integer from 1 to 240. Use at most 16,777,216 pixels per frame and stay within the project limits. Both `sequence` and `plate` accept a camera and a step.
- An import returns a new revision and a `suggested` timeline. Preview the imported GLB using the current scene, or apply the suggestion to `Film/Assets/film.json` with `game_edit` to use the imported shot by itself. Keep any desired captions and audio in range. Check the first, middle and last frames before exporting.

## Check a long Blender shot

The `plate` mode keeps a small descriptor in the editable project. Studio stores the numbered PNGs separately in `.duxel/plates/<project>/<plateKey>/` under the workspace. The key is the SHA-256 of the descriptor bytes. Keep both parts when moving the project. Each plate supports up to 16,384 frames and 32 GiB. A missing frame is reported when the film opens, and an altered one when it is read.

Send the calls below individually. Use the revision returned by `film_create` for R1, by `film_blender` for R2 and by `game_edit` for R3. Replace `SUGGESTED_JSON_TEXT` with the returned `suggested` object serialized once as a JSON string. This replaces the starter timeline. The example renders 35 frames at 540 × 720 and 24 fps.

```json
[
  {"name":"film_create","arguments":{"project":"GuideWalk","starter":"model"}},
  {"name":"film_probe","arguments":{"project":"GuideWalk","revision":"R1","model":"Wayfarer.glb","nodes":["spine","foot.L"],"count":4}},
  {"name":"film_blender","arguments":{"project":"GuideWalk","revision":"R1","mode":"plate",
    "input":"Wayfarer.blend","destination":"Steps.plate.json","first":1,"last":171,"step":5,"camera":"Side"}},
  {"name":"game_edit","arguments":{"project":"GuideWalk","revision":"R2","edits":[
    {"path":"Film/Assets/film.json","text":"SUGGESTED_JSON_TEXT"}
  ]}},
  {"name":"film_probe_plate","arguments":{"project":"GuideWalk","revision":"R3","scene":"Shot","first":0,"count":35}},
  {"name":"film_preview","arguments":{"project":"GuideWalk","revision":"R3","frame":10,"allowProxyPlates":true}}
]
```

- `film_probe` samples named GLB nodes. `film_probe_plate` reads 1–240 frames at a time without running scripts or Blender. It accepts up to 40 megapixels per frame. Its `first` is relative to the shot. The returned zero-based plate index includes `firstImage`, so index 0 maps to `000001.png`. Compare `pngSha256` for the encoded file and `rgbaSha256` for pixels at source resolution over the shot background, before effects, captions and resizing.
- Studio's **Preview** (F5) can enlarge a smaller plate with the same aspect ratio and frame rate. MCP clients must opt in with `allowProxyPlates`. Check `result.usesProxyPlates`. Text and diagrams are drawn at the timeline resolution. Bake the original size before exporting a clip or movie. Use `frameHashes: true` on `film_render` to record the raw RGBA8 hash of each composited frame in `frames.sha256`.
- For trusted code, `glb` and `plate` also accept a Python scene builder. A plate script may define `duxel_frame(scene, frame)`. For a moving screen, tag its Blender mesh with `duxelPanel` and four local XYZ corners in `duxelCorners` (top left, top right, bottom right, bottom left). Reference the returned track by `anchor` in `scenes[].panels[]`.
- To render a GLB directly, try `bakeColors: true` with `textureSize: 2048` and inspect the suggested lighting. `renderQuality` selects shadow maps (`preview`), ray-traced shadows with one diffuse bounce (`film`) or more samples with three indirect segments and glossy reflections (`reference`). From 0.7.2, the graphics adapter [casts those rays](gpu-loops.md#cast-rays) when there is one. Render all frames of a film on one computer, because a pixel can differ by one step of 255 between adapters. Set `DUXEL_GPU` to `off` to use the CPU. With a local `DUXEL_OIDN` library, `denoise: true` uses the engine's color, albedo and normal buffers. Materials and lighting can differ from Blender. Use a plate when the original render is required.
- For a hand-authored scene set `shadows: 1` and put `traceShadows: true`, `indirectSamples: 4`, `indirectBounces: 3` and `glossyReflections: true` under `lighting`. The bounce limit is 1–4 (default 1). Glossy reflections add a GGX path at the visible surface. Later bounces are diffuse. Extra samples and bounces increase ray cost. Set `standardSrgb: true` for standard sRGB output without highlight compression. A view transform embedded in the model takes precedence.
- For skin or wax, add `"subsurface":[{"material":"Skin","distance":[0.0012,0.00055,0.0003],"weight":0.6,"samples":8}]` to `lighting`. Enable ray tracing and positive shadows. Each case-sensitive name must refer to a lit glTF material and occur once. The RGB profile scales are in metres (0.000001–1 per channel). Choose a weight greater than 0 and at most 1, and 3–32 probes. The renderer estimates this fraction of direct diffuse illumination at nearby points on the same primitive using [normalized diffusion](https://blog.selfshadow.com/publications/s2015-shading-course/burley/s2015_pbs_disney_bsdf_notes.pdf). It leaves glossy and indirect light local and does not simulate transmission or a random walk.
- With traced shadows, directional highlights use [KHR_materials_anisotropy](https://github.com/KhronosGroup/glTF/tree/main/extensions/2.0/Khronos/KHR_materials_anisotropy) strength, rotation and texture. Missing vertex tangents are derived from UVs. Degenerate directions use isotropic highlights. When baking colors, the Blender importer carries constant Principled BSDF subsurface settings into `film` and `reference` shots when each radius times scale divided by 2.5 is in range. The `preview` preset skips both effects.
- When a material has separate engine outputs, Studio reads the Cycles surface. A texture bake includes linked Principled BSDF roughness in the linear green channel of the glTF metallic-roughness map. Constant roughness stays a scalar.
- Blender 5 scenes configured for movie output can supply a view transform or a PNG sequence. Studio switches to image output during import and leaves the source file unchanged.
- When baking a texture atlas, Studio separates adjacent material slots in UV space. This gives both sides of a stripe their own edge colors for bilinear filtering. The [atlas test](../tests/Duxel.GameStudio.Mcp.Tests/BlenderAtlasTests.py) checks the samples on each side and verifies the original face indices.

```powershell
& $env:DUXEL_BLENDER --background --factory-startup --python-exit-code 1 --python tests/Duxel.GameStudio.Mcp.Tests/BlenderAtlasTests.py
```

## Check the editor and sound

Run the desktop editor against a trusted project. Save this plan as `$out/check.json`, replacing R3 with the full current lowercase revision. The command below uses the editor's toolbar actions and saves captures. Ordinary `--verify` does not run them.

```json
{"revision":"R3","steps":[{"action":"Preview","frame":10}]}
```

```powershell
dotnet run --project tools/Duxel.GameStudio -c Release -- --project "$workspace/GuideWalk" --verify "$out/check" --film-check "$out/check.json" --allow-code
```

For a real edit, use a separate test project. A step such as `{"source":"Film/Assets/dialogue.txt","find":"Good night","replace":"Sleep well","frame":10}` requires one match in an existing file. The editor checks the batch before writing and reopens the saved text. Edits persist. You can also target `Film/Assets/film.json`. After a sound job the next batch is checked against the updated source.

To prepare new audio, configure a trusted absolute `DUXEL_FILM_PROVIDER` path on the host. For a Python provider, optionally set `DUXEL_FILM_PYTHON` to the interpreter's absolute path. Studio passes `--operation`, `--source` (a copy of the assets) and `--output`. The [provider contract](../tools/Duxel.GameStudio/Projects/FilmPreparation.cs) validates returned files before applying an edit. Call `film_prepare` with `operation` set to `voice`, `score` or `mix`, then use the returned revision. Existing audio can be exported without a provider.

## Repeat a landscape

```powershell
dotnet run --project samples/Duxel.Film -c Release -- loop-preview "$out/stills" Morning
dotnet run --project samples/Duxel.Film -c Release -- loop "$out/lakes" Daybreak
```

Choose `Moonlight`, `Daybreak` or `Morning`. Omit the name to render all three. `loop-preview` saves the first image and the view at five seconds. `loop` writes a silent 1536 × 864 MP4 with independent frames and a CSV of frame times. Each 20-second film contains frames 0–479 at 24 fps. The sample checks that phase 480 matches phase 0 in both sizes and leaves the duplicate out. Append `--master` to `loop` for a raw 1920 × 1080 RGBA stream of 3,981,312,000 bytes per scene.

## Reuse the rendering code

In Studio 0.7.3, draw paper layers back to front with [FilmCanvas.Cutout](../src/Duxel.Game/Film/FilmCanvas.Cutouts.cs). Use 0 for the nearest sheet and 1 for the background. Coverage of at least half a pixel writes depth. Use `null` for ink that should keep the underlying depth. After drawing, call [UiRelief.Shade](https://github.com/dimohy/Duxel/blob/v0.7.2/src/Duxel.Core/UiRelief.cs) on the same surface for shadows. The cast vector is in pixels. Reuse one `UiRelief` per concurrent renderer. From 0.7.2, [FilmRelief](../src/Duxel.Game/Film/FilmRelief.cs) casts the same shadows on the graphics adapter.

Scripts that calculate pixels in C# can [run their loops on the graphics adapter](gpu-loops.md) with `Gpu.For`. The lake scenes above do so.

| Task | Entry point |
| --- | --- |
| Draw at a known time | [FilmFormat](../src/Duxel.Game/Film/FilmFormat.cs) maps frame indices to ticks and audio. [Film](../src/Duxel.Game/Film/Film.cs) exposes `Preview`, `SavePng` and `Render`. A `FilmSimulation` resets and advances fixed ticks when seeking. |
| Draw a character | [GltfMotion](../src/Duxel.Game.Content/Film/GltfMotion.cs) accumulates root translation per cycle. Follow `TrackPosition` for a smooth camera. [FilmMeshBuilder](../src/Duxel.Game/Film/FilmMeshBuilder.cs) and [FilmPainter](../src/Duxel.Game/Film/FilmPainter.cs) assemble and shade meshes with depth and shadows. |
| Attach moving props | [FilmCapsule.Drape](../src/Duxel.Game/Film/FilmCapsule.cs) keeps fabric clear of the legs. [FilmStrand](../src/Duxel.Game/Film/FilmStrand.cs) and [FilmPendulum](../src/Duxel.Game/Film/FilmPendulum.cs) prepare the scarf and lamp motion before drawing. |
| Time speech and music | [FilmProject](../src/Duxel.Game.Content/Film/FilmProject.cs) reads WAV files. [FilmAudio](../src/Duxel.Game/Film/FilmAudio.cs) mixes `Narration`, `Music` and `Effects`. Start, length, fades and gain offsets count 48 kHz stereo frames. `sourceStart` counts frames at the source rate. |
| Save the result | [FilmExport.Run](../src/Duxel.Game.Content/Film/FilmExport.cs) accepts a cancellation token and a `frameWritten` callback. Use [FilmCaptions](../src/Duxel.Game/Film/FilmCaptions.cs) for timed text and SRT. |
