"""Structural pixel-vision card segmenter for Qiyas PDFs and screenshots.

Detects:
  - Card bounding box (stripping running headers/footers on full PDF pages)
  - Far-left publisher book-stack logo (+ optional red caption beneath it)
  - Dark-teal `سؤال` pill badge & green question-number circle
  - Gold `أ / ب / ج / د` option badges (including vertically touching 2x2 pairs)
  - Layout classification: horizontal_row | grid_2x2 | vertical_stack
  - Exact isolated crop boxes for Option A/B/C/D, Question Stem, and Diagram/Chart/Table
"""

from __future__ import annotations

from dataclasses import dataclass
from itertools import permutations

import cv2
import numpy as np

from .ascii_glyph_matcher import AsciiGlyphMatcher
from .watermark_cleaner import clean_card_watermarks, remove_watermark_pixels_for_diagram

Rect = tuple[int, int, int, int]  # (x1, y1, x2, y2)


@dataclass
class BadgeCircle:
    x: int
    y: int
    w: int
    h: int
    label: str = ""
    confidence: float = 0.0

    @property
    def x2(self) -> int:
        return self.x + self.w

    @property
    def y2(self) -> int:
        return self.y + self.h

    @property
    def cx(self) -> float:
        return self.x + self.w * 0.5

    @property
    def cy(self) -> float:
        return self.y + self.h * 0.5

    @property
    def diameter(self) -> float:
        return (self.w + self.h) * 0.5


@dataclass
class CardSegmentation:
    is_rich_card: bool
    card_rect: Rect                         # Card bounds in original image coords
    layout_type: str                        # horizontal_row | grid_2x2 | vertical_stack | unknown
    logo_rect: Rect | None                  # Far-left publisher logo in card coords
    soal_rect: Rect | None                  # Top-right سؤال pill in card coords
    option_badges: dict[str, BadgeCircle]   # Keys: 'أ', 'ب', 'ج', 'د' in card coords
    option_rects: dict[str, Rect]           # Exact option text crops in card coords
    stem_rect: Rect                         # Question stem area in card coords
    diagram_rect_card: Rect | None          # Diagram crop in card coords (if present)
    diagram_bbox_norm: list[int] | None     # [ymin, xmin, ymax, xmax] 0..1000 in ORIGINAL image coords
    ascii_layout_map: str = ""              # Compact ASCII map of detected card structure


def find_card_rect(bgr: np.ndarray) -> Rect:
    """Locate the question card inside a full PDF page (stripping top header & bottom footer),
    or return the full image if it is already a cropped horizontal card tile."""
    h, w = bgr.shape[:2]
    # Already a cropped card tile (landscape aspect ratio)
    if w >= h * 1.15:
        return (0, 0, w, h)

    # Full portrait page: compute significant ink per row
    gray = cv2.cvtColor(bgr, cv2.COLOR_BGR2GRAY)
    ink = gray < 238
    row_counts = ink.sum(axis=1)
    min_row_px = max(6, int(w * 0.003))
    min_gap = max(18, int(h * 0.032))

    # Build contiguous vertical ink bands
    bands: list[tuple[int, int]] = []
    y = 0
    while y < h:
        while y < h and row_counts[y] < min_row_px:
            y += 1
        if y >= h:
            break
        start = y
        end = y
        empty = 0
        while y < h:
            if row_counts[y] >= min_row_px:
                end = y
                empty = 0
            else:
                empty += 1
                if empty >= min_gap:
                    break
            y += 1
        bands.append((start, end))

    if not bands:
        return (0, 0, w, h)

    # Strip running top header bar (<= 11% height near top)
    if len(bands) >= 2:
        t0, t1 = bands[0]
        if t0 <= h * 0.05 and (t1 - t0) <= h * 0.11 and (bands[1][0] - t1) >= h * 0.035:
            bands.pop(0)

    # Strip running bottom footer (<= 5.5% height near bottom)
    if len(bands) >= 2:
        b0, b1 = bands[-1]
        if b1 >= h * 0.91 and (b1 - b0) <= h * 0.055 and (b0 - bands[-2][1]) >= h * 0.035:
            bands.pop()

    y1 = bands[0][0]
    y2 = bands[-1][1] + 1

    # Horizontal tight bounds on the body band
    col_counts = ink[y1:y2, :].sum(axis=0)
    min_col_px = max(3, int((y2 - y1) * 0.005))
    xs = np.where(col_counts >= min_col_px)[0]
    if len(xs) == 0 or (xs[-1] - xs[0]) < w * 0.15:
        x1, x2 = 0, w
    else:
        x1, x2 = int(xs[0]), int(xs[-1]) + 1

    pad_x = max(10, int(w * 0.01))
    pad_y = max(10, int(h * 0.01))
    return (
        max(0, x1 - pad_x),
        max(0, y1 - pad_y),
        min(w, x2 + pad_x),
        min(h, y2 + pad_y),
    )


