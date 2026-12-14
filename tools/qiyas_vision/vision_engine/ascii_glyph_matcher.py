"""Pixel-to-ASCII / Glyph Template Matcher & 2D Math Structure Parser.

Compares normalized foreground pixel grids directly against multi-font rendered
reference glyph bitmaps (and compact ASCII density representations) to recognize:
  - Gold option badge letters: أ، ب، ج، د
  - Eastern-Arabic digits (٠-٩) & Western digits (0-9)
  - Math operators & Arabic math variables (+, -, ×, ÷, =, %, (, ), ,, س, ص, ع, ن, م)
  - 2D spatial math constructs:
      * Stacked fractions -> \\frac{num}{den}
      * RTL Arabic superscripts/exponents -> base^{exp}
"""

from __future__ import annotations

import os
from dataclasses import dataclass
from typing import Sequence

import cv2
import numpy as np
from PIL import Image, ImageDraw, ImageFont

ASCII_RAMP = " .:-=+*#%@"

EASTERN_DIGITS = "٠١٢٣٤٥٦٧٨٩"
WESTERN_DIGITS = "0123456789"
TO_EASTERN = str.maketrans(WESTERN_DIGITS, EASTERN_DIGITS)
TO_WESTERN = str.maketrans(EASTERN_DIGITS, WESTERN_DIGITS)

WINDOWS_FONT_CANDIDATES = [
    r"C:\Windows\Fonts\tahomabd.ttf",
    r"C:\Windows\Fonts\tahoma.ttf",
    r"C:\Windows\Fonts\arialbd.ttf",
    r"C:\Windows\Fonts\arial.ttf",
    r"C:\Windows\Fonts\segoeuib.ttf",
    r"C:\Windows\Fonts\segoeui.ttf",
    r"C:\Windows\Fonts\calibrib.ttf",
    r"C:\Windows\Fonts\timesbd.ttf",
    r"C:\Windows\Fonts\simpo.ttf",
    r"C:\Windows\Fonts\majallab.ttf",
]


@dataclass(frozen=True)
class GlyphTemplate:
    label: str
    ascii_peer: str
    font_name: str
    vec: np.ndarray          # L2-normalized zero-mean float32 vector (28*28)
    binary: np.ndarray       # 28x28 bool mask
    aspect: float            # tight w / h
    fill: float              # foreground pixel fraction in tight box
    holes: int               # number of enclosed background holes


@dataclass
class ComponentBox:
    x: int
    y: int
    w: int
    h: int
    mask: np.ndarray  # uint8 0/255 mask within (w, h)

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
    def area(self) -> int:
        return int(cv2.countNonZero(self.mask))


def bitmap_to_ascii(mask: np.ndarray, cols: int = 12, rows: int = 12) -> str:
    """Render a binary/grayscale glyph mask to a readable ASCII pixel grid."""
    if mask.size == 0:
        return ""
    resized = cv2.resize(mask.astype(np.float32), (cols, rows), interpolation=cv2.INTER_AREA)
    mx = float(resized.max())
    if mx <= 1e-6:
        return "\n".join(" " * cols for _ in range(rows))
    norm = resized / mx
    lines = []
    for r in range(rows):
        row_chars = []
        for c in range(cols):
            idx = int(round(norm[r, c] * (len(ASCII_RAMP) - 1)))
            row_chars.append(ASCII_RAMP[max(0, min(len(ASCII_RAMP) - 1, idx))])
        lines.append("".join(row_chars))
    return "\n".join(lines)


def _count_holes(binary_u8: np.ndarray) -> int:
    """Count enclosed holes inside a glyph binary mask (0/255)."""
    padded = cv2.copyMakeBorder(binary_u8, 2, 2, 2, 2, cv2.BORDER_CONSTANT, value=0)
    contours, hierarchy = cv2.findContours(padded, cv2.RETR_CCOMP, cv2.CHAIN_APPROX_SIMPLE)
    if hierarchy is None:
        return 0
    holes = 0
    for i, h_info in enumerate(hierarchy[0]):
        parent = h_info[3]
        if parent != -1 and cv2.contourArea(contours[i]) >= 4.0:
            holes += 1
    return holes


def _normalize_glyph(mask_u8: np.ndarray, size: int = 28) -> tuple[np.ndarray, np.ndarray, float, float, int]:
    """Crop tightly, pad with aspect preservation into size x size, return features."""
    ys, xs = np.where(mask_u8 > 0)
    if len(xs) == 0:
        z = np.zeros((size, size), dtype=np.float32)
        return z.ravel(), np.zeros((size, size), dtype=bool), 1.0, 0.0, 0

    x1, x2 = int(xs.min()), int(xs.max()) + 1
    y1, y2 = int(ys.min()), int(ys.max()) + 1
    crop = mask_u8[y1:y2, x1:x2]
    ch, cw = crop.shape[:2]
    aspect = cw / max(1.0, float(ch))
    fill = float(np.count_nonzero(crop)) / max(1.0, float(cw * ch))
    holes = _count_holes(crop)

    inner = size - 4
    scale = min(inner / max(1, cw), inner / max(1, ch))
    nw = max(1, int(round(cw * scale)))
    nh = max(1, int(round(ch * scale)))
    interp = cv2.INTER_AREA if scale < 1.0 else cv2.INTER_LINEAR
    resized = cv2.resize(crop, (nw, nh), interpolation=interp)

    canvas = np.zeros((size, size), dtype=np.uint8)
    ox = (size - nw) // 2
    oy = (size - nh) // 2
    canvas[oy : oy + nh, ox : ox + nw] = resized

    binary = canvas >= 96
    # Mild Gaussian blur improves cross-font thickness tolerance for ZNCC
    blurred = cv2.GaussianBlur(canvas.astype(np.float32), (3, 3), 0.7)
    vec = blurred.ravel()
    vec = vec - vec.mean()
    norm = float(np.linalg.norm(vec))
    if norm > 1e-6:
        vec = vec / norm
    return vec, binary, aspect, fill, holes


