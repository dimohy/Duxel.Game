# C#에서 Duxel.Game 사용하기

[English](runtime.md) · [패키지 선택](../README.ko.md#패키지-선택) · [게임 스튜디오](studio.ko.md)

## 첫 게임 실행하기

.NET 11을 설치한 뒤 저장소 루트에서 `dotnet run --file samples/fba/LightTrail.cs`를 실행합니다. 방향키나 WASD로 불빛 다섯 개를 모으세요. **R**로 다시 시작할 수 있습니다. [LightTrail.cs](../samples/fba/LightTrail.cs) 파일 하나에서 게임 규칙과 카메라, 데스크톱 앱을 시작하는 코드를 함께 살펴볼 수 있습니다.

프로젝트에서 사용하려면 `Duxel.Game`과 운영체제에 맞는 호스트를 참조하세요. `Duxel.Windows.App`과 `Duxel.Linux.App`을 함께 참조할 수도 있습니다. 게임 패키지는 0.7.5, 호스트 패키지는 0.7.17을 사용하세요. 장면 파일과 glTF 모델을 불러올 때는 `Duxel.Game.Content`가 필요합니다. [Moonlake와 윈드포스트](../src/Duxel.Scenes)를 넣으려면 `Duxel.Scenes`를 추가하세요. Duxel 갤러리는 게임 런타임과 장면 라이브러리를 직접 참조합니다. 게임을 쓰지 않는 Duxel 앱은 게임 패키지를 설치할 필요가 없습니다.

## macOS 호스트를 소스에서 빌드해 검사하기

Mac에서는 Studio 0.7.5를 소스에서 빌드해야 편집기와 플레이어에 `Duxel.MacOS.App`을 포함할 수 있습니다. `global.json`에서 지정한 .NET SDK와 Xcode 명령줄 도구가 필요합니다. Mac에서 저장소 루트로 이동한 뒤 다음 명령을 실행하세요.

```bash
dotnet run --project tools/Duxel.GameStudio -c Release -- --project samples/Studio/voxel --build-test
dotnet run --project tests/Duxel.Game.Tests -c Release -- --mesh-batch
dotnet run --project tests/Duxel.Game.Tests -c Release -- --audio-device
```

NativeAOT 플레이어를 검사하려면 `--build-test --native`를 사용하세요. 실행 파일과 `libDuxelMac.dylib`를 비롯한 출력 파일을 함께 두세요. 테스트용 플레이어는 외부 제어 명령을 받으므로 배포용 플레이어는 따로 빌드합니다.

`GameConnection`으로 서버에 접속하는 게임은 [macOS용 MsQuic](https://learn.microsoft.com/dotnet/fundamentals/networking/quic/quic-overview)도 필요합니다. `brew install libmsquic`으로 설치했다면 터미널에서 `DYLD_FALLBACK_LIBRARY_PATH="$(brew --prefix)/lib${DYLD_FALLBACK_LIBRARY_PATH:+:$DYLD_FALLBACK_LIBRARY_PATH}" ./MyGame`을 실행하세요. `./MyGame`에는 실제 실행 파일 경로를 넣습니다. 서버에 접속하기 전에 `GameConnection.Supported`가 참인지 확인하세요. Finder에서 게임을 열면 터미널에서 지정한 이 설정은 적용되지 않습니다.

AppKit은 메인 스레드에서 창 모드를 바꿉니다. 다음 화면을 그릴 때 `Display.AppliedMode`로 적용 여부를 확인하세요. `FullWindow`는 메뉴 막대와 Dock을 제외한 작업 영역을 채우고, `Fullscreen`은 현재 모니터 전체에 테두리 없는 창을 표시합니다. `Windowed`로 돌아오면 원래 위치와 크기를 복원합니다. 마우스 오른쪽 버튼으로 시점을 돌리거나 테두리 없는 창에서 키보드 입력을 받으려면 Duxel 0.7.17 이상의 macOS 호스트를 사용하세요. macOS 플레이어는 Audio Queue Services로 효과음과 음악, 상대방의 음성을 재생합니다. macOS에서는 마이크 입력을 지원하지 않습니다.

Studio를 빌드할 때 `-p:DuxelRuntimeVersion=<버전>`으로 사용할 호스트 패키지 버전을 지정합니다. 기본값인 0.7.17로 빌드한 데스크톱 플레이어에서는 창을 숨겨 호스트가 화면 그리기를 중단하면 `GameScript.Show`도 게임 시계를 멈춥니다. 창을 다시 열면 기존 틱에서 이어 갑니다. 서버의 시간은 계속 흐를 수 있습니다. 같은 버전으로 `Duxel.Game.Tests`를 빌드하고 `--live-clock`을 실행하면 창을 복원할 때와 화면이 일시적으로 느려질 때의 동작을 각각 확인할 수 있습니다.

## Studio 프로젝트

[Studio와 MCP로 C# 게임 만들기](agent-games.ko.md)에서 프로젝트를 만들고 검사하는 과정을 살펴보세요. 일반 .NET 프로젝트에서는 `Duxel.Game.Content` 패키지를 참조하면 `Duxel.Game` 네임스페이스에서 [GameScript](../src/Duxel.Game.Content/Runtime/GameScript.cs)와 [게임 동작 검사 API](../src/Duxel.Game.Content/Runtime/GamePlayTest.cs)를 쓸 수 있습니다. Studio는 게임 실행에 필요한 코드만 플레이어에 넣습니다. 테스트 실행 코드는 검증용 빌드에만 들어갑니다. 실행할 때 YAML, glTF, MCP, 에디터 어셈블리가 필요하지 않습니다. 별도 패키지나 자원 변환 과정이 필요한 게임은 직접 구성한 .NET 프로젝트에서 빌드하세요.

이 저장소의 0.7.3에서 `GameScript.ContinuousRendering`은 기본적으로 참입니다. 화면이 가만히 있을 때 거짓을 반환하면 입력이나 다음 갱신 시점까지 기다릴 수 있습니다. `Draw`에서 `ui.RequestFrameAt(ui.GetTime() + 0.1)`을 호출하면 0.1초 뒤 갱신을 예약합니다. `ui.SetVSync`로 수직 동기화를 바꿀 수 있습니다. `GameFrameHistory`는 실제 표시 요청 사이의 시간(초)을 받아 평균 FPS와 FPS·프레임 시간의 95·99백분위수를 각각 계산합니다. 실행 설정을 바꿀 때는 `Reset()`으로 이전 표본을 비우세요.

## 화면 모드와 수직 동기화

저장소의 0.7.3에서 각 `GameScript`는 [GameDisplay](../src/Duxel.Game/Runtime/GameDisplay.cs)를 하나씩 갖습니다. `Display.Mode`에 `GameWindowMode.Windowed`(창), `FullWindow`(작업 표시줄이 보이는 전체 창), `Fullscreen`(현재 모니터를 채우는 전체 화면)을 지정합니다. 원하는 키를 눌렀을 때 `Display.CycleMode()`를 호출하면 세 가지 모드를 차례로 바꿉니다. `Display.VSync = !Display.VSync`로 수직 동기화를 켜거나 끕니다. 기본은 창 모드이며 수직 동기화가 켜져 있습니다. 모니터 해상도를 바꾸거나 그래픽 장치를 독점하지 않습니다. Windows에서는 원래 창 위치와 크기를 복원합니다. Linux에서는 X11 창 관리자가 최대화와 전체 화면 요청을 처리합니다. 직접 만든 화면에서는 실행 전에 `display.Bind(options)`를 사용하고 화면을 표시할 때 `display.Apply(ui)`를 호출합니다. 프레임 정보를 수집하려면 `Start`에서 `Display.CollectFrameMetrics`를 켜세요.

0.7.2부터는 1초에 몇 번 그리면 충분한지 `Display.TargetFrameRate`로 정할 수 있습니다. CPU와 GPU 사용량도 거의 같은 비율로 줄어듭니다. 게임 도중에도 바꿀 수 있어서, 플레이어가 움직일 때는 60, 화면이 잔잔할 때는 30으로 둘 수 있습니다. Duxel은 화면 갱신을 통째로 건너뛰되, 목표보다 적게 그리지는 않습니다. 그래서 60으로 두면 60Hz와 120Hz 화면에서는 1초에 60번, 144Hz 화면에서는 72번 그립니다. 기본값인 `0`은 화면을 갱신할 때마다 그립니다. [Duxel이 프레임 간격을 맞추는 방법](https://github.com/dimohy/Duxel/blob/main/docs/rendering.ko.md#그리는-횟수-줄이기)

```csharp
public override void Draw(UiImmediateContext ui, UiRect viewport)
{
    Display.TargetFrameRate = _playerMoved ? 60 : 30;
    // ...
}
```

## 부품을 묶어 물체 만들기

[ObjectHierarchy](../src/Duxel.Game/Runtime/ObjectHierarchy.cs)는 노드의 선언 순서와 관계없이 상위 물체의 변환을 각 부품에 적용합니다. 메시나 블록마다 소속을 나타내는 고유 이름을 저장하세요. 아래 예에서 날개만 회전합니다. 집을 옮기면 풍차의 몸체와 날개가 모두 따라오고, 옆 가로등은 제자리에 남습니다.

```csharp
var angle = MathF.PI / 4;
var pivot = new Vector3(0, 4, 0);
var tree = new ObjectHierarchy([
    new("house"), new("mill", "house"), new("tower", "mill"),
    new("rotor", "mill"), new("lamp")
]);
var poses = Enumerable.Repeat(Matrix4x4.Identity, tree.Count).ToArray();
poses[tree.IndexOf("house")] = Matrix4x4.CreateTranslation(3, 0, 0);
poses[tree.IndexOf("rotor")] = Matrix4x4.CreateRotationZ(angle, pivot);
tree.Compose(poses, poses);
```

변환 배열은 한 번만 만들고 매번 각 부품의 변환을 다시 지정한 뒤 `Compose`를 호출하세요. 화면을 그릴 때와 충돌을 판정할 때 같은 결과를 사용합니다. 생성자는 순환 관계나 존재하지 않는 부모, 중복 이름을 거부합니다.

## 여러 블록을 함께 움직이기

저장소의 0.7.3에는 [MotionTrack](../src/Duxel.Game/Runtime/MotionTrack.cs)이 포함됩니다. 움직일 물체를 자체 좌표계에 그대로 두고, 동작 상태와 같은 기준으로 시간을 잽니다. 서버는 동작을 시작한 시각과 진행 위치, 작동 여부를 보냅니다. 뒤늦게 접속한 클라이언트도 이 정보로 현재 위치와 각도를 계산합니다.

```csharp
var hinge = new MotionTrack(MotionPlayback.Switch, 650,
    pivot: new Vector3(0, 0, .5f), axis: Vector3.UnitY, radians: MathF.PI / 2);
var state = new MotionState(1000, Phase: 0, Enabled: false);
state = hinge.SetEnabled(state, 1500, true);
var transform = hinge.Transform(state, 1825);
movingBlocks.Draw(batch, transform * world);
```

`Switch`는 목표를 도중에 바꿔도 끊기지 않습니다. `Loop`는 일정한 속도로 반복합니다. `PingPong`은 한 주기 동안 한 번 왕복합니다. `MotionTrack.Wrap`으로 여러 물결이나 빛의 위치에 서로 다른 간격을 주면 정해진 구간에서 이어져 보입니다. `DurationMilliseconds`와 시각은 밀리초 단위입니다. 매 프레임 복셀을 다시 만들지 않고 같은 변환을 렌더링과 충돌 판정에 사용하세요.

## 시간과 입력 처리

- `IGameSimulation.Update`에 게임 규칙을 구현합니다. 이동 속도에 `tick.DeltaSeconds`를 곱해 한 번에 움직일 거리를 구합니다. `false`를 반환하면 그 시점에 게임이 끝납니다.
- `UiScreen.Render`가 호출될 때마다 화면 영역을 지정해 `GameInputMap.Read`로 입력을 읽습니다. 게임패드를 지원하려면 `GamepadDevice.Poll()`의 결과도 전달하세요. 키는 `GameInputMap.Keys`에서 바꿀 수 있습니다. 입력을 읽은 뒤 `!ui.IsPresentationPass`이면 바로 반환하세요. 그래야 화면을 한 번 그리는 사이에 눌렀다 놓은 키도 처리할 수 있습니다.
- 화면을 한 번 그릴 때마다 `GameSession.Advance`에 경과 시간을 초 단위로 전달합니다. 여러 카메라가 같은 게임 상태를 사용합니다. [Moonlake](../samples/Duxel.Moonlake)에서 한 경기를 두 시점으로 보는 예를 확인하세요. 기본값은 초당 120틱, 프레임당 최대 16틱입니다. 장시간 멈춘 뒤 처리 한도를 넘겨 건너뛴 틱 수는 `Clock.DroppedTicks`에서 볼 수 있습니다.
- 화면을 닫을 때 세션을 해제하세요. `Load`는 이전 시뮬레이션이 `IDisposable`을 구현했다면 해제한 뒤 새 시뮬레이션으로 교체합니다. 장면 교체는 프레임 사이에 하세요.

## 입력 기록과 재생

아래 코드를 저장소 루트에 `Replay.cs`로 저장하고 `dotnet run --file Replay.cs`를 실행하세요. [FirstSteps.yaml](../samples/scenes/FirstSteps.yaml)을 열고 초당 60프레임으로 1초간 Pip을 움직인 뒤 초당 30프레임으로 재생합니다. 창을 열지 않고 `120 ticks, 360 -> 480`을 출력합니다.

```csharp
#:property TargetFramework=net11.0
#:property PublishAot=false
#:package Duxel.Game.Content@0.7.5

using System.Numerics;
using Duxel.Game;
using Duxel.Game.Content;

var document = SceneYaml.Parse(File.ReadAllText("samples/scenes/FirstSteps.yaml"));
GameScene Create() => document.Instantiate(new Dictionary<string, Func<SceneNode, GameBehavior>>
{
    ["Walk"] = _ => new Walk()
});
using var session = new GameSession(Create());
Vector2 Pip() => ((GameScene)session.Simulation).Find("Pip")!.WorldMatrix.Translation;
var start = Pip();
var tape = session.StartRecording();
for (int i = 0; i < 60; ++i)
    session.Advance(1.0 / 60, new GameInput(Move: Vector2.UnitX));
var end = Pip();

session.Load(Create(), tape);
for (int i = 0; i < 30; ++i)
    session.Advance(1.0 / 30);
if (!session.Finished || Pip() != end || end.X - start.X != 120)
    throw new InvalidOperationException("Replay diverged");
Console.WriteLine($"{tape.Count} ticks, {start.X} -> {end.X}");

sealed class Walk : GameBehavior
{
    public override void Update(GameObject entity, GameTick tick, GameInput input)
    {
        var local = entity.Transform;
        entity.Transform = local with { Position = local.Position + 120 * tick.DeltaSeconds * input.Move };
    }
}
```

첫 틱 전에 기록을 시작하세요. 재생할 때는 시작 상태와 초당 틱 수, 난수 시드가 같아야 합니다. 기록에는 입력이 담깁니다. 게임 규칙에서 별도의 시계나 매번 다른 난수 시드를 사용하면 결과가 달라질 수 있습니다.

### 이동을 기록하고 효과 재생하기

관찰할 대상마다 [`GameMotionHistory`](../src/Duxel.Game/Runtime/GameMotionHistory.cs)를 하나씩 만드세요. 그리기 함수에서 입력을 받은 틱, 화면에 그린 위치, 카메라 위치를 `pose`에 담아 `history.Submit(ui, pose)`를 호출합니다. 서버에서 마지막으로 받은 시각은 `RemoteMotion.ServerMilliseconds`로 넣을 수 있습니다. 같은 스레드에서 렌더러의 프레임 측정값을 `history.Record(metrics)`에 넘기세요. 기록을 순서대로 읽거나 `Read()`로 집계할 수 있습니다. 그리기 번호로 원래 자세를 찾아 화면 제출 한 건당 한 번만 기록합니다. 화면 표시를 알리는 콜백은 늦게 올 수 있어 이 기록만으로 실제 입력 지연을 알 수는 없습니다. 순간이동과 원점 이동은 따로 표시하세요. 등속 구간에만 `ExpectedVelocity`를 넣고 정지 상태가 끝날 때까지 `StopTarget`을 유지합니다. 중간 기록이나 정지 시작 시점이 빠지면 정지에 걸린 시간을 알 수 없습니다.

프레임 사이에 지나간 효과를 재생하려면 [`MotionCueCursor`](../src/Duxel.Game/Runtime/MotionCueCursor.cs)에 `MotionTrack`과 효과 시점을 밀리초 단위로 오름차순으로 넘기세요. `Start(state)`로 시작하고 매번 `Advance(nowMilliseconds, emit)`를 호출합니다. 반복 동작의 경계는 한 주기의 끝으로 지정합니다. 중간에 합류했다면 합류 시각을 함께 넘겨 이전 효과를 건너뛰세요. 기본 설정에서는 250ms보다 오래된 효과를 생략합니다. 중단할 때는 `Cancel()`을 호출합니다. 보상과 피해는 서버에서 판정하세요.

### 장면을 전환하고 구역별로 갱신하기

0.7.5의 [`RegionWorkQueue`](../src/Duxel.Game/Runtime/RegionWorkQueue.cs)는 키마다 필요한 입력 전체를 받습니다. 장면을 통째로 바꿀 때는 키 하나를 쓰고, 일부만 고칠 때는 영향을 받는 구역별로 키를 두세요. 준비 함수는 `Task`를 곧바로 반환해야 합니다. 준비 작업이 끝나면 렌더링 스레드에서 별도로 관리할 자원을 만들어 연결합니다. 준비 데이터가 `IDisposable`이면 큐가 사용 후 해제합니다.

같은 스레드에서 `Request`로 요청하고 매 프레임 `Process(budget)`을 호출합니다. 한 번에 시작할 건수와 결과를 처리할 건수에 각각 같은 한도를 적용합니다. 빛을 가리는 변화, 화면에 보이는 구역, 배경 순으로 처리합니다. 같은 키의 새 요청이 오면 이전 결과는 버립니다. 준비 중이거나 오류가 났을 때는 `Visible(key)`로 직전 장면을 그릴 수 있습니다. 충돌과 선택 판정에는 `Current(key)`만 쓰세요. `LastError(key)`로 원인을 확인하고 새 요청으로 재시도합니다. 구역을 떠나면 `Remove(key)`를 호출하세요. 종료할 때는 렌더링 스레드에서 `TryClose()`가 참을 반환할 때까지 프레임마다 확인한 뒤 큐와 렌더러를 해제하세요. [장면과 격자 검사](../tests/Duxel.Game.Tests/RegionTests.cs)에서 예를 볼 수 있습니다.

## 장면과 자원

`SceneYaml.Parse`가 장면 문서를 읽고 검증합니다. 물체마다 다른 이름을 붙이고 부모를 자식보다 먼저 선언하세요. 파일에서 키프레임 시간은 초, 회전 각도는 도 단위로 적습니다. `Transform2D`는 라디안을 사용합니다. `SceneDocument.Instantiate`는 2D 객체의 부모와 자식을 연결하고 앱에서 등록한 함수로 동작을 만듭니다. `GameBehavior`의 `Enter`, `Update`, `Exit`에서 각 시점의 동작을 구현하세요. 그림을 그리고 시간에 맞춰 애니메이션을 적용하는 방법과 게임 규칙은 [스튜디오 게임 예제](../tools/Duxel.GameStudio.Shared/Games)에서 볼 수 있습니다.

`SceneEditor`로 편집을 취소하거나 다시 실행하고 장면을 저장할 수 있습니다. 이미지와 모델, 소리 파일은 장면 폴더 안에 두고 `..`가 없는 상대 경로로 지정하세요. 기존 파일은 `SceneEditor.Open`으로 열어야 저장하기 전에 외부에서 변경한 내용을 감지할 수 있습니다.

## 복셀 지형

`Duxel.Game`의 [VoxelWorld](../src/Duxel.Game/Voxels/VoxelWorld.cs)는 불투명한 블록으로 지형을 만듭니다. 좌표는 정수이고 Y축이 위를 가리킵니다. 블록이 있는 곳에만 16 × 16 × 16칸짜리 청크를 할당합니다. 음수 좌표도 쓸 수 있습니다. 재료는 1~255가지이며 0은 빈칸입니다.

```csharp
using Duxel.Core;
using Duxel.Game;

var world = new VoxelWorld([new VoxelMaterial(new UiColor(67, 166, 106))]);
for (int z = 0; z < 16; z++)
    for (int y = 0; y < 16; y++)
        for (int x = 0; x < 16; x++)
            world[x, y, z] = 1;

var mesh = world.GetMesh(new VoxelCoord(0, 0, 0));
Console.WriteLine($"{world.BlockCount} blocks, {mesh.Faces} faces, {mesh.Quads} quads");
```

빈틈없이 채운 청크 하나의 출력은 `4096 blocks, 1536 faces, 6 quads`입니다. [메시 생성 코드](../src/Duxel.Game/Voxels/VoxelMesher.cs)가 안쪽 면을 없앤 뒤 재료와 방향이 같은 면을 직사각형으로 합칩니다. 구멍이 있거나 여러 재료가 섞이면 사각형 수가 늘어납니다. 블록의 윗면, 옆면, 아랫면에 각각 다른 색을 지정할 수 있습니다.

- `MeshBatch.Begin`과 `End` 사이에서 `world.Draw(batch)`를 호출하세요. 카메라 화면과 그림자에 필요한 청크를 먼저 고릅니다. 블록을 바꾸면 그 청크와 인접한 면이 달라진 이웃 청크만 다시 계산합니다. 반환값의 `RebuiltChunks`, `Faces`, `Quads`에서 다시 계산한 청크 수와 면을 합치기 전후의 개수를 확인할 수 있습니다.
- [Raycast](../src/Duxel.Game/Voxels/VoxelPicking.cs)는 광선이 처음 만난 블록을 찾습니다. `hit.Cell`을 지우거나, 법선이 0이 아닐 때 `hit.Adjacent`에 블록을 놓으세요. [MoveBox](../src/Duxel.Game/Voxels/VoxelCollision.cs)는 상자가 지형에 부딪히면 벽을 따라 움직입니다. 지형과 겹치지 않는 시작 중심점, 각 축 길이의 절반, 이동량을 복셀 좌표계에 맞춰 넘기세요.
- [Save와 Load](../src/Duxel.Game/Voxels/VoxelStorage.cs)는 같은 값이 연속한 구간을 압축해 DXV1 형식으로 읽고 씁니다. 전달한 스트림은 호출한 쪽에서 닫습니다. 기본 읽기 한도는 16,384청크입니다. 지형을 필요할 때마다 불러오는 기능, 반투명 유체, 멀티플레이 동기화는 게임에서 별도로 구현해야 합니다.

[Tidekeep의 게임 규칙](../samples/Studio/voxel/Scripts/Game.cs)과 [MCP로 지형을 편집하는 방법](agent-games.ko.md#복셀-지형-만들기)을 참고하세요.

## 그래픽과 소리

[근거리 음성 대화와 게임 소리](voice.ko.md)에서 마이크 선택, 거리별 음량 조절, 효과음 재생과 배경음악 전환 방법을 살펴보세요.

| 구성 요소 | 사용 방법 |
| --- | --- |
| `SpriteBatch`, `TextureStore`, `TileMap` | 이미지를 보관하고 화면에 보이는 타일과 스프라이트를 그립니다. 물체를 옮길 때 충돌을 검사할 수 있습니다. 텍스처를 만들거나 해제할 때는 화면을 그리는 단계에서 처리하세요. |
| `PhysicsWorld2D` | 원과 회전한 상자의 충돌을 일정한 간격으로 계산합니다. 센서로 물체의 진입을 감지할 수 있습니다. [Starfall Circuit](../tools/Duxel.GameStudio.Shared/Games/MarbleGame.cs)을 참고하세요. |
| `Camera3D`, `MeshBatch` | 위쪽이 +Y인 오른손 좌표계를 사용합니다. 프레임마다 같은 메시를 재사용하고 모양과 재질이 같은 물체를 묶어 그리세요. 투영과 광선으로 화면 위치와 3D 물체를 연결할 수 있습니다. |
| `Lighting3D` | `MeshBatch`의 햇빛과 안개, 그림자, 후처리를 정합니다. 등불과 방이 많으면 [빛 격자](#등불과-실내의-빛-비추기)를 더하세요. |
| `GltfModel` | `.gltf`와 `.glb`에서 삼각형 메시를 읽습니다. 모델에 포함하거나 외부 파일로 연결한 텍스처는 PNG, JPEG, 단일 프레임 WebP(`EXT_texture_webp`)를 지원합니다. 텍스처 한 장당 최대 16,777,216픽셀까지 읽을 수 있습니다. 움직이는 물체마다 `CreatePose()`를 호출하세요. 스킨당 관절은 최대 256개이며 한 정점에 관절 4개까지 영향을 줄 수 있습니다. [OPAQUE 또는 MASK 재질](https://registry.khronos.org/glTF/specs/2.0/glTF-2.0.html#alpha-coverage)을 사용하세요. BLEND 재질은 지원하지 않습니다. 움직이는 물체는 프레임마다 같은 자세 객체를 갱신합니다. 관절과 알파 마스크가 그림자에도 반영됩니다. |
| `SoundClip`, `AudioMixer`, `GameAudioDevice` | 8·16·24·32비트 PCM 또는 32비트 실수 형식의 모노·스테레오 WAV를 섞어 재생합니다. Windows에서는 WaveOut, Linux에서는 PulseAudio를 사용합니다. 사용이 끝나면 장치를 해제하세요. |

## 같은 데이터를 여러 프레임에서 그리기

- [SpriteBatch](../src/Duxel.Game/Graphics/SpriteBatch.cs)는 같은 텍스처를 쓰는 스프라이트를 입력 순서대로 모읍니다. 회전한 이미지도 `AddSpriteQuadInstances`로 보내고 GPU에서 삼각형을 만듭니다. 투명한 물체를 그릴 때는 앞뒤 순서가 바뀌지 않도록 주의하세요.
- [TileLayer](../src/Duxel.Game/Graphics/TileLayer.cs)를 지도와 함께 만들어 두고 프레임마다 `Draw(camera)`를 호출하세요. 기본 구역은 16×16칸입니다. 타일을 바꾸면 해당 구역만 다시 그리고, 카메라를 이동할 때는 겹치는 구역을 재사용합니다. 색상표나 그리는 규칙을 바꾼 뒤에는 `Invalidate()`를 호출하세요. `Rebuilt`, `Reused`, `ResidentChunks`로 결과를 확인할 수 있습니다.
- [ParticleField2D](../src/Duxel.Game/Graphics/ParticleField2D.cs)는 입자 위치를 GPU에 보관합니다. 카메라별로 `Draw(camera, deltaSeconds)`를 호출해도 한 프레임에 한 번만 시뮬레이션합니다. 일시 정지 중에는 0초를 전달하세요. 장식용 입자는 한 번에 최대 50ms만 진행하며 기본적으로 서로 충돌하지 않습니다. 장면을 닫을 때 타일 레이어와 입자 필드를 해제하세요.
- [MeshBatch](../src/Duxel.Game/Graphics3D/MeshBatch.cs)는 같은 도형, 텍스처와 골격 자세를 공유하는 인스턴스를 `SubmitMeshBuffer`로 넘깁니다. 현재 프레임이 데이터를 넘겨받으면 비워진 버퍼에 다음 묶음을 채울 수 있습니다. `Lighting3D.SunShadows`로 그림자를 계산할 영역을 정하세요. 빛이 비추는 영역에는 카메라 밖에서 그림자를 드리우는 물체도 남습니다. 바닥 한 면에 투영할 때는 `MeshBatch.Shadow`를 별도로 사용할 수 있습니다.
- `MeshBatch`는 물체를 필요한 그리기 단계에만 보냅니다. 그림자가 화면에 닿을 수 없는 물체는 그림자 지도에서 빼고, 그림자만 보이는 물체는 색을 칠하는 단계에서 뺍니다. `NearestFirst = true`로 설정하면 `End`가 가까운 묶음부터 그려, 나중에 가려질 면을 GPU가 칠하지 않습니다. 이때 텍스처로 구멍을 내는 묶음은 불투명한 묶음 뒤에 그리고, 바닥에 투영한 그림자는 호출한 순서를 지킵니다. 두 면이 정확히 같은 평면에 있으면 그리는 순서에 따라 보이는 면이 달라지므로, 켜기 전과 후의 그림을 비교해 보세요.

## 등불과 실내의 빛 비추기

0.7.3부터 `Lighting3D.LightGrid`를 지정하면 `MeshBatch`의 메시를 [빛 격자](https://github.com/dimohy/Duxel/blob/main/docs/light-grid.ko.md)로 비춥니다. 격자는 보는 사람 주변의 칸에 등불과 실내의 빛, 하늘이 보이는 정도를 담습니다. 등불을 새로 놓으면 그 주변 칸만 바뀝니다. 해가 지거나 날씨가 바뀔 때는 `UiLightGridView`의 값 몇 개만 바꾸면 되므로 청크의 정점 색을 다시 칠하지 않습니다.

- 등불의 빛을 퍼뜨릴 때는 [`VoxelWorld.CopyTo`](../src/Duxel.Game/Voxels/VoxelWorld.cs)로 주변 블록을 복사하세요. 상자 하나를 한 번에 읽으므로, 계산은 복사한 데이터로 다른 스레드에서 할 수 있습니다.
- `UiMeshShader.Unlit` 재질은 자기 색을 유지합니다. 등불의 유리에 쓰세요.
- 창 없이 그리는 `MeshBatch.End`도 CPU로 같은 빛을 그립니다. `FilmPainter`는 격자를 지원하지 않습니다.

### 수면과 관절이 있는 메시 그리기

[`EnvironmentFrame3D`](../src/Duxel.Game/Graphics3D/EnvironmentFrame3D.cs)에 해와 달의 방향, 바람, 물결의 기준 시각과 지역 원점을 한 프레임에 한 번만 담으세요. 그림자용 방향을 따로 주면 해가 움직여도 그림자 지도를 재사용할 수 있습니다. `WaterUv(localXZ)`로 수면 꼭짓점의 UV를 정하고 `Water(color, fullStrengthSpeed)`로 재질을 만드세요. 원점은 32미터 주기로 맞춥니다. `Lighting(settings)`는 기존 그림자 지도를 유지한 채 광원 방향을 바꿉니다.

윤슬을 그릴 수 있는지는 `Material3D.SupportsWater`로 확인합니다. `Material3D.SupportsReflectiveWater`가 참이면 Core의 `UiWaterReflection`으로 만든 텍스처를 `ReflectiveWater(color, fullStrengthSpeed, texture)`에 넘길 수 있습니다. 이때는 장면의 좌표계를 고정하고 `UiWaterReflection`이 제공하는 UV 범위 0~1의 사각형을 쓰세요. 반투명한 면은 먼 곳부터 그립니다. 반사 텍스처가 투명한 곳에서는 같은 월드 XZ 위치의 일반 수면과 똑같이 물결이 움직입니다. 햇빛이 약할 때도 수평선 쪽 하늘색을 지정하세요.

물에 뜬 물체를 움직이려면 `frame.Water(...)`로 만든 재질에서 `material.TrySampleWater(frame.WaterUv(localXZ), out float height, out Vector3 normal)`을 호출하세요. 평소 수위에 `height`(m)를 더하고 법선에 맞춰 물체를 기울이면 같은 세기와 시점의 물결을 따라갑니다. `ReflectiveWater`와 `RefractiveWater`에서는 이 함수에 월드 좌표의 XZ를 그대로 넘기세요. `Material3D.SupportsWaterHeight`가 거짓인 환경에서는 호출 결과가 거짓이고 높이는 0, 법선은 수직 위쪽입니다.

항적을 그릴 때는 같은 시각의 수면과 물에 뜬 물체가 [`WaterDisturbance3D`](../src/Duxel.Game/Graphics3D/WaterDisturbance3D.cs) 하나를 함께 사용합니다. `WaterImpulse3D(Center, Height, Radius, Age, Speed, Lifetime)`에 장면의 XZ 좌표, 부호가 있는 높이(m), 처음 파동의 반폭(m), 발생 후 경과 시간(초), 바깥으로 퍼지는 속도(m/s), 지속 시간(초)을 넣으세요. 배가 움직여도 이미 생긴 파동의 중심은 그대로 둡니다. 장면 원점을 옮길 때는 파동의 중심과 메시의 이동량을 함께 보정하세요.

```csharp
var surface = original;
var material = frame.Water(tint, fullStrengthSpeed);
#if DUXEL_DISTURBED_WATER
if (Material3D.SupportsDisturbedWater)
{
    var field = new WaterDisturbance3D(impulses);
    surface = field.Deform(original, translation);
    if (!ReferenceEquals(surface, original))
        material = Material3D.DisturbedWater(tint, material.Roughness, frame.WavePhase);

    var sceneXZ = localXZ + translation;
    if (material.TrySampleWater(frame.WaterUv(sceneXZ), field, sceneXZ, out var height, out var normal))
        PlaceFloat(level + height, normal);
}
#endif
```

예제의 `PlaceFloat`는 게임에서 물체의 위치와 기울기를 정하는 함수입니다. 여러 구역을 그린다면 반복문 밖에서 `field`를 한 번만 만드세요. `Deform`에 매번 평평한 원본 사각형과 XZ 이동량을 넘깁니다. 각 사각형은 X와 Z가 모두 최소인 꼭짓점부터 +Z, +X, −Z 순서로 정점 네 개를 놓고 인덱스는 `012, 023`으로 지정합니다. UV는 미터 단위로 이어지게 합니다. 기본 간격은 0.125m입니다. 항적 사이의 평평한 부분은 성기게 두고 파동이 닿지 않은 메시는 재사용합니다. 직접 만든 격자에 `RefractiveWater`를 쓸 때는 `field.Displace(vertex, translation, refractive: true)`로 양수인 수심도 함께 조절할 수 있습니다.

Studio 0.7.5의 데스크톱·웹 템플릿은 런타임 버전이 0.7.17 이상이면 `DUXEL_DISTURBED_WATER`를 정의합니다. 실제로 불러온 Core에서 `SupportsDisturbedWater`도 확인하세요. 별도 프로젝트에서는 이 API가 들어 있는 Game을 참조할 때 기호를 정의합니다. 이전 런타임에서는 원본 메시와 재질을 유지합니다.

`Material3D.SupportsRefractiveWater`가 참이면 수평면을 작은 삼각형으로 나누고 `frame.RefractiveWater(color, fullStrengthSpeed, bed)`로 그릴 수 있습니다. 정점 UV의 첫 값에는 잔잔한 수면부터 바닥까지의 수심(m)을 넣고 둘째 값에는 진폭 배율을 넣으세요. 고정할 물가에서 0으로 시작해 탁 트인 곳에서 1이 되도록 높입니다. 같은 카메라로 물속 물체만 별도로 그린 RGBA8 텍스처를 넘기세요. RGB에 알파를 미리 곱합니다. 수면이 오르내리며 물밑이 굴절돼 보이고, 투명한 부분에는 기존 배경이 보입니다. 이 기능이 없는 런타임에서는 텍스처를 무시하고 잔잔한 수면을 그립니다.

같은 메시를 다른 자세로 여러 번 그릴 때 `MeshBatch.SupportsPoseBatching`이 참이면 `MeshBatch.BatchPoses = true`를 시험할 수 있습니다. 기본값은 자세별로 따로 그립니다. 새 Core와 렌더러를 함께 쓰면 불투명한 면이나 알파값으로 구멍을 낸 면을 조건이 맞을 때 한 번에 그립니다. `End`를 호출할 때까지 관절 배열은 바꾸지 마세요. 자세가 같으면 배열도 공유하세요. [자세별 검사](../tests/Duxel.Game.Tests/PoseBatchTests.cs)에서 그림자와 프레임 처리 시간, 전송량을 비교합니다.

## 장면 파일에 효과 저장하기

[SceneEffects](../src/Duxel.Game/Graphics/SceneEffects.cs)는 카메라에 따라 바뀌는 행렬을 제외한 효과 설정을 보관합니다. 기존 장면은 `effects`가 없어도 열립니다. 다음 예시는 윈드포스트 장면의 최상위에 넣습니다.

```yaml
effects:
  sunAngle: 35
  pointIntensity: 0.7
  shadowResolution: 512
  exposure: 0.15
  vignette: 0.2
```

`shadowResolution`은 256, 512, 1024, 2048 중 하나입니다. `shadows: false`나 `postProcessing: false`로 각 효과를 끌 수 있습니다. 2D에서는 `night`와 `edgeShade`, 등불 숲에서는 `particles`, `particleCount`(0~512), `particleSize`, `particleSpeed`도 사용할 수 있습니다. `SceneEditor.SetEffects`로 변경하면 되돌리기 이력에 남고, 저장할 때 기본값과 다른 설정만 기록합니다. [게임 스튜디오에서 직접 조절하기](studio.ko.md#효과-편집하기)

## 검증 방법

저장소 루트에서 다음 명령을 실행합니다. 첫 테스트에서는 게임 규칙, 장면 저장과 복원, 입력 재생과 편집기 동작을 검사합니다. 두 번째 테스트는 실제 창을 열어 렌더링한 픽셀을 확인하고 출력 장치에 무음 신호를 보냅니다. Vulkan을 지원하는 데스크톱 환경과 오디오 출력 장치가 필요합니다. Linux에서는 X11 또는 Xwayland와 `libpulse-simple.so.0`을 준비하세요. `--gpu-loops`와 `--gpu-rays`는 창을 열지 않고 [그래픽 카드에서 실행한 반복문과 광선](gpu-loops.ko.md)의 결과를 CPU와 비교합니다. `--mesh-scenes`는 작은 3D 장면을 그려서, 보이지 않는 물체와 그림자를 빼도 모든 픽셀이 그대로인지 확인합니다.

```sh
dotnet build Duxel.Game.slnx -c Release -warnaserror
dotnet run --project tests/Duxel.Game.Tests -c Release
dotnet run --project tests/Duxel.Game.Tests -c Release -- --graphics --audio
dotnet run --project tests/Duxel.Game.Tests -c Release -- --gpu-loops
dotnet run --project tests/Duxel.Game.Tests -c Release -- --gpu-rays
dotnet run --project tests/Duxel.Game.Tests -c Release -- --mesh-scenes
dotnet run --project tools/Duxel.GameStudio -c Release -- --verify artifacts/check
dotnet run --project tools/Duxel.GameStudio -c Release -- --benchmark 1800 --scene City
dotnet run --project tools/Duxel.GameStudio -c Release -- --benchmark 1800 --scene Windpost
```

`--verify`에는 새 폴더나 빈 폴더를 지정하세요. YAML 파일 5개, 템플릿마다 편집·실행 화면을 한 장씩 담은 PNG 파일 10개, `result.txt`가 생깁니다. 검사 결과와 화면을 함께 살펴보세요. 성능 검사는 처음 60프레임을 제외하고 120~10,000프레임을 측정합니다. City는 실행한 창에 키 입력도 보냅니다. 시간은 화면 표시를 요청하는 시점까지 측정하므로 모니터에 나타날 때까지 걸리는 시간은 포함하지 않습니다. 드라이버와 창 크기, 렌더링 설정, 실행 조건을 맞춰 비교하세요.

일반 편집 창을 열려면 `--verify`를 빼고 `--scene Windpost`만 전달하세요. `--verify`는 장면마다 편집과 실행 화면을 그린 후 자동으로 종료합니다. [DuxelFrameCapture](https://github.com/dimohy/Duxel/blob/main/src/Duxel.App/DuxelFrameCapture.cs)가 앱의 Vulkan 프레임에서 RGBA 픽셀을 읽어 PNG로 저장합니다. 바탕 화면이나 다른 앱은 캡처하지 않습니다.

### 렌더링과 WebP 패키지 검사하기

PowerShell 7.4 이상에서 새 출력 폴더를 지정하세요. [검사 스크립트](../tests/Test-Rendering.ps1)는 솔루션을 Release로 빌드하고 glTF가 참조하는 외부 WebP 파일과 GLB에 들어 있는 WebP 이미지의 투명도를 검사합니다. 패키지의 코덱 DLL과 라이선스도 대조합니다. 글꼴이 있으면 CPU로 영상 렌더링을 검사합니다.

```powershell
./tests/Test-Rendering.ps1 -OutputDirectory ./artifacts/render-check
```

Windows에 맑은 고딕이 설치돼 있으면 해당 글꼴을 씁니다. 다른 환경에서는 `-Font`로 글꼴 파일을 지정하세요. Blender 실행 파일과 Open Image Denoise 라이브러리는 각각 `-Blender`와 `-Oidn`으로 지정합니다. 환경 변수 `DUXEL_BLENDER`와 `DUXEL_OIDN`도 사용할 수 있습니다. Blender는 PATH에서도 찾습니다. GPU 검사를 생략하려면 `-SkipGpu`를 쓰세요.

`results.json`에는 항목별로 통과(`passed`), 실패(`failed`), 건너뜀(`skipped`)을 기록합니다. 선택 도구가 없으면 해당 검사를 건너뛰고, 직접 지정한 경로가 잘못됐으면 실패로 기록합니다. `-RequireAll`을 쓰면 건너뛴 항목이 있어도 명령이 오류로 끝납니다.

이미 빌드한 Release 파일을 사용하려면 `-NoBuild`를 지정하세요. 빌드할 때 `--artifacts-path`를 지정했다면 `-ArtifactsPath`에 같은 경로를 넣으세요. 패키지만 검사할 때는 `./tests/Test-StudioMcp.ps1 -Output ./artifacts/package-check -PackagesOnly`를 실행하세요.
