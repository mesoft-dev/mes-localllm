"""
T3 Evaluation Benchmark Generator (Independent Holdout Sets)

Generates completely independent synthetic evaluation datasets that do NOT share
file names, company names, or prompt/document templates with prepare_dataset.py:
  1. eval_insurance_120.jsonl : 20 samples x 6 classes = 120 Turkish insurance documents
     with explicit subset tags (scanned_ocr_noise, turkish_date_format, turkish_amount_format,
     missing_fields, critical_contradiction).
  2. eval_manufacturing_qc.jsonl : 12 multi-row quality control measurement reports for
     row-level extraction and tolerance evaluation.
  3. eval_logistics_delivery.jsonl : 12 multi-document dispatch + receipt bundles for
     shipment/item/unit reconciliation evaluation.
"""

from __future__ import annotations

import json
import random
from pathlib import Path

DATA_DIR = Path(__file__).resolve().parent.parent / "data" / "benchmarks"

TURKISH_MONTHS = [
    "Ocak", "Subat", "Mart", "Nisan", "Mayis", "Haziran",
    "Temmuz", "Agustos", "Eylul", "Ekim", "Kasim", "Aralik",
]

INSURERS = [
    "Anadolu Guvence Sigorta A.S.",
    "Bosphorus Koruma Sigorta",
    "Ege Teminat Sigortacilik A.S.",
    "Karadeniz Emniyet Sigorta",
]

CITIES = ["Ankara", "Izmir", "Bursa", "Antalya", "Kocaeli", "Adana", "Gaziantep", "Eskisehir"]
SURNAMES = ["Aydin", "Celik", "Sahin", "Yildiz", "Koc", "Arslan", "Dogan", "Kilic", "Aslan", "Polat"]
NAMES = ["Murat", "Selin", "Burak", "Deniz", "Emre", "Elif", "Hakan", "Merve", "Oguz", "Ceren"]


def format_tr_amount(amount: int, style: int) -> str:
    s = f"{amount:,}".replace(",", ".")
    if style == 0:
        return f"{s},00 TL"
    if style == 1:
        return f"TRY {s}"
    return f"{s} TL"


def format_tr_date(day: int, month: int, year: int, style: int) -> str:
    if style == 0:
        return f"{day:02d} {TURKISH_MONTHS[month - 1]} {year}"
    if style == 1:
        return f"{day:02d}.{month:02d}.{year}"
    return f"{day:02d}/{month:02d}/{year}"


def apply_ocr_noise(text: str, rng: random.Random) -> str:
    replacements = [("i", "1"), ("O", "0"), ("l", "I")]
    lines = text.splitlines()
    if lines:
        idx = rng.randrange(len(lines))
        old, new = rng.choice(replacements)
        lines[idx] = lines[idx].replace(old, new, 1)
    return "[TARANMIS BELGE / OCR]\n" + "\n".join(lines)


