# 오디오 에셋 드롭인 규격서 (`docs/AUDIO_ASSET_SPEC.md`)

`AudioAssetLoader.cs`와 `AudioManagerNode.cs`는 아래 경로에 `.ogg` 또는 `.wav` 음원 파일이 배치되면 **코드 수정 없이 자동으로 우선 로드**합니다.  
파일이 없는 슬롯은 따뜻한 보드게임 톤(마림바·우드블록·하프·신스 패드)의 프로시저럴 WAV 폴백으로 자동 합성·캐싱되어 즉시 재생됩니다.

---

## 1. 오디오 버스 계층 (`AudioServer`)

| 버스 이름 | 출력 대상 (`Send`) | 용도 | 비고 |
| --- | --- | --- | --- |
| `Master` | 출력 장치 | 전체 마스터 볼륨 / 음소거 | 설정 모달 연동 |
| `BGM` | `Master` | 무대 테마·페이즈별 배경음악 (`0.85s` 크로스페이드) | 설정 모달 연동 |
| `SFX` | `Master` | UI·카드 플립·페이즈·핑·투표·승패 효과음 | 최대 8 동시 발음 풀 |
| `Voice` | `Master` | 인게임 음성 채팅 출력 버스 | **Phase 7-2 사전 예약** |

---

## 2. BGM 드롭인 파일 목록 (`godot/Assets/Audio/BGM/`)

- **탐색 우선순위:** `.ogg` → `.wav` → 프로시저럴 WAV 폴백
- **권장 포맷:** OGG Vorbis (Stereo, 44.1 kHz 또는 48 kHz, `-16 ~ -14 LUFS`, 심리스 루프)

| 파일 경로 (확장자 `.ogg` 또는 `.wav`) | 재생 구간 | 분위기 가이드 |
| --- | --- | --- |
| `godot/Assets/Audio/BGM/bgm_lobby_arctic.ogg` | 로비 (`북극 유빙 마을`) | 포근하고 경쾌한 북극 보드게임 테마 |
| `godot/Assets/Audio/BGM/bgm_lobby_aquarium.ogg` | 로비 (`탈출! 아쿠아리움`) | 밝고 청량한 수족관 마림바·칼림바 테마 |
| `godot/Assets/Audio/BGM/bgm_day_arctic.ogg` | 낮 토론 (`북극 유빙 마을`) | 맑은 낮 추리·대화용 리드미컬 루프 |
| `godot/Assets/Audio/BGM/bgm_day_aquarium.ogg` | 낮 토론 (`탈출! 아쿠아리움`) | 산뜻한 수조 햇빛 느낌의 낮 토론 루프 |
| `godot/Assets/Audio/BGM/bgm_vote.ogg` | 낮 처형 투표 (`DayVote`) | 긴장감 있는 목재 펄스·리듬 루프 |
| `godot/Assets/Audio/BGM/bgm_night.ogg` | 밤 행동 (`Night`) | 깊고 은밀한 심야 미스터리 앰비언트 |
| `godot/Assets/Audio/BGM/bgm_result_citizen.ogg` | 결과 (`CitizenWin`) | 시민 승리 후 잔잔한 축하 마무리 루프 |
| `godot/Assets/Audio/BGM/bgm_result_predator.ogg` | 결과 (`PredatorWin`) | 포식자 승리 후 여운 있는 심해 엔딩 루프 |

---

## 3. SFX 드롭인 파일 목록 (`godot/Assets/Audio/SFX/`)

- **탐색 우선순위:** `.ogg` → `.wav` → 프로시저럴 WAV 폴백
- **권장 포맷:** WAV (16-bit PCM, 44.1/48 kHz) 또는 OGG Vorbis, 짧은 단발성(`0.08~0.9초`, `-12 ~ -10 LUFS`, 루프 비활성화)

| 파일 경로 (확장자 `.ogg` 또는 `.wav`) | 트리거 이벤트 | 보안 격리 비고 |
| --- | --- | --- |
| `godot/Assets/Audio/SFX/sfx_ui_click.wav` | 공통 UI 버튼 클릭 | 로컬 UI 전용 |
| `godot/Assets/Audio/SFX/sfx_skin_select.wav` | 로비 물범 스킨 변경 | 로컬 UI 전용 |
| `godot/Assets/Audio/SFX/sfx_theme_switch.wav` | 무대 테마 전환 (`arctic ↔ aquarium`) | 공개 테마 변경 시 |
| `godot/Assets/Audio/SFX/sfx_card_flip.wav` | `RoleAssign` 본인 직업 카드 플립 | 본인 수신 시 1회 |
| `godot/Assets/Audio/SFX/sfx_phase_night.wav` | 밤 페이즈 전환 차임 | 공개 페이즈 전환 |
| `godot/Assets/Audio/SFX/sfx_phase_day.wav` | 낮 토론 전환 차임 / 효과음 미리듣기 | 공개 페이즈 전환 |
| `godot/Assets/Audio/SFX/sfx_phase_vote.wav` | 처형 투표 전환 차임 | 공개 페이즈 전환 |
| `godot/Assets/Audio/SFX/sfx_night_target.wav` | **내** 밤 능력 대상 클릭 확인 | **로컬 클릭 전용 (타인 밤 행동 시 무음)** |
| `godot/Assets/Audio/SFX/sfx_vote_submit.wav` | 낮 투표 대상 클릭 또는 기권 제출 | 로컬 제출 전용 |
| `godot/Assets/Audio/SFX/sfx_ping_suspect.wav` | `의심!` 퀵 핑 경고음 | 공개 브로드캐스트 |
| `godot/Assets/Audio/SFX/sfx_ping_chat.wav` | 일반 핑 / 채팅 말풍선 팝 | **수신 권한 있는 채널에서만 재생** |
| `godot/Assets/Audio/SFX/sfx_early_skip.wav` | 낮 토론 `투표 바로 시작` 동의 증가 | 공개 동의 브로드캐스트 |
| `godot/Assets/Audio/SFX/sfx_countdown_tick.wav` | 남은 시간 10초~1초 카운트다운 틱 | 공개 타이머 연동 |
| `godot/Assets/Audio/SFX/sfx_elimination.wav` | 밤 습격 탈락 / 낮 투표 처형 연출 | 공개 리포트 수신 시 |
| `godot/Assets/Audio/SFX/sfx_victory.wav` | 본인 진영 승리 팡파르 스팅어 | `Result` 확정 시 |
| `godot/Assets/Audio/SFX/sfx_defeat.wav` | 본인 진영 패배 스팅어 | `Result` 확정 시 |
