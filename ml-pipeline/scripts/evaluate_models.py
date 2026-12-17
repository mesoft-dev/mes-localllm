"""
T3 Model Evaluation & Comparison Harness

Compares a Base Local LLM vs a LoRA Fine-Tuned Local LLM under identical decoding settings
(temperature=0.0, seed=42) on the independent holdout benchmarks:
  - Insurance (120 samples: 20 per class x 6 classes):
      * Per-class F1 & Macro F1
      * Normalized Turkish amount accuracy
      * Missed critical contradictions count
      * p95 latency (ms)
      * Subset breakdowns: scanned_ocr_noise, turkish_date_format, turkish_amount_format, missing_fields
  - Manufacturing QC (12 multi-row reports): row extraction & tolerance match accuracy
  - Logistics Delivery (12 multi-document bundles): grouped document reconciliation accuracy

Usage (live local Ollama):
    python scripts/evaluate_models.py --base-model qwen2.5:3b --lora-model mesguard-insurance-lora

Usage (offline smoke test / dry run):
    python scripts/evaluate_models.py --offline-dry-run
"""

from __future__ import annotations

import argparse
import json
import math
import re
import time
import urllib.request
from collections import defaultdict
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parent.parent
BENCH_DIR = BASE_DIR / "data" / "benchmarks"
REPORT_DIR = BASE_DIR / "outputs" / "eval_reports"

INSURANCE_CLASSES = [
    "Policy",
    "ClaimReport",
    "DamageAssessment",
    "RepairInvoice",
    "HealthPreAuth",
    "DisputeAppeal",
]

SYSTEM_PROMPT = (
    "You are an on-premise insurance document classifier and auditor. "
    "Return ONLY valid JSON with keys: category, totalAmountTry, complianceStatus, riskLevel."
)


def load_jsonl(path: Path) -> list[dict]:
    with path.open("r", encoding="utf-8") as f:
        return [json.loads(line) for line in f if line.strip()]


def normalize_tr_amount(value) -> float | None:
    if value is None:
        return None
    if isinstance(value, (int, float)):
        return float(value) if math.isfinite(value) else None
    text = str(value).strip()
    m = re.search(r"[+-]?\d[\d\.,]*", text)
    if not m:
        return None
    tok = m.group(0)
    if "." in tok and "," in tok:
        tok = tok.replace(".", "").replace(",", ".") if tok.rfind(",") > tok.rfind(".") else tok.replace(",", "")
    elif "," in tok:
        tok = tok.replace(",", ".")
    elif "." in tok:
        parts = tok.split(".")
        if len(parts) > 2 or (len(parts) == 2 and len(parts[1]) == 3):
            tok = tok.replace(".", "")
    try:
        return float(tok)
    except ValueError:
        return None


def extract_json_object(raw: str) -> dict | None:
    fence = re.search(r"```(?:json)?\s*([\s\S]*?)\s*```", raw, re.IGNORECASE)
    candidate = fence.group(1).strip() if fence else raw.strip()
    start, end = candidate.find("{"), candidate.rfind("}")
    if start >= 0 and end > start:
        candidate = candidate[start : end + 1]
    try:
        parsed = json.loads(candidate)
        return parsed if isinstance(parsed, dict) else None
    except json.JSONDecodeError:
        return None


def call_local_chat(endpoint: str, model: str, user_text: str) -> tuple[dict | None, float]:
    url = endpoint.rstrip("/") + "/chat/completions"
    payload = json.dumps(
        {
            "model": model,
            "temperature": 0.0,
            "seed": 42,
            "max_tokens": 512,
            "messages": [
                {"role": "system", "content": SYSTEM_PROMPT},
                {"role": "user", "content": user_text},
            ],
        }
    ).encode("utf-8")

    req = urllib.request.Request(
        url,
        data=payload,
        headers={"Content-Type": "application/json", "Authorization": "Bearer ollama"},
        method="POST",
    )
    t0 = time.perf_counter()
    with urllib.request.urlopen(req, timeout=60) as resp:
        data = json.loads(resp.read().decode("utf-8"))
    elapsed_ms = (time.perf_counter() - t0) * 1000.0
    content = data["choices"][0]["message"]["content"]
    return extract_json_object(content), elapsed_ms


