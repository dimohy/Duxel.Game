# C#에서 Duxel.Game 사용하기

[English](runtime.md) · [패키지 선택](../README.ko.md#패키지-선택) · [게임 스튜디오](studio.ko.md)

## 첫 게임 실행하기

.NET 11을 설치한 뒤 저장소 루트에서 `dotnet run --file samples/fba/LightTrail.cs`를 실행합니다. 방향키나 WASD로 불빛 다섯 개를 모으세요. **R**로 다시 시작할 수 있습니다. [LightTrail.cs](../samples/fba/LightTrail.cs) 파일 하나에서 게임 규칙과 카메라, 데스크톱 앱을 시작하는 코드를 함께 살펴볼 수 있습니다.

프로젝트에서 사용하려면 `Duxel.Game`과 운영체제에 맞는 호스트를 참조하세요. `Duxel.Windows.App`과 `Duxel.Linux.App`을 함께 참조할 수도 있습니다. 게임 패키지는 0.7.4, 호스트 패키지는 0.7.11을 사용하세요. 장면 파일과 glTF 모델을 불러올 때는 `Duxel.Game.Content`가 필요합니다. [Moonlake와 윈드포스트](../src/Duxel.Scenes)를 넣으려면 `Duxel.Scenes`를 추가하세요. Duxel 갤러리는 게임 런타임과 장면 라이브러리를 직접 참조합니다. 게임을 쓰지 않는 Duxel 앱은 게임 패키지를 설치할 필요가 없습니다.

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
#:package Duxel.Game.Content@0.7.4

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
