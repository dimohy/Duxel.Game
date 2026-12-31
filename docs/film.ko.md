# Duxel.Game으로 영상 만들기

[English](film.md) · [Studio와 MCP](agent-games.ko.md) · [영상 예제](../samples/Duxel.Film)

Studio 0.7.4에는 걸음을 편집할 수 있는 10초짜리 영상과 Blender 인물 모델, 반복 재생할 수 있는 풍경 세 편이 들어 있습니다. MCP로 편집하려면 `Duxel.GameStudio` 0.7.4를 설치하세요. 아래 예제는 저장소에 포함된 자료를 사용합니다.

## 소스 빌드 준비하기

`global.json`에 맞는 .NET 11 SDK를 준비하고 Duxel.Game 루트에서 PowerShell을 여세요. 패키지 원본에 Duxel 0.7.11이 없으면 `$duxel`에 기존 Duxel 0.7.11 소스 폴더를 지정하고 로컬 패키지를 한 번 만드세요. 아래 명령은 같은 PowerShell 창에서 이어서 실행합니다. 버전이 같은 여러 빌드를 비교할 때는 빌드마다 빈 패키지 캐시를 사용하세요.

```powershell
$duxel = (Resolve-Path ../Duxel).Path
$feed = Join-Path $PWD 'artifacts/film-feed'
dotnet build "$duxel/Duxel.slnx" -c Release
if ($LASTEXITCODE) { throw 'Duxel build failed' }
foreach ($id in 'Duxel.App','Duxel.Windows.App','Duxel.Linux.App','Duxel.Browser.App') {
    dotnet pack "$duxel/src/$id/$id.csproj" -c Release --no-build -o $feed
    if ($LASTEXITCODE) { throw "$id pack failed" }
}
$env:RestoreAdditionalProjectSources = $feed
```

## 한 장 먼저 그리기

```powershell
$out = Join-Path $PWD "artifacts/film-$([guid]::NewGuid().ToString('N'))"
dotnet run --project samples/Duxel.Film -c Release -- preview "$out/still" 86
```

`$out` 아래의 `still/frame.png`를 여세요. 예제는 1080 × 1920 화면에 초당 24장씩 총 240장을 그립니다. 위 명령은 그중 86번 프레임을 저장하고 RGBA 픽셀의 SHA-256 해시를 출력합니다. 한글 자막에는 Windows에서 맑은 고딕을, Linux에서 `/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc`를 사용합니다. 다른 글꼴을 쓰려면 사용 권한이 있는 글꼴 파일을 `Assets`에 넣고 [film.json](../samples/Duxel.Film/Assets/film.json)의 `font`에 상대 경로를 지정하세요.

Windows에서 Media Foundation을 사용할 수 있으면 짧은 구간과 전체 영상을 저장하고 소리도 바꿀 수 있습니다. FFmpeg를 따로 설치할 필요는 없습니다. 결과물마다 새 폴더나 빈 폴더를 지정하세요. 같은 자료와 글꼴을 쓰면 미리보기와 구간 영상의 대표 화면에서 픽셀 해시가 일치합니다.

```powershell
dotnet run --project samples/Duxel.Film -c Release -- range "$out/test" 74 22 86
dotnet run --project samples/Duxel.Film -c Release -- movie "$out/full" 86
dotnet run --project samples/Duxel.Film -c Release -- remix "$out/remixed" "$out/full/movie.mp4"
```

- `range`는 74번부터 95번까지 그립니다. `frame.png`에는 전체 영상 기준으로 86번 화면을 저장하고 `movie.srt`에는 구간의 시작에 맞춰 자막 시간을 기록합니다. `movie`는 전체 `movie.mp4`와 대표 화면을 저장하고 자막이 있으면 SRT도 만듭니다.
- `remix`는 현재 소리 설정을 사용합니다. 실행 전에 JSON의 `foley` 값을 낮추면 차이를 들을 수 있습니다. 영상 데이터와 표시 시각, 기존 SRT는 그대로 복사합니다. 원본 폴더를 유지하고 전체 영상의 크기, 초당 프레임 수와 길이를 맞추세요.
- 자료를 복사해 실험하려면 프레임 번호나 대표 화면 번호, 원본 MP4 경로 다음에 복사한 폴더의 절대 경로를 지정하세요. 폴더 안의 상대 경로는 유지합니다.