def _render_char_mask(ch: str, font_path: str, font_size: int = 44) -> np.ndarray | None:
    try:
        font = ImageFont.truetype(font_path, font_size)
    except Exception:
        return None
    img = Image.new("L", (font_size * 3, font_size * 3), 0)
    draw = ImageDraw.Draw(img)
    draw.text((font_size, font_size // 2), ch, fill=255, font=font)
    arr = np.array(img, dtype=np.uint8)
    if np.count_nonzero(arr >= 96) < 6:
        return None
    _, bw = cv2.threshold(arr, 96, 255, cv2.THRESH_BINARY)
    return bw


class _VectorBank:
    """Contiguous NumPy matrix view of a template bank for single-shot BLAS scoring (~50x faster on budget CPUs)."""

    def __init__(self, templates: Sequence[GlyphTemplate]) -> None:
        self.labels = [t.label for t in templates]
        self.peers = [t.ascii_peer for t in templates]
        if templates:
            self.vecs = np.stack([t.vec for t in templates]).astype(np.float32)               # (N, 784)
            self.bins = np.stack([t.binary.ravel() for t in templates]).astype(np.float32)   # (N, 784)
            self.bin_sums = self.bins.sum(axis=1)                                            # (N,)
            self.aspects = np.array([t.aspect for t in templates], dtype=np.float32)         # (N,)
            self.fills = np.array([t.fill for t in templates], dtype=np.float32)             # (N,)
            self.holes = np.array([t.holes for t in templates], dtype=np.int32)              # (N,)
        else:
            self.vecs = np.zeros((0, 784), dtype=np.float32)
            self.bins = np.zeros((0, 784), dtype=np.float32)
            self.bin_sums = np.zeros((0,), dtype=np.float32)
            self.aspects = np.zeros((0,), dtype=np.float32)
            self.fills = np.zeros((0,), dtype=np.float32)
            self.holes = np.zeros((0,), dtype=np.int32)


def _get_template_cache_path() -> str | None:
    local_app = os.environ.get("LOCALAPPDATA")
    if not local_app:
        return None
    cache_dir = os.path.join(local_app, "QiyasSimulator", "VisionCache")
    try:
        os.makedirs(cache_dir, exist_ok=True)
        return os.path.join(cache_dir, "glyph_bank_v2.npz")
    except Exception:
        return None


class AsciiGlyphMatcher:
    """Multi-font pixel-to-ASCII/Unicode glyph matcher and 2D math parser (vectorized + disk-cached)."""

    def __init__(self) -> None:
        self.fonts = [f for f in WINDOWS_FONT_CANDIDATES if os.path.exists(f)]
        self.badge_templates: list[GlyphTemplate] = []
        self.math_templates: list[GlyphTemplate] = []
        if not self._try_load_cache():
            self._build_templates()
            self._try_save_cache()
        self._badge_vbank = _VectorBank(self.badge_templates)
        self._math_vbank = _VectorBank(self.math_templates)

    def _try_load_cache(self) -> bool:
        path = _get_template_cache_path()
        if not path or not os.path.exists(path):
            return False
        try:
            with np.load(path, allow_pickle=False) as data:
                font_sig = str(data["font_sig"].item())
                if font_sig != "|".join(self.fonts):
                    return False
                for prefix, target in (("b", self.badge_templates), ("m", self.math_templates)):
                    labels = data[f"{prefix}_labels"].tolist()
                    peers = data[f"{prefix}_peers"].tolist()
                    vecs = data[f"{prefix}_vecs"]
                    bins = data[f"{prefix}_bins"]
                    aspects = data[f"{prefix}_aspects"]
                    fills = data[f"{prefix}_fills"]
                    holes = data[f"{prefix}_holes"]
                    for i in range(len(labels)):
                        target.append(
                            GlyphTemplate(
                                str(labels[i]),
                                str(peers[i]),
                                "cached",
                                vecs[i].astype(np.float32),
                                bins[i].reshape(28, 28).astype(bool),
                                float(aspects[i]),
                                float(fills[i]),
                                int(holes[i]),
                            )
                        )
            return len(self.badge_templates) > 0 and len(self.math_templates) > 0
        except Exception:
            self.badge_templates.clear()
            self.math_templates.clear()
            return False

    def _try_save_cache(self) -> None:
        path = _get_template_cache_path()
        if not path:
            return
        try:
            payload: dict[str, np.ndarray] = {"font_sig": np.array("|".join(self.fonts))}
            for prefix, src in (("b", self.badge_templates), ("m", self.math_templates)):
                payload[f"{prefix}_labels"] = np.array([t.label for t in src])
                payload[f"{prefix}_peers"] = np.array([t.ascii_peer for t in src])
                payload[f"{prefix}_vecs"] = np.stack([t.vec for t in src]).astype(np.float32)
                payload[f"{prefix}_bins"] = np.stack([t.binary.ravel() for t in src]).astype(np.uint8)
                payload[f"{prefix}_aspects"] = np.array([t.aspect for t in src], dtype=np.float32)
                payload[f"{prefix}_fills"] = np.array([t.fill for t in src], dtype=np.float32)
                payload[f"{prefix}_holes"] = np.array([t.holes for t in src], dtype=np.int32)
            np.savez_compressed(path, **payload)
        except Exception:
            pass

    def _build_templates(self) -> None:
        # 1. Option badge letters (أ، ب، ج، د)
        badge_chars = [("أ", "A"), ("ب", "B"), ("ج", "C"), ("د", "D")]
        for ch, peer in badge_chars:
            for fp in self.fonts[:7]:
                mask = _render_char_mask(ch, fp, font_size=46)
                if mask is None:
                    continue
                vec, binary, aspect, fill, holes = _normalize_glyph(mask)
                self.badge_templates.append(
                    GlyphTemplate(ch, peer, os.path.basename(fp), vec, binary, aspect, fill, holes)
                )

        # 2. Digits, operators, and common Arabic math variables
        math_chars = [
            ("٠", "0"), ("١", "1"), ("٢", "2"), ("٣", "3"), ("٤", "4"),
            ("٥", "5"), ("٦", "6"), ("٧", "7"), ("٨", "8"), ("٩", "9"),
            ("+", "+"), ("-", "-"), ("×", "*"), ("÷", "/"), ("=", "="),
            ("(", "("), (")", ")"), ("،", ","), ("%", "%"), ("٪", "%"),
            ("س", "x"), ("ص", "y"), ("ع", "z"), ("ن", "n"), ("م", "m"),
        ]
        for ch, peer in math_chars:
            for fp in self.fonts:
                mask = _render_char_mask(ch, fp, font_size=44)
                if mask is None:
                    continue
                vec, binary, aspect, fill, holes = _normalize_glyph(mask)
                self.math_templates.append(
                    GlyphTemplate(ch, peer, os.path.basename(fp), vec, binary, aspect, fill, holes)
                )

        # Synthetic geometric primitives for crisp font-independent matching of ٠ (dot/diamond), - (bar), ١ (vertical)
        self._add_synthetic_primitives()

    def _add_synthetic_primitives(self) -> None:
        # Crisp Eastern-Arabic zero (٠) variants: diamond & filled circle
        for shape in ("circle", "diamond"):
            m = np.zeros((32, 32), dtype=np.uint8)
            if shape == "circle":
                cv2.circle(m, (16, 16), 9, 255, -1)
            else:
                pts = np.array([[16, 6], [26, 16], [16, 26], [6, 16]], np.int32)
                cv2.fillPoly(m, [pts], 255)
            vec, binary, aspect, fill, holes = _normalize_glyph(m)
            self.math_templates.append(GlyphTemplate("٠", "0", f"synth_{shape}", vec, binary, aspect, fill, holes))

        # Crisp minus (-) bar
        m = np.zeros((32, 32), dtype=np.uint8)
        m[13:19, 4:28] = 255
        vec, binary, aspect, fill, holes = _normalize_glyph(m)
        self.math_templates.append(GlyphTemplate("-", "-", "synth_minus", vec, binary, aspect, fill, holes))

        # Crisp equals (=)
        m = np.zeros((32, 32), dtype=np.uint8)
        m[9:14, 4:28] = 255
        m[19:24, 4:28] = 255
        vec, binary, aspect, fill, holes = _normalize_glyph(m)
        self.math_templates.append(GlyphTemplate("=", "=", "synth_eq", vec, binary, aspect, fill, holes))

        # Crisp multiplication (×)
        m = np.zeros((32, 32), dtype=np.uint8)
        cv2.line(m, (6, 6), (26, 26), 255, 4)
        cv2.line(m, (26, 6), (6, 26), 255, 4)
        vec, binary, aspect, fill, holes = _normalize_glyph(m)
        self.math_templates.append(GlyphTemplate("×", "*", "synth_times", vec, binary, aspect, fill, holes))

        # Crisp plus (+)
        m = np.zeros((32, 32), dtype=np.uint8)
        cv2.line(m, (16, 4), (16, 28), 255, 4)
        cv2.line(m, (4, 16), (28, 16), 255, 4)
        vec, binary, aspect, fill, holes = _normalize_glyph(m)
        self.math_templates.append(GlyphTemplate("+", "+", "synth_plus", vec, binary, aspect, fill, holes))

        # Crisp tall Eastern-Arabic one (١)
        m = np.zeros((40, 20), dtype=np.uint8)
        m[4:36, 7:13] = 255
        vec, binary, aspect, fill, holes = _normalize_glyph(m)
        self.math_templates.append(GlyphTemplate("١", "1", "synth_one", vec, binary, aspect, fill, holes))

    def _score_against_bank(
        self,
        mask_u8: np.ndarray,
        bank: Sequence[GlyphTemplate],
        allowed_labels: set[str] | None = None,
    ) -> list[tuple[str, float, str]]:
        """Vectorized NumPy scoring of a glyph binary mask against a template bank (~50x faster on budget CPUs)."""
        vbank = self._badge_vbank if bank is self.badge_templates else self._math_vbank
        if vbank.vecs.shape[0] == 0:
            return []

        vec, binary, aspect, fill, holes = _normalize_glyph(mask_u8)
        bin_f = binary.ravel().astype(np.float32)
        bin_sum = float(bin_f.sum())

        # 1. Single BLAS matrix-vector ZNCC across all templates simultaneously
        zncc = vbank.vecs @ vec

        # 2. Vectorized Dice overlap
        inter = vbank.bins @ bin_f
        denom = bin_sum + vbank.bin_sums
        dice = np.where(denom > 0.0, (2.0 * inter) / np.maximum(1.0, denom), 0.0)

        # 3. Aspect-ratio, fill, and hole penalties
        ar_max = np.maximum(aspect, vbank.aspects)
        ar_min = np.maximum(0.05, np.minimum(aspect, vbank.aspects))
        ar_pen = np.maximum(0.0, (ar_max / ar_min - 1.35) * 0.28)
        fill_pen = np.maximum(0.0, np.abs(fill - vbank.fills) - 0.22) * 0.30
        hole_adj = np.where(
            (vbank.holes == holes) & (holes > 0),
            0.04,
            np.where(vbank.holes != holes, -0.05, 0.0),
        )

        scores = 0.62 * zncc + 0.38 * dice - ar_pen - fill_pen + hole_adj

        best_per_label: dict[str, tuple[float, str]] = {}
        for i, sc_val in enumerate(scores.tolist()):
            lbl = vbank.labels[i]
            if allowed_labels is not None and lbl not in allowed_labels:
                continue
            prev = best_per_label.get(lbl)
            if prev is None or sc_val > prev[0]:
                best_per_label[lbl] = (sc_val, vbank.peers[i])

        ranked = [(lbl, sc, peer) for lbl, (sc, peer) in best_per_label.items()]
        ranked.sort(key=lambda item: -item[1])
        return ranked

    def match_badge_letter(self, badge_bgr: np.ndarray) -> tuple[str, float, dict[str, float]]:
        """Match the dark Arabic letter inside a detected gold option circle (أ، ب، ج، د)."""
        if badge_bgr.size == 0:
            return "أ", 0.0, {"أ": 0.0, "ب": 0.0, "ج": 0.0, "د": 0.0}

        h, w = badge_bgr.shape[:2]
        # Crop inner 72% circle to avoid the dark-gold outer ring border
        cy, cx = h * 0.5, w * 0.5
        rad = min(h, w) * 0.38
        yy, xx = np.ogrid[:h, :w]
        inside = ((xx - cx) ** 2 + (yy - cy) ** 2) <= rad ** 2

        gray = cv2.cvtColor(badge_bgr, cv2.COLOR_BGR2GRAY)
        # Dark ink inside gold circle (gold background is bright ~195..240, letter is dark < 135)
        inner_vals = gray[inside]
        if inner_vals.size == 0:
            return "أ", 0.0, {"أ": 0.0, "ب": 0.0, "ج": 0.0, "د": 0.0}

        thresh = min(145, int(np.percentile(inner_vals, 25)) + 30)
        mask = np.zeros((h, w), dtype=np.uint8)
        mask[inside & (gray < thresh)] = 255

        # Remove tiny outer border specks touching the circular clip edge
        if cv2.countNonZero(mask) < 8:
            return "أ", 0.0, {"أ": 0.0, "ب": 0.0, "ج": 0.0, "د": 0.0}

        ranked = self._score_against_bank(mask, self.badge_templates)
        scores = {lbl: sc for lbl, sc, _ in ranked}
        best_lbl, best_sc, _ = ranked[0]
        return best_lbl, best_sc, scores

    def match_math_glyph(
        self,
        comp: ComponentBox,
        median_h: float,
        baseline_y2: float,
        is_superscript: bool = False,
    ) -> tuple[str, float]:
        """Match a single connected/grouped math component to its Unicode/ASCII peer."""
        ar = comp.w / max(1.0, float(comp.h))
        rel_h = comp.h / max(1.0, median_h)
        fill = comp.area / max(1.0, float(comp.w * comp.h))

        # 1. Pure horizontal flat minus sign (-)
        if ar >= 2.0 and comp.h <= max(9, median_h * 0.34):
            return "-", 0.94

        # 2. Clean tall vertical Eastern-Arabic one (١): very slender, straight, high fill
        if ar <= 0.42 and rel_h >= 0.52 and fill >= 0.56:
            # Verify it isn't a curved parenthesis '(' or ')' by checking horizontal center deviation
            ys, xs = np.where(comp.mask > 0)
            if len(xs) > 0:
                top_x = float(xs[ys < comp.h * 0.25].mean()) if np.any(ys < comp.h * 0.25) else comp.w * 0.5
                mid_x = float(xs[(ys >= comp.h * 0.35) & (ys <= comp.h * 0.65)].mean()) if np.any((ys >= comp.h * 0.35) & (ys <= comp.h * 0.65)) else comp.w * 0.5
                bot_x = float(xs[ys > comp.h * 0.75].mean()) if np.any(ys > comp.h * 0.75) else comp.w * 0.5
                curvature = abs(mid_x - 0.5 * (top_x + bot_x))
                if curvature <= max(2.2, comp.w * 0.26):
                    return "١", 0.92

        # 3. Small Eastern-Arabic zero (٠) vs decimal comma (،) vs minus (-)
        # Guard: real Eastern-Arabic ٠ is a small dot (<= 17px tall, rel_h <= 0.45); NEVER short-circuit a 31x31 '×' operator!
        if not is_superscript and rel_h <= 0.46 and comp.w <= median_h * 0.54 and comp.h <= 18:
            if ar >= 1.85:
                return "-", 0.88
            # In Arabic math fonts (Tahoma/Arial Bold), Eastern-Arabic zero (٠) is a compact diamond/dot
            # (near-square ar ~ 0.68..1.45, centered vertically near mid-line).
            # Decimal comma (،) hangs AT/BELOW the bottom baseline AND is slender/curved (ar < 0.66).
            sits_very_low = comp.y2 >= baseline_y2 - max(2.0, median_h * 0.12)
            if sits_very_low and ar < 0.66:
                return "،", 0.88
            if fill >= 0.42 and 0.62 <= ar <= 1.55:
                return "٠", 0.90
            ranked_small = self._score_against_bank(comp.mask, self.math_templates, {"٠", "،", "-"})
            return ranked_small[0][0], ranked_small[0][1]

        # 4. Score against full math template bank
        ranked = self._score_against_bank(comp.mask, self.math_templates)
        if not ranked:
            return "?", 0.0

        best_lbl, best_sc, _ = ranked[0]

        # Never match tiny/medium low mark as parenthesis '(' or ')' — real parens are full height!
        if best_lbl in ("(", ")") and rel_h < 0.66 and not is_superscript:
            if comp.y >= baseline_y2 - median_h * 0.55:
                return "،", 0.84
            for lbl, sc, _ in ranked[1:]:
                if lbl not in ("(", ")") and sc >= best_sc - 0.14:
                    best_lbl, best_sc = lbl, sc
                    break

        # Disambiguate ١ vs wide shapes
        if best_lbl == "١" and ar > 0.68:
            for lbl, sc, _ in ranked[1:]:
                if lbl != "١" and sc > best_sc - 0.12:
                    best_lbl, best_sc = lbl, sc
                    break

        # Real Eastern-Arabic ٠ is NEVER full digit height (> 0.60 * median_h)
        if best_lbl == "٠" and rel_h > 0.60 and not is_superscript:
            for lbl, sc, _ in ranked[1:]:
                if lbl != "٠" and sc > best_sc - 0.14:
                    best_lbl, best_sc = lbl, sc
                    break

        # Disambiguate ٥ (has 1 enclosed hole) vs ٠/٧/٨
        holes = _count_holes(comp.mask)
        if best_lbl in ("٠", "٨", "٧") and holes == 1 and rel_h >= 0.52:
            for lbl, sc, _ in ranked:
                if lbl in ("٥", "٩") and sc >= best_sc - 0.15:
                    best_lbl, best_sc = lbl, sc
                    break

        return best_lbl, best_sc

    def _extract_components(self, ink_mask: np.ndarray) -> list[ComponentBox]:
        """Extract cleaned connected components from a binary ink mask (0/255)."""
        if ink_mask.size == 0 or cv2.countNonZero(ink_mask) == 0:
            return []

        num, labels, stats, _ = cv2.connectedComponentsWithStats(ink_mask, connectivity=8)
        raw: list[ComponentBox] = []
        for i in range(1, num):
            x = int(stats[i, cv2.CC_STAT_LEFT])
            y = int(stats[i, cv2.CC_STAT_TOP])
            w = int(stats[i, cv2.CC_STAT_WIDTH])
            h = int(stats[i, cv2.CC_STAT_HEIGHT])
            area = int(stats[i, cv2.CC_STAT_AREA])
            if area < 3 or (w <= 1 and h <= 1):
                continue
            sub = ((labels[y : y + h, x : x + w] == i).astype(np.uint8)) * 255
            raw.append(ComponentBox(x, y, w, h, sub))

        # Split abnormally tall narrow components where a raised superscript touched a base digit
        raw = self._split_touching_superscripts(raw)
        # Heal tiny 1-2px micro-cuts punched into single digits/minus bars by crossing watermarks
        # (e.g., P08 '-', P24 '٤', P29 '١', P47 '٦')
        raw = self._heal_watermark_microcuts(raw)
        return self._group_multipart_glyphs(raw)

    @staticmethod
    def _heal_watermark_microcuts(comps: list[ComponentBox]) -> list[ComponentBox]:
        """Rejoin two glyph fragments separated by <= 2px that clearly belong to one cut digit or minus bar."""
        if len(comps) <= 1:
            return comps
        comps = sorted(comps, key=lambda c: (c.x, c.y))
        used = [False] * len(comps)
        healed: list[ComponentBox] = []

        for i, a in enumerate(comps):
            if used[i]:
                continue
            group = [i]
            used[i] = True
            changed = True
            while changed:
                changed = False
                gx1 = min(comps[k].x for k in group)
                gy1 = min(comps[k].y for k in group)
                gx2 = max(comps[k].x2 for k in group)
                gy2 = max(comps[k].y2 for k in group)
                gw, gh = gx2 - gx1, gy2 - gy1
                for j, b in enumerate(comps):
                    if used[j]:
                        continue
                    x_gap = max(0, max(gx1, b.x) - min(gx2, b.x2))
                    y_gap = max(0, max(gy1, b.y) - min(gy2, b.y2))
                    x_ov = min(gx2, b.x2) - max(gx1, b.x)
                    y_ov = min(gy2, b.y2) - max(gy1, b.y)
                    merged_w = max(gx2, b.x2) - min(gx1, b.x)
                    merged_h = max(gy2, b.y2) - min(gy1, b.y)

                    # Case 1: Horizontally nicked minus bar (two flat stubs <= 2px apart horizontally, strong Y overlap)
                    horiz_cut_minus = (
                        gh <= 10 and b.h <= 10 and x_gap <= 2 and y_ov >= 4 and merged_w <= 34
                    )
                    # Case 2: Vertically nicked digit stroke (<= 2px vertical gap, overlapping X, total height <= 42px)
                    # Guard: do NOT fuse two stacked '=' bars (both flat w > 1.8*h) or a small dot above a tall glyph (y_gap >= 3)
                    both_flat = (gw > gh * 1.6 and b.w > b.h * 1.6)
                    vert_cut_digit = (
                        not both_flat
                        and y_gap <= 2
                        and x_ov >= 2
                        and merged_h <= 56
                        and merged_w <= 28
                    )
                    if horiz_cut_minus or vert_cut_digit:
                        group.append(j)
                        used[j] = True
                        changed = True

            if len(group) == 1:
                healed.append(comps[group[0]])
            else:
                nx1 = min(comps[k].x for k in group)
                ny1 = min(comps[k].y for k in group)
                nx2 = max(comps[k].x2 for k in group)
                ny2 = max(comps[k].y2 for k in group)
                canvas = np.zeros((ny2 - ny1, nx2 - nx1), dtype=np.uint8)
                for k in group:
                    c = comps[k]
                    canvas[c.y - ny1 : c.y2 - ny1, c.x - nx1 : c.x2 - nx1] |= c.mask
                healed.append(ComponentBox(nx1, ny1, nx2 - nx1, ny2 - ny1, canvas))
        return healed

    @staticmethod
    def _split_touching_superscripts(comps: list[ComponentBox]) -> list[ComponentBox]:
        """Split a tall narrow blob where a raised superscript dot barely touched the top tip of a baseline digit
        (e.g., `٠` of exponent `١٠` touching top of `٢` in `٢٠^{١٠}` on P03!)."""
        if len(comps) < 2:
            return comps
        heights = sorted(c.h for c in comps if c.h >= 12)
        if not heights:
            return comps
        # Use 25th-percentile height among tall glyphs so one 64px merged blob never skews typical_h!
        typical_h = float(heights[max(0, len(heights) // 4)])
        if typical_h < 14:
            return comps

        out: list[ComponentBox] = []
        for c in comps:
            if (c.h >= typical_h * 1.50 or c.h >= 48) and c.w <= c.h * 0.62 and c.h >= 36:
                row_counts = (c.mask > 0).sum(axis=1)
                lo = max(4, int(c.h * 0.16))
                hi = min(c.h - 10, int(c.h * 0.56))
                if hi > lo:
                    neck_rel = int(np.argmin(row_counts[lo:hi])) + lo
                    neck_px = int(row_counts[neck_rel])
                    top_max = int(row_counts[:neck_rel].max()) if neck_rel > 0 else 0
                    bot_max = int(row_counts[neck_rel + 1 :].max()) if neck_rel + 1 < c.h else 0
                    # Genuine pinch neck: <= 6px wide (or <= 42% of max width) with substantial ink above and below
                    if neck_px <= max(6, int(max(top_max, bot_max) * 0.42)) and top_max >= 4 and bot_max >= 6:
                        top_mask = c.mask[:neck_rel, :].copy()
                        bot_mask = c.mask[neck_rel + 1 :, :].copy()
                        for sub_m, y_off in ((top_mask, c.y), (bot_mask, c.y + neck_rel + 1)):
                            ys, xs = np.where(sub_m > 0)
                            if len(xs) >= 4:
                                tx1, tx2 = int(xs.min()), int(xs.max()) + 1
                                ty1, ty2 = int(ys.min()), int(ys.max()) + 1
                                out.append(ComponentBox(c.x + tx1, y_off + ty1, tx2 - tx1, ty2 - ty1, sub_m[ty1:ty2, tx1:tx2]))
                        continue
            out.append(c)
        return out

    def _group_multipart_glyphs(self, comps: list[ComponentBox]) -> list[ComponentBox]:
        """Merge vertical multi-part math symbols: =, ÷, %, ٪, :, and dotted Arabic variables (ن)."""
        if len(comps) <= 1:
            return comps

        used = [False] * len(comps)
        merged: list[ComponentBox] = []

        # Sort left to right
        comps = sorted(comps, key=lambda c: (c.x, c.y))

        for i, a in enumerate(comps):
            if used[i]:
                continue
            group = [i]
            used[i] = True

            # Check for vertically aligned partner components (e.g., = bars, ن dot, % dots, ÷ dots)
            changed = True
            while changed:
                changed = False
                gx1 = min(comps[k].x for k in group)
                gy1 = min(comps[k].y for k in group)
                gx2 = max(comps[k].x2 for k in group)
                gy2 = max(comps[k].y2 for k in group)
                gw = gx2 - gx1
                gh = gy2 - gy1

                for j, b in enumerate(comps):
                    if used[j]:
                        continue
                    # Horizontal overlap check
                    x_ov = min(gx2, b.x2) - max(gx1, b.x)
                    min_w = min(gw, b.w)
                    # Vertical gap
                    y_gap = max(0, max(gy1, b.y) - min(gy2, b.y2))

                    # Case 1: Equals sign (=) — two horizontal bars stacked closely
                    a_bar = (gw / max(1, gh) >= 1.6) and gh <= 10
                    b_bar = (b.w / max(1, b.h) >= 1.6) and b.h <= 10
                    if a_bar and b_bar and x_ov >= 0.55 * min_w and y_gap <= max(12, int(gw * 0.65)):
                        group.append(j)
                        used[j] = True
                        changed = True
                        continue

                    # Case 2: Small dot directly above/below a bowl/bar/slash (ن, ÷, %, ٪, :, أ)
                    # Guard: tighten y_gap <= 12px so raised exponent '٠' (y_gap ~ 20px above base '٢' on P03)
                    # never merges into the base digit, while genuine 'ن' dots (y_gap ~ 1-8px on P40) ALWAYS merge!
                    b_is_dot = b.w <= 12 and b.h <= 12 and b.area <= 95
                    g_is_dot = gw <= 12 and gh <= 12
                    if b_is_dot and x_ov >= 0.25 * b.w and y_gap <= min(12, max(8, int(max(gh, 12) * 0.42))):
                        is_long_frac = (gw / max(1, gh) >= 2.2) and gw >= 22
                        if not is_long_frac:
                            group.append(j)
                            used[j] = True
                            changed = True
                            continue
                    if g_is_dot and not b_is_dot and x_ov >= 0.25 * gw and y_gap <= min(12, max(8, int(max(b.h, 12) * 0.42))):
                        is_long_frac = (b.w / max(1, b.h) >= 2.2) and b.w >= 22
                        if not is_long_frac:
                            group.append(j)
                            used[j] = True
                            changed = True
                            continue

            if len(group) == 1:
                merged.append(comps[group[0]])
            else:
                nx1 = min(comps[k].x for k in group)
                ny1 = min(comps[k].y for k in group)
                nx2 = max(comps[k].x2 for k in group)
                ny2 = max(comps[k].y2 for k in group)
                canvas = np.zeros((ny2 - ny1, nx2 - nx1), dtype=np.uint8)
                for k in group:
                    c = comps[k]
                    canvas[c.y - ny1 : c.y2 - ny1, c.x - nx1 : c.x2 - nx1] |= c.mask
                merged.append(ComponentBox(nx1, ny1, nx2 - nx1, ny2 - ny1, canvas))

        return merged

    def is_likely_math_expression(self, ink_mask: np.ndarray) -> bool:
        """Heuristic pixel check: True if mask looks like isolated math/digits rather than cursive Arabic prose."""
        comps = self._extract_components(ink_mask)
        if not comps:
            return False

        # Count wide cursive-word connected components (Arabic ligatures are wide relative to height,
        # excluding thin horizontal bars/fractions and isolated س/ص).
        tall_heights = [c.h for c in comps if c.h >= 10]
        med_h = float(np.median(tall_heights)) if tall_heights else float(np.median([c.h for c in comps]))
        wide_cursive = 0
        for c in comps:
            ar = c.w / max(1.0, float(c.h))
            is_thin_bar = ar >= 2.0 and c.h <= max(9, med_h * 0.35)
            # An Arabic word ligature typically has width > 2.25 * med_h and height > 0.45 * med_h
            if not is_thin_bar and c.w > max(38, med_h * 2.15) and c.h >= med_h * 0.42:
                wide_cursive += 1

        if wide_cursive >= 1:
            return False
        return len(comps) <= 18

    def parse_math_mask_detailed(
        self, ink_mask: np.ndarray, depth: int = 0
    ) -> tuple[str, float, float, bool, int, float]:
        """Parse a cleaned binary math ink mask into Arabic/LaTeX string with detailed confidence metrics.

        Returns (parsed_text, mean_confidence, min_confidence, has_latex_structure, comp_count, max_comp_aspect).
        """
        if ink_mask.size == 0 or cv2.countNonZero(ink_mask) == 0 or depth > 3:
            return "", 0.0, 0.0, False, 0, 0.0

        comps = self._extract_components(ink_mask)
        if not comps:
            return "", 0.0, 0.0, False, 0, 0.0

        comp_count = len(comps)
        # Max aspect ratio of non-bar glyphs (helps distinguish isolated digits from cursive Arabic ligatures)
        non_bar_aspects = [
            c.w / max(1.0, float(c.h))
            for c in comps
            if not (c.w / max(1.0, float(c.h)) >= 2.0 and c.h <= 10)
        ]
        max_comp_aspect = max(non_bar_aspects) if non_bar_aspects else 1.0

        # Step 1: Detect stacked fractions (horizontal bar with ink above AND below)
        h_img, w_img = ink_mask.shape[:2]
        fraction_tokens: list[tuple[int, int, int, int, str, float]] = []
        consumed_indices: set[int] = set()

        for idx, c in enumerate(comps):
            ar = c.w / max(1.0, float(c.h))
            if ar >= 2.2 and c.w >= 16 and c.h <= 10:
                pad_x = max(6, int(c.w * 0.18))
                above = [
                    j for j, o in enumerate(comps)
                    if j != idx and o.y2 <= c.y + 4 and o.cx >= c.x - pad_x and o.cx <= c.x2 + pad_x
                ]
                below = [
                    j for j, o in enumerate(comps)
                    if j != idx and o.y >= c.y2 - 4 and o.cx >= c.x - pad_x and o.cx <= c.x2 + pad_x
                ]
                if above and below:
                    consumed_indices.add(idx)
                    consumed_indices.update(above)
                    consumed_indices.update(below)

                    num_x1 = min(comps[j].x for j in above)
                    num_y1 = min(comps[j].y for j in above)
                    num_x2 = max(comps[j].x2 for j in above)
                    num_y2 = max(comps[j].y2 for j in above)
                    num_mask = np.zeros((num_y2 - num_y1, num_x2 - num_x1), dtype=np.uint8)
                    for j in above:
                        o = comps[j]
                        num_mask[o.y - num_y1 : o.y2 - num_y1, o.x - num_x1 : o.x2 - num_x1] |= o.mask

                    den_x1 = min(comps[j].x for j in below)
                    den_y1 = min(comps[j].y for j in below)
                    den_x2 = max(comps[j].x2 for j in below)
                    den_y2 = max(comps[j].y2 for j in below)
                    den_mask = np.zeros((den_y2 - den_y1, den_x2 - den_x1), dtype=np.uint8)
                    for j in below:
                        o = comps[j]
                        den_mask[o.y - den_y1 : o.y2 - den_y1, o.x - den_x1 : o.x2 - den_x1] |= o.mask

                    num_str, num_sc, _ = self.parse_math_mask(num_mask, depth + 1)
                    den_str, den_sc, _ = self.parse_math_mask(den_mask, depth + 1)
                    frac_latex = f"\\frac{{{num_str.strip()}}}{{{den_str.strip()}}}"
                    fx1 = min(c.x, num_x1, den_x1)
                    fy1 = min(c.y, num_y1, den_y1)
                    fx2 = max(c.x2, num_x2, den_x2)
                    fy2 = max(c.y2, num_y2, den_y2)
                    fraction_tokens.append((fx1, fy1, fx2, fy2, frac_latex, (num_sc + den_sc) * 0.5))

        remaining = [c for i, c in enumerate(comps) if i not in consumed_indices]

        # Estimate main baseline height and bottom from the LOWEST tall components & fractions
        # Exclude very tall slender parentheses '(' / ')' (h >= 46px, ar <= 0.34) from inflating base_h (fixes P08 '×'!),
        # while NEVER excluding normal 35px digits like '١' (keeps P03 '١٠^{٢٠}' 100% intact!).
        ref_heights = [c.h for c in remaining if c.h >= 12]
        if not ref_heights:
            ref_heights = [c.h for c in remaining] or [24]
        non_paren_heights = [c.h for c in remaining if c.h >= 12 and not (c.h >= 46 and c.w / max(1.0, float(c.h)) <= 0.34)]
        base_h = float(np.percentile(non_paren_heights or ref_heights, 75))

        tall_remaining = [c for c in remaining if c.h >= base_h * 0.62]
        if tall_remaining:
            base_y2 = float(np.percentile([c.y2 for c in tall_remaining], 85))
            on_base = [c for c in tall_remaining if c.y2 >= base_y2 - base_h * 0.30]
            base_y1 = float(np.median([c.y for c in on_base])) if on_base else (base_y2 - base_h)
            # Re-measure base_h from actual baseline glyphs (not smaller superscripts!)
            if on_base:
                base_h = max(base_h, float(np.median([c.h for c in on_base])))
            base_yc = (base_y1 + base_y2) * 0.5
        elif fraction_tokens:
            base_y1 = float(np.median([f[1] for f in fraction_tokens]))
            base_y2 = float(np.median([f[3] for f in fraction_tokens]))
            base_yc = (base_y1 + base_y2) * 0.5
            base_h = max(base_h, (base_y2 - base_y1) * 0.50)
        else:
            base_y1, base_y2, base_yc = 0.0, float(h_img), h_img * 0.5

        # Step 2: Separate genuine superscripts (exponents) from baseline tokens
        baseline_items: list[dict] = []
        sup_items: list[dict] = []
        has_latex = len(fraction_tokens) > 0

        for fx1, fy1, fx2, fy2, ftext, fsc in fraction_tokens:
            baseline_items.append({
                "x": fx1, "y": fy1, "x2": fx2, "y2": fy2,
                "cx": (fx1 + fx2) * 0.5, "cy": (fy1 + fy2) * 0.5,
                "text": ftext, "score": fsc, "is_frac": True,
            })

        VALID_EXP_CHARS = set(EASTERN_DIGITS + "-سصعنم")

        for c in remaining:
            is_raised = (
                (len(tall_remaining) > 0 or len(fraction_tokens) > 0)
                and c.y < base_y1 - max(2.0, base_h * 0.06)
                and c.y2 <= base_y2 - base_h * 0.30
                and c.cy <= base_y1 + base_h * 0.28
                and (base_y1 - c.y2) <= base_h * 0.72
                and c.h <= base_h * 0.86
                and c.area >= 18
            )
            # Also catch small raised zero dot (e.g. `٠` in `^{٢٠}` or `^{١٠}`) ONLY if another raised digit sits right beside it!
            if not is_raised and (len(tall_remaining) > 0 or len(fraction_tokens) > 0):
                has_raised_neighbor = any(
                    o is not c and o.y < base_y1 - 2 and o.y2 <= base_y2 - base_h * 0.30 and o.area >= 18
                    and min(abs(c.x - o.x2), abs(o.x - c.x2)) <= max(24, base_h * 0.9)
                    for o in remaining
                )
                if has_raised_neighbor:
                    is_raised = (
                        c.y2 <= base_y1 + 2
                        and (base_y1 - c.y2) <= base_h * 0.72
                        and c.h <= base_h * 0.45
                        and c.area >= 10
                    )

            lbl, sc = self.match_math_glyph(c, base_h, base_y2, is_superscript=is_raised)
            if is_raised and (lbl not in VALID_EXP_CHARS or sc < 0.50):
                if c.y2 <= base_y1 - 2 and c.area < 45:
                    continue
                is_raised = False

            item = {
                "x": c.x, "y": c.y, "x2": c.x2, "y2": c.y2,
                "cx": c.cx, "cy": c.cy,
                "text": lbl, "score": sc, "is_frac": False,
            }
            # Promote baseline variable/digit sitting immediately adjacent to a superscript cluster
            # and clearly elevated above baseline bottom (e.g., `ع` next to `٤` in `١^{٤ع}` on P14!)
            if is_raised:
                sup_items.append(item)
            else:
                baseline_items.append(item)

        # Second pass: promote elevated math-variable companions sitting right next to a superscript (e.g., `ع` in `٤ع`!)
        if sup_items and baseline_items:
            promoted = []
            still_base = []
            for b in baseline_items:
                if (
                    not b["is_frac"]
                    and b["text"] in ("س", "ص", "ع", "ن", "م")
                    and b["y"] < base_y1 - 1
                    and b["y2"] <= base_y2 - base_h * 0.16
                    and any(
                        abs(b["y"] - s["y"]) <= base_h * 0.45
                        and min(abs(b["x"] - s["x2"]), abs(s["x"] - b["x2"])) <= max(16, base_h * 0.75)
                        for s in sup_items
                    )
                ):
                    promoted.append(b)
                else:
                    still_base.append(b)
            if promoted:
                sup_items.extend(promoted)
                baseline_items = still_base

        # Step 3: Sort baseline tokens left-to-right and group adjacent superscripts
        baseline_items.sort(key=lambda t: t["x"])
        sup_items.sort(key=lambda t: t["x"])

        sup_clusters: list[dict] = []
        for s in sup_items:
            if sup_clusters and (s["x"] - sup_clusters[-1]["x2"]) <= max(20, base_h * 0.95):
                cl = sup_clusters[-1]
                cl["x2"] = max(cl["x2"], s["x2"])
                cl["cx"] = (cl["x"] + cl["x2"]) * 0.5
                cl["items"].append(s)
            else:
                sup_clusters.append({
                    "x": s["x"], "x2": s["x2"], "cx": s["cx"],
                    "y": s["y"], "y2": s["y2"],
                    "items": [s],
                })

        # Attach each superscript cluster to its nearest base token
        if sup_clusters and baseline_items:
            for cl in sup_clusters:
                cl_text = self._fix_arabic_rtl_monomials("".join(it["text"] for it in cl["items"]))
                cl_score = float(np.mean([it["score"] for it in cl["items"]]))
                best_base = None
                best_dist = 1e9
                for bi, b in enumerate(baseline_items):
                    if b["text"] in ("+", "-", "×", "÷", "=", "،"):
                        continue
                    if b["x"] <= cl["cx"] <= b["x2"]:
                        dist = abs(b["cx"] - cl["cx"]) * 0.4
                    elif b["x"] >= cl["x"] - base_h * 0.45:
                        dist = max(0.0, b["x"] - cl["x2"]) + 4.0
                    else:
                        dist = max(0.0, cl["x"] - b["x2"]) + 28.0
                    if dist < best_dist:
                        best_dist = dist
                        best_base = bi

                if best_base is not None and best_dist <= max(52.0, base_h * 2.1):
                    has_latex = True
                    host = best_base
                    # If the superscript sits upper-left of a parenthesized group `( ... )`
                    # (RTL Arabic math notation for (\frac{1}{10})^{2} and (0,1)^{2}!),
                    # attach the exponent to the CLOSING right parenthesis `)`!
                    if baseline_items[host]["text"] == "(":
                        close_idx = None
                        for k in range(host + 1, len(baseline_items)):
                            if baseline_items[k]["text"] == ")":
                                close_idx = k
                                break
                        if close_idx is not None:
                            host = close_idx
                    elif baseline_items[host]["text"] in EASTERN_DIGITS:
                        while (
                            host + 1 < len(baseline_items)
                            and baseline_items[host + 1]["text"] in EASTERN_DIGITS
                            and baseline_items[host + 1]["x"] - baseline_items[host]["x2"] <= max(20, base_h * 0.90)
                        ):
                            host += 1
                    baseline_items[host]["exp"] = cl_text
                    baseline_items[host]["exp_score"] = cl_score

        # Step 4: Assemble clean expression string with proper RTL binary-operator order!
        tokens_ltr: list[tuple[str, bool]] = []
        scores: list[float] = []
        buf: list[str] = []

        def flush_buf() -> None:
            if buf:
                tok = self._fix_arabic_rtl_monomials("".join(buf))
                tokens_ltr.append((tok, False))
                buf.clear()

        paren_depth = 0
        for idx, item in enumerate(baseline_items):
            txt = item["text"]
            scores.append(item["score"])
            if "exp" in item:
                txt = f"{txt}^{{{item['exp']}}}"
                scores.append(item["exp_score"])

            if txt == "(":
                paren_depth += 1
                buf.append(txt)
            elif txt.startswith(")"):
                paren_depth = max(0, paren_depth - 1)
                buf.append(txt)
            elif txt in ("+", "×", "÷", "=") and paren_depth == 0:
                flush_buf()
                tokens_ltr.append((txt, True))
            elif txt == "-" and paren_depth == 0:
                has_left = len(buf) > 0 or (len(tokens_ltr) > 0 and not tokens_ltr[-1][1])
                has_right = idx + 1 < len(baseline_items)
                if has_left and has_right and not (buf and buf[-1] == "("):
                    flush_buf()
                    tokens_ltr.append(("-", True))
                else:
                    buf.append("-")
            else:
                buf.append(txt)
        flush_buf()

        has_bin_op = any(is_op for _, is_op in tokens_ltr)
        if has_bin_op and len(tokens_ltr) >= 3:
            tokens_rtl = list(reversed(tokens_ltr))
            result = " ".join(tok for tok, _ in tokens_rtl).strip()
        else:
            result = "".join(tok for tok, _ in tokens_ltr).strip()

        # Normalize standalone trailing minus on negative options ("١١-" -> "-١١", "٧س-" -> "-٧س")
        if result.endswith("-") and result.count("-") == 1 and len(result) >= 2:
            core = result[:-1].strip()
            if core and not any(op in core for op in ("+", "×", "÷", "=")):
                result = f"-{core}"

        # Normalize decimal/zero edge cases cleanly:
        import re as _re
        # 1) Lone ')' directly between digits without matching '(' is ALWAYS a decimal comma (e.g. ٠)٠٤ -> ٠،٠٤)
        if "(" not in result:
            result = _re.sub(r"([٠-٩])\)([٠-٩])", r"\1،\2", result)
        # 2) Trailing comma after digits is ALWAYS diamond zero (e.g. ١٣، -> ١٣٠, ٩٩٩،، -> ٩٩٩٠٠)
        result = _re.sub(r"([٠-٩])(،+)(?=\s|$|[\-\+×÷=)])", lambda m: m.group(1) + ("٠" * len(m.group(2))), result)
        # 3) Leading double comma before digits (e.g. ،،١ -> ٠،١)
        result = _re.sub(r"(^|\s)،،([٠-٩])", r"\1٠،\2", result)
        # 4) Fix (-٢) if reversed inside parens as (٢-) -> (-٢), and flip reversed parens `)- (٢` -> `(-٢)`
        result = _re.sub(r"\)\s*-\s*\(\s*([٠-٩]+)", r"(-\1)", result)
        result = _re.sub(r"\(([٠-٩]+)-\)", r"(-\1)", result)
        # 5) Collapse long dotted ellipsis runs (5+ zeros after '=') into '...'
        result = _re.sub(r"=\s*٠{5,}", "= ....", result)

        result = self._fix_arabic_rtl_monomials(result)
        mean_score = float(np.mean(scores)) if scores else 0.0
        min_score = float(np.percentile(scores, 20)) if len(scores) >= 4 else (float(np.min(scores)) if scores else 0.0)
        return result, mean_score, min_score, has_latex, comp_count, max_comp_aspect

    def parse_math_mask(self, ink_mask: np.ndarray, depth: int = 0) -> tuple[str, float, bool]:
        """Parse a cleaned binary math ink mask into Arabic/LaTeX string."""
        text, mean_sc, _, has_latex, _, _ = self.parse_math_mask_detailed(ink_mask, depth)
        return text, mean_sc, has_latex

    @staticmethod
    def _fix_arabic_rtl_monomials(expr: str) -> str:
        """Fix LTR-scanned Arabic math terms like 'س٧' -> '٧س' or '-س٧' -> '-٧س'."""
        import re
        # Leading optional minus, single Arabic math var, followed by Eastern-Arabic digits -> swap to digits + var
        m = re.fullmatch(r"(-?)\s*([سصعنم])\s*([٠-٩]+)", expr)
        if m:
            return f"{m.group(1)}{m.group(3)}{m.group(2)}"
        return expr
