# Studio 게임에 근거리 음성 대화 붙이기

Studio 프로젝트의 `Assets/voice.json` 한 파일을 클라이언트와 서버가 공유한다. 이 파일을 추가하면 Studio가 Windows와 웹 플레이어에 관리형 Opus 코덱과 라이선스를 넣는다. 웹 배포에는 `duxel/voice-worklet.js`도 포함한다. 음성을 사용하지 않는 프로젝트에는 이 의존성이 없다.

```json
{ "command": 54, "fullVolume": 12, "range": 24 }
```

* `command`에 게임의 다른 요청과 겹치지 않는 번호(1~255)를 지정한다. 두 거리의 단위는 게임 좌표 단위와 같다. 예시에서는 1이 1m이다.
* Studio MCP에서 `game_edit`으로 파일을 추가하고 `game_read`의 `voice`와 `revision`을 확인한다. `game_reference`에 `GameScript`와 `OpenVoice`를 지정하면 설치된 API를 볼 수 있다. `game_build`로 컴파일한 뒤 `game_publish`로 배포한다. 잘못된 범위와 번호는 빌드 전에 거부한다.
* 웹에서는 HTTPS 또는 로컬 개발 주소를 사용한다. 새 탭에서는 먼저 화면을 눌러 소리 재생을 허용한다. 마이크를 켤 때만 접근 권한을 요청한다. 탭을 숨기거나 입력 장치가 끊기면 마이크를 해제한다. Windows에서는 기본 녹음 장치와 재생 장치를 사용한다. 스피커 소리가 되돌아오는 환경에서는 헤드셋을 권장한다.

## 서버

게임 모듈에서 같은 설정 파일을 읽어 월드별로 `GameVoiceRoom`을 하나씩 만든다. 게임의 위치 검증을 통과한 플레이어만 등록한다. 입장·이동·순간 이동·좌석 변경을 반영한 뒤 `Move`를 호출하고, 정지 중에도 2.5초 안에 위치를 갱신한다. 연결 종료와 세션 만료 때 모두 `Leave`를 호출한다.

```csharp
var settings = GameVoiceSettings.Parse(File.ReadAllBytes(GameVoiceSettings.Asset));
var voice = new GameVoiceRoom(settings.FullVolume, settings.Range);
voice.Move(player, x, y, z);
// IServerGame.HandleAsync에서 게임의 잠금을 잡기 전에 분기한다.
if (command == settings.Command) return voice.HandleAsync(player, body, ct);
// IServerGame.Disconnected 또는 만료 처리에서 실행한다.
voice.Leave(player);
```

서버는 기존 QUIC 또는 WebSocket 세션으로 참여자를 구분한다. 별도 인증 키나 클라이언트가 보낸 음성용 좌표를 사용하지 않는다. 서버가 소리를 보낼 때와 수신자가 가져갈 때 모두 3차원 거리를 확인한다. 같은 월드의 다른 접속자 중 12m 안에서는 원래 음량으로 들리고 24m에 이르면 패킷을 받지 않는다. 거리별 음량은 서버가 지정하고 플레이어에서 적용한다. 서버는 200ms가 지난 음성을 전달하지 않으며 파일이나 데이터베이스에 기록하지 않는다. 전송 구간은 기존 암호화 연결을 사용한다. 서버는 압축된 패킷을 처리하며 종단 간 암호화는 제공하지 않는다.

## 게임 스크립트

첫 위치를 서버가 받아들인 뒤 기존 `GameConnection`으로 `OpenVoice`를 호출한다. `GameVoiceChat`을 게임 스레드에서 사용하고 네트워크를 다시 연결할 때는 새 세션을 연다.

```csharp
_voice = OpenVoice(connection);                 // 마이크는 꺼져 있다.
_voice.Pump();                                  // 매 틱 호출한다.
_voice.SetMicrophone(true);                     // 사용자가 켜기를 눌렀을 때만 호출한다.
_voice.SetMicrophone(false);                    // 끈 뒤에도 주변 목소리는 들린다.
await _voice.DisposeAsync();                    // 게임 연결을 닫기 전에 실행한다.
```

화면에는 `Microphone`의 상태와 `Speaking`, `Hearing`을 표시한다. 권한을 기다리는 동안 다시 누르면 취소할 수 있게 한다. `Denied`, `Unavailable`, `Interrupted`는 각각 권한 차단, 장치 사용 불가, 입력 중단을 뜻한다. `Fault`가 생기면 기존 세션을 닫고 마이크를 끈 상태로 다시 연결한다.

입력은 16kHz 모노로 40ms씩 나누며 무음 전송을 줄인다. 수신 채널은 음성이 없을 때 최대 1.5초 동안 기다린다. 송신과 위치 갱신은 서로 독립적이다. 테스트에서는 `IGameVoiceDevice`를 주입해 실제 장치를 열지 않고 입력과 출력을 확인할 수 있다. 음성 압축에는 [Concentus 2.2.3](https://www.nuget.org/packages/Concentus/2.2.3)을 사용한다.
