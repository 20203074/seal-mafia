# 🦭 물범마피아 (Seal Mafia)

**Godot 4.8 (.NET / C#)** 기반의 **2D 원형 테이블 탑 사회적 추론 파티 게임**입니다.  
최소 **5인 ~ 최대 12인**이 둥근 유빙/수조 원탁에 둘러앉아, 밤에는 각 물범의 고유 능력으로 추리·방어·습격·방해를 펼치고 낮에는 말풍선 채팅과 퀵 핑, 처형 투표로 포식자 진영을 찾아냅니다.

---

## ✨ 핵심 특징 (Phase 1 ~ Phase 7-1 구현 완료)

### 1. 4계층 클린 아키텍처
모든 로직과 뷰의 의존성을 4개 계층으로 엄격히 분리해 순수 도메인 테스트 가능성과 테마 확장성을 확보했습니다.
- **`Game.Domain` (`src/Game.Domain/`, 순수 C# · Godot 참조 0건):** 역할 상태, 밤 행동 판정 파이프라인, 정보 왜곡 규칙, 낮 투표 집계, 승리 조건, 커스텀 직업 조합 검증, 채팅/핑 보안 라우팅, 경기 타이머·조기 투표 정책
- **`Game.Theme` (`godot/Scripts/Theme/`):** `ThemeData` / `RoleConfig` / `SkinDefinition` 리소스, PNG·폰트·오디오 드롭인 로더 및 따뜻한 보드게임 프로시저럴 오디오 폴백 합성
- **`Game.Network` (`godot/Scripts/Network/`):** Godot `MultiplayerAPI`(`ENetMultiplayerPeer`) 기반 Host(Peer ID 1) 권위 상태 머신(`Lobby` → `RoleAssign` → `Night` → `DayDiscussion` → `DayVote` → `Result`) 및 보안 RPC 브리지
- **`Game.UI` (`godot/Scripts/UI/`):** 게임 판정 로직을 갖지 않는 수동 뷰(Passive View) — 원형 테이블 탑, 좌석 지목 화살표, 충돌 회피 말풍선·핑 오버레이, 2D 셰이더 무대 배경, 설정 모달

### 2. 서버 권위 보안 모델 (`TrueRole` 은닉 & 채널 격리)
- 실제 직업(`TrueRole`)은 **Host(Peer ID 1) 메모리에만 보관**됩니다.
- 경기 진행 중 클라이언트에는 `RpcId`를 통해 본인의 **`DisplayRole`**과 **개별 밤 결과**만 1:1 전송하며, 전체 `TrueRole`은 오직 게임 종료(`Result`) 확정 시 테이블 위 카드 플립으로 공개합니다.
- **채널 격리:** 밤 페이즈의 `[포식자 밀담]`은 생존한 포식자 진영(`Mafia`, `Blocker`)에게만, 탈락자의 `[관전]` 채팅은 탈락자끼리만 전달되며 비권한 클라이언트에서는 관련 효과음(SFX)도 전혀 재생되지 않습니다.

### 3. 물범 세계관 7종 역할 & 점박이 물범 착각 메커니즘

| 진영 | 역할 (`RoleId`) | 물범 명칭 | 능력 및 규칙 |
| :---: | --- | --- | --- |
| 시민 | `Citizen` | **물범** | 밤 행동 없음. 낮 토론·퀵 핑·투표로 포식자 추리 |
| 시민 | `Investigator` | **바이칼 물범** | 생존자 1명이 해당 밤에 누구를 방문했는지 추적 |
| 시민 | `Doctor` | **하프 물범** | 생존자 1명을 포식자 습격(`Kill`)으로부터 보호 |
| 시민 | `Police` | **코끼리 물범** | 생존자 1명의 소속 진영(`Citizen` vs `Predator`) 판별 |
| 포식자 | `Mafia` | **범고래** | 밤마다 생존자 1명 습격 (2명 이상이어도 진영 전체에서 밤당 1명만 확정 처치) |
| 포식자 | `Blocker` | **레오파드 물범** | 생존자 1명의 밤 행동을 가로막아 능력 무효화(`Blocked`) |
| 시민(변수) | `Insane` | **점박이 물범** | 실제 능력 없음. 시작 시 시민 특수직 3종(`Investigator`/`Doctor`/`Police`) 중 하나로 `DisplayRole`을 위장 배정받으며, `DistortionRule`에 따라 **왜곡된 가짜 결과**(경찰: 반대 진영, 조사관: 무작위 생존자 방문, 의사: UI상 보호 완료지만 실제 보호 미적용)를 수신 (`Blocker` 피격 시 동일하게 `Blocked` 수신) |

- **밤 행동 판정 순서 (`NightActionResolver`):** `Collect` → `Block` → `Protect` → `Kill` → `Investigate & Distort` → `Dispatch`
- **로비 커스텀 직업 구성:** 인원별 권장 프리셋 자동 채우기 + Host의 7종 역할 수량 직접 가감 및 `RoleSetupValidator` 실시간 검증

### 4. 2종 라이브 2D 셰이더 무대 테마 · 8종 카툰 스킨 · 연출
- **무대 테마 2종 (`arctic` ↔ `aquarium` 실시간 동기화):**
  - **북극 유빙 마을:** 파도·눈송이·심야 오로라 2D 셰이더 + 입체 원형 유빙 테이블
  - **탈출! 아쿠아리움:** 수중 햇빛 광선(God rays)·상승 기포 2D 셰이더 + 원형 플로트 테이블
  - **낮 / 투표 / 밤 조명 전환:** 맑은 낮, 노을빛 처형 투표, 깊은 심야 스포트라이트 비네팅
- **2D 카툰 물범 스킨 8종:** 기본 하프, 비니, 선글라스, 왕관, 목도리, 스노클, 양동이, 고등어 모자 (원형 테이블 좌우 `FlipH` 중앙 응시 정렬)
- **보드게임 카드 & 피드백:** 3:4 진영 프레임 + 상단 원형 진영 메달 + 좌석 간 지목 화살표 + 상호 충돌 회피 말풍선·퀵 핑 + `Result` 물범·카드 공존 플립 연출

### 5. 실전 타이머 · 과반 조기 투표 · 오디오 시스템 · 설정 모달
- **실전 경기 타이머 (`MatchTimerConfig`):** 기본값 **표준 (`낮 5:00 / 밤 2:00 / 투표 45초`)**, `빠름 (90초/45초/30초)`, `테스트 (30초/20초/20초)` 프리셋 및 Host 미세 조절 실시간 동기화
- **낮 조기 투표 (`EarlyVoteSkipPolicy`):** `DayDiscussion` 중 생존자 과반(`(생존자 / 2) + 1`)이 하단 `투표 바로 시작 (N/M)`에 동의하면 즉시 `DayVote`로 전환
- **BGM / SFX 오디오 시스템:** `Master` 하위 `BGM` / `SFX` / `Voice`(Phase 7-2 예약) 버스 구성, 페이즈·테마별 `0.85초` BGM 크로스페이드, 드롭인(`.ogg`/`.wav`) 우선 로드 및 프로시저럴 WAV 폴백
- **인게임 설정 모달 (`ESC` / `⚙ 설정`):** 볼륨 슬라이더·음소거·효과음 미리듣기, 창 모드/테두리 없는 전체화면·해상도 프리셋(`1280×720`, `1600×900`, `1920×1080`), 방 `IP:포트` 복사, `user://settings.cfg` 자동 저장

---

## 🛠️ 기술 스택 및 폴더 구조

- **엔진:** Godot 4.8 (.NET / C#, `Godot.NET.Sdk/4.8.0`)
- **런타임 & 테스트:** .NET 10.0 (`MafiaTabletop`, `Game.Domain.Tests`: `net10.0` / `Game.Domain`: `net8.0`), xUnit (**136개 단위 테스트**)
- **네트워크:** Godot `MultiplayerAPI` + `ENetMultiplayerPeer` (P2P 리슨 서버)

```text
.
├── MafiaTabletop.sln                  # 전체 솔루션 (Domain / Tests / Godot)
├── AGENTS.md                          # 프로젝트 아키텍처·규칙 불변 조건 명세
├── docs/
│   ├── ART_ASSET_SPEC.md              # 2D PNG 아트·폰트 드롭인 규격서
│   └── AUDIO_ASSET_SPEC.md            # BGM/SFX 오디오 드롭인 규격서
├── scripts/
│   ├── preprocess_art_assets.py       # 2D 카툰 PNG 외곽 Flood-Fill 투명화·리사이즈 도구
│   └── run_e2e_scenarios.ps1          # 5~7인 멀티 인스턴스 E2E 자동 검증·녹화 스크립트
├── src/Game.Domain/                   # 순수 C# 도메인 로직 (Godot 참조 없음)
│   ├── Communication/                 # ChatRoutingPolicy, QuickPingPolicy
│   ├── Resolution/                    # NightActionResolver, DistortionRule, DayVoteResolver, WinConditionEvaluator
│   ├── Roles/                         # RoleId, Faction, PlayerRoleState, RolePresetTable, CustomRoleSetup, RoleSetupValidator
│   └── Timing/                        # MatchTimerConfig, EarlyVoteSkipPolicy
├── tests/Game.Domain.Tests/           # xUnit 단위 테스트 (136개)
└── godot/                             # Godot 4.8 .NET 프로젝트
    ├── project.godot                  # 메인 씬 및 1280x720 canvas_items 스케일링 설정
    ├── MafiaTabletop.csproj
    ├── Assets/
    │   ├── Art/                       # 20종 RGBA PNG (Skins 8, Roles 7, Tables 2, Cards 3) + SVG 폴백
    │   ├── Audio/                     # BGM/SFX 드롭인 폴더 안내
    │   └── Fonts/                     # SIL OFL 한글 게임 폰트 (display_font.ttf, body_font.ttf)
    ├── Scenes/Main.tscn               # 최소 부트스트랩 씬 (MainBootstrap 부착)
    └── Scripts/
        ├── Theme/                     # ThemeData, RoleConfig, SkinDefinition, ArtTextureLoader, AudioAssetLoader 등
        ├── Network/                   # GameStateMachine, SessionSecurityBridge, GamePhase
        ├── UI/                        # MainBootstrap, LobbyPanelView, TableHudView, AudioManagerNode, SettingsModalView 등
        └── TestAutomation/            # AutoPlayScenarioRunner (--autoplay CLI 전용)
```

---

## 🚀 로컬 빌드 · 테스트 · 실행 방법

### 1. 솔루션 빌드 및 도메인 단위 테스트
```bash
dotnet build MafiaTabletop.sln
dotnet test MafiaTabletop.sln
```
- `Game.Domain` 핵심 규칙(밤 행동 판정, 점박이 물범 왜곡, 낮 투표 동률, 커스텀 직업 검증, 채팅/핑 격리, 타이머·조기 투표 과반) **136개 테스트**를 즉시 검증합니다.

### 2. Godot 4.8 (.NET) 에디터 실행 및 로컬 5인 멀티 테스트
1. **Godot 4.8 (.NET / C# 에디션)**으로 `godot/project.godot`을 엽니다.
2. 상단 메뉴 `Debug` → `Customize Run Instances...`에서 **Enable Multiple Instances**를 켜고 인스턴스 수를 `5`(또는 `7`)로 지정합니다.
3. **F5**로 실행한 뒤, 첫 번째 창에서 `방 만들기`, 나머지 창에서 `방 참가`(`127.0.0.1:7777`)를 눌러 바로 플레이할 수 있습니다.

### 3. E2E 멀티플레이 자동 테스트 실행 (선택)
Windows PowerShell에서 Godot 4.8 (.NET) 실행 파일 경로를 인자 또는 환경변수(`GODOT_EXE`)로 지정해 6개 시나리오를 자동 실행할 수 있습니다.
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\run_e2e_scenarios.ps1 -GodotPath "C:\path\to\Godot_v4.8-stable_mono_win64.exe"
```

---

## 🔤 폰트 라이선스 표기

본 프로젝트의 `godot/Assets/Fonts/`에 포함된 한글 폰트는 모두 **SIL Open Font License 1.1 (OFL)** 기반의 무료 상업용 폰트입니다.
- **제목·배너·카드 헤더 (`display_font.ttf`):** **배달의민족 주아체 (Jua)** — Copyright © Woowahan Brothers Corp., SIL OFL 1.1
- **본문·채팅·설명 (`body_font.ttf`):** **Noto Sans KR** — Copyright © Google LLC, SIL OFL 1.1

커스텀 아트 및 오디오 드롭인 교체 규격은 [docs/ART_ASSET_SPEC.md](docs/ART_ASSET_SPEC.md)와 [docs/AUDIO_ASSET_SPEC.md](docs/AUDIO_ASSET_SPEC.md)를 참고하세요.

---

## 🗺️ 로드맵

- [x] **Phase 1 ~ 2:** 4계층 아키텍처 설계, 물범 7종 도메인 규칙(`Game.Domain`) 및 xUnit 단위 테스트 구축
- [x] **Phase 3 ~ 4:** `Game.Theme` / `Game.Network` 상태 머신·보안 브리지 및 Passive View UI 부트스트랩
- [x] **Phase 5:** 커스텀 직업 수량, 물범 스킨 8종, 채널 격리 채팅/퀵 핑, 2D 원형 테이블 UI 전면 개편 및 E2E 파이프라인 구축
- [x] **Phase 6:** 2종 라이브 2D 셰이더 무대 테마, 20종 카툰 PNG 누끼·드롭인, OFL 한글 폰트, 최종 비주얼 폴리싱
- [x] **Phase 7-1:** BGM/SFX 오디오 시스템(`Master`/`BGM`/`SFX`/`Voice` 버스 + 크로스페이드), 실전 타이머(낮 5분 / 밤 2분), 과반 조기 투표, 설정 모달(`user://settings.cfg`)
- [ ] **Phase 7-2 (예정):** 인게임 음성 채팅 (`Voice` 버스 연동 · 마이크 입력/VAD/PTT · 낮/밤 포식자/관전 채널 격리 음성 라우팅)
- [ ] **Phase 8 (예정):** Steamworks / 릴레이 P2P 로비 확장 및 배포 패키징
