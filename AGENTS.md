# AGENTS.md — 2D 테이블 탑 사회적 추리 게임 (Godot 4 .NET)

## 1. 프로젝트 환경 및 버전 (필수 확인)
- **엔진:** Godot 4.8 (.NET / C# 에디션, `Godot.NET.Sdk/4.8.0`)
- **런타임:** .NET 10.0 (`MafiaTabletop`, `Game.Domain.Tests`: `net10.0` / `Game.Domain`: `net8.0`)
- **권장 인원:** 최소 5인 ~ 최대 12인 (단판 5~15분 파티 게임)
- **네트워크 구조:** Godot 내장 `MultiplayerAPI` 기반 P2P 리슨 서버 (로컬 테스트: `ENetMultiplayerPeer`, 추후 Steamworks 확장)
- **로컬 멀티 테스트:** Godot 에디터 내장 `Debug > Customize Run Instances` 활용
- **중요:** 위 명시된 Godot 4 C# 버전에서 검증된 API만 사용한다. Unity API(`MonoBehaviour`, `ScriptableObject` 등)나 존재하지 않는 Godot 메서드를 추측해서 작성하지 않는다.

## 2. 핵심 아키텍처 (4계층 분리)
모든 코드는 아래 4계층 의존성 규칙을 엄격히 지킨다.

1. **Domain (`src/Game.Domain/`, `Game.Domain.csproj`)**
   - `Godot` 네임스페이스 참조 **절대 금지**. 순수 C#(.NET)으로만 작성한다.
   - 담당: `RoleId`, `Faction`, `PlayerRoleState`, `NightActionResolver`, `DistortionRule`, `WinConditionEvaluator`, `RolePresetTable`.
2. **Network (`godot/Scripts/Network/`)**
   - `Game.Domain`과 `Theme`을 참조한다. UI 노드를 직접 참조하지 않고 C# 이벤트(`event Action`) 또는 Godot `[Signal]`로 상태를 전파한다.
   - 담당: 방장(Peer ID `1`) 권한 상태 머신(`Lobby` → `RoleAssign` → `Night` → `DayDiscussion` → `DayVote` → `Result`), `RpcId` 기반 타겟 보안 전송.
3. **Theme (`godot/Scripts/Theme/`)**
   - `Godot.Resource`를 상속한 데이터 클래스(`[GlobalClass]`)로 작성하며, `Game.Domain`의 `RoleId`만 참조한다.
   - 담당: `RoleConfig`, `ThemeData`, `ThemeManager`. 테마 변경 시 로직 코드는 건드리지 않고 `.tres` 리소스만 교체한다.
4. **UI (`godot/Scripts/UI/`)**
   - 로직을 갖지 않는 수동 뷰(Passive View)로 작성한다.
   - Network/Theme의 이벤트를 구독해 화면만 갱신하고, 버튼 입력은 Network 계층의 메서드/RPC로 전달한다.

## 3. 물범 세계관 역할군 및 게임 규칙 불변 조건

### 3.1. 확정 역할군 7종 (`RoleId` & `Faction`)
- **시민 진영 (`Faction.Citizen`)**
  1. `Citizen` (**물범** / 일반 시민): 밤 행동 없음. 낮 토론과 투표로 추리.
  2. `Investigator` (**바이칼 물범** / 조사관): 생존자 1명이 해당 밤에 **누구를 방문했는지(이동 대상)** 추적.
  3. `Doctor` (**하프 물범** / 의사): 생존자 1명을 보호해 포식자의 습격(`Kill`)을 방어.
  4. `Police` (**코끼리 물범** / 경찰): 생존자 1명의 **소속 진영(`Citizen` vs `Predator`)**을 판별.
- **포식자 진영 (`Faction.Predator`)**
  5. `Mafia` (**범고래** / 마피아): 밤마다 생존자 1명을 습격해 탈락시킴. (`Mafia`가 2명 이상일 경우에도 진영 전체에서 **밤당 1명만 처치**하며, 서로 다른 대상을 선택하면 우선순위/시드 기반 무작위로 단일 대상을 확정한다.)
  6. `Blocker` (**레오파드 물범** / 방해꾼): 생존자 1명의 밤 행동을 가로막아 능력을 무효화(`IsBlocked = true`).
- **변수 역할 (`Faction.Citizen` 판정)**
  7. `Insane` (**점박이 물범** / 정신병자): 실제 능력 없음. 게임 시작 시 `Citizen`과 포식자 진영을 제외한 **시민 특수 직업 3종(`Investigator`, `Doctor`, `Police`) 중 하나**를 `DisplayRole`로 위장 배정받는다. (메타 추리 방지를 위해 현재 로비 프리셋에 해당 직업이 0명이어도 3종 전체 풀에서 배정 가능.)

### 3.2. `Insane` (점박이 물범) 정보 왜곡 규칙 (`DistortionRule`)
- `Police` 위장 시: 대상의 실제 진영과 **반대 진영**을 결과로 반환한다 (`Predator` → `Citizen`, `Citizen` → `Predator`).
- `Investigator` 위장 시: 대상의 실제 방문 여부와 무관하게, 대상 본인을 제외한 **무작위 생존자 1명**을 방문한 것으로 가짜 결과를 반환한다. (결정론적 단위 테스트를 위해 난수 생성기/시드 주입 가능하게 설계한다.)
- `Doctor` 위장 시: 밤 행동 UI와 결과 알림은 정상적으로 `"보호 완료"`로 출력되나, 실제 판정(`IsProtected`)에는 반영되지 않는다.
- `Blocker` 피격 시: `Insane` 역시 `Blocker`에게 방해받으면 위장 결과 대신 `"행동이 방해받았습니다"` 결과를 받는다.

### 3.3. 보안 및 판정 불변 조건
- **진실/표시 역할 분리:** 실제 직업(`TrueRole`)은 **Host(Server, Peer ID 1) 메모리에만** 보관한다. 게임 진행 중(`Lobby`~`DayVote`)에는 클라이언트에게 `RpcId(targetPeerId, ...)`를 통해 본인의 `DisplayRole`과 개별 밤 결과만 전송한다. 단, 게임 종료(`Result` 페이즈 확정) 시 최종 결과 리포트에 한해 전체 플레이어의 `TrueRole`을 공개할 수 있다.
- **밤 행동 판정 순서 (`NightActionResolver`):**
  1. Collect (행동 수집)
  2. Block (`Blocker` 방해 적용)
  3. Protect (`IsBlocked == false`인 진짜 `Doctor` 보호 적용)
  4. Kill (`Mafia` 단일 처치 대상 확정 및 보호 여부 체크 후 탈락 판정)
  5. Investigate & Distort (진짜 `Investigator`/`Police` 실제 결과 생성, `Insane`은 `DistortionRule`로 가짜 결과 생성; `IsBlocked == true`이면 모두 방해 결과 반환)
  6. Dispatch (탈락자 목록은 전체 공개, 조사/추적/방어 결과는 `RpcId`로 개별 전송)
- **승리 조건 (`WinConditionEvaluator`):**
  - 시민 승리: 생존한 `Faction.Predator` 인원이 0명일 때.
  - 포식자 승리: 생존한 `Faction.Predator` 인원 ≥ 생존한 `Faction.Citizen` 인원일 때 (`Insane`은 `Faction.Citizen`으로 카운트).

## 4. Godot 에디터 파일 보호 규칙
- **기본 보호 원칙:** `.tscn` (씬), `.tres` (리소스 인스턴스), `project.godot`, `.uid` 파일의 내부 리소스 ID나 노드 구조를 임의로 편집하지 않는다. 특히 불확실한 `uid://` 값을 임의로 생성하지 않고 생략해 Godot이 자동 할당하게 한다.
- **명시적 요청 시 허용 범위:** 개발자가 명시적으로 요청한 경우에 한해 아래 작업을 허용한다.
  1. 루트 노드 + 부트스트랩 스크립트만 부착된 최소 부트스트랩 씬(`Main.tscn`) 생성
  2. `project.godot`의 `run/main_scene` 지정 등 최소 설정 변경
  3. Godot API(`ResourceSaver`)를 사용해 `.tres` 리소스를 안전하게 생성하는 `EditorScript` 작성
- **UI 코드 조립 원칙:** 복잡한 UI 노드 트리는 `.tscn` 텍스트에 직접 작성하지 않고 C# 코드(`Game.UI` / `MainBootstrap`)로 조립한다.
- **작업 경계 및 에디터 안내:** 에이전트는 `.cs` 스크립트와 `Game.Domain.Tests` 테스트 코드 작성·수정에 집중하며, 추가 에디터 조작이 필요한 경우 개발자가 Godot 에디터에서 수행할 단계를 번호 목록으로 명확히 안내한다.

## 5. 코딩 컨벤션 및 검증 규칙
- **네임스페이스:** `Game.Domain`, `Game.Network`, `Game.Theme`, `Game.UI`로 통일한다.
- **단위 테스트 우선:** `Game.Domain` 로직을 추가·수정할 때는 반드시 `tests/Game.Domain.Tests/`에 대응하는 테스트 코드를 작성한다.
- **사실 기반 보고:** `dotnet test`나 빌드를 실제로 실행하지 않았다면 테스트 완료라고 단정하지 않는다. 수정한 파일 목록, 변경 이유, 개발자가 터미널 또는 Godot 에디터에서 확인할 검증 절차를 함께 제시한다.