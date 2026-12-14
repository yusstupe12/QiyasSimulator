"""Pixel color-space watermark separator for Arabic Qiyas question cards.

Separates crisp foreground text ink (dark navy, dark teal, dark green, solid black)
from multi-layer anti-piracy watermarks:
  1. Pale blue open-book background wash
  2. Pastel pink / pastel mint / light-gray rotated user-ID stamps (e.g. 1145205542)
  3. Bright/dark red copyright banners (©2024 elmonsf.com ALMONSEF...)
  4. Medium-to-dark neutral gray repeated copyright lines behind dark-navy/black question text
"""

from __future__ import annotations

import cv2
import numpy as np


def clean_card_watermarks(
    bgr: np.ndarray,
    strip_red_copyright: bool = True,
) -> tuple[np.ndarray, np.ndarray]:
    """Return (clean_text_bgr, binary_ink_mask) with all watermark layers whitened.

    `clean_text_bgr` preserves smooth anti-aliased edges of real foreground text
    for high-accuracy Arabic OCR.
    `binary_ink_mask` is uint8 (0 or 255) for pixel-to-ASCII/glyph matching and 2D math parsing.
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

    # 1. Red / maroon copyright headers & red promo captions
    is_red_wm = (r - b > 36) & (r - g > 30) & (r > 92)

    # 2. Pastel pink / rose rotated ID stamps on white background (lum > 160 so pink overlapping dark black digits NEVER punches holes!)
    is_pink_wm = (r > 165) & (r - b > 10) & (minc > 135) & (lum > 160)

    # 3. Pastel mint / pale green rotated ID stamps on white background (preserves dark text underneath!)
    is_mint_wm = (g > 165) & (r > 128) & (minc > 135) & (lum > 160)

    # 4. Neutral gray ALMONSEF copyright lines & gray rotated IDs:
    #    Gray watermarks have low chroma (sat_diff <= 18) and min channel >= 88.
    #    Real black text core has lum < 92 (including dark maroon/olive pixels where pink/mint overlaps black ink!).
    is_gray_wm = (sat_diff <= 18) & (minc >= 88)

    # 5. Pale blue open-book wash
    is_pale_wash = (minc >= 165) & (lum >= 185)

    # Core foreground text ink:
    # (a) Crisp solid black / dark charcoal / watermark-crossed dark text (lum < 118 where not red banner or neutral gray)
    is_dark_neutral = (lum < 105) & (sat_diff <= 48) & (~is_red_wm)
    # (b) Signature Al-Monsef dark-navy / dark-teal / cyan-blue / dark-green stem text
    is_dark_teal_blue = (r < 105) & (b >= r + 12) & (lum < 155)
    is_dark_green_ink = (r < 92) & (g >= r + 12) & (lum < 138) & (b < 145)

    core_ink = is_dark_neutral | is_dark_teal_blue | is_dark_green_ink
    if strip_red_copyright:
        core_ink = core_ink & (~is_red_wm)
    core_ink = core_ink & (~is_pink_wm) & (~is_mint_wm) & (~is_gray_wm) & (~is_pale_wash)

    ink_mask = (core_ink.astype(np.uint8)) * 255

    # Remove tiny isolated 1-2px watermark dust specks in binary mask
    # while keeping genuine small punctuation/dots (>= 5px)
    fringe = cv2.dilate(ink_mask, np.ones((3, 3), np.uint8), iterations=1) > 0
    keep = core_ink | (
        fringe
        & (lum < 195)
        & (~is_red_wm if strip_red_copyright else True)
        & (~is_pink_wm)
        & (~is_mint_wm)
        & (~((sat_diff <= 16) & (minc >= 118)))
    )

    clean_bgr = np.full_like(bgr, 255)
    clean_bgr[keep] = bgr[keep]

    # Pull dark-teal/navy text luminance down to crisp dark charcoal for maximum OCR stability
    clean_gray = cv2.cvtColor(clean_bgr, cv2.COLOR_BGR2GRAY)
    boost = core_ink & (clean_gray > 65)
    if np.any(boost):
        boosted = np.clip((clean_gray[boost].astype(np.float32) - 42.0) * 0.52, 8, 78).astype(np.uint8)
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

    is_bg = (minc >= 220) | ((minc >= 188) & (lum >= 205))
    is_pastel_id = (minc >= 150) & (lum >= 175) & (sat <= 85)
    is_pale_gray = (sat <= 16) & (minc >= 186)

    fg = (~is_bg) & (~is_pastel_id) & (~is_pale_gray)
    return (fg.astype(np.uint8)) * 255
