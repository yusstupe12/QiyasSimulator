"""Dedicated Pixel-Color + Spatial-Layout Parser for Arabic Verbal (لفظي) Question Sheets.

Designed for rich multi-question Arabic verbal banks (such as Ehab Abdelazim Crash Course,
solved/unsolved Qiyas verbal compilations, reading comprehension sheets, analogies,
sentence completion, contextual error, and odd-one-out drills):
  1. Auto-strips decorative top/bottom banners & faint peach/mint background watermarks.
  2. Extracts a hue-agnostic solid highlight mask (detecting ANY highlight color:
     yellow, cyan/blue, lime/green, pink/magenta/purple, orange — never limited to yellow!).
  3. Extracts crisp red-ink stem masks & blue section-header masks & horizontal divider rules.
  4. Renders a high-contrast black-on-white OCR image (lifting black text cleanly off cyan/green/
     yellow/pink highlights and darkening red stems) for WinRT `ar-SA` word-level OCR.
  5. Merges fragmented horizontal OCR lines into true RTL visual rows, tags every word with
     (is_red, is_blue, is_highlighted, is_small_note), and parses:
       - Multi-paragraph Reading Comprehension passages (including multi-passage pages & trailing
         cross-page passages via `trailing_stimulus_text`)
       - Numbered & unnumbered RED stems (التناظر اللفظي, إكمال الجمل, الخطأ السياقي, استيعاب المقروء)
       - Mixed black+RED inline Contextual Error stems (wrapping targeted words in `[...]`)
       - 4-column unlabeled Odd-One-Out rows (المفردة الشاذة)
       - Labeled (أ/ب/ج/د) AND unlabeled multi-column option rows (2, 3, or 4 options, 1-row or 2x2)
       - Small-font explanation notes (`المقولة الأصلية...`, `من النص...`, `ملحوظة...`)
"""

from __future__ import annotations

import re
from dataclasses import dataclass, field
from typing import Any

import cv2
import numpy as np

from .winrt_ocr import OcrLine, OcrWord, WinRtArabicOcr

# Banner / header / note keywords
BANNER_KEYWORDS = (
    "الأقسام الأكثر تكرار",
    "كراش كورس",
    "CRASH COURSE",
    "إعداد",
    "إيهاب عبد العظيم",
    "ايهاب عبد العظيم",
    "القسم الأول في الاختبار",
    "القسم الثاني في الاختبار",
    "القسم الثالث في الاختبار",
    "القسم الرابع في الاختبار",
    "القسم الخامس في الاختبار",
)

NOTE_PREFIXES = (
    "المقولة الأصلية",
    "المقوله الاصليه",
    "المقولة الاصلية",
    "من النص",
    "الاجابة تصلح",
    "الإجابة تصلح",
    "ملحوظة",
    "ملاحظة",
    "تأكد من باقي",
    "تاكد من باقي",
    "جار التأكد",
    "جاري التأكد",
    "صيغة أخرى للسؤال السابق",
    "صيغه اخرى للسؤال السابق",
    "اختيارات أخرى",
    "اختيارات اخرى",
)

ARABIC_TO_EASTERN = str.maketrans("0123456789", "٠١٢٣٤٥٦٧٨٩")
EASTERN_TO_ASCII = str.maketrans("٠١٢٣٤٥٦٧٨٩", "0123456789")

# Match an option marker at the beginning of a word token: أ. / أ) / (أ) / أ- / أ: (and ب، ج، د)
# Also tolerates common OCR confusions for ج (ح / خ / ع) when followed by punctuation!
OPT_MARKER_EXACT_RE = re.compile(r"^[\(\[]?\s*([أإآابجحخد])\s*[\)\]\.\-:]\s*$")
OPT_MARKER_PREFIX_RE = re.compile(r"^[\(\[]?\s*([أإآابجحخد])\s*[\)\]\.\-:]\s*(.+)$")
OPT_BARE_LETTER_RE = re.compile(r"^[\(\[]?\s*([أإآابجد])\s*[\)\]]?$")
# Match leading question number like "1." / "12." / "١٠." / "س." / "س-" / "012"
QNUM_PREFIX_RE = re.compile(r"^(?:(?:صيغة|صيغه)\s+(?:أخرى|اخرى)\s+(?:للسؤال\s*)?[\.\-:]?\s*)?(?:س\s*[\.\-:]\s*|[0-9٠-٩]{1,3}\s*[\.\-\)]\s*)")
SECTION_TITLE_RE = re.compile(r"^[0-9٠-٩]{1,3}\s*[\.\-]\s*(?:قسم\b|المبيدات\b|الضفادع\b)")

OPT_CANONICAL = {"أ": "أ", "إ": "أ", "آ": "أ", "ا": "أ", "ب": "ب", "ج": "ج", "ح": "ج", "خ": "ج", "د": "د"}


@dataclass
class TaggedWord:
    x: float
    y: float
    x2: float
    y2: float
    text: str
    is_red: bool = False
    is_blue: bool = False
    is_hl: bool = False

    @property
    def w(self) -> float:
        return max(1.0, self.x2 - self.x)

    @property
    def h(self) -> float:
        return max(1.0, self.y2 - self.y)

    @property
    def cx(self) -> float:
        return (self.x + self.x2) * 0.5

    @property
    def cy(self) -> float:
        return (self.y + self.y2) * 0.5


@dataclass
class VisualRow:
    words: list[TaggedWord]  # Sorted in strict Arabic RTL order (descending cx)
    y: float
    y2: float
    x: float
    x2: float
    med_word_h: float
    red_word_count: int = 0
    blue_word_count: int = 0
    hl_word_count: int = 0

    @property
    def cy(self) -> float:
        return (self.y + self.y2) * 0.5

    @property
    def text(self) -> str:
        return " ".join(w.text for w in self.words).strip()

    @property
    def red_frac(self) -> float:
        return self.red_word_count / max(1, len(self.words))

    @property
    def blue_frac(self) -> float:
        return self.blue_word_count / max(1, len(self.words))


@dataclass
class _DraftQuestion:
    stem_lines: list[str] = field(default_factory=list)
    is_contextual_error_hint: bool = False
    stimulus_text: str = ""
    options: dict[str, str] = field(default_factory=dict)
    option_hl_scores: dict[str, float] = field(default_factory=dict)
    option_order_next: int = 0  # Used when options are unlabeled (like p430)
    explanations: list[str] = field(default_factory=list)
    sub_skill_override: str = ""


def looks_like_colored_verbal_sheet(bgr: np.ndarray) -> bool:
    """Fast visual check: True if page has colored verbal-sheet cues (red stems and/or vivid highlights
    and/or decorative top/bottom banner with multi-line Arabic body text)."""
    h, w = bgr.shape[:2]
    if h < 200 or w < 200:
        return False
    body = bgr[int(h * 0.10) : int(h * 0.88), int(w * 0.03) : int(w * 0.97)]
    b, g, r = cv2.split(body.astype(np.int16))
    red_px = int(np.count_nonzero((r - g >= 38) & (r - b >= 38) & (r >= 110) & (g < 150) & (b < 150)))
    hsv = cv2.cvtColor(body, cv2.COLOR_BGR2HSV)
    H, S, V = hsv[:, :, 0], hsv[:, :, 1], hsv[:, :, 2]
    is_peach_wm = (H <= 22) & (S < 100) & (V > 205)
    is_red = (r - g >= 35) & (r - b >= 35) & (r >= 105) & (g < 155) & (b < 155)
    is_blue = (b - r >= 25) & (V < 210) & (r < 145)
    hl_px = int(np.count_nonzero((S >= 65) & (V >= 165) & (~is_red) & (~is_blue) & (~is_peach_wm)))
    # Require either noticeable red stem text OR vivid highlight bars
    return red_px >= max(350, int(body.size * 0.00015)) or hl_px >= max(600, int(body.size * 0.00025))