def detect_publisher_logo(card_bgr: np.ndarray) -> Rect | None:
    """Detect the promotional publisher book-stack graphic on the far-left edge of wide Qiyas cards."""
    h, w = card_bgr.shape[:2]
    if w < h * 1.25:
        return None

    # Inspect left 18% strip, upper 72%
    left_limit = int(w * 0.18)
    top_limit = int(h * 0.78)
    roi = card_bgr[:top_limit, :left_limit]
    hsv = cv2.cvtColor(roi, cv2.COLOR_BGR2HSV)

    # Book-stack logos have rich color saturation (red/green/orange/blue book covers) & dark outlines
    saturated = (hsv[:, :, 1] >= 55) & (hsv[:, :, 2] >= 40) & (hsv[:, :, 2] <= 245)
    dark = (hsv[:, :, 2] <= 115) & (hsv[:, :, 1] <= 90)
    mask = ((saturated | dark).astype(np.uint8)) * 255

    # Close horizontally/vertically to unify the book stack + optional red caption directly underneath
    k = cv2.getStructuringElement(cv2.MORPH_RECT, (15, 19))
    closed = cv2.morphologyEx(mask, cv2.MORPH_CLOSE, k)
    cnts, _ = cv2.findContours(closed, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
    if not cnts:
        return None

    # Find significant cluster touching the left margin (x1 < 0.08*w)
    candidates = []
    for c in cnts:
        x, y, cw, ch = cv2.boundingRect(c)
        area = cw * ch
        if x <= w * 0.075 and cw >= w * 0.055 and ch >= h * 0.14 and area >= (w * h) * 0.012:
            # Verify it actually contains substantial color saturation (not plain black text)
            sat_ratio = float(np.count_nonzero(saturated[y : y + ch, x : x + cw])) / max(1, area)
            if sat_ratio >= 0.12:
                candidates.append((x, y, x + cw, y + ch))

    if not candidates:
        return None

    x1 = min(r[0] for r in candidates)
    y1 = min(r[1] for r in candidates)
    x2 = max(r[2] for r in candidates)
    y2 = max(r[3] for r in candidates)

    # Include any red caption directly below the logo (e.g., "أرقام مشابهة" / "صيغة مشابهة")
    cap_y2 = min(h, y2 + int(h * 0.22))
    cap_roi = card_bgr[y2:cap_y2, max(0, x1 - 10) : min(w, x2 + 12)]
    if cap_roi.size > 0:
        cb, cg, cr = cv2.split(cap_roi.astype(np.int16))
        red_cap = (cr - cb > 45) & (cr - cg > 40) & (cr > 110)
        rys = np.where(red_cap.any(axis=1))[0]
        if len(rys) > 0:
            y2 = y2 + int(rys[-1]) + 8

    return (max(0, x1 - 4), max(0, y1 - 4), min(w, x2 + 2), min(h, y2 + 4))


def detect_soal_badge(card_bgr: np.ndarray, logo_right_x: int) -> Rect | None:
    """Detect the top-right dark-teal `سؤال` pill + lime-green number circle WITHOUT bleeding onto stem words."""
    h, w = card_bgr.shape[:2]
    hsv = cv2.cvtColor(card_bgr, cv2.COLOR_BGR2HSV)

    # Solid dark-teal pill fill + solid lime-green circle fill.
    # Open with (5,5) FIRST so thin Arabic teal/navy stem strokes right next to the badge vanish completely!
    teal = cv2.inRange(hsv, (74, 75, 32), (108, 255, 165))
    lime = cv2.inRange(hsv, (30, 80, 105), (72, 255, 245))
    teal_solid = cv2.morphologyEx(teal, cv2.MORPH_OPEN, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (5, 5)))
    lime_solid = cv2.morphologyEx(lime, cv2.MORPH_OPEN, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (5, 5)))
    combined = cv2.bitwise_or(teal_solid, lime_solid)

    # Restrict to right half & upper 60% of card
    x_min = max(logo_right_x + 10, int(w * 0.62))
    combined[:, :x_min] = 0
    combined[int(h * 0.60) :, :] = 0

    # Gentle horizontal close only (7x3) so we unite the pill + its green circle without touching stem text!
    k = cv2.getStructuringElement(cv2.MORPH_RECT, (7, 3))
    closed = cv2.morphologyEx(combined, cv2.MORPH_CLOSE, k)
    cnts, _ = cv2.findContours(closed, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)

    best: Rect | None = None
    best_score = -1.0
    for c in cnts:
        x, y, cw, ch = cv2.boundingRect(c)
        ar = cw / max(1, ch)
        # Pill is compact horizontal (ar ~ 1.8..4.5), width <= 18% of card width!
        if not (1.4 <= ar <= 5.0 and h * 0.04 <= ch <= h * 0.24 and w * 0.055 <= cw <= w * 0.20):
            continue
        teal_px = cv2.countNonZero(teal_solid[y : y + ch, x : x + cw])
        if teal_px < cw * ch * 0.20:
            continue
        score = x + (h - y) * 0.5 + teal_px * 0.02
        if score > best_score:
            best_score = score
            # Tight left bound (0px padding on left!) so adjacent stem words ("إذا", "أوجد", "ما") are NEVER clipped!
            best = (x, max(0, y - 2), min(w, x + cw + 4), min(h, y + ch + 2))

    return best


