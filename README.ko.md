# Duxel.Game

[English](README.md) · [Studio MCP](docs/agent-games.ko.md) · [게임 스튜디오 사용법](docs/studio.ko.md) · [C# 개발 안내](docs/runtime.ko.md) · [Duxel](https://github.com/dimohy/Duxel)

Duxel.Game은 Windows와 Linux에서 C#으로 2D·3D 게임을 만드는 엔진입니다. **Duxel Studio**에서 장면을 편집하고 C#으로 게임 규칙을 작성해 바로 실행할 수 있습니다. AI 에이전트도 MCP로 같은 프로젝트를 다룰 수 있습니다. 복셀 섬이나 회로 퍼즐을 고쳐 보고 NativeAOT 실행 파일을 만들어 보세요.

**[0.7.5의 수면과 항적](docs/runtime.ko.md#수면과-관절이-있는-메시-그리기)** · 프레임마다 바람을 한 번 계산해 물결을 만들고 물가의 풍경을 비춰 보세요. 배와 부표가 있는 곳의 수면 높이를 읽으면 물결에 맞춰 위아래로 움직일 수 있습니다.

**[Blender와 MCP로 영상 만들기](docs/film.ko.md)** · Studio 0.7.5에서 인물의 걸음을 원하는 각도로 살펴보고 짧은 구간을 저장하세요. 영상을 다시 그리지 않고 소리만 바꿀 수도 있습니다.

**[브라우저에서 게임 실행하기](docs/web.ko.md)** · [Studio 0.7.5](https://www.nuget.org/packages/Duxel.GameStudio/0.7.5)에서 프로젝트를 열고 **Web**을 누르세요. 웹으로 내보낼 때는 Windows x64와 .NET 11의 wasm-tools가 필요합니다. 브라우저에서는 네이티브 WebAssembly와 WebGPU 또는 WebGL 2로 실행합니다. [모아뜰](https://moa.slogs.dev/play/)에서 브라우저와 Windows 플레이어가 같은 마을을 탐험합니다.

![우편물을 실은 글라이더가 금빛 고리를 지나 하늘에 떠 있는 섬으로 향하는 윈드포스트 표지 그림](docs/images/duxel-game.png)

[C# 프로젝트와 MCP](#c-게임-만들기) · [게임 네 가지와 빈 장면](#게임-네-가지와-빈-장면) · [저장소 예제](#저장소에서-실행) · [갤러리 예제](#duxel-갤러리에서-보기) · [패키지 선택](#패키지-선택)

## 에디터 실행

<img src="tools/Duxel.GameStudio/Assets/Studio.png" width="56" height="56" alt="Duxel Studio 아이콘">

.NET 11 SDK와 Vulkan 드라이버가 필요합니다. Linux에서는 X11 또는 Xwayland와 DejaVu 글꼴을 준비하세요. 소리를 재생하려면 PulseAudio 클라이언트 라이브러리(Ubuntu의 `libpulse0`)와 호환 오디오 서버도 필요합니다. 쓰기 권한이 있는 폴더에 설치하세요. 편집할 수 있는 장면과 C# 예제 프로젝트가 함께 설치됩니다.

```sh
dotnet tool install Duxel.GameStudio --version 0.7.5 --tool-path ./.tools
./.tools/duxel-studio
```

1. 처음에는 **Lantern Grove**가 열립니다. 왼쪽에서 **Pip**을 선택하고 화면의 화살표를 끌어 출발 위치를 바꿔 보세요. **Ctrl+Z**로 되돌릴 수 있습니다.
2. **F5**로 게임을 시작합니다. **P**로 일시 정지하거나 이어서 플레이하고, **R**로 다시 시작합니다. **Esc**를 누르면 편집하던 장면으로 돌아옵니다.
3. **Ctrl+S**로 편집한 장면을 YAML 파일에 저장합니다. 게임은 장면의 복사본에서 진행하므로 플레이 중에 모은 별이나 지은 건물은 저장되지 않습니다. 다른 게임을 고르려면 편집 화면에서 **Ctrl+N**을 누르세요.

**Effects**에서 장면의 조명과 색상을 바꿔 보세요. 게임을 실행하며 조절한 값은 **Apply**를 눌러야 편집 중인 장면에 남습니다. **Profiler**를 펼치면 프레임 시간과 메모리 사용량, 그리기 횟수를 볼 수 있습니다. [효과 편집과 성능 비교](docs/studio.ko.md#효과-편집하기)

## C# 게임 만들기

Duxel Studio에서 **Ctrl+N**을 눌러 C# 프로젝트를 고르거나 아래 명령으로 시작하세요. 새 프로젝트를 만들 때는 아직 없는 폴더 이름을 지정합니다. **Ctrl+O**로 프로젝트를 다시 열 수 있습니다. 장면과 C# 코드, 게임에 쓰는 파일, 테스트 입력은 같은 프로젝트에 저장됩니다.

```sh
./.tools/duxel-studio --new Games/Tidekeep --starter voxel
./.tools/duxel-studio --project Games/Tidekeep
```

| [Tidekeep](samples/Studio/voxel) · `voxel` | [Signal Garden](samples/Studio/relay) · `relay` |
| --- | --- |
| ![등대와 선착장이 있는 복셀 섬과 화면 아래의 블록 선택 도구](docs/images/tidekeep.png) | ![해와 전구 사이의 전선을 돌려 연결하는 회로 퍼즐](docs/images/signal-garden.png) |
| 마우스 오른쪽 버튼을 누른 채 끌면 시점이 바뀝니다. 왼쪽 클릭으로 블록을 지우고 오른쪽 클릭으로 놓으세요. **X**로 걷기 모드로 바꾸고 **Space**로 점프합니다. **F5**로 섬을 저장하고 **F9**로 불러옵니다. 브라우저에서는 **F8**로 저장합니다. | 해에서 전구까지 전선을 연결하세요. 타일을 클릭하거나 방향키로 고른 뒤 **Space**를 누르면 돌아갑니다. **R**로 처음부터 다시 풉니다. |

### 온라인 게임 서버

[Duxel.Game 서버](docs/server.ko.md)는 게임마다 독립된 프로세스로 실행합니다. 서버가 QUIC 통신과 백업을 맡고, 상태는 RocksDB에, 지도는 구역별 파일에 저장합니다.

### Emberwatch · 복셀 생존 게임

[Emberwatch](samples/Studio/survival)는 `survival` 예제로 만들거나 Studio에서 저장소의 예제 폴더를 직접 열어 실행하세요.

```sh
dotnet run -c Release --project tools/Duxel.GameStudio -- --new Games/Emberwatch --starter survival
dotnet run -c Release --project tools/Duxel.GameStudio -- --project Games/Emberwatch --play
```

왼쪽 클릭으로 블록 여섯 개를 모으세요. 오른쪽 클릭으로 세 개를 쌓고 등대 연료로 쓸 세 개를 남기면 됩니다. **P**를 눌러 해 질 무렵으로 건너뛸 수 있습니다. 새벽까지 등대를 밝히면 구조됩니다. **F5**로 저장하고 **F9**로 불러오세요. 브라우저에서는 **F8**로 저장합니다. [MCP 안내](docs/agent-games.ko.md)에서 `game_play`로 한 틱씩 진행하고 `game_replay`로 화면을 비교하는 방법을 확인할 수 있습니다.

### 빈 프로젝트로 시작하기

게임 규칙을 직접 만들려면 `--starter blank`로 [빈 프로젝트](samples/Studio/blank)를 만들고 `Scripts/Game.cs`를 편집하세요. **Run**으로 플레이하고 **Test**로 `playtest.json`에 저장한 조작을 재현합니다. **NativeAOT**를 누르면 현재 운영체제에서 실행할 수 있는 게임이 만들어집니다. 배포할 때는 출력 폴더 전체를 복사하세요.

### AI 에이전트 연결하기

**Game** 탭의 **MCP** 버튼을 누르면 클라이언트 설정을 복사할 수 있습니다. 기본 설정에서는 프로젝트를 읽고 편집할 수 있습니다. 신뢰하는 작업 폴더에서 C# 실행을 허용하면 에이전트가 빌드하고, 게임을 조작해 결과와 화면을 확인하고, 배포용 파일까지 만들 수 있습니다. 아래는 클라이언트가 표준 입출력으로 서버를 시작하는 명령입니다.

```sh
./.tools/duxel-studio --mcp --workspace ./Games --allow-code
```

[프로젝트를 만들고 저장 전에 검사한 뒤 NativeAOT 실행 파일 만들기](docs/agent-games.ko.md) · [C# 편집 화면](docs/images/studio-script.png)

## 게임 네 가지와 빈 장면

아래 제목은 **Ctrl+N**으로 여는 **New scene** 목록에 표시되는 이름입니다. 각 명령은 도구를 설치한 폴더에서 실행하세요. `--play`를 붙이면 게임만 열리고 **Esc**로 종료합니다. `--play`를 빼면 해당 장면을 편집할 수 있습니다.

| [Lantern Grove](tools/Duxel.GameStudio.Shared/Games/GroveGame.cs) · 2D 모험 | [Starfall Circuit](tools/Duxel.GameStudio.Shared/Games/MarbleGame.cs) · 물리 퍼즐 |
| --- | --- |
| ![등불 숲의 다리 옆에서 Pip의 출발 위치를 편집하는 화면](docs/images/grove-editor.png) | ![별 세 개와 오른쪽 아래의 잠긴 관문이 보이는 구슬 퍼즐](docs/images/starfall-play.png) |
| 강 양쪽의 등불 네 개를 밝힌 뒤 오두막으로 돌아오세요. **WASD**나 방향키로 이동하고 **Space**를 누른 채 달립니다. | 구슬을 굴려 별 세 개를 모으고 오른쪽 아래 관문에 도착하세요. **WASD**나 방향키로 기울기를 조절하세요. 마우스 왼쪽 버튼을 누르고 있으면 구슬이 포인터를 향해 굴러갑니다. 빨간 구멍 앞에서는 **Space**로 속도를 줄이세요. |
| `./.tools/duxel-studio --scene Grove --play` | `./.tools/duxel-studio --scene Marble --play` |

| [Tidepool Bay](tools/Duxel.GameStudio.Shared/Games/CityGame.cs) · 도시 건설 | [Windpost](tools/Duxel.GameStudio.Shared/Games/WindpostGame.cs) · 3D 비행 |
| --- | --- |
| ![광장 주변에 집과 상점, 태양광 발전 시설이 있는 도시와 건설 도구](docs/images/tidepool-play.png) | ![우편 배달부가 하늘에 떠 있는 섬 사이로 날아가며 고리를 통과하는 모습](docs/images/windpost-play.png) |
| 30일 안에 주민 100명을 모으세요. 광장과 이어진 도로 옆에 상점과 발전 시설을 지어 보세요. **Q/E**로 도구를 고르고 왼쪽 버튼으로 짓거나 오른쪽 버튼으로 철거합니다. **WASD**로 화면을 옮기고 휠로 확대·축소합니다. | 배달부 Aster를 조종해 고리 여덟 개가 있는 항로를 완주하세요. 고리를 세 번 놓치면 비행이 끝납니다. **WASD**나 방향키로 방향을 바꾸거나 화면을 끌어 조종하세요. **Space**로 가속합니다. |
| `./.tools/duxel-studio --scene City --play` | `./.tools/duxel-studio --scene Windpost --play` |

빈 2D 장면은 **New scene**에서 **Untitled**를 선택하거나 아래 명령에 `Canvas`를 지정해 엽니다. 왼쪽 아래 **Assets**에서 **Scout**를 클릭해 캐릭터를 추가하세요. **F5**를 누르고 방향키로 움직여 보세요. [게임 스튜디오 사용법](docs/studio.ko.md)에서 게임별 편집 예시와 단축키를 확인할 수 있습니다.

```sh
./.tools/duxel-studio --scene Canvas
```

## 저장소에서 실행

[저장소](https://github.com/dimohy/Duxel.Game)를 내려받았다면 `global.json`에 맞는 .NET 11 SDK를 준비하고 저장소 루트에서 PowerShell을 여세요. 이 브랜치는 Duxel 0.7.17을 사용합니다. 패키지 원본에 해당 버전이 없으면 [로컬 패키지를 준비하세요](docs/film.ko.md#소스-빌드-준비하기).

```powershell
dotnet run --project tools/Duxel.GameStudio -c Release
```

아래 예제는 **New scene** 목록에 없습니다. 각각의 명령으로 실행하세요.

### [First Steps](samples/scenes/FirstSteps.yaml) · YAML로 만든 장면

```sh
dotnet run --project tools/Duxel.GameStudio -c Release -- --scene samples/scenes/FirstSteps.yaml
```

왼쪽에서 **Pip → Lantern**을 고르고 타임라인을 0초에서 4초까지 움직이세요. **F5**를 누르고 방향키로 걸어 보면 등불이 위아래로 움직이며 Pip을 따라옵니다.

### [Moonlake](samples/Duxel.Moonlake/Program.cs) · 보트 경기

```sh
dotnet run --project samples/Duxel.Moonlake -c Release -- --split
```

포인터나 좌우 방향키로 보트를 조종해 부표 사이의 관문 여덟 개를 통과하세요. 완주 후 **R**로 방금 끝낸 경기를 다시 보거나 화면을 클릭해 새 경기를 시작합니다.

`--split`은 같은 경기를 왼쪽 지도와 오른쪽 추적 카메라로 동시에 보여 줍니다. `--2d` 또는 `--3d`로 바꾸면 한 시점만 표시합니다. 명령 끝의 `-- --split`을 모두 빼면 호수의 파노라마가 열립니다.

### [Light Trail](samples/fba/LightTrail.cs) · C# 파일 하나로 만든 게임

```sh
dotnet run --file samples/fba/LightTrail.cs
```

**WASD**나 방향키로 민트색 보석을 움직이세요. 금빛 고리가 표시된 보석을 차례로 다섯 개 모으면 기록이 표시됩니다. **R**로 다시 시작합니다.

| Moonlake · 같은 경주를 두 시점에서 보기 | Light Trail · 금빛 고리를 따라 보석 모으기 |
| --- | --- |
| ![왼쪽에는 부표와 배를 위에서 본 지도, 오른쪽에는 배 뒤에서 본 항로](docs/images/moonlake-split.png) | ![격자판 가운데의 민트색 보석과 왼쪽 위 금빛 고리로 표시한 첫 목표](docs/images/light-trail.png) |

### [Lantern Lake](samples/fba/LanternLake.cs) · 그래픽 카드에서 실행하는 C# 반복문

```sh
dotnet run --file samples/fba/LanternLake.cs
```

C# 반복문 하나로 밤 호수의 모든 픽셀을 계산합니다. **스페이스바**로 그래픽 카드와 CPU를 번갈아 쓰면서 그림 한 장을 그리는 시간을 비교해 보세요. 직접 만든 반복문도 [같은 방법으로 옮길 수 있습니다](docs/gpu-loops.ko.md).

### [산길](samples/Duxel.Film) · 영상

`dotnet run --project samples/Duxel.Film -c Release -- preview artifacts/first-still 86`을 실행하면 새 폴더에 산길을 걷는 인물의 86번째 프레임을 저장합니다. [영상 만들기](docs/film.ko.md)에서 카메라를 옮기고 짧은 영상을 내보내거나 소리를 바꾸는 방법을 살펴보세요. 예제에 포함된 GLB 파일은 Blender 없이도 사용할 수 있습니다.

## Duxel 갤러리에서 보기

[Windows 또는 Linux에서 갤러리를 실행](https://github.com/dimohy/Duxel/blob/main/README.ko.md#갤러리-실행하기)하면 갤러리가 `Duxel.Game`과 `Duxel.Scenes`를 NuGet에서 함께 받습니다.

- **종합 예제 → Moonlake**에서 모범 주행을 보거나 직접 보트를 조종하세요. 경기 도중에 카메라를 바꿀 수 있습니다.
- **렌더링 실험 → 윈드포스트 3D**에서 하늘을 끌어 풍차 주위를 둘러보세요. **풍차 돌리기**를 끄고 **그림자 표시**, **점광원**, **후처리**를 하나씩 바꿔 보세요. 직접 비행하려면 스튜디오에서 **Windpost**를 선택해 **F5**를 누르세요.
- **렌더링 실험 → 스프라이트 속도 비교**에서 별 4,096개를 고르고 **GPU 인스턴싱**을 켜면 같은 별을 그리는 두 방식의 CPU 소요 시간을 비교할 수 있습니다.

![한국어 갤러리의 윈드포스트 3D에서 그림자, 점광원, 후처리를 켠 모습](docs/images/gallery-windpost.ko.png)

[갤러리 예제 안내](https://github.com/dimohy/Duxel/blob/main/docs/game.ko.md#갤러리에서-체험하기)에서 그림자 옵션과 예제 소스를 여는 방법을 확인하세요.

## 패키지 선택

| NuGet | 제공하는 기능 |
| --- | --- |
| [Duxel.Game](https://www.nuget.org/packages/Duxel.Game/0.7.5) | 고정 간격 시뮬레이션, 입력 기록·재생, 게임패드, 2D 물리, 소리, 스프라이트, 카메라, 3D 메시와 복셀 지형 |
| [Duxel.Game.Content](https://www.nuget.org/packages/Duxel.Game.Content/0.7.5) | C# 스크립트, 게임 동작 검사, YAML 장면 편집, glTF 2.0 모델과 골격 애니메이션 |
| [Duxel.Scenes](https://www.nuget.org/packages/Duxel.Scenes/0.7.5) | Moonlake 경기와 윈드포스트의 섬 등 여러 앱에서 재사용할 수 있는 장면 |
| [Duxel.GameStudio](https://www.nuget.org/packages/Duxel.GameStudio/0.7.5) | .NET 11 게임 에디터, MCP 서버, 플레이어와 NativeAOT 빌드 도구 |
| [Duxel.Game.Server](https://www.nuget.org/packages/Duxel.Game.Server/0.7.5) | 게임별 QUIC 서버, 웹 플레이어 연결과 저장소 관리 |
| [Duxel.GameHost](https://www.nuget.org/packages/Duxel.GameHost/0.7.5) | 게임 모듈을 실행하는 .NET 11 서버 도구 |

Duxel.Game과 Studio, GameHost, 예제는 .NET 11만 지원합니다. Duxel 패키지에서도 `net11.0` 빌드를 사용합니다. 데스크톱 게임은 운영체제에 맞게 `Duxel.Windows.App`과 `Duxel.Linux.App` 중 하나 또는 둘 다 참조하세요. 솔루션은 `src`의 게임 라이브러리와 NuGet의 Duxel 호스트를 사용합니다. Light Trail은 파일 맨 위에 지정한 버전의 패키지를 사용합니다.

```sh
dotnet build Duxel.Game.slnx -c Release
dotnet run --project tests/Duxel.Game.Tests -c Release
```

[C# 개발 안내](docs/runtime.ko.md)에서 창을 열지 않고 [입력을 기록하고 재생하는 예제](docs/runtime.ko.md#입력-기록과-재생)와 [그래픽·오디오 검증 방법](docs/runtime.ko.md#검증-방법)을 확인하세요.

## 버전별 변경 사항

- [0.7.5](https://www.nuget.org/packages/Duxel.Game/0.7.5)는 Duxel 0.7.17을 사용합니다. [물결과 항적](docs/runtime.ko.md#수면과-관절이-있는-메시-그리기)에 맞춰 물체를 띄울 수 있고, 같은 메시의 여러 자세를 한 번에 그릴 수 있습니다.
  - [이동을 기록하고 효과를 재생](docs/runtime.ko.md#이동을-기록하고-효과-재생하기)할 때 두 프레임 사이에 지난 동작도 감지합니다. `RegionWorkQueue`를 쓰면 현재 장면을 보여 주면서 일부 구역을 교체할 수 있습니다.
  - [Studio와 MCP](docs/agent-games.ko.md#studio와-플레이어의-빌드-정보-확인하기)에서 플레이어를 빌드할 때 쓴 어셈블리를 확인할 수 있습니다. 데스크톱 창을 최소화해도 게임의 로컬 시계는 멈춘 채로 제어 요청을 처리합니다.
  - [서버](docs/server.ko.md)는 같은 요청을 다시 받으면 저장한 응답을 돌려줄 수 있습니다. 영상 제작에는 WebP 텍스처를 사용할 수 있고 금속 표면의 결을 따라 빛이 비칩니다.
- [0.7.4](https://www.nuget.org/packages/Duxel.Game/0.7.4)는 Duxel 0.7.11을 사용합니다. 웹에서 카메라와 메시, 복셀의 행렬을 계산할 때 WebAssembly SIMD를 활용합니다. Studio가 내보낸 플레이어는 장면과 출시 정보를 UTF-8 바이트로 바로 읽습니다.
- [0.7.3](https://www.nuget.org/packages/Duxel.Game/0.7.3)은 Duxel 0.7.2를 사용합니다. `Lighting3D.LightGrid`로 [등불과 실내의 빛, 하늘빛](docs/runtime.ko.md#등불과-실내의-빛-비추기)을 칸에 담으면 그래픽 카드가 읽어 비춥니다. 해가 지거나 등불을 새로 놓아도 메시를 다시 칠하지 않습니다. `VoxelWorld.CopyTo`는 상자 안의 블록을 한 번에 읽습니다.
- [0.7.3](https://www.nuget.org/packages/Duxel.Game/0.7.3)는 Duxel 0.7.2를 사용합니다. CPU가 하던 일을 그래픽 카드로 옮기고, 화면에 보이지 않는 일을 뺐습니다.
  - `Gpu.For`를 쓰면 셰이더를 따로 만들지 않고 [C# 반복문을 그래픽 카드에서 실행](docs/gpu-loops.ko.md)할 수 있습니다. 호수 영상 한 장(1920 × 1080)을 그리는 데 CPU로는 249ms, RTX 5070 Ti Laptop으로는 13ms, Intel 내장 그래픽으로는 32ms가 걸립니다.
  - `FilmRelief`는 `UiRelief`의 종이 그림자를 그래픽 카드에서 픽셀 하나까지 똑같이 그립니다. `FilmCanvas.Cutout`은 줄마다 만나는 윤곽선만 확인하고 같은 색이 이어지는 구간을 한 번에 채웁니다.
  - `renderQuality`가 `film`이나 `reference`인 영상은 [빛의 광선](docs/film.ko.md)을 그래픽 카드에서 계산합니다. 걷는 Wayfarer를 720 × 1280으로 한 장 그리는 데 CPU로는 1.5초가 걸렸지만, Intel 내장 그래픽이나 RTX 5070 Ti Laptop에서는 약 0.1초가 걸립니다. `MeshRayScene`은 `Gpu.For` 안에서도 쓸 수 있습니다.
  - [미리 그린 그림](docs/film.ko.md)을 쓰는 영상은 그림을 읽을 때 검사하므로 여는 시간이 10~17초에서 1~3초로 줄었습니다. 한 장을 만드는 CPU 시간도 절반 아래로 줄었습니다.
  - [`MeshBatch`](docs/runtime.ko.md#같은-데이터를-여러-프레임에서-그리기)가 화면에 닿지 않는 그림자를 그리지 않고, 물체를 필요한 단계에만 보냅니다. `NearestFirst`를 켜면 가까운 물체부터 그립니다. Duxel 0.7.1과 함께 쓰면 1080p 마을 장면 한 장에 드는 Intel 내장 그래픽의 GPU 시간이 9.1ms에서 5.4ms로 줄어듭니다.
  - [`Display.TargetFrameRate`](docs/runtime.ko.md#화면-모드와-수직-동기화)로 1초에 몇 번 그리면 충분한지 정할 수 있습니다.
  - [Tidekeep](samples/Studio/voxel)과 [Emberwatch](samples/Studio/survival)는 브라우저에서 **F8**로 저장합니다. 전에는 **F5**를 썼는데, 웹에서는 저장되지 않고 페이지만 새로 고쳐졌습니다. 이미 만든 프로젝트는 [저장 키를 직접 바꾸세요](docs/web.ko.md#브라우저에서-확인할-사항).
  - 웹 플레이어가 필요한 파일을 한꺼번에 불러옵니다. Chrome과 Edge에서 소리를 켤 때 페이지가 멈추는 시간도 시험에서 최대 0.2초였는데 약 0.03초로 줄었습니다.
- [0.7.1](https://www.nuget.org/packages/Duxel.Game/0.7.1)은 Studio의 취소 오류를 고쳤습니다. Windows에서 영상 렌더링이나 빌드, 게임 동작 검사를 취소해도 `.duxel`에 임시 폴더가 남지 않습니다. 파일 접근 오류 대신 취소되었다는 결과를 돌려줍니다. Duxel 0.7.0을 사용합니다.
- [0.7.0](https://github.com/dimohy/Duxel.Game/releases/tag/v0.7.0)은 Duxel 0.7.0을 사용하고, 되풀이하는 작업의 CPU 사용량을 줄였습니다.
  - Studio에서 대화상자가 입력을 기다리는 동안 편집기를 초당 60번 다시 그리지 않습니다. Lantern Grove에서 노드를 끌 때 지형 레이어를 다시 만들지 않고 그대로 씁니다. 프로젝트를 열어 두었을 때 새 미리보기가 있는지는 매 프레임 대신 400ms마다 확인합니다.
  - 모노 소리를 섞는 데 드는 CPU 시간이 약 3분의 1 줄었습니다. 같은 메시를 이어서 그리거나 복셀 공간에 긴 광선을 쏠 때도 시간이 줄어듭니다. 소리의 표본값과 그리는 순서, 광선이 닿는 위치는 이전과 같습니다.
  - [게임 서버](docs/server.ko.md)가 작은 QUIC 메시지를 한 번에 쓰고, 한 번 읽는 동안 데이터베이스 반복자 하나를 재사용합니다. 백업할 때는 지도 페이지를 더 큰 단위로 읽어 검사합니다.
  - 벡터 명령을 지원하는 CPU에서 영상 프레임을 변환하는 속도가 약 두 배로 빨라졌습니다. 수채화 마무리에 걸리는 시간은 약 3분의 1 줄었습니다.
  - 장면 파일을 읽을 때 [CVE-2026-142212](https://github.com/advisories/GHSA-r5w3-c3gf-w53h)를 고친 YamlDotNet 18.1.2를 사용합니다.
- [0.6.2](https://www.nuget.org/packages/Duxel.Game/0.6.2)는 Duxel 0.6.4를 사용합니다. Studio에서 [받아쓰기](docs/voice.ko.md)를 켠 게임을 다시 빌드하면 박수의 잔향을 짧은 대답으로 잘못 인식하는 일이 줄어듭니다.
- [0.6.1](https://www.nuget.org/packages/Duxel.Game/0.6.1)은 Duxel 0.6.3을 사용합니다. [영상 예제](docs/film.ko.md)에서 애니메이션이 있는 GLB를 압축할 수 있습니다. [받아쓰기](docs/voice.ko.md)는 떨어져 들리는 짧은 충격음에 반응해 모델을 깨우는 일을 줄이고, 인식 결과를 확인한 뒤에 사전을 적용합니다.
- [0.6.0](https://github.com/dimohy/Duxel.Game/releases/tag/v0.6.0)은 Duxel 0.6.1을 사용합니다. [영상 제작](docs/film.ko.md)에서 `FilmCanvas.Cutout`으로 윤곽선의 가장자리를 매끄럽게 그리고 깊이값을 지정할 수 있습니다.

- 0.5.4는 Duxel 0.5.11을 사용합니다. Studio 게임에서 [목소리 전달과 기기 내 받아쓰기](docs/voice.ko.md#기기에서-받아쓰기)를 전환할 수 있습니다. 받아쓴 문장을 근처 플레이어에게 보내거나 본인만 볼 수 있는 초안으로 남길 수 있습니다.

- 0.5.3은 Duxel 0.5.10을 사용합니다. [근거리 음성 대화와 배경음악](docs/voice.ko.md)을 게임에 추가하고, 플레이어가 직접 마이크를 고를 수 있습니다. Studio에서 소리 없이 테스트할 때도 효과음이 끝나면 같은 재생 채널을 다시 쓸 수 있습니다.
- Studio 0.5.3에 [영상 편집과 내보내기](docs/film.ko.md)를 추가했습니다. MCP로 GLB 모델의 관절과 Blender가 그린 화면을 확인하고 음향을 교체할 수 있습니다. 미리보기는 작은 배경을 확대해도 글자를 원래 해상도로 그립니다. 내보낼 때는 원본 크기를 확인합니다. 인체 골격에 동작을 입힌 보행 예제와 반복 재생용 풍경 세 편이 들어 있습니다.

- [0.5.2](https://github.com/dimohy/Duxel.Game/releases/tag/v0.5.2)에서 Duxel 0.5.2를 적용했습니다. VSync를 끈 웹 플레이어는 화면 새로 고침을 기다리지 않고 다음 프레임을 그립니다. 테스트 명령과 상태 조회 기능은 검증용 빌드에만 들어갑니다.
- 0.5.0부터 .NET 11을 사용합니다. Studio에서 WebGPU와 WebGL 2를 지원하는 웹 플레이어를 내보낼 수 있습니다. GameHost는 데스크톱과 브라우저에서 접속한 플레이어를 같은 게임에 연결합니다.
- [0.4 계열의 변경 사항](https://github.com/dimohy/Duxel.Game/releases/tag/v0.4.790)

## 라이선스

[Apache License 2.0](LICENSE) · [NOTICE](NOTICE) · Copyright 2026 dimohy. 게임 스튜디오에 포함된 라이브러리의 고지는 [ThirdParty](tools/Duxel.GameStudio/ThirdParty)에서 확인할 수 있습니다.