def _strip_decorative_banners(bgr: np.ndarray) -> tuple[np.ndarray, int]:
    """Detect and crop decorative full-width top/bottom course banners (e.g. Ehab Crash Course header/footer)
    without ever clipping actual body text on plain pages."""
    h, w = bgr.shape[:2]
    hsv = cv2.cvtColor(bgr, cv2.COLOR_BGR2HSV)
    S = hsv[:, :, 1]
    V = hsv[:, :, 2]

    # Decorative header/footer rows have high colored/dark graphic fill across a wide horizontal span
    graphic = ((S >= 42) & (V <= 235)) | (V <= 95)
    row_cov = graphic.mean(axis=1)

    y_top = 0
    # Scan top 14% for a full-width decorative banner (cov >= 0.14 in top 7% dropping to clean white band)
    top_lim = int(h * 0.14)
    if top_lim > 20 and row_cov[: int(h * 0.06)].mean() >= 0.14:
        # Find where the dense top banner ends (look for first quiet band after y=6%..12%)
        # Note: `"CRASH COURSE"` sits right at the bottom edge of Ehab's top banner (~9.0..9.8% of h)
        # while body text starts at ~9.9%..11%.
        quiet_y = int(h * 0.088)
        for y in range(int(h * 0.06), top_lim):
            if row_cov[y] < 0.045:
                quiet_y = y
                break
        # Step past thin `"---- CRASH COURSE ----"` line if present right below the wave
        for y in range(quiet_y, min(h, int(h * 0.115))):
            if row_cov[y] < 0.015:
                y_top = y
        if y_top < int(h * 0.075):
            y_top = quiet_y

    y_bot = h
    bot_lim = int(h * 0.855)
    if h - bot_lim > 20 and row_cov[int(h * 0.93) :].mean() >= 0.14:
        # Walk upward from 94% until decorative teal wave/pen ends (< 0.06 coverage)
        for y in range(int(h * 0.94), bot_lim, -1):
            if row_cov[y] < 0.055:
                y_bot = y
                break

    if y_bot - y_top < int(h * 0.45):
        return bgr, 0
    return bgr[y_top:y_bot, :], y_top