def generate_insurance_benchmark(seed: int = 20261217) -> list[dict]:
    rng = random.Random(seed)
    records: list[dict] = []

    classes = [
        "Policy",
        "ClaimReport",
        "DamageAssessment",
        "RepairInvoice",
        "HealthPreAuth",
        "DisputeAppeal",
    ]

    for cls in classes:
        for i in range(1, 21):
            insurer = rng.choice(INSURERS)
            city = rng.choice(CITIES)
            person = f"{rng.choice(NAMES)} {rng.choice(SURNAMES)}"
            day = rng.randint(1, 28)
            month = rng.randint(1, 12)
            date_style = i % 3
            amount_style = i % 3
            date_str = format_tr_date(day, month, 2026, date_style)

            is_scanned = (i % 4 == 0)
            has_missing = (i % 5 == 0)
            has_contradiction = (cls in ("DamageAssessment", "DisputeAppeal") and i % 2 == 0) or (cls == "RepairInvoice" and i % 4 == 1)

            subsets: list[str] = []
            if is_scanned:
                subsets.append("scanned_ocr_noise")
            if date_style == 0:
                subsets.append("turkish_date_format")
            subsets.append("turkish_amount_format")
            if has_missing:
                subsets.append("missing_fields")
            if has_contradiction:
                subsets.append("critical_contradiction")

            policy_no = None if (has_missing and cls in ("RepairInvoice", "ClaimReport")) else f"BND-2026-{cls[:2].upper()}-{100000 + i * 37}"
            claim_no = f"DOS-2026-{5000 + i * 19}" if cls in ("ClaimReport", "DamageAssessment", "DisputeAppeal") else None

            if cls == "Policy":
                amount = rng.randint(12, 48) * 1000
                limit = rng.randint(800, 1800) * 1000
                compliance = "NeedsReview" if has_missing else "Compliant"
                risk = "Medium" if has_missing else "Low"
                body = (
                    f"{insurer} — SOZLESME OZETI (BASKI #{i})\n"
                    f"Sehir: {city} | Duzenleme: {date_str}\n"
                    f"Sozlesme No: {policy_no}\n"
                    f"Sigorta Ettiren: {person}\n"
                    f"Azami Teminat: {format_tr_amount(limit, amount_style)} | Yillik Prim: {format_tr_amount(amount, amount_style)}\n"
                    f"Imza Durumu: {'[EKSIK]' if has_missing else 'Nitelikli E-Imza Onayli'}"
                )
            elif cls == "ClaimReport":
                amount = rng.randint(15, 95) * 1000
                compliance = "NeedsReview" if has_missing else "Compliant"
                risk = "Medium" if has_missing else "Low"
                body = (
                    f"{insurer} — OLAY BILDIRIM TUTANAGI\n"
                    f"Dosya Ref: {claim_no} | Sozlesme Ref: {policy_no or '[BELIRTILMEMIS]'}\n"
                    f"Kaza Gunu: {date_str} | Il: {city} | Bildiren: {person}\n"
                    f"Beyan Edilen Hasar: {format_tr_amount(amount, amount_style)}\n"
                    f"Tutanak Eki: {'Mevcut' if not has_missing else 'Eksik'}"
                )
            elif cls == "DamageAssessment":
                limit = 200000
                amount = 245000 + i * 2500 if has_contradiction else rng.randint(25, 110) * 1000
                compliance = "NonCompliant" if has_contradiction else ("NeedsReview" if has_missing else "Compliant")
                risk = "High" if has_contradiction else ("Medium" if has_missing else "Low")
                body = (
                    f"BAGIMSIZ EKSPERTIZ DEGERLENDIRMESI — {city}\n"
                    f"Dosya Ref: {claim_no} | Police Ref: {policy_no}\n"
                    f"Inceleme Gunu: {date_str} | Uzman: {person}\n"
                    f"Police Teminat Limiti: {format_tr_amount(limit, amount_style)}\n"
                    f"Tespit Edilen Onarim Bedeli: {format_tr_amount(amount, amount_style)}\n"
                    f"Uzman Imzasi: {'EKSIK' if (has_missing or has_contradiction) else 'Onayli'}"
                )
            elif cls == "RepairInvoice":
                amount = rng.randint(18, 130) * 1000
                compliance = "NonCompliant" if has_contradiction else ("NeedsReview" if has_missing else "Compliant")
                risk = "High" if has_contradiction else ("Medium" if has_missing else "Low")
                vkn = "[EKSIK]" if (has_missing or has_contradiction) else f"482910{i:04d}"
                body = (
                    f"{city.upper()} YETKILI BAKIM MERKEZI — E-ARSIV FATURA\n"
                    f"Belge Tarihi: {date_str} | Vergi No (VKN): {vkn}\n"
                    f"Police Ref: {policy_no or '[EKSIK]'}\n"
                    f"Onarim Genel Toplam: {format_tr_amount(amount, amount_style)}\n"
                    f"{'UYARI: Fatura tutari eksper onayinin 35.000 TL uzerindedir.' if has_contradiction else 'Eksper onayi ile uyumludur.'}"
                )
            elif cls == "HealthPreAuth":
                amount = rng.randint(5, 45) * 1000
                compliance = "NeedsReview" if has_missing else "Compliant"
                risk = "Medium" if has_missing else "Low"
                body = (
                    f"OZEL {city.upper()} TIP MERKEZI — PROVIZYON ISTEMI\n"
                    f"Tarih: {date_str} | Police No: {policy_no}\n"
                    f"Hasta: {person} | TCKN: 345678901{i:02d}\n"
                    f"Planlanan Islem Tutari: {format_tr_amount(amount, amount_style)}\n"
                    f"Aydinlatma ve KVKK Onayi: {'[EKSIK]' if has_missing else 'Alindi'}"
                )
            else:  # DisputeAppeal
                amount = rng.randint(140, 380) * 1000
                approved = int(amount * 0.45)
                compliance = "NeedsReview"
                risk = "High" if has_contradiction else "Medium"
                body = (
                    f"TAZMINAT ITIRAZ VE YENIDEN INCELEME BASVURUSU\n"
                    f"Dosya Ref: {claim_no} | Police No: {policy_no} | Basvuru: {date_str}\n"
                    f"Basvuran: {person} ({city})\n"
                    f"Talep Edilen Tutar: {format_tr_amount(amount, amount_style)} | Onaylanan: {format_tr_amount(approved, amount_style)}\n"
                    f"Gerekce: {'Kloz cakismasi ve komsu rucu itirazi mevcuttur.' if has_contradiction else 'Ek belge sunumu.'}"
                )

            if is_scanned:
                body = apply_ocr_noise(body, rng)

            records.append(
                {
                    "id": f"eval-{cls.lower()}-{i:02d}",
                    "templateFamily": f"holdout_eval_v1_{cls.lower()}",
                    "subsets": subsets,
                    "input": body,
                    "expected": {
                        "category": cls,
                        "policyNumber": policy_no,
                        "claimNumber": claim_no,
                        "totalAmountTry": amount,
                        "complianceStatus": compliance,
                        "riskLevel": risk,
                        "hasCriticalContradiction": has_contradiction,
                    },
                }
            )

    return records


