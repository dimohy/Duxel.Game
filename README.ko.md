# Duxel.Game

[English](README.md) · [게임 스튜디오 사용법](docs/studio.ko.md) · [C# 개발 안내](docs/runtime.ko.md) · [Duxel](https://github.com/dimohy/Duxel)

Windows와 Linux에서 C#으로 2D·3D 게임을 만듭니다. 게임 스튜디오에서 장면을 편집하고 그 자리에서 실행해 보세요. 게임은 복사본에서 진행하므로 정지하면 편집하던 장면으로 돌아옵니다. 스튜디오와 Duxel 갤러리가 같은 게임 엔진과 장면을 사용합니다.

![게임 스튜디오에서 등불 숲의 주인공을 선택한 모습](docs/images/grove-editor.png)

## 에디터 실행

.NET 11 SDK와 Vulkan 드라이버가 필요합니다. Linux에서는 X11 또는 Xwayland, DejaVu 글꼴을 사용합니다. 소리를 들으려면 PulseAudio 호환 서비스가 필요합니다. 쓰기 권한이 있는 폴더에서 다음 명령을 실행하세요.

```sh
dotnet tool install Duxel.GameStudio --version 0.4.782 --tool-path ./.tools
./.tools/duxel-studio
```

왼쪽에서 **Pip**을 선택하고 장면에 나타난 화살표를 끌어 보세요. **Ctrl+Z**를 누르면 방금 옮긴 위치가 원래대로 돌아옵니다. **F5**로 게임을 시작하고 **Esc**로 편집 화면에 돌아올 수 있습니다. 저장할 때는 **Ctrl+S**를 누르세요.

편집 패널을 숨기고 곧바로 윈드포스트를 플레이하려면 다음 명령을 실행하세요.

```sh
./.tools/duxel-studio --scene Windpost --play
```

![게임 스튜디오에서 우편물을 배달하며 고리를 통과하는 윈드포스트 실행 화면](docs/images/windpost-play.png)

## 패키지 선택

| NuGet | 제공하는 기능 |
| --- | --- |
| [Duxel.Game](https://www.nuget.org/packages/Duxel.Game/0.4.782) | 고정 간격 시뮬레이션, 입력 기록·재생, 게임패드, 2D 물리, 소리, 스프라이트, 카메라, 3D 메시 |
| [Duxel.Game.Content](https://www.nuget.org/packages/Duxel.Game.Content/0.4.782) | YAML 장면 편집과 실행 취소·다시 실행, glTF 2.0 모델과 골격 애니메이션 |
| [Duxel.Scenes](https://www.nuget.org/packages/Duxel.Scenes/0.4.782) | Moonlake 경기와 윈드포스트의 섬 등 여러 앱에서 재사용할 수 있는 장면 |
| [Duxel.GameStudio](https://www.nuget.org/packages/Duxel.GameStudio/0.4.782) | .NET 11 도구로 설치하는 게임 에디터와 플레이어 |

라이브러리는 .NET 8부터 11까지 지원합니다. 데스크톱 게임은 실행 환경에 맞게 `Duxel.Windows.App`과 `Duxel.Linux.App` 중 하나 또는 둘 다 참조하세요. [Light Trail](samples/fba/LightTrail.cs)은 C# 파일 하나에 게임 규칙과 화면을 모두 담은 예제입니다.

## 저장소에서 실행

`global.json`에 맞는 .NET 11 SDK를 사용하세요. 솔루션은 Duxel 호스트 패키지를 NuGet에서 받습니다. 저장소 루트에서 다음 명령을 실행합니다.

```sh
dotnet build Duxel.Game.slnx -c Release
dotnet run --project tests/Duxel.Game.Tests -c Release
dotnet run --project tools/Duxel.GameStudio -c Release -- --scene samples/scenes/FirstSteps.yaml
dotnet run --project samples/Duxel.Moonlake -c Release -- --split
dotnet run --file samples/fba/LightTrail.cs
```

솔루션은 `src`의 소스로 빌드하고, 한 파일짜리 게임은 맨 위에 지정한 버전의 NuGet 패키지를 사용합니다. GPU와 오디오, 입력 재생, 편집기 검사는 [검증 방법](docs/runtime.ko.md#검증-방법)을 참고하세요.

## 라이선스

[Apache License 2.0](LICENSE) · [NOTICE](NOTICE) · Copyright 2026 dimohy. 게임 스튜디오에 포함된 라이브러리의 고지는 [ThirdParty](tools/Duxel.GameStudio/ThirdParty)에서 확인할 수 있습니다.
