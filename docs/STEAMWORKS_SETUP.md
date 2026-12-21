# Steamworks 릴레이 설정 및 Phase 8-2 온라인 테스트 가이드

> **현재 상태 (Phase 8-2 통합 정리 기준):**
> - 듀얼 전송 계층(`ENetSessionTransport` + `SteamSessionTransport`), 6자리 방 코드 정책(`RoomCodePolicy`), 런타임 안전 동적 어댑터(`SteamRuntimeBridge`)가 **Godot 4.8 + GodotSteam v4.24 GDExtension** 기준으로 1:1 점검·정합화되어 있습니다.
> - **로컬 1인 검증 완료 범위:** Godot 4.8 에디터에서 Steam 초기화(`AppID 480`), `SteamMultiplayerPeer` 로드, HOST 방 생성 및 6자리 방 코드 발급(에러 0건), GodotSteam 미설치/`--autoplay` 환경의 `ENet` 안전 폴백.
> - **2번째 PC 실전 검증 대기 범위:** 별도 PC의 2번째 Steam 계정으로 6자리 방 코드 입장, 친구 초대 수락(`join_requested` / `+connect_lobby`), 공개 로비 조회 입장, Steam 릴레이 음성 채팅 송수신은 아래 체크리스트로 실전 확인이 필요합니다.

---

## 1. Godot 4.8 에디터에서 GodotSteam v4.24+ 설치 절차

공개 저장소에는 대용량 플랫폼 바이너리가 포함되지 않으므로, 새 개발 환경에서는 아래 순서로 설치합니다.

1. Godot 4.8 (.NET) 에디터에서 `godot/project.godot`을 엽니다.
2. 상단 **AssetLib** 탭에서 `GodotSteam` GDExtension(v4.24 이상, `Steam` 싱글톤 + `SteamMultiplayerPeer` 포함)을 검색해 다운로드·설치합니다.
   - 설치 경로:
     ```text
     godot/
       addons/
         godotsteam/
           godotsteam.gdextension
           win64/ (libgodotsteam*.dll, steam_api64.dll)
           linux64/ / osx/ / ...
     ```
3. 에디터 상단 **프로젝트 → 현재 프로젝트 다시 불러오기**를 실행해 GDExtension을 로드합니다.
4. **프로젝트 → 프로젝트 설정 → (우측 상단 `고급 설정` ON) → Steam → Initialization → App Data → `app_id`**를 개발 테스트용 `480`으로 설정합니다(`godot/project.godot`의 `[steam] initialization/app_data/app_id=480`).
5. Steam 클라이언트가 로그인·실행된 상태에서 F5로 실행하면 로비 상단 연결 모드가 자동으로 `🌐 Steam 릴레이`로 선택되고 `Steam 릴레이 사용 가능 (<Steam 닉네임> · AppID 480)`이 표시됩니다.

---

## 2. Steam AppID 해석 우선순위 (개발 `480` vs 정식 출시 교체 필수)

`SteamRuntimeBridge.ResolveConfiguredAppId()`는 아래 우선순위로 AppID를 읽습니다:

1. 환경 변수: `SEAL_MAFIA_STEAM_APP_ID`
2. 설정 파일: `user://steam_config.cfg` 또는 `res://steam_config.cfg`
   ```ini
   [steam]
   app_id=480
   ```
3. 프로젝트 설정: `godot/project.godot`의 `steam/initialization/app_data/app_id`
4. 코드 기본값 (`SteamRuntimeBridge.DevelopmentFallbackAppId`): **`480` (Spacewar 개발 테스트용)**

### 정식 출시 전 필수 체크
- 실제 Steam 출시 전 반드시 `project.godot`의 `steam/initialization/app_data/app_id`, `SteamRuntimeBridge.DevelopmentFallbackAppId`, 또는 배포용 `steam_config.cfg`를 **물범마피아 정식 Steam AppID**로 교체해야 합니다.
- 에디터/로컬 외부 실행 테스트용으로 둔 `steam_appid.txt`는 정식 Steam 배포 패키지에 포함하지 않습니다.

---

## 3. `.gitignore` 공개 저장소 바이너리 제외 정책

루트 `.gitignore`에 아래 항목이 제외되어 있어, 로컬에 설치한 GodotSteam 바이너리가 Git 추적이나 공개 저장소에 유출되지 않습니다:

- `godot/addons/godotsteam/` (GodotSteam v4.24+ 멀티플랫폼 `.dll` / `.so` / `.dylib` 및 `steam_api64.dll` 전체)
- `steam_appid.txt`, `godot/steam_appid.txt`, `godot/steam_config.cfg` (로컬 개발용 AppID 오버라이드 파일)
- `steam_api.dll`, `steam_api64.dll`, `libsteam_api.so`, `libsteam_api.dylib` (루트/출력 폴더 내 재배포 제한 SDK 바이너리)

> **참고:** `.gitignore`는 Git 추적에서만 제외하며, 로컬 디스크의 `godot/addons/godotsteam/` 파일은 삭제하지 않습니다.

---

