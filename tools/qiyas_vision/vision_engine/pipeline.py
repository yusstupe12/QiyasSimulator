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
from .card_segmenter import (
    CardSegmentation,
    Rect,
    detect_two_column_split_x,
    find_card_rect,
    segment_card,
    split_stacked_rich_card_bands,
)
from .watermark_cleaner import clean_card_watermarks
from .verbal_sheet_parser import extract_verbal_sheet, looks_like_colored_verbal_sheet
from .winrt_ocr import OcrLine, WinRtArabicOcr

MAX_WORK_EDGE = 1650  # Budget-PC friendly working resolution cap (~2.5x lower RAM & ~2x faster CPU!)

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
        "فيمه": "قيمة",
        "فسمه": "قسمة",
        "المنات": "المئات",
        "المات": "المئات",
        "رووس": "رؤوس",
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

        # Budget-PC efficiency: cap oversized 300 DPI full pages to <= 1650px longest edge.
        # Normalized diagram_bbox (0..1000) remains 1:1 with the full 300 DPI master image!
        h0, w0 = bgr.shape[:2]
        longest = max(h0, w0)
        if longest > MAX_WORK_EDGE:
            sc = MAX_WORK_EDGE / float(longest)
            work = cv2.resize(
                bgr,
                (max(1, int(round(w0 * sc))), max(1, int(round(h0 * sc)))),
                interpolation=cv2.INTER_AREA,
            )
        else:
            work = bgr

        result, mode, seg_meta = self._process_region_recursive(work, clean_watermarks, depth=0)

        elapsed_ms = int(round((time.perf_counter() - t0) * 1000))
        result["vision_meta"] = {
            "engine": "qiyas_vision_hybrid_v2",
            "mode": mode,
            "elapsed_ms": elapsed_ms,
            "has_diagram": any(q.get("diagram_bbox") is not None for q in result.get("questions", [])),
            **seg_meta,
        }
        return result

    def _process_region_recursive(
        self,
        bgr: np.ndarray,
        clean_watermarks: bool,
        depth: int,
    ) -> tuple[dict[str, Any], str, dict[str, Any]]:
        """Process a single card, stacked multi-card column, 2-column RTL page, or plain-text Qiyas sheet."""
        h, w = bgr.shape[:2]

        # 1. Check if this is an unsplit 2-column RTL page FIRST when depth == 0 and NOT a single rich card!
        #    WAIT: check single rich card first ONLY if there aren't 2+ stacked rich cards or 2 side-by-side columns!
        if depth == 0:
            # First check if a full page has a clear 2-column vertical gutter (with 2 separate columns of questions)
            # Note: single Al-Monsef horizontal cards do NOT have a clean vertical whitespace gutter across their middle
            # (or have exactly 1 سؤال pill on the far right). So check 2-column split ONLY when not a single rich card!
            cx1, cy1, cx2, cy2 = find_card_rect(bgr)
            body = bgr[cy1:cy2, cx1:cx2]
            split_x = detect_two_column_split_x(body)
            if split_x is not None:
                # Verify it's not a single comparison card (`قارن بين`) which has a small gap between right & left options!
                single_probe = segment_card(bgr, self.matcher)
                body_gray = cv2.cvtColor(body, cv2.COLOR_BGR2GRAY)
                if (
                    not single_probe.is_rich_card
                    and not self._looks_like_answer_sheet(body_gray)
                    and not looks_like_colored_verbal_sheet(bgr)
                ):
                    overlap = max(8, int(body.shape[1] * 0.025))
                    right_col = body[:, max(0, split_x - overlap) :]
                    left_col = body[:, : min(body.shape[1], split_x + overlap)]
                    all_qs: list[dict[str, Any]] = []
                    stim_parts: list[str] = []
                    for col_img in (right_col, left_col):
                        col_res, _, _ = self._process_region_recursive(col_img, clean_watermarks, depth + 1)
                        if col_res.get("is_question_page"):
                            if col_res.get("stimulus_text"):
                                stim_parts.append(col_res["stimulus_text"])
                            all_qs.extend(col_res.get("questions", []))
                    if all_qs:
                        return (
                            {
                                "is_question_page": True,
                                "stimulus_text": "\n\n".join(stim_parts).strip(),
                                "questions": all_qs,
                            },
                            f"two_column_rtl({len(all_qs)})",
                            {},
                        )

        # 2. Check for 2+ vertically stacked rich colored cards inside this page/column (top-to-bottom order!)
        #    Skip for colored verbal sheets (like Ehab Crash Course) whose top/bottom banners are NOT stacked cards!
        if depth <= 1 and not looks_like_colored_verbal_sheet(bgr):
            stacked_bands = split_stacked_rich_card_bands(bgr)
            if len(stacked_bands) >= 2:
                all_questions: list[dict[str, Any]] = []
                for y1, y2 in stacked_bands:
                    sub = bgr[y1:y2, :]
                    sub_res, _, _ = self._process_region_recursive(sub, clean_watermarks, depth + 1)
                    if sub_res.get("is_question_page"):
                        for q in sub_res.get("questions", []):
                            if q.get("diagram_bbox") is not None:
                                dymin, dxmin, dymax, dxmax = q["diagram_bbox"]
                                band_h = max(1, y2 - y1)
                                q["diagram_bbox"] = [
                                    max(0, min(1000, int(round((y1 + dymin / 1000.0 * band_h) / max(1, h) * 1000)))),
                                    dxmin,
                                    max(0, min(1000, int(round((y1 + dymax / 1000.0 * band_h) / max(1, h) * 1000)))),
                                    dxmax,
                                ]
                            all_questions.append(q)
                if all_questions:
                    return (
                        {"is_question_page": True, "stimulus_text": "", "questions": all_questions},
                        f"stacked_rich_cards({len(all_questions)})",
                        {},
                    )

        # 3. Try single rich colored card segmentation
        seg = segment_card(bgr, self.matcher, strip_page_banners=(depth == 0))
        if seg.is_rich_card:
            result = self._extract_rich_card(bgr, seg, clean_watermarks)
            meta = {
                "badge_scores": {k: round(v.confidence, 3) for k, v in seg.option_badges.items()},
                "ascii_layout": seg.ascii_layout_map,
            }
            return result, f"rich_card:{seg.layout_type}", meta

        # 3.5. Dedicated Verbal / Multi-Color Highlighted Question Sheet Parser (e.g., Ehab Crash Course!)
        if looks_like_colored_verbal_sheet(bgr):
            gray_v = cv2.cvtColor(bgr, cv2.COLOR_BGR2GRAY)
            if not self._looks_like_answer_sheet(gray_v):
                v_res = extract_verbal_sheet(bgr, self.ocr)
                if v_res.get("is_question_page"):
                    return v_res, f"verbal_sheet({len(v_res.get('questions', []))})", {}

        # 4. General document / plain-text multi-question fallback
        result = self._extract_general_document(bgr, seg, clean_watermarks)
        return result, "general_document", {}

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
            text, method = self._read_option_crop(card_bgr, rect, seg, clean_watermarks, lbl)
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
        lbl: str = "",
    ) -> tuple[str, str]:
        """Extract one isolated option crop using Pixel-to-ASCII math matching or WinRT Arabic OCR."""
        ox1, oy1, ox2, oy2 = rect
        crop = card_bgr[oy1:oy2, ox1:ox2].copy()
        if crop.size == 0:
            return "", "empty"

        # Mask out exact circular disks of gold badges (never a padded box that clips adjacent 'ا' in الفواكه!)
        for b in seg.option_badges.values():
            bcx = int(round(b.cx - ox1))
            bcy = int(round(b.cy - oy1))
            brad = int(round(b.diameter * 0.50))
            cv2.circle(crop, (bcx, bcy), brad, (255, 255, 255), -1)
        if seg.logo_rect is not None:
            self._mask_rects_in_crop(crop, (ox1, oy1), [seg.logo_rect])
        if seg.soal_rect is not None:
            self._mask_rects_in_crop(crop, (ox1, oy1), [seg.soal_rect])
        if seg.diagram_rect_card is not None and seg.layout_type != "horizontal_row":
            self._mask_rects_in_crop(crop, (ox1, oy1), [seg.diagram_rect_card])

        ocr_bgr, ink_mask = clean_card_watermarks(crop) if clean_watermarks else (crop, self._simple_ink_mask(crop))

        # For horizontal option rows, anchor strictly on the gold badge's vertical band while keeping
        # ONLY genuine superscript exponents directly attached above a baseline glyph (eliminates 100% of
        # stem/caption/chart-axis bleed like `الرسم ليس على القياس` or `باللجنتين` while preserving 10^{20}, 20^{10}, ن^{ن}!)
        if seg.layout_type == "horizontal_row" and ink_mask.shape[0] > 20:
            badge = seg.option_badges[lbl] if lbl in seg.option_badges else None
            ink_mask = self._filter_option_band_ink(ink_mask, oy1, badge)
            clean_ref, _ = clean_card_watermarks(crop)
            fringe = cv2.dilate(ink_mask, np.ones((3, 3), np.uint8), iterations=1)
            ocr_bgr = np.where(fringe[:, :, None] > 0, clean_ref, 255)

        if cv2.countNonZero(ink_mask) < 6:
            return "", "blank"

        has_frac = _has_stacked_fraction_bar(self.matcher, ink_mask)
        is_math_shape = self.matcher.is_likely_math_expression(ink_mask)

        # Step A: If pixel shape is math/digits, run detailed Pixel-to-ASCII Glyph Matcher FIRST.
        if has_frac or is_math_shape:
            parsed, mean_sc, min_sc, has_latex, comp_cnt, max_ar = self.matcher.parse_math_mask_detailed(ink_mask)
            # Clean isolated digit/math expression: EVERY glyph matched with high confidence!
            # Protects pure numbers & monomials (`٥٧`, `٧س`, `-٧س`, `-١١`, `١٠^{٢٠}`, `٢٠^{١٠}`) from WinRT hallucinations!
            is_unambiguous_math = (
                bool(parsed)
                and (
                    has_frac
                    or (has_latex and mean_sc >= 0.62 and min_sc >= 0.50 and max_ar <= 1.35)
                    or (mean_sc >= 0.84 and min_sc >= 0.78 and max_ar <= 1.90 and comp_cnt <= 8)
                    or (mean_sc >= 0.72 and min_sc >= 0.64 and max_ar <= 1.25 and comp_cnt <= 8)
                )
            )
            if is_unambiguous_math:
                formatted = f"${parsed}$" if has_latex else parsed
                return formatted, f"pixel_glyph({mean_sc:.2f}/{min_sc:.2f})"

            # Borderline math vs short 3-letter Arabic word (e.g. قمح، عنب، سمك، لحم، جزر، جيد، مصر):
            if parsed and mean_sc >= 0.60 and max_ar <= 1.85:
                ocr_probe = _clean_ocr_prose(self.ocr.recognize_text(ocr_bgr, upscale=1.0, pad_px=36))
                if not re.search(r"[\u0621-\u064A]{3,}", ocr_probe):
                    ocr_probe = _clean_ocr_prose(self.ocr.recognize_short_crop_with_anchor(ocr_bgr, ink_mask))
                if re.search(r"[\u0621-\u064A]{3,}", ocr_probe) and not re.search(r"[٠-٩0-9]", ocr_probe):
                    ar_letters = re.findall(r"[\u0621-\u064A]", ocr_probe)
                    if len(set(ar_letters)) >= 2:
                        return _to_eastern_digits(ocr_probe), "winrt_ocr_anchored"
                formatted = f"${parsed}$" if has_latex else parsed
                return formatted, f"pixel_glyph({mean_sc:.2f})"

        # Step B: Cursive Arabic option -> WinRT Arabic OCR (try 1.0x with generous padding, then baseline-anchor!)
        ocr_raw = self.ocr.recognize_text(ocr_bgr, upscale=1.0, pad_px=36)
        ocr_text = _to_eastern_digits(_clean_ocr_prose(ocr_raw))
        # Always also check anchored OCR if standard OCR was empty OR looked clipped/short while ink is wide!
        anchored_text = ""
        if (not _has_arabic_word(ocr_text) or len(ocr_text) <= 8) and cv2.countNonZero(ink_mask) >= 180:
            anchored_raw = self.ocr.recognize_short_crop_with_anchor(ocr_bgr, ink_mask)
            anchored_text = _to_eastern_digits(_clean_ocr_prose(anchored_raw))
        if _has_arabic_word(anchored_text) and len(anchored_text) > len(ocr_text):
            ocr_text = anchored_text

        if _has_arabic_word(ocr_text) and not has_frac:
            return ocr_text, "winrt_ocr"

        # Step C: Fallback to Pixel-to-ASCII Glyph Matcher or raw OCR
        parsed, mean_sc, min_sc, has_latex, _, _ = self.matcher.parse_math_mask_detailed(ink_mask)
        if parsed and (mean_sc >= 0.50 or has_latex):
            formatted = f"${parsed}$" if has_latex else parsed
            return formatted, f"pixel_glyph_fallback({mean_sc:.2f})"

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

        # --- Standard Branch: Crisp 1.0x Anti-Aliased Arabic OCR on TIGHT ink bounding box ---
        # Cropping away huge empty diagram-masked white space ensures WinRT NEVER drops short stems like P16 & P30!
        ys_s, xs_s = np.where(ink_mask > 0)
        if len(xs_s) > 0:
            tx1 = max(0, int(xs_s.min()) - 10)
            ty1 = max(0, int(ys_s.min()) - 10)
            tx2 = min(ocr_bgr.shape[1], int(xs_s.max()) + 11)
            ty2 = min(ocr_bgr.shape[0], int(ys_s.max()) + 11)
            tight_ocr = ocr_bgr[ty1:ty2, tx1:tx2]
            tight_ink = ink_mask[ty1:ty2, tx1:tx2]
        else:
            tx1, ty1 = 0, 0
            tight_ocr, tight_ink = ocr_bgr, ink_mask

        card_w = seg.card_rect[2] - seg.card_rect[0]
        stem_scale = 1.0 if card_w >= 1000 else 1.35

        lines = self.ocr.recognize_lines(tight_ocr, upscale=stem_scale if stem_scale > 1.01 else 1.0, pad_px=32)
        line_texts = []
        for ln in lines:
            cleaned = _clean_ocr_prose(ln.text)
            if cleaned:
                line_texts.append(cleaned)

        stem_text = _to_eastern_digits(" ".join(line_texts).strip())

        # Retry at 0.72x scale or anchor-assisted OCR if native scale returned empty
        if not _has_arabic_word(stem_text) and cv2.countNonZero(tight_ink) >= 280:
            small_stem = cv2.resize(tight_ocr, (max(1, int(tight_ocr.shape[1] * 0.72)), max(1, int(tight_ocr.shape[0] * 0.72))), interpolation=cv2.INTER_AREA)
            retry_lines = self.ocr.recognize_lines(small_stem, upscale=1.0, pad_px=28)
            retry_text = _to_eastern_digits(" ".join(_clean_ocr_prose(ln.text) for ln in retry_lines if _clean_ocr_prose(ln.text)).strip())
            if _has_arabic_word(retry_text):
                stem_text = retry_text
                lines = retry_lines
                stem_scale = 0.72
            else:
                anchored = _to_eastern_digits(_clean_ocr_prose(self.ocr.recognize_short_crop_with_anchor(tight_ocr, tight_ink)))
                if _has_arabic_word(anchored):
                    stem_text = anchored

        # --- Specialized Branch 2: Pure Math Equation Stem (ZERO real >=3-letter Arabic prose words, e.g. P13, P14, P40) ---
        # Golden safety rail: ONLY accept pure-math stem parse when '=' is present AND confidence is high!
        # Guarantees Arabic prose stems (P16, P30, P08) NEVER emit math gibberish!
        real_prose_words = [
            w_tok for w_tok in re.findall(r"[\u0621-\u064A]{3,}", stem_text)
            if len(set(w_tok)) >= 2 and not re.search(r"(.)\1\1", w_tok)
        ]
        if not real_prose_words:
            parsed, mean_sc, p20_sc, has_latex, _, max_ar = self.matcher.parse_math_mask_detailed(tight_ink)
            if parsed and "=" in parsed and mean_sc >= 0.68 and p20_sc >= 0.48 and max_ar <= 1.85:
                return f"${parsed}$" if has_latex else parsed

        # --- Specialized Branch 3: Hybrid Arabic + Math Stem Fusion (e.g. P08, P12, P20, P54) ---
        stem_text = self._fuse_inline_math_gaps(tight_ocr, tight_ink, lines, stem_scale, stem_text)

        # --- Specialized Branch 4: Unread left-tail recovery for sequence stems with "......." (e.g. P09) ---
        if len(lines) == 1 and tight_ocr.shape[1] >= 500 and any(k in stem_text for k in ("الحد", "النمط", "الناقص")):
            word_xs = [wd.x for wd in lines[0].words]
            if word_xs:
                inv_sc = (1.0 / stem_scale) if stem_scale < 0.99 else 1.0
                min_wx = min(word_xs) * inv_sc
                if min_wx >= 140 and cv2.countNonZero(tight_ink[:, : max(1, int(min_wx) - 20)]) >= 180:
                    sm = cv2.resize(
                        tight_ocr,
                        (max(1, int(tight_ocr.shape[1] * 0.55)), max(1, int(tight_ocr.shape[0] * 0.55))),
                        interpolation=cv2.INTER_AREA,
                    )
                    sm_lines = self.ocr.recognize_lines(sm, upscale=1.0, pad_px=28)
                    sm_txt = _to_eastern_digits(" ".join(_clean_ocr_prose(ln.text) for ln in sm_lines if _clean_ocr_prose(ln.text)).strip())
                    if len(re.findall(r"[٠-٩]+", sm_txt)) > len(re.findall(r"[٠-٩]+", stem_text)):
                        stem_text = sm_txt

        # Repair pure-equation lines that WinRT OCR mangled (strictly guarded against Arabic prose!)
        stem_text = self._repair_stem_math_if_needed(tight_ocr, tight_ink, lines, stem_text)
        # Strip trailing chart-slice percentage stray tokens after a question mark (e.g. P30 "ما أقل مادة دراسية؟ %14")
        stem_text = re.sub(r"(؟)\s*[%\u066a٠-٩0-9\s]+$", r"\1", stem_text).strip()
        return stem_text

    def _fuse_inline_math_gaps(
        self,
        ocr_bgr: np.ndarray,
        ink_mask: np.ndarray,
        lines: list[OcrLine],
        stem_scale: float,
        stem_text: str,
    ) -> str:
        """Fuse pixel-parsed math sub-expressions (containing +, -, ×, ÷, =) into Arabic prose stems
        where WinRT ar-SA OCR drops math operators (e.g. 'احسب قيمة ١ + ٦ × (-٢)', 'إذا كان ٤ × س = ٢٤')."""
        if not lines or len(lines) > 2:
            return stem_text

        # Only trigger on genuine equation prompts (احسب قيمة ..., إذا كان س/٤ ...) — NEVER on word/chart problems like P45!
        norm_prompt = stem_text.replace("ة", "ه").replace("أ", "ا").replace("إ", "ا")
        is_equation_prompt = (
            ("احسب" in norm_prompt and "قيمه" in norm_prompt)
            or (("كان" in norm_prompt) and ("قيمه" in norm_prompt or "قسمه" in norm_prompt))
        )
        if not is_equation_prompt:
            return stem_text
        # Skip if stem already has clean explicit operators (= AND (+ or × or ÷))
        if "=" in stem_text and any(op in stem_text for op in ("+", "×", "÷")):
            return stem_text

        inv_scale = (1.0 / stem_scale) if stem_scale < 0.99 else 1.0
        h, w = ink_mask.shape[:2]

        # Build a clean list of recognized multi-letter Arabic prose words (in original ink_mask coords)
        prose_words: list[tuple[float, float, float, float, str]] = []
        for ln in lines:
            for wd in ln.words:
                cleaned_wd = _clean_ocr_prose(wd.text)
                if re.search(r"[\u0621-\u064A]{2,}", cleaned_wd) and cleaned_wd not in ("س", "ص", "ع", "ن", "م"):
                    wx1 = wd.x * inv_scale
                    wy1 = wd.y * inv_scale
                    wx2 = wd.x2 * inv_scale
                    wy2 = wd.y2 * inv_scale
                    prose_words.append((wx1, wy1, wx2, wy2, _to_eastern_digits(cleaned_wd)))

        if not prose_words:
            return stem_text

        # Determine the vertical text band of the prose words to reject stray watermark dust above/below the line!
        band_y1 = min(wy1 for _, wy1, _, _, _ in prose_words) - 24
        band_y2 = max(wy2 for _, _, _, wy2, _ in prose_words) + 28

        # Mask out all recognized multi-letter Arabic prose words from ink_mask to isolate the pure math gap(s)!
        math_only_mask = ink_mask.copy()
        for wx1, wy1, wx2, wy2, _ in prose_words:
            px1 = max(0, int(wx1) - 4)
            py1 = max(0, int(wy1) - 6)
            px2 = min(w, int(wx2) + 4)
            py2 = min(h, int(wy2) + 6)
            math_only_mask[py1:py2, px1:px2] = 0

        # Strip tiny isolated watermark specks (< 16px) and any noise strictly outside the text line's vertical band
        n_cc, cc_lbl, cc_st, _ = cv2.connectedComponentsWithStats(math_only_mask, connectivity=8)
        for ci in range(1, n_cc):
            cy_top = int(cc_st[ci, cv2.CC_STAT_TOP])
            cy_bot = cy_top + int(cc_st[ci, cv2.CC_STAT_HEIGHT])
            c_area = int(cc_st[ci, cv2.CC_STAT_AREA])
            if c_area < 16 or cy_bot < band_y1 or cy_top > band_y2:
                math_only_mask[cc_lbl == ci] = 0

        if cv2.countNonZero(math_only_mask) < 40:
            return stem_text

        # Find horizontal math clusters in math_only_mask (group components closer than 75px horizontally)
        comps = self.matcher._extract_components(math_only_mask)
        if len(comps) < 2:
            return stem_text

        comps.sort(key=lambda c: c.x)
        clusters: list[list] = [[comps[0]]]
        for c in comps[1:]:
            prev_x2 = max(p.x2 for p in clusters[-1])
            if c.x - prev_x2 <= max(75, int(w * 0.085)):
                clusters[-1].append(c)
            else:
                clusters.append([c])

        # Parse each math cluster that has >= 2 components and contains an operator (+, -, ×, ÷, =)
        math_tokens: list[tuple[float, float, float, str]] = []  # (cx, x1, x2, text)
        found_math_op = False
        for cl in clusters:
            if len(cl) < 2:
                continue
            cx1 = min(c.x for c in cl)
            cy1 = min(c.y for c in cl)
            cx2 = max(c.x2 for c in cl)
            cy2 = max(c.y2 for c in cl)
            sub_m = np.zeros((cy2 - cy1, cx2 - cx1), dtype=np.uint8)
            for c in cl:
                sub_m[c.y - cy1 : c.y2 - cy1, c.x - cx1 : c.x2 - cx1] |= c.mask
            parsed, mean_sc, min_sc, has_latex, _, max_ar = self.matcher.parse_math_mask_detailed(sub_m)
            # Allow max_ar <= 2.15 so wide Arabic math variables like 'س' (ar ~ 1.75) pass cleanly!
            # Require a real baseline operator (not just a stray '^{-}' superscript on a trailing 'س' like P12!)
            parsed_no_sup = re.sub(r"\^\{[^}]*\}", "", parsed)
            if parsed and mean_sc >= 0.64 and min_sc >= 0.50 and max_ar <= 2.15 and any(op in parsed_no_sup for op in ("+", "-", "×", "÷", "=")):
                found_math_op = True
                fmt = f"${parsed}$" if has_latex else parsed
                math_tokens.append(((cx1 + cx2) * 0.5, float(cx1), float(cx2), fmt))

        if not found_math_op:
            return stem_text

        # Reassemble the entire line in strict Arabic RTL order (descending cx): prose words + parsed math clusters!
        combined: list[tuple[float, str]] = [((wx1 + wx2) * 0.5, txt) for wx1, _, wx2, _, txt in prose_words]
        # Also keep standalone variable/comma/question tokens from OCR that weren't inside math clusters
        for ln in lines:
            for wd in ln.words:
                t = _to_eastern_digits(_clean_ocr_prose(wd.text))
                if t in ("س", "س؟", "؟", "،"):
                    wcx = wd.cx * inv_scale
                    in_math = any((mx1 - 12) <= wcx <= (mx2 + 12) for _, mx1, mx2, _ in math_tokens)
                    if not in_math:
                        combined.append((wcx, t))
        combined.extend((mcx, fmt) for mcx, _, _, fmt in math_tokens)
        combined.sort(key=lambda item: -item[0])
        return " ".join(tok for _, tok in combined).strip()

    def _read_comparison_stem(
        self,
        stem_bgr: np.ndarray,
        ocr_bgr: np.ndarray,
        ink_mask: np.ndarray,
        seg: CardSegmentation,
    ) -> str:
        """Parse `قارن بين` comparison stems cleanly, including fractions & exponents in Value 1 / Value 2."""
        h, w = stem_bgr.shape[:2]
        lines = self.ocr.recognize_lines(ocr_bgr, upscale=1.0, pad_px=32)

        # Check whether القيمة الأولى and القيمة الثانية are stacked vertically (Page 5, 33)
        # or side-by-side horizontally (Page 7, 15, 26, 36, 39, 49)!
        val1_box: Rect | None = None
        val2_box: Rect | None = None

        # Locate "قارن بين" header bottom so value boxes NEVER bleed upward into "قارن بين" (fixes P05, P15, P33!)
        qaran_y2 = 0
        v1_anchor = None
        v2_anchor = None
        qima_words = []
        for ln in lines:
            for wd in ln.words:
                t = wd.text.replace("أ", "ا").replace("إ", "ا").replace("ة", "ه").rstrip(":-")
                if "قارن" in t or t in ("بين", "بيين"):
                    qaran_y2 = max(qaran_y2, int(wd.y2))
                if "الاولى" in t or "الاول" in t or "الأهم" in wd.text:
                    v1_anchor = wd
                elif "الثاني" in t:
                    v2_anchor = wd
                if "القيم" in t or "القمه" in t:
                    qima_words.append(wd)

        # Backup: if one anchor missed, infer from the two "القيمة" words (topmost or rightmost = V1, lower/left = V2)
        if (v1_anchor is None or v2_anchor is None) and len(qima_words) >= 2:
            # Check if the two القيمة words are on the same row or stacked vertically
            q_same_row = abs(qima_words[0].cy - qima_words[-1].cy) <= max(qima_words[0].h, qima_words[-1].h) * 1.4
            if q_same_row:
                qima_words.sort(key=lambda wd: -wd.cx)
            else:
                qima_words.sort(key=lambda wd: wd.cy)
            if v1_anchor is None:
                v1_anchor = qima_words[0]
            if v2_anchor is None:
                v2_anchor = qima_words[-1]

        # Ensure v1_anchor and v2_anchor are genuinely distinct (never point to the same row/word!)
        if v1_anchor and v2_anchor and abs(v1_anchor.cx - v2_anchor.cx) < 20 and abs(v1_anchor.cy - v2_anchor.cy) < 20:
            v1_anchor = None

        min_val_y1 = (qaran_y2 + 6) if qaran_y2 > 0 else 0

        if v1_anchor and v2_anchor:
            # True side-by-side comparison values share nearly the SAME Y (<= 0.65 * h) AND are far apart in X (>= 200px)!
            # Stacked comparison values (like P05 and P33) sit ~80px apart vertically at nearly the SAME X!
            same_row = (
                abs(v1_anchor.cy - v2_anchor.cy) <= max(v1_anchor.h, v2_anchor.h) * 0.68
                and abs(v1_anchor.cx - v2_anchor.cx) >= 200
            )
            if same_row:
                if v1_anchor.cx < v2_anchor.cx:
                    v1_anchor, v2_anchor = v2_anchor, v1_anchor
                # Find the exact right edge of V2's "- القيمة الثانية:" label on this row
                v2_label_right = int(v2_anchor.x2 + max(150, v2_anchor.w * 1.9))
                for ln in lines:
                    for wd in ln.words:
                        if abs(wd.cy - v2_anchor.cy) <= v2_anchor.h and v2_anchor.x <= wd.x <= v2_anchor.x2 + 260:
                            if "قيم" in wd.text.replace("ة", "ه") or wd.text.strip() == "-":
                                v2_label_right = max(v2_label_right, int(wd.x2 + 8))
                v1_val_right = int(v1_anchor.x - 4)
                if "قيم" in v1_anchor.text.replace("ة", "ه"):
                    v1_val_right = max(v2_label_right + 20, int(v1_anchor.x - v1_anchor.w * 1.15))
                v2_val_right = int(v2_anchor.x - 4)
                if "قيم" in v2_anchor.text.replace("ة", "ه"):
                    v2_val_right = max(20, int(v2_anchor.x - v2_anchor.w * 1.15))

                row_y1 = max(min_val_y1, int(min(v1_anchor.y, v2_anchor.y) - max(v1_anchor.h, v2_anchor.h) * 1.5))
                row_y2 = h
                val1_box = (min(v2_label_right, v1_val_right - 1), row_y1, max(1, v1_val_right), row_y2)
                val2_box = (0, row_y1, max(1, v2_val_right), row_y2)
            else:
                if v1_anchor.cy > v2_anchor.cy:
                    v1_anchor, v2_anchor = v2_anchor, v1_anchor
                mid_y = int((v1_anchor.y2 + v2_anchor.y) * 0.5)
                v1_y1 = max(min_val_y1, int(v1_anchor.y - v1_anchor.h * 1.5))
                v1_right = int(v1_anchor.x - 4)
                if "قيم" in v1_anchor.text.replace("ة", "ه"):
                    v1_right = max(20, int(v1_anchor.x - v1_anchor.w * 1.1))
                v2_right = int(v2_anchor.x - 4)
                if "قيم" in v2_anchor.text.replace("ة", "ه"):
                    v2_right = max(20, int(v2_anchor.x - v2_anchor.w * 1.1))
                val1_box = (0, v1_y1, max(1, v1_right), max(v1_y1 + 1, mid_y))
                val2_box = (0, mid_y, max(1, v2_right), h)

        # Also extract full-line OCR values (at both 1.0x and 0.65x scale for high-DPI cards like P05 & P49!)
        full_v1_hint, full_v2_hint = self._extract_comparison_values_from_lines(lines)
        if ocr_bgr.shape[1] >= 800 and (
            len(re.findall(r"[٠-٩]+", full_v1_hint)) < 2
            or len(re.findall(r"[٠-٩]+", full_v2_hint)) < 2
            or not _has_arabic_word(full_v1_hint)
            or not _has_arabic_word(full_v2_hint)
            or re.search(r"(?:^|\s)٠(?:\s|$)", full_v1_hint)
            or re.search(r"(?:^|\s)٠(?:\s|$)", full_v2_hint)
        ):
            sm_full = cv2.resize(
                ocr_bgr,
                (max(1, int(ocr_bgr.shape[1] * 0.65)), max(1, int(ocr_bgr.shape[0] * 0.65))),
                interpolation=cv2.INTER_AREA,
            )
            sm_lines = self.ocr.recognize_lines(sm_full, upscale=1.0, pad_px=28)
            sm_v1, sm_v2 = self._extract_comparison_values_from_lines(sm_lines)
            if len(re.findall(r"[٠-٩]", sm_v1)) + len(re.findall(r"[\u0621-\u064A]", sm_v1)) > len(re.findall(r"[٠-٩]", full_v1_hint)) + len(re.findall(r"[\u0621-\u064A]", full_v1_hint)):
                full_v1_hint = sm_v1
            if len(re.findall(r"[٠-٩]", sm_v2)) + len(re.findall(r"[\u0621-\u064A]", sm_v2)) > len(re.findall(r"[٠-٩]", full_v2_hint)) + len(re.findall(r"[\u0621-\u064A]", full_v2_hint)):
                full_v2_hint = sm_v2

        val1_text = self._extract_comparison_value(ocr_bgr, ink_mask, val1_box, full_v1_hint) if val1_box else full_v1_hint
        val2_text = self._extract_comparison_value(ocr_bgr, ink_mask, val2_box, full_v2_hint) if val2_box else full_v2_hint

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

    @staticmethod
    def _extract_comparison_values_from_lines(lines: list[OcrLine]) -> tuple[str, str]:
        """Extract clean inline text after 'الأولى:' and 'الثانية:' directly from full-stem OCR lines."""
        joined = _to_eastern_digits(" \n ".join(_clean_ocr_prose(ln.text) for ln in lines if _clean_ocr_prose(ln.text)))
        v1, v2 = "", ""
        m1 = re.search(r"الأولى\s*[:.\-]?\s*(.+?)(?=(?:\n|-\s*القيمة|القيمة\s+الثانية|$))", joined)
        if m1:
            v1 = m1.group(1).strip(" :-.")
        m2 = re.search(r"الثانية\s*[:.\-]?\s*(.+?)(?=(?:\n|$))", joined)
        if m2:
            v2 = m2.group(1).strip(" :-.")
        return v1, v2

    def _extract_comparison_value(self, ocr_bgr: np.ndarray, ink_mask: np.ndarray, box: Rect, full_hint: str = "") -> str:
        """Extract the mathematical or textual value after 'القيمة الأولى:' / 'القيمة الثانية:'."""
        x1, y1, x2, y2 = box
        sub_ocr = ocr_bgr[y1:y2, x1:x2]
        sub_ink = ink_mask[y1:y2, x1:x2]
        if sub_ink.size == 0 or cv2.countNonZero(sub_ink) < 5:
            return full_hint

        # Strip leading colon (:) on the far right & tiny edge noise specks
        sub_ink = self._strip_right_colon(sub_ink)
        has_frac = _has_stacked_fraction_bar(self.matcher, sub_ink)

        # If full-line context OCR ALREADY read a clean Arabic-word comparison value (like "٣٠ من ٩٠" or "١٥٠٠ جرام"
        # or "٤٠% من ٦٠") and there is NO stacked fraction bar, trust it when it has more Arabic+digit signal!
        if full_hint and not has_frac and _has_arabic_word(full_hint) and re.search(r"[٠-٩]", full_hint):
            # Prefer full_hint unless cropped OCR reads an even richer Arabic+digit phrase
            pass

        # Check OCR at crisp 1.0x and 0.65x scale for mixed Arabic+number values
        txt = _to_eastern_digits(_clean_ocr_prose(self.ocr.recognize_text(sub_ocr, upscale=1.0, pad_px=28)))
        txt = txt.lstrip(":- ").strip()
        if not has_frac:
            # Compare against full_hint and 0.65x scale — pick whichever captures the most complete Arabic+digit value!
            cands = [t for t in (txt, full_hint) if t]
            if sub_ocr.shape[1] >= 120:
                sm = cv2.resize(
                    sub_ocr,
                    (max(1, int(sub_ocr.shape[1] * 0.65)), max(1, int(sub_ocr.shape[0] * 0.65))),
                    interpolation=cv2.INTER_AREA,
                )
                sm_txt = _to_eastern_digits(_clean_ocr_prose(self.ocr.recognize_text(sm, upscale=1.0, pad_px=24))).lstrip(":- ").strip()
                if sm_txt:
                    cands.append(sm_txt)
            if not any(_has_arabic_word(c) for c in cands) and cv2.countNonZero(sub_ink) >= 180:
                anc = _to_eastern_digits(_clean_ocr_prose(self.ocr.recognize_short_crop_with_anchor(sub_ocr, sub_ink))).lstrip(":- ").strip()
                if _has_arabic_word(anc):
                    cands.append(anc)
            ar_cands = [c for c in cands if _has_arabic_word(c)]
            if ar_cands:
                # Score by (number of digits + Arabic word length), preferring rich reads like "٣٠ من ٩٠" over "من."
                ar_cands.sort(key=lambda s: (len(re.findall(r"[٠-٩]", s)) * 3 + len(re.findall(r"[\u0621-\u064A]", s))), reverse=True)
                return ar_cands[0]

        # Pure math value (fraction, exponent, decimal, numeric expression) -> Pixel-to-ASCII Matcher!
        if has_frac or self.matcher.is_likely_math_expression(sub_ink):
            # Drop tiny isolated border specks (< 16px) far from main ink before math parsing (fixes P15 V1 stray dot!)
            clean_math = sub_ink.copy()
            n_cc, cc_l, cc_s, _ = cv2.connectedComponentsWithStats(clean_math, connectivity=8)
            mh = clean_math.shape[0]
            for ci in range(1, n_cc):
                cy = int(cc_s[ci, cv2.CC_STAT_TOP])
                ch_c = int(cc_s[ci, cv2.CC_STAT_HEIGHT])
                ca = int(cc_s[ci, cv2.CC_STAT_AREA])
                if ca < 16 and (cy <= 2 or cy + ch_c >= mh - 3):
                    clean_math[cc_l == ci] = 0
            parsed, mean_sc, min_sc, has_latex, _, _ = self.matcher.parse_math_mask_detailed(clean_math)
            if parsed and (mean_sc >= 0.48 or has_latex):
                # Strip stray leading bullet dashes from "- القيمة الأولى:" (e.g. "-- - \frac{3 × 7}{2}" -> "\frac{3 × 7}{2}")
                parsed = re.sub(r"^(?:-\s*)+(?=\\frac|\()", "", parsed).strip()
                parsed = re.sub(r"^(?:-\s*){2,}", "", parsed).strip()
                return f"${parsed}$" if has_latex else parsed

        return txt or full_hint

    def _repair_stem_math_if_needed(
        self,
        ocr_bgr: np.ndarray,
        ink_mask: np.ndarray,
        lines: list[OcrLine],
        stem_text: str,
    ) -> str:
        """Detect embedded pure-math equations ONLY when OCR completely failed (NEVER overwrite Arabic prose!)."""
        real_prose = [
            w_tok for w_tok in re.findall(r"[\u0621-\u064A]{3,}", stem_text)
            if len(set(w_tok)) >= 2 and not re.search(r"(.)\1\1", w_tok)
        ]
        if real_prose:
            return stem_text

        if not stem_text:
            parsed, mean_sc, p20_sc, has_latex, _, max_ar = self.matcher.parse_math_mask_detailed(ink_mask)
            if parsed and "=" in parsed and mean_sc >= 0.65 and p20_sc >= 0.45 and max_ar <= 1.85:
                return f"${parsed}$" if has_latex else parsed
            return stem_text

        if _has_stacked_fraction_bar(self.matcher, ink_mask) and len(stem_text) < 25:
            parsed, mean_sc, p20_sc, has_latex, _, max_ar = self.matcher.parse_math_mask_detailed(ink_mask)
            if parsed and has_latex and mean_sc >= 0.60 and max_ar <= 1.85:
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

        # Run OCR directly on the crisp crop (process_bgr already caps huge images to MAX_WORK_EDGE!)
        lines = self.ocr.recognize_lines(crop, upscale=1.0, pad_px=16)
        full_text = "\n".join(ln.text for ln in lines)

        # Reject cover pages, warning pages, and answer bubble sheets
        if any(kw in full_text for kw in NON_QUESTION_KEYWORDS):
            return {"is_question_page": False, "stimulus_text": "", "questions": []}

        # Also reject answer sheets with many square checkboxes
        if self._looks_like_answer_sheet(gray):
            return {"is_question_page": False, "stimulus_text": "", "questions": []}

        # Parse ONE or MULTIPLE plain-text Arabic MCQs in strict top-to-bottom order
        stimulus_text, parsed_qs = self._parse_plain_text_mcqs(full_text)
        if parsed_qs:
            return {
                "is_question_page": True,
                "stimulus_text": stimulus_text,
                "questions": parsed_qs,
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
            if 16 <= cw <= 90 and 16 <= ch <= 90 and 0.80 <= (cw / max(1, ch)) <= 1.25:
                peri = cv2.arcLength(c, True)
                approx = cv2.approxPolyDP(c, 0.04 * peri, True)
                if len(approx) == 4:
                    squares += 1
        return squares >= 24

    @staticmethod
    def _parse_plain_text_mcqs(full_text: str) -> tuple[str, list[dict[str, Any]]]:
        """Parse one or multiple plain-text Arabic MCQs in strict top-to-bottom order.
        Handles missing OCR letters on single-letter markers (e.g. `أ) 10  )12  ج 14  د) 15`),
        and preserves any long reading passage above Question 1 as stimulus_text."""
        cleaned = _to_eastern_digits(_clean_ocr_prose(full_text))
        lines = [ln.strip() for ln in cleaned.splitlines() if ln.strip()]
        if not lines:
            return "", []

        # Step 1: Split into numbered question blocks when lines start with `١-` / `٢.` / `س١`
        q_start_re = re.compile(r"^(?:س\s*)?[٠-٩]+\s*[\-\.\):]")
        start_indices = [i for i, ln in enumerate(lines) if q_start_re.match(ln)]

        stimulus_text = ""
        blocks: list[str] = []
        if len(start_indices) >= 1:
            preamble = "\n".join(lines[: start_indices[0]]).strip()
            if len(preamble) >= 140:
                stimulus_text = preamble
            for k, si in enumerate(start_indices):
                ei = start_indices[k + 1] if k + 1 < len(start_indices) else len(lines)
                blocks.append("\n".join(lines[si:ei]).strip())
        else:
            blocks = [cleaned]

        # Option pattern tolerating optional missing single letter next to ')' (e.g. `أ) ١٠ )١٢ ج ١٤ د) ١٥`)
        opt_a = r"(?:^|\s)(?:[\(\[]?\s*[أاإ]\s*(?:[\)\]\-\.:]\s*|\s+)|[\)\]]\s*)"
        opt_b = r"(?:\s|^)(?:[\(\[]?\s*ب\s*(?:[\)\]\-\.:]\s*|\s+)|[\)\]]\s*)"
        opt_c = r"(?:\s|^)(?:[\(\[]?\s*ج\s*(?:[\)\]\-\.:]\s*|\s+)|[\)\]]\s*)"
        opt_d = r"(?:\s|^)(?:[\(\[]?\s*د\s*(?:[\)\]\-\.:]\s*|\s+)|[\)\]]\s*)"
        strict_pat = re.compile(
            rf"(?s)(.+?)(?:^|\s)[\(\[]?\s*[أاإ]\s*(?:[\)\]\-\.:]\s*|\s+)(.+?)(?:\s|^)[\(\[]?\s*ب\s*(?:[\)\]\-\.:]\s*|\s+)(.+?)(?:\s|^)[\(\[]?\s*ج\s*(?:[\)\]\-\.:]\s*|\s+)(.+?)(?:\s|^)[\(\[]?\s*د\s*(?:[\)\]\-\.:]\s*|\s+)(.+)$"
        )
        relaxed_pat = re.compile(
            rf"(?s)(.+?){opt_a}(.+?){opt_b}(.+?){opt_c}(.+?){opt_d}(.+)$"
        )

        questions: list[dict[str, Any]] = []
        for blk in blocks:
            # Try strict أ/ب/ج/د match first, then relaxed marker match when OCR drops one letter before ')'
            m = strict_pat.search(blk)
            if not m:
                # Only apply relaxed pattern when at least 2 of (أ, ب, ج, د) appear in the block
                marker_hits = sum(1 for ch in ("أ", "ب", "ج", "د") if re.search(rf"(?:^|\s){ch}(?:[\)\-\.:]|\s|$)", blk))
                if marker_hits >= 2:
                    m = relaxed_pat.search(blk)
            if not m:
                continue

            raw_stem = m.group(1).strip()
            stem = re.sub(r"^\s*(?:س\s*)?[٠-٩]+\s*[\-\.\):]\s*", "", raw_stem).strip()
            if len(stem) < 3:
                continue

            opts = {
                "أ": m.group(2).strip().lstrip(")-:. "),
                "ب": m.group(3).strip().lstrip(")-:. "),
                "ج": m.group(4).strip().lstrip(")-:. "),
                "د": m.group(5).strip().lstrip(")-:. "),
            }
            if not all(opts.values()):
                continue

            is_comp = _detect_comparison_options(opts)
            domain, sub_skill, inst_header = _classify_domain_and_skill(stem, opts, False, is_comp)
            questions.append({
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
            })

        return stimulus_text, questions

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
    def _filter_option_band_ink(ink_mask: np.ndarray, crop_y1: int, badge) -> np.ndarray:
        """Keep components anchored in the gold option badge's vertical band, PLUS only genuine
        superscript exponents directly attached above a baseline glyph (eliminates all stem/caption/axis bleed!)."""
        num, labels, stats, _ = cv2.connectedComponentsWithStats(ink_mask, connectivity=8)
        if num <= 1:
            return ink_mask

        h, w = ink_mask.shape[:2]
        if badge is not None:
            b_top = badge.y - crop_y1
            b_bot = badge.y2 - crop_y1
            d = max(24.0, float(badge.diameter))
        else:
            b_top = int(h * 0.35)
            b_bot = int(h * 0.85)
            d = max(24.0, float(b_bot - b_top))

        band_y1 = b_top + 2
        band_y2 = b_bot + int(d * 0.22)

        # Pass 1: Keep all components vertically overlapping the gold badge's core band
        kept_ids: set[int] = set()
        kept_boxes: list[tuple[int, int, int, int]] = []
        upper_cands: list[tuple[int, int, int, int, int, int]] = []  # (id, x, y, x2, y2, area)

        for i in range(1, num):
            x = int(stats[i, cv2.CC_STAT_LEFT])
            y = int(stats[i, cv2.CC_STAT_TOP])
            cw = int(stats[i, cv2.CC_STAT_WIDTH])
            ch = int(stats[i, cv2.CC_STAT_HEIGHT])
            area = int(stats[i, cv2.CC_STAT_AREA])
            y2 = y + ch
            x2 = x + cw
            if area < 4:
                continue
            # Ignore components touching exact top crop edge unless they reach well into the badge band
            if y <= 1 and y2 < band_y1 + int(d * 0.20):
                continue
            if y2 >= band_y1 and y <= band_y2:
                kept_ids.add(i)
                kept_boxes.append((x, y, x2, y2))
            elif y2 < band_y1:
                upper_cands.append((i, x, y, x2, y2, area))

        # Pass 2: Above the badge band, ONLY keep compact superscript-sized glyphs directly attached
        # above/upper-left of a kept baseline glyph (e.g., `٢٠` in `١٠^{٢٠}`, `١٠` in `٢٠^{١٠}`, `ن` in `ن^{ن}`)!
        if kept_boxes and upper_cands:
            base_x1 = min(b[0] for b in kept_boxes)
            base_y1 = min(b[1] for b in kept_boxes)
            base_x2 = max(b[2] for b in kept_boxes)
            # Only look for superscripts if the baseline itself looks compact (not a wide caption line!)
            for cid, x, y, x2, y2, area in upper_cands:
                cw = x2 - x
                ch = y2 - y
                # Reject wide cursive words floating above options (like "باللجنتين" or "الرسم ليس على القياس")
                # AND reject flat horizontal strokes (e.g. stray bar above '٣' on P22 — minus signs never float above digits!)
                if cw > int(d * 0.65) or ch > int(d * 0.58) or area < 10 or (cw > ch * 1.7 and ch <= 10):
                    continue
                v_gap = base_y1 - y2
                h_near = (x2 >= base_x1 - int(d * 0.85)) and (x <= base_x2 + int(d * 0.25))
                if v_gap <= int(d * 0.36) and h_near:
                    kept_ids.add(cid)

        cleaned = np.zeros_like(ink_mask)
        for cid in kept_ids:
            cleaned[labels == cid] = 255
        return cleaned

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
        # Strip leading colon (:) ONLY within the rightmost 22px of the value box (never delete decimal comma '،' in '٠،١'!)
        w = ink_mask.shape[1]
        cleaned = ink_mask.copy()
        for i in range(1, num):
            x = int(stats[i, cv2.CC_STAT_LEFT])
            cw = int(stats[i, cv2.CC_STAT_WIDTH])
            ch = int(stats[i, cv2.CC_STAT_HEIGHT])
            if (x + cw) >= max(w - 22, int(w * 0.94)) and cw <= 10 and ch <= 10:
                cleaned[labels == i] = 0
        return cleaned
