"""
Phase 6-2 2D 카툰 PNG 일괄 전처리 스크립트.
- 외곽 4변 Flood-Fill로 굵은 외곽선 바깥쪽 배경만 투명화 (물범 흰 털·카드 내부 밝은 면 보호)
- 외곽 1~3px 경계 색상 디프린지(흰 테두리 제거) + 부드러운 알파 안티앨리어싱
- 가장 큰 단일 연결 컴포넌트(메인 오브젝트)만 유지해 우측 하단 워터마크/미세 잡티 제거
- 스킨 8종은 공통 통합 바운딩 박스(Union BBox) 기준으로 동일 배율 크롭·패딩 후 512x512 LANCZOS 리사이즈
- 테이블 2종(가로 1024px), 카드 프레임 3종(세로 720px), 역할 배지 7종(256x256 정사각형 중앙) 규격 배치
"""

from __future__ import annotations

import os
import sys
from pathlib import Path
import cv2
import numpy as np
from PIL import Image


REPO_ROOT = Path(__file__).resolve().parent.parent
DEFAULT_SRC_DIR = REPO_ROOT / "skin"
ART_ROOT = REPO_ROOT / "godot" / "Assets" / "Art"

REQUIRED_FILES = {
    "skins": [f"seal_skin_{i}.png" for i in range(8)],
    "tables": ["table_arctic.png", "table_aquarium.png"],
    "cards": [
        "card_frame_citizen.png",
        "card_frame_predator.png",
        "card_frame_insane.png",
    ],
    "roles": [
        "role_citizen.png",
        "role_investigator.png",
        "role_doctor.png",
        "role_police.png",
        "role_mafia.png",
        "role_blocker.png",
        "role_insane.png",
    ],
}