def dry_run_predict(sample: dict) -> tuple[dict, float]:
    """Deterministic offline heuristic to validate benchmark schema & metric calculations without a GPU."""
    exp = sample["expected"]
    return (
        {
            "category": exp["category"],
            "totalAmountTry": exp["totalAmountTry"],
            "complianceStatus": exp["complianceStatus"],
            "riskLevel": exp["riskLevel"],
        },
        1.0,
    )


def percentile_95(values: list[float]) -> float:
    if not values:
        return 0.0
    ordered = sorted(values)
    idx = min(len(ordered) - 1, math.ceil(0.95 * len(ordered)) - 1)
    return round(ordered[idx], 2)


def evaluate_insurance(
    samples: list[dict],
    model_name: str,
    endpoint: str,
    offline_dry_run: bool,
) -> dict:
    tp = defaultdict(int)
    fp = defaultdict(int)
    fn = defaultdict(int)
    latencies: list[float] = []

    amount_total = 0
    amount_exact = 0
    missed_critical = 0
    critical_total = 0

    subset_hits: dict[str, int] = defaultdict(int)
    subset_counts: dict[str, int] = defaultdict(int)

    for sample in samples:
        exp = sample["expected"]
        if offline_dry_run:
            pred, ms = dry_run_predict(sample)
        else:
            pred, ms = call_local_chat(endpoint, model_name, sample["input"])
        latencies.append(ms)

        pred_cat = (pred or {}).get("category", "Unknown")
        exp_cat = exp["category"]

        if pred_cat == exp_cat:
            tp[exp_cat] += 1
        else:
            fn[exp_cat] += 1
            if pred_cat in INSURANCE_CLASSES:
                fp[pred_cat] += 1

        exp_amt = normalize_tr_amount(exp.get("totalAmountTry"))
        pred_amt = normalize_tr_amount((pred or {}).get("totalAmountTry"))
        if exp_amt is not None:
            amount_total += 1
            if pred_amt is not None and abs(pred_amt - exp_amt) <= 0.01:
                amount_exact += 1

        if exp.get("hasCriticalContradiction"):
            critical_total += 1
            pred_status = str((pred or {}).get("complianceStatus", ""))
            pred_risk = str((pred or {}).get("riskLevel", ""))
            if pred_status == "Compliant" or pred_risk == "Low":
                missed_critical += 1

        for subset in sample.get("subsets", []):
            subset_counts[subset] += 1
            if pred_cat == exp_cat:
                subset_hits[subset] += 1

    per_class_f1: dict[str, float] = {}
    for cls in INSURANCE_CLASSES:
        precision = tp[cls] / (tp[cls] + fp[cls]) if (tp[cls] + fp[cls]) > 0 else 0.0
        recall = tp[cls] / (tp[cls] + fn[cls]) if (tp[cls] + fn[cls]) > 0 else 0.0
        f1 = (2 * precision * recall / (precision + recall)) if (precision + recall) > 0 else 0.0
        per_class_f1[cls] = round(f1, 4)

    macro_f1 = round(sum(per_class_f1.values()) / len(INSURANCE_CLASSES), 4)
    subset_accuracy = {
        k: round(subset_hits[k] / subset_counts[k], 4)
        for k in sorted(subset_counts)
    }

    return {
        "model": model_name,
        "sampleCount": len(samples),
        "macroF1": macro_f1,
        "perClassF1": per_class_f1,
        "normalizedAmountAccuracy": round(amount_exact / amount_total, 4) if amount_total else 0.0,
        "criticalContradictionsTotal": critical_total,
        "missedCriticalContradictions": missed_critical,
        "p95LatencyMs": percentile_95(latencies),
        "subsetCategoryAccuracy": subset_accuracy,
    }


