# 커스텀 한글 게임 폰트 드롭인 안내 (SIL OFL 상업용 무료 폰트)

이 폴더(`godot/Assets/Fonts/`)에 아래 파일명으로 `.ttf` 또는 `.otf` 폰트를 배치하면,
`ThemeApplier.cs`와 `ArtTextureLoader.cs`가 코드 수정 없이 자동으로 로드해 게임 전체 UI에 적용합니다.

## 1. 파일명 규칙 (드롭인 슬롯)
- `display_font.ttf` (또는 `display_font.otf`)
  - 용도: 타이틀, 중앙 페이즈 배너, 원형 테이블 엠블럼, 직업 카드 제목, 버튼 헤더
  - 권장 무료 폰트 (SIL OFL 1.1):
    - **배달의민족 주아체 (Jua)** — Google Fonts: https://fonts.google.com/specimen/Jua (`Jua-Regular.ttf` → `display_font.ttf`로 이름 변경)
    - 또는 **도현체 (Do Hyeon)** / **마포꽃섬** / **가비아 솔미체** 등 둥근 파티 게임 스타일 OFL 폰트
- `body_font.ttf` (또는 `body_font.otf`)
  - 용도: 말풍선, 채팅 피드, 직업 설명, 닉네임 명찰, 안내 문구
  - 권장 무료 폰트 (SIL OFL 1.1):
    - **Pretendard Bold / SemiBold** — https://github.com/orioncactus/pretendard (`Pretendard-SemiBold.otf` 또는 `.ttf` → `body_font.otf` / `body_font.ttf`로 이름 변경)
    - 또는 **Noto Sans KR SemiBold** / **Jua** 단독 배치(`display_font.ttf`만 넣어도 본문까지 자동 폴백 적용됨)

## 2. 동작 방식
1. `display_font.ttf` / `display_font.otf`가 존재하면 제목·배너·테이블 중앙 라벨에 우선 적용됩니다.
2. `body_font.ttf` / `body_font.otf`가 존재하면 일반 라벨·버튼·입력창·채팅 피드의 기본 폰트(`Godot.Theme.DefaultFont`)로 적용됩니다. (`body_font`가 없으면 `display_font`를 공용 적용합니다.)
3. 두 파일 모두 없을 경우, 시스템 기본 폰트에 굵은 아웃라인과 드롭 섀도우를 자동 적용해 밝은 낮 배경에서도 가독성을 유지합니다.
