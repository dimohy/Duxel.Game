# 게임마다 독립된 QUIC 서버 설치하기

[English](server.md) · [Studio 게임 제작](agent-games.ko.md) · [저장소](../README.ko.md)

.NET 11용 [Duxel.GameHost](../tools/Duxel.GameHost/Program.cs)는 프로세스마다 게임 모듈 하나를 실행합니다. 서버가 QUIC와 선택 사항인 WebSocket 연결, 플레이어 식별, 저장과 백업을 맡습니다. [게임 모듈](../src/Duxel.Game.Server/GameHost.cs)은 게임 규칙과 데이터 형식, 필요한 HTTP 서비스를 정의합니다. 이 예제는 0.7.3 소스에서 실행합니다.

## 첫 경기 시작하기

QUIC를 지원하는 환경에서 POSIX 셸을 열고 서버 이름과 일치하는 PEM 인증서와 키 경로를 지정하세요. 테스트는 임시 인증서를 직접 만듭니다. 아래 명령은 [돌 가져가기](../tests/Duxel.Game.Server.Tests/Stones.cs)를 실행합니다. 처음 설치할 때만 `init`으로 빈 폴더에 저장소를 만드세요. 다시 시작할 때는 마지막 명령만 실행합니다. 다른 경기는 별도 프로세스에 새 ID, 데이터 폴더, 포트를 지정합니다.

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

`dotnet tool install Duxel.GameHost --version 0.7.5 --tool-path ./.tools`로 설치한 경우 `./.tools/duxel-gamehost`에 같은 옵션을 전달하세요. ID는 영문 소문자, 숫자, 하이픈으로 1~40자까지 쓸 수 있습니다. 모듈과 의존 파일, .deps.json을 함께 배치하고 운영체제와 CPU에 맞는 네이티브 라이브러리를 사용하세요. 모듈은 서버 프로세스의 권한으로 실행되므로 신뢰하는 코드만 등록합니다.

### 게임 모듈 등록하기

.NET 11 프로젝트에서 `Duxel.Game.Server` 0.7.5를 참조하고 `IServerGame`을 구현하세요. 0.5.0부터 호스트가 실행할 게임은 [모듈 초기화 메서드](../src/Duxel.Game.Server/ServerGameModule.cs)에서 한 번만 등록합니다. 이전 모듈은 아래 예제의 `MyGame`을 실제 구현 클래스로 바꿔 추가한 뒤 다시 빌드하세요. 호스트는 등록한 함수로 인스턴스를 만들고, 등록이 없거나 중복되면 시작을 중단합니다.

```csharp
using Duxel.Game.Server;

internal static class GameEntry
{
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2255", Justification = "Server module entry point")]
    [System.Runtime.CompilerServices.ModuleInitializer]
    internal static void Register() => ServerGameModule.Register(static () => new MyGame());
}
```

## 상태와 지도 저장하기

[GameInstance.Database](../src/Duxel.Game.Server/GameDatabase.cs)의 `Read`는 한 시점의 상태를 읽습니다. `Update`의 첫 인수에는 함께 수정하는 데이터끼리 같은 번호를 지정합니다. 예를 들어 소유권 등록은 0번, 각 땅의 편집은 땅 번호를 사용합니다. 콜백 안에서 권한과 버전을 확인한 뒤 변경분을 씁니다. 예외가 나면 변경분을 버립니다. 콜백은 동기식이며 반환된 뒤에는 데이터 뷰를 사용할 수 없습니다.

- 상태와 메타데이터는 RocksDB에 저장합니다. 키의 첫 바이트 0은 호스트가 사용합니다.
- [지도](../src/Duxel.Game.Server/GameMap.cs)는 구역 번호별 `.dgm` 파일에 저장합니다. 게임이 압축한 바이트를 `PutPage(slot, revision, data)`에 넘기세요. 호스트가 파일에 먼저 기록한 뒤 상태와 위치 정보를 한꺼번에 확정합니다. 페이지 하나는 16 MiB까지 쓸 수 있습니다. 빈 데이터는 삭제를 뜻하며 변경 내역에 남습니다.
- 구역 한 곳은 `GetPage`, 범위는 `ScanPages`로 읽습니다. 변경 버전과 필요한 칸을 지정하면 읽을 양을 줄일 수 있습니다.

### 응답을 받지 못한 요청 다시 확인하기

