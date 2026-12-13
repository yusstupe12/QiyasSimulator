"""Hybrid Qiyas Vision Pipeline (Pixel-to-ASCII/Glyph + Native Arabic OCR).

Produces the exact `VlmPageExtractionResult` JSON schema consumed by
QiyasSimulator.Ingestion and QiyasSimulator.Studio:
{
  "is_question_page": bool,
  "stimulus_text": str,
  "questions": [
    {
      "domain": "كمي" | "لفظي" | "استماع",
      "sub_skill": str,
      "difficulty": int (1..5),
      "instruction_header": str,
      "stem": str,
      "option_a": str,
      "option_b": str,
      "option_c": str,
      "option_d": str,
      "explanation": str,
      "correct_label": str,
      "diagram_bbox": [ymin, xmin, ymax, xmax] | null
    }
  ],
  "vision_meta": { ... }   // Extra diagnostic metadata ignored cleanly by C# deserializer
}
"""

from __future__ import annotations

import re
import time
from typing import Any

import cv2
import numpy as np

from .ascii_glyph_matcher import EASTERN_DIGITS, TO_EASTERN, AsciiGlyphMatcher
from .card_segmenter import CardSegmentation, Rect, segment_card
from .watermark_cleaner import clean_card_watermarks
from .winrt_ocr import OcrLine, WinRtArabicOcr

NON_QUESTION_KEYWORDS = (
    "نموذج الإجابات",
    "نموذج الاجابات",
    "النسخة غير المحلولة",
    "مخصص حصريا للمشتركين",
    "ضع علامة صح في المربع",
    "حقوق الملكية الفكرية",
    "المساءلة القانونية",
    "بدون طباعة",
)

COMPARISON_STD_OPTIONS = {
    "أ": "القيمة الأولى أكبر",
    "ب": "القيمة الثانية أكبر",
    "ج": "القيمتان متساويتان",
    "د": "المعطيات غير كافية",
}


def _to_eastern_digits(text: str) -> str:
    """Convert Western digits (0-9) to Eastern-Arabic (٠-٩) outside LaTeX command names."""
    return text.translate(TO_EASTERN)


def _has_arabic_word(text: str) -> bool:
    """Return True if text contains at least one multi-letter Arabic word (not just a single math variable)."""
    return bool(re.search(r"[\u0621-\u064A]{2,}", text))


def _has_stacked_fraction_bar(matcher: AsciiGlyphMatcher, ink_mask: np.ndarray) -> bool:
    """Quick pixel check: True if ink_mask contains a horizontal fraction bar with ink above AND below."""
    comps = matcher._extract_components(ink_mask)
    for idx, c in enumerate(comps):
        ar = c.w / max(1.0, float(c.h))
        if ar >= 2.2 and c.w >= 16 and c.h <= 10:
            pad_x = max(6, int(c.w * 0.18))
            above = any(
                j != idx and o.y2 <= c.y + 4 and c.x - pad_x <= o.cx <= c.x2 + pad_x
                for j, o in enumerate(comps)
            )
            below = any(
                j != idx and o.y >= c.y2 - 4 and c.x - pad_x <= o.cx <= c.x2 + pad_x
                for j, o in enumerate(comps)
            )
            if above and below:
                return True
    return False


def _clean_ocr_prose(text: str) -> str:
    """Clean common OCR noise while preserving Arabic text & math punctuation."""
    if not text:
        return ""
    # Strip stray copyright watermark fragments if any survived
    text = re.sub(r"(?i)©?\s*20\d\d\s*elmonsf\.?com[^\n]*", "", text)
    text = re.sub(r"(?i)ALMONSEF\s+EDUCATIONAL[^\n]*", "", text)
    text = re.sub(r"(?i)DEVELOPMENT\s+L\.?L\.?C\.?", "", text)
    text = re.sub(r"\b1145205542\b", "", text)
    text = re.sub(r"\b2455025411\b", "", text)
    text = re.sub(r"جميع المحتويات المنشورة محفوظة[^\n]*", "", text)
    # Normalize spaces and stray punctuation
    text = re.sub(r"[ \t]+", " ", text)
    text = re.sub(r"\n{3,}", "\n\n", text)
    # Fix common Arabic OCR typos
    replacements = {
        "أكر": "أكبر",
        "اكر": "أكبر",
        "غيركافية": "غير كافية",
        "قيمه": "قيمة",
        "الاولى": "الأولى",
        "الثانيه": "الثانية",
        "هارن": "قارن",
        "سزال": "",
        "سوال": "",
        "سؤال": "",
    }
    for bad, good in replacements.items():
        text = re.sub(rf"(?<!\w){re.escape(bad)}(?!\w)", good, text)
    return text.strip()


