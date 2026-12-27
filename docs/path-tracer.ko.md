# 유리와 금속, 부드러운 빛이 있는 영상 만들기

[English](path-tracer.md) · [영상 만들기](film.ko.md) · [그래픽 카드에서 C# 반복문 실행하기](gpu-loops.ko.md)

`PathTracer`는 빛이 실제로 움직이는 길을 따라가며 장면을 그립니다. 그림자는 부드럽게 번지고, 유리는 빛을 꺾고, 금속은 주변을 비추고, 한 물체의 색이 옆 물체에 묻어납니다. 형태와 재질, 조명, 카메라를 모두 C#으로 적습니다. 계산은 그래픽 카드가 하며 다른 3D 프로그램은 필요 없습니다.

경로 추적은 `Duxel.Game.PathTracing`이라는 별도 패키지입니다. `Duxel.Game`만 참조하는 게임에는 들어가지 않습니다. 아직 NuGet에 올리지 않았으니, 예제처럼 이 저장소의 프로젝트를 참조하세요.

![나무 탁자 위의 파란 꽃병, 유리공, 금색 공, 광택 있는 빨간 상자와 작은 전구](images/still-life.png)

이 그림은 [StillLife.cs](../samples/fba/StillLife.cs)로 만들었습니다. 저장소 루트에서 실행하면 현재 폴더에 `still-life.png`가 생깁니다. 파일 이름 뒤에 숫자를 적으면 픽셀마다 쓸 표본의 최대 개수가 됩니다.

```sh
dotnet run --file samples/fba/StillLife.cs
```

경로 추적은 잡티가 있는 표본을 여러 번 그려 평균을 냅니다. 잡티를 절반으로 줄이려면 표본이 네 배 필요합니다. `MeshBatch` 같은 게임용 렌더러는 1초에 수백 장을 그리지만 `PathTracer`는 한 장에 몇 초가 걸립니다. 영상과 정지 그림에 쓰세요.

## 장면 만들기

```csharp
using var tracer = new PathTracer(1280, 720)
{
    Camera = PathCamera.Lens(eye: new(0, 2, 6), target: new(0, .7f, 0), millimeters: 50, fStop: 2.8f),
    Lights = [new(Position: new(-3, 4, 3), Target: new(0, 0, 0), Width: 2, Height: 2, Color: Vector3.One, Watts: 500)],
    Sky = PathTracer.Gradient(new(.1f, .1f, .1f), new(.3f, .4f, .6f))
};
tracer.Begin();
tracer.Add(MeshBuilder.Cube(), Matrix4x4.CreateScale(20, .1f, 20), new(new(.6f, .55f, .5f), Roughness: .6f));
tracer.Add(MeshBuilder.Torus(), Matrix4x4.CreateTranslation(0, .8f, 0), new(new(1, .72f, .32f), Roughness: .2f, Metallic: 1));
tracer.End();
tracer.Render(256);
var light = new Vector3[1280 * 720];
tracer.CopyTo(light);
```

- 색은 선형 빛의 값입니다. 화면색은 `UiSrgb.ToLinear`로 바꿔 넣으세요.
- `Render`를 다시 부르면 같은 그림에 표본이 더 쌓입니다. 다음 그림을 그리기 전에는 `Restart`를 부르세요.
- `Render(1024, .02f)`는 이미 깨끗한 픽셀을 먼저 끝냅니다. 두 번째 숫자는 남겨도 되는 잡티의 양입니다.
- 조명은 한쪽으로 빛을 내는 평평한 판입니다. `IsRound`를 켜면 타원이 됩니다. 반사에는 조명이 보이지만 카메라에는 보이지 않습니다. `Emission`을 준 물체도 빛을 내며 주변을 밝힙니다. 다만 작은 물체로 밝히면 조명보다 잡티가 많습니다.
- `Lens`는 실제 카메라처럼 동작합니다. `fStop`이 작을수록 초점이 맞지 않은 곳이 흐려집니다. 장면의 단위 1이 1미터가 아니면 `meter`를 지정하세요.
- `body` 번호가 같은 메시는 재질이 여러 개인 한 물체로 다룹니다.

## 재질 고르기

| 표면 | `PathMaterial` |
| --- | --- |
| 석고 | `new(color, .9f) { Specular = 0 }` |
| 플라스틱 | `new(color, .4f)` |
| 광낸 금 | `new(new(1, .72f, .32f), .1f, Metallic: 1)` |
| 자동차 도장 | `new(color, .5f) { Coat = 1 }` |
| 맑은 유리 | `new(Vector3.One, 0) { Transmission = 1 }` |
| 뿌연 유리 | `new(Vector3.One, .4f) { Transmission = 1 }` |
| 전등갓 | `new(color) { Emission = new(4, 2, .8f) }` |

유리는 빛이 들어가고 나올 수 있도록 닫힌 메시로 만드세요. 유리판에는 앞뒤 면과 옆면이 모두 있어야 합니다. `Edge`를 지정하면 날카로운 모서리를 그 반지름만큼 둥글린 것처럼 칠합니다. 실제 물건의 모서리는 완전히 날카롭지 않아서, 가는 하이라이트가 있으면 금속과 플라스틱이 진짜처럼 보입니다. 모서리 근처에서는 광선을 더 씁니다.

### 자리마다 다른 재질

`Surface`는 빛이 닿은 자리를 받아 그곳의 재질을 돌려주는 C# 함수입니다. 그래픽 카드에서 실행되므로 [반복문 규칙](gpu-loops.ko.md#반복문-안에서-할-수-있는-일)을 따릅니다. 재질은 `Kind`로 구별합니다.

```csharp
tracer.Surface = (point, material) =>
{
    if (material.Kind == 1)
    {
        // 결이 있는 금속: 무늬를 한 축으로 늘입니다.
        float grain = SurfaceNoise.Layers(point.Local * new Vector3(4, 4, 90));
        material.Roughness = .15f + .3f * grain;
    }
    else if (material.Kind == 2)
        // 요철: 9는 무늬의 촘촘함, .02는 높이입니다.
        material.Bump = SurfaceNoise.Rise(point.Local * 9) * 9 * .02f;
    return material;
};
```

`SurfaceNoise.Layers`는 0부터 1 사이의 값을 주고, `Rise`는 그 값이 얼마나 가파르게 변하는지 알려 줍니다. 물체를 따라 움직이는 무늬에는 `point.Local`을, 제자리에 머무는 무늬에는 `point.Position`을 쓰세요. `point.UV`와 `point.Color`는 메시에 들어 있는 값입니다.

## 영상 장면으로 쓰기

`FilmPathTracer`는 계산한 빛을 영상 프레임으로 바꿉니다. `Draw`를 프로젝트에 장면의 렌더러로 넘기세요.

```csharp
var picture = new FilmPathTracer(1080, 1920, (tracer, seconds) =>
{
    tracer.Begin();
    tracer.Add(mesh, Matrix4x4.CreateRotationY((float)seconds), material);
    tracer.End();
})
{
    Samples = 256, Shutter = .5f, Denoise = true, View = light => FilmView.AgX(light, 1.2f)
};
picture.Tracer.Lights = lamps;
var film = project.Create(document, (scene, format) => picture.Draw);
```

- `Shutter`는 한 프레임에서 셔터가 열려 있는 비율입니다. 실제 영화처럼 움직이는 물체가 번집니다. 프레임마다 그 시각 전후의 순간을 `Moments`개 섞으며, 이때는 모든 픽셀에 같은 수의 표본을 씁니다.
- `FilmView.AgX`는 Blender의 AgX 화면과 같은 방식으로 빛을 화면색으로 바꿉니다. 두 번째 인수는 대비이고, 1.2가 “Medium High Contrast”에 해당합니다. `FilmView.Srgb`는 너무 밝은 빛을 잘라 냅니다.
- `Denoise`를 켜면 [Open Image Denoise](https://www.openimagedenoise.org/) 2로 남은 잡티를 지웁니다. 이 라이브러리는 패키지에 들어 있지 않습니다. `DUXEL_OIDN`에 `OpenImageDenoise.dll` 같은 라이브러리 파일의 전체 경로를 지정하고, 나머지 파일은 같은 폴더에 두세요. 가능하면 그래픽 카드를 씁니다. `Duxel.Game.Content`의 `FilmDenoiser`만 따로 쓸 수도 있습니다.

그래픽 카드에 따라 값의 끝자리가 다를 수 있으니 한 영상의 프레임은 모두 같은 컴퓨터에서 그리세요.

## 잡티와 시간 줄이기

- 장면을 배치할 때는 표본 16~64개로 확인하세요. 완성 프레임은 잡티 제거를 함께 쓰면 보통 128~512개로 충분합니다.
- 유리를 지나거나 거울에 비친 빛이 모이는 밝은 자리는 잡티가 늦게 사라집니다. 필요 없으면 `Caustics`를 끄세요. 그러면 유리 그림자가 진하게 집니다.
- `Limit`은 튕긴 빛의 표본 하나가 낼 수 있는 밝기를 제한합니다. 홀로 튀는 밝은 점을 막지만 빛이 조금 줄어듭니다. 0이면 제한이 없습니다.
- 빛이 표면에서 표면으로 옮겨 가는 횟수는 `Bounces`와 종류별 한도로 정합니다. 유리가 여러 겹이면 늘리세요.
- 빛나는 물체보다 같은 크기의 조명이 잡티가 적고, 작은 조명보다 큰 조명의 그림자가 부드럽습니다.
- `Gpu.Report`에서 [반복문이 실행된 곳](gpu-loops.ko.md#어디에서-실행되는지-확인하기)과 걸린 시간을 볼 수 있습니다. 첫 그림에는 셰이더를 준비하는 시간이 더해집니다. 알맞은 그래픽 카드가 없으면 CPU가 같은 그림을 훨씬 느리게 그립니다.

같은 메시는 한 번만 저장하지만, 복사본마다 광선이 살펴볼 삼각형이 늘어납니다. 안개, 피부처럼 속이 비치는 재질, 여러 겹의 투명한 막은 아직 지원하지 않습니다.
