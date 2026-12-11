"""
Prepares instruction-tuning JSONL datasets (train.jsonl / eval.jsonl) for LoRA fine-tuning.
Teaches a compact local LLM to classify and audit MesGuard Sigorta Turkish PDF documents
using strict structured JSON output.
"""

import json
from pathlib import Path

DATA_DIR = Path(__file__).resolve().parent.parent / "data"

SYSTEM_PROMPT = (
    "You are MesGuard Local Insurance AI, a privacy-preserving on-premise insurance document "
    "classifier and compliance auditor. Never hallucinate policy numbers. Return strict JSON "
    "with keys: category, confidence, policyNumber, claimNumber, totalAmountTry, "
    "complianceStatus, riskLevel, findings, requiresFrontierEscalation."
)

SAMPLES = [
    {
        "input": (
            "MESGUARD SIGORTA A.S. - GENISLETILMIS KASKO POLICESI\n"
            "Police No: MSG-2026-K-884120 | Sigortali: Ahmet Yilmaz | TCKN: 12345678901\n"
            "Teminat Limiti: 1.450.000 TL | Prim Tutari: 24.800 TL | Onay: Elektronik Imzali"
        ),
        "output": {
            "category": "Policy",
            "confidence": 0.98,
            "policyNumber": "MSG-2026-K-884120",
            "claimNumber": None,
            "totalAmountTry": 24800,
            "complianceStatus": "Compliant",
            "riskLevel": "Low",
            "findings": ["Mandatory fields present", "Valid electronic signature"],
            "requiresFrontierEscalation": False,
        },
    },
    {
        "input": (
            "MESGUARD SIGORTA A.S. - HASAR IHBAR FORMU\n"
            "Hasar Dosya No: HSR-2026-004912 | Police No: MSG-2026-K-884120\n"
            "Olay Tarihi: 04.03.2026 | Tahmini Hasar Tutari: 42.500 TL | Imza: Mevcut"
        ),
        "output": {
            "category": "ClaimReport",
            "confidence": 0.96,
            "policyNumber": "MSG-2026-K-884120",
            "claimNumber": "HSR-2026-004912",
            "totalAmountTry": 42500,
            "complianceStatus": "Compliant",
            "riskLevel": "Low",
            "findings": ["Claim linked to active policy", "Accident report attached"],
            "requiresFrontierEscalation": False,
        },
    },
    {
        "input": (
            "MESGUARD SIGORTA A.S. - EKSPERTIZ RAPORU\n"
            "Hasar Dosya No: HSR-2026-004912 | Police No: MSG-2026-K-884120\n"
            "Talep Edilen Toplam Onarim Tutari: 1.620.000 TL (Limit: 1.450.000 TL)\n"
            "Eksper Islak/E-Imza: EKSIK"
        ),
        "output": {
            "category": "DamageAssessment",
            "confidence": 0.95,
            "policyNumber": "MSG-2026-K-884120",
            "claimNumber": "HSR-2026-004912",
            "totalAmountTry": 1620000,
            "complianceStatus": "NonCompliant",
            "riskLevel": "High",
            "findings": [
                "Claimed repair cost exceeds policy coverage limit (1,450,000 TL)",
                "Missing mandatory adjuster signature",
                "Potential fraud / amount mismatch with minor parking incident",
            ],
            "requiresFrontierEscalation": True,
        },
    },
    {
        "input": (
            "ANADOLU OTO SERVIS LTD. STI. - ONARIM FATURASI\n"
            "Fatura No: AOS2026000001842 | VKN: [BELIRTILMEMIS] | Police No: [EKSIK]\n"
            "Genel Toplam: 54.000 TL"
        ),
        "output": {
            "category": "RepairInvoice",
            "confidence": 0.94,
            "policyNumber": None,
            "claimNumber": None,
            "totalAmountTry": 54000,
            "complianceStatus": "NeedsReview",
            "riskLevel": "Medium",
            "findings": [
                "Missing supplier Tax ID (VKN)",
                "Missing policy number reference on invoice",
            ],
            "requiresFrontierEscalation": False,
        },
    },
    {
        "input": (
            "MESGUARD SIGORTA A.S. - TAMAMLAYICI SAGLIK PROVIZYON TALEBI\n"
            "Police No: MSG-2026-S-551092 | Hasta: Zeynep Kaya | TCKN: 98765432109\n"
            "Tani Kodu: M54.5 | Tahmini Tutar: 18.750 TL | KVKK Onayi: Mevcut"
        ),
        "output": {
            "category": "HealthPreAuth",
            "confidence": 0.97,
            "policyNumber": "MSG-2026-S-551092",
            "claimNumber": None,
            "totalAmountTry": 18750,
            "complianceStatus": "Compliant",
            "riskLevel": "Low",
            "findings": [
                "Sensitive health data and TCKN detected - keep strictly local",
                "KVKK consent confirmed",
            ],
            "requiresFrontierEscalation": False,
        },
    },
    {
        "input": (
            "MESGUARD SIGORTA A.S. - KONUT HASAR ITIRAZ DILEKCESI\n"
            "Police No: MSG-2026-D-332910 | Hasar Dosya No: HSR-2026-005201\n"
            "Talep: 285.000 TL vs Onay: 110.000 TL | Komsu Mali Mesuliyet ve Dahili Su kloz cakismasi"
        ),
        "output": {
            "category": "DisputeAppeal",
            "confidence": 0.91,
            "policyNumber": "MSG-2026-D-332910",
            "claimNumber": "HSR-2026-005201",
            "totalAmountTry": 285000,
            "complianceStatus": "NeedsReview",
            "riskLevel": "High",
            "findings": [
                "Multi-clause policy interpretation dispute (Neighbor Liability vs Internal Water)",
                "Significant gap between claimed (285,000 TL) and approved (110,000 TL) amounts",
            ],
            "requiresFrontierEscalation": True,
        },
    },
]


def to_chat_record(sample: dict) -> dict:
    return {
        "messages": [
            {"role": "system", "content": SYSTEM_PROMPT},
            {"role": "user", "content": sample["input"]},
            {"role": "assistant", "content": json.dumps(sample["output"], ensure_ascii=False)},
        ]
    }


def main() -> None:
    DATA_DIR.mkdir(parents=True, exist_ok=True)
    train_path = DATA_DIR / "train.jsonl"
    eval_path = DATA_DIR / "eval.jsonl"

    # Duplicate base examples with slight framing variations for demo epoch stability
    train_records = [to_chat_record(s) for s in SAMPLES[:5]]
    eval_records = [to_chat_record(s) for s in SAMPLES[4:]]

    with train_path.open("w", encoding="utf-8") as f:
        for rec in train_records:
            f.write(json.dumps(rec, ensure_ascii=False) + "\n")

    with eval_path.open("w", encoding="utf-8") as f:
        for rec in eval_records:
            f.write(json.dumps(rec, ensure_ascii=False) + "\n")

    print(f"Wrote {len(train_records)} training samples to {train_path}")
    print(f"Wrote {len(eval_records)} eval samples to {eval_path}")


if __name__ == "__main__":
    main()