Duxel.Game.Server 0.7.5에서는 [`GameRequestJournal`](../src/Duxel.Game.Server/GameRequestJournal.cs)을 쓸 수 있습니다. 서버가 확인한 플레이어와 동작별로 정해 둔 1바이트 코드를 넘기세요. 각 플레이어가 같은 동작을 새로 요청할 때마다 이전보다 큰 양의 정수를 번호로 씁니다. 다시 보낼 때는 번호와 요청 내용을 그대로 유지하세요. 같은 플레이어의 상태를 바꾸는 모든 작업에 `GameRequestJournal.Partition(player)`을 지정합니다. 처리 함수는 해당 파티션의 데이터만 바꾸고 외부 서비스를 호출하지 않아야 합니다.

`Apply`는 상태 변경과 변경 후 버전, 응답을 한 트랜잭션에 저장합니다. 예외가 나면 함께 취소합니다. 같은 요청이 다시 오면 `Replayed`와 저장한 결과를 돌려줍니다. 결과만 확인하려면 `Find`를 쓰세요. 기록이 남아 있는 번호를 다른 내용으로 보내면 `Conflict`가 됩니다. 마지막으로 처리한 번호 이하의 요청은 기록이 사라져도 다시 실행하지 않습니다. `Unknown`이나 `Conflict`를 받으면 서버의 현재 상태를 다시 읽으세요.

플레이어와 동작별로 최근 응답을 최대 16건까지 10분간 보관합니다. 요청은 최대 1,024바이트, 응답은 최대 4,096바이트입니다. 다음 저장이 성공할 때 만료된 기록을 정리합니다. 마지막으로 처리한 번호는 정리 후에도, 서버를 재시작한 뒤에도 유지됩니다. [취소, 재전송과 복구 검사](../tests/Duxel.Game.Server.Tests/RequestJournalTests.cs)에서 예를 볼 수 있습니다.

### 백업과 복구

서버를 종료한 뒤 같은 셸에서 아래 명령을 실행하세요. 복구는 새 경로에만 할 수 있습니다. 호스트가 인스턴스와 게임 종류, 체크섬이 일치하는지 확인합니다. Linux에서 운영 중에 백업하려면 시작할 때 `--backup-directory`를 지정한 뒤 해당 프로세스에 SIGHUP을 보내세요. 압축 파일에는 플레이어 정보가 들어 있으므로 접근 권한을 제한하세요.

```sh
stone_host --operation backup --data ./artifacts/one --archive ./artifacts/one.zip
stone_host --operation restore --data ./artifacts/recovered --archive ./artifacts/one.zip
```

## Studio 플레이어 연결하기

[GameConnection](../src/Duxel.Game/Network/GameConnection.cs)은 .NET 11용 게임 라이브러리에 포함됩니다. 취소 토큰, 사용자 전용 저장 폴더, 인증서의 SHA-256 지문을 준비하세요. 지문은 16진수로 적습니다. 인증서를 교체할 때는 클라이언트 지문도 갱신하세요. 플레이어 프로필은 게임을 다시 열어도 유지됩니다.

```csharp
using Duxel.Game;

var profile = GameProfile.Open(saveDirectory, host, "one");
await using var client = await GameConnection.ConnectAsync(host, 32781, "one", profile, certificateSha256, ct);
var move = await client.RequestAsync(1, new byte[] { 2 }, ct);
```

연결할 때 인스턴스 ID를 확인합니다. 이후 한 연결에서 최대 16개의 양방향 스트림으로 여러 명령을 주고받습니다. 서버가 확인한 플레이어 ID와 연결마다 다른 ID가 모듈에 전달됩니다. 요청은 512 KiB, 응답은 4 MiB까지 보낼 수 있습니다. 규칙에 어긋난 요청은 짧은 `GameError` 코드로 거부하세요. 동시 요청은 순서가 달라질 수 있으니 쓰기 작업을 순서대로 처리하거나 리비전을 대조합니다. 영구 데이터는 `GameInstance.Database`에 기록하고 접속 중에만 필요한 상태는 `Disconnected`에서 정리합니다.

## 브라우저에서도 같은 게임에 접속하기

호스트를 시작할 때 `--web-origin https://game.example.com`을 추가하면 내부 서비스 포트의 `/games/one/socket`이 열립니다. 생략하면 웹 연결을 받지 않습니다. HTTPS 프록시에서 `/socket`을 이 경로로 연결하고 Origin과 WebSocket 업그레이드 헤더를 전달하세요. 게임 인스턴스 이름이 다르면 경로의 `one`도 바꾸세요. 테스트용 루프백 주소에서만 평문 WS를 허용합니다.

