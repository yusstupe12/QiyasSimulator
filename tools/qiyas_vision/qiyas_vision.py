"""Qiyas Studio Dedicated Python Vision CLI.

Modes:
  1. Single image (JSON stdout):
       python qiyas_vision.py --image <path> [--no-watermark-clean]
  2. Persistent worker (JSON-lines stdin -> JSON-lines stdout, fast batching for Studio):
       python qiyas_vision.py --worker
  3. PDF benchmark / batch extraction:
       python qiyas_vision.py --pdf <path> [--start 1] [--end 55] [--dpi 250] [--out results.json]
  4. Health check:
       python qiyas_vision.py --check
"""

from __future__ import annotations

import argparse
import io
import json
import sys
import time
from pathlib import Path

import cv2
import numpy as np

# Ensure UTF-8 stdout/stderr on Windows regardless of console codepage
if hasattr(sys.stdout, "reconfigure"):
    sys.stdout.reconfigure(encoding="utf-8")
if hasattr(sys.stderr, "reconfigure"):
    sys.stderr.reconfigure(encoding="utf-8")
if hasattr(sys.stdin, "reconfigure"):
    sys.stdin.reconfigure(encoding="utf-8")

# Allow importing vision_engine whether launched from repo root or script directory
SCRIPT_DIR = Path(__file__).resolve().parent
if str(SCRIPT_DIR) not in sys.path:
    sys.path.insert(0, str(SCRIPT_DIR))

from vision_engine import QiyasVisionPipeline


def run_check() -> int:
    t0 = time.perf_counter()
    pipe = QiyasVisionPipeline()
    try:
        elapsed = int(round((time.perf_counter() - t0) * 1000))
        info = {
            "ok": True,
            "engine": "Qiyas Vision Hybrid (Pixel-to-ASCII/Glyph + WinRT ar-SA OCR)",
            "ocr_language": pipe.ocr.lang_tag,
            "badge_templates": len(pipe.matcher.badge_templates),
            "math_templates": len(pipe.matcher.math_templates),
            "fonts_loaded": len(pipe.matcher.fonts),
            "init_ms": elapsed,
        }
        print(json.dumps(info, ensure_ascii=False))
        return 0
    finally:
        pipe.close()


def run_worker() -> int:
    """Persistent JSON-lines stdin/stdout worker for ultra-fast multi-tile Studio extraction."""
    pipe = QiyasVisionPipeline()
    try:
        # Signal readiness to parent C# process
        ready = {
            "ready": True,
            "engine": "Qiyas Vision Hybrid",
            "ocr_language": pipe.ocr.lang_tag,
            "templates": len(pipe.matcher.badge_templates) + len(pipe.matcher.math_templates),
        }
        print(json.dumps(ready, ensure_ascii=False), flush=True)

        for raw_line in sys.stdin:
            line = raw_line.strip()
            if not line:
                continue
            try:
                req = json.loads(line)
                if req.get("cmd") == "quit":
                    break
                image_path = req.get("image_path", "")
                clean_wm = bool(req.get("clean_watermarks", True))
                res = pipe.process_image_file(image_path, clean_watermarks=clean_wm)
                print(json.dumps({"ok": True, "result": res}, ensure_ascii=False), flush=True)
            except Exception as exc:
                print(json.dumps({"ok": False, "error": str(exc)}, ensure_ascii=False), flush=True)
        return 0
    finally:
        pipe.close()


def run_single_image(image_path: str, clean_watermarks: bool) -> int:
    pipe = QiyasVisionPipeline()
    try:
        res = pipe.process_image_file(image_path, clean_watermarks=clean_watermarks)
        print(json.dumps(res, ensure_ascii=False))
        return 0
    finally:
        pipe.close()


def run_pdf_batch(pdf_path: str, start_page: int, end_page: int | None, dpi: int, out_path: str | None) -> int:
    import pymupdf

    doc = pymupdf.open(pdf_path)
    total = len(doc)
    s = max(1, start_page)
    e = min(total, end_page if end_page is not None else total)

    pipe = QiyasVisionPipeline()
    results = []
    t_all = time.perf_counter()
    try:
        for pno in range(s, e + 1):
            pix = doc[pno - 1].get_pixmap(dpi=dpi)
            arr = np.frombuffer(pix.samples, dtype=np.uint8).reshape(pix.height, pix.width, pix.n)
            bgr = cv2.cvtColor(arr, cv2.COLOR_RGB2BGR)
            res = pipe.process_bgr(bgr, clean_watermarks=True)
            res["page"] = pno
            results.append(res)

            meta = res.get("vision_meta", {})
            if res["is_question_page"] and res["questions"]:
                q = res["questions"][0]
                diag = "DIAG" if q["diagram_bbox"] else "    "
                stem_preview = q["stem"].replace("\n", " | ")[:72]
                opts_preview = f"أ:{q['option_a']} | ب:{q['option_b']} | ج:{q['option_c']} | د:{q['option_d']}"
                print(f"P{pno:02d} [{meta.get('mode',''):24s}] [{diag}] {meta.get('elapsed_ms',0):3d}ms | {stem_preview}")
                print(f"      -> {opts_preview}")
            else:
                print(f"P{pno:02d} [SKIPPED: non-question   ] {meta.get('elapsed_ms',0):3d}ms")

        total_s = time.perf_counter() - t_all
        q_count = sum(len(r["questions"]) for r in results if r["is_question_page"])
        diag_count = sum(1 for r in results for q in r["questions"] if q.get("diagram_bbox"))
        print(f"\n=== SUMMARY: {q_count} questions extracted across {e - s + 1} pages ({diag_count} diagrams) in {total_s:.2f}s ===")

        if out_path:
            Path(out_path).write_text(json.dumps(results, ensure_ascii=False, indent=2), encoding="utf-8")
            print(f"Saved JSON report to: {out_path}")
        return 0
    finally:
        pipe.close()
        doc.close()


def main() -> int:
    parser = argparse.ArgumentParser(description="Qiyas Studio Dedicated Python Vision Tool")
    parser.add_argument("--check", action="store_true", help="Run health check and print engine info JSON")
    parser.add_argument("--worker", action="store_true", help="Run persistent JSON-lines stdin/stdout worker")
    parser.add_argument("--image", type=str, help="Extract question(s) from a single image file")
    parser.add_argument("--no-watermark-clean", action="store_true", help="Disable color watermark stripping")
    parser.add_argument("--pdf", type=str, help="Batch extract/benchmark from a PDF file")
    parser.add_argument("--start", type=int, default=1, help="Start page (1-based) for --pdf")
    parser.add_argument("--end", type=int, default=None, help="End page (1-based) for --pdf")
    parser.add_argument("--dpi", type=int, default=250, help="Render DPI for --pdf (default 250)")
    parser.add_argument("--out", type=str, default=None, help="Save batch JSON report path")
    args = parser.parse_args()

    if args.check:
        return run_check()
    if args.worker:
        return run_worker()
    if args.image:
        return run_single_image(args.image, clean_watermarks=not args.no_watermark_clean)
    if args.pdf:
        return run_pdf_batch(args.pdf, args.start, args.end, args.dpi, args.out)

    parser.print_help()
    return 1


if __name__ == "__main__":
    raise SystemExit(main())
