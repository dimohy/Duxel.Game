# 하나의 QUIC 포트에서 여러 게임 실행하기

[English](server.md) · [Studio 게임 제작](agent-games.ko.md) · [저장소](../README.ko.md)

저장소의 0.4.787에는 .NET 11 기반 [Duxel.GameHost](../tools/Duxel.GameHost/Program.cs)와 모듈 개발용 [Duxel.Game.Server](../src/Duxel.Game.Server/GameHost.cs)가 들어 있습니다. 게임 모듈이 게임 규칙과 데이터 저장, 필요한 HTTP 서비스를 담당합니다. 공용 호스트는 QUIC 연결과 플레이어 식별, 게임별 데이터 폴더를 관리합니다. 이 버전은 소스에서 실행하거나 로컬에서 패키지로 만들어 사용하세요.

## 독립된 두 경기 열기

QUIC를 지원하는 환경에서 클라이언트가 접속할 호스트 이름에 맞는 PEM 인증서와 개인 키를 준비합니다. 아래는 POSIX 셸에서 실행하는 예입니다. 두 파일의 경로를 바꾸세요. 테스트는 자체 임시 인증서를 만듭니다. 마지막 명령은 [Stones 클래스](../tests/Duxel.Game.Server.Tests/Stones.cs) 하나로 경기를 두 개 엽니다.

```sh
dotnet build Duxel.Game.slnx -c Release
dotnet run --no-build --project tests/Duxel.Game.Server.Tests -c Release -- ./artifacts/stone-tests
dotnet run --no-build --project tools/Duxel.GameHost -c Release -- \
  --games one=tests/Duxel.Game.Server.Tests/bin/Release/net11.0/Duxel.Game.Server.Tests.dll,two=tests/Duxel.Game.Server.Tests/bin/Release/net11.0/Duxel.Game.Server.Tests.dll \
  --data ./artifacts/stone-worlds --bind 127.0.0.1 --port 32781 --services 32782 \
  --cert /path/to/server.pem --key /path/to/private.key
```

로컬에서 만든 .NET 도구를 설치했다면 `duxel-gamehost`에 같은 옵션을 전달하면 됩니다. 모듈마다 매개변수 없는 공개 생성자를 갖춘 `IServerGame` 구현 클래스 하나를 공개합니다. 같은 모듈로 여러 경기를 열면 경기마다 별도 객체가 만들어집니다. ID에는 영문 소문자, 숫자, 하이픈을 1~40자까지 씁니다. 모듈과 의존 파일, .deps.json을 함께 배치하고 운영체제와 CPU에 맞는 네이티브 라이브러리를 사용하세요. 모듈은 서버 프로세스의 권한으로 실행되므로 신뢰하는 코드만 등록합니다.

## Studio 플레이어 연결하기

[GameConnection](../src/Duxel.Game/Network/GameConnection.cs)은 .NET 9 이상용 게임 빌드에 포함됩니다. 취소 토큰, 사용자 전용 저장 폴더, 인증서의 SHA-256 지문을 준비하세요. 지문은 16진수로 적습니다. 인증서를 교체할 때는 클라이언트 지문도 갱신하세요. 플레이어 프로필은 게임을 다시 열어도 유지됩니다.

```csharp
using Duxel.Game;

var profile = GameProfile.Open(saveDirectory, host, "one");
await using var client = await GameConnection.ConnectAsync(host, 32781, "one", profile, certificateSha256, ct);
var move = await client.RequestAsync(1, new byte[] { 2 }, ct);
```

처음 연결할 때 게임을 선택합니다. 이후 한 연결에서 최대 16개의 양방향 스트림으로 여러 명령을 주고받습니다. 서버가 확인한 플레이어 ID와 연결마다 다른 ID가 모듈에 전달됩니다. 요청은 512 KiB, 응답은 4 MiB까지 보낼 수 있습니다. 규칙에 어긋난 요청은 짧은 `GameError` 코드로 거부하세요. 동시 요청은 순서가 달라질 수 있으니 쓰기 작업을 순서대로 처리하거나 리비전을 대조합니다. 영구 데이터는 `GameInstance.DataDirectory`에 보관하고 접속 중에만 필요한 상태는 `Disconnected`에서 정리합니다.

## 배포하기

Windows용 Studio NativeAOT 플레이어는 대상 아키텍처에 맞는 .NET 런타임 팩에서 `msquic.dll`과 고지 파일을 가져옵니다. `out` 폴더 전체를 배포하고 배포본으로 서버에 접속해 보세요. Linux에서는 플레이어와 호스트가 실행되는 환경에 `libmsquic`이 필요합니다.

게임 포트에는 UDP를 사용합니다. 부가 서비스의 TCP 포트는 서버 내부에서만 열립니다. 원격 MCP가 필요하면 모듈에서 인증을 처리하고 `/games/one/mcp`처럼 게임마다 고유한 경로를 할당하세요. HTTPS 역방향 프록시에서는 해당 경로만 공개합니다. Studio의 표준 입출력 MCP는 로컬 프로젝트를 편집하는 별도 도구입니다. 배포본에는 개인 키와 플레이어 프로필을 넣지 마세요.

복셀 월드의 청크를 스트리밍할 때는 `VoxelWorld.ReplaceChunk(chunk, cells)`를 씁니다. 16³ 청크 하나에 담긴 재료 번호 4,096개를 X, Y, Z 순으로 채우되 X가 가장 빨리 바뀌도록 합니다. 빈 범위를 전달하면 청크를 내리고, 이웃한 여섯 방향의 접합면도 갱신합니다.

## 이동과 월드 갱신 분리하기

`IServerGame.ProtocolVersion`은 게임별 메시지 형식의 버전입니다. 기본값은 1입니다. 다른 버전으로 바꾸면 클라이언트도 `ConnectAsync`에 인증서 지문 다음 인수로 같은 값을 전달합니다. 다르면 첫 연결에서 `protocol_mismatch`로 거부합니다.

명령 0은 연결과 스트림 관리용입니다. 이동처럼 반복하는 명령은 `await using var poses = await client.OpenChannelAsync(2, ct);`로 양방향 스트림 하나를 열고 `await poses.ExchangeAsync(payload, ct)`로 같은 명령을 계속 보냅니다. 한 채널에서는 앞선 응답을 받은 뒤 다음 요청을 보냅니다. 나머지 스트림에서는 `RequestAsync`로 청크를 읽거나 채팅할 수 있습니다. 전송 도중에 취소하면 채널을 닫고 다시 여세요.

[RemoteMotion](../src/Duxel.Game/Network/RemoteMotion.cs)은 서버 시각으로 속도를 구해 기본 120ms까지 원격 플레이어의 위치를 예측합니다. `Advance`에 충돌 제한 함수를 전달하세요. [HeightField](../src/Duxel.Game/Voxels/HeightField.cs)는 가장자리를 고정한 채 지면을 올리거나 낮추고 평탄화하거나 부드럽게 만듭니다. `Height`와 `Mesh`는 같은 삼각형을 사용합니다.
