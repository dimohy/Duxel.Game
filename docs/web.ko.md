# Studio에서 웹 게임 내보내기

[English](web.md) · [Studio 사용법](studio.ko.md) · [MCP 연결](agent-games.ko.md)

**Web** 버튼은 C# 게임과 장면, 에셋을 CoreCLR NativeAOT로 컴파일해 브라우저에서 실행합니다. [Duxel 렌더러](https://github.com/dimohy/Duxel/blob/main/docs/browser.ko.md)는 WebGPU를 우선 사용하고 초기화할 수 없으면 WebGL 2로 전환합니다. [모아뜰](https://moa.slogs.dev/play/)과 [WebGL 2 호환 모드](https://moa.slogs.dev/play/?renderer=webgl2)에서 비교해 보세요.

NuGet에서 설치하려면 `dotnet tool install Duxel.GameStudio --version 0.7.4 --tool-path ./.tools`를 실행하고 `./.tools/duxel-studio`를 여세요. 웹으로 내보내는 PC에는 Windows x64와 .NET SDK 11.0.101이 필요합니다. 이 SDK에서 `dotnet workload install wasm-tools`를 실행해 11.0.1 도구를 준비하세요. 게임 코드는 `net11.0`으로 빌드합니다. 웹 실행 파일을 만들 때만 Microsoft 개발 피드에서 .NET 12 NativeAOT 컴파일러와 런타임을 받아 사용합니다. 첫 빌드에는 인터넷 연결이 필요합니다.

