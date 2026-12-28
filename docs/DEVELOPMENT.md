# 개발 문서

[PocketLegend Mod Control By Clann](../README.md)의 개발자용 문서입니다. 모드를 쓰기만 한다면 읽지 않아도 됩니다.

## 어떻게 만들었나

### 1. 고칠 위치 찾기
- 게임이 **Mono 빌드**(IL2CPP 아님)라 BepInEx + HarmonyX로 게임 함수 앞뒤에 코드를 덧붙일 수 있습니다. 게임 동작을 분석해 기능마다 패치할 함수(진입점)를 찾았습니다.
- 예) 강화 비용 = `EnhanceUI.SetCost`, 시작 선택지 = `Event_Start.Apply`, 전투 보상 = `Reward.GetBattleRewards`
- 게임 코드와 게임 DLL은 저장소에 포함하지 않습니다.

### 2. Harmony 패치 4종을 상황에 맞게
| 패치 | 쓰임 | 예 |
|---|---|---|
| **Postfix** | 원래 동작 뒤에 UI 덧붙이기 | 보상 줄 UI(`RewardElementUI.Apply`) 뒤에 '보상 넘기기' 버튼 연결 |
| **Prefix + Finalizer** | "이 함수 실행 중"이라는 표시를 켜고, 예외가 나도 반드시 끄기 | 전투 보상 생성 중에 만든 보상만 넘기기 대상으로 표시, 시작 이벤트 중에 뽑은 아이템만 희귀로 |
| **Prefix (`ref` 인자)** | 넘어오는 값 바꾸기 | 시작 선택지의 인벤토리 조각 등급을 희귀로 |
| **Transpiler** | 함수 안의 계산식 하나만 IL 수준에서 교체 | 강화 비용 `ItemGrade + 1`의 `add` 명령을 `Plugin.Cost()` 호출로 |

### 3. 게임 업데이트에 버티기
- 게임 업데이트로 타이틀 메뉴에 '도감'이 추가되고 '협동 플레이' 버튼이 나중에 동적으로 붙게 바뀌었습니다. 모드 관리는 버튼 이름을 고정하지 않고, **보이는 메뉴 버튼을 매 프레임 읽어 다시 쌓는** 방식으로 대응합니다.
- 버전마다 없을 수 있는 클래스·필드(`CoopSession` 등)는 리플렉션(`AccessTools`)으로 찾고, 없으면 기본값으로 동작합니다.

### 4. 플러그인끼리 의존성 없이 연결
- 모드 관리는 다른 모드를 참조하지 않습니다. 대신 각 모드의 `Plugin` 클래스에 있는 상수와 함수를 **리플렉션으로 읽습니다**.
  ```csharp
  public const string ModCategory = "UI";             // UX / UI / BAL
  public const string NameKo = "인벤토리 합계";          // 한국어 이름
  public const bool SingleOnly = false;               // true 면 온라인 협동 중 자동 비적용 + [온라인 협동 제외] 표시 (싱글 협동은 적용)
  public const string MenuOptions = "Display/Position;Display/ShowMaxRow";  // 모드 관리에 보일 세부 옵션
  public static string MenuText(string key, string value, bool korean) { ... } // 옵션 표시 문구
  ```
- 그래서 새 모드는 이 규칙만 지키면 모드 관리 목록과 배포 README에 자동으로 들어갑니다.

### 5. 게임과 어울리는 UI
- 메뉴 버튼은 게임 버튼을 복제해서 폰트, 외곽선, 호버, 키보드 선택을 그대로 씁니다. 복제본과 원본이 같은 재질을 공유해 호버 효과가 번지는 문제는 재질을 분리해서 해결했습니다.
- 표의 단어 정렬은 TextMeshPro `<pos>` 태그로, 배지의 원 그림은 텍스처를 코드로 직접 그려서 만들었습니다.

### 6. 검증과 배포 자동화
- 개발용 빌드(`-p:ModDev=true`)에는 타이틀 화면을 자동으로 조작하며 게임 내부에서 스크린샷을 남기는 자체 테스트가 들어갑니다. 다른 창에 가려져도 결과가 남습니다.
- `tools/Package.ps1`은 전체를 새로 빌드하고, 공식 BepInEx를 내려받아 캐시하고, 분류별 zip과 README를 만듭니다. 분류와 이름은 각 모드 코드에서 읽어 옵니다.

## 빌드

요구 사항: .NET SDK, Steam판 Pocket Legend, 게임 폴더에 설치된 BepInEx 5.4.23.6 (x64)

이 저장소는 **게임 폴더 안에** `ModSource` 폴더로 두는 것을 전제로 합니다. 각 `.csproj`가 `..\..`(게임 폴더)의 `BepInEx\core`와 `PocketLegend_Data\Managed` DLL을 참조합니다. 게임 DLL은 저장소에 포함하지 않습니다.

```powershell
cd "<게임 폴더>\ModSource"
dotnet build EnhanceCost\EnhanceCost.csproj -c Release                 # 빌드 후 BepInEx\plugins 로 자동 복사
dotnet build ModSwitch\ModSwitch.csproj -c Release -p:ModDev=true     # 개발용 (타이틀 자체 테스트 포함)
.\tools\Package.ps1                                                    # 배포용 zip → dist\
.\tools\Preview-SteamGuide.ps1 -Open                                   # 스팀 가이드 초안(BBCode) 미리보기
```

```
ModSource/
├─ <모드 이름>/Plugin.cs, <모드 이름>.csproj   모드 26개 + ModSwitch(모드 관리)
├─ 99_Upstreamed/<모드 이름>/                  공식 채택·개발사 수정으로 뺀 모드 (배포 제외, -p:Deploy=true 일 때만 plugins 로 복사)
├─ tools/Package.ps1                          배포 zip 생성
├─ tools/Preview-SteamGuide.ps1               스팀 가이드 미리보기
└─ docs/                                      스팀 가이드 초안, 이미지
```

## 개발 방식

기능 기획, 게임 안 테스트, 배포 결정은 직접 했고, 코드 작성은 [Claude Code](https://claude.com/claude-code)(AI)와 페어 프로그래밍으로 진행했습니다.