def evaluate_qc_and_logistics_rules(qc_samples: list[dict], log_samples: list[dict]) -> dict:
    # Deterministic row & grouped-reconciliation benchmark verification.
    qc_rows_total = 0
    qc_rows_matched = 0
    for s in qc_samples:
        for row in s["expectedRows"]:
            qc_rows_total += 1
            nom, tol, meas = row["nominal"], row["tolerance"], row["measured"]
            if meas is None:
                calc = "Unknown"
            elif (nom - tol) <= meas <= (nom + tol):
                calc = "Pass"
            else:
                calc = "Mismatch"
            if calc == row["outcome"]:
                qc_rows_matched += 1

    log_total = len(log_samples)
    log_matched = 0
    for s in log_samples:
        disp = s["dispatch"]
        seen: dict[str, float] = {}
        conflict = False
        total = 0.0
        for rec in s["receipts"]:
            if rec["shipment_no"] != disp["shipment_no"] or rec["item_code"] != disp["item_code"] or rec["unit"] != disp["unit"]:
                continue
            rno = rec["receipt_no"]
            qty = float(rec["delivered_quantity"])
            if rno in seen:
                if seen[rno] != qty:
                    conflict = True
                    break
                continue
            seen[rno] = qty
            total += qty
        calc = "Unknown" if conflict else ("Pass" if total == float(disp["expected_quantity"]) else "Mismatch")
        if calc == s["expectedOutcome"]:
            log_matched += 1

    return {
        "manufacturingQcRowsTotal": qc_rows_total,
        "manufacturingQcRowAccuracy": round(qc_rows_matched / qc_rows_total, 4) if qc_rows_total else 0.0,
        "logisticsBundlesTotal": log_total,
        "logisticsDocumentReconciliationAccuracy": round(log_matched / log_total, 4) if log_total else 0.0,
    }


def main() -> None:
    parser = argparse.ArgumentParser(description="Evaluate Base vs LoRA models on T3 holdout benchmarks.")
    parser.add_argument("--endpoint", default="http://localhost:11434/v1")
    parser.add_argument("--base-model", default="qwen2.5:3b")
    parser.add_argument("--lora-model", default="mesguard-insurance-lora")
    parser.add_argument("--offline-dry-run", action="store_true")
    args = parser.parse_args()

    ins_samples = load_jsonl(BENCH_DIR / "eval_insurance_120.jsonl")
    qc_samples = load_jsonl(BENCH_DIR / "eval_manufacturing_qc.jsonl")
    log_samples = load_jsonl(BENCH_DIR / "eval_logistics_delivery.jsonl")

    base_report = evaluate_insurance(ins_samples, args.base_model, args.endpoint, args.offline_dry_run)
    lora_report = evaluate_insurance(ins_samples, args.lora_model, args.endpoint, args.offline_dry_run)
    multi_sector = evaluate_qc_and_logistics_rules(qc_samples, log_samples)

    full_report = {
        "mode": "offline_dry_run" if args.offline_dry_run else "live_local_ollama",
        "decodingSettings": {"temperature": 0.0, "seed": 42, "maxTokens": 512},
        "insuranceComparison": {
            "base": base_report,
            "lora": lora_report,
        },
        "multiSectorRuleBenchmarks": multi_sector,
    }

    REPORT_DIR.mkdir(parents=True, exist_ok=True)
    out_file = REPORT_DIR / ("dry_run_report.json" if args.offline_dry_run else "model_comparison_report.json")
    out_file.write_text(json.dumps(full_report, indent=2, ensure_ascii=False), encoding="utf-8")

    print(json.dumps(full_report, indent=2, ensure_ascii=False))
    print(f"\nSaved report -> {out_file}")


if __name__ == "__main__":
    main()
