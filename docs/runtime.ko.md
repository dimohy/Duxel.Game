# C#에서 Duxel.Game 사용하기

[English](runtime.md) · [패키지 선택](../README.ko.md#패키지-선택) · [게임 스튜디오](studio.ko.md)

## 첫 게임 실행하기

.NET 11을 설치한 뒤 저장소 루트에서 `dotnet run --file samples/fba/LightTrail.cs`를 실행합니다. 방향키나 WASD로 불빛 다섯 개를 모으세요. **R**로 다시 시작할 수 있습니다. [LightTrail.cs](../samples/fba/LightTrail.cs) 파일 하나에서 게임 규칙과 카메라, 데스크톱 앱을 시작하는 코드를 함께 살펴볼 수 있습니다.

프로젝트에서 사용하려면 `Duxel.Game`과 운영체제에 맞는 호스트를 참조하세요. `Duxel.Windows.App`과 `Duxel.Linux.App`을 함께 참조할 수도 있습니다. 모두 0.4.782 버전을 사용하세요. 장면 파일과 glTF 모델을 불러올 때는 `Duxel.Game.Content`가 필요합니다. [Moonlake와 윈드포스트](../src/Duxel.Scenes)를 넣으려면 `Duxel.Scenes`를 추가하세요. Duxel 갤러리는 게임 런타임과 장면 라이브러리를 직접 참조합니다. 게임을 쓰지 않는 Duxel 앱은 게임 패키지를 설치할 필요가 없습니다.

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
#:package Duxel.Game.Content@0.4.782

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

## 그래픽과 소리

| 구성 요소 | 사용 방법 |
| --- | --- |
| `SpriteBatch`, `TextureStore`, `TileMap` | 이미지를 보관하고 화면에 보이는 타일과 스프라이트를 그립니다. 물체를 옮길 때 충돌을 검사할 수 있습니다. 텍스처를 만들거나 해제할 때는 화면을 그리는 단계에서 처리하세요. |
| `PhysicsWorld2D` | 원과 회전한 상자의 충돌을 일정한 간격으로 계산합니다. 센서로 물체의 진입을 감지할 수 있습니다. [Starfall Circuit](../tools/Duxel.GameStudio.Shared/Games/MarbleGame.cs)을 참고하세요. |
| `Camera3D`, `MeshBatch` | 위쪽이 +Y인 오른손 좌표계를 사용합니다. 프레임마다 같은 메시를 재사용하고 모양과 재질이 같은 물체를 묶어 그리세요. 투영과 광선으로 화면 위치와 3D 물체를 연결할 수 있습니다. |
| `GltfModel` | `.gltf`와 `.glb`에서 삼각형 메시를 읽습니다. 움직이는 물체마다 `CreatePose()`를 호출하세요. 스킨당 관절은 최대 256개이며 한 정점에 관절 4개까지 영향을 줄 수 있습니다. [OPAQUE 또는 MASK 재질](https://registry.khronos.org/glTF/specs/2.0/glTF-2.0.html#alpha-coverage)을 사용하세요. BLEND 재질과 모프 타깃은 지원하지 않습니다. 그림자는 평면에 투영합니다. |
| `SoundClip`, `AudioMixer`, `GameAudioDevice` | 8·16·24·32비트 PCM 또는 32비트 실수 형식의 모노·스테레오 WAV를 섞어 재생합니다. Windows에서는 WaveOut, Linux에서는 PulseAudio를 사용합니다. 사용이 끝나면 장치를 해제하세요. |

## 검증 방법

저장소 루트에서 다음 명령을 실행합니다. 첫 테스트에서는 게임 규칙, 장면 저장과 복원, 입력 재생과 편집기 동작을 검사합니다. 두 번째 테스트는 실제 창을 열어 렌더링한 픽셀을 확인하고 출력 장치에 무음 신호를 보냅니다. Vulkan을 지원하는 데스크톱 환경과 오디오 출력 장치가 필요합니다. Linux에서는 X11 또는 Xwayland와 `libpulse-simple.so.0`을 준비하세요.

```sh
dotnet build Duxel.Game.slnx -c Release -warnaserror
dotnet run --project tests/Duxel.Game.Tests -c Release
dotnet run --project tests/Duxel.Game.Tests -c Release -- --graphics --audio
dotnet run --project tools/Duxel.GameStudio -c Release -- --verify artifacts/check
dotnet run --project tools/Duxel.GameStudio -c Release -- --benchmark 1800 --scene City
dotnet run --project tools/Duxel.GameStudio -c Release -- --benchmark 1800 --scene Windpost
```

`--verify`에는 새 폴더나 빈 폴더를 지정하세요. YAML 파일 5개, 템플릿마다 편집·실행 화면을 한 장씩 담은 PNG 파일 10개, `result.txt`가 생깁니다. 검사 결과와 화면을 함께 살펴보세요. 성능 검사는 처음 60프레임을 제외하고 120~10,000프레임을 측정합니다. City는 실행한 창에 키 입력도 보냅니다. 시간은 화면 표시를 요청하는 시점까지 측정하므로 모니터에 나타날 때까지 걸리는 시간은 포함하지 않습니다. 드라이버와 창 크기, 렌더링 설정, 실행 조건을 맞춰 비교하세요.
