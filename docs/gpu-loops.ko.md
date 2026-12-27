# C# 반복문을 그래픽 카드에서 실행하기

[English](gpu-loops.md) · [영상 만들기](film.ko.md) · [C# 개발 안내](runtime.ko.md)

영상의 모든 픽셀을 C#으로 계산하면 CPU 코어가 쉴 틈이 없습니다. 0.7.2부터는 이런 반복문을 `Duxel.Game`의 `Gpu.For`에 넘겨 그래픽 카드에서 실행할 수 있습니다. 반복할 내용은 평소처럼 C#으로 씁니다. 셰이더를 따로 만들 필요가 없고, 그래픽 드라이버 외에 설치할 것도 없습니다. 쓸 수 있는 그래픽 카드가 없으면 같은 코드가 CPU에서 실행됩니다.

Core Ultra 9 275HX를 쓰는 노트북에서 [호수 영상](../samples/Duxel.Film/LakeScene.Weather.cs)을 1920 × 1080으로 한 장 그릴 때 걸린 시간입니다.

| | 한 장을 그리는 시간 | 한 장에 쓴 CPU 시간 |
| --- | --- | --- |
| CPU | 249ms | 981ms |
| 내장 그래픽(Intel) | 32ms | 12ms |
| NVIDIA RTX 5070 Ti Laptop | 13ms | 12ms |

그래픽 카드와 CPU로 여덟 장씩 그려 색상값 6,600만 개를 비교했습니다. NVIDIA에서는 114개, Intel에서는 119개가 달랐고 차이는 모두 255단계 중 1단계였습니다.

## 바로 실행해 보기

[LanternLake.cs](../samples/fba/LanternLake.cs)는 등불이 뜬 밤 호수의 모든 픽셀을 C# 반복문 하나로 계산합니다. 저장소 루트에서 실행한 다음 **스페이스바**를 눌러 그래픽 카드와 CPU를 번갈아 써 보세요. 그림 한 장을 그리는 시간과 CPU 사용률이 창에 표시됩니다.

```sh
dotnet run --file samples/fba/LanternLake.cs
```

![등불이 뜬 밤 호수. 왼쪽 위에 그래픽 카드 이름과 그림 한 장을 그리는 시간, CPU 사용률이 보입니다](images/lantern-lake.png)

직접 만들어 보려면 저장소 루트에 아래 코드를 `Glow.cs`로 저장하고 `dotnet run --file Glow.cs`를 실행하세요. 등불 세 개를 `glow.png`에 그리고, 그래픽 카드의 이름과 반복문의 실행 시간을 출력합니다.

```csharp
#:property TargetFramework=net11.0
#:property PublishAot=false
#:project src/Duxel.Game/Duxel.Game.csproj

using System.Numerics;
using System.Runtime.InteropServices;
using Duxel.App;
using Duxel.Core;
using Duxel.Game;

const int width = 1280, height = 720;
Vector2[] lamps = [new(-.4f, .1f), new(.1f, -.2f), new(.5f, .2f)];
using var picture = new GpuArray<UiColor>(width * height);
Gpu.For(width, height, (x, y) =>
{
    var p = new Vector2(x - width * .5f, y - height * .5f) / height;
    var light = new Vector3(.02f, .03f, .08f);
    foreach (var lamp in lamps)
        light += new Vector3(1, .7f, .4f) * MathF.Exp(-14 * Vector2.Distance(p, lamp));
    picture[y * width + x] = UiOffscreenSurface.Pack(new(light, 1));
});

File.Delete("glow.png");
DuxelFrameCapture.SavePng("glow.png", new(width, height, MemoryMarshal.AsBytes(picture.Values).ToArray()));
Console.WriteLine(Gpu.Adapter);
foreach (var loop in Gpu.Report)
    Console.WriteLine($"{loop.Name}: {loop.Reason ?? $"{loop.Milliseconds / loop.Runs:F2} ms"}");
```

`Gpu.For`는 그래픽 카드가 일을 마치기 전에 돌아옵니다. `picture`를 읽을 때 결과가 나올 때까지 기다립니다. 처음 실행할 때는 셰이더도 만듭니다. 작은 반복문은 1초도 걸리지 않지만 아주 큰 반복문은 몇 초가 걸립니다. 만든 셰이더는 대개 그래픽 드라이버가 보관하므로 다음에 프로그램을 시작할 때는 훨씬 빨리 준비됩니다. 시간은 두 번째 실행부터 재세요.

## 기존 반복문 옮기기

배열은 한 번만 만들고 프레임마다 다시 쓰세요.

| 기존 스크립트 | `Gpu`를 쓸 때 |
| --- | --- |
| 그림을 담는 `new Vector3[width * height]` | `new GpuArray<Vector3>(width * height)` |
| `Parallel.For(0, height, y => { for (int x = 0; x < width; x++) … })` | `Gpu.For(width, height, (x, y) => …)` |
| 픽셀을 건너뛰는 `continue` | `return` |
| 한 줄에 한 번씩 계산하던 값 | 반복문 안이나 지역 함수에서 계산 |
| 별이나 불티처럼 같은 픽셀에 빛을 더하는 코드 | `Gpu.For(stars.Length, i => …)` 안에서 `Gpu.Add(light, pixel, color)` |
| 여러 면 중 가장 가까운 면 찾기 | `Gpu.Min(depth, pixel, distance)`. 가장 큰 값은 `Gpu.Max` |
| `Array.Copy`와 `Array.Clear` | `source.CopyTo(target)`과 `array.Clear()` |
| `Vector128` 같은 CPU 전용 명령 | 그대로 두고 `if (Gpu.IsRunning)` 뒤에 일반 코드로 한 벌 더 작성 |

구름과 물결, 반사가 있는 장면 전체를 옮긴 예는 [LakeScene.Weather.cs](../samples/Duxel.Film/LakeScene.Weather.cs)에서 볼 수 있습니다.

## 반복문 안에서 할 수 있는 일

- 숫자와 벡터, 행렬, `Math`와 `MathF`로 계산합니다. 열거형과 튜플, 구조체, 레코드, 직접 만든 메서드와 람다도 쓸 수 있습니다.
- 바깥 변수와 객체의 필드, 일반 배열을 읽을 수 있습니다. 결과는 `GpuArray`에 씁니다.
- 실행 순서는 정해져 있지 않습니다. 호출마다 자기 자리에만 쓰고, 여러 호출이 한 자리에 모일 때는 `Gpu.Add`, `Gpu.Min`, `Gpu.Max`를 쓰세요. 옆 픽셀의 결과가 필요한 계산은 다음 반복문으로 나누세요. 앞선 반복문이 쓴 값은 다음 반복문에서 모두 볼 수 있습니다.
- 배열 만들기, 문자열 만들기, `try`와 `checked`, 자기 자신을 다시 부르기, 바깥 변수 바꾸기는 할 수 없습니다. `Math.Sin`처럼 `double`로 계산하는 함수도 쓸 수 없습니다. 이런 반복문은 CPU에서 실행되고 보고서에 이유가 남습니다.
- 배열 범위를 벗어나거나 `null`인 객체를 읽거나 0으로 나누면 CPU에서처럼 예외가 발생합니다. 예외는 결과를 읽거나 `Gpu.Finish`를 부를 때 반복문마다 한 번씩 나옵니다. 그 반복문의 결과와, 그 결과를 읽은 다른 반복문의 결과는 쓰지 마세요. 나머지 요소는 끝까지 계산되고, 잘못된 위치에 쓴 값이 배열의 마지막 자리에 들어가기도 합니다.

## 어디에서 실행되는지 확인하기

`Gpu.Report`에 모든 반복문의 실행 시간이 나옵니다. CPU에서 실행한 반복문에는 이유가 나옵니다. 쓸 수 있는 그래픽 카드가 없으면 목록이 비어 있고, 그 이유는 `Gpu.Adapter`에 나옵니다. 환경 변수 `DUXEL_GPU`를 `on`으로 지정하면 CPU로 넘어가지 않고 이유를 알리며 멈춥니다. `off`로 지정하면 항상 CPU를 씁니다. 코드에서는 `Gpu.Mode`로 바꿀 수 있습니다.

완성한 장면을 옮겼다면 바꾸기 전과 결과를 비교하세요. 아래 명령은 호수를 그래픽 카드와 CPU로 그려 `adapter.png`와 `cpu.png`에 저장하고, 걸린 시간과 가장 큰 색 차이를 출력합니다.

```powershell
$compare = Join-Path $PWD "artifacts/lake-$([guid]::NewGuid().ToString('N'))"
dotnet run --project samples/Duxel.Film -c Release -- loop-compare $compare Moonlight
```

`Sin`, `Exp`, `Pow`의 마지막 자릿수는 그래픽 카드마다 조금씩 다릅니다. 1.2e-38보다 0에 가까운 수는 0으로 계산하기도 합니다. 한 영상의 프레임은 모두 같은 컴퓨터에서 그리세요.

그래픽 메모리가 부족하면 그 반복문은 CPU에서 실행하고, 10초가 지나면 그래픽 카드에서 다시 시도합니다. 드라이버를 업데이트할 때처럼 Windows가 그래픽 드라이버를 다시 시작하면 다음 반복문이나 결과를 읽는 곳에서 예외가 발생합니다. 이때 그래픽 카드에만 있던 값은 사라집니다. 그런 배열은 `IsLost`가 `true`이고, 새로 채우기 전에 읽으면 예외가 발생합니다. `Clear`로 비우거나 새 값을 복사하세요. 배열을 읽지 않고 쓰기만 하는 반복문으로 다시 채워도 됩니다. 그 반복문이 쓰지 않은 자리는 0입니다. 같은 일이 한 번 더 생기면 프로그램이 끝날 때까지 CPU에서 실행합니다.

## 값을 그래픽 카드에 두기

- `GpuArray`의 값은 반복문이 이어지는 동안 그래픽 카드에 남아 있습니다. CPU에서는 마지막에 한 번만 읽으세요. `CopyTo`에 `Span`을 넘기면 사본을 따로 남기지 않고 값을 가져옵니다.
- 일반 배열은 반복문이 읽을 때마다 마지막으로 보낸 내용과 비교합니다. 4MB를 비교하는 데 약 0.4ms가 걸립니다. 바뀌지 않는 큰 표는 `GpuArray`에 담으세요.
- CPU로 그린 그림처럼 배열 전체를 새 값으로 바꿀 때는 `CopyFrom`을 쓰세요.
- `Values`와 `Span`은 반복문을 실행할 때마다 다시 받으세요. 전에 받아 둔 `Span`을 고치면 다음 반복문에 반영되지 않습니다.
- 배열 하나에 2GB까지 담을 수 있습니다.

## 광선 쏘기

`MeshRayScene`은 광선이 메시의 어디에 닿는지 찾습니다. 그림자나 반사, 한 번 튕긴 빛을 계산할 때 쓰세요. 반복문에서도 CPU와 같은 두 메서드를 부릅니다. `Intersect`는 가장 가까운 면을 찾고, `Occluded`는 중간에 가리는 것이 있는지 알려 줍니다.

```csharp
var scene = new MeshRayScene();
scene.Begin();
scene.Add(0, MeshBuilder.Cube(), Matrix4x4.CreateScale(12, .1f, 12));
scene.Add(1, MeshBuilder.Torus(), Matrix4x4.CreateRotationX(1) * Matrix4x4.CreateTranslation(0, 1.2f, 0));
scene.End();
var camera = Camera3D.Perspective(new(0, 0, width, height), new(0, 3, 5), new(0, .7f, 0));
var sun = Vector3.Normalize(new(1, 2, 1));
Gpu.For(width, height, (x, y) =>
{
    var ray = camera.Ray(new(x + .5f, y + .5f));
    var light = new Vector3(.5f, .7f, .9f);
    if (scene.Intersect(ray, 0, 100, out var hit))
    {
        light = new Vector3(.2f);
        if (!scene.Occluded(new(ray.At(hit.Distance), sun), .001f, 100))
            light += new Vector3(.8f, .7f, .6f) * MathF.Max(0, Vector3.Dot(hit.Normal, sun));
    }
    picture[y * width + x] = UiOffscreenSurface.Pack(new(light, 1));
});
```

- 메시가 움직이면 `Begin`, `Add`, `End`를 다시 부르세요. 다음 반복문이 새 삼각형을 한 번만 보냅니다.
- 나뭇잎 텍스처의 투명한 부분처럼 광선을 통과시킬 곳이 있으면 마지막 인수로 함수를 넘기세요.
- 광선 추적 하드웨어가 있는 그래픽 카드는 그 하드웨어로 찾습니다. 없는 그래픽 카드에서는 셰이더가 CPU와 같은 방법으로 찾습니다. 하드웨어보다는 느리지만 CPU보다는 빠릅니다.
- Intel 드라이버는 프로그램에서 광선을 처음 쓸 때 준비하는 시간이 깁니다. 위 노트북에서는 길게는 15초가 걸렸습니다. 짧게 시험할 때는 `DUXEL_GPU`를 `off`로 지정하세요.
- 재질과 조명이 있는 그림 전체를 그리려면 [경로 추적](path-tracer.ko.md)을 쓰세요.

## 종이 그림자

[FilmRelief](../src/Duxel.Game/Film/FilmRelief.cs)는 Duxel의 `UiRelief`와 똑같은 그림자를 그래픽 카드에서 그립니다. 픽셀 하나까지 같습니다. `FilmCanvas.Cutout`으로 종이를 겹쳐 그리는 스크립트에서 클래스 이름을 바꾸고, `parallel` 인수를 넘겼다면 빼세요. 이어지는 단계도 반복문이라면 색과 깊이 배열을 바로 넘기세요. CPU로 가져왔다가 다시 보내지 않아도 됩니다.

## 필요한 환경

- 셰이더에서 버퍼 주소와 8, 16, 64비트 정수를 지원하는 Vulkan 1.2 드라이버가 필요합니다. 외장 그래픽 카드가 있으면 먼저 쓰고, 없으면 내장 그래픽을 씁니다. 선택한 장치의 이름은 `Gpu.Adapter`에서 확인하세요.
- .NET 런타임에서만 그래픽 카드를 씁니다. 런타임에 남아 있는 명령으로 셰이더를 만들기 때문입니다. NativeAOT로 빌드한 프로그램과 웹 플레이어는 반복문을 CPU에서 실행합니다.
- 내장 Intel 그래픽처럼 `double`을 지원하지 않는 장치에서는 `float`로 계산합니다. `double` 배열을 읽거나 쓰는 반복문과 `double` 값을 비교해야만 끝나는 반복문은 CPU에서 실행합니다.