def _detect_comparison_options(opts: dict[str, str]) -> bool:
    """Return True if the 4 extracted options match the standard Qiyas comparison quartet."""
    joined = " ".join(opts.values())
    hits = 0
    for kw in ("القيمة", "أكبر", "متساويتان", "المعطيات", "كافية", "القيمتان"):
        if kw in joined:
            hits += 1
    return hits >= 3


def _classify_domain_and_skill(stem: str, options: dict[str, str], has_diagram: bool, is_comparison: bool) -> tuple[str, str, str]:
    """Deterministically classify (domain, sub_skill, instruction_header)."""
    if is_comparison:
        return "كمي", "مقارنة", "أسئلة المقارنة"

    joined = f"{stem} {' '.join(options.values())}"

    if has_diagram:
        if any(k in joined for k in ("مثلث", "دائرة", "مربع", "مستطيل", "زاوية", "محيط", "مساحة", "رؤوس", "قياس", "طول ضلع")):
            return "كمي", "هندسة", "أسئلة الاختيار من متعدد"
        return "كمي", "إحصاء ورسوم بيانية", "أسئلة الاختيار من متعدد"

    if any(k in joined for k in ("مثلث", "دائرة", "مربع", "مستطيل", "زاوية", "رؤوس", "محيط", "مساحة")):
        return "كمي", "هندسة", "أسئلة الاختيار من متعدد"

    if any(k in joined for k in ("الحد", "النمط", "المنوال", "المتوسط", "الوسيط", "المدى")):
        return "كمي", "حساب وأنماط", "أسئلة الاختيار من متعدد"

    if any(k in joined for k in ("معامل", "الحد الجبري", "قيمة س", "قيمة ص", "س +", "س -", "× س", "قسمة", "ن +")):
        return "كمي", "جبر", "أسئلة الاختيار من متعدد"

    # Check if predominantly quantitative (digits, math ops, percent, units)
    if re.search(r"[٠-٩0-9%٪×÷+=\\]|جرام|ريال|هللة|واط|ساعة|دورة|مضروبة|المئات|عدد", joined):
        return "كمي", "حساب", "أسئلة الاختيار من متعدد"

    # Otherwise verbal
    return "لفظي", "عام", "أسئلة الاختيار من متعدد"