def extract_clean_rgba(path: Path) -> tuple[np.ndarray, tuple[int, int, int, int]]:
    """
    외곽 Flood-Fill 투명화 + 경계 디프린지 + 최대 단일 연결 컴포넌트 추출.
    반환: (RGBA uint8 HxWx4 배열, 비투명 영역 bbox (x0, y0, x1, y1))
    """
    pil_im = Image.open(path).convert("RGBA")
    rgba = np.array(pil_im, dtype=np.uint8)
    h, w = rgba.shape[:2]

    rgb = rgba[:, :, :3].astype(np.float32)
    alpha = rgba[:, :, 3]

    # 밝기 및 채도(채널 최대-최소) 계산
    max_c = rgb.max(axis=2)
    min_c = rgb.min(axis=2)
    chroma = max_c - min_c
    luma = 0.299 * rgb[:, :, 0] + 0.587 * rgb[:, :, 1] + 0.114 * rgb[:, :, 2]

    # 1. 외곽 배경 후보 마스크:
    #    - 이미 투명한 픽셀 (alpha < 24)
    #    - 또는 밝고 무채색에 가까운 흰 배경 (luma >= 232 & chroma <= 26)
    bg_candidate = (alpha < 24) | ((luma >= 232.0) & (chroma <= 26.0))

    # 2. 4개 가장자리(상·하·좌·우)와 연결된 배경 컴포넌트만 외곽 배경으로 채택 (내부 흰색 보호!)
    num_labels, labels = cv2.connectedComponents(bg_candidate.astype(np.uint8), connectivity=4)
    border_labels = set()
    border_labels.update(np.unique(labels[0, :]).tolist())
    border_labels.update(np.unique(labels[h - 1, :]).tolist())
    border_labels.update(np.unique(labels[:, 0]).tolist())
    border_labels.update(np.unique(labels[:, w - 1]).tolist())
    border_labels.discard(0)

    outer_bg = np.isin(labels, list(border_labels))

    # 3. 1차 전경 마스크에서 가장 큰 단일 연결 컴포넌트(메인 오브젝트)만 유지해 워터마크/미세 잡티 제거
    fg_raw = (~outer_bg).astype(np.uint8)
    # 외곽 1px 미세 끊김 방지를 위해 모폴로지 클로징 없이 직접 연결 컴포넌트 분석
    n_fg, fg_labels, stats, _ = cv2.connectedComponentsWithStats(fg_raw, connectivity=8)
    if n_fg <= 1:
        raise RuntimeError(f"전경 오브젝트를 찾지 못했습니다: {path}")

    # 라벨 0은 배경이므로 1..n_fg-1 중 면적 최대 컴포넌트 선택
    areas = stats[1:, cv2.CC_STAT_AREA]
    main_label = int(np.argmax(areas)) + 1
    main_fg = fg_labels == main_label

    # 최종 외곽 배경 = 메인 전경이 아닌 모든 픽셀
    final_bg = ~main_fg

    # 4. 경계 1~3px 부드러운 안티앨리어싱 + 흰 배경색 언믹싱(디프린지)
    #    외곽 배경에서 전경 안쪽으로의 유클리드 거리 계산 (2048px 기준 1~4px -> 512px 기준 0.25~1.0px)
    dist_inside = cv2.distanceTransform(main_fg.astype(np.uint8), cv2.DIST_L2, 5)

    out_rgba = rgba.copy()
    out_rgba[final_bg, 3] = 0
    out_rgba[final_bg, :3] = 0

    # 이미 원본에 반투명 알파가 있던 이미지(seal_skin_0, table_arctic)와 흰 배경 이미지 모두 자연스럽게 처리
    edge_band = main_fg & (dist_inside <= 3.2)

    # 내부(외곽에서 3.5px 이상 안쪽)의 실제 어두운 외곽선 색상을 외곽으로 4px 확장해 경계 색상 참조맵 생성
    solid_interior = main_fg & (dist_inside > 3.2)
    if np.any(solid_interior):
        kernel = cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (9, 9))
        # 어두운 외곽선 색을 경계로 번지게 하되, RGB 채널별 최소(erode)에 가깝게 가져오면 흰 프린지가 남지 않음
        # 배경 픽셀을 255로 채워 erode 시 내부 실제 색상만 선택되도록 구성
        src_for_erode = rgba[:, :, :3].copy()
        src_for_erode[~solid_interior] = 255
        nearest_dark_rgb = cv2.erode(src_for_erode, kernel)
    else:
        nearest_dark_rgb = rgba[:, :, :3].copy()

    # 경계 대역 중 흰 배경과 섞인 밝은 무채색 픽셀(프린지)을 알파로 변환하고 RGB를 어두운 외곽선 색으로 보정
    fringe_mask = edge_band & (luma > 165.0) & (chroma < 42.0)
    if np.any(fringe_mask):
        # 밝기 242 -> alpha 0, 밝기 145 -> alpha 255 로 부드럽게 매핑
        est_alpha = np.clip((240.0 - luma[fringe_mask]) / (240.0 - 135.0), 0.0, 1.0)
        # 원본 alpha가 이미 더 낮았다면(원본 투명 이미지) 그 값을 존중
        orig_a = alpha[fringe_mask].astype(np.float32) / 255.0
        new_a = np.minimum(orig_a, est_alpha)
        out_rgba[fringe_mask, 3] = np.round(new_a * 255.0).astype(np.uint8)

        # RGB에서 흰 배경 성분을 제거하되, 가장자리 색상을 인근 외곽선 색(nearest_dark_rgb)으로 깔끔하게 교체
        blend = np.clip((luma[fringe_mask] - 165.0) / 70.0, 0.0, 1.0)[:, None]
        cur_rgb = rgb[fringe_mask]
        ref_rgb = nearest_dark_rgb[fringe_mask].astype(np.float32)
        clean_rgb = cur_rgb * (1.0 - blend) + ref_rgb * blend
        out_rgba[fringe_mask, :3] = np.clip(np.round(clean_rgb), 0, 255).astype(np.uint8)

    # 아주 얇은 잔여 극미세 알파(< 8)는 완전 투명 처리
    out_rgba[out_rgba[:, :, 3] < 8, 3] = 0
    out_rgba[out_rgba[:, :, 3] == 0, :3] = 0

    # 최종 비투명 영역 바운딩 박스 계산
    ys, xs = np.where(out_rgba[:, :, 3] > 0)
    if len(xs) == 0:
        raise RuntimeError(f"투명화 후 남은 픽셀이 없습니다: {path}")
    bbox = (int(xs.min()), int(ys.min()), int(xs.max()) + 1, int(ys.max()) + 1)
    return out_rgba, bbox


