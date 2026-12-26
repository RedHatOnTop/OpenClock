# OpenClock (시계)

Windows 11 기본 시계 앱의 디자인과 사용 경험을 **C# · WinUI 3 · .NET 8**로 처음부터 클린룸 구현한 **비공식 오픈소스** 데스크톱 시계 앱입니다.  
Mica 배경, 심리스 `32px` 사용자 지정 제목 표시줄, 어두운/밝은 테마 실시간 전환, 한국어 기본 UI를 지원하며, **WindowsAppSDK 자체 포함(Self-Contained)** 방식으로 별도 런타임이나 관리자 권한 없이 사용자 단위로 바로 설치·실행할 수 있습니다.

> OpenClock은 Microsoft와 무관한 독립 오픈소스 프로젝트이며, Microsoft의 공식 앱이 아닙니다.

## 스크린샷

| 집중 세션 (다크) | 타이머 (다크) |
| :---: | :---: |
| ![집중 세션](screenshots/focus-dark.png) | ![타이머](screenshots/timers-dark.png) |

| 알람 (다크) | 스톱워치 (다크) |
| :---: | :---: |
| ![알람](screenshots/alarms-dark.png) | ![스톱워치](screenshots/stopwatch-dark.png) |

| 세계 시계 (다크) | 세계 시계 (라이트) |
| :---: | :---: |
| ![세계 시계 다크](screenshots/worldclock-dark.png) | ![세계 시계 라이트](screenshots/worldclock-light.png) |

| 알람 편집 (실시간 카드 미리보기) | 타이머 편집 (실시간 카드 미리보기) |
| :---: | :---: |
| ![알람 편집 미리보기](screenshots/alarm-edit-live.png) | ![타이머 편집 미리보기](screenshots/timer-edit-live.png) |

| 설정 (다크) |
| :---: |
| ![설정](screenshots/settings-dark.png) |

## 주요 기능

- **집중 세션 (`집중 세션`)**
  - `206px` 원형 일일 목표 진행률 링(아크 보간 애니메이션), 휴식 자동 포함/건너뛰기, 세로 스핀 `NumberBox`, 연속 달성 기록(Streak)
  - 빠른 할 일 목록(추가·편집·완료·집중 대상 지정·삭제)
  - 외부 계정(Spotify 등) 연동 대신 로컬 집중 사운드 선택기 및 볼륨 조절 제공
- **타이머 (`타이머`)**
  - 2열 반응형 타이머 카드, 60fps `CompositionTarget.Rendering` 원형 진행 링(`Ellipse` + `ArcSegment`), `+1분` 연장, 시작/일시 중지/초기화, 반복 알림 및 끄기
  - **항상 위 미니 창(Compact Overlay, `260×240`)** 전환 및 복원
  - `74px` 높이의 단일 행 `#4CC2FF` 밑줄형 다이얼(`130ms` 롤 애니메이션) + **편집 중 배경 카드 실시간 미리보기**(`취소`/`Esc` 시 원복)
- **알람 (`알람`)**
  - 켜기/끄기 스위치(부드러운 페이드 전환), 다음 울림까지 남은 시간 표시, 7요일 반복(`일~토`), 다시 알림(5/10/15/20/30분), 소리 미리 듣기, 삭제
  - `오전/오후` 12시간제(우측 표시) 및 24시간제 형식 자동 연동
  - **편집 중 배경 카드 실시간 미리보기**(`취소`/`Esc` 시 원복)
- **스톱워치 (`스톱워치`)**
  - 고정폭(Tabular) 대형 숫자 표시(`16ms` 갱신), 랩 기록 테이블(구간 시간·총 시간, 최단/최장 랩 강조, 행 진입 애니메이션)
  - 단축키 지원(`Space` 시작/일시 중지, `L` 랩 기록, `R` 초기화)
  - **항상 위 미니 창(Compact Overlay, `260×160`)** 전환 및 복원