def detect_option_circles(
    card_bgr: np.ndarray,
    logo_right_x: int,
    matcher: AsciiGlyphMatcher,
) -> tuple[dict[str, BadgeCircle], str]:
    """Detect the 4 gold `أ / ب / ج / د` option circles and classify layout type."""
    h, w = card_bgr.shape[:2]
    hsv = cv2.cvtColor(card_bgr, cv2.COLOR_BGR2HSV)

    # Gold/ochre fill & rim of Al-Monsef option circles
    gold = cv2.inRange(hsv, (11, 38, 155), (32, 225, 255))
    if logo_right_x > 0:
        gold[:, : logo_right_x + 4] = 0

    # Gentle 3x3 close to heal thin watermark lines without merging adjacent circles
    gold_clean = cv2.morphologyEx(gold, cv2.MORPH_CLOSE, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (3, 3)))
    cnts, _ = cv2.findContours(gold_clean, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)

    min_d = max(20, int(w * 0.024))
    max_d = max(45, int(w * 0.085))
    candidates: list[BadgeCircle] = []

    for c in cnts:
        x, y, cw, ch = cv2.boundingRect(c)
        area = cv2.contourArea(c)
        if area < (min_d * min_d) * 0.45:
            continue

        ar = cw / max(1, ch)
        # Case 1: Single circle
        if 0.65 <= ar <= 1.45 and min_d <= cw <= max_d and min_d <= ch <= max_d:
            hull = cv2.convexHull(c)
            h_area = cv2.contourArea(hull)
            circ = 4.0 * np.pi * h_area / max(1.0, cv2.arcLength(hull, True) ** 2)
            if circ >= 0.70:
                candidates.append(BadgeCircle(x, y, cw, ch))
        # Case 2: Vertically touching pair of stacked circles (common in 2x2 comparison cards)
        elif 0.38 <= ar <= 0.64 and min_d <= cw <= max_d and (min_d * 1.65) <= ch <= (max_d * 2.35):
            half = ch // 2
            candidates.append(BadgeCircle(x, y, cw, half))
            candidates.append(BadgeCircle(x, y + half, cw, ch - half))

    if len(candidates) < 4:
        return {}, "unknown"

    # Score every candidate circle's inner dark ink against أ / ب / ج / د templates
    scored: list[tuple[BadgeCircle, dict[str, float], float]] = []
    for cand in candidates:
        roi = card_bgr[cand.y : cand.y2, cand.x : cand.x2]
        # Verify circle actually has dark letter ink inside (filters out plain yellow pie wedges/bars!)
        gray = cv2.cvtColor(roi, cv2.COLOR_BGR2GRAY)
        ih, iw = gray.shape[:2]
        inner = gray[int(ih * 0.2) : int(ih * 0.8), int(iw * 0.2) : int(iw * 0.8)]
        dark_frac = float(np.count_nonzero(inner < 135)) / max(1, inner.size)
        if dark_frac < 0.025 or dark_frac > 0.65:
            continue
        lbl, best_sc, all_scores = matcher.match_badge_letter(roi)
        cand.label = lbl
        cand.confidence = best_sc
        scored.append((cand, all_scores, best_sc))

    if len(scored) < 4:
        return {}, "unknown"

    # Select the best geometrically consistent 4-circle cluster (matching diameters + valid layout)
    best_quad = _pick_best_four_circles(scored)
    if best_quad is None:
        return {}, "unknown"

    circles, score_maps, layout = best_quad
    assigned = _assign_abjd_labels(circles, score_maps, layout)
    return assigned, layout


def _classify_quad_layout(quad: list[BadgeCircle]) -> tuple[str, float]:
    """Return (layout_type, geometry_penalty) for a set of 4 circles. Lower penalty = cleaner layout."""
    diams = [c.diameter for c in quad]
    med_d = float(np.median(diams))
    if med_d <= 0:
        return "unknown", 1e9

    # All 4 circles must share very similar diameter
    diam_var = max(abs(d - med_d) / med_d for d in diams)
    if diam_var > 0.30:
        return "unknown", 1e9

    ys = sorted(c.cy for c in quad)
    xs = sorted(c.cx for c in quad)
    y_span = ys[-1] - ys[0]
    x_span = xs[-1] - xs[0]

    # 1. Horizontal row: all 4 at nearly same Y, well separated in X
    if y_span <= med_d * 0.75 and x_span >= med_d * 4.0:
        # Check spacing between sorted X centers
        min_dx = min(xs[i + 1] - xs[i] for i in range(3))
        if min_dx >= med_d * 1.3:
            return "horizontal_row", diam_var + (y_span / med_d) * 0.5

    # 2. Vertical stack: all 4 aligned in X on right side, evenly spaced in Y
    if x_span <= med_d * 0.75 and y_span >= med_d * 2.6:
        min_dy = min(ys[i + 1] - ys[i] for i in range(3))
        if min_dy >= med_d * 0.85:
            return "vertical_stack", diam_var + (x_span / med_d) * 0.5

    # 3. 2x2 grid: 2 top circles + 2 bottom circles, aligned in 2 X columns
    top2 = sorted(quad, key=lambda c: c.cy)[:2]
    bot2 = sorted(quad, key=lambda c: c.cy)[2:]
    top_dy = abs(top2[0].cy - top2[1].cy)
    bot_dy = abs(bot2[0].cy - bot2[1].cy)
    row_gap = min(c.cy for c in bot2) - max(c.cy for c in top2)

    top_sorted_x = sorted(top2, key=lambda c: c.cx)
    bot_sorted_x = sorted(bot2, key=lambda c: c.cx)
    left_dx = abs(top_sorted_x[0].cx - bot_sorted_x[0].cx)
    right_dx = abs(top_sorted_x[1].cx - bot_sorted_x[1].cx)
    col_gap = min(top_sorted_x[1].cx, bot_sorted_x[1].cx) - max(top_sorted_x[0].cx, bot_sorted_x[0].cx)

    if (
        top_dy <= med_d * 0.55
        and bot_dy <= med_d * 0.55
        and left_dx <= med_d * 0.55
        and right_dx <= med_d * 0.55
        and row_gap >= med_d * 0.75
        and col_gap >= med_d * 2.5
    ):
        pen = diam_var + (top_dy + bot_dy + left_dx + right_dx) / (4.0 * med_d)
        return "grid_2x2", pen

    return "unknown", 1e9


