# Studio 게임에 근거리 음성 대화와 소리 넣기

[English](voice.md) · [런타임](runtime.ko.md) · [Studio MCP](agent-games.ko.md)

## 가까운 사람과 대화하기

Studio 프로젝트와 서버에서 같은 `Assets/voice.json`을 사용하세요. `command`에는 1~255 중 다른 요청과 겹치지 않는 번호를 지정합니다. 거리 단위는 게임 속 좌표와 같습니다.

```json
{ "command": 54, "fullVolume": 12, "range": 24 }
```

Studio MCP의 `game_edit`으로 파일을 추가하고 `game_read`로 `voice`와 `revision`을 확인하세요. `game_reference`에서 `GameScript.OpenVoice`의 매개변수를 확인할 수 있습니다. Studio가 Opus 코덱과 라이선스를 포함하고, 웹판에는 음성 처리용 `duxel/voice-worklet.js`도 넣습니다. 음성 대화와 배경음악은 각각 따로 켤 수 있습니다.

[서버 모듈](server.ko.md)에서 월드마다 `GameVoiceRoom`을 하나씩 만드세요. 이동하거나 순간 이동할 때, 의자에 앉을 때 서버가 확인한 위치를 반영합니다. 가만히 있어도 2.5초 안에 위치를 갱신하세요.

```csharp
var settings = GameVoiceSettings.Parse(File.ReadAllBytes(GameVoiceSettings.Asset));
var voice = new GameVoiceRoom(settings.FullVolume, settings.Range);
voice.Move(player, x, y, z);
// IServerGame.HandleAsync에서 게임의 잠금을 잡기 전에 분기합니다.
if (command == settings.Command) return voice.HandleAsync(player, body, ct);
// 접속이 끊기거나 세션이 만료되면 방에서 내보냅니다.
voice.Leave(player);
```

서버는 음성을 보낼 때와 받을 때 모두 세 축의 좌표로 거리를 계산합니다. 한 칸이 1m인 예제라면 12m까지는 원래 음량으로 들리고, 그 너머부터 점점 작아지다가 24m에 이르면 들리지 않습니다. 기존 QUIC 또는 WebSocket 연결로 사용자를 구분하고 200ms가 지난 음성은 버립니다. 서버는 음성을 녹음하지 않습니다. 연결 구간은 암호화하지만 종단 간 암호화는 지원하지 않습니다. 소리가 울릴 때는 헤드셋을 권합니다.

서버가 첫 위치를 확인한 뒤 기존 `GameConnection`으로 음성 세션을 여세요. 웹에서는 HTTPS나 로컬 개발 주소를 사용합니다. 먼저 화면을 눌러 재생을 허용하세요. 브라우저가 장치 이름을 보여 주려면 마이크 권한이 필요할 수 있습니다. 사용자가 마이크를 쓰겠다고 했을 때 선택 창을 여세요.

```csharp
_voice = OpenVoice(connection);                  // 처음에는 마이크가 꺼져 있습니다.
_voice.Pump();                                   // 매 틱 호출합니다.
var inputs = await _voice.GetMicrophonesAsync();  // 선택 창을 열 때 호출합니다.
// inputs.Error를 확인한 뒤 inputs.Devices에서 선택한 Id를 전달합니다.
_voice.SetMicrophone(true, selectedId);
_voice.SetMicrophone(false);                     // 주변 목소리는 계속 들립니다.
await _voice.DisposeAsync();                     // 접속을 끊거나 다시 연결하기 전에 호출합니다.
```

장치를 바꿀 때는 먼저 마이크를 끄세요. ID가 빈 문자열이면 시스템 기본 장치를 씁니다. 켜고 끌 때는 선택한 ID를 유지하고 장치가 사라지면 다시 선택할 수 있게 하세요. `Microphone`, `Speaking`, `Hearing`을 구분해서 보여 주세요. `Denied`, `Unavailable`, `Interrupted`는 각각 권한 차단, 장치 사용 불가, 입력 중단을 뜻합니다. 이때 임의로 마이크를 다시 켜지 마세요. `Fault`가 발생하면 기존 세션을 닫고 마이크를 끈 상태로 다시 연결합니다.

입력은 16kHz 모노로 40ms씩 나눠 무음 전송을 줄입니다. 수신 채널은 음성이 없을 때 최대 1.5초 동안 기다립니다. 테스트에서는 `IGameVoiceDevice`를 전달하면 실제 장치를 열지 않고 입출력을 확인할 수 있습니다.

## 기기에서 받아쓰기

