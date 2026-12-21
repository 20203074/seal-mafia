# 🦭 물범마피아 (Seal Mafia)

**Godot 4.8 (.NET / C#)** 기반의 **2D 원형 테이블 탑 사회적 추론 파티 게임**입니다.  
최소 **5인 ~ 최대 12인**이 둥근 유빙/수조 원탁에 둘러앉아, 밤에는 각 물범의 고유 능력과 야간 음성·텍스트 밀담으로 심리전을 펼치고 낮에는 인게임 음성 채팅, 말풍선 채팅, 퀵 핑, 처형 투표로 포식자 진영을 찾아냅니다.

---

## ✨ 핵심 특징 (Phase 1 ~ Phase 8-2 구현 완료)

### 1. 4계층 클린 아키텍처
모든 로직과 뷰의 의존성을 4개 계층으로 엄격히 분리해 순수 도메인 테스트 가능성, 보안 경계, 테마·네트워크 확장성을 확보했습니다.
- **`Game.Domain` (`src/Game.Domain/`, 순수 C# · Godot 참조 0건):** 역할 상태, 밤 행동 판정 파이프라인, 정보 왜곡 규칙, 낮 투표 집계, 승리 조건, 커스텀 직업 조합 검증, 채팅/핑 보안 라우팅, 경기 타이머·조기 투표 정책, 음성 채널 라우팅·순수 C# IMA-ADPCM 코덱, 6자리 방 코드·세션 프로토콜 정책
- **`Game.Theme` (`godot/Scripts/Theme/`):** `ThemeData` / `RoleConfig` / `SkinDefinition` 리소스, PNG·폰트·오디오 드롭인 로더 및 따뜻한 보드게임 프로시저럴 오디오 폴백 합성
- **`Game.Network` (`godot/Scripts/Network/`):** Godot `MultiplayerAPI` 위 듀얼 전송 계층(`ENetSessionTransport` + 런타임 안전 `SteamSessionTransport`/`SteamRuntimeBridge`), Host(Peer ID 1) 권위 상태 머신(`Lobby` → `RoleAssign` → `Night` → `DayDiscussion` → `DayVote` → `Result`), 보안 RPC 브리지 및 Host 권위 음성 프레임 릴레이
- **`Game.UI` (`godot/Scripts/UI/`):** 게임 판정 로직을 갖지 않는 수동 뷰(Passive View) — 입장 전/후 분리 로비, 원형 테이블 탑, 좌석 지목 화살표, 실시간 발화 링, 충돌 회피 말풍선·핑 오버레이, 2D 셰이더 무대 배경, 2탭 설정 모달, 로컬 오디오/음성 매니저

### 2. 서버 권위 보안 모델 (`TrueRole` 은닉 & 텍스트·음성 채널 격리)
- 실제 직업(`TrueRole`)은 **Host(Peer ID 1) 메모리에만 보관**됩니다.
- 경기 진행 중 클라이언트에는 `RpcId`를 통해 본인의 **`DisplayRole`**과 **개별 밤 결과**만 1:1 전송하며, 전체 `TrueRole`은 오직 게임 종료(`Result`) 확정 시 테이블 위 카드 플립으로 공개합니다.
- **텍스트 & 음성 채널 완전 격리 (`ChatRoutingPolicy` / `VoiceRoutingPolicy`):**
  - **낮 (`DayDiscussion` / `DayVote`):** 생존자 텍스트·음성은 전체 전달, 탈락자는 탈락자끼리만 소통하는 `[관전]` 채널(`SpectatorOnly`)로 격리
  - **밤 (`Night`):** 생존한 포식자 진영(`Mafia`, `Blocker`)끼리만 `[포식자 밀담]` 텍스트 및 야간 음성 밀담(`PredatorNightWhisper`, 로비에서 ON/OFF 설정 가능) 허용. 일반 시민 및 점박이 물범(`Insane`)에게는 음성 패킷, 발화 링 신호, 관련 효과음(SFX) 모두 **0건** 도달
  - **오발(Hot-Mic) 방지:** `Night → DayDiscussion` / `DayVote` 전환 직후 **`1.0초` 자동 송신 차단(Grace Cutoff)** 적용

### 3. 물범 세계관 7종 역할 & 점박이 물범 착각 메커니즘

| 진영 | 역할 (`RoleId`) | 물범 명칭 | 능력 및 규칙 |
| :---: | --- | --- | --- |
| 시민 | `Citizen` | **물범** | 밤 행동 없음. 낮 토론·음성/채팅·퀵 핑·투표로 포식자 추리 |
| 시민 | `Investigator` | **바이칼 물범** | 생존자 1명이 해당 밤에 누구를 방문했는지 추적 |
| 시민 | `Doctor` | **하프 물범** | 생존자 1명을 포식자 습격(`Kill`)으로부터 보호 |
| 시민 | `Police` | **코끼리 물범** | 생존자 1명의 소속 진영(`Citizen` vs `Predator`) 판별 |
| 포식자 | `Mafia` | **범고래** | 밤마다 생존자 1명 습격 (2명 이상이어도 진영 전체에서 밤당 1명만 확정 처치) |
| 포식자 | `Blocker` | **레오파드 물범** | 생존자 1명의 밤 행동을 가로막아 능력 무효화(`Blocked`) |
| 시민(변수) | `Insane` | **점박이 물범** | 실제 능력 없음. 시작 시 시민 특수직 3종(`Investigator`/`Doctor`/`Police`) 중 하나로 `DisplayRole`을 위장 배정받으며, `DistortionRule`에 따라 **왜곡된 가짜 결과**(경찰: 반대 진영, 조사관: 무작위 생존자 방문, 의사: UI상 보호 완료지만 실제 보호 미적용)를 수신 (`Blocker` 피격 시 동일하게 `Blocked` 수신) |

- **밤 행동 판정 순서 (`NightActionResolver`):** `Collect` → `Block` → `Protect` → `Kill` → `Investigate & Distort` → `Dispatch`
- **로비 커스텀 직업 구성:** 인원별 권장 프리셋 자동 채우기 + Host의 7종 역할 수량 직접 가감 및 `RoleSetupValidator` 실시간 검증

### 4. 2종 라이브 2D 셰이더 무대 테마 · 8종 카툰 스킨 · 테이블 연출
- **무대 테마 2종 (`arctic` ↔ `aquarium` 실시간 동기화):**
  - **북극 유빙 마을:** 파도·눈송이·심야 오로라 2D 셰이더 + 입체 원형 유빙 테이블
  - **탈출! 아쿠아리움:** 수중 햇빛 광선(God rays)·상승 기포 2D 셰이더 + 원형 플로트 테이블
  - **낮 / 투표 / 밤 조명 전환:** 맑은 낮, 노을빛 처형 투표, 깊은 심야 스포트라이트 비네팅
- **2D 카툰 물범 스킨 8종:** 기본 하프, 비니, 선글라스, 왕관, 목도리, 스노클, 양동이, 고등어 모자 (원형 테이블 좌우 `FlipH` 중앙 응시 정렬)
- **보드게임 카드 & 피드백:** 3:4 진영 프레임 + 상단 원형 진영 메달 + 좌석 간 지목 화살표 + 상호 충돌 회피 말풍선·퀵 핑 + 실시간 발화 링 + `Result` 물범·카드 공존 플립 연출

### 5. 실전 타이머 · 오디오 · 인게임 음성 채팅 · 2탭 설정 모달
- **실전 경기 타이머 (`MatchTimerConfig`):** 기본값 **표준 (`낮 5:00 / 밤 2:00 / 투표 45초`)**, `빠름 (90초/45초/30초)`, `테스트 (30초/20초/20초)` 프리셋 및 Host 미세 조절 실시간 동기화
- **낮 조기 투표 (`EarlyVoteSkipPolicy`):** `DayDiscussion` 중 생존자 과반(`(생존자 / 2) + 1`)이 하단 `투표 바로 시작 (N/M)`에 동의하면 즉시 `DayVote`로 전환
- **BGM / SFX 오디오 시스템:** `Master` 하위 `BGM` / `SFX` / `Voice` 버스 구성, 페이즈·테마별 `0.85초` BGM 크로스페이드, 드롭인(`.ogg`/`.wav`) 우선 로드 및 프로시저럴 WAV 폴백
- **인게임 음성 채팅 (`VoiceChatManagerNode` + `ImaAdpcmCodec`):**
  - 외부 네이티브 DLL 없이 순수 C# **16kHz 모노 4-bit IMA-ADPCM(약 4:1 압축)** 인코딩/디코딩 및 Host 권위 ENet/Steam `Unreliable` 릴레이
  - 음소거된 숨김 캡처 버스(`VoiceCapture`)로 하울링 차단, **`PTT [V]`** / **`VAD`** 입력 방식 전환, 소프트 노이즈 게이트, 피어별 지터 버퍼, 로비 `야간 포식자 음성 밀담 ON/OFF` 토글
- **2탭 인게임 설정 모달 (`ESC` / `⚙ 설정`, `user://settings.cfg` 자동 저장):**
  - **`[🔊 오디오 · 음성]` 탭:** Master/BGM/SFX/Voice 볼륨·음소거, 효과음 미리듣기, `PTT [V]`/`VAD` 및 감도, 마이크 입력 장치 선택, 실시간 입력 레벨 게이지, **`내 목소리 테스트 (코덱 루프백)`**, 참가자별 개별 볼륨/음소거
  - **`[🖥️ 화면 · 방 정보]` 탭:** 창 모드 / 테두리 없는 전체화면, 해상도 프리셋(`1280×720`, `1600×900`, `1920×1080`), 현재 방 연결 정보(`IP:포트` 또는 Steam 6자리 방 코드) 복사

### 6. 듀얼 전송 계층 (`ENet 직접 연결` + `Steamworks 릴레이`)
- **`ISessionTransport` 추상화:** `ENetSessionTransport`(로컬/LAN IP 직접 연결)와 `SteamSessionTransport` / `SteamRuntimeBridge`(GodotSteam v4.24+ GDExtension 런타임 안전 동적 어댑터)를 단일 세션 계층으로 통합했습니다.
- **6자리 방 코드 & 로비 정책 (`RoomCodePolicy`):** 혼동 문자(`0`, `O`, `1`, `I`, `L`) 제외 6자리 대문자 코드, 공개 범위(`비공개 코드` / `친구만` / `공개 로비`), 프로토콜 버전 검증, Steam 초대 실행 인자(`+connect_lobby <lobby_id>`) 파싱을 지원합니다.
- **입장 전/후 로비 UI 분리 & 안전 폴백:**
  - **입장 전:** 상단 `🌐 Steam 릴레이` / `🔌 직접 연결 (LAN · IP)` 전환 바 및 모드별 컨트롤 표시. GodotSteam 미설치·오프라인·`--autoplay` 환경에서는 크래시 없이 `ENet`으로 안전 폴백합니다.
  - **입장 후:** 접속 폼과 모드 전환 바를 숨기고 슬림 상태 바(`🔌 LAN · IP` 또는 `🌐 Steam · XXX-XXX` + `📋 코드 복사` + `👥 친구 초대` + `나가기`)로 전환해 좁은 창에서도 로비 공간을 확보합니다.
- **현재 Steam 릴레이 검증 상태:** Godot 4.8 + GodotSteam v4.24 로컬 1인 초기화(`AppID 480`), HOST 방 생성·6자리 코드 발급, DLL 시그니처/시그널 1:1 정합화까지 완료했으며, 2번째 PC(타 Steam 계정) 온라인 릴레이·초대 수락 실전 검증 체크리스트는 [docs/STEAMWORKS_SETUP.md](docs/STEAMWORKS_SETUP.md)에 정리되어 있습니다.

---

## 🛠️ 기술 스택 및 폴더 구조

- **엔진:** Godot 4.8 (.NET / C#, `Godot.NET.Sdk/4.8.0`)
- **런타임 & 테스트:** .NET 10.0 (`MafiaTabletop`, `Game.Domain.Tests`: `net10.0` / `Game.Domain`: `net8.0`), xUnit (**207개 단위 테스트**)
- **네트워크:** Godot `MultiplayerAPI` + 듀얼 전송 계층 (`ENetMultiplayerPeer` / `SteamMultiplayerPeer` 런타임 동적 어댑터)

```text
.
├── MafiaTabletop.sln                  # 전체 솔루션 (Domain / Tests / Godot)
├── AGENTS.md                          # 프로젝트 아키텍처·규칙 불변 조건 명세
├── docs/
│   ├── ART_ASSET_SPEC.md              # 2D PNG 아트·폰트 드롭인 규격서
│   ├── AUDIO_ASSET_SPEC.md            # BGM/SFX 오디오 드롭인 규격서
│   └── STEAMWORKS_SETUP.md            # GodotSteam v4.24+ 설치·Export·2PC 실전 테스트 가이드
├── scripts/
│   ├── preprocess_art_assets.py       # 2D 카툰 PNG 외곽 Flood-Fill 투명화·리사이즈 도구
│   ├── run_live_2p_audio_test.ps1     # 2인 창 실전 청음·마이크 테스트 원클릭 런처
│   └── run_e2e_scenarios.ps1          # 5~7인 멀티 인스턴스 E2E 자동 검증·녹화 스크립트
├── src/Game.Domain/                   # 순수 C# 도메인 로직 (Godot 참조 없음)
│   ├── Communication/                 # ChatRoutingPolicy, QuickPingPolicy
│   ├── Resolution/                    # NightActionResolver, DistortionRule, DayVoteResolver, WinConditionEvaluator
│   ├── Roles/                         # RoleId, Faction, PlayerRoleState, RolePresetTable, CustomRoleSetup, RoleSetupValidator
│   ├── Session/                       # RoomCodePolicy, SessionTransportTypes (NetworkBackendKind, RoomVisibility)
│   ├── Timing/                        # MatchTimerConfig, EarlyVoteSkipPolicy
│   └── Voice/                         # VoiceRoutingPolicy, ImaAdpcmCodec
├── tests/Game.Domain.Tests/           # xUnit 단위 테스트 (207개)
└── godot/                             # Godot 4.8 .NET 프로젝트
    ├── project.godot                  # 메인 씬, 1280x720 스케일링, audio/driver/enable_input, Steam AppID 설정
    ├── MafiaTabletop.csproj
    ├── Assets/
    │   ├── Art/                       # 20종 RGBA PNG (Skins 8, Roles 7, Tables 2, Cards 3) + SVG 폴백
    │   ├── Audio/                     # BGM/SFX 드롭인 폴더 안내
    │   └── Fonts/                     # SIL OFL 한글 게임 폰트 (display_font.ttf, body_font.ttf)
    ├── Scenes/Main.tscn               # 최소 부트스트랩 씬 (MainBootstrap 부착)
    └── Scripts/
        ├── Theme/                     # ThemeData, RoleConfig, SkinDefinition, ArtTextureLoader, AudioAssetLoader 등
        ├── Network/                   # GameStateMachine, SessionSecurityBridge, ISessionTransport, ENet/Steam Transport 등
        ├── UI/                        # MainBootstrap, LobbyPanelView, TableHudView, AudioManagerNode, VoiceChatManagerNode, SettingsModalView 등
        └── TestAutomation/            # AutoPlayScenarioRunner (--autoplay CLI 전용)
```

---

## 🚀 로컬 빌드 · 테스트 · 실행 방법

### 1. 솔루션 빌드 및 도메인 단위 테스트
```bash
dotnet build MafiaTabletop.sln
dotnet test MafiaTabletop.sln
```
- `Game.Domain` 핵심 규칙(밤 행동 판정, 점박이 물범 왜곡, 낮 투표 동률, 커스텀 직업 검증, 채팅/핑 격리, 타이머·조기 투표 과반, 음성 라우팅·Hot-Mic 차단·IMA-ADPCM 코덱, 6자리 방 코드·`+connect_lobby` 파싱) **207개 테스트**를 즉시 검증합니다.

### 2. Godot 4.8 (.NET) 에디터 실행 및 로컬 5인 멀티 테스트
1. **Godot 4.8 (.NET / C# 에디션)**으로 `godot/project.godot`을 엽니다.
2. *(선택 — Steam 릴레이 활성화 시)* 공개 저장소에는 대용량 플랫폼 바이너리(`.gitignore`의 `godot/addons/godotsteam/`)가 제외되어 있으므로, Steam 릴레이를 사용하려면 [docs/STEAMWORKS_SETUP.md](docs/STEAMWORKS_SETUP.md)에 따라 AssetLib에서 `GodotSteam` v4.24+를 설치하세요. 미설치 상태에서도 로컬/LAN `ENet` 모드로 모든 게임 기능을 정상 플레이할 수 있습니다.
3. 상단 메뉴 `Debug` → `Customize Run Instances...`에서 **Enable Multiple Instances**를 켜고 인스턴스 수를 `5`(또는 `7`)로 지정합니다.
4. **F5**로 실행한 뒤, 첫 번째 창에서 `방 만들기`, 나머지 창에서 `방 참가`(`127.0.0.1:7777`)를 눌러 바로 플레이할 수 있습니다.

### 3. 2인 실전 청음 · 마이크 테스트 런처 (선택)
`--autoplay` 없이 실제 BGM/SFX/마이크·음성 채팅이 활성화된 2개 창을 좌우로 실행합니다.
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\run_live_2p_audio_test.ps1 -GodotPath "C:\path\to\Godot_v4.8-stable_mono_win64.exe"
```

### 4. E2E 멀티플레이 자동 테스트 실행 (선택)
Windows PowerShell에서 Godot 4.8 (.NET) 실행 파일 경로를 인자 또는 환경변수(`GODOT_EXE`)로 지정해 6개 시나리오(로비 Steam 탭 폴백·테마 전환, 보안 은닉, 밤 보호/왜곡, 7인 방해·야간 밀담·음성 격리, 투표 동률·시민 승리, 포식자 승리·재시작)를 자동 검증·녹화할 수 있습니다.
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\run_e2e_scenarios.ps1 -GodotPath "C:\path\to\Godot_v4.8-stable_mono_win64.exe"
```

---

## 🔤 폰트 라이선스 및 규격 문서

본 프로젝트의 `godot/Assets/Fonts/`에 포함된 한글 폰트는 모두 **SIL Open Font License 1.1 (OFL)** 기반의 무료 상업용 폰트입니다.
- **제목·배너·카드 헤더 (`display_font.ttf`):** **배달의민족 주아체 (Jua)** — Copyright © Woowahan Brothers Corp., SIL OFL 1.1
- **본문·채팅·설명 (`body_font.ttf`):** **Noto Sans KR** — Copyright © Google LLC, SIL OFL 1.1

상세 규격 및 설정 가이드는 아래 문서를 참고하세요:
- [docs/ART_ASSET_SPEC.md](docs/ART_ASSET_SPEC.md) — 2D PNG 아트 및 폰트 드롭인 규격
- [docs/AUDIO_ASSET_SPEC.md](docs/AUDIO_ASSET_SPEC.md) — BGM/SFX 오디오 드롭인 규격
- [docs/STEAMWORKS_SETUP.md](docs/STEAMWORKS_SETUP.md) — GodotSteam v4.24+ 설치, Export 주의사항 및 2PC 온라인 검증 체크리스트

---

## 🗺️ 로드맵

- [x] **Phase 1 ~ 2:** 4계층 아키텍처 설계, 물범 7종 도메인 규칙(`Game.Domain`) 및 xUnit 단위 테스트 구축
- [x] **Phase 3 ~ 4:** `Game.Theme` / `Game.Network` 상태 머신·보안 브리지 및 Passive View UI 부트스트랩
- [x] **Phase 5:** 커스텀 직업 수량, 물범 스킨 8종, 채널 격리 채팅/퀵 핑, 2D 원형 테이블 UI 전면 개편 및 E2E 파이프라인 구축
- [x] **Phase 6:** 2종 라이브 2D 셰이더 무대 테마, 20종 카툰 PNG 누끼·드롭인, OFL 한글 폰트, 최종 비주얼 폴리싱
- [x] **Phase 7-1:** BGM/SFX 오디오 시스템(`Master`/`BGM`/`SFX`/`Voice` 버스 + 크로스페이드), 실전 타이머(낮 5분 / 밤 2분), 과반 조기 투표, 설정 저장(`user://settings.cfg`)
- [x] **Phase 7-2:** 인게임 음성 채팅 (순수 C# IMA-ADPCM · `PTT [V]`/`VAD` · 낮/밤 포식자 밀담 ON/OFF · 관전 격리 · Hot-Mic 1초 차단 · 발화 링 · 2탭 설정 모달 & 코덱 루프백)
- [x] **Phase 8-1 ~ 8-2:** 듀얼 전송 계층(`ENet` + `Steam` 런타임 안전 어댑터), 6자리 방 코드 정책(`RoomCodePolicy`), GodotSteam v4.24 API 정합화, 로비 입장 전/후 UI 분리 및 `.gitignore` 바이너리 제외
- [ ] **Phase 8-3 / 출시 준비 (예정):** 2번째 PC(타 Steam 계정) 실전 온라인 릴레이·음성·초대 검증, 정식 Steam AppID 교체 및 배포 패키징
