# 물범마피아 (Seal Mafia) — 2D 아트 및 폰트 에셋 드롭인 규격서 (`ART_ASSET_SPEC.md`)

`godot/Scripts/Theme/ArtTextureLoader.cs`는 아래 경로에 `.png`(또는 폰트 `.ttf`/`.otf`) 파일이 존재하면 **코드 수정 없이 자동으로 최우선 로드**하며, 축소 창에서도 선명하게 보이도록 `Mipmap` 생성 및 `LinearWithMipmaps` 필터링, 비율 보존(`IgnoreSize` + `KeepAspectCentered`)을 적용합니다.  
파일이 아직 없는 슬롯은 기존 SVG 또는 프로시저럴 그래픽으로 자동 폴백됩니다.

---

## 1. 물범 스킨 8종 (`godot/Assets/Art/Skins/`)

| 파일 경로 | 스킨 ID | 명칭 | 권장 해상도 | 포맷 / 투명 배경 | 구도 및 디자인 가이드 |
| --- | :---: | --- | :---: | :---: | --- |
| `godot/Assets/Art/Skins/seal_skin_0.png` | `0` | 기본 하프 | `512 × 512` | PNG (RGBA 투명) | 정면 상반신/전신, 하단 중앙 여백 8~10%, 굵은 외곽선, 포근한 흰 털 |
| `godot/Assets/Art/Skins/seal_skin_1.png` | `1` | 비니 | `512 × 512` | PNG (RGBA 투명) | 빨간 털 비니 + 방울, 표정 선명하게 |
| `godot/Assets/Art/Skins/seal_skin_2.png` | `2` | 선글라스 | `512 × 512` | PNG (RGBA 투명) | 쿨한 블랙 선글라스 + 반사광 하이라이트 |
| `godot/Assets/Art/Skins/seal_skin_3.png` | `3` | 왕관 | `512 × 512` | PNG (RGBA 투명) | 황금 왕관 + 보석 포인트, 상단 여백 유지 |
| `godot/Assets/Art/Skins/seal_skin_4.png` | `4` | 목도리 | `512 × 512` | PNG (RGBA 투명) | 초록·화이트 스트라이프 니트 목도리 |
| `godot/Assets/Art/Skins/seal_skin_5.png` | `5` | 스노클 | `512 × 512` | PNG (RGBA 투명) | 하늘색 물안경 + 노란 스노클 튜브 |
| `godot/Assets/Art/Skins/seal_skin_6.png` | `6` | 양동이 | `512 × 512` | PNG (RGBA 투명) | 머리 위 철제 생선 양동이 모자 |
| `godot/Assets/Art/Skins/seal_skin_7.png` | `7` | 고등어 모자 | `512 × 512` | PNG (RGBA 투명) | 파란 줄무늬 신선한 고등어를 얹은 코믹 모자 |

> **팁:** 8종 모두 캐릭터 발끝(하단 기준선)과 얼굴 크기를 동일 비율로 맞추면 테이블 위 숨쉬기(`Tween`)와 로비 4×2 정사각형 타일이 균일하게 정렬됩니다.

---

## 2. 확정 7종 역할 배지 아이콘 (`godot/Assets/Art/Roles/`)

| 파일 경로 | `RoleId` | 물범 명칭 | 진영 | 권장 해상도 | 포맷 / 투명 배경 | 디자인 포인트 |
| --- | --- | --- | :---: | :---: | :---: | --- |
| `godot/Assets/Art/Roles/role_citizen.png` | `Citizen` | 물범 | 시민 | `256 × 256` | PNG (RGBA 투명) | 얼음 결정 / 마을 방패 배지 (시안·블루) |
| `godot/Assets/Art/Roles/role_investigator.png` | `Investigator` | 바이칼 물범 | 시민 | `256 × 256` | PNG (RGBA 투명) | 돋보기 + 발자국 추적 엠블럼 (민트·청록) |
| `godot/Assets/Art/Roles/role_doctor.png` | `Doctor` | 하프 물범 | 시민 | `256 × 256` | PNG (RGBA 투명) | 하트/방패 + 십자 보호 엠블럼 (에메랄드) |
| `godot/Assets/Art/Roles/role_police.png` | `Police` | 코끼리 물범 | 시민 | `256 × 256` | PNG (RGBA 투명) | 황금 보안관 별 배지 (네이비·골드) |
| `godot/Assets/Art/Roles/role_mafia.png` | `Mafia` | 범고래 | 포식자 | `256 × 256` | PNG (RGBA 투명) | 범고래 등지느러미 / 날카로운 이빨 (크림슨) |
| `godot/Assets/Art/Roles/role_blocker.png` | `Blocker` | 레오파드 물범 | 포식자 | `256 × 256` | PNG (RGBA 투명) | 자물쇠 / 빙결 사슬 차단 심볼 (마젠타·퍼플) |
| `godot/Assets/Art/Roles/role_insane.png` | `Insane` | 점박이 물범 | 시민(변수) | `256 × 256` | PNG (RGBA 투명) | 소용돌이 물음표 / 엉뚱한 가면 (바이올렛·골드) |