```csharp
var profile = GameProfile.Open(saveDirectory, "game.example.com", "one");
await using var game = OperatingSystem.IsBrowser()
    ? await GameConnection.ConnectWebSocketAsync(new Uri("wss://game.example.com/socket"), "one", profile)
    : await GameConnection.ConnectAsync("game.example.com", 32781, "one", profile, certificateSha256);
```

웹은 바이너리 WebSocket 한 개를 유지하고 Windows와 Linux는 QUIC 스트림을 사용합니다. 두 경로는 같은 플레이어 식별, 게임 프로토콜 버전, 모듈 명령과 권한 검사를 공유합니다. 각 브라우저 프로필과 데스크톱의 저장 공간은 서로 다릅니다.

웹 하위 프로토콜은 `duxel-game.v1`입니다. 한 메시지에 4바이트 요청 번호, 1바이트 명령 또는 응답 상태, 4바이트 본문 길이와 본문이 들어갑니다. 정수는 리틀 엔디언입니다. 요청 번호로 응답을 찾아 최대 16개 요청을 함께 처리합니다. 지도 작업 중에도 이동 요청을 처리할 수 있지만 이미 전송 중인 응답의 순서는 TCP를 따릅니다. MCP는 별도 HTTPS 경로를 씁니다.

## 배포하기

Windows용 Studio NativeAOT 플레이어는 대상 아키텍처에 맞는 .NET 런타임 팩에서 `msquic.dll`과 고지 파일을 가져옵니다. `out` 폴더 전체를 배포하고 배포본으로 서버에 접속해 보세요. Linux에서는 플레이어와 호스트가 실행되는 환경에 `libmsquic`이 필요합니다.

게임 포트에는 UDP를 사용합니다. 부가 서비스의 TCP 포트는 서버 내부에서만 열립니다. 원격 MCP가 필요하면 모듈에서 인증을 처리하고 `/games/one/mcp`처럼 게임마다 고유한 경로를 할당하세요. HTTPS 역방향 프록시에서는 해당 경로만 공개합니다. Studio의 표준 입출력 MCP는 로컬 프로젝트를 편집하는 별도 도구입니다. 배포본에는 개인 키와 플레이어 프로필을 넣지 마세요.

복셀 월드의 청크를 스트리밍할 때는 `VoxelWorld.ReplaceChunk(chunk, cells)`를 씁니다. 16³ 청크 하나에 담긴 재료 번호 4,096개를 X, Y, Z 순으로 채우되 X가 가장 빨리 바뀌도록 합니다. 빈 범위를 전달하면 청크를 내리고, 이웃한 여섯 방향의 접합면도 갱신합니다.

## 이동과 월드 갱신 분리하기

`IServerGame.ProtocolVersion`은 게임별 메시지 형식의 버전입니다. 기본값은 1입니다. 다른 버전으로 바꾸면 클라이언트도 `ConnectAsync`에 인증서 지문 다음 인수로 같은 값을 전달합니다. 다르면 첫 연결에서 `protocol_mismatch`로 거부합니다.

명령 0은 연결과 스트림 관리용입니다. 이동처럼 반복하는 명령은 `await using var poses = await client.OpenChannelAsync(2, ct);`로 양방향 스트림 하나를 열고 `await poses.ExchangeAsync(payload, ct)`로 같은 명령을 계속 보냅니다. 한 채널에서는 앞선 응답을 받은 뒤 다음 요청을 보냅니다. 나머지 스트림에서는 `RequestAsync`로 청크를 읽거나 채팅할 수 있습니다. 전송 도중에 취소하면 채널을 닫고 다시 여세요.

[RemoteMotion](../src/Duxel.Game/Network/RemoteMotion.cs)은 서버 시각으로 속도를 구해 기본 120ms까지 원격 플레이어의 위치를 예측합니다. `Advance`에 충돌 제한 함수를 전달하세요. [HeightField](../src/Duxel.Game/Voxels/HeightField.cs)는 가장자리를 고정한 채 지면을 올리거나 낮추고 평탄화하거나 부드럽게 만듭니다. `Height`와 `Mesh`는 같은 삼각형을 사용합니다.