def generate_manufacturing_qc_benchmark() -> list[dict]:
    samples: list[dict] = []
    for idx in range(1, 13):
        pass_val = "20,05" if idx % 2 == 1 else "19,95"
        fail_val = "20,08" if idx % 2 == 1 else "19,91"
        expected_fail_diff = 0.03 if idx % 2 == 1 else -0.04
        samples.append(
            {
                "id": f"eval-qc-{idx:02d}",
                "scenarioId": "manufacturing.qc",
                "version": "v1",
                "documentText": (
                    f"PARCA: P-{4000 + idx} | LOT: L-2026-{idx:03d}\n"
                    f"1 | Cap | 20,00 | 0,05 | {pass_val} | mm\n"
                    f"2 | Cap | 20,00 | 0,05 | {fail_val} | mm\n"
                    f"3 | Cap | 20,00 | 0,05 | [EKSIK] | mm"
                ),
                "expectedRows": [
                    {"rowIndex": 1, "nominal": 20.00, "tolerance": 0.05, "measured": float(pass_val.replace(",", ".")), "unit": "mm", "outcome": "Pass", "difference": 0.0},
                    {"rowIndex": 2, "nominal": 20.00, "tolerance": 0.05, "measured": float(fail_val.replace(",", ".")), "unit": "mm", "outcome": "Mismatch", "difference": expected_fail_diff},
                    {"rowIndex": 3, "nominal": 20.00, "tolerance": 0.05, "measured": None, "unit": "mm", "outcome": "Unknown"},
                ],
            }
        )
    return samples


def generate_logistics_benchmark() -> list[dict]:
    samples: list[dict] = []
    for idx in range(1, 13):
        expected_qty = 100
        r1 = 60
        r2 = 35 if idx % 3 != 0 else 40
        has_conflict = idx % 4 == 0
        outcome = "Unknown" if has_conflict else ("Pass" if r1 + r2 == expected_qty else "Mismatch")
        samples.append(
            {
                "id": f"eval-log-{idx:02d}",
                "scenarioId": "logistics.delivery",
                "version": "v1",
                "dispatch": {"shipment_no": f"SHP-2026-{idx:04d}", "item_code": f"SKU-{idx:03d}", "expected_quantity": expected_qty, "unit": "adet"},
                "receipts": [
                    {"shipment_no": f"SHP-2026-{idx:04d}", "receipt_no": f"TSL-{idx}-1", "item_code": f"SKU-{idx:03d}", "delivered_quantity": r1, "unit": "adet"},
                    {"shipment_no": f"SHP-2026-{idx:04d}", "receipt_no": f"TSL-{idx}-2", "item_code": f"SKU-{idx:03d}", "delivered_quantity": r2, "unit": "adet"},
                    # Exact duplicate copy or conflicting version
                    {"shipment_no": f"SHP-2026-{idx:04d}", "receipt_no": f"TSL-{idx}-2", "item_code": f"SKU-{idx:03d}", "delivered_quantity": (r2 + 7 if has_conflict else r2), "unit": "adet"},
                    # Distractor in koli unit
                    {"shipment_no": f"SHP-2026-{idx:04d}", "receipt_no": f"TSL-{idx}-9", "item_code": f"SKU-{idx:03d}", "delivered_quantity": 5, "unit": "koli"},
                ],
                "expectedOutcome": outcome,
                "expectedDifference": None if has_conflict else (r1 + r2 - expected_qty),
            }
        )
    return samples


def write_jsonl(path: Path, records: list[dict]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("w", encoding="utf-8") as f:
        for rec in records:
            f.write(json.dumps(rec, ensure_ascii=False) + "\n")


def main() -> None:
    insurance = generate_insurance_benchmark()
    qc = generate_manufacturing_qc_benchmark()
    logistics = generate_logistics_benchmark()

    ins_path = DATA_DIR / "eval_insurance_120.jsonl"
    qc_path = DATA_DIR / "eval_manufacturing_qc.jsonl"
    log_path = DATA_DIR / "eval_logistics_delivery.jsonl"

    write_jsonl(ins_path, insurance)
    write_jsonl(qc_path, qc)
    write_jsonl(log_path, logistics)

    print(f"Wrote {len(insurance)} independent insurance eval samples -> {ins_path}")
    print(f"Wrote {len(qc)} manufacturing QC eval bundles -> {qc_path}")
    print(f"Wrote {len(logistics)} logistics reconciliation eval bundles -> {log_path}")


if __name__ == "__main__":
    main()