- **세계 시계 (`세계 시계`)**
  - 55개 도시 검색/추가, 순서 변경·삭제, 낮/밤 및 썸머타임(DST) 표시
  - 클린룸 풀블리드 벡터 세계 지도, 실시간 태양 위치 기반 주야 조명, 물방울 핀 호버 스케일
  - 시간 비교 슬라이더(`-12시간` ~ `+14시간`, 펼침/접힘 애니메이션) 및 현재 시간 복귀 버튼
- **설정 (`설정`)**
  - 앱 테마(`시스템 설정 사용` / `어두운 테마` / `밝은 테마`) 즉시 전환, 24시간 형식 토글, 집중 세션 기본 설정
  - 기본 타이머·알람 소리 및 볼륨, 알림 상태 배지, 테스트 알림 보내기, Windows 알림 설정 바로 가기
  - 상태 파일(`%LOCALAPPDATA%\OpenClock\state.json`) 원자적(atomic) 저장 및 데이터 폴더 열기

## Win11 시계 `Loaded` 피커 타이밍 버그가 구조적으로 발생하지 않는 이유

일부 XAML 기반 시간/기간 편집 플라이아웃에서는 `x:Bind` 또는 `Loaded` 이벤트의 초기화 가드(`initialized == 0` 등) 때문에 **앱 첫 실행 직후 플라이아웃을 열어 값을 빠르게 수정·저장할 때 편집 값이 무시되거나 기본값으로 덮어써지는 레이스 컨디션**이 발생할 수 있습니다.

OpenClock은 이 문제를 구조적으로 차단합니다.

1. `Controls/LoopingPicker`, `DurationPicker`, `TimePickerControl`은 **`x:Bind`와 `Loaded` 초기화 가드를 전혀 사용하지 않습니다.**
2. 값 변경은 클릭, 길게 누르기(`RepeatButton`), 마우스 휠, 방향키/`PgUp`/`PgDn`/`Home`/`End`, 숫자 입력 시 **동기적으로 즉시 반영**되며, `130ms` 수직 롤 애니메이션은 실제 값과 `TextBlock.Text`가 갱신된 **이후** 순수 시각 효과로만 실행됩니다.
3. 편집 대화 상자를 열기 전에 `SetDuration(...)` / `SetTime(...)`을 동기 호출해 초기값을 설정합니다.
4. `저장` 버튼 클릭(또는 `Enter`) 시 내부 캐시나 지연 바인딩 대신 `GetCurrentDuration()` / `GetCurrentTime()`이 **화면에 표시 중인 실제 값을 직접 읽어** `OpenClock.Core` 엔진에 전달합니다.
5. 편집 중 배경 카드 실시간 미리보기는 UI 전용 오버라이드로 동작해 `취소`/`Esc` 시 저장 데이터에 전혀 영향을 주지 않고 원래 값으로 복원됩니다.

## 빌드 · 테스트 · 설치 · 제거

### 사전 요구 사항
- Windows 10/11 (x64)
- .NET 8 SDK (빌드/테스트 시)

### 단위 테스트
```powershell
dotnet test OpenClock.Core.Tests\OpenClock.Core.Tests.csproj
```
- 순수 `net8.0` 코어 라이브러리(`OpenClock.Core`)의 타이머·알람·스톱워치·세계 시계·집중 세션·알림음 카탈로그·영속성 테스트 **19/19 통과**.

