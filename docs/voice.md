# Proximity voice, effects and music in Studio

[한국어](voice.ko.md) · [Runtime](runtime.md) · [Studio MCP](agent-games.md)

## Let nearby players hear each other

Share one `Assets/voice.json` file between the Studio project and its server. Assign an unused command from 1 to 255. Distances use the same units as player positions.

```json
{ "command": 54, "fullVolume": 12, "range": 24 }
```

Use `game_edit` to add the file and `game_read` to check `voice` and `revision`. Look up `GameScript.OpenVoice` with `game_reference`. Studio includes the Opus codec, its license and, for web voice, an audio worklet. Music and voice can be enabled independently.

Create one room per world in the [server module](server.md). Use accepted positions, including after a teleport or a seat change. Refresh each position within 2.5 seconds even when the player stands still.

```csharp
var settings = GameVoiceSettings.Parse(File.ReadAllBytes(GameVoiceSettings.Asset));
var voice = new GameVoiceRoom(settings.FullVolume, settings.Range);
voice.Move(player, x, y, z);
// In IServerGame.HandleAsync, before taking the game lock
if (command == settings.Command) return voice.HandleAsync(player, body, ct);
// On disconnect or expiry
voice.Leave(player);
```

The server checks 3D distance at send and delivery. In this example, the gain stays at full volume through 12 units and fades to silence at 24. The room uses the existing player connection and drops audio older than 200 ms. It does not save recordings. Use a headset to reduce echo.

After the server accepts the player's first position, open the voice session on the existing `GameConnection`. On the web, use HTTPS or localhost. A user gesture can resume playback. A device picker may need permission to read microphone labels. Show the picker only when the user asks to use a microphone.

```csharp
_voice = OpenVoice(connection);                    // Starts muted
_voice.Pump();                                     // Each game tick
var inputs = await _voice.GetMicrophonesAsync();    // When opening the picker
// Show inputs.Devices and handle inputs.Error. Use the chosen Id below.
_voice.SetMicrophone(true, selectedId);
_voice.SetMicrophone(false);                       // Listening continues
await _voice.DisposeAsync();                       // Before leaving or reconnecting
```

Mute before switching devices. An empty ID selects the system default. Keep the chosen ID while toggling, and offer another choice if the device disappears. Show `Microphone`, `Speaking` and `Hearing` separately. Handle `Denied`, `Unavailable` and `Interrupted` without turning the microphone on again. Tests can supply an `IGameVoiceDevice` instead of opening hardware.

## Local dictation

Add `Assets/speech.json` alongside `Assets/voice.json`. Prepare the two language folders with [Duxel.Speech](https://github.com/dimohy/Duxel/blob/main/docs/speech.md) and serve them with their notices. Models are separate downloads. Review the Korean model terms before use. **Powered by Moonshine AI**.

```json
{
  "desktop": "https://example.org/play/speech/v1/",
  "web": "speech/v1/",
  "idleSeconds": 180,
  "mobileIdleSeconds": 60,
  "words": [{"term": "모아뜰", "aliases": ["모아들"], "phonetic": true}]
}
```

Select the mode only on a local gesture. Keep the language explicit. The selection does not enable a muted microphone.

```csharp
if (chat.SupportsSpeech)
    chat.SetMode(GameVoiceMode.Text, GameSpeechLanguage.Korean);
chat.Pump();
if (chat.ReadTranscript() is { } text) draft = text;
```

Use `GameSpeechLanguage.English` for English. `GameVoiceMode.Voice` restores audio. Changing modes discards pending samples. In text mode the device still plays incoming voice. Outgoing samples stay local, including on recognition failure. Check `SpeechState` and `SpeechError`. After the idle interval the selected model is released. New speech reloads it with a short pre-roll.

Isolated taps leave an idle model asleep. Rebuild a project with dictation enabled in Studio 0.7.5 to use Duxel.Speech 0.7.17 and its checks for reverberating claps. If the result is uncertain, drafts and captions stay empty and the lexicon does not run. In a room with an echo, clap once and then several times. Check that no text appears. Say “yes” and check that your reply appears.

For a private editor, mute first, select `GameVoiceMode.Draft` and call `ReadDraft()`. This input never reaches `ReadTranscript()`. Wait until `SpeechPending` is false and the author approves before posting. Drafts allow 90 seconds for the first model download. Public captions expire after 12 seconds. Mute on exit and require a new gesture to transmit.

Use `GameVoiceRoom.CaptureAudience(player)` when receiving a caption. Check `audience.Contains(id, connectionId)` on delivery, including chat history. Discard the snapshot with its message. The audience includes nearby players without microphones. For ordinary audio the speaker uploads each Opus frame once. The server shares the encoded buffer and sends a reply per listening connection. The bounded 48-frame queue drops the oldest data on overflow.

## Effects and background music

For PCM effects, create a `GameEffects` instance once per session. For background music, add `Assets/music.json` containing only `{"opus":true}` to the Studio project, then rebuild the player. Verify `music.opus` and the new revision through `game_read`. Look up `GameEffects.RegisterMusicAsync` with `game_reference`.

```csharp
var output = new GameEffects(capacity: 16);
output.Register(1, SoundClip.DecodeWave(wavBytes));
var step = output.Play(1, gain: 0.25f, pan: -0.2f);
if (output.SupportsMusic)
{
    await output.RegisterMusicAsync(2, oggBytes);
    var song = output.Play(2, gain: 0.2f, loop: true);
    if (song != default) output.SetMix(song, 0.35f);
}
```

Use a single mono or stereo Ogg Opus stream with 20 ms packets, zero header gain and complete packets on every page. [OpusTrack](../src/Duxel.Game/Audio/OpusTrack.cs) checks page order, checksums, maximum size (4,000,000 bytes) and duration (240 seconds). Windows decodes with [Concentus 2.2.3](https://www.nuget.org/packages/Concentus/2.2.3). The browser uses Web Audio.

Await registration before using the key. Reserve a free channel for a transition. Start the next loop on a separate key, adjust both gains with `SetMix` each frame and stop the old loop when its gain reaches zero. Check for a default handle when no channel is free. Call `Unregister` to free a buffer and `Dispose` when the session ends.

Studio's silent desktop playtests advance playback on simulation ticks. A one-frame sound occupies the only channel during a tick and releases it on the next one. The [MCP test](../tests/Duxel.GameStudio.Mcp.Tests/Program.cs) checks this with five consecutive inputs. Listen to a running player to check the actual mix.