def _pick_best_four_circles(
    scored: list[tuple[BadgeCircle, dict[str, float], float]],
) -> tuple[list[BadgeCircle], list[dict[str, float]], str] | None:
    """Pick the 4-circle subset with best geometric layout + glyph match score."""
    # Cap candidate pool to top 10 by glyph score to keep combinations instantaneous
    pool = sorted(scored, key=lambda item: -item[2])[:10]
    n = len(pool)
    best = None
    best_total = -1e9

    from itertools import combinations

    for idxs in combinations(range(n), 4):
        quad = [pool[i][0] for i in idxs]
        layout, pen = _classify_quad_layout(quad)
        if layout == "unknown":
            continue
        glyph_sum = sum(pool[i][2] for i in idxs)
        # Prefer lower Y (options usually sit in lower half of card) & tighter geometry
        total = glyph_sum - pen * 1.5
        if total > best_total:
            best_total = total
            best = (quad, [pool[i][1] for i in idxs], layout)

    return best


def _assign_abjd_labels(
    circles: list[BadgeCircle],
    score_maps: list[dict[str, float]],
    layout: str,
) -> dict[str, BadgeCircle]:
    """Assign أ، ب، ج، د uniquely using spatial Arabic RTL reading order reinforced by pixel-glyph scores."""
    labels = ["أ", "ب", "ج", "د"]

    # Determine canonical RTL spatial ordering first:
    if layout == "horizontal_row":
        # Right-to-left: أ (rightmost), ب, ج, د (leftmost)
        ordered = sorted(circles, key=lambda c: -c.cx)
    elif layout == "vertical_stack":
        # Top-to-bottom: أ (top), ب, ج, د (bottom)
        ordered = sorted(circles, key=lambda c: c.cy)
    else:
        # 2x2 grid: top-right = أ, top-left = ب, bottom-right = ج, bottom-left = د
        top2 = sorted(sorted(circles, key=lambda c: c.cy)[:2], key=lambda c: -c.cx)
        bot2 = sorted(sorted(circles, key=lambda c: c.cy)[2:], key=lambda c: -c.cx)
        ordered = [top2[0], top2[1], bot2[0], bot2[1]]

    # Also compute optimal glyph-match assignment across all 24 permutations for verification
    best_perm = None
    best_perm_score = -1e9
    for perm in permutations(range(4)):
        sc = sum(score_maps[perm[i]].get(labels[i], 0.0) for i in range(4))
        if sc > best_perm_score:
            best_perm_score = sc
            best_perm = perm

    # In Arabic Qiyas cards, spatial RTL order is canonical (أ ب ج د), and we attach the glyph confidence
    idx_map = {id(c): i for i, c in enumerate(circles)}
    result: dict[str, BadgeCircle] = {}
    for lbl, circle in zip(labels, ordered):
        ci = idx_map[id(circle)]
        circle.label = lbl
        circle.confidence = score_maps[ci].get(lbl, circle.confidence)
        result[lbl] = circle
    return result


def compute_option_and_stem_rects(
    card_w: int,
    card_h: int,
    logo_rect: Rect | None,
    soal_rect: Rect | None,
    badges: dict[str, BadgeCircle],
    layout: str,
) -> tuple[dict[str, Rect], Rect]:
    """Compute tight non-overlapping crop rectangles for each option (أ..د) and the question stem."""
    logo_right = (logo_rect[2] + 4) if logo_rect else 0
    med_d = float(np.median([b.diameter for b in badges.values()]))
    # Tight 2px badge edge margin (circular badge mask handles exact disk exclusion so leading 'ا' / '٦' / '-' never clips!)
    pad_b = 2

    opt_rects: dict[str, Rect] = {}

    if layout == "horizontal_row":
        bA, bB, bC, bD = badges["أ"], badges["ب"], badges["ج"], badges["د"]
        row_cy = float(np.median([b.cy for b in badges.values()]))
        y1 = max(0, int(row_cy - med_d * 1.18))
        y2 = min(card_h, int(row_cy + med_d * 0.82))

        if soal_rect is not None:
            y1 = max(y1, soal_rect[3] + 2)

        opt_rects["أ"] = (min(bA.x - pad_b, bB.x2 + pad_b), y1, max(0, bA.x), y2)
        opt_rects["ب"] = (min(bB.x - pad_b, bC.x2 + pad_b), y1, max(0, bB.x), y2)
        opt_rects["ج"] = (min(bC.x - pad_b, bD.x2 + pad_b), y1, max(0, bC.x), y2)
        # Only clamp Option د to logo_right if the publisher logo vertically overlaps the option row!
        # (On cards like P53, the logo ends above the option row so د extends freely left without clipping "٣٠"!)
        d_min_x = logo_right if (logo_rect is not None and logo_rect[3] > y1 + 10) else 0
        d_left = max(d_min_x, int(bD.x - max(med_d * 2.8, (bC.x - bD.x2) * 1.45)))
        opt_rects["د"] = (min(d_left, max(d_min_x, bD.x - 45)), y1, max(0, bD.x), y2)

        # Stem sits above the option row (give clearance for raised option exponents!)
        stem_y2 = max(10, int(min(b.y for b in badges.values()) - med_d * 0.28))
        stem_rect = (logo_right, 0, card_w, stem_y2)

    elif layout == "grid_2x2":
        bA, bB, bC, bD = badges["أ"], badges["ب"], badges["ج"], badges["د"]
        mid_y = int((max(bA.y2, bB.y2) + min(bC.y, bD.y)) * 0.5)
        row1_y1 = max(0, int(min(bA.y, bB.y) - med_d * 0.14))
        row1_y2 = min(card_h, max(mid_y, int(max(bA.y2, bB.y2) + med_d * 0.08)))
        row2_y1 = max(row1_y2, int(min(bC.y, bD.y) - med_d * 0.08))
        row2_y2 = min(card_h, int(max(bC.y2, bD.y2) + med_d * 0.25))

        opt_rects["أ"] = (bB.x2 + pad_b, row1_y1, max(0, bA.x - pad_b), row1_y2)
        opt_rects["ج"] = (bD.x2 + pad_b, row2_y1, max(0, bC.x - pad_b), row2_y2)
        opt_rects["ب"] = (logo_right, row1_y1, max(0, bB.x - pad_b), row1_y2)
        opt_rects["د"] = (logo_right, row2_y1, max(0, bD.x - pad_b), row2_y2)

        # Allow stem_y2 slightly into the top gap above option text so stacked fraction denominators
        # (like \frac{3x7}{2} on Page 36 or \frac{11}{111} on Page 39) are never sliced off!
        # Start stem_rect at x=0 (logo_rect is masked precisely inside _read_stem_region) so wide
        # comparison rows below logo_rect.y2 (like P49 "٦٠% من ٤٠") are NEVER clipped on the left!
        stem_y2 = min(card_h, max(10, int(min(bA.y, bB.y) + med_d * 0.22)))
        stem_rect = (0, 0, card_w, stem_y2)

    else:  # vertical_stack (e.g., pages 11, 23: options stacked vertically on right, diagram on left)
        ordered = [badges["أ"], badges["ب"], badges["ج"], badges["د"]]
        # Compute vertical midpoints between consecutive circles
        mids = [
            int((ordered[i].y2 + ordered[i + 1].y) * 0.5)
            for i in range(3)
        ]
        y_bounds = [
            (max(0, int(ordered[0].y - med_d * 0.35)), mids[0]),
            (mids[0], mids[1]),
            (mids[1], mids[2]),
            (mids[2], min(card_h, int(ordered[3].y2 + med_d * 0.45))),
        ]
        # Options extend left from badge x by up to ~35% of card width (we refine left limit at diagram boundary later)
        opt_left = max(logo_right, int(min(b.x for b in ordered) - card_w * 0.28))
        for lbl, b, (ry1, ry2) in zip(["أ", "ب", "ج", "د"], ordered, y_bounds):
            opt_rects[lbl] = (opt_left, ry1, max(0, b.x - pad_b), ry2)

        # Stem is above option أ on the right half
        stem_y2 = max(10, y_bounds[0][0])
        stem_rect = (logo_right, 0, card_w, stem_y2)

    # Ensure every rect is valid (x1 < x2 and y1 < y2)
    clean_opts: dict[str, Rect] = {}
    for k, (x1, y1, x2, y2) in opt_rects.items():
        x1 = max(0, min(card_w - 1, x1))
        x2 = max(x1 + 1, min(card_w, x2))
        y1 = max(0, min(card_h - 1, y1))
        y2 = max(y1 + 1, min(card_h, y2))
        clean_opts[k] = (x1, y1, x2, y2)

    return clean_opts, stem_rect


