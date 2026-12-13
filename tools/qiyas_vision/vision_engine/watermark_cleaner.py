"""Pixel color-space watermark separator for Arabic Qiyas question cards.

Separates crisp foreground text ink (dark navy, dark teal, dark green, charcoal/black)
from multi-layer anti-piracy watermarks:
  1. Pale blue open-book background wash
  2. Pastel pink / pastel mint / light-gray rotated user-ID stamps (e.g. 1145205542)
  3. Bright/dark red copyright banners (©2024 elmonsf.com ALMONSEF...)
  4. Medium-gray repeated copyright lines behind question text

Produces both:
  - Smooth anti-aliased cleaned BGR image for high-accuracy cursive Arabic OCR
  - Crisp binary ink mask for pixel-to-ASCII/glyph matching and 2D math parsing
"""

from __future__ import annotations

import cv2
import numpy as np


def clean_card_watermarks(
    bgr: np.ndarray,
    strip_red_copyright: bool = True,
) -> tuple[np.ndarray, np.ndarray]:
    """Return (clean_text_bgr, binary_ink_mask) with watermarks whitened.

    `clean_text_bgr` preserves anti-aliased grayscale/color edges of real dark text
    so WinRT Arabic OCR stays razor sharp.
    `binary_ink_mask` is uint8 (0 or 255 where 255 = foreground text ink).
    """
    if bgr.size == 0:
        return bgr.copy(), np.zeros(bgr.shape[:2], dtype=np.uint8)

    b = bgr[:, :, 0].astype(np.int16)
    g = bgr[:, :, 1].astype(np.int16)
    r = bgr[:, :, 2].astype(np.int16)

    maxc = np.maximum(np.maximum(r, g), b)
    minc = np.minimum(np.minimum(r, g), b)
    sat_diff = maxc - minc
    lum = (0.299 * r + 0.587 * g + 0.114 * b).astype(np.float32)

    # 1. Red / maroon copyright text & captions (high R relative to G and B)
    is_red_wm = (r - b > 38) & (r - g > 32) & (r > 95)

    # 2. Pastel pink / light red rotated ID stamps
    is_pink_wm = (r > 145) & (r - b > 14) & (minc > 110)

    # 3. Pastel mint / lime rotated ID stamps (high G, moderate-high R/B)
    is_mint_wm = (g > 155) & (r > 120) & (minc > 110)

    # 4. Medium-to-light neutral gray watermarks (repeated ALMONSEF lines & gray IDs)
    # Real black text core has lum < 108; medium gray watermark core sits at 118..235.
    is_gray_wm = (sat_diff <= 26) & (minc >= 118)

    # 5. Pale blue open-book wash
    is_pale_wash = (minc >= 165) & (lum >= 185)

    # Core foreground text ink:
    # (a) Crisp dark charcoal / black text (option text, dark stems, math symbols)
    is_dark_neutral = (lum < 110) & (sat_diff <= 45) & (~is_red_wm)
    # (b) Signature Al-Monsef dark-navy / dark-teal / cyan-blue / dark-green stem text
    #     Notice teal question text can have B up to 210, G up to 155, while R stays low (< 92)!
    is_dark_teal_blue = (r < 95) & (b >= r + 15) & (lum < 155)
    is_dark_green_ink = (r < 85) & (g >= r + 15) & (lum < 135) & (b < 145)

    core_ink = is_dark_neutral | is_dark_teal_blue | is_dark_green_ink
    if strip_red_copyright:
        core_ink = core_ink & (~is_red_wm)
    core_ink = core_ink & (~is_pink_wm) & (~is_mint_wm) & (~is_gray_wm) & (~is_pale_wash)

    ink_mask = (core_ink.astype(np.uint8)) * 255

    # Keep immediate 1-px anti-aliased fringe around real text strokes for OCR clarity,
    # while rejecting bright red or very faint pixels in the fringe.
    fringe = cv2.dilate(ink_mask, np.ones((3, 3), np.uint8), iterations=1) > 0
    keep = core_ink | (
        fringe
        & (lum < 215)
        & (~is_red_wm if strip_red_copyright else True)
        & (~is_pink_wm)
        & (~is_mint_wm)
    )

    clean_bgr = np.full_like(bgr, 255)
    clean_bgr[keep] = bgr[keep]

    # Slightly boost contrast of kept teal/blue text toward dark charcoal for OCR stability
    # by darkening channels proportionally where text is teal-colored.
    clean_gray = cv2.cvtColor(clean_bgr, cv2.COLOR_BGR2GRAY)
    # Pull dark-teal text (gray 90..155 inside core_ink) down toward crisp dark ink (25..75)
    boost = core_ink & (clean_gray > 70)
    if np.any(boost):
        boosted = np.clip((clean_gray[boost].astype(np.float32) - 45.0) * 0.55, 10, 85).astype(np.uint8)
        clean_gray[boost] = boosted

    clean_ocr_bgr = cv2.cvtColor(clean_gray, cv2.COLOR_GRAY2BGR)
    return clean_ocr_bgr, ink_mask


def remove_watermark_pixels_for_diagram(bgr: np.ndarray) -> np.ndarray:
    """Create a foreground mask that keeps colored charts, bars, pies, tables,
    and geometry lines while suppressing only pale washes & rotated pastel IDs."""
    b = bgr[:, :, 0].astype(np.int16)
    g = bgr[:, :, 1].astype(np.int16)
    r = bgr[:, :, 2].astype(np.int16)
    maxc = np.maximum(np.maximum(r, g), b)
    minc = np.minimum(np.minimum(r, g), b)
    sat = maxc - minc
    lum = 0.299 * r + 0.587 * g + 0.114 * b

    # Suppress near-white background & pale blue open-book wash
    is_bg = (minc >= 220) | ((minc >= 188) & (lum >= 205))
    # Suppress pastel pink/mint ID stamps
    is_pastel_id = (minc >= 150) & (lum >= 175) & (sat <= 85)
    # Suppress pale gray repeated copyright lines (keep darker chart gray <= 178)
    is_pale_gray = (sat <= 16) & (minc >= 186)

    fg = (~is_bg) & (~is_pastel_id) & (~is_pale_gray)
    return (fg.astype(np.uint8)) * 255
