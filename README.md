# ImeIndicator

한/영, Caps Lock, 한자 키를 누르면 화면에 현재 상태를 잠깐 보여주는 Windows 트레이 앱입니다.

## 표시 항목

| 키 | 표시 | 강조색 |
|---|---|---|
| 한/영 | `한글` / `ENG` | 파랑 / 주황 |
| Caps Lock | `CAPS ON` / `CAPS OFF` | 초록 / 회색 |
| 한자 | `한자` | 보라 |

- 표시창은 포커스를 가져가지 않고, 마우스 클릭이 통과합니다.
- 위치를 직접 지정하지 않으면 마우스 커서가 있는 모니터에 나타납니다.
- 투명도는 배경에만 적용되고, 글자는 선명하게 유지됩니다.

## 요구 사항

- Windows x64
- 빌드할 때: .NET 8 SDK

## 빌드

```powershell
dotnet publish -c Release
```

결과물은 `bin\Release\net8.0-windows\win-x64\publish\ImeIndicator.exe`입니다.
런타임이 포함된 단일 실행 파일이라 실행하는 PC에는 .NET을 설치하지 않아도 됩니다.

## 사용법

`ImeIndicator.exe`를 실행하면 트레이에 파란 **한** 아이콘이 생깁니다. 우클릭 메뉴는 다음과 같습니다.

- **테스트**: 한글 / ENG / CAPS ON / 한자 표시 미리 보기
- **배경색 선택...**: 표시창 배경색 변경
- **배경 불투명도**: 25 / 50 / 75 / 100%
- **설정 파일 열기**
- **설정 초기화**
- **종료**

### 윈도우 시작 시 자동 실행

`Win + R` → `shell:startup`을 입력해 열린 폴더에 `ImeIndicator.exe`의 바로가기를 넣습니다.

## 설정

실행 파일과 같은 폴더의 `settings.json`에 저장됩니다. 파일이 없으면 자동으로 만들고, 실행 중에 수정해도 바로 반영됩니다.

```json
{
  "BackgroundOpacity": 0.75,
  "BoxWidth": 220,
  "BoxHeight": 96,
  "PositionMode": "Center",
  "CustomX": 0,
  "CustomY": 0,
  "HoldDurationMs": 700,
  "BackgroundColor": "#484A50"
}
```

| 항목 | 설명 | 범위 / 값 |
|---|---|---|
| `BackgroundOpacity` | 배경 불투명도 (1 = 불투명) | 0.0 ~ 1.0 |
| `BoxWidth` | 표시창 너비 | 100 ~ 1000 |
| `BoxHeight` | 표시창 높이 | 50 ~ 600 |
| `PositionMode` | 표시 위치 | `Center`, `TopCenter`, `BottomCenter`, `Custom` |
| `CustomX`, `CustomY` | `Custom`일 때의 좌표 | 화면 좌표 |
| `HoldDurationMs` | 사라지기 전까지 유지 시간(ms) | 100 ~ 10000 |
| `BackgroundColor` | 배경색. 밝은 색이면 글자가 검정으로 바뀜 | `#RRGGBB` |

## 알려진 제한

한/영 상태는 활성 창의 IME에 조회해서 추정합니다. 앱에 따라 실제 입력 상태와 다르게 표시될 수 있습니다.