def detect_diagram_region(
    card_bgr: np.ndarray,
    logo_rect: Rect | None,
    soal_rect: Rect | None,
    badges: dict[str, BadgeCircle],
    layout: str,
) -> Rect | None:
    """Detect genuine charts, bar/line/pie plots, tables, or geometry figures inside a question card.

    Strictly excludes:
      - Far-left publisher book-stack logo
      - Top-right `سؤال` badge & red copyright header
      - Gold option circles & option text rows
      - Plain Arabic text stems (no false positives on text-only math/word questions!)
    """
    h, w = card_bgr.shape[:2]
    logo_right = (logo_rect[2] + 10) if logo_rect else int(w * 0.02)

    # Determine vertical/horizontal search zone (excluding options & logo & top red copyright banner)
    if layout == "horizontal_row":
        search_y2 = max(10, int(min(b.y for b in badges.values()) - 8))
        search_x2 = (soal_rect[0] - 8) if soal_rect else int(w * 0.85)
    elif layout == "vertical_stack":
        search_y2 = h - 4
        # Left of the vertical option column
        min_badge_x = min(b.x for b in badges.values())
        search_x2 = max(logo_right + 20, int(min_badge_x - w * 0.14))
    else:  # grid_2x2 (e.g., Page 46 horizontal bar chart above options, or comparison cards with no chart)
        search_y2 = max(10, int(min(b.y for b in badges.values()) - 8))
        search_x2 = (soal_rect[0] - 8) if soal_rect else int(w * 0.85)

    if search_x2 - logo_right < w * 0.12 or search_y2 < h * 0.22:
        return None

    # Find bottom of red copyright header (if present in top 25% of card) so we don't touch it
    top_search_y = 0
    top_strip = card_bgr[: int(h * 0.25), logo_right:search_x2]
    if top_strip.size > 0:
        tb, tg, tr = cv2.split(top_strip.astype(np.int16))
        red_hdr = (tr - tb > 45) & (tr - tg > 40) & (tr > 110)
        red_rows = np.where(red_hdr.sum(axis=1) >= 12)[0]
        if len(red_rows) > 0:
            top_search_y = int(red_rows[-1]) + 4

    # Build graphic cue masks inside [top_search_y:search_y2, logo_right:search_x2]
    roi = card_bgr[top_search_y:search_y2, logo_right:search_x2]
    rh, rw = roi.shape[:2]
    if rh < 30 or rw < 40:
        return None

    # Mask out the right-side stem text zone? Wait: charts can be on the LEFT of stem OR BELOW stem (pages 45, 51)!
    # Instead, detect UNAMBIGUOUS NON-TEXT GRAPHIC PRIMITIVES:
    #   Cue 1: Long straight lines / axes / gridlines / table borders / triangle sides
    #   Cue 2: Colored chart fills (bars, pie slices, colored series) that aren't stem teal/watermarks
    #   Cue 3: Large closed circles / polygons (black-and-white pie charts on pages 16, 34; triangle on page 53)
    fg = remove_watermark_pixels_for_diagram(roi)

    # Suppress red copyright header in upper 28% of ROI while keeping red chart lines below it (e.g. Page 48!)
    rb, rg, rr = cv2.split(roi.astype(np.int16))
    red_top = (rr - rb > 40) & (rr - rg > 34) & (rr > 100)
    top_cut = min(rh, max(0, int(h * 0.28) - top_search_y))
    if top_cut > 0:
        fg[:top_cut, :][red_top[:top_cut, :]] = 0

    gray = cv2.cvtColor(roi, cv2.COLOR_BGR2GRAY)
    gray_clean = np.where(fg > 0, gray, 255).astype(np.uint8)
    edges = cv2.Canny(gray_clean, 44, 128)
    min_line_len = max(44, int(min(w, h) * 0.10))
    lines = cv2.HoughLinesP(edges, 1, np.pi / 180.0, threshold=40, minLineLength=min_line_len, maxLineGap=6)

    cue_mask = np.zeros((rh, rw), dtype=np.uint8)
    strong_line_count = 0
    if lines is not None:
        for lx1, ly1, lx2, ly2 in lines.reshape(-1, 4):
            lx1, ly1, lx2, ly2 = int(lx1), int(ly1), int(lx2), int(ly2)
            length = float(np.hypot(lx2 - lx1, ly2 - ly1))
            if length < min_line_len:
                continue
            angle = abs(np.degrees(np.arctan2(ly2 - ly1, lx2 - lx1)))
            is_horiz = angle < 6.0 or angle > 174.0
            is_vert = 84.0 < angle < 96.0
            if is_horiz and length < max(90, int(w * 0.09)):
                continue
            cv2.line(cue_mask, (lx1, ly1), (lx2, ly2), 255, 5)
            if is_vert or not is_horiz or length >= max(115, int(w * 0.11)):
                strong_line_count += 1

    # --- Cue 2: Solid colored chart regions (vertical bars, horizontal bars, pie wedges) ---
    # Combine: (a) 13x13 block open for pie wedges/wide bars,
    #          (b) 7x24 vertical bar open for slender blue/orange/green bar charts (Pages 18, 42, 44, 55!),
    #          (c) 32x12 horizontal bar open for horizontal bar charts (rejects 7-9px Arabic text baselines!).
    hsv = cv2.cvtColor(roi, cv2.COLOR_BGR2HSV)
    sat_fg = ((hsv[:, :, 1] >= 42) & (hsv[:, :, 2] >= 55) & (hsv[:, :, 2] <= 245) & (fg > 0)).astype(np.uint8) * 255
    solid_block = cv2.morphologyEx(sat_fg, cv2.MORPH_OPEN, cv2.getStructuringElement(cv2.MORPH_RECT, (13, 13)))
    solid_vbar = cv2.morphologyEx(sat_fg, cv2.MORPH_OPEN, cv2.getStructuringElement(cv2.MORPH_RECT, (7, 24)))
    solid_hbar = cv2.morphologyEx(sat_fg, cv2.MORPH_OPEN, cv2.getStructuringElement(cv2.MORPH_RECT, (32, 12)))
    solid_color = cv2.bitwise_or(solid_block, cv2.bitwise_or(solid_vbar, solid_hbar))
    solid_color_area = cv2.countNonZero(solid_color)
    if solid_color_area >= 700:
        cue_mask = cv2.bitwise_or(cue_mask, solid_color)

    # --- Cue 3: Large closed geometric shapes (B&W pie circles on pages 16 & 34, triangles on page 53, solid B&W bars on page 46) ---
    dark_mask = ((gray_clean < 145) & (fg > 0)).astype(np.uint8) * 255
    # Only consider single connected outlines (no closing!) so adjacent Arabic words NEVER merge into a fake giant box!
    cnts, _ = cv2.findContours(dark_mask, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
    geom_count = 0
    for c in cnts:
        cx, cy, cw, ch = cv2.boundingRect(c)
        if cw >= max(95, int(w * 0.09)) and ch >= max(85, int(h * 0.18)):
            cv2.drawContours(cue_mask, [c], -1, 255, -1)
            geom_count += 1

    # Require genuine graphic evidence (prevents false positives on pure text/math pages!)
    if strong_line_count < 2 and solid_color_area < 700 and geom_count < 1:
        return None

    # Find main graphic cluster in cue_mask
    cluster_k = cv2.getStructuringElement(cv2.MORPH_RECT, (35, 35))
    cue_merged = cv2.morphologyEx(cue_mask, cv2.MORPH_CLOSE, cluster_k)
    ccnts, _ = cv2.findContours(cue_merged, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)
    if not ccnts:
        return None

    # Keep clusters with substantial area:
    # - Standard chart/diagram blocks: cw >= 55 and ch >= 45
    # - Slender vertical chart bars (Pages 18, 42, 44): cw >= 20 and ch >= 72
    valid_boxes: list[Rect] = []
    for c in ccnts:
        cx, cy, cw, ch = cv2.boundingRect(c)
        is_block = cw >= 55 and ch >= 45
        is_tall_bar = cw >= 20 and ch >= 72
        if (is_block or is_tall_bar) and cv2.contourArea(c) >= 1100:
            valid_boxes.append((cx, cy, cx + cw, cy + ch))

    if not valid_boxes:
        return None

    # Merge nearby diagram clusters (e.g. pie chart + its legend, or bars + axes)
    gx1 = min(b[0] for b in valid_boxes)
    gy1 = min(b[1] for b in valid_boxes)
    gx2 = max(b[2] for b in valid_boxes)
    gy2 = max(b[3] for b in valid_boxes)

    # Expand moderately to capture axis labels, category labels below X-axis, chart title, and legend
    # while keeping top & right padding disciplined so adjacent Arabic stem text (e.g. P16, P45, P51) is NEVER swallowed!
    _, text_ink = clean_card_watermarks(roi)
    pad_l = min(gx1, max(54, int(w * 0.065)))
    pad_r = min(rw - gx2, max(18, int(w * 0.022)))
    pad_t = min(gy1, max(6, int(h * 0.010)))
    pad_b = min(rh - gy2, max(38, int(h * 0.105)))

    ex1 = max(0, gx1 - pad_l)
    ey1 = max(0, gy1 - pad_t)
    ex2 = min(rw, gx2 + pad_r)
    ey2 = min(rh, gy2 + pad_b)

    # Tighten the expanded box to actual foreground pixels inside it
    sub_fg = cv2.bitwise_or(fg[ey1:ey2, ex1:ex2], text_ink[ey1:ey2, ex1:ex2])
    ys, xs = np.where(sub_fg > 0)
    if len(xs) > 0:
        fx1 = ex1 + int(xs.min())
        fy1 = ey1 + int(ys.min())
        fx2 = ex1 + int(xs.max()) + 1
        fy2 = ey1 + int(ys.max()) + 1
    else:
        fx1, fy1, fx2, fy2 = gx1, gy1, gx2, gy2

    # Convert back to card coordinates with small clean margin
    dx1 = max(logo_right, logo_right + fx1 - 6)
    dy1 = max(top_search_y, top_search_y + fy1 - 6)
    dx2 = min(search_x2, logo_right + fx2 + 6)
    dy2 = min(search_y2, top_search_y + fy2 + 6)

    # Final sanity check: diagram must not be tiny or swallow the entire card
    dw = dx2 - dx1
    dh = dy2 - dy1
    if dw < w * 0.09 or dh < h * 0.14:
        return None
    if dw > w * 0.85 and dh > h * 0.85:
        return None

    return (dx1, dy1, dx2, dy2)


def render_ascii_layout_map(
    card_w: int,
    card_h: int,
    logo_rect: Rect | None,
    soal_rect: Rect | None,
    badges: dict[str, BadgeCircle],
    diagram_rect: Rect | None,
    cols: int = 44,
    rows: int = 12,
) -> str:
    """Build a compact ASCII visual map of what pixel-vision detected on the card."""
    grid = [["." for _ in range(cols)] for _ in range(rows)]

    def paint(rect: Rect | None, ch: str) -> None:
        if rect is None:
            return
        x1, y1, x2, y2 = rect
        c1 = max(0, min(cols - 1, int(x1 / max(1, card_w) * cols)))
        c2 = max(c1 + 1, min(cols, int(np.ceil(x2 / max(1, card_w) * cols))))
        r1 = max(0, min(rows - 1, int(y1 / max(1, card_h) * rows)))
        r2 = max(r1 + 1, min(rows, int(np.ceil(y2 / max(1, card_h) * rows))))
        for r in range(r1, r2):
            for c in range(c1, c2):
                grid[r][c] = ch

    paint(logo_rect, "L")
    paint(diagram_rect, "D")
    paint(soal_rect, "Q")

    peer = {"أ": "A", "ب": "B", "ج": "C", "د": "D"}
    for lbl, b in badges.items():
        c = max(0, min(cols - 1, int(b.cx / max(1, card_w) * cols)))
        r = max(0, min(rows - 1, int(b.cy / max(1, card_h) * rows)))
        grid[r][c] = peer.get(lbl, "?")

    return "\n".join("".join(row) for row in grid)


def detect_two_column_split_x(bgr: np.ndarray) -> int | None:
    """Detect a clean vertical 2-column gutter in a Qiyas page (dense or sparse, with or without a center rule)
    so Right Column (RTL 1st) and Left Column (RTL 2nd) are NEVER mixed up."""
    h, w = bgr.shape[:2]
    if w < 420 or h < 260:
        return None

    gray = cv2.cvtColor(bgr, cv2.COLOR_BGR2GRAY)
    ink = gray < 225

    mid = w // 2
    left_has = ink[:, : max(1, mid - int(w * 0.06))].sum(axis=1) >= 6
    right_has = ink[:, min(w - 1, mid + int(w * 0.06)) :].sum(axis=1) >= 6
    left_rows = int(left_has.sum())
    right_rows = int(right_has.sum())
    active_rows = int((left_has | right_has).sum())

    # Compare against ACTUAL text-bearing rows (handles sparse 2-column pages with a tall vertical divider!)
    if active_rows < 36 or left_rows < active_rows * 0.32 or right_rows < active_rows * 0.32:
        return None

    col_ink = ink.sum(axis=0)
    search_start = int(w * 0.37)
    search_end = int(w * 0.63)
    low_thresh = max(3, int(h * 0.018))
    min_gutter = max(10, int(w * 0.014))

    best_start, best_len = -1, 0
    cur_start, cur_len, rule_allow = -1, 0, 0

    for x in range(search_start, search_end + 1):
        is_low = int(col_ink[x]) <= low_thresh
        # Allow a printed center vertical divider rule up to 14px wide inside the gutter
        if not is_low and cur_len >= 4 and rule_allow < 14:
            rule_allow += 1
            is_low = True
        elif is_low:
            rule_allow = 0

        if is_low:
            if cur_start < 0:
                cur_start = x
            cur_len += 1
            if cur_len > best_len:
                best_len = cur_len
                best_start = cur_start
        else:
            cur_start, cur_len, rule_allow = -1, 0, 0

    if best_len >= min_gutter and best_start >= 0:
        return best_start + best_len // 2
    return None


def split_stacked_rich_card_bands(bgr: np.ndarray) -> list[tuple[int, int]]:
    """If a tall page/column contains 2+ vertically stacked colored question cards (each with a `سؤال` pill),
    return vertical (y1, y2) slice ranges in top-to-bottom order; otherwise return empty list."""
    h, w = bgr.shape[:2]
    if h < w * 0.72:
        return []

    hsv = cv2.cvtColor(bgr, cv2.COLOR_BGR2HSV)
    teal = cv2.inRange(hsv, (74, 75, 32), (108, 255, 165))
    teal_solid = cv2.morphologyEx(teal, cv2.MORPH_OPEN, cv2.getStructuringElement(cv2.MORPH_ELLIPSE, (3, 3)))
    # Pills sit on the right half of the column/page
    teal_solid[:, : int(w * 0.48)] = 0
    closed = cv2.morphologyEx(teal_solid, cv2.MORPH_CLOSE, cv2.getStructuringElement(cv2.MORPH_RECT, (7, 5)))
    cnts, _ = cv2.findContours(closed, cv2.RETR_EXTERNAL, cv2.CHAIN_APPROX_SIMPLE)

    pill_ys: list[int] = []
    for c in cnts:
        x, y, cw, ch = cv2.boundingRect(c)
        ar = cw / max(1, ch)
        if 1.2 <= ar <= 5.8 and cw >= max(26, int(w * 0.055)) and ch >= 11 and ch <= int(h * 0.16):
            pill_ys.append(y)

    if len(pill_ys) < 2:
        return []

    pill_ys.sort()
    # Deduplicate pills closer than 12% of page height
    distinct_ys = [pill_ys[0]]
    for y in pill_ys[1:]:
        if y - distinct_ys[-1] >= max(80, int(h * 0.10)):
            distinct_ys.append(y)

    if len(distinct_ys) < 2:
        return []

    bands: list[tuple[int, int]] = []
    for i, py in enumerate(distinct_ys):
        y1 = max(0, py - 24) if i == 0 else max(0, int((distinct_ys[i - 1] + py) * 0.5) if (py - distinct_ys[i - 1]) < 140 else py - 22)
        y2 = h if i + 1 == len(distinct_ys) else max(y1 + 20, distinct_ys[i + 1] - 18)
        bands.append((y1, y2))
    return bands


def segment_card(bgr: np.ndarray, matcher: AsciiGlyphMatcher, strip_page_banners: bool = True) -> CardSegmentation:
    """Run full pixel-vision segmentation on an input PDF page or cropped Studio tile."""
    orig_h, orig_w = bgr.shape[:2]
    card_rect = find_card_rect(bgr) if strip_page_banners else (0, 0, orig_w, orig_h)
    cx1, cy1, cx2, cy2 = card_rect
    card_bgr = bgr[cy1:cy2, cx1:cx2]
    ch, cw = card_bgr.shape[:2]

    logo_rect = detect_publisher_logo(card_bgr)
    logo_right = logo_rect[2] if logo_rect else 0

    soal_rect = detect_soal_badge(card_bgr, logo_right)
    badges, layout = detect_option_circles(card_bgr, logo_right, matcher)

    is_rich = len(badges) == 4 and (soal_rect is not None or layout != "unknown")
    if not is_rich:
        return CardSegmentation(
            is_rich_card=False,
            card_rect=card_rect,
            layout_type="unknown",
            logo_rect=logo_rect,
            soal_rect=soal_rect,
            option_badges=badges,
            option_rects={},
            stem_rect=(0, 0, cw, ch),
            diagram_rect_card=None,
            diagram_bbox_norm=None,
        )

    opt_rects, stem_rect = compute_option_and_stem_rects(cw, ch, logo_rect, soal_rect, badges, layout)
    diag_card = detect_diagram_region(card_bgr, logo_rect, soal_rect, badges, layout)

    # For vertical_stack layout with a diagram on the left, tighten option crops so they don't overlap the diagram
    if layout == "vertical_stack" and diag_card is not None:
        diag_right = diag_card[2] + 6
        for k, (ox1, oy1, ox2, oy2) in list(opt_rects.items()):
            opt_rects[k] = (max(ox1, diag_right), oy1, max(max(ox1, diag_right) + 1, ox2), oy2)

    diag_norm: list[int] | None = None
    if diag_card is not None:
        dx1, dy1, dx2, dy2 = diag_card
        # Convert card coordinates -> original image normalized [ymin, xmin, ymax, xmax] (0..1000)
        ox1 = cx1 + dx1
        oy1 = cy1 + dy1
        ox2 = cx1 + dx2
        oy2 = cy1 + dy2
        diag_norm = [
            max(0, min(1000, int(round(oy1 / max(1, orig_h) * 1000)))),
            max(0, min(1000, int(round(ox1 / max(1, orig_w) * 1000)))),
            max(0, min(1000, int(round(oy2 / max(1, orig_h) * 1000)))),
            max(0, min(1000, int(round(ox2 / max(1, orig_w) * 1000)))),
        ]

    ascii_map = render_ascii_layout_map(cw, ch, logo_rect, soal_rect, badges, diag_card)

    return CardSegmentation(
        is_rich_card=True,
        card_rect=card_rect,
        layout_type=layout,
        logo_rect=logo_rect,
        soal_rect=soal_rect,
        option_badges=badges,
        option_rects=opt_rects,
        stem_rect=stem_rect,
        diagram_rect_card=diag_card,
        diagram_bbox_norm=diag_norm,
        ascii_layout_map=ascii_map,
    )
