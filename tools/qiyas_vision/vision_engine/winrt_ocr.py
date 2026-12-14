"""Fast offline Windows WinRT Arabic OCR wrapper (zero LLM/VLM).

Uses the OS-native `Windows.Media.Ocr` (`ar-SA`) engine with proper RTL
right-to-left word ordering from per-word bounding boxes and clean upscaling
with white border padding for maximum accuracy on isolated crops.
"""

from __future__ import annotations

import asyncio
import os
from dataclasses import dataclass

import cv2
import numpy as np
from PIL import Image, ImageDraw, ImageFont
from winrt.windows.globalization import Language
from winrt.windows.graphics.imaging import BitmapPixelFormat, SoftwareBitmap
from winrt.windows.media.ocr import OcrEngine
from winrt.windows.storage.streams import DataWriter


@dataclass
class OcrWord:
    text: str
    x: float
    y: float
    w: float
    h: float

    @property
    def x2(self) -> float:
        return self.x + self.w

    @property
    def y2(self) -> float:
        return self.y + self.h

    @property
    def cx(self) -> float:
        return self.x + self.w * 0.5

    @property
    def cy(self) -> float:
        return self.y + self.h * 0.5


@dataclass
class OcrLine:
    text: str
    words: list[OcrWord]
    x: float
    y: float
    w: float
    h: float