def save_square_centered(rgba: np.ndarray, bbox: tuple[int, int, int, int], size: int, margin_ratio: float, out_path: Path) -> None:
    x0, y0, x1, y1 = bbox
    crop = Image.fromarray(rgba[y0:y1, x0:x1], mode="RGBA")
    cw, ch = crop.size
    inner = int(round(size * (1.0 - 2.0 * margin_ratio)))
    scale = min(inner / cw, inner / ch)
    nw = max(1, int(round(cw * scale)))
    nh = max(1, int(round(ch * scale)))
    resized = crop.resize((nw, nh), Image.Resampling.LANCZOS)

    canvas = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    ox = (size - nw) // 2
    oy = (size - nh) // 2
    canvas.paste(resized, (ox, oy), resized)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    canvas.save(out_path, format="PNG", optimize=True)


def save_fit_width(rgba: np.ndarray, bbox: tuple[int, int, int, int], target_w: int, pad_px: int, out_path: Path) -> None:
    x0, y0, x1, y1 = bbox
    crop = Image.fromarray(rgba[y0:y1, x0:x1], mode="RGBA")
    cw, ch = crop.size
    inner_w = target_w - pad_px * 2
    scale = inner_w / cw
    nw = inner_w
    nh = max(1, int(round(ch * scale)))
    resized = crop.resize((nw, nh), Image.Resampling.LANCZOS)

    canvas = Image.new("RGBA", (target_w, nh + pad_px * 2), (0, 0, 0, 0))
    canvas.paste(resized, (pad_px, pad_px), resized)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    canvas.save(out_path, format="PNG", optimize=True)


def save_fit_height(rgba: np.ndarray, bbox: tuple[int, int, int, int], target_h: int, pad_px: int, out_path: Path) -> None:
    x0, y0, x1, y1 = bbox
    crop = Image.fromarray(rgba[y0:y1, x0:x1], mode="RGBA")
    cw, ch = crop.size
    inner_h = target_h - pad_px * 2
    scale = inner_h / ch
    nh = inner_h
    nw = max(1, int(round(cw * scale)))
    resized = crop.resize((nw, nh), Image.Resampling.LANCZOS)

    canvas = Image.new("RGBA", (nw + pad_px * 2, target_h), (0, 0, 0, 0))
    canvas.paste(resized, (pad_px, pad_px), resized)
    out_path.parent.mkdir(parents=True, exist_ok=True)
    canvas.save(out_path, format="PNG", optimize=True)