## 4. 표준 Export 템플릿 내보내기 및 오버레이 주의사항

1. **표준 Godot 4.8 (.NET) Export 템플릿 사용 가능:** GodotSteam GDExtension은 커스텀 엔진 빌드가 아닌 GDExtension 방식이므로 Godot 4.8 공식 표준 Export 템플릿으로 Windows/macOS/Linux 빌드를 내보낼 수 있습니다.
2. **DLL 동봉 확인:** `godotsteam.gdextension`의 `[dependencies]` 섹션에 `steam_api64.dll` 등이 매핑되어 있으나, Windows 64비트 내보내기 후 실행 파일과 같은 폴더에 `libgodotsteam.windows.template_release.x86_64.dll` 및 `steam_api64.dll`이 정상 포함되었는지 반드시 확인하세요.
3. **Steam 오버레이 동작 안내 (GodotSteam 알려진 이슈):** Godot 에디터(F5)에서 직접 실행할 때는 Steam 오버레이(친구 초대창)가 표시되지 않을 수 있습니다. 친구 초대 오버레이 및 초대 수락(`join_requested` / `+connect_lobby`)은 **내보낸 실행 파일을 Steam 클라이언트에서 실행(또는 비-Steam 게임 등록/AppID 실행)**한 환경에서 테스트하세요.
4. **로컬 실행 테스트:** Steam 클라이언트 외부에서 내보낸 `.exe`를 직접 실행해 480 테스트를 할 때는 실행 파일과 같은 폴더에 `480`이 적힌 `steam_appid.txt`를 임시 배치해야 합니다.

---

## 5. 방 코드 · 로비 메타데이터 규약 (`RoomCodePolicy`)

| 메타데이터 키 | 예시 값 | 용도 |
| --- | --- | --- |
| `game` | `seal_mafia` | 다른 Spacewar(480) 테스트 로비와 완전 격리 |
| `version` | `0.8.1` | Major.Minor 프로토콜 버전 호환성 검증 |
| `room_code` | `K7MP9X` | 혼동 문자(`0, O, 1, I, L`) 제외 6자리 대문자 방 코드 |
| `visibility` | `code_only` / `friends_only` / `public` | 공개 로비 브라우저 필터링 기준 |
| `theme` | `arctic` / `aquarium` | 방장 테마 전환 시 실시간 메타데이터 동기화 |
| `host_name` | `호스트_물범` | 공개 로비 목록 방장 표시 이름 |

> **설계 참고 (`CodeOnly` 검색 방식):** Steamworks의 `requestLobbyList`는 `Private` 타입 로비를 반환하지 않으므로, `CodeOnly` 방은 Steam 레벨에서 검색 가능한 타입으로 생성하되 `visibility="code_only"` 메타데이터를 부여해 공개 방 목록(`visibility="public"` 필터)에서는 숨기고 6자리 방 코드 직접 검색 시에만 조회되도록 설계했습니다.

---

## 6. 2번째 Steam 계정(타 PC) 실전 온라인 릴레이 체크리스트

1. **사전 조건:** 두 PC 모두 서로 다른 Steam 계정으로 로그인 + 동일 버전 빌드(GodotSteam v4.24+ 포함) 실행.
2. **연결 모드 자동 감지 및 닉네임 확인:**
   - 로비 접속 전 화면에서 `🌐 Steam 릴레이`가 자동 선택되고, 닉네임 입력란이 비어 있으면 Steam 페르소나 닉네임이 기본값으로 채워지는지 확인.
3. **방 생성 및 입장 후 UI 전환:**
   - PC A(Host): 공개 범위 `비공개 코드` → `Steam 방 만들기` → 상단 모드 전환 바가 숨겨지고 로비 상단에 `🌐 Steam · XXX-XXX` + `📋 코드 복사` + `👥 친구 초대` + `나가기` 바가 깔끔히 표시되는지 확인.
4. **6자리 방 코드 입장 (NAT 통과 Valve SDR 릴레이):**
   - PC B(Client): 소문자/하이픈 포함 코드 입력(예: `k7m-p9x`) → `코드 참가` → 포트포워딩 없이 로비 입장, 스킨 8종·테마·타이머·채팅 동기화 확인.
5. **Steam 친구 초대 오버레이 & `+connect_lobby` 실행 인자:**
   - PC A에서 `👥 친구 초대` 클릭 → PC B 초대 수락 시 실행 중이면 `join_requested`, 미실행 상태면 `+connect_lobby <lobby_id>` 인자로 자동 입장되는지 확인.
6. **방 퇴장·재생성 정리:**
   - 양쪽에서 `나가기` 클릭 시 접속 전 모드 전환 바가 복구되고, 곧바로 새 방 생성 또는 재참가 시 이전 방 코드/상태가 남지 않는지 확인.
7. **음성 채팅 & 보안 격리 점검:**
   - Steam 릴레이 상에서 `PTT [V]` / `VAD` 음성 송수신, 낮 전체 음성, 밤 포식자 음성 밀담(시민/점박이 물범 비노출), `TrueRole` 은닉이 ENet과 동일하게 동작하는지 확인.