`Assets/voice.json`과 함께 `Assets/speech.json`을 추가하세요. [Duxel.Speech 안내](https://github.com/dimohy/Duxel/blob/main/docs/speech.ko.md)에 따라 언어별 모델과 이용 조건을 서버에 올립니다. 게임은 선택한 언어의 모델만 별도로 내려받습니다. 한국어 모델의 이용 조건도 확인하세요. **Powered by Moonshine AI**.

```json
{
  "desktop": "https://example.org/play/speech/v1/",
  "web": "speech/v1/",
  "idleSeconds": 180,
  "mobileIdleSeconds": 60,
  "words": [{"term": "모아뜰", "aliases": ["모아들"], "phonetic": true}]
}
```

플레이어가 직접 모드와 언어를 선택할 때 `SetMode`를 호출하세요. 꺼진 마이크는 그대로 유지됩니다.

```csharp
if (chat.SupportsSpeech)
    chat.SetMode(GameVoiceMode.Text, GameSpeechLanguage.Korean);
chat.Pump();
if (chat.ReadTranscript() is { } text) draft = text;
```

영어는 `GameSpeechLanguage.English`를 선택합니다. `GameVoiceMode.Voice`로 바꾸면 목소리를 보냅니다. 모드를 바꾸면 이전 입력을 비웁니다. 받아쓰는 동안 상대방의 목소리는 들리지만 내 음성은 기기에서만 처리합니다. 인식에 실패해도 목소리를 전송하지 않습니다. `SpeechState`와 `SpeechError`를 확인하세요. 일정 시간 말이 없으면 모델을 해제하고 다음에 말할 때 첫소리를 잠시 보관하면서 모델을 다시 불러옵니다.

짧은 충격음이 간헐적으로 들릴 때는 모델이 대기 상태를 유지합니다. 받아쓰기를 켠 프로젝트를 Studio 0.7.3으로 다시 빌드하면 Duxel.Speech 0.7.2가 박수의 잔향과 짧은 대답을 구별합니다. 인식 결과가 불분명하면 사전을 적용하지 않고 초안과 자막을 비워 둡니다. 울림이 있는 방에서 박수를 한 번 친 뒤 여러 번 연달아 쳐 보세요. 글자가 생기지 않는지, 이어서 “네”라고 말하면 대답이 표시되는지 확인하세요.

비공개 글쓰기는 먼저 마이크를 끄고 `GameVoiceMode.Draft`를 선택한 뒤 `ReadDraft()`로 받아쓰세요. 이때 `ReadTranscript()`로는 초안을 읽을 수 없습니다. `SpeechPending`이 거짓이고 작성자가 내용을 확인한 뒤에 글을 올리세요. 처음 모델을 내려받느라 늦을 수 있어 초안은 90초까지 인식을 기다립니다. 주변 채팅은 12초가 지나면 보내지 않습니다. 화면을 나갈 때는 마이크를 끄고 사용자가 다시 켤 때까지 기다리세요.

서버가 받아쓴 문장을 받으면 `GameVoiceRoom.CaptureAudience(player)`로 그때 근처에 있던 사람을 확인합니다. 대화 기록을 포함해 글을 보낼 때마다 `audience.Contains(id, connectionId)`로 다시 확인하세요. 글을 지울 때 이 정보도 함께 버립니다. 마이크가 없는 사람도 근처에 있으면 글을 받을 수 있습니다. 목소리를 전할 때는 화자가 Opus로 압축한 음성을 한 번만 올립니다. 서버는 압축한 데이터를 공유하고 청자별로 응답을 보냅니다. 한 청자의 대기열이 48프레임을 넘으면 가장 오래된 소리부터 버립니다.

## 효과음과 배경음악

PCM 효과음은 세션마다 `GameEffects`를 한 번 만들어 사용합니다. 배경음악을 재생하려면 Studio 프로젝트의 `Assets/music.json`에 `{"opus":true}`만 넣고 플레이어를 다시 빌드하세요. MCP의 `game_read`로 `music.opus`와 새 `revision`을 확인하고, `game_reference`에서 `GameEffects.RegisterMusicAsync`를 찾아보세요.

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

한 곡을 모노 또는 스테레오 Ogg Opus 스트림 하나로 준비하세요. 패킷 길이는 20ms, 헤더의 게인은 0으로 설정합니다. 패킷이 여러 페이지에 걸치지 않아야 합니다. [OpusTrack](../src/Duxel.Game/Audio/OpusTrack.cs)은 페이지 순서와 체크섬, 파일 크기와 재생 시간을 확인합니다. 최대 크기는 4,000,000바이트이고 길이는 240초입니다. Windows에서는 [Concentus 2.2.3](https://www.nuget.org/packages/Concentus/2.2.3), 웹에서는 Web Audio로 소리를 재생합니다.

등록이 끝난 뒤 번호를 사용하세요. 곡을 바꿀 때 쓸 채널을 하나 남겨 두고, 다음 곡을 별도 번호로 재생합니다. 매 프레임 `SetMix`로 두 곡의 음량을 조절하다가 이전 곡의 음량이 0에 이르면 멈추세요. 빈 채널이 없으면 `Play`가 기본값을 돌려줍니다. 다 쓴 버퍼는 `Unregister`로 해제하고 세션을 끝낼 때 `Dispose`를 호출합니다.

Studio에서 소리를 내지 않고 PC 게임을 검사할 때도 게임 시간에 맞춰 소리를 처리합니다. 한 프레임짜리 소리를 재생하면 같은 틱에는 해당 채널이 차 있고 다음 틱에 비워집니다. [MCP 검사](../tests/Duxel.GameStudio.Mcp.Tests/Program.cs)에서 연속 입력 다섯 번으로 이 동작을 확인합니다. 실제 음량과 어울림은 게임을 실행해서 들어 보세요.