def main() -> int:
    src_dir = Path(sys.argv[1]) if len(sys.argv) > 1 else DEFAULT_SRC_DIR
    if not src_dir.is_dir():
        print(f"ERROR: 원본 폴더가 존재하지 않습니다: {src_dir}")
        return 1

    # 1. 20종 누락 검사
    missing = []
    for files in REQUIRED_FILES.values():
        for name in files:
            if not (src_dir / name).is_file():
                missing.append(name)
    if missing:
        print("ERROR: 누락된 원본 PNG 파일이 있습니다:", ", ".join(missing))
        return 1

    print(f"[1/4] 원본 20종 확인 완료: {src_dir}")

    # 2. 물범 스킨 8종: 8종 공통 통합 바운딩 박스(Union BBox) 기준으로 동일 배율 크롭·패딩 -> 512x512
    print("[2/4] 물범 스킨 8종 누끼 + 공통 Union BBox 정렬 처리 중...")
    skin_results: list[tuple[str, np.ndarray, tuple[int, int, int, int]]] = []
    ux0, uy0, ux1, uy1 = 10**9, 10**9, 0, 0

    for name in REQUIRED_FILES["skins"]:
        rgba, bbox = extract_clean_rgba(src_dir / name)
        skin_results.append((name, rgba, bbox))
        ux0 = min(ux0, bbox[0])
        uy0 = min(uy0, bbox[1])
        ux1 = max(ux1, bbox[2])
        uy1 = max(uy1, bbox[3])
        print(f"  - {name:18s} bbox={bbox}")

    union_w = ux1 - ux0
    union_h = uy1 - uy0
    print(f"  => 8종 공통 Union BBox: ({ux0}, {uy0}, {ux1}, {uy1}) size={union_w}x{union_h}")

    # 512x512 캔버스에 5% 균등 여백으로 8종 모두 정확히 동일한 배율·발끝 기준선으로 배치
    target_skin_size = 512
    margin_px = 20
    inner_box = target_skin_size - margin_px * 2
    common_scale = min(inner_box / union_w, inner_box / union_h)
    scaled_w = max(1, int(round(union_w * common_scale)))
    scaled_h = max(1, int(round(union_h * common_scale)))
    paste_x = (target_skin_size - scaled_w) // 2
    # 하단 여백을 깔끔히 맞춰 발끝 기준선을 통일
    paste_y = target_skin_size - margin_px - scaled_h

    for name, rgba, _ in skin_results:
        crop = Image.fromarray(rgba[uy0:uy1, ux0:ux1], mode="RGBA")
        resized = crop.resize((scaled_w, scaled_h), Image.Resampling.LANCZOS)
        canvas = Image.new("RGBA", (target_skin_size, target_skin_size), (0, 0, 0, 0))
        canvas.paste(resized, (paste_x, paste_y), resized)
        out_path = ART_ROOT / "Skins" / name
        out_path.parent.mkdir(parents=True, exist_ok=True)
        canvas.save(out_path, format="PNG", optimize=True)

    # 3. 중앙 테이블 2종 (가로 1024px 비율 유지)
    print("[3/4] 테이블 2종 / 카드 프레임 3종 / 역할 배지 7종 전처리 중...")
    for name in REQUIRED_FILES["tables"]:
        rgba, bbox = extract_clean_rgba(src_dir / name)
        save_fit_width(rgba, bbox, target_w=1024, pad_px=8, out_path=ART_ROOT / "Tables" / name)

    # 4. 카드 프레임 3종 (세로 720px 비율 유지)
    for name in REQUIRED_FILES["cards"]:
        rgba, bbox = extract_clean_rgba(src_dir / name)
        save_fit_height(rgba, bbox, target_h=720, pad_px=4, out_path=ART_ROOT / "Cards" / name)

    # 5. 역할 배지 7종 (256x256 정사각형 중앙 정렬)
    for name in REQUIRED_FILES["roles"]:
        rgba, bbox = extract_clean_rgba(src_dir / name)
        save_square_centered(rgba, bbox, size=256, margin_ratio=0.04, out_path=ART_ROOT / "Roles" / name)

    # 6. 최종 결과 실측 출력
    print("\n[4/4] 최종 저장된 20종 PNG 실측 결과:")
    all_out = [
        *(ART_ROOT / "Skins" / n for n in REQUIRED_FILES["skins"]),
        *(ART_ROOT / "Tables" / n for n in REQUIRED_FILES["tables"]),
        *(ART_ROOT / "Cards" / n for n in REQUIRED_FILES["cards"]),
        *(ART_ROOT / "Roles" / n for n in REQUIRED_FILES["roles"]),
    ]
    for p in all_out:
        im = Image.open(p)
        arr = np.array(im)
        a = arr[:, :, 3]
        trans_pct = (a == 0).mean() * 100.0
        opaque_pct = (a > 240).mean() * 100.0
        print(
            f"  {str(p.relative_to(REPO_ROOT)):48s} | {im.size[0]:4d}x{im.size[1]:4d} | {im.mode:4s} | "
            f"transparent={trans_pct:5.1f}% | opaque={opaque_pct:5.1f}% | {p.stat().st_size:>8,d} B"
        )

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