## 애니메이션이 있는 GLB 압축하기

소스에서 빌드하면 `mesh-pack` 명령을 쓸 수 있습니다. Duxel.Game 루트에서 위에서 만든 출력 폴더를 사용하고 새 파일 이름을 지정하세요.

```powershell
dotnet run --project samples/Duxel.Film -c Release -- mesh-pack samples/Duxel.Film/Assets/Wayfarer.glb "$out/Wayfarer-small.glb"
```

명령을 실행하면 기본 자세 한 번과 애니메이션 클립마다 61개 시점에서 압축 전후의 모양, 노드 변환과 스키닝 행렬을 비교합니다. 검사에 통과하고 전체 파일 용량이 줄어들 때만 새 파일을 만듭니다. 원본과 기존 출력 파일은 그대로 둡니다.

`GltfMeshCompression.PackGlb`는 필요한 데이터를 한 파일에 담은 GLB를 압축합니다. [GltfModel.Read](../src/Duxel.Game.Content/GltfModel.cs)가 모델을 불러올 때 압축한 구간을 복원합니다. 파일을 저장하고 전송하는 데 드는 용량이 줄어듭니다. 복원한 메시의 정점 수, 정밀도와 GPU 메모리 사용량은 그대로입니다.

[압축 코드](../src/Duxel.Game.Content/GltfMeshCompression.cs)는 [EXT_meshopt_compression](https://github.com/KhronosGroup/glTF/blob/main/extensions/2.0/Vendor/EXT_meshopt_compression/README.md) 중 필터가 `NONE`인 `ATTRIBUTES` 버전 0과 `INDICES` 버전 1을 지원합니다. 다른 모드나 필터, 버전이 필요한 구간은 압축하지 않은 채로 두세요. 압축한 파일을 읽으려면 이 확장을 지원하는 프로그램이 필요합니다. 다른 제작 도구에서 쓸 원본 GLB도 보관하세요.

## 장면과 걸음 조정하기

[시간표](../samples/Duxel.Film/Assets/film.json)에 장면을 배치합니다. [Production.cs](../samples/Duxel.Film/Scenes/Production.cs)는 `IFilmScript.Create`에서 이 문서를 읽고 `FilmProject.Create`를 호출합니다. 장면마다 `model`, PNG 파일을 이어서 보여 주는 `sequence`, 긴 장면을 별도로 보관하는 `plate`, C# 그리기 함수 중 하나를 선택합니다. 각 장면에 다른 이름을 붙이고 시작 시각 순서로 빈틈없이 배치하세요. 프레임 번호는 0부터 세며 `end`는 포함하지 않습니다. 두 장면을 겹치면 앞 장면이 흐려지면서 다음 장면이 나타납니다. 다음 장면에 `watercolor`를 켜면 물감이 번지듯 넘어갑니다. 세 장면을 동시에 겹칠 수는 없습니다.

산길에서는 `scenes[0].parameters`를 수정합니다. 풍경 화면의 가로세로 비율은 9대 16입니다. 걸음 속도 `walk`는 0에서 1.6까지, 바람 `wind`는 −1.5에서 1.5까지 조정합니다. 등불 밝기 `lantern`은 0에서 3까지, 효과음 크기 `foley`는 0에서 1까지 지정하세요. `fox`로 여우를 표시하고 `coat`와 `scarf`에는 `#RRGGBB` 형식으로 색을 지정합니다.

걸음을 살펴보려면 장면의 `name`, `start`, `end`는 유지하고 `parameters`를 아래처럼 바꾸세요. `captions`를 `[]`로 비우고 `oilPaint`를 빼면 자세가 더 잘 보입니다. 이때는 다른 화면 비율도 사용할 수 있습니다.

```json
{ "parameters": {
  "actor": "Wayfarer.glb", "walk": 1, "wind": 1, "lantern": 1,
  "fox": true, "foley": 1, "scarf": "#cc432a", "coat": "#16706e",
  "seed": 405, "studyAngle": 90, "showSkeleton": true
} }
```

`studyAngle`을 0으로 설정하면 뒤에서, 90이면 옆에서, 180이면 앞에서 봅니다. 바닥의 25cm 간격 눈금으로 디딘 발이 밀리는지 확인하세요. 무릎이 옷을 뚫고 나오는지, 골반이 디딘 발 쪽으로 이동하는지도 살펴보세요. 이 화면에서는 여우가 보이지 않습니다.

두 각도에서 동시에 보려면 문서 맨 위에서 `width`를 1440, `height`를 960으로 바꾸고 `"studyAngle": 90` 옆에 `"compareAngle": 0`을 추가하세요. 같은 순간의 옆모습을 왼쪽에, 뒷모습을 오른쪽에 보여 줍니다. 두 각도 모두 −180도에서 180도까지 지정할 수 있습니다. 화면 너비는 짝수로 지정하세요. 풍경으로 돌아가려면 화면 비율을 다시 9대 16으로 맞추고 두 각도를 지운 다음 `showSkeleton`을 끄세요.

같은 10초를 초당 60장으로 그리려면 `frameRate`를 60으로, `frames`와 장면의 `end`를 600으로 지정하세요. `encoding.videoBitrate`는 36000000, `encoding.keyFrameInterval`은 60으로 바꿉니다. 첫 자막의 `start`, `end`, `fadeOutFrames`는 각각 30, 283, 23으로, 둘째 자막은 각각 303, 578, 30으로 맞추세요. `tickRate`는 120으로 유지하고 소리의 시점은 그대로 둡니다. 각 프레임 시각에 맞춰 골격의 자세를 다시 계산합니다. 215번을 미리 보면 초당 24장일 때의 86번과 비교할 수 있습니다.

[Blender 원본](../samples/Duxel.Film/Assets/Wayfarer.blend)에는 Rigify 인체 골격을 바탕으로 만든 뼈 25개와 각 뼈의 느린 걸음 동작이 들어 있습니다. [동작 출처와 사용 조건](../samples/Duxel.Film/Assets/Wayfarer.txt)을 확인하세요. [Walker.cs](../samples/Duxel.Film/Scenes/Walker.cs)는 GLB에서 이 인물의 관절 이름, 기본 의상과 앞으로 이동하는 동작 한 개를 읽습니다. 다른 골격을 쓰는 인물은 `model` 예제로 시작하세요. 얼굴, 머리카락, 손, 겉옷과 등불은 C#에서 그립니다.

## Studio MCP로 만들기

전용 작업 폴더를 준비하세요. Blender를 쓰려면 **MCP 서버의 환경 변수** `DUXEL_BLENDER`에 실행 파일의 절대 경로를 지정하거나 `PATH`에 Blender를 추가하세요. 예제의 GLB만 쓰면 Blender가 없어도 됩니다. `--allow-code`를 켜면 현재 계정의 권한으로 실행하므로 신뢰하는 코드와 자료에만 사용하세요.

```powershell
$workspace = (New-Item -ItemType Directory -Path "$out/workspace").FullName
dotnet run --project tools/Duxel.GameStudio -c Release -- --mcp-config --workspace $workspace --allow-code
```

출력한 서버 설정을 MCP 클라이언트에 넣으세요. `--allow-code`를 빼면 `film_create`를 포함해 작업 폴더를 살펴보고 편집하는 도구 아홉 개를 쓸 수 있습니다. 실행을 허용하면 총 20개를 쓸 수 있습니다. 연결한 서버에서 `game_workspace`와 `game_reference`로 확인하세요.

아래의 `tools/call` 인수를 한 번에 하나씩 보내세요. `R1`에는 `film_create`나 `game_read`가 반환한 `revision`을, `R2`에는 `game_edit`가 반환한 새 `revision`을 넣습니다. `FULL_RUN_ID`에는 **전체 영상을 저장한** `film_render`의 `runId`를 넣으세요. 구간 영상은 `film_replace_audio`의 원본으로 쓸 수 없습니다.

```json
[
  {"name":"film_create","arguments":{"project":"Pass","starter":"lantern"}},
  {"name":"game_read","arguments":{"project":"Pass","paths":["Film/Assets/film.json","Film/Scripts/Production.cs"]}},
  {"name":"film_preview","arguments":{"project":"Pass","revision":"R1","frame":86}},
  {"name":"film_render","arguments":{"project":"Pass","revision":"R1","start":74,"count":22,"poster":86}},
  {"name":"film_render","arguments":{"project":"Pass","revision":"R1","poster":86}},
  {"name":"game_edit","arguments":{"project":"Pass","revision":"R1","edits":[
    {"path":"Film/Assets/film.json","find":"\"foley\": 1","text":"\"foley\": 0.4"}
  ]}},
  {"name":"film_replace_audio","arguments":{"project":"Pass","revision":"R2","runId":"FULL_RUN_ID"}}
]
```

- `film_create`로 `lantern`(기본값), `model`, `blank` 중 하나를 골라 프로젝트를 만듭니다. `game_read`는 한 번에 UTF-8 텍스트를 512KiB까지 읽습니다. `game_edit`로 `Film/Scripts/*.cs`와 `Film/Assets/film.json`을 수정하고 `Film/Assets/`의 바이너리 파일은 `base64`로 보냅니다. 프로젝트 하나에 파일 1,024개까지 총 128MiB를 담을 수 있습니다. 버전이 충돌하면 다시 읽고 수정 내용을 합치세요.
- `film_preview`는 현재 영상을 컴파일해 PNG를 반환합니다. 게임을 시험하는 `game_apply`는 영상 수정을 받지 않습니다. `film_render`를 호출할 때 MCP 진행률 토큰을 지정하면 프레임 수를 받아 볼 수 있습니다. Studio는 실행할 때마다 새 폴더에 저장하고 결과 경로와 해시를 반환합니다. 나중에 소리를 바꾸려면 실행 결과를 보관하세요.

## Blender 장면 가져오기

위 예제의 `R2`부터 이어서 실행합니다. 첫 호출에서 받은 `revision`을 `R3`에 넣으세요. 경로는 `Film/Assets`를 기준으로 지정합니다. 출처를 신뢰할 수 있고 텍스처 등 필요한 자료를 파일 안에 포함한 프로젝트를 사용하세요. 예제는 Blender 4.5.9 LTS에서 확인했습니다.

```json
[
  {"name":"film_blender","arguments":{"project":"Pass","revision":"R2",
    "input":"Wayfarer.blend","destination":"Wayfarer.glb","mode":"glb","replace":true}},
  {"name":"film_blender","arguments":{"project":"Pass","revision":"R3",
    "input":"Wayfarer.blend","destination":"Steps","mode":"sequence",
    "first":1,"last":171,"step":5,"camera":"Side"}}
]
```

- `glb`는 장면의 동작, 뼈에 연결된 메시와 카메라를 내보냅니다. 정점당 뼈 가중치는 최대 네 개까지 유지하며 Blender 조명은 내보내지 않습니다. `replace:true`는 지정한 GLB를 갱신합니다. 원본 blend 파일은 그대로 둡니다. `model` 예제에서는 장면에 직접 `camera`를 0(뒤)이나 1(옆)로 지정하고 `showSkeleton`을 켤 수 있습니다.
- `sequence`는 Blender에서 그린 재질, 조명과 셰이프 키의 효과를 그대로 담습니다. 새 폴더와 카메라를 지정하고 원본 장면 안에서 시작과 끝을 모두 포함하는 구간을 고르세요. 초당 120장인 예제에서 `step`을 5로 지정하면 1, 6, …, 171번을 골라 초당 24장으로 재생할 PNG 35장을 `000001.png`부터 저장합니다. 결과의 초당 프레임 수는 1~240 사이의 정수여야 합니다. 한 장은 16,777,216픽셀까지 허용합니다. 프로젝트의 파일 수와 용량도 확인하세요. 카메라와 간격은 `sequence`와 `plate`에서 지정할 수 있습니다.
- Studio가 새 `revision`과 시간표 예시인 `suggested`를 반환합니다. 갱신한 GLB는 기존 장면에서 미리 볼 수 있습니다. 가져온 장면만 쓰려면 `game_edit`로 `suggested`의 내용을 `Film/Assets/film.json`에 적용하고 자막과 소리의 시간을 맞추세요. 처음과 중간, 마지막 화면을 확인한 다음 영상을 저장하세요.

## 긴 Blender 장면을 보관하고 대조하기

`plate`를 선택하면 편집할 프로젝트에는 작은 `.plate.json`만 들어갑니다. Studio는 작업 폴더의 `.duxel/plates/<프로젝트>/<plateKey>/`에 순서대로 번호를 붙인 PNG를 저장합니다. `plateKey`는 해당 JSON 파일의 바이트로 계산한 SHA-256입니다. 프로젝트를 옮길 때 두 자료를 함께 복사하세요. 한 묶음에 최대 16,384장, 총 32GiB를 담을 수 있습니다. 파일이 빠져 있으면 영화를 열 때, 내용이 달라졌으면 그 프레임을 읽을 때 오류를 알립니다.

아래 요청을 차례대로 하나씩 보내세요. R1에는 `film_create`, R2에는 `film_blender`, R3에는 `game_edit`가 반환한 `revision`을 넣습니다. `SUGGESTED_JSON_TEXT` 자리에 `film_blender`가 반환한 `suggested` 객체를 JSON 문자열로 변환해 넣으면 예제의 시간표가 바뀝니다. 이 예제는 540 × 720 크기의 35장을 초당 24장씩 재생합니다.

```json
[
  {"name":"film_create","arguments":{"project":"GuideWalk","starter":"model"}},
  {"name":"film_probe","arguments":{"project":"GuideWalk","revision":"R1","model":"Wayfarer.glb","nodes":["spine","foot.L"],"count":4}},
  {"name":"film_blender","arguments":{"project":"GuideWalk","revision":"R1","mode":"plate",
    "input":"Wayfarer.blend","destination":"Steps.plate.json","first":1,"last":171,"step":5,"camera":"Side"}},
  {"name":"game_edit","arguments":{"project":"GuideWalk","revision":"R2","edits":[
    {"path":"Film/Assets/film.json","text":"SUGGESTED_JSON_TEXT"}
  ]}},
  {"name":"film_probe_plate","arguments":{"project":"GuideWalk","revision":"R3","scene":"Shot","first":0,"count":35}},
  {"name":"film_preview","arguments":{"project":"GuideWalk","revision":"R3","frame":10,"allowProxyPlates":true}}
]
```

- `film_probe`로 GLB에서 지정한 관절의 위치를 읽습니다. `film_probe_plate`는 스크립트나 Blender를 실행하지 않고 한 번에 1~240장, 한 장에 최대 4천만 픽셀을 검사합니다. `first`는 장면 시작을 0으로 셉니다. 반환한 인덱스에는 `firstImage`가 반영되며 0번이 `000001.png`입니다. 파일 자체를 비교할 때는 `pngSha256`을 확인하세요. `rgbaSha256`은 원본 크기에서 장면 배경 위에 그린 픽셀을 기준으로 합니다. 확대하거나 효과와 자막을 넣기 전입니다.
- Studio의 **Preview**(F5)는 가로세로 비율과 초당 프레임 수가 같으면 작은 원본도 확대해 보여 줍니다. MCP에서는 `allowProxyPlates`를 켜야 합니다. `result.usesProxyPlates`에서 실제로 확대했는지 확인하세요. 글자와 도해는 시간표에 정한 해상도로 그립니다. 구간이나 전체 영상을 내보내려면 원래 크기의 장면을 먼저 준비하세요. `film_render`에 `frameHashes: true`를 주면 합성한 각 프레임의 RGBA8 해시를 `frames.sha256`에 기록합니다.
- `glb`와 `plate`는 신뢰하는 Python 파일로도 장면을 만들 수 있습니다. `plate`의 스크립트에는 `duxel_frame(scene, frame)`을 정의할 수 있습니다. 움직이는 화면을 따라 그리려면 Blender 물체에 `duxelPanel`로 이름을 붙이고 `duxelCorners`에 왼쪽 위부터 시계 방향으로 네 모서리의 로컬 XYZ 좌표를 지정하세요. 가져온 이름을 `scenes[].panels[]`의 `anchor`에 넣습니다.
- GLB를 직접 그릴 때는 `bakeColors: true`와 `textureSize: 2048`로 시작해 제안된 조명을 확인하세요. `renderQuality`에서 `preview`는 그림자 맵을 쓰고, `film`은 광선을 따라 그림자와 한 번 반사된 간접광을 계산합니다. `reference`는 샘플 수를 늘리고 간접광을 최대 세 구간까지 추적하며 표면 거칠기에 따른 반사를 계산합니다. 0.7.2부터는 그래픽 카드가 있으면 이 [광선을 그래픽 카드에서 계산](gpu-loops.ko.md#광선-쏘기)합니다. 그래픽 카드에 따라 픽셀 값이 255단계 중 한 단계 다를 수 있으니 한 영상의 프레임은 모두 같은 컴퓨터에서 그리세요. CPU로 그리려면 `DUXEL_GPU`를 `off`로 지정합니다. `DUXEL_OIDN`에 라이브러리 경로를 지정하면 `denoise: true`로 엔진의 색과 반사율, 법선 정보를 활용해 노이즈를 줄일 수 있습니다. 재질과 빛은 Blender와 다를 수 있습니다. Blender가 그린 화면을 그대로 유지해야 할 때는 `plate`를 쓰세요.
- 직접 작성한 장면의 `lighting`에 `traceShadows: true`, `indirectSamples: 4`, `indirectBounces: 3`, `glossyReflections: true`를 설정하고 장면의 `shadows`를 1로 지정하면 같은 반사 방식을 사용할 수 있습니다. `indirectBounces`는 1~4이며 기본값은 1입니다. 첫 표면에서 반사광을 별도로 추적하며 이후에는 확산 반사를 계산합니다. 반사 횟수나 샘플 수를 늘리면 계산량도 늘어납니다. `standardSrgb: true`는 밝은 부분을 압축하지 않고 표준 sRGB로 변환합니다. 모델에 포함된 색 변환표가 있으면 해당 표를 우선합니다.
- 피부처럼 빛이 주변으로 퍼지는 재질에는 `lighting`에 `"subsurface":[{"material":"Skin","distance":[0.0012,0.00055,0.0003],"weight":0.6,"samples":8}]`을 추가합니다. 광선 추적과 양수인 그림자 강도가 필요합니다. 조명을 받는 glTF 재질 이름은 대소문자를 구별하며 한 번만 지정합니다. `distance`는 빨강, 초록, 파랑 순의 확산 거리 계수입니다(각 0.000001~1m). `weight`는 직접광의 확산 반사 중 주변에서 받는 비율입니다(0 초과 1 이하). `samples`는 3~32로 지정합니다. 같은 메시 부분에서 입사광을 근사하며 광택과 간접광에는 이 처리를 하지 않습니다. 물체를 관통하는 빛이나 무작위 보행 방식의 산란은 계산하지 않습니다.
- 광선을 추적하면 [KHR_materials_anisotropy](https://github.com/KhronosGroup/glTF/tree/main/extensions/2.0/Khronos/KHR_materials_anisotropy)의 세기와 회전, 방향 텍스처를 광택 계산에 사용합니다. 정점의 접선이 없으면 UV에서 방향을 구하며 방향을 구할 수 없으면 일반 광택을 사용합니다. Blender에서 색상을 구워 가져오면 `film`과 `reference`가 Principled BSDF의 고정된 표면하 산란 설정을 읽습니다. 각 채널의 반경과 배율을 곱하고 2.5로 나눈 값이 지원 범위 안에 있어야 합니다. `preview`에서는 두 효과를 생략합니다.
- Blender 재질에 렌더러별 출력 노드가 있으면 Studio는 Cycles용 노드에서 표면 색을 읽습니다. 텍스처를 구울 때 Principled BSDF의 거칠기 입력에 연결된 값도 함께 저장합니다. glTF에서는 금속성과 거칠기를 담은 텍스처의 녹색 채널을 선형 값으로 읽습니다. 거칠기가 상수이면 그대로 숫자로 전달합니다.
- Blender 5에서 동영상 출력을 설정한 파일도 색상 변환표와 PNG 시퀀스를 내보낼 수 있습니다. 가져오기 과정에서만 출력 형식을 이미지로 바꾸며 원본 파일은 그대로 둡니다.
- 한 메시에서 두 재질이 만나는 곳은 텍스처에 색을 구울 때 영역을 나눕니다. 파란 옷에 흰 줄이 있는 경우, 줄의 가장자리를 확대해도 옆 재질의 색을 끌어오지 않습니다. [작은 경계 검사](../tests/Duxel.GameStudio.Mcp.Tests/BlenderAtlasTests.py)는 모양이 그대로인지 확인하고 경계 양쪽에서 보간에 쓰는 색을 비교합니다.

```powershell
& $env:DUXEL_BLENDER --background --factory-startup --python-exit-code 1 --python tests/Duxel.GameStudio.Mcp.Tests/BlenderAtlasTests.py
```

## 편집 화면과 소리 확인하기

신뢰하는 프로젝트에서 다음 계획을 `$out/check.json`으로 저장하세요. R3는 현재 버전을 나타내는 소문자 16진수 64자로 바꿉니다. 아래 명령은 편집기의 도구 모음에서 지정한 기능을 실행하고 화면을 저장합니다. `--verify`만 사용하면 해당 기능을 실행하지 않습니다.

```json
{"revision":"R3","steps":[{"action":"Preview","frame":10}]}
```

```powershell
dotnet run --project tools/Duxel.GameStudio -c Release -- --project "$workspace/GuideWalk" --verify "$out/check" --film-check "$out/check.json" --allow-code
```

실제 수정은 별도 시험 프로젝트에서 확인하세요. 예를 들어 `{"source":"Film/Assets/dialogue.txt","find":"잘 자","replace":"푹 자","frame":10}`은 기존 파일에 찾는 문장이 한 번만 있을 때 실행됩니다. 편집기는 함께 실행할 변경을 먼저 검사한 뒤 저장한 파일을 다시 열어 대조합니다. 저장한 변경은 남습니다. `Film/Assets/film.json`도 수정할 수 있습니다. 음향 작업이 끝나면 새 버전을 기준으로 다음 변경을 확인합니다.

소리를 새로 만들 때는 Studio를 실행할 컴퓨터에서 `DUXEL_FILM_PROVIDER`에 신뢰하는 프로그램의 절대 경로를 지정합니다. Python으로 만든 프로그램이라면 `DUXEL_FILM_PYTHON`에 인터프리터의 절대 경로를 지정할 수 있습니다. Studio는 `--operation`, 자산 사본이 있는 `--source`, 결과를 받을 `--output`을 전달합니다. [음향 파일 검사 코드](../tools/Duxel.GameStudio/Projects/FilmPreparation.cs)에서 반환한 파일을 확인한 뒤 프로젝트에 반영합니다. `film_prepare`의 `operation`에 `voice`, `score`, `mix` 중 하나를 지정하고 다음 요청에는 반환된 버전을 쓰세요. 기존 음원을 그대로 내보낼 때는 별도 프로그램이 필요 없습니다.

## 풍경 반복 재생하기

```powershell
dotnet run --project samples/Duxel.Film -c Release -- loop-preview "$out/stills" Morning
dotnet run --project samples/Duxel.Film -c Release -- loop "$out/lakes" Daybreak
```

`Moonlight`, `Daybreak`, `Morning` 중 하나를 고르세요. 이름을 생략하면 세 편을 모두 만듭니다. `loop-preview`는 처음과 5초 뒤 화면을 저장합니다. `loop`는 각 프레임을 독립적으로 압축한 1536 × 864 무음 MP4와 프레임 시각을 담은 CSV를 만듭니다. 각 영상에는 초당 24장씩 20초 분량인 0~479번을 담습니다. 두 해상도 모두 480번 화면이 첫 화면과 일치하는지 확인하고 중복된 마지막 화면은 저장하지 않습니다. `loop` 끝에 `--master`를 붙이면 1920 × 1080 RGBA 원본도 저장합니다. 한 편에 3,981,312,000바이트가 필요합니다.

## 그리기 기능 다시 쓰기

Studio 0.7.3에서는 [FilmCanvas.Cutout](../src/Duxel.Game/Film/FilmCanvas.Cutouts.cs)으로 종이를 뒤에서 앞으로 한 겹씩 그립니다. 깊이는 가장 가까운 면을 0, 배경을 1로 지정합니다. 한 픽셀의 절반 이상을 덮으면 깊이값을 기록합니다. 바탕의 깊이를 유지할 잉크 선에는 `null`을 지정하세요. 모두 그린 뒤 같은 표면에 [UiRelief.Shade](https://github.com/dimohy/Duxel/blob/v0.7.2/src/Duxel.Core/UiRelief.cs)를 호출해 그림자를 드리웁니다. 그림자가 뻗는 방향과 거리는 픽셀 단위 벡터로 지정합니다. 동시에 그리는 렌더러마다 `UiRelief` 인스턴스를 하나씩 만들어 재사용하세요. 0.7.2부터는 [FilmRelief](../src/Duxel.Game/Film/FilmRelief.cs)로 똑같은 그림자를 그래픽 카드에서 그릴 수 있습니다.

픽셀을 C#으로 계산하는 스크립트는 `Gpu.For`를 써서 [반복문을 그래픽 카드에서 실행](gpu-loops.ko.md)할 수 있습니다. 위의 호수 장면도 이 방식으로 그립니다.

| 작업 | 시작할 코드 |
| --- | --- |
| 특정 시각 그리기 | [FilmFormat](../src/Duxel.Game/Film/FilmFormat.cs)은 프레임 번호를 시뮬레이션 시각과 소리 위치로 바꿉니다. [Film](../src/Duxel.Game/Film/Film.cs)의 `Preview`, `SavePng`, `Render`를 사용하세요. `FilmSimulation`은 원하는 시각까지 일정한 간격으로 상태를 계산합니다. |
| 인물 그리기 | [GltfMotion](../src/Duxel.Game.Content/Film/GltfMotion.cs)은 동작이 반복될 때마다 루트의 이동 거리를 누적합니다. 카메라로 `TrackPosition`을 따라가면 인물의 상하 움직임이 보입니다. [FilmMeshBuilder](../src/Duxel.Game/Film/FilmMeshBuilder.cs)로 메시를 조립하고 [FilmPainter](../src/Duxel.Game/Film/FilmPainter.cs)로 깊이와 그림자를 표현합니다. |
| 움직이는 소품 달기 | [FilmCapsule.Drape](../src/Duxel.Game/Film/FilmCapsule.cs)가 다리에 맞춰 옷감을 밀어냅니다. [FilmStrand](../src/Duxel.Game/Film/FilmStrand.cs)와 [FilmPendulum](../src/Duxel.Game/Film/FilmPendulum.cs)은 목도리와 등불의 움직임을 미리 계산합니다. |
| 낭독과 배경음 맞추기 | [FilmProject](../src/Duxel.Game.Content/Film/FilmProject.cs)가 WAV 파일을 읽고 [FilmAudio](../src/Duxel.Game/Film/FilmAudio.cs)가 `Narration`, `Music`, `Effects`를 섞습니다. 시작, 길이, 페이드와 음량 변화의 위치는 48kHz 스테레오 프레임 단위로 지정합니다. `sourceStart`는 원본의 표본화 주파수를 따릅니다. |
| 결과 저장하기 | [FilmExport.Run](../src/Duxel.Game.Content/Film/FilmExport.cs)에 취소 토큰과 `frameWritten` 콜백을 전달할 수 있습니다. 자막 배치와 SRT 저장에는 [FilmCaptions](../src/Duxel.Game/Film/FilmCaptions.cs)를 사용합니다. |