---

## 3. 중앙 원형 테이블 탑 (`godot/Assets/Art/Tables/`)

| 파일 경로 | 테마 ID | 무대명 | 권장 해상도 | 포맷 / 투명 배경 | 구도 및 디자인 가이드 |
| --- | :---: | --- | :---: | :---: | --- |
| `godot/Assets/Art/Tables/table_arctic.png` | `arctic` | 북극 유빙 마을 | `1280 × 840` (약 `3:2` 타원) | PNG (RGBA 투명) | 탑다운~약간 기울어진 2.5D 시점의 두꺼운 원형 유빙. 입체 얼음 단면 두께·균열 하이라이트 포함, 중앙 텍스트 영역은 밝고 깨끗하게 비워둘 것 |
| `godot/Assets/Art/Tables/table_aquarium.png` | `aquarium` | 탈출! 아쿠아리움 | `1280 × 840` (약 `3:2` 타원) | PNG (RGBA 투명) | 밝은 코랄·노랑·시안 튜브 테두리가 감싸는 원형 수족관 플로트/부표 플랫폼. 중앙은 밝은 크림/아쿠아 톤으로 텍스트 가독성 확보 |

> **참고:** PNG 외곽은 반드시 투명 배경(알파 0)이어야 뒤쪽 실시간 2D 물결·광선·기포·오로라 셰이더와 자연스럽게 합성됩니다.

---

## 4. 보드게임 직업 카드 프레임 (`godot/Assets/Art/Cards/`)

| 파일 경로 | 대상 | 권장 해상도 | 포맷 / 투명 배경 | 용도 및 디자인 가이드 |
| --- | --- | :---: | :---: | --- |
| `godot/Assets/Art/Cards/card_frame_citizen.png` | 시민 진영 (`Citizen`, `Investigator`, `Doctor`, `Police`) | `512 × 640` (또는 `640 × 440` 가로형) | PNG (RGBA 투명) | 빙하 블루·골드 보드게임 테두리 장식 카드. 중앙 내부는 반투명 어두운 네이비 또는 아이콘·텍스트가 잘 읽히는 저채도 영역 유지 |
| `godot/Assets/Art/Cards/card_frame_predator.png` | 포식자 진영 (`Mafia`, `Blocker`) | `512 × 640` (또는 `640 × 440` 가로형) | PNG (RGBA 투명) | 크림슨·다크와인·황금 뿔/파도 장식 프레임. 위압감 있는 포식자 카드 분위기 |
| `godot/Assets/Art/Cards/card_frame_insane.png` | 변수 역할 (`Insane`, 결과 공개 반전 카드) | `512 × 640` (또는 `640 × 440` 가로형) | PNG (RGBA 투명) | 바이올렛·네온민트·황금 별/소용돌이 반전 카드 프레임 |

> **적용 위치:** `RoleAssign` 중앙 플립 카드, 하단 내 직업 카드, `Result` 페이즈 테이블 위 전체 실제 직업(`TrueRole`) 플립 공개 카드에 자동 적용됩니다.

---

## 5. 커스텀 게임 폰트 (`godot/Assets/Fonts/`)

| 파일 경로 | 용도 | 권장 무료 폰트 (SIL OFL 1.1) |
| --- | --- | --- |
| `godot/Assets/Fonts/display_font.ttf` *(또는 `.otf`)* | 타이틀, 중앙 페이즈 배너, 원형 테이블 엠블럼, 직업 카드 제목 | **Jua (배달의민족 주아체)**, **Do Hyeon** 등 둥근 파티 게임 서체 |
| `godot/Assets/Fonts/body_font.ttf` *(또는 `.otf`)* | 말풍선, 채팅 피드, 닉네임 명찰, 직업 설명, 안내 문구 | **Pretendard SemiBold/Bold**, **Noto Sans KR SemiBold** |

---

## 6. 드롭인 적용 절차
1. 위 표의 경로에 `.png` / `.ttf` 파일을 복사합니다(기존 `.svg`는 삭제하지 않아도 `.png`가 자동 우선 로드됩니다).
2. Godot 에디터를 열거나 `scripts/run_e2e_scenarios.ps1`을 실행하면 즉시 반영됩니다.
3. 모든 이미지는 **RGBA 32-bit PNG, sRGB, 투명 배경(알파 채널 포함)**으로 저장하는 것을 권장합니다.
