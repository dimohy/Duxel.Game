# Duxel Studio와 MCP로 C# 게임 만들기

[English](agent-games.md) · [에디터 사용법](studio.ko.md) · [C# 개발 안내](runtime.ko.md) · [영상과 Blender](film.ko.md) · [전체 예제](../README.ko.md)

빈 프로젝트에서 시작하거나 회로 퍼즐과 복셀 섬을 고쳐 보세요. 게임 규칙부터 카메라, 화면 구성, 승리 조건까지 C#으로 직접 정할 수 있습니다. 개발자와 AI 에이전트는 같은 프로젝트에서 작업하고 같은 입력으로 게임을 검사합니다.

## 게임을 실행하고 편집하기

.NET 11 SDK와 Vulkan 드라이버를 설치하세요. Linux에서는 [데스크톱 실행 환경](../README.ko.md#에디터-실행)도 확인하세요. 쓰기 권한이 있는 폴더에서 아래 명령을 실행하면 Studio를 설치하고 복셀 섬 프로젝트를 만들어 에디터에서 엽니다.

```sh
dotnet tool install Duxel.GameStudio --version 0.7.5 --tool-path ./.tools
./.tools/duxel-studio --new Games/Tidekeep --starter voxel
./.tools/duxel-studio --project Games/Tidekeep
```

![NativeAOT로 빌드한 복셀 게임이 11단계 검사를 마친 뒤 Studio에 표시된 모습](images/studio-project.png)

- **Run**이나 **F5**로 저장한 C# 코드를 빌드해 별도 창에서 실행합니다. 게임을 끝내려면 그 창을 닫으세요. **Capture**는 게임을 한 틱 진행한 화면을, **Test**는 저장한 조작을 모두 마친 화면을 **Game** 탭에 표시합니다. **Earlier revision**이 뜨면 수정 전 화면입니다.
- **Scene**에서 물체의 위치와 속성을 바꿉니다. Tidekeep에서 **Landing**의 위치를 바꾸면 걷기 모드의 출발점이 달라집니다. **Ctrl+S**로 저장하고 **Reload**로 디스크의 장면을 다시 읽습니다.
- **C#** 탭을 누르면 `Scripts/Game.cs`가 열립니다. 다른 파일은 **Project files**에서 고르세요. 장면과 코드 사이를 오갈 때는 먼저 변경 내용을 저장하세요. 다른 사람이 먼저 저장했다면 작업 중인 내용을 복사해 두고 파일을 다시 열어 합치세요.
- **Ctrl+N**을 누르면 [기본 장면 다섯 가지](studio.ko.md#기본-게임-플레이하기)와 설치한 버전에서 지원하는 C# 프로젝트가 나옵니다. **Ctrl+O**로 프로젝트 폴더나 그 안의 `scene.yaml`을 열 수 있습니다. 프로젝트를 여는 것만으로는 스크립트가 실행되지 않습니다.

![C# 편집기에서 키 설정과 복셀 파일을 읽는 코드를 연 모습](images/studio-script.png)

| 시작할 프로젝트 | 실행 방법과 조작 |
| --- | --- |
| [`blank`](../samples/Studio/blank) | `./.tools/duxel-studio --new Games/Drift`로 만듭니다. 화면에 프로젝트 이름이 나타납니다. 기본 테스트는 60틱이 지났을 때 `ticks`가 60인지 확인합니다. 원하는 규칙에 맞게 코드와 테스트를 함께 바꿔 보세요. |
| [`relay`](../samples/Studio/relay) | `./.tools/duxel-studio --new Games/SignalGarden --starter relay`로 만듭니다. 해와 전구 사이의 전선을 연결하세요. 타일을 클릭하거나 방향키로 고른 뒤 **Space**를 누르면 타일이 돌아갑니다. **R**로 처음부터 다시 풀 수 있습니다. [Selector.cs](../samples/Studio/relay/Scripts/Selector.cs)에 선택을 옮기는 코드가 있습니다. [저장된 풀이](../samples/Studio/relay/playtest.json)는 타일을 다섯 번 돌려 일곱 칸에 전원을 연결합니다. |
| [`voxel`](../samples/Studio/voxel) | **WASD**나 방향키로 이동하고 마우스 오른쪽 버튼을 누른 채 끌어 시점을 바꿉니다. 건설 모드에서는 휠로 거리를 조절하세요. **Q/E**나 화면 아래 견본으로 재료를 고릅니다. 왼쪽 클릭으로 블록을 지우고 오른쪽 클릭으로 놓습니다. **Z/Y**로 실행 취소와 다시 실행, **X**로 건설과 걷기 모드 전환, **Space**로 점프, **R**로 시점 초기화를 할 수 있습니다. 게임 창에서는 **F5**로 저장하고 **F9**로 불러옵니다. 브라우저에서는 **F8**로 저장합니다. |
| [`survival`](../samples/Studio/survival) | 0.7.3에서 블록 여섯 개를 모아 세 개를 쌓고 세 개를 연료로 남기세요. **P**로 해 질 무렵까지 시간을 보냅니다. |

Studio는 프로젝트를 만들 때 [Island.cs](../samples/Studio/voxel/Island.cs)로 섬을 한 번 생성합니다. 게임 중 저장한 섬은 사용자별 로컬 앱 데이터 폴더의 `Duxel/Games/<프로젝트 이름>/Harbor.dxv`에 있습니다. 웹에서는 [브라우저 저장소](web.ko.md#브라우저에서-확인할-사항)에 보관합니다. 처음 섬은 `Assets/World.dxv`에 그대로 남습니다. 자동 검사 때는 매번 별도의 임시 폴더에 저장합니다.

## AI 에이전트 연결하기

**Game** 탭의 **MCP** 버튼을 누르면 `mcpServers` 형식의 설정을 복사할 수 있습니다. 첫 번째 항목은 편집만 허용합니다. 두 번째 항목을 선택하면 C# 빌드와 실행도 허용합니다. 터미널에서는 다음 두 명령으로 각 설정을 출력할 수 있습니다.

```sh
./.tools/duxel-studio --mcp-config --workspace ./Games
./.tools/duxel-studio --mcp-config --workspace ./Games --allow-code
```

사용할 항목을 클라이언트의 MCP 설정에 넣으세요. 형식이 다른 클라이언트에서는 `command`와 `args`의 각 인수를 그대로 옮기면 됩니다. 설치 위치나 버전이 바뀌면 설정을 다시 복사하세요. 클라이언트가 표준 입출력으로 Studio 서버를 시작하므로 에디터 창을 닫아도 에이전트가 작업할 수 있습니다.

작업 폴더는 각 프로젝트를 담는 **상위 폴더**입니다. 게임 작업 전용 폴더를 지정하세요. `./.tools/duxel-studio --mcp --workspace ./Games`로 시작하면 [영상 도구](film.ko.md#studio-mcp로-만들기) 세 개를 포함해 기본으로 도구 아홉 개를 사용할 수 있습니다. 코드 실행을 허용하면 총 20개를 쓸 수 있습니다. 신뢰하는 폴더에서만 `--allow-code`를 추가하세요. **스크립트는 현재 사용자의 권한으로 실행됩니다.** 빌드 중 NuGet 패키지를 내려받을 수 있습니다. 테스트용 저장 폴더와 편집 잠금 기능은 스크립트가 내 컴퓨터에 접근하는 것을 막아 주지 않습니다.

| 도구 | 사용 방법 |
| --- | --- |
| `game_workspace` | 프로젝트와 예제 목록, 실행 허용 여부, 입력 동작과 기본 키를 확인합니다. |
| `game_reference` | `type`을 생략하면 설치된 형식 목록이 나옵니다. `{"type":"VoxelWorld","member":"Raycast"}`를 보내면 실제 C# 메서드의 매개변수와 반환 형식을 확인할 수 있습니다. |
| `game_create` | `project`에 새 이름을 지정하고 필요하면 `starter`를 선택합니다. 파일 목록과 현재 버전을 나타내는 `revision`을 받습니다. |
| `game_read` | 장면 요약과 `revision`을 읽습니다. `paths`에 파일 경로를 지정하면 UTF-8 원문도 받습니다. [소리 설정](voice.ko.md)을 바꾼 뒤에는 `voice`와 `music`을 확인하세요. |
| `game_edit` | 파일, 팔레트, 블록 변경을 한 번에 저장합니다. 컴파일하기 전의 C# 초안도 저장할 수 있습니다. |
| `game_voxels` | 팔레트와 최대 4,096칸의 블록을 읽습니다. 배열에서 X가 가장 빨리 바뀌고 그다음은 Y, Z 순입니다. |
| `game_apply` | 코드 실행을 허용하면 수정안을 빌드하고 조작해 봅니다. 결과가 기대값과 일치할 때만 프로젝트 파일을 바꿉니다. |
| `game_build` | 일반 .NET 게임을 빌드합니다. `executable`, `directoryPath`, `projectFile`, SHA-256, 빌드 재사용 여부와 소요 시간을 받습니다. |
| `game_test` | 새 게임을 시작해 상태를 비교합니다. `capture`를 켜면 마지막 화면도 PNG로 받습니다. |
| `game_play`, `game_replay` | 0.7.3에서 게임을 직접 조작하거나 단계별 관측값과 화면을 비교합니다. |
| `game_publish` | 기본값은 현재 운영체제에 맞는 NativeAOT 빌드입니다. Studio 0.7.3에서 [`target: "web"`](web.ko.md#명령줄과-mcp)을 보내면 `previewHtml`, `indexHtml`, `directoryPath`를 돌려줍니다. |

### 수정안을 검사하고 저장하기

1. 새 작업 폴더에서 `game_create`에 `{"project":"Drift","starter":"blank"}`를 보냅니다. 이미 만들었다면 `game_read`에 `{"project":"Drift","paths":["Scripts/Game.cs","playtest.json"]}`를 보내세요.
2. 돌려받은 `revision`을 아래 `game_apply` 요청에 넣습니다. 오른쪽 키를 누른 동안 매 틱마다 값이 3씩 늘어나도록 코드를 바꿉니다. 같은 요청에서 테스트도 바꿉니다.

```json
{
  "project": "Drift",
  "revision": "<revision>",
  "edits": [
    {
      "path": "Scripts/Game.cs",
      "find": "_ticks++;",
      "text": "_ticks += input.IsDown(GameButtons.Right) ? 3 : 1;"
    },
    {
      "path": "playtest.json",
      "text": "[{\"buttons\":\"Right\",\"ticks\":5,\"expect\":{\"ticks\":15}}]"
    }
  ],
  "capture": true
}
```

3. `applied: true`가 나오고 다섯 틱 뒤에 `ticks`가 15인지 확인하세요. `game_test`에 **새로 받은** `revision`과 `native: true`를 보내면 NativeAOT 빌드를 검사합니다. `game_test`와 `game_apply` 모두 `steps`를 직접 지정하거나 생략할 수 있습니다. 생략하면 프로젝트의 `playtest.json`을 사용합니다. 저장 전에 NativeAOT로 검사하려면 `game_apply`에 `native: true`를 넣으세요.
4. `revision_conflict`가 나오면 최신 파일을 읽고 의도한 변경을 다시 적용하세요. `build_failed`가 나오면 `diagnostics`에서 파일, 줄, 열, 컴파일러 오류 번호를 확인합니다. 예상과 다르게 동작하면 `report.result.mismatches`에 단계와 항목, 기대값, 실제 값이 나옵니다. 실패한 수정안의 화면도 받을 수 있습니다. 이때 Studio에는 마지막으로 저장한 프로젝트의 화면이 유지됩니다.

파일을 통째로 쓰려면 `path`와 `text`를 보냅니다. 한 곳만 고치려면 정확히 한 번 나오는 원문을 `find`에, 바꿀 내용을 `text`에 넣으세요. 삭제는 `delete: true`, 바이너리 파일 교체는 `base64`를 씁니다. 파일과 블록 구역은 한 번에 합계 256개까지 지정할 수 있습니다. 프로젝트 이름은 영문자로 시작하고 영문자, 숫자, 밑줄과 붙임표를 써서 64자 이내로 정하세요. 경로 구분자는 `/`입니다. 프로젝트당 입력 파일은 최대 1,024개, 합계 128MiB까지입니다. 한 번에 읽을 수 있는 텍스트는 512KiB입니다.

## 실행 중인 게임을 조작하고 두 버전 비교하기

신뢰하는 작업 폴더에서만 표준 입출력 MCP 서버에 `--allow-code`를 지정하세요. `game_read`로 현재 리비전을 읽고 매번 `project`와 `revision`을 함께 보냅니다.

1. `game_play`에 `{"action":"start","graphics":true}`를 보냅니다. NativeAOT로 실험하려면 `"native":true`를 추가하세요. 게임은 일시 정지 상태로 열립니다. 이후 호출에는 응답으로 받은 `session`도 넣습니다.
2. `{"action":"step","steps":[{"buttons":"Up","ticks":30}],"capture":true}`로 30틱 전진한 뒤 관측값과 월드 좌표, PNG를 확인합니다. 같은 상태를 다시 읽을 때는 `inspect`를 씁니다.
3. 실시간으로 움직이려면 `resume`에 `buttons:"Right,Primary"`를 지정합니다. 버튼 없이 `input`을 보내면 손을 뗍니다. `pause`로 멈추고 `inspect`에 `capture:true`를 넣으면 그때의 화면을 봅니다. 메모리와 갱신 시간, 수집된 프레임 지표도 확인할 수 있습니다. 측정값이 비어 있으면 아직 측정되지 않았다는 뜻입니다. MCP 연결당 플레이어 하나를 제어할 수 있습니다. 코드를 고치기 전에 `stop`으로 닫으세요.
4. `game_replay`에 `{"captureSteps":[1,3]}`을 보내 저장된 테스트의 첫째와 셋째 단계를 캡처합니다. 수정 후에는 새 리비전과 앞서 받은 `baseline`, 같은 입력과 캡처 단계를 보냅니다. 그러면 관측값과 화면 픽셀의 차이가 나옵니다. 캡처 단계는 1부터 오름차순으로 최대 8개까지 지정합니다. 같은 컴퓨터와 창 크기, 그래픽 환경에서 비교하세요. 온라인 게임은 다른 사람의 활동 때문에 실행할 때마다 달라질 수 있습니다.

Windows에서 플레이어 창을 최소화하면 게임 시간이 멈춥니다. 이때도 `inspect`, `pause`, `step`, `stop`을 사용할 수 있습니다. 최소화한 뒤 캡처를 함께 요청하면 명령을 실행하지 않고 오류와 현재 상태를 돌려줍니다. 캡처 도중 최소화했다면 명령이 이미 실행됐을 수 있으니 응답의 틱을 먼저 확인하세요. 창을 복원하고 같은 세션에서 `inspect`에 `capture:true`를 지정하면 화면을 다시 볼 수 있습니다.

`--new Games/Emberwatch --starter survival`로 생존 게임을 만들 수 있습니다. [저장된 테스트](../samples/Studio/survival/playtest.json)는 건축과 저장, 밤을 지낸 뒤 구조되는 과정까지 다룹니다. 네트워크 게임에는 [공용 QUIC 서버](server.ko.md)를 사용할 수 있습니다.

## Studio와 플레이어의 빌드 정보 확인하기

Studio 0.7.5에서 **MCP → Copy Studio and player build details**를 선택하세요. 현재 실행 중인 Studio와 이번에 프로젝트를 연 뒤 마지막으로 빌드한 플레이어의 정보가 클립보드에 복사됩니다. 아직 빌드하지 않았다면 `lastPlayer`는 `null`입니다. 상태 표시줄의 짧은 커밋 ID 뒤에 `*`가 있으면 빌드 당시 커밋하지 않은 변경이 있었다는 뜻입니다. `?`는 변경 여부를 확인할 수 없다는 뜻입니다.

프로젝트를 열지 않고 설치한 도구의 정보를 보려면 `./.tools/duxel-studio --build-info`를 실행하세요. MCP에서는 편집만 허용해도 `game_workspace` 응답의 `host`에서 같은 내용을 볼 수 있습니다.

| 결과 항목 | 확인할 내용 |
| --- | --- |
| `buildInfo.host` | 에디터가 사용하는 Studio, Game, Content, Duxel.Core의 정보입니다. `runtimePackageVersion`은 플레이어를 빌드할 때 요청한 패키지 버전입니다. |
| `buildInfo.player` | 플레이어 빌드에 실제로 사용한 Duxel.Game과 Duxel.Core의 정보입니다. NativeAOT와 웹 빌드에서도 확인할 수 있습니다. 버전과 커밋이 같아도 파일별 `sha256`을 비교하면 내용이 다른지 알 수 있습니다. |
| `sha256`과 `buildInfo.outputSha256` | 앞의 값은 실행 파일(웹은 `index.html`), 뒤의 값은 출력 폴더 전체의 해시입니다. 이미지 하나만 바꿔도 뒤의 값은 달라질 수 있습니다. |

`game_build`, `game_publish`, `game_play`의 시작·조회 응답과 `game_replay`에서 위 항목을 확인하세요. `game_test`에서는 `build` 안에 있습니다. 각 어셈블리에는 버전, 커밋, 변경 여부와 SHA-256이 표시됩니다. 확인할 수 없는 커밋이나 변경 여부는 `null`입니다. Studio는 생성한 `Game.csproj` 옆에 `build-info.json`을 저장하고 빌드를 재사용하기 전에 이 파일과 출력 폴더를 검사합니다. 내용이 달라졌다면 해당 빌드 폴더를 다른 곳에 옮겨 두고 다시 빌드하세요.

## 게임 규칙 작성하기

- [Scripts/Game.cs](../samples/Studio/blank/Scripts/Game.cs)에 별도 네임스페이스 없이 `class Game : GameScript`를 작성하세요. 매개변수 없이 생성할 수 있어야 합니다. 보조 코드는 `Scripts/` 아래에 둡니다. 장면에서 `behavior: Selector`를 지정했다면 `Scripts/Selector.cs`에 `Selector : GameBehavior`를 작성합니다. Studio가 빌드할 때 생성자를 직접 호출하는 코드를 만듭니다.
- `Start`에서 초기 상태를 설정합니다. 매 틱마다 물체에 연결한 동작을 먼저 실행하고 `Update`를 호출합니다. `false`를 반환하면 게임이 끝납니다. 기본값은 초당 60틱입니다. `Draw`에서 화면을 그리고 `Stop`에서 자원을 정리합니다. `Document`로 장면의 원래 설정을 읽고 `Scene`에서 실행 중인 물체를 다룹니다.
- 키를 바꾸려면 `Input.Keys`를 설정하세요. **F5**나 **Ctrl+S**처럼 [브라우저가 쓰는 키](web.ko.md#브라우저에서-확인할-사항)는 웹 게임에 전달되지 않습니다. [Tidekeep](../samples/Studio/voxel/Scripts/Game.cs)의 저장 키처럼 `OperatingSystem.IsBrowser()`로 웹에서 쓸 키를 따로 정하세요. 입력을 직접 처리하려면 `ReadInput`을 재정의하세요. 나무 심기나 대화 선택처럼 게임마다 다른 동작은 `Command(string)`으로 구현하고 실제 조작에서도 같은 코드를 호출하세요. 검사할 값은 `Observe`에 이름과 유한한 숫자로 기록합니다.
- 테스트 한 단계는 `ticks`만큼 `buttons`를 누른 상태로 진행합니다. 필요하면 포인터 좌표 `x`와 `y`, `wheel`, `command`, 기대값 `expect`를 지정합니다. 명령은 첫 틱 직전에 한 번 실행합니다. 같은 버튼을 연달아 누르려면 중간에 빈 단계 `{}`를 넣어 손을 떼세요. 포인터는 1280 × 720 초기 화면의 왼쪽 위가 기준입니다. 1~256단계, 총 36,000틱까지 지정할 수 있습니다. 기대값과 실제 값의 차이가 0.000001 이하면 일치한 것으로 봅니다.
- `game_apply`에는 기대값이 하나 이상 필요합니다. 화면 캡처는 마지막 상태를 그립니다. 테스트에서는 스크립트가 보고한 값만 비교할 수 있습니다. 게임 시간과 규칙은 틱에 맞춰 처리하고 배치와 조명은 화면으로 확인하세요.

## 복셀 지형 만들기

빈 프로젝트 `Plateau`를 만드세요. 받은 `revision`을 아래 `game_edit` 요청에 넣으면 재료 두 가지로 블록 67개를 배치합니다. 재료 번호는 1부터 시작하며 0은 빈칸입니다. 아래쪽 색을 생략하면 옆면 색을 쓰고 옆면 색을 생략하면 윗면 색을 씁니다.

```json
{
  "project": "Plateau",
  "revision": "<revision>",
  "palette": [
    { "top": "#6ED89C", "side": "#975438" },
    { "top": "#E4CF99" }
  ],
  "blocks": [
    { "x": -4, "y": 0, "z": -4, "width": 8, "depth": 8, "material": 1 },
    { "x": 0, "y": 1, "z": 0, "height": 3, "material": 2 }
  ]
}
```

`game_voxels`에 `{"project":"Plateau","x":-4,"y":0,"z":-4,"width":8,"depth":8}`를 보내 바닥을 읽어 보세요. 구역 하나는 축마다 최대 256칸이고 한 번에 편집할 수 있는 블록은 총 262,144개입니다. 팔레트를 바꿔도 블록의 재료 번호는 유지됩니다. 재료를 없애기 전에는 그 재료를 쓰는 블록을 먼저 지우세요.

빈 게임은 그리기 코드를 넣을 때까지 제목만 표시합니다. `Start`에서 `AssetDirectory`의 `World.dxv`를 읽고, `Draw`에서 `MeshBatch.Begin`과 `End` 사이에 `world.Draw(batch)`를 호출하세요. [섬을 그리는 코드](../samples/Studio/voxel/Scripts/Views/Landscape.cs)와 [복셀 API](runtime.ko.md#복셀-지형)를 참고하세요.

## 빌드와 배포

```sh
./.tools/duxel-studio --project Games/Tidekeep --play
./.tools/duxel-studio --project Games/Tidekeep --build
./.tools/duxel-studio --project Games/Tidekeep --test --capture
./.tools/duxel-studio --project Games/Tidekeep --publish
./.tools/duxel-studio --project Games/Tidekeep --test --native --capture
```

일반 빌드와 NativeAOT 빌드는 같은 스크립트를 컴파일합니다. Studio는 검증한 장면과 이 장면을 읽는 JSON 코드를 게임에 포함합니다. 빌드 결과와 캡처는 프로젝트 밖의 `Games/.duxel`에 저장합니다. 변경이 없으면 이전 빌드 결과를 확인한 뒤 재사용합니다. Git에는 프로젝트 파일을 넣고 `.duxel/`은 제외하세요.

NativeAOT에는 [운영체제별 빌드 도구](https://learn.microsoft.com/ko-kr/dotnet/core/deploying/native-aot/)가 필요합니다. Windows에서는 Visual Studio 설치 관리자의 **C++를 사용한 데스크톱 개발**을 설치하세요. 각 대상 운영체제에서 빌드합니다. 게임 실행 중에 C#을 컴파일하거나 새 스크립트 DLL을 불러오는 방식은 지원하지 않습니다. 코드를 바꾼 뒤에는 실제 네이티브 실행 파일로도 검사하세요.

`--test`와 Studio의 테스트 도구는 검증용 플레이어를 따로 빌드합니다. 테스트 프로그램에서 실행 파일이 필요하면 `--build-test` 또는 `--build-test --native`를 사용하세요. 결과의 `verification`이 `true`이면 배포하지 마세요. 일반 빌드와 검증용 빌드의 캐시는 분리됩니다. 게임에서 테스트 전용 코드는 `#if DUXEL_PLAYER_VERIFICATION` 안에 둘 수 있습니다.

`--publish`가 출력하는 `directoryPath` 폴더 전체를 배포합니다. 실행 파일과 함께 게임 자원, 네이티브 라이브러리, 저작권 고지를 보내세요. 게임은 Studio 없이 실행됩니다. 명령줄 테스트의 종료 코드는 성공하면 0, 기대값이 다르면 2입니다.

## 에이전트의 제작 과정 재현하기

저장소 루트에서 PowerShell 7.4 이상으로 실행하세요. 출력 폴더는 빈 곳을 지정합니다. 테스트가 로컬에서 패키지를 만들어 Studio를 설치하고, Studio에서 내보낸 설정으로 C# MCP 클라이언트를 연결한 뒤 게임을 만듭니다. 마지막으로 일반 빌드와 네이티브 빌드의 상태를 비교합니다. [Orchard](../tests/Duxel.GameStudio.Mcp.Tests/Candidate.cs)는 이 과정에서 빈 프로젝트에 작성한 턴제 게임입니다. **Space**로 사과를 수확하고 **X**로 사과 두 개를 써서 나무를 심습니다.

```powershell
pwsh ./tests/Test-StudioMcp.ps1 -Output ./artifacts/StudioCheck -NativeAot -Graphics
./artifacts/StudioCheck/tools/duxel-studio --project "./artifacts/StudioCheck/Studio workspace/Orchard" --play
```