class WinRtArabicOcr:
    """Reusable Windows WinRT `ar-SA` OCR engine."""

    def __init__(self, lang_tag: str = "ar-SA") -> None:
        self.lang_tag = lang_tag
        self._engine = OcrEngine.try_create_from_language(Language(lang_tag))
        if self._engine is None:
            # Fallback to user profile languages if ar-SA isn't explicitly matched
            self._engine = OcrEngine.try_create_from_user_profile_languages()
        if self._engine is None:
            raise RuntimeError(
                f"Windows OCR engine for '{lang_tag}' is not available. "
                "Install the Arabic (Saudi Arabia) language pack in Windows Settings."
            )
        self._loop = asyncio.new_event_loop()
        font_path = r"C:\Windows\Fonts\arialbd.ttf"
        self._anchor_font = ImageFont.truetype(font_path, 34) if os.path.exists(font_path) else None

    def close(self) -> None:
        if not self._loop.is_closed():
            self._loop.close()

    def recognize_lines(
        self,
        bgr: np.ndarray,
        upscale: float = 1.0,
        pad_px: int = 24,
    ) -> list[OcrLine]:
        """Run OCR on a BGR/grayscale image and return lines sorted top-to-bottom,
        with words inside each line sorted right-to-left (Arabic RTL reading order)."""
        if bgr.size == 0:
            return []

        if bgr.ndim == 2:
            work = cv2.cvtColor(bgr, cv2.COLOR_GRAY2BGR)
        else:
            work = bgr

        if upscale > 1.01:
            work = cv2.resize(
                work,
                (max(1, int(round(work.shape[1] * upscale))), max(1, int(round(work.shape[0] * upscale)))),
                interpolation=cv2.INTER_CUBIC,
            )

        if pad_px > 0:
            work = cv2.copyMakeBorder(
                work, pad_px, pad_px, pad_px, pad_px, cv2.BORDER_CONSTANT, value=(255, 255, 255)
            )

        raw_lines = self._loop.run_until_complete(self._recognize_async(work))

        # Map coordinates back to original unpadded/unscaled image space and collect all words per raw line
        scale = upscale if upscale > 1.01 else 1.0
        raw_mapped: list[OcrLine] = []
        for line_words in raw_lines:
            mapped: list[OcrWord] = []
            for txt, wx, wy, ww, wh in line_words:
                ox = (wx - pad_px) / scale
                oy = (wy - pad_px) / scale
                ow = ww / scale
                oh = wh / scale
                mapped.append(OcrWord(txt, ox, oy, ow, oh))

            if not mapped:
                continue

            lx1 = min(wd.x for wd in mapped)
            ly1 = min(wd.y for wd in mapped)
            lx2 = max(wd.x2 for wd in mapped)
            ly2 = max(wd.y2 for wd in mapped)
            raw_mapped.append(OcrLine(text="", words=mapped, x=lx1, y=ly1, w=lx2 - lx1, h=ly2 - ly1))

        # CRITICAL RTL FIX: WinRT often splits one horizontal Arabic sentence into 2 separate OcrLines
        # at nearly identical Y (e.g., left fragment y=42, right fragment y=44). Sorting by Y alone
        # puts the LEFT half BEFORE the RIGHT half!
        # Cluster lines sharing the same visual horizontal row, then sort ALL words right-to-left (-cx).
        raw_mapped.sort(key=lambda ln: ln.y + ln.h * 0.5)
        row_clusters: list[list[OcrLine]] = []
        for ln in raw_mapped:
            ln_cy = ln.y + ln.h * 0.5
            placed = False
            for cluster in row_clusters:
                # Compare against vertical span of cluster
                cy1 = min(c.y for c in cluster)
                cy2 = max(c.y + c.h for c in cluster)
                c_h = max(1.0, cy2 - cy1)
                c_cy = (cy1 + cy2) * 0.5
                overlap = min(cy2, ln.y + ln.h) - max(cy1, ln.y)
                min_h = max(1.0, min(c_h, ln.h))
                if (overlap >= 0.42 * min_h) or (abs(ln_cy - c_cy) <= 0.52 * min_h):
                    cluster.append(ln)
                    placed = True
                    break
            if not placed:
                row_clusters.append([ln])

        result: list[OcrLine] = []
        for cluster in row_clusters:
            all_words = [wd for ln in cluster for wd in ln.words]
            # Strict Arabic RTL reading order: right-to-left by word horizontal center!
            all_words.sort(key=lambda wd: -wd.cx)
            lx1 = min(wd.x for wd in all_words)
            ly1 = min(wd.y for wd in all_words)
            lx2 = max(wd.x2 for wd in all_words)
            ly2 = max(wd.y2 for wd in all_words)
            text = " ".join(wd.text for wd in all_words).strip()
            result.append(OcrLine(text=text, words=all_words, x=lx1, y=ly1, w=lx2 - lx1, h=ly2 - ly1))

        # Sort merged visual rows strictly top-to-bottom
        result.sort(key=lambda ln: ln.y)
        return result

    def recognize_text(self, bgr: np.ndarray, upscale: float = 1.0, pad_px: int = 24) -> str:
        lines = self.recognize_lines(bgr, upscale=upscale, pad_px=pad_px)
        return "\n".join(ln.text for ln in lines if ln.text).strip()

    def recognize_short_crop_with_anchor(self, clean_bgr: np.ndarray, ink_mask: np.ndarray) -> str:
        """Recognize an isolated short Arabic word/option reliably by normalizing its ink height
        to WinRT's ~34px sweet spot and placing a disposable baseline anchor outside the crop."""
        if self._anchor_font is None or clean_bgr.size == 0:
            return self.recognize_text(clean_bgr, upscale=1.0, pad_px=24)

        ys, xs = np.where(ink_mask > 0)
        if len(xs) == 0:
            return ""

        y1 = max(0, int(ys.min()) - 4)
        y2 = min(clean_bgr.shape[0], int(ys.max()) + 5)
        x1 = max(0, int(xs.min()) - 4)
        x2 = min(clean_bgr.shape[1], int(xs.max()) + 5)
        crop = clean_bgr[y1:y2, x1:x2]
        ch, cw = crop.shape[:2]
        if ch <= 0 or cw <= 0:
            return ""

        # Normalize text height to ~28px (WinRT OCR's sweet spot for single Arabic words like جيد / تنخفض / قمح!)
        sc = float(np.clip(28.0 / max(1, ch), 0.35, 1.85))
        nw = max(1, int(round(cw * sc)))
        nh = max(1, int(round(ch * sc)))
        interp = cv2.INTER_AREA if sc < 1.0 else cv2.INTER_CUBIC
        resized = cv2.resize(crop, (nw, nh), interpolation=interp)

        pad_l = 28
        gap = 38
        canvas_w = pad_l + nw + gap + 240
        canvas_h = max(nh + 44, 82)
        canvas = Image.new("RGB", (canvas_w, canvas_h), (255, 255, 255))
        y_off = (canvas_h - nh) // 2
        canvas.paste(Image.fromarray(cv2.cvtColor(resized, cv2.COLOR_BGR2RGB)), (pad_l, y_off))

        draw = ImageDraw.Draw(canvas)
        anchor_x = pad_l + nw + gap
        draw.text((anchor_x, max(2, y_off - 2)), "الإجابة هي", fill=(20, 20, 20), font=self._anchor_font)

        arr = cv2.cvtColor(np.array(canvas), cv2.COLOR_RGB2BGR)
        lines = self.recognize_lines(arr, upscale=1.0, pad_px=12)

        # Keep ONLY words whose horizontal center lies inside the real crop region (left of anchor)!
        cutoff_x = pad_l + nw + gap * 0.60
        kept_lines = []
        for ln in lines:
            kept_words = [wd.text for wd in ln.words if wd.cx < cutoff_x]
            if kept_words:
                kept_lines.append(" ".join(kept_words))
        return "\n".join(kept_lines).strip()

    async def _recognize_async(self, bgr: np.ndarray) -> list[list[tuple[str, float, float, float, float]]]:
        bgra = cv2.cvtColor(bgr, cv2.COLOR_BGR2BGRA)
        h, w = bgra.shape[:2]
        writer = DataWriter()
        writer.write_bytes(bgra.tobytes())
        buf = writer.detach_buffer()
        sb = SoftwareBitmap.create_copy_from_buffer(buf, BitmapPixelFormat.BGRA8, w, h)
        res = await self._engine.recognize_async(sb)
        out = []
        for line in res.lines:
            wds = [
                (
                    wd.text,
                    float(wd.bounding_rect.x),
                    float(wd.bounding_rect.y),
                    float(wd.bounding_rect.width),
                    float(wd.bounding_rect.height),
                )
                for wd in line.words
            ]
            if wds:
                out.append(wds)
        return out