### Release x64 빌드
```powershell
dotnet build OpenClock.sln -c Release -p:Platform=x64
```
- 출력 경로: `OpenClock\bin\x64\Release\net8.0-windows10.0.22000.0\win-x64\`
- `WindowsPackageType=None`, `WindowsAppSDKSelfContained=true` 설정으로 `OpenClock.exe`, `Microsoft.WindowsAppRuntime.dll`, `Assets\*`가 함께 출력됩니다.

### 사용자 단위 설치 (관리자 권한 불필요)
```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\install.ps1
```
- 설치 경로: `%LOCALAPPDATA%\Programs\OpenClock\`
- 생성 항목:
  - 시작 메뉴 바로 가기: `%APPDATA%\Microsoft\Windows\Start Menu\Programs\OpenClock (시계).lnk`
  - 바탕 화면 바로 가기: `<바탕 화면>\OpenClock (시계).lnk` (제외하려면 `-NoDesktopShortcut`)
  - 바로 가기 `System.AppUserModel.ID` = `OpenClock.App`
  - 레지스트리 `HKCU:\Software\Classes\AppUserModelId\OpenClock.App` (`IconUri` → 설치된 `Assets\OpenClock.png`)
  - 레지스트리 `HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenClock` (Windows **설정 > 앱 > 설치된 앱**에서 제거 가능)
- 이미 Release 빌드를 완료했다면 `-SkipBuild` 옵션을 붙여 재빌드를 건너뛸 수 있습니다.
- `WindowsApps` 폴더 및 Microsoft 기본 시계 앱은 절대 건드리지 않습니다.

### 제거
```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\Programs\OpenClock\uninstall.ps1"
```
- 기본적으로 사용자 데이터(`%LOCALAPPDATA%\OpenClock\`: `state.json`, 합성 차임, 로그)는 보존됩니다.
- 사용자 데이터까지 모두 삭제하려면 `-RemoveData` 스위치를 추가하세요.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:LOCALAPPDATA\Programs\OpenClock\uninstall.ps1" -RemoveData
```

## 클린룸 정책

- Microsoft의 독점 바이너리, 소스 코드, XAML, 아이콘, 오디오 파일, 지도 자산을 **저장소에 일절 복사하거나 포함하지 않습니다.**
- 모든 앱 아이콘(`OpenClock/Assets/OpenClock.ico`, `OpenClock.png`, `openclock-icon.svg`), 세계 지도 폴리곤/주야 조명, UI 스타일은 직접 작성했습니다.
- 10종의 기본 알림음(`차임벨`~`물방울`)은 사용자 PC에 이미 설치된 `%WINDIR%\Media\Alarm01.wav`–`Alarm10.wav`를 **런타임에만 참조**하며, OS 파일이 없는 환경에서는 `%LOCALAPPDATA%\OpenClock\sounds\`에 절차적으로 합성한 WAV 차임으로 자동 폴백됩니다.
- Microsoft 계정 로그인, Spotify OAuth, 외부 텔레메트리를 전혀 사용하지 않습니다.

## 알려진 OS 제한 사항

- **절전 / 최대 절전 / 최신 대기(Modern Standby)**: 비패키지(unpackaged) 일반 데스크톱 앱은 OS 절전 상태에서 스스로 PC를 깨워 알람을 울릴 수 없습니다. 앱이 종료되어 있거나 절전 중 놓친 타이머·알람은 다음 실행 시 복구되어 안내됩니다. PC를 깨워야 하는 중요한 예약 작업은 Windows 작업 스케줄러의 *'이 작업을 실행하기 위해 절전 모드 종료'* 옵션과 병행하거나, 기상용 알람은 시스템 기본 시계 앱과 함께 사용하는 것을 권장합니다.
- **방해 금지 모드 / 집중 지원(Focus Assist)**: Windows의 시스템 방해 금지 모드(알림 센터) 설정에 따라 토스트 배너 표시가 억제될 수 있습니다. 앱이 열려 있는 동안에는 상단 인앱 배너와 알림음(볼륨 설정 적용)으로 보조 안내하지만, OpenClock이 시스템 방해 금지 정책을 강제로 우회하거나 변경하지는 않습니다.
- **단일 인스턴스**: 상태 파일(`state.json`) 충돌을 방지하기 위해 단일 인스턴스 뮤텍스(`Local\OpenClock.SingleInstance.Mutex`)를 사용합니다.

## 라이선스

[MIT License](LICENSE)