class QiyasVisionPipeline:
    """Dedicated local Python Vision engine replacing the local VLM in Studio."""

    def __init__(self) -> None:
        self.matcher = AsciiGlyphMatcher()
        self.ocr = WinRtArabicOcr("ar-SA")

    def close(self) -> None:
        self.ocr.close()

    def process_image_file(self, image_path: str, clean_watermarks: bool = True) -> dict[str, Any]:
        # Use numpy.fromfile + imdecode to support Arabic Unicode file paths on Windows!
        raw_bytes = np.fromfile(image_path, dtype=np.uint8)
        bgr = cv2.imdecode(raw_bytes, cv2.IMREAD_COLOR)
        if bgr is None:
            raise ValueError(f"Could not decode image: {image_path}")
        return self.process_bgr(bgr, clean_watermarks=clean_watermarks)

    def process_bgr(self, bgr: np.ndarray, clean_watermarks: bool = True) -> dict[str, Any]:
        t0 = time.perf_counter()
        seg = segment_card(bgr, self.matcher)

        if seg.is_rich_card:
            result = self._extract_rich_card(bgr, seg, clean_watermarks)
            mode = f"rich_card:{seg.layout_type}"
        else:
            result = self._extract_general_document(bgr, seg, clean_watermarks)
            mode = "general_document"

        elapsed_ms = int(round((time.perf_counter() - t0) * 1000))
        result["vision_meta"] = {
            "engine": "qiyas_vision_hybrid_v1",
            "mode": mode,
            "elapsed_ms": elapsed_ms,
            "has_diagram": bool(seg.diagram_bbox_norm is not None),
            "badge_scores": {k: round(v.confidence, 3) for k, v in seg.option_badges.items()},
            "ascii_layout": seg.ascii_layout_map,
        }
        return result

    def _extract_rich_card(
        self,
        orig_bgr: np.ndarray,
        seg: CardSegmentation,
        clean_watermarks: bool,
    ) -> dict[str, Any]:
        cx1, cy1, cx2, cy2 = seg.card_rect
        card_bgr = orig_bgr[cy1:cy2, cx1:cx2]
        card_h, card_w = card_bgr.shape[:2]

        # 1. Extract all 4 options from isolated crops (Hybrid Pixel-to-ASCII + WinRT OCR)
        options: dict[str, str] = {}
        opt_methods: dict[str, str] = {}
        for lbl in ("أ", "ب", "ج", "د"):
            rect = seg.option_rects[lbl]
            text, method = self._read_option_crop(card_bgr, rect, seg, clean_watermarks)
            options[lbl] = text
            opt_methods[lbl] = method

        is_comparison = (seg.layout_type == "grid_2x2") and _detect_comparison_options(options)
        if is_comparison:
            # Clean standard comparison wording while preserving fidelity
            for lbl, std_txt in COMPARISON_STD_OPTIONS.items():
                if not options[lbl] or len(options[lbl]) < 5:
                    options[lbl] = std_txt
                else:
                    options[lbl] = self._normalize_comparison_option(options[lbl], std_txt)

        # 2. Extract Question Stem (masking out logo, سؤال pill, gold circles, and diagram)
        stem = self._read_stem_region(card_bgr, seg, is_comparison, clean_watermarks)

        # Also check if comparison wasn't obvious from options alone but stem starts with "قارن بين"
        if not is_comparison and "قارن بين" in stem:
            is_comparison = True
            for lbl, std_txt in COMPARISON_STD_OPTIONS.items():
                options[lbl] = self._normalize_comparison_option(options[lbl], std_txt)

        domain, sub_skill, inst_header = _classify_domain_and_skill(
            stem, options, seg.diagram_bbox_norm is not None, is_comparison
        )

        question = {
            "domain": domain,
            "sub_skill": sub_skill,
            "difficulty": 3,
            "instruction_header": inst_header,
            "stem": stem,
            "option_a": options.get("أ", ""),
            "option_b": options.get("ب", ""),
            "option_c": options.get("ج", ""),
            "option_d": options.get("د", ""),
            "explanation": "",
            "correct_label": "",
            "diagram_bbox": seg.diagram_bbox_norm,
        }

        return {
            "is_question_page": True,
            "stimulus_text": "",
            "questions": [question],
        }

    def _read_option_crop(
        self,
        card_bgr: np.ndarray,
        rect: Rect,
        seg: CardSegmentation,
        clean_watermarks: bool,
    ) -> tuple[str, str]:
        """Extract one isolated option crop using Pixel-to-ASCII math matching or WinRT Arabic OCR."""
        ox1, oy1, ox2, oy2 = rect
        crop = card_bgr[oy1:oy2, ox1:ox2].copy()
        if crop.size == 0:
            return "", "empty"

        # Mask out any badge circle / diagram overlap that might bleed into the crop edge
        self._mask_rects_in_crop(crop, (ox1, oy1), [
            (b.x - 2, b.y - 2, b.x2 + 2, b.y2 + 2) for b in seg.option_badges.values()
        ])
        if seg.logo_rect is not None:
            self._mask_rects_in_crop(crop, (ox1, oy1), [seg.logo_rect])
        if seg.soal_rect is not None:
            self._mask_rects_in_crop(crop, (ox1, oy1), [seg.soal_rect])
        if seg.diagram_rect_card is not None and seg.layout_type != "horizontal_row":
            self._mask_rects_in_crop(crop, (ox1, oy1), [seg.diagram_rect_card])

        ocr_bgr, ink_mask = clean_card_watermarks(crop) if clean_watermarks else (crop, self._simple_ink_mask(crop))

        # Tightly drop stray ink pixels touching the extreme top edge from the stem line above
        if seg.layout_type == "horizontal_row" and ink_mask.shape[0] > 20:
            ink_mask = self._drop_top_border_bleed(ink_mask)
            ocr_bgr[ink_mask == 0] = 255
            # Re-add soft 1px fringe around kept ink
            fringe = cv2.dilate(ink_mask, np.ones((3, 3), np.uint8), iterations=1)
            clean_ref, _ = clean_card_watermarks(crop)
            ocr_bgr = np.where(fringe[:, :, None] > 0, clean_ref, 255)

        if cv2.countNonZero(ink_mask) < 6:
            return "", "blank"

        has_frac = _has_stacked_fraction_bar(self.matcher, ink_mask)
        is_math_shape = self.matcher.is_likely_math_expression(ink_mask)

        # Step A: If pixel shape is clearly math/digits (no wide cursive Arabic ligature),
        # run Pixel-to-ASCII Glyph Matcher FIRST — only defer to OCR if it's actually a real Arabic word!
        if has_frac or is_math_shape:
            parsed, score, has_latex = self.matcher.parse_math_mask(ink_mask)
            if parsed and (has_frac or score >= 0.62):
                # Always verify against Arabic OCR when there is no stacked fraction bar:
                # protects Arabic words with diacritic dots (فلسطين، فراولة، لانشون دجاج، تتذبذب، ثابتة، العلوم البيولوجية)
                # from being mistaken for superscripts!
                if not has_frac:
                    ocr_probe = _clean_ocr_prose(self.ocr.recognize_text(ocr_bgr, upscale=1.2, pad_px=24))
                    if not re.search(r"[\u0621-\u064A]{3,}", ocr_probe):
                        ocr_probe = _clean_ocr_prose(self.ocr.recognize_short_crop_with_anchor(ocr_bgr, ink_mask))
                    if re.search(r"[\u0621-\u064A]{3,}", ocr_probe) and not re.search(r"[٠-٩0-9]", ocr_probe):
                        ar_letters = re.findall(r"[\u0621-\u064A]", ocr_probe)
                        if len(set(ar_letters)) >= 2:
                            return _to_eastern_digits(ocr_probe), "winrt_ocr_anchored"
                formatted = f"${parsed}$" if has_latex else parsed
                return formatted, f"pixel_glyph({score:.2f})"

        # Step B: Cursive Arabic option -> WinRT Arabic OCR (with baseline-anchor fallback for short single words!)
        ocr_raw = self.ocr.recognize_text(ocr_bgr, upscale=1.2, pad_px=24)
        ocr_text = _to_eastern_digits(_clean_ocr_prose(ocr_raw))
        if not _has_arabic_word(ocr_text) and cv2.countNonZero(ink_mask) >= 240:
            anchored_raw = self.ocr.recognize_short_crop_with_anchor(ocr_bgr, ink_mask)
            anchored_text = _to_eastern_digits(_clean_ocr_prose(anchored_raw))
            if _has_arabic_word(anchored_text):
                ocr_text = anchored_text

        if _has_arabic_word(ocr_text) and not has_frac:
            return ocr_text, "winrt_ocr"

        # Step C: Fallback to Pixel-to-ASCII Glyph Matcher or raw OCR
        parsed, score, has_latex = self.matcher.parse_math_mask(ink_mask)
        if parsed and (score >= 0.45 or has_latex):
            formatted = f"${parsed}$" if has_latex else parsed
            return formatted, f"pixel_glyph_fallback({score:.2f})"

        if ocr_text:
            return ocr_text, "winrt_ocr_fallback"

        return "", "unresolved"

    def _read_stem_region(
        self,
        card_bgr: np.ndarray,
        seg: CardSegmentation,
        is_comparison: bool,
        clean_watermarks: bool,
    ) -> str:
        """Extract question stem, with specialized handling for comparison cards & 2D math."""
        sx1, sy1, sx2, sy2 = seg.stem_rect
        crop = card_bgr[sy1:sy2, sx1:sx2].copy()
        if crop.size == 0:
            return ""

        # Mask out non-stem regions inside stem_rect: logo, سؤال badge, option badges, and diagram!
        mask_list: list[Rect] = []
        if seg.logo_rect is not None:
            mask_list.append(seg.logo_rect)
        if seg.soal_rect is not None:
            mask_list.append(seg.soal_rect)
        if seg.diagram_rect_card is not None:
            mask_list.append(seg.diagram_rect_card)
        for b in seg.option_badges.values():
            mask_list.append((b.x - 4, b.y - 4, b.x2 + 4, b.y2 + 4))
        self._mask_rects_in_crop(crop, (sx1, sy1), mask_list)

        ocr_bgr, ink_mask = clean_card_watermarks(crop) if clean_watermarks else (crop, self._simple_ink_mask(crop))

        # --- Specialized Branch 1: Comparison Card (`قارن بين`) ---
        if is_comparison:
            return self._read_comparison_stem(crop, ocr_bgr, ink_mask, seg)

        # --- Standard Branch: Scale-normalized Anti-Aliased Arabic OCR first ---
        # At 300 DPI (card width ~2000px+), bold Arabic text is already 50-65px tall — upscaling makes it too huge for WinRT!
        # Normalize scale dynamically toward WinRT's optimal ~32-40px Arabic character height.
        card_w = seg.card_rect[2] - seg.card_rect[0]
        if card_w >= 1750:
            stem_scale = 0.72
        elif card_w >= 1200:
            stem_scale = 0.95
        else:
            stem_scale = 1.35

        work_stem = (
            cv2.resize(ocr_bgr, (max(1, int(ocr_bgr.shape[1] * stem_scale)), max(1, int(ocr_bgr.shape[0] * stem_scale))), interpolation=cv2.INTER_AREA)
            if stem_scale < 0.99
            else ocr_bgr
        )
        lines = self.ocr.recognize_lines(work_stem, upscale=stem_scale if stem_scale > 1.01 else 1.0, pad_px=28)
        line_texts = []
        for ln in lines:
            cleaned = _clean_ocr_prose(ln.text)
            if cleaned:
                line_texts.append(cleaned)

        stem_text = _to_eastern_digits(" ".join(line_texts).strip())

        # Retry at smaller 0.52x scale or anchor-assisted OCR if high-DPI bold stem returned empty (e.g., P16, P45)
        if not _has_arabic_word(stem_text) and cv2.countNonZero(ink_mask) >= 350:
            small_stem = cv2.resize(ocr_bgr, (max(1, int(ocr_bgr.shape[1] * 0.50)), max(1, int(ocr_bgr.shape[0] * 0.50))), interpolation=cv2.INTER_AREA)
            retry_lines = self.ocr.recognize_lines(small_stem, upscale=1.0, pad_px=28)
            retry_text = _to_eastern_digits(" ".join(_clean_ocr_prose(ln.text) for ln in retry_lines if _clean_ocr_prose(ln.text)).strip())
            if _has_arabic_word(retry_text):
                stem_text = retry_text
                lines = retry_lines
            else:
                anchored = _to_eastern_digits(_clean_ocr_prose(self.ocr.recognize_short_crop_with_anchor(ocr_bgr, ink_mask)))
                if _has_arabic_word(anchored):
                    stem_text = anchored

        # --- Specialized Branch 2: Pure Math Equation Stem (ZERO multi-letter Arabic words, e.g. Page 13, 14, 40) ---
        if (not _has_arabic_word(stem_text) or _has_stacked_fraction_bar(self.matcher, ink_mask)) and self.matcher.is_likely_math_expression(ink_mask):
            parsed, score, has_latex = self.matcher.parse_math_mask(ink_mask)
            if parsed and (score >= 0.56 or has_latex):
                return f"${parsed}$" if has_latex else parsed

        # Repair pure-equation lines that WinRT OCR mangled
        stem_text = self._repair_stem_math_if_needed(ocr_bgr, ink_mask, lines, stem_text)
        return stem_text

    def _read_comparison_stem(
        self,
        stem_bgr: np.ndarray,
        ocr_bgr: np.ndarray,
        ink_mask: np.ndarray,
        seg: CardSegmentation,
    ) -> str:
        """Parse `قارن بين` comparison stems cleanly, including fractions & exponents in Value 1 / Value 2."""
        h, w = stem_bgr.shape[:2]
        lines = self.ocr.recognize_lines(ocr_bgr, upscale=1.6, pad_px=28)

        # Check whether القيمة الأولى and القيمة الثانية are stacked vertically (Page 5, 33)
        # or side-by-side horizontally (Page 7, 15, 26, 36, 39, 49)!
        val1_box: Rect | None = None
        val2_box: Rect | None = None

        # Locate "الأولى" / "الاولى" and "الثانية" / "الثانيه" word anchors in OCR lines
        # Also track "القيمة" occurrences as robust backup when watermark grazes "الأولى" (e.g., Page 15!)
        v1_anchor = None
        v2_anchor = None
        qima_words = []
        for ln in lines:
            for wd in ln.words:
                t = wd.text.replace("أ", "ا").replace("إ", "ا").replace("ة", "ه").rstrip(":-")
                if "الاولى" in t or "الاول" in t or "الأهم" in wd.text:
                    v1_anchor = wd
                elif "الثاني" in t:
                    v2_anchor = wd
                if "القيم" in t or "القمه" in t:
                    qima_words.append(wd)

        # Backup: if one anchor missed, infer from the two "القيمة" words (right/top = V1, left/bot = V2)
        if (v1_anchor is None or v2_anchor is None) and len(qima_words) >= 2:
            # Sort by (y bucket, -x) so top-right comes first
            qima_words.sort(key=lambda wd: (int(wd.cy // max(1, wd.h * 1.4)), -wd.cx))
            if v1_anchor is None:
                v1_anchor = qima_words[0]
            if v2_anchor is None:
                v2_anchor = qima_words[-1]

        if v1_anchor and v2_anchor:
            same_row = abs(v1_anchor.cy - v2_anchor.cy) <= max(v1_anchor.h, v2_anchor.h) * 1.5
            if same_row:
                # Side-by-side layout: Value 1 is on the RIGHT (left of v1_anchor up to V2's "- القيمة الثانية:" label),
                # Value 2 is on the LEFT (left of v2_anchor to x=0)!
                # Find leftmost x of the V1 label cluster vs rightmost x of the V2 label cluster
                v2_label_right = int(v2_anchor.x2 + max(95, v2_anchor.w * 2.1))
                # If v1_anchor came from "القيمة" fallback, step left past "الأولى:"
                v1_val_right = int(v1_anchor.x - 4)
                if "قيم" in v1_anchor.text.replace("ة", "ه"):
                    v1_val_right = max(v2_label_right + 20, int(v1_anchor.x - v1_anchor.w * 1.15))
                v2_val_right = int(v2_anchor.x - 4)
                if "قيم" in v2_anchor.text.replace("ة", "ه"):
                    v2_val_right = max(20, int(v2_anchor.x - v2_anchor.w * 1.15))

                row_y1 = max(0, int(min(v1_anchor.y, v2_anchor.y) - max(v1_anchor.h, v2_anchor.h) * 1.5))
                row_y2 = h
                val1_box = (min(v2_label_right, v1_val_right - 1), row_y1, max(1, v1_val_right), row_y2)
                val2_box = (0, row_y1, max(1, v2_val_right), row_y2)
            else:
                # Stacked vertically: Value 1 above Value 2
                mid_y = int((v1_anchor.y2 + v2_anchor.y) * 0.5)
                v1_y1 = max(0, int(v1_anchor.y - v1_anchor.h * 1.6))
                val1_box = (0, v1_y1, max(1, int(v1_anchor.x - 4)), max(v1_y1 + 1, mid_y))
                val2_box = (0, mid_y, max(1, int(v2_anchor.x - 4)), h)

        val1_text = self._extract_comparison_value(ocr_bgr, ink_mask, val1_box) if val1_box else ""
        val2_text = self._extract_comparison_value(ocr_bgr, ink_mask, val2_box) if val2_box else ""

        # If anchor-based split succeeded, format cleanly!
        if val1_text or val2_text:
            parts = ["قارن بين:"]
            if val1_text:
                parts.append(f"القيمة الأولى: {val1_text}")
            if val2_text:
                parts.append(f"القيمة الثانية: {val2_text}")
            return "\n".join(parts)

        # Fallback: join cleaned OCR lines
        joined = "\n".join(_clean_ocr_prose(ln.text) for ln in lines if _clean_ocr_prose(ln.text))
        return _to_eastern_digits(joined)

    def _extract_comparison_value(self, ocr_bgr: np.ndarray, ink_mask: np.ndarray, box: Rect) -> str:
        """Extract the mathematical or textual value after 'القيمة الأولى:' / 'القيمة الثانية:'."""
        x1, y1, x2, y2 = box
        sub_ocr = ocr_bgr[y1:y2, x1:x2]
        sub_ink = ink_mask[y1:y2, x1:x2]
        if sub_ink.size == 0 or cv2.countNonZero(sub_ink) < 5:
            return ""

        # Strip leading colon (:) on the far right of the value box if present
        sub_ink = self._strip_right_colon(sub_ink)
        has_frac = _has_stacked_fraction_bar(self.matcher, sub_ink)

        # Check OCR first for mixed Arabic+number values (e.g., "٣٪ من ٩٠", "١٥٠٠ جرام", "١,٥ كيلو جرام")
        txt = _to_eastern_digits(_clean_ocr_prose(self.ocr.recognize_text(sub_ocr, upscale=2.0, pad_px=24)))
        txt = txt.lstrip(":- ").strip()
        if _has_arabic_word(txt) and not has_frac:
            return txt

        # Pure math value (fraction, exponent, decimal, numeric expression) -> Pixel-to-ASCII Matcher!
        if has_frac or self.matcher.is_likely_math_expression(sub_ink):
            parsed, score, has_latex = self.matcher.parse_math_mask(sub_ink)
            if parsed and (score >= 0.45 or has_latex):
                return f"${parsed}$" if has_latex else parsed

        return txt

    def _repair_stem_math_if_needed(
        self,
        ocr_bgr: np.ndarray,
        ink_mask: np.ndarray,
        lines: list[OcrLine],
        stem_text: str,
    ) -> str:
        """Detect embedded pure-math segments (fractions/exponents) or mangled equations in a stem."""
        if not stem_text:
            parsed, score, has_latex = self.matcher.parse_math_mask(ink_mask)
            if parsed and score >= 0.40:
                return f"${parsed}$" if has_latex else parsed
            return stem_text

        # Check if the stem ink mask contains a stacked fraction bar or clear superscripts
        # that standard OCR drops (e.g. Page 14 "١^{٢س} + ١^{٣ص} + ...").
        # If stem_text has lots of '?' or broken symbols or missing math tokens while pixel matcher sees latex:
        # Check if > 50% of ink components are math-like:
        comps = self.matcher._extract_components(ink_mask)
        if not comps:
            return stem_text

        # Check for stacked fraction bar anywhere in the stem
        has_frac_bar = any(
            (c.w / max(1, c.h) >= 2.2 and c.w >= 16 and c.h <= 10)
            for c in comps
        )
        # Check if OCR text is suspiciously short/garbled compared to ink width
        if has_frac_bar and len(stem_text) < 25:
            parsed, score, has_latex = self.matcher.parse_math_mask(ink_mask)
            if parsed and has_latex and score >= 0.42:
                return f"${parsed}$"

        return stem_text

    def _extract_general_document(
        self,
        orig_bgr: np.ndarray,
        seg: CardSegmentation,
        clean_watermarks: bool,
    ) -> dict[str, Any]:
        """Tier 2 fallback for non-Al-Monsef pages (cover pages, answer sheets, or plain B&W Qiyas sheets)."""
        cx1, cy1, cx2, cy2 = seg.card_rect
        crop = orig_bgr[cy1:cy2, cx1:cx2]
        if crop.size == 0:
            return {"is_question_page": False, "stimulus_text": "", "questions": []}

        # Quick check for empty/blank page
        gray = cv2.cvtColor(crop, cv2.COLOR_BGR2GRAY)
        if np.count_nonzero(gray < 210) < 250:
            return {"is_question_page": False, "stimulus_text": "", "questions": []}

        # Run OCR on full card (downscaled moderately if huge)
        h, w = crop.shape[:2]
        scale = min(1.0, 1400.0 / max(h, w))
        work = cv2.resize(crop, (int(w * scale), int(h * scale)), interpolation=cv2.INTER_AREA) if scale < 1.0 else crop
        lines = self.ocr.recognize_lines(work, upscale=1.0, pad_px=16)
        full_text = "\n".join(ln.text for ln in lines)

        # Reject cover pages, warning pages, and answer bubble sheets
        if any(kw in full_text for kw in NON_QUESTION_KEYWORDS):
            return {"is_question_page": False, "stimulus_text": "", "questions": []}

        # Also reject answer sheets with many square checkboxes
        if self._looks_like_answer_sheet(gray):
            return {"is_question_page": False, "stimulus_text": "", "questions": []}

        # Try parsing plain-text Arabic MCQ (e.g., أ) ... ب) ... ج) ... د) ...)
        parsed_q = self._parse_plain_text_mcq(full_text)
        if parsed_q is not None:
            return {
                "is_question_page": True,
                "stimulus_text": "",
                "questions": [parsed_q],
            }

        return {"is_question_page": False, "stimulus_text": "", "questions": []}

    @staticmethod
    def _looks_like_answer_sheet(gray: np.ndarray) -> bool:
        """Detect grid of 20+ uniform square checkboxes (bubble/answer sheets like Page 2)."""
        edges = cv2.Canny(gray, 50, 150)
        cnts, _ = cv2.findContours(edges, cv2.RETR_LIST, cv2.CHAIN_APPROX_SIMPLE)
        squares = 0
        for c in cnts:
            x, y, cw, ch = cv2.boundingRect(c)
            if 18 <= cw <= 90 and 18 <= ch <= 90 and 0.80 <= (cw / max(1, ch)) <= 1.25:
                peri = cv2.arcLength(c, True)
                approx = cv2.approxPolyDP(c, 0.04 * peri, True)
                if len(approx) == 4:
                    squares += 1
        return squares >= 24

    @staticmethod
    def _parse_plain_text_mcq(full_text: str) -> dict[str, Any] | None:
        """Parse standard plain-text Arabic MCQ with أ / ب / ج / د markers."""
        cleaned = _to_eastern_digits(_clean_ocr_prose(full_text))
        # Match option labels like أ) / أ- / أ. followed by text
        pat = re.compile(
            r"(?s)(.+?)\s*(?:^|\s)[أا]\s*[\)\-\.:]\s*(.+?)\s*(?:^|\s)ب\s*[\)\-\.:]\s*(.+?)\s*(?:^|\s)ج\s*[\)\-\.:]\s*(.+?)\s*(?:^|\s)د\s*[\)\-\.:]\s*(.+)$"
        )
        m = pat.search(cleaned)
        if not m:
            return None
        stem = m.group(1).strip()
        opts = {
            "أ": m.group(2).strip(),
            "ب": m.group(3).strip(),
            "ج": m.group(4).strip(),
            "د": m.group(5).strip(),
        }
        if len(stem) < 4:
            return None
        is_comp = _detect_comparison_options(opts)
        domain, sub_skill, inst_header = _classify_domain_and_skill(stem, opts, False, is_comp)
        return {
            "domain": domain,
            "sub_skill": sub_skill,
            "difficulty": 3,
            "instruction_header": inst_header,
            "stem": stem,
            "option_a": opts["أ"],
            "option_b": opts["ب"],
            "option_c": opts["ج"],
            "option_d": opts["د"],
            "explanation": "",
            "correct_label": "",
            "diagram_bbox": None,
        }

    @staticmethod
    def _normalize_comparison_option(raw: str, standard: str) -> str:
        """Keep comparison option clean when OCR produces tiny typos on the 4 canonical choices."""
        raw_clean = raw.strip()
        if not raw_clean:
            return standard
        # Check high token overlap with standard option
        std_words = set(standard.split())
        raw_words = set(raw_clean.split())
        if len(std_words & raw_words) >= 1:
            return standard
        return raw_clean

    @staticmethod
    def _mask_rects_in_crop(crop: np.ndarray, crop_origin: tuple[int, int], rects: list[Rect]) -> None:
        ox, oy = crop_origin
        ch, cw = crop.shape[:2]
        for rx1, ry1, rx2, ry2 in rects:
            lx1 = max(0, rx1 - ox)
            ly1 = max(0, ry1 - oy)
            lx2 = min(cw, rx2 - ox)
            ly2 = min(ch, ry2 - oy)
            if lx2 > lx1 and ly2 > ly1:
                crop[ly1:ly2, lx1:lx2] = 255

    @staticmethod
    def _simple_ink_mask(bgr: np.ndarray) -> np.ndarray:
        gray = cv2.cvtColor(bgr, cv2.COLOR_BGR2GRAY)
        return ((gray < 165).astype(np.uint8)) * 255

    @staticmethod
    def _drop_top_border_bleed(ink_mask: np.ndarray) -> np.ndarray:
        """Remove connected components touching row y=0 that belong to the stem line above options."""
        num, labels, stats, _ = cv2.connectedComponentsWithStats(ink_mask, connectivity=8)
        cleaned = ink_mask.copy()
        h = ink_mask.shape[0]
        for i in range(1, num):
            top = int(stats[i, cv2.CC_STAT_TOP])
            ch = int(stats[i, cv2.CC_STAT_HEIGHT])
            # Only drop if touching the exact top border AND ending in the upper 32% of the crop
            if top <= 1 and (top + ch) <= int(h * 0.34):
                cleaned[labels == i] = 0
        return cleaned

    @staticmethod
    def _strip_right_colon(ink_mask: np.ndarray) -> np.ndarray:
        """Strip a stray ':' punctuation mark on the far-right edge of a comparison value box."""
        num, labels, stats, _ = cv2.connectedComponentsWithStats(ink_mask, connectivity=8)
        if num <= 2:
            return ink_mask
        w = ink_mask.shape[1]
        cleaned = ink_mask.copy()
        # Find small dots near the rightmost 12% of the crop
        for i in range(1, num):
            x = int(stats[i, cv2.CC_STAT_LEFT])
            cw = int(stats[i, cv2.CC_STAT_WIDTH])
            ch = int(stats[i, cv2.CC_STAT_HEIGHT])
            if (x + cw) >= int(w * 0.88) and cw <= 10 and ch <= 10:
                cleaned[labels == i] = 0
        return cleaned