def _extract_color_layers(body_bgr: np.ndarray) -> tuple[np.ndarray, np.ndarray, np.ndarray, np.ndarray, list[int]]:
    """Extract (clean_ocr_bgr, red_mask, blue_mask, hl_mask, hrule_ys) from the banner-cropped body."""
    h, w = body_bgr.shape[:2]
    b = body_bgr[:, :, 0].astype(np.int16)
    g = body_bgr[:, :, 1].astype(np.int16)
    r = body_bgr[:, :, 2].astype(np.int16)

    maxc = np.maximum(np.maximum(r, g), b)
    minc = np.minimum(np.minimum(r, g), b)
    sat_diff = maxc - minc
    lum = (0.299 * r + 0.587 * g + 0.114 * b).astype(np.float32)

    hsv = cv2.cvtColor(body_bgr, cv2.COLOR_BGR2HSV)
    H, S, V = hsv[:, :, 0], hsv[:, :, 1], hsv[:, :, 2]

    # 1. Red stem text ink (covers both vivid crimson p227 & slightly softer red p430)
    is_red = (r - g >= 35) & (r - b >= 35) & (r >= 105) & (g < 155) & (b < 155)
    red_mask = (is_red.astype(np.uint8)) * 255

    # 2. Blue section-header text ink ("1. قسم فاقد الشيء لا يعطيه", "187. المبيدات...")
    #    CRITICAL: Require (b - g >= 18) so CYAN highlights (where g ≈ b!) NEVER misclassify as blue headers!
    is_blue = (b - r >= 28) & (b - g >= 18) & (V < 215) & (r < 145) & (~is_red)
    blue_mask = (is_blue.astype(np.uint8)) * 255

    # 3. Hue-agnostic solid highlight bars (yellow, cyan/blue, lime/green, pink/magenta/purple, orange!)
    #    Suppress only the pale peach background book watermark (H <= 22, S < 100, V > 205)
    is_peach_wm = (H <= 22) & (S < 100) & (V > 205)
    is_hl_raw = (S >= 58) & (V >= 155) & (~is_red) & (~is_blue) & (~is_peach_wm)

    # Close across black letters sitting ON TOP of the highlight strip, then open to retain ONLY solid bars!
    k_close_w = max(9, int(round(w * 0.011)))
    k_close_h = max(5, int(round(h * 0.004)))
    k_open_w = max(14, int(round(w * 0.015)))
    k_open_h = max(9, int(round(h * 0.007)))
    hl_closed = cv2.morphologyEx(
        (is_hl_raw.astype(np.uint8)) * 255,
        cv2.MORPH_CLOSE,
        cv2.getStructuringElement(cv2.MORPH_RECT, (k_close_w, k_close_h)),
    )
    hl_bars = cv2.morphologyEx(
        hl_closed,
        cv2.MORPH_OPEN,
        cv2.getStructuringElement(cv2.MORPH_RECT, (k_open_w, k_open_h)),
    )

    # Dark black text mask (pulls crisp black text cleanly off white paper AND off yellow/cyan/green/pink highlights!)
    # Note: black text on top of bright cyan/yellow/green has V < 148 while highlight background has V >= 165!
    is_black_ink = (
        ((lum < 152) & (sat_diff <= 52) & (~is_red) & (~is_blue))
        | ((V < 142) & (~is_red) & (~is_blue))
    )

    # Keep only highlight bars that genuinely contain or touch dark black text ink (zero graphic false positives!)
    hl_mask = np.zeros((h, w), dtype=np.uint8)
    n_hl, hl_lbl, hl_st, _ = cv2.connectedComponentsWithStats(hl_bars, connectivity=8)
    min_hl_area = max(120, int(w * h * 0.00009))
    for i in range(1, n_hl):
        hx = int(hl_st[i, cv2.CC_STAT_LEFT])
        hy = int(hl_st[i, cv2.CC_STAT_TOP])
        hw = int(hl_st[i, cv2.CC_STAT_WIDTH])
        hh = int(hl_st[i, cv2.CC_STAT_HEIGHT])
        ha = int(hl_st[i, cv2.CC_STAT_AREA])
        if hw >= 16 and hh >= 9 and ha >= min_hl_area and hh <= int(h * 0.09):
            if int(np.count_nonzero(is_black_ink[hy : hy + hh, hx : hx + hw])) >= 12:
                hl_mask[hl_lbl == i] = 255

    # 4. Detect horizontal black divider rules (`────────` separating reading passages / sections)
    hrule_ys: list[int] = []
    dark_u8 = (is_black_ink.astype(np.uint8)) * 255
    min_rule_w = max(110, int(w * 0.14))
    h_opened = cv2.morphologyEx(
        dark_u8,
        cv2.MORPH_OPEN,
        cv2.getStructuringElement(cv2.MORPH_RECT, (min_rule_w, 1)),
    )
    n_hr, _, hr_st, _ = cv2.connectedComponentsWithStats(h_opened, connectivity=8)
    for i in range(1, n_hr):
        rw = int(hr_st[i, cv2.CC_STAT_WIDTH])
        rh = int(hr_st[i, cv2.CC_STAT_HEIGHT])
        ry = int(hr_st[i, cv2.CC_STAT_TOP])
        rx = int(hr_st[i, cv2.CC_STAT_LEFT])
        # Exclude short underlines directly under a highlighted option!
        hl_near = int(np.count_nonzero(hl_mask[max(0, ry - 14) : min(h, ry + rh + 6), rx : rx + rw]))
        if rw >= min_rule_w and rh <= 12 and hl_near < rw * 2:
            hrule_ys.append(ry + rh // 2)
    hrule_ys.sort()

    # 5. Build STUDIO-GRADE smooth anti-aliased black-on-white OCR image!
    #    Mathematical insight: V = max(R, G, B) is AUTOMATICALLY 255 on white paper AND on EVERY vivid
    #    highlight color (yellow 255,255,0 / cyan 0,255,255 / green 0,255,0 / pink 255,0,255 / orange)
    #    while preserving 100% smooth 8-bit anti-aliased edges of black text sitting ON TOP of highlights!
    #    For red stems (high R, low G/B) and blue headers (high B, low R/G), min(R,G,B) gives smooth dark ink!
    clean_gray = V.copy()

    # Smoothly map red stems & their anti-aliased fringes using min(G, B) so red text renders razor-sharp black!
    is_red_zone = (r - g >= 18) & (r - b >= 18) & (r >= 95) & (g < 195) & (b < 195) & (~is_peach_wm)
    clean_gray[is_red_zone] = np.minimum(g[is_red_zone], b[is_red_zone]).clip(0, 255).astype(np.uint8)

    # Smoothly map blue section headers using R channel (require b - g >= 14 so cyan highlights stay bright white!)
    is_blue_zone = (b - r >= 22) & (b - g >= 14) & (V < 225) & (r < 185) & (~is_hl_raw)
    clean_gray[is_blue_zone] = np.clip(r[is_blue_zone], 0, 255).astype(np.uint8)

    # Normalize deeper colored highlights (e.g. purple/pink/teal with V=155..195) smoothly up to 255 white!
    if np.any(hl_mask > 0):
        n_hl_c, hl_lbl_c, hl_st_c, _ = cv2.connectedComponentsWithStats(hl_mask, connectivity=8)
        for ci in range(1, n_hl_c):
            hx = int(hl_st_c[ci, cv2.CC_STAT_LEFT])
            hy = int(hl_st_c[ci, cv2.CC_STAT_TOP])
            hw = int(hl_st_c[ci, cv2.CC_STAT_WIDTH])
            hh = int(hl_st_c[ci, cv2.CC_STAT_HEIGHT])
            comp_m = hl_lbl_c[hy : hy + hh, hx : hx + hw] == ci
            sub_v = clean_gray[hy : hy + hh, hx : hx + hw]
            bg_v = float(np.percentile(sub_v[comp_m], 85)) if np.any(comp_m) else 255.0
            if 135.0 <= bg_v < 245.0:
                scaled = np.clip(sub_v.astype(np.float32) * (255.0 / bg_v), 0, 255).astype(np.uint8)
                sub_v[comp_m] = scaled[comp_m]
                clean_gray[hy : hy + hh, hx : hx + hw] = sub_v

            # Erase thin UNBROKEN horizontal underlines near the bottom of a highlight bar (e.g., p430!)
            # Guard: require an unbroken dark run >= max(32, 0.72 * hw) so genuine Arabic letter baselines are NEVER touched!
            if hw >= 36 and hh >= 10:
                uy1 = hy + int(hh * 0.62)
                uy2 = min(h, hy + hh + 4)
                min_unbroken = max(32, int(hw * 0.72))
                for gy in range(uy1, uy2):
                    row_dark = clean_gray[gy, hx : hx + hw] < 155
                    # Compute longest contiguous True run in row_dark
                    if int(row_dark.sum()) < min_unbroken:
                        continue
                    padded = np.concatenate(([False], row_dark, [False]))
                    diffs = np.diff(padded.astype(np.int8))
                    starts = np.where(diffs == 1)[0]
                    ends = np.where(diffs == -1)[0]
                    if len(starts) == 0:
                        continue
                    lens = ends - starts
                    best_k = int(np.argmax(lens))
                    if int(lens[best_k]) >= min_unbroken:
                        rx1 = hx + int(starts[best_k])
                        rx2 = hx + int(ends[best_k])
                        # Preserve vertical letter strokes crossing cleanly from >= 2px above AND >= 2px below
                        above = clean_gray[max(0, gy - 2), rx1:rx2] < 135
                        below = clean_gray[min(h - 1, gy + 2), rx1:rx2] < 135
                        erase = ~(above & below)
                        clean_gray[gy, rx1:rx2][erase] = 255

    # Whiten faint peach/mint/gray background watermarks (high brightness, low/pale saturation, not near text!)
    is_bg_wm = (clean_gray >= 185) & (~is_red_zone) & (~is_blue_zone)
    clean_gray[is_bg_wm] = 255

    # Also suppress horizontal divider rules (`────────`) on OCR image so WinRT doesn't emit "_____" noise
    if hrule_ys:
        rule_dil = cv2.dilate(h_opened, np.ones((3, 3), np.uint8), iterations=1)
        clean_gray[rule_dil > 0] = 255

    # Gentle contrast stretch on remaining gray text strokes (keeps smooth anti-aliasing!)
    dark_px = clean_gray < 185
    if np.any(dark_px):
        stretched = np.clip((clean_gray[dark_px].astype(np.float32) - 20.0) * 1.15, 0, 220).astype(np.uint8)
        clean_gray[dark_px] = stretched

    clean_ocr_bgr = cv2.cvtColor(clean_gray, cv2.COLOR_GRAY2BGR)
    return clean_ocr_bgr, red_mask, blue_mask, hl_mask, hrule_ys


def _build_visual_rows(
    ocr_lines: list[OcrLine],
    red_mask: np.ndarray,
    blue_mask: np.ndarray,
    hl_mask: np.ndarray,
) -> tuple[list[VisualRow], float]:
    """Tag every OCR word with its pixel color/highlight attributes and merge words sharing a visual row."""
    h, w = red_mask.shape[:2]
    all_words: list[TaggedWord] = []

    for ln in ocr_lines:
        for wd in ln.words:
            txt = wd.text.strip()
            if not txt:
                continue
            x1 = max(0, min(w - 1, int(round(wd.x))))
            y1 = max(0, min(h - 1, int(round(wd.y))))
            x2 = max(x1 + 1, min(w, int(round(wd.x2))))
            y2 = max(y1 + 1, min(h, int(round(wd.y2))))

            box_area = max(1, (x2 - x1) * (y2 - y1))
            red_px = int(np.count_nonzero(red_mask[y1:y2, x1:x2]))
            blue_px = int(np.count_nonzero(blue_mask[y1:y2, x1:x2]))

            # Check highlight with tiny vertical/horizontal margin to catch full highlight strip around letters
            hx1 = max(0, x1 - 3)
            hy1 = max(0, y1 - 4)
            hx2 = min(w, x2 + 3)
            hy2 = min(h, y2 + 4)
            hl_area = max(1, (hx2 - hx1) * (hy2 - hy1))
            hl_px = int(np.count_nonzero(hl_mask[hy1:hy2, hx1:hx2]))

            is_red = (red_px >= max(8, int(box_area * 0.08))) and (red_px > blue_px * 1.5)
            is_blue = (blue_px >= max(10, int(box_area * 0.09))) and (blue_px > red_px * 1.5)
            is_hl = (hl_px >= max(25, int(hl_area * 0.24))) and (not is_red)

            all_words.append(TaggedWord(wd.x, wd.y, wd.x2, wd.y2, txt, is_red=is_red, is_blue=is_blue, is_hl=is_hl))

    if not all_words:
        return [], 24.0

    # Estimate typical body word height (robust median excluding tiny punctuation)
    body_hs = [wd.h for wd in all_words if wd.h >= 10 and wd.w >= 10]
    med_h = float(np.median(body_hs)) if body_hs else 24.0

    # Merge words into visual horizontal rows (critical when WinRT splits wide-gapped 4-column option rows!)
    all_words.sort(key=lambda wd: wd.cy)
    raw_groups: list[list[TaggedWord]] = []
    for wd in all_words:
        placed = False
        for grp in reversed(raw_groups):
            grp_cy = float(np.median([g.cy for g in grp]))
            # Same visual row if vertical centers are within 0.55 * med_h AND strong Y overlap
            if abs(wd.cy - grp_cy) <= max(10.0, med_h * 0.56):
                grp.append(wd)
                placed = True
                break
            if wd.cy - grp_cy > med_h * 1.4:
                break
        if not placed:
            raw_groups.append([wd])

    rows: list[VisualRow] = []
    for grp in raw_groups:
        # Sort words in strict Arabic RTL reading order (rightmost first: descending cx)
        grp.sort(key=lambda wd: -wd.cx)
        ry1 = min(wd.y for wd in grp)
        ry2 = max(wd.y2 for wd in grp)
        rx1 = min(wd.x for wd in grp)
        rx2 = max(wd.x2 for wd in grp)
        whs = [wd.h for wd in grp if len(wd.text) >= 2] or [wd.h for wd in grp]
        rows.append(
            VisualRow(
                words=grp,
                y=ry1,
                y2=ry2,
                x=rx1,
                x2=rx2,
                med_word_h=float(np.median(whs)),
                red_word_count=sum(1 for wd in grp if wd.is_red),
                blue_word_count=sum(1 for wd in grp if wd.is_blue),
                hl_word_count=sum(1 for wd in grp if wd.is_hl),
            )
        )

    rows.sort(key=lambda r: r.cy)
    return rows, med_h


def _clean_option_text(text: str) -> str:
    """Clean student-confidence annotations like '100%' / '١٠٠٪' and stray punctuation from an option."""
    t = text.strip()
    # Strip trailing or inline 100% / ١٠٠% / IOO% / IOO•/• confidence tags
    t = re.sub(r"\s*[1١Il|][0٠Oo]{2}\s*(?:[%٪]|[\.•/]{2,3}|/\.?)?", "", t)
    t = re.sub(r"[%٪]\s*[1١Il|][0٠Oo]{2}\s*", "", t)
    # Strip parenthetical uncertainty notes like "(خيار غير مؤكد)"
    t = re.sub(r"\(\s*خيار\s+غير\s+مؤكد\s*\)", "", t)
    # Strip stray leading OCR-corrupted marker prefix like "C." / "c." / "-" before Arabic word
    t = re.sub(r"^(?:[CcZz]\s*[\.\-\)]\s*|[\-\.•،]+\s*)(?=[\u0621-\u064A])", "", t)
    t = re.sub(r"\s+", " ", t).strip()
    t = t.strip(" .،")
    return t


def _clean_stem_text(text: str) -> str:
    """Clean leading numbering ('1. ', '12. ', 'س. ') and excess whitespace from a verbal stem."""
    t = text.strip()
    # Strip leading "صيغة أخرى للسؤال . س." or "1." / "12." / "012"
    t = QNUM_PREFIX_RE.sub("", t).strip()
    # Handle OCR reading "12." as "012" or "١٢" at very start before Arabic words
    t = re.sub(r"^[0-9٠-٩]{1,3}\s+(?=[\u0621-\u064A\(\[])", "", t).strip()
    t = re.sub(r"\s+", " ", t).strip()
    return t


def _split_row_into_labeled_options(
    row: VisualRow,
    hl_mask: np.ndarray,
    med_h: float = 24.0,
) -> list[tuple[str, str, float]]:
    """Split a visual row containing explicit Arabic option markers (أ./ب./ج./د. or أ)/ب)/ج)/د))
    into [(canonical_label, clean_text, hl_score), ...].

    Handles:
      - Standard markers: `أ.`, `أ)`, `(أ)`, `أ-`, `أ.بسط`, `ج.شمخ`
      - 2-token markers split by WinRT: `['ج', ')صلبة،']`, `['د', ')موت']`, `['ب', '.الاهتمام']`
      - OCR-corrupted single-letter markers after a wide column gap (>= 1.8 * med_h), e.g.,
        `ج.` read as `.`, `-`, `٠`, `ء`, `ح.`, `Z` between `ب` and `د`!
    """
    order_rank = {"أ": 0, "ب": 1, "ج": 2, "د": 3}
    labels_by_rank = ("أ", "ب", "ج", "د")

    # Pass 1: Identify explicit markers among row.words (already sorted RTL!)
    # Each entry: (start_word_idx, content_start_idx, canonical_label, inline_remainder)
    markers: list[tuple[int, int, str, str]] = []
    n_w = len(row.words)
    i = 0
    while i < n_w:
        wd = row.words[i]
        t = wd.text.strip()
        # Check horizontal gap from previous word (big gap => strong column start signal!)
        prev_gap = (row.words[i - 1].x - wd.x2) if i > 0 else 999.0

        m_exact = OPT_MARKER_EXACT_RE.match(t)
        if m_exact:
            raw_ch = m_exact.group(1)
            lbl = OPT_CANONICAL[raw_ch]
            if raw_ch == "ا" and (i > 1 or any(mk[2] == "أ" for mk in markers)):
                i += 1
                continue
            if raw_ch in ("ح", "خ") and prev_gap < max(26.0, med_h * 1.2):
                i += 1
                continue
            markers.append((i, i + 1, lbl, ""))
            i += 1
            continue

        m_pref = OPT_MARKER_PREFIX_RE.match(t)
        if m_pref:
            raw_ch = m_pref.group(1)
            rem = m_pref.group(2).strip()
            lbl = OPT_CANONICAL[raw_ch]
            if raw_ch == "ا" and (i > 1 or any(mk[2] == "أ" for mk in markers)):
                i += 1
                continue
            if raw_ch in ("ح", "خ") and prev_gap < max(26.0, med_h * 1.2):
                i += 1
                continue
            markers.append((i, i + 1, lbl, rem))
            i += 1
            continue

        # 2-token marker: e.g. ['ج', ')صلبة،'] or ['ب', '.الاهتمام'] or ['أ', '-'] or bare 'ب' after huge column gap!
        m_bare = OPT_BARE_LETTER_RE.match(t)
        if m_bare and i + 1 < n_w:
            raw_ch = m_bare.group(1)
            lbl = OPT_CANONICAL[raw_ch]
            nxt = row.words[i + 1].text.strip()
            nxt_gap = wd.x - row.words[i + 1].x2
            if raw_ch != "ا" and nxt and nxt[0] in (".", ")", "-", ":", "]") and nxt_gap <= max(24.0, med_h * 1.1):
                rem = nxt[1:].strip()
                markers.append((i, i + 2, lbl, rem))
                i += 2
                continue
            # Bare single option letter ('أ', 'ب', 'ج', 'د') sitting right at a wide column start (e.g. "ب طردية")
            if raw_ch in ("أ", "ب", "ج", "د") and (i == 0 or prev_gap >= max(36.0, med_h * 1.6)) and nxt_gap <= max(28.0, med_h * 1.2):
                markers.append((i, i + 1, lbl, ""))
                i += 1
                continue

        i += 1

    if not markers:
        return []

    # Filter markers to strictly increasing canonical RTL order (أ < ب < ج < د)
    filtered: list[tuple[int, int, str, str]] = []
    seen: set[str] = set()
    last_rank = -1
    for start_i, cont_i, lbl, rem in markers:
        r = order_rank[lbl]
        if lbl in seen:
            continue
        if r > last_rank:
            filtered.append((start_i, cont_i, lbl, rem))
            seen.add(lbl)
            last_rank = r
    if not filtered:
        return []

    # Pass 1.5: Recover missing leading marker BEFORE filtered[0] (e.g. `النقد البناء  د - التفكير` -> ج + د,
    #           or `(٤) العادات  (د) التقاليد` -> ج + د!)
    if filtered and filtered[0][0] > 0:
        first_start, _, first_lbl, _ = filtered[0]
        first_rank = order_rank[first_lbl]
        if first_rank > 0:
            # Check if there is a genuine content word before first_start
            pre_words = row.words[:first_start]
            pre_text = " ".join(w.text for w in pre_words).strip()
            if re.search(r"[\u0621-\u064A]{2,}", pre_text):
                inferred_lbl = labels_by_rank[first_rank - 1]
                # Strip corrupted leading marker like `(٤)` or `٠` or `C.` if present on word 0
                w0 = pre_words[0].text.strip()
                if re.fullmatch(r"[\(\[]?[0-9٠-٩\.ءZzCcحخع\-]+[\)\]\.\-:]?", w0) and len(pre_words) >= 2:
                    filtered.insert(0, (0, 1, inferred_lbl, ""))
                else:
                    cleaned_w0 = re.sub(r"^[\(\[]?[0-9٠-٩ءZzCcحخع]+[\)\]\.\-:]\s*", "", w0).strip()
                    filtered.insert(0, (0, 1, inferred_lbl, cleaned_w0 or w0))

    # Pass 2: Recover any OCR-corrupted marker sitting after a WIDE horizontal column gap inside a segment!
    # E.g. `ب. بدايتها   [200px gap]   . نسلكها   [150px gap]   د. الطرقات` -> infer missing `ج` at `. نسلكها`!
    wide_gap_thresh = max(46.0, med_h * 2.15)
    expanded: list[tuple[int, int, str, str]] = []
    for mi, (start_i, cont_i, lbl, rem) in enumerate(filtered):
        expanded.append((start_i, cont_i, lbl, rem))
        end_i = filtered[mi + 1][0] if mi + 1 < len(filtered) else n_w
        next_lbl_rank = order_rank[filtered[mi + 1][2]] if mi + 1 < len(filtered) else 4
        cur_rank = order_rank[lbl]

        # Scan words inside this segment for wide column jumps when there is a missing rank between cur_rank and next_lbl_rank
        scan_rank = cur_rank + 1
        for wi in range(max(cont_i, start_i + 1), end_i):
            if scan_rank >= next_lbl_rank or scan_rank > 3:
                break
            gap = row.words[wi - 1].x - row.words[wi].x2
            if gap >= wide_gap_thresh:
                wt = row.words[wi].text.strip()
                # Check if wt is a corrupted marker glyph (., -, ٠, ء, Z, ح, خ, ع, etc.) or starts with punctuation
                if re.fullmatch(r"[\.\-٠ءZzحخع،:؛]+", wt):
                    expanded.append((wi, wi + 1, labels_by_rank[scan_rank], ""))
                else:
                    cleaned_wt = re.sub(r"^[\.\-\)\(٠ءZzحخع]+[\.\-\)\s]+", "", wt).strip()
                    expanded.append((wi, wi + 1, labels_by_rank[scan_rank], cleaned_wt or wt))
                scan_rank += 1

    # Re-sort by start_i and extract each option's clean text & highlight score
    expanded.sort(key=lambda item: item[0])
    out: list[tuple[str, str, float]] = []
    for mi, (start_i, cont_i, lbl, rem) in enumerate(expanded):
        end_i = expanded[mi + 1][0] if mi + 1 < len(expanded) else n_w
        seg_words = row.words[start_i:end_i]
        parts: list[str] = []
        if rem:
            parts.append(rem)
        for sw in row.words[cont_i:end_i]:
            parts.append(sw.text)
        opt_txt = _clean_option_text(" ".join(parts))
        hl_score = _measure_words_highlight_score(seg_words, hl_mask)
        out.append((lbl, opt_txt, hl_score))

    return out


def _split_row_into_spatial_columns(
    row: VisualRow,
    med_h: float,
    hl_mask: np.ndarray,
    min_gap_factor: float = 1.45,
) -> list[tuple[str, float, list[TaggedWord]]]:
    """Split a visual row (sorted RTL: rightmost first) into horizontally separated column clusters."""
    if not row.words:
        return []
    gap_thresh = max(28.0, med_h * min_gap_factor)
    clusters: list[list[TaggedWord]] = [[row.words[0]]]
    for wd in row.words[1:]:
        prev_left = clusters[-1][-1].x
        # In RTL descending order, current word is to the LEFT of previous word -> gap = prev.x - curr.x2
        h_gap = prev_left - wd.x2
        if h_gap >= gap_thresh:
            clusters.append([wd])
        else:
            clusters[-1].append(wd)

    cols: list[tuple[str, float, list[TaggedWord]]] = []
    for cl in clusters:
        txt = _clean_option_text(" ".join(w.text for w in cl))
        hl_sc = _measure_words_highlight_score(cl, hl_mask)
        cols.append((txt, hl_sc, cl))
    return cols


def _measure_words_highlight_score(words: list[TaggedWord], hl_mask: np.ndarray) -> float:
    """Return a robust 0..1+ highlight strength score for a list of words belonging to one option."""
    if not words:
        return 0.0
    h, w = hl_mask.shape[:2]
    total_hl_px = 0
    total_area = 0
    hl_word_hits = 0
    for wd in words:
        # Ignore tiny punctuation or "100%" when measuring option highlight coverage
        if wd.text in (".", "،", ":", "-", ")", "(") or "%" in wd.text or "٪" in wd.text:
            continue
        x1 = max(0, int(round(wd.x)) - 2)
        y1 = max(0, int(round(wd.y)) - 4)
        x2 = min(w, int(round(wd.x2)) + 2)
        y2 = min(h, int(round(wd.y2)) + 4)
        if x2 > x1 and y2 > y1:
            area = (x2 - x1) * (y2 - y1)
            px = int(np.count_nonzero(hl_mask[y1:y2, x1:x2]))
            total_hl_px += px
            total_area += area
            if wd.is_hl or px >= area * 0.25:
                hl_word_hits += 1
    if total_area == 0 or total_hl_px < 45:
        return 0.0
    ratio = total_hl_px / float(total_area)
    # Require either >= 20% area coverage OR >= 150 highlighted pixels on at least one content word
    if ratio < 0.16 and total_hl_px < 150:
        return 0.0
    return ratio + (0.25 if hl_word_hits >= 1 else 0.0)


def _is_banner_or_section_header(row: VisualRow, body_h: int, med_h: float) -> bool:
    txt = row.text
    if any(kw in txt for kw in BANNER_KEYWORDS):
        return True
    if row.blue_frac >= 0.45:
        return True
    if row.med_word_h >= med_h * 1.55 and len(row.words) <= 9:
        return True
    if SECTION_TITLE_RE.match(txt) and row.med_word_h >= med_h * 1.15:
        return True
    # Standalone page number near bottom
    if row.y >= body_h * 0.94 and re.fullmatch(r"[0-9٠-٩]{1,4}", txt):
        return True
    return False


def _is_small_note_row(row: VisualRow, med_h: float) -> bool:
    txt = row.text.lstrip("(. -")
    if any(txt.startswith(pref) for pref in NOTE_PREFIXES):
        return True
    # Noticeably smaller font (<= 73% of normal body height) and not red and not highlighted
    if row.med_word_h <= med_h * 0.73 and row.red_word_count == 0 and row.hl_word_count == 0:
        # Guard: don't misclassify a normal short option row that contains explicit أ./ب./ج./د. markers!
        if not any(OPT_MARKER_EXACT_RE.match(w.text) or OPT_MARKER_PREFIX_RE.match(w.text) for w in row.words):
            return True
    return False


def _is_odd_one_out_row(row: VisualRow, med_h: float, hl_mask: np.ndarray) -> list[tuple[str, float]] | None:
    """Detect unlabeled 4-word Odd-One-Out rows (e.g. '3. خشية  توبة 100%  تفكر 100%  خشوع' or
    '4. نهب  قذف  بهتان  تنايز (منابزة)' or 'صيغة أخرى ( سقوط  تشاءم  رسوب  انخفاض )')."""
    if row.red_word_count > 0:
        return None
    txt = row.text
    # Must NOT have explicit أ./ب./ج./د. option markers
    if _split_row_into_labeled_options(row, hl_mask, med_h):
        return None
    starts_num = bool(re.match(r"^[0-9٠-٩]{1,2}\s*[\.\-\)]\s*", txt))
    starts_alt = txt.startswith("صيغة أخرى") or txt.startswith("صيغه اخرى")
    if not (starts_num or starts_alt):
        return None

    cols = _split_row_into_spatial_columns(row, med_h, hl_mask, min_gap_factor=1.55)
    if len(cols) not in (3, 4):
        return None

    # Each column should be a concise word/short phrase (<= 5 words)
    cleaned_cols: list[tuple[str, float]] = []
    for ci, (ctext, hl_sc, cl_words) in enumerate(cols):
        c = ctext
        if ci == 0:
            # Strip leading "3." / "4." / "صيغة أخرى ("
            c = re.sub(r"^(?:صيغة|صيغه)\s+(?:أخرى|اخرى)\s*\(?\s*", "", c).strip()
            c = re.sub(r"^[0-9٠-٩]{1,2}\s*[\.\-\)]\s*", "", c).strip()
        if ci == len(cols) - 1 and starts_alt:
            c = c.rstrip(") ").strip()
        if not c or len(c.split()) > 5:
            return None
        cleaned_cols.append((c, hl_sc))

    # Strong confirmation: either 4 columns OR at least 1 column is highlighted
    if len(cleaned_cols) == 4 or any(sc > 0 for _, sc in cleaned_cols):
        return cleaned_cols
    return None


def _classify_verbal_subskill(
    stem: str,
    options: dict[str, str],
    has_stimulus: bool,
    is_contextual_hint: bool,
    sub_skill_override: str,
) -> tuple[str, str, str]:
    """Deterministically classify (domain, sub_skill, instruction_header) for Arabic Verbal questions."""
    if sub_skill_override:
        return "لفظي", sub_skill_override, sub_skill_override

    if is_contextual_hint:
        return "لفظي", "الخطأ السياقي", "الخطأ السياقي"

    opts_vals = [v for v in options.values() if v]
    explicit_reading_kw = any(
        kw in stem
        for kw in ("النص", "الفقرة", "القطعة", "الضمير", "يستفاد", "نستنتج", "المراد بكلمة", "علاقة", "الاستفهام", "يعود على", "وفقاً للنص", "وفقا للنص", "المفهوم الخطأ", "غير صحيح")
    )

    # 1. Sentence completion (blanks like ..... or ___ or ....) takes priority unless stem explicitly references reading passage
    if re.search(r"\.{3,}|_{3,}|…{2,}", stem) and not explicit_reading_kw:
        return "لفظي", "إكمال الجمل", "إكمال الجمل"

    # 2. Reading comprehension (attached to passage OR explicitly references النص / الفقرة / الضمير / علاقة / يستفاد)
    if has_stimulus or explicit_reading_kw:
        return "لفظي", "استيعاب المقروء", "استيعاب المقروء"

    # 3. Verbal Analogy (short stem containing ':' between two words, and/or options containing ':')
    if (":" in stem and len(stem.split()) <= 10) or sum(1 for v in opts_vals if ":" in v) >= 2:
        return "لفظي", "التناظر اللفظي", "التناظر اللفظي"

    # 4. Contextual Error (full sentence without '?'/'؟' and without blanks, where options are 1-2 words from the sentence)
    if "؟" not in stem and "?" not in stem and len(stem.split()) >= 5 and opts_vals:
        avg_opt_words = sum(len(v.split()) for v in opts_vals) / len(opts_vals)
        if avg_opt_words <= 2.2:
            return "لفظي", "الخطأ السياقي", "الخطأ السياقي"

    return "لفظي", "عام", "أسئلة الاختيار من متعدد"


def _format_mixed_contextual_stem(row: VisualRow) -> str:
    """Format a mixed black+RED Contextual Error line (like p430 bottom), wrapping consecutive RED words in `[...]`."""
    out: list[str] = []
    in_red = False
    red_buf: list[str] = []
    for wd in row.words:
        if wd.is_red:
            red_buf.append(wd.text)
            in_red = True
        else:
            if in_red and red_buf:
                out.append(f"[{' '.join(red_buf)}]")
                red_buf.clear()
                in_red = False
            out.append(wd.text)
    if red_buf:
        out.append(f"[{' '.join(red_buf)}]")
    return _clean_stem_text(" ".join(out))


def _finalize_draft(draft: _DraftQuestion) -> dict[str, Any] | None:
    """Convert a completed _DraftQuestion into the standard Qiyas Vision question dict."""
    stem = _clean_stem_text(" ".join(draft.stem_lines))
    if len(stem) < 2:
        return None
    # Require at least 1 non-empty option (Ehab's crash course sometimes lists only the 1 remembered answer on a stem!)
    non_empty_opts = {k: v for k, v in draft.options.items() if v}
    if not non_empty_opts:
        return None

    # Pick correct_label from the highest highlight score among the extracted options (ANY highlight color!)
    correct_label = ""
    best_hl = 0.0
    for lbl in ("أ", "ب", "ج", "د"):
        sc = draft.option_hl_scores.get(lbl, 0.0)
        if sc > best_hl and draft.options.get(lbl):
            best_hl = sc
            correct_label = lbl

    domain, sub_skill, inst_header = _classify_verbal_subskill(
        stem,
        draft.options,
        has_stimulus=bool(draft.stimulus_text.strip()),
        is_contextual_hint=draft.is_contextual_error_hint,
        sub_skill_override=draft.sub_skill_override,
    )

    return {
        "domain": domain,
        "sub_skill": sub_skill,
        "difficulty": 3,
        "instruction_header": inst_header,
        "stem": stem,
        "stimulus_text": draft.stimulus_text.strip(),
        "option_a": draft.options.get("أ", ""),
        "option_b": draft.options.get("ب", ""),
        "option_c": draft.options.get("ج", ""),
        "option_d": draft.options.get("د", ""),
        "explanation": "\n".join(draft.explanations).strip(),
        "correct_label": correct_label,
        "diagram_bbox": None,
    }


def _recover_missed_isolated_words(
    clean_ocr_bgr: np.ndarray,
    ocr_lines: list[OcrLine],
    ocr: WinRtArabicOcr,
) -> list[OcrLine]:
    """Recover isolated single Arabic words/options that full-page WinRT OCR skips across wide column gaps
    (e.g. `خشوع` on P227 Q3, `منجل` on P229 Q3, `ضعفك / تشمته / تطمعه` on P430 Q7, `نفاقا / ينه` on P430 Q8)."""
    gray = clean_ocr_bgr[:, :, 0]
    h, w = gray.shape[:2]
    ink = (gray < 168).astype(np.uint8) * 255

    # Erase every bounding box already recognized by full-page WinRT OCR
    for ln in ocr_lines:
        for wd in ln.words:
            x1 = max(0, int(round(wd.x)) - 6)
            y1 = max(0, int(round(wd.y)) - 6)
            x2 = min(w, int(round(wd.x2)) + 6)
            y2 = min(h, int(round(wd.y2)) + 6)
            ink[y1:y2, x1:x2] = 0

    if cv2.countNonZero(ink) < 120:
        return ocr_lines

    # Merge letters of the same missed Arabic word/short phrase horizontally (~22px close), NOT across columns!
    k_w = max(18, int(round(w * 0.017)))
    merged = cv2.morphologyEx(ink, cv2.MORPH_CLOSE, cv2.getStructuringElement(cv2.MORPH_RECT, (k_w, 5)))
    num, _, stats, _ = cv2.connectedComponentsWithStats(merged, connectivity=8)

    recovered_lines = list(ocr_lines)
    # Limit to at most 14 missed chunks per page to stay ultra-fast (~60ms worst case!)
    candidates: list[tuple[int, int, int, int, int]] = []
    for i in range(1, num):
        cx = int(stats[i, cv2.CC_STAT_LEFT])
        cy = int(stats[i, cv2.CC_STAT_TOP])
        cw = int(stats[i, cv2.CC_STAT_WIDTH])
        ch = int(stats[i, cv2.CC_STAT_HEIGHT])
        # Verify genuine dark ink area inside the original un-dilated mask
        raw_area = int(cv2.countNonZero(ink[cy : cy + ch, cx : cx + cw]))
        if cw >= 20 and ch >= 11 and ch <= int(h * 0.06) and cw <= int(w * 0.35) and raw_area >= 135:
            candidates.append((cx, cy, cw, ch, raw_area))

    if not candidates or len(candidates) > 18:
        return ocr_lines

    for cx, cy, cw, ch, _ in candidates:
        px1 = max(0, cx - 8)
        py1 = max(0, cy - 8)
        px2 = min(w, cx + cw + 8)
        py2 = min(h, cy + ch + 8)
        crop_bgr = clean_ocr_bgr[py1:py2, px1:px2]
        crop_mask = (crop_bgr[:, :, 0] < 168).astype(np.uint8) * 255
        txt = ocr.recognize_short_crop_with_anchor(crop_bgr, crop_mask).strip()
        # Only keep if it returned real Arabic word characters (not lone punctuation/noise)
        if re.search(r"[\u0621-\u064A]{2,}", txt):
            # Split multi-word recovered phrase into proportional sub-words in RTL order
            toks = [t for t in txt.split() if t]
            n_t = len(toks)
            wds: list[OcrWord] = []
            for ti, tok in enumerate(toks):
                # RTL order: first token sits on the right, last on the left
                seg_x2 = float(cx + cw) - (cw * ti / n_t)
                seg_x1 = float(cx + cw) - (cw * (ti + 1) / n_t)
                wds.append(OcrWord(text=tok, x=seg_x1, y=float(cy), w=max(2.0, seg_x2 - seg_x1), h=float(ch)))
            recovered_lines.append(OcrLine(text=txt, words=wds, x=float(cx), y=float(cy), w=float(cw), h=float(ch)))

    return recovered_lines


def extract_verbal_sheet(bgr: np.ndarray, ocr: WinRtArabicOcr) -> dict[str, Any]:
    """Parse a full or cropped Arabic Verbal question sheet with multi-color highlight answer detection."""
    body_bgr, _ = _strip_decorative_banners(bgr)
    bh, bw = body_bgr.shape[:2]

    clean_ocr_bgr, red_mask, blue_mask, hl_mask, hrule_ys = _extract_color_layers(body_bgr)
    ocr_lines = ocr.recognize_lines(clean_ocr_bgr, upscale=1.0, pad_px=20)
    ocr_lines = _recover_missed_isolated_words(clean_ocr_bgr, ocr_lines, ocr)
    rows, med_h = _build_visual_rows(ocr_lines, red_mask, blue_mask, hl_mask)

    if not rows:
        return {
            "is_question_page": False,
            "stimulus_text": "",
            "trailing_stimulus_text": "",
            "questions": [],
        }

    # Reject cover / warning / bubble answer-sheet pages (e.g., Al-Monsef P01 & P02)
    full_page_txt = " ".join(r.text for r in rows)
    if any(
        kw in full_page_txt
        for kw in (
            "تنبيه مهم",
            "إخلاء مسؤولية",
            "نموذج الإجابة",
            "ورقة الإجابة",
            "تجميع المنصف",
            "جميع الحقوق محفوظة",
            "الفهرس",
            "زبدة البنوك",
            "غير محلول",
            "المنصف",
            "للمنصف",
            "حقوق الملكية الفكرية",
            "يمنع منعا باتا",
            "مخصص حصريا",
            "ALMONSEF",
            "elmonsf",
        )
    ) or (
        # Reject colorful graphic cover pages where non-white saturated artwork covers > 35% of the page!
        float(np.count_nonzero(cv2.cvtColor(body_bgr, cv2.COLOR_BGR2HSV)[:, :, 1] >= 75)) / max(1, bh * bw) >= 0.35
    ):
        return {
            "is_question_page": False,
            "stimulus_text": "",
            "trailing_stimulus_text": "",
            "questions": [],
        }

    questions: list[dict[str, Any]] = []
    current: _DraftQuestion | None = None
    active_passage_lines: list[str] = []
    passage_used_by_question = False
    in_small_note_block = False
    leading_orphan_options: list[tuple[str, str, float]] = []

    def flush_current() -> None:
        nonlocal current
        if current is not None:
            fin = _finalize_draft(current)
            if fin is not None:
                questions.append(fin)
            current = None

    def get_active_passage() -> str:
        joined = "\n".join(active_passage_lines).strip()
        # Real Qiyas reading passages are >= 70 chars (prevents 20-char stray titles from becoming passages!)
        return joined if len(joined) >= 70 else ""

    rule_idx = 0
    labels_seq = ("أ", "ب", "ج", "د")

    for row in rows:
        # Check if one or more horizontal divider rules (`────────`) sat ABOVE this row!
        crossed_rule = False
        while rule_idx < len(hrule_ys) and hrule_ys[rule_idx] < row.y:
            crossed_rule = True
            rule_idx += 1
        if crossed_rule:
            flush_current()
            active_passage_lines.clear()
            passage_used_by_question = False
            in_small_note_block = False

        # 1. Decorative banner or blue section header -> reset section/passage cleanly
        if _is_banner_or_section_header(row, bh, med_h):
            flush_current()
            active_passage_lines.clear()
            passage_used_by_question = False
            in_small_note_block = False
            continue

        # 2. Small-font explanation note (`المقولة الأصلية...`, `من النص...`, `ملحوظة...`) + multi-line continuation!
        is_note = _is_small_note_row(row, med_h) or (
            in_small_note_block
            and row.red_word_count == 0
            and row.hl_word_count == 0
            and row.med_word_h <= med_h * 0.88
            and not _split_row_into_labeled_options(row, hl_mask, med_h)
            and _is_odd_one_out_row(row, med_h, hl_mask) is None
        )
        if is_note:
            in_small_note_block = True
            note_txt = row.text.strip()
            if current is not None:
                current.explanations.append(note_txt)
            elif questions:
                prev_exp = questions[-1]["explanation"]
                questions[-1]["explanation"] = (f"{prev_exp}\n{note_txt}").strip()
            continue
        in_small_note_block = False

        # 3. Odd-One-Out 4-column unlabeled row (`3. خشية  توبة 100%  تفكر 100%  خشوع`)
        odd_cols = _is_odd_one_out_row(row, med_h, hl_mask)
        if odd_cols is not None:
            flush_current()
            draft = _DraftQuestion(
                stem_lines=["حدد المفردة الشاذة من بين الكلمات التالية:"],
                sub_skill_override="المفردة الشاذة",
            )
            for ci, (ctext, hl_sc) in enumerate(odd_cols[:4]):
                lbl = labels_seq[ci]
                draft.options[lbl] = ctext
                draft.option_hl_scores[lbl] = hl_sc
            fin = _finalize_draft(draft)
            if fin is not None:
                questions.append(fin)
            continue

        # 4. RED stem row (majority red words -> Question Stem!)
        if row.red_frac >= 0.52 and row.red_word_count >= 1:
            row_txt = row.text.strip()
            # Skip short parenthetical red notes like "( صيغة غير دقيقة )" that appear beside options (p330)
            if re.fullmatch(r"\(?\s*صيغ[ةه]\s+غير\s+دقيق[ةه]\s*\)?", row_txt):
                if current is not None:
                    current.explanations.append(row_txt)
                continue

            starts_new_q = bool(QNUM_PREFIX_RE.match(row_txt)) or row_txt.startswith("صيغة أخرى") or row_txt.startswith("صيغه اخرى")
            # Continue an open multi-line red stem if it has NO options yet AND this row doesn't start a new numbered Q
            if current is not None and not current.options and not starts_new_q:
                current.stem_lines.append(row_txt)
            else:
                flush_current()
                passage = get_active_passage()
                if passage:
                    passage_used_by_question = True
                current = _DraftQuestion(
                    stem_lines=[row_txt],
                    stimulus_text=passage,
                )
            continue

        # 5. Mixed Black + RED inline Contextual Error stem (e.g. bottom of p430!)
        if (
            row.red_word_count >= 1
            and 0.12 <= row.red_frac < 0.52
            and len(row.words) >= 5
            and not _split_row_into_labeled_options(row, hl_mask, med_h)
        ):
            flush_current()
            formatted_stem = _format_mixed_contextual_stem(row)
            current = _DraftQuestion(
                stem_lines=[formatted_stem],
                is_contextual_error_hint=True,
            )
            continue

        # 6. Explicit labeled option row (أ./ب./ج./د. or أ)/ب)/ج)/د))
        labeled_opts = _split_row_into_labeled_options(row, hl_mask, med_h)
        if labeled_opts:
            if current is not None:
                for lbl, opt_txt, hl_sc in labeled_opts:
                    if opt_txt:
                        current.options[lbl] = opt_txt
                        current.option_hl_scores[lbl] = max(current.option_hl_scores.get(lbl, 0.0), hl_sc)
            else:
                # Orphan options at the very top of a page (e.g. p300 top whose stem was at bottom of p299)
                leading_orphan_options.extend(labeled_opts)
            continue

        # 7. Unlabeled option row directly underneath an open question (e.g. p430 analogies/fill-in/contextual error!)
        if current is not None:
            # Check if this row splits into 2..4 clean horizontal columns OR has a highlight bar!
            cols = _split_row_into_spatial_columns(row, med_h, hl_mask, min_gap_factor=1.40)
            is_unlabeled_opt_row = (
                (2 <= len(cols) <= 4 and all(len(c[0].split()) <= 7 for c in cols))
                or (len(cols) == 1 and cols[0][1] > 0.0 and len(cols[0][0].split()) <= 8)
            )
            if is_unlabeled_opt_row and current.option_order_next < 4 and not any(k in current.options for k in ("أ", "ب", "ج", "د") if current.option_order_next == 0 and ":" not in cols[0][0] and len(cols) == 1):
                for ctext, hl_sc, _ in cols:
                    if current.option_order_next >= 4:
                        break
                    if ctext:
                        lbl = labels_seq[current.option_order_next]
                        current.options[lbl] = ctext
                        current.option_hl_scores[lbl] = max(current.option_hl_scores.get(lbl, 0.0), hl_sc)
                        current.option_order_next += 1
                continue

        # 8. Otherwise: Black reading-comprehension passage line!
        #    (e.g. `( نص مشابه )`, `نص معاد صياغته ...`, `قطعة السراب`, `1- يقتل الذباب...`, `2- وأمر الذبابة...`)
        row_txt = row.text.strip()
        if len(row_txt) >= 6:
            # If we already finished a question with options and now see a full prose paragraph line,
            # flush the previous question and start a new reading passage!
            if current is not None and current.options:
                flush_current()
                if passage_used_by_question:
                    active_passage_lines.clear()
                    passage_used_by_question = False
            elif current is None and passage_used_by_question and questions:
                active_passage_lines.clear()
                passage_used_by_question = False

            # Strip boilerplate tag "( نص مشابه )" or "نص معاد صياغته" if standalone header line
            if re.fullmatch(r"\(?\s*(?:نص\s+مشابه|نص\s+معاد\s+صياغته)\s*\)?", row_txt):
                continue
            cleaned_p = re.sub(r"^(?:نص\s+معاد\s+صياغته|نص\s+مشابه)\s*[\(\:]?\s*", "", row_txt).strip()
            if cleaned_p:
                active_passage_lines.append(cleaned_p)

    # Flush final question
    flush_current()

    # Determine trailing stimulus text (a reading passage at the bottom of the page with NO questions after it yet!)
    trailing_stimulus = ""
    if active_passage_lines and not passage_used_by_question:
        cand = get_active_passage()
        if len(cand) >= 45:
            trailing_stimulus = cand

    # Page-level stimulus (first non-empty stimulus among questions, or trailing if passage-only page)
    page_stimulus = next((q["stimulus_text"] for q in questions if q.get("stimulus_text")), "")

    return {
        "is_question_page": bool(questions) or bool(trailing_stimulus),
        "stimulus_text": page_stimulus,
        "trailing_stimulus_text": trailing_stimulus,
        "questions": questions,
    }