설치 도구 없이 사용하려면 [Studio 0.6.0 ZIP](https://github.com/dimohy/Duxel.Game/releases/download/v0.6.0/Duxel.Studio-0.6.0.zip)을 풀고 .NET 11 SDK가 설치된 PC에서 `dotnet Duxel.GameStudio.dll`을 실행하세요. Studio는 함께 제공되는 `PlayerPackages` 폴더에서 웹과 데스크톱 플레이어용 Duxel 패키지를 찾습니다.

## 바로 실행하기

1. Studio에서 **Ctrl+N**을 누르고 **Tidekeep**을 고릅니다. 기존 C# 게임 폴더를 열 때는 **Ctrl+O**를 누릅니다.
2. 수정한 내용을 **Ctrl+S**로 저장한 뒤 도구 모음에서 **Web**을 누릅니다. 창이 좁으면 지구본 아이콘으로 표시됩니다. 컴퓨터에서만 접속할 수 있는 미리보기 주소가 기본 브라우저에서 열립니다. 프로젝트를 닫으면 미리보기 서버도 종료됩니다.
3. 섬에서 블록을 왼쪽 클릭해 치우고 오른쪽 클릭해 놓아 보세요. **X**를 누르면 **WASD**로 걸을 수 있고 **Space**로 점프합니다. 0.7.2부터는 **F8**로 지도를 저장한 다음 새로고침하고 **F9**로 복원할 수 있습니다. 이전 버전에서는 먼저 [저장 키를 바꾸세요](#브라우저에서-확인할-사항).

터치 화면에서는 왼쪽 스틱을 끌어 이동하고 오른쪽 버튼으로 동작을 실행합니다. 카메라를 켠 게임에서는 빈 곳을 끌어 주위를 둘러보세요. 게임마다 [GameTouchLayout](../src/Duxel.Game/Runtime/GameTouchControls.cs)으로 이동과 카메라 사용 여부, 버튼 문구와 동작을 정할 수 있습니다. 버튼이 많은 화면에서는 더보기 메뉴를 여세요.

| 원하는 작업 | 사용할 파일 |
| --- | --- |
| 파일 하나로 실행 | `preview.html`을 더블클릭합니다. 런타임, 게임, 에셋, 라이선스 고지를 모두 담아 파일 하나만 복사해도 인터넷 없이 열립니다. |
| 웹사이트에 배포 | `directoryPath`가 가리키는 `wwwroot` 폴더만 정적 웹 서버에 올립니다. `index.html`로 시작하며, 이때는 `preview.html`을 생략해도 됩니다. 하위 경로에 올려도 됩니다. |
| 데스크톱용 파일 만들기 | **NativeAOT**를 선택하거나 `--publish`를 사용합니다. 실행 파일을 포함한 출력 폴더 전체를 배포하세요. |

탐색기에서 `index.html`을 열면 옆의 `preview.html`로 이동합니다. 웹 서버는 `.wasm`을 `application/wasm`으로, `.js`를 `text/javascript`로 보내야 합니다. 압축본을 사용할 때는 압축 방식과 일치하는 `Content-Encoding`도 보내야 합니다.

## 소스에서 Studio 빌드하기

[global.json](../global.json)에 맞는 .NET 11 SDK와 [Duxel 0.7.11 소스](https://github.com/dimohy/Duxel/tree/v0.7.11)를 준비합니다. 아래 예제는 Duxel 소스가 `../Duxel`에 있다고 가정합니다. Duxel.Game 저장소 루트에서 PowerShell 7로 실행하세요. 편집기에 필요한 운영체제별 준비 사항은 [설치 안내](../README.ko.md#에디터-실행)를 참고하세요.

```powershell
$ErrorActionPreference = "Stop"
$feed = (New-Item -ItemType Directory -Force artifacts/duxel-0.7.11).FullName
$studio = "artifacts/studio-browser/Studio"
foreach ($id in "Duxel.App", "Duxel.Windows.App", "Duxel.Linux.App", "Duxel.Browser.App", "Duxel.Speech") {
    dotnet pack "../Duxel/src/$id" -c Release -o $feed
    if ($LASTEXITCODE) { throw $id }
}
dotnet publish tools/Duxel.GameStudio -c Release -o $studio "-p:RestoreAdditionalProjectSources=$feed"
if ($LASTEXITCODE) { throw "Studio" }
New-Item -ItemType Directory -Force "$studio/PlayerPackages" | Out-Null
Copy-Item "$feed/Duxel.*.0.7.11.nupkg" "$studio/PlayerPackages/"
dotnet "$studio/Duxel.GameStudio.dll"
```

`PlayerPackages`는 이 Studio가 게임을 빌드할 때만 추가로 참조하는 로컬 NuGet 폴더입니다. PC의 NuGet 설정을 바꾸지 않습니다. 기본 SDK와 종속 패키지를 처음 내려받을 때는 네트워크가 필요할 수 있습니다. 게임 스크립트는 빌드와 테스트 중에 내 계정 권한으로 실행될 수 있습니다. 신뢰하는 프로젝트와 패키지만 사용하세요.

## 명령줄과 MCP

다음 예제는 새 폴더에 게임을 만들고 HTML 경로를 출력합니다. 마지막 명령이 출력한 `url`을 브라우저에서 여세요. Enter 또는 Ctrl+C를 누르면 미리보기가 끝납니다.

```powershell
$cli = "artifacts/studio-browser/Studio/Duxel.GameStudio.dll"
dotnet $cli --new Games/Harbor --starter voxel
$game = dotnet $cli --project Games/Harbor --publish-web | ConvertFrom-Json
$game.previewHtml
$game.directoryPath
dotnet $cli --project Games/Harbor --play-web
```

`--starter`에 `blank`, `relay`, `voxel`, `survival`을 지정할 수 있습니다. `--publish-web`은 파일만 만듭니다. `--play-web`은 같은 출력물을 로컬에서 제공합니다. Studio는 프로젝트와 빌드 도구 버전이 일치하고 출력 파일이 바뀌지 않았을 때만 이전 결과를 재사용합니다.

MCP에서는 신뢰하는 작업 폴더에 한해 `--allow-code`를 사용하세요. `game_read`로 리비전을 확인한 뒤 `game_publish`에 아래와 같은 인수를 보냅니다. 결과에 `previewHtml`, `indexHtml`, `directoryPath`가 들어 있습니다. 서버를 열거나 파일을 업로드하지 않습니다. `target`을 생략하면 NativeAOT로 빌드합니다.

```json
{ "project": "Harbor", "revision": "<game_read에서 받은 revision>", "target": "web" }
```

## 브라우저에서 확인할 사항

`Display.VSync`가 켜져 있으면 브라우저가 화면을 갱신할 때 다음 프레임을 그립니다. 0.7.3에서 수직 동기화를 끄면 `MessageChannel`을 통해 다음 프레임을 예약합니다. WebGPU에서는 GPU가 앞서 받은 작업을 처리할 시간을 주도록 대기열의 크기를 제한합니다. 이때 FPS는 초당 제출한 프레임 수입니다. 실제로 보이는 프레임 수는 브라우저와 디스플레이의 주사율에 따라 달라집니다. 0.7.2부터는 [`Display.TargetFrameRate`](runtime.ko.md#화면-모드와-수직-동기화)를 웹 플레이어에서도 쓸 수 있습니다. 더 적게 그려도 충분할 때 애니메이션 프레임을 건너뜁니다.

- WebGPU 또는 WebGL 2와 WebAssembly를 지원하는 최신 브라우저를 사용하세요. 단일 파일을 열려면 `DecompressionStream`과 Blob 주소로 불러오는 모듈이 필요합니다. 브라우저 설정에 따라 포인터 잠금과 게임패드 사용이 제한될 수 있습니다.
- 게임이 `SaveDirectory`에 쓴 파일을 브라우저의 IndexedDB에 보관합니다. 같은 브라우저 프로필, 접속 주소와 프로젝트 이름에서 다시 열어야 합니다. 저장소를 이용할 수 없으면 경고가 나타납니다. 진행 상황을 유지하려면 같은 웹 주소를 사용하세요.
- **F5**, **F6**, **F11**, **F12**와 **Ctrl+S**, **Ctrl+F**, **Alt+←** 같은 단축키는 브라우저가 처리하므로 게임에 전달되지 않습니다. 웹에서는 다른 키를 쓰세요. Mac에서는 보통 기능 키를 **Fn**과 함께 누릅니다. 0.7.2부터 Tidekeep과 Emberwatch는 데스크톱에서 **F5**로, 브라우저에서 **F8**로 저장합니다. 이전 버전에서 두 예제로 만든 프로젝트는 `Scripts/Game.cs`와 `Scripts/Views/Hud.cs`에 있는 `F5`를 모두 `F8`로 바꾸세요. 그러면 웹과 데스크톱에서 모두 **F8**로 저장하고 화면 안내도 맞게 나옵니다.
- 브라우저의 저장 공간이 부족하거나 큰 파일을 기록하는 동안에는 ‘저장 중’ 표시가 사라진 뒤 탭을 닫으세요. 지원하는 브라우저에서는 256 KiB 이하의 파일을 IndexedDB에 기록하는 동안 `localStorage`에 임시 사본을 둡니다. 저장이 끝나기 전에 탭을 닫으면 다음 실행 때 사본을 복구하고, 기록이 끝나면 사본을 지웁니다.
- 배포 폴더의 파일과 `duxel.assets`에 포함된 에셋은 누구나 읽을 수 있습니다. 키와 비공개 데이터는 넣지 마세요. Windows 자동 업데이트와 데스크톱 전용 라이브러리는 웹에서 동작하지 않습니다. [서버의 웹 플레이어 연결](server.ko.md)을 사용하면 브라우저는 WSS로, Windows와 Linux는 QUIC로 같은 인스턴스에 접속합니다.
- [실행 검사](../tests/Test-StudioBrowser.cjs)에는 Node.js, `playwright-core`, Chrome이 필요합니다. `node tests/Test-StudioBrowser.cjs artifacts/studio-browser/Studio/Duxel.GameStudio.dll artifacts/browser-check`를 실행하세요. 결과 폴더는 매번 새로 지정합니다. 검사 도구는 `--publish-web`으로 내보낸 배포본에 상태 조회 함수가 없는지 확인합니다. `--build-test --web`으로 만든 검증용 파일과 `--play-web --verify`로 실행한 로컬 서버에서만 `?inspect=1`로 `Observe` 값을 확인할 수 있습니다. 일반 배포본에서도 `window.duxel.stats`로 프레임 통계를 볼 수 있습니다. 같은 게임 파일을 여러 브라우저에서 확인하려면 `DUXEL_BROWSER=chrome,msedge,firefox,webkit`을 지정하세요. 먼저 Chrome과 Edge, Playwright 버전에 맞는 Firefox와 WebKit을 설치합니다. Chromium 계열에서 `DUXEL_WEBGL=software`를 지정하면 SwiftShader로 검사할 수 있습니다. `DUXEL_RENDERER=webgpu`로 기본 선택을 확인하고 `DUXEL_RENDERER=webgl2`로 호환 경로를 검사하세요.
