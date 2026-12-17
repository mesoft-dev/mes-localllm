"""
Generates synthetic Turkish demo PDFs for S1 (Insurance Claim Comparison) and S2 (Manufacturing QC Report).
Runs 100% offline using reportlab.
"""

from pathlib import Path
from reportlab.lib.pagesizes import A4
from reportlab.pdfgen import canvas


ROOT = Path(__file__).resolve().parents[2]


def write_pdf(path: Path, title: str, lines: list[str]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    c = canvas.Canvas(str(path), pagesize=A4)
    width, height = A4
    c.setFont("Helvetica-Bold", 12)
    c.drawString(44, height - 56, title)
    c.line(44, height - 66, width - 44, height - 66)
    c.setFont("Helvetica", 10)
    y = height - 92
    for line in lines:
        c.drawString(44, y, line)
        y -= 20
    c.save()
    print(f"Created {path}")


def main() -> None:
    # S1: Insurance Claim Comparison (100.000 TL limit, 90.000 TL adjuster, 112.000 TL invoice)
    s1_dir = ROOT / "scenarios" / "insurance.claim" / "v1" / "samples"
    write_pdf(
        s1_dir / "s1_policy_100k.pdf",
        "MESGUARD SIGORTA A.S. - KASKO POLICESI",
        [
            "Police No: MSG-2026-K-100500",
            "Sigortali: Ali Veli | Vade: 01.01.2026 - 01.01.2027",
            "Teminat Limiti: 100.000 TL",
            "Kapsam: Kasko + Onarim Teminati",
        ],
    )
    write_pdf(
        s1_dir / "s1_adjuster_90k.pdf",
        "MESGUARD SIGORTA A.S. - EKSPERTIZ RAPORU",
        [
            "Police No: MSG-2026-K-100500",
            "Hasar Dosya No: HSR-2026-9001",
            "Onaylanan Hasar Bedeli: 90.000 TL",
            "Not: On camurluk, far ve kaput onarimi onaylanmistir.",
        ],
    )
    write_pdf(
        s1_dir / "s1_invoice_112k.pdf",
        "ANADOLU OTO SERVIS - ONARIM FATURASI",
        [
            "Police No: MSG-2026-K-100500",
            "Fatura No: AOS-2026-1120",
            "Genel Toplam: 112.000 TL",
        ],
    )
    write_pdf(
        s1_dir / "s1_invoice_missing_currency.pdf",
        "ANADOLU OTO SERVIS - ONARIM FATURASI (PARA BIRIMI EKSIK)",
        [
            "Police No: MSG-2026-K-100500",
            "Fatura No: AOS-2026-1121",
            "Genel Toplam: 88.000",
        ],
    )

    # S2: Manufacturing QC Report (Nominal 20,00 ± 0,05 mm)
    s2_dir = ROOT / "scenarios" / "manufacturing.qc" / "v1" / "samples"
    write_pdf(
        s2_dir / "s2_qc_report_mixed.pdf",
        "MESOFT URETIM A.S. - KALITE KONTROL OLCUM RAPORU",
        [
            "Parca Kodu: P-4020 | Lot No: LOT-2026-088",
            "Satir | Olcum Adi | Nominal | Tolerans | Olculen | Birim",
            "1 | Cap | 20,00 | 0,05 | 20,05 | mm",
            "2 | Cap | 20,00 | 0,05 | 20,08 | mm",
            "3 | Cap | 20,00 | 0,05 | [EKSIK] | mm",
            "4 | Boy | 50,00 | 0,10 | 50,02 | ?",
        ],
    )
    write_pdf(
        s2_dir / "s2_qc_report_pass.pdf",
        "MESOFT URETIM A.S. - KALITE KONTROL OLCUM RAPORU (UYGUN)",
        [
            "Parca Kodu: P-4020 | Lot No: LOT-2026-089",
            "Satir | Olcum Adi | Nominal | Tolerans | Olculen | Birim",
            "1 | Cap | 20,00 | 0,05 | 19,95 | mm",
            "2 | Cap | 20,00 | 0,05 | 20,05 | mm",
        ],
    )

    # S3: Logistics Partial Delivery Reconciliation (100 adet dispatched, 60 + 35 + duplicate + 5 + distractors)
    s3_dir = ROOT / "scenarios" / "logistics.delivery" / "v1" / "samples"
    write_pdf(
        s3_dir / "s3_dispatch_100.pdf",
        "MESOFT LOJISTIK A.S. - SEVK IRSALIYESI",
        [
            "Sevk No: SHP-2026-0100",
            "Satir | Urun Kodu | Sevk Miktari | Birim",
            "1 | SKU-550 | 100 | adet",
        ],
    )
    write_pdf(
        s3_dir / "s3_receipt_01_60.pdf",
        "MESOFT LOJISTIK A.S. - TESLIM TUTANAGI #1",
        [
            "Sevk No: SHP-2026-0100 | Tutanak No: TSL-2026-001",
            "Satir | Urun Kodu | Teslim Miktari | Birim",
            "1 | SKU-550 | 60 | adet",
        ],
    )
    write_pdf(
        s3_dir / "s3_receipt_02_35.pdf",
        "MESOFT LOJISTIK A.S. - TESLIM TUTANAGI #2",
        [
            "Sevk No: SHP-2026-0100 | Tutanak No: TSL-2026-002",
            "Satir | Urun Kodu | Teslim Miktari | Birim",
            "1 | SKU-550 | 35 | adet",
        ],
    )
    write_pdf(
        s3_dir / "s3_receipt_02_duplicate_copy.pdf",
        "MESOFT LOJISTIK A.S. - TESLIM TUTANAGI #2 (KOPYA)",
        [
            "Sevk No: SHP-2026-0100 | Tutanak No: TSL-2026-002",
            "Satir | Urun Kodu | Teslim Miktari | Birim",
            "1 | SKU-550 | 35 | adet",
        ],
    )
    write_pdf(
        s3_dir / "s3_receipt_03_5.pdf",
        "MESOFT LOJISTIK A.S. - TESLIM TUTANAGI #3",
        [
            "Sevk No: SHP-2026-0100 | Tutanak No: TSL-2026-003",
            "Satir | Urun Kodu | Teslim Miktari | Birim",
            "1 | SKU-550 | 5 | adet",
        ],
    )
    write_pdf(
        s3_dir / "s3_receipt_distractor_other_shipment_and_koli.pdf",
        "MESOFT LOJISTIK A.S. - DIGER SEVK VE KOLI TUTANAGI",
        [
            "Tutanak No: TSL-2026-099",
            "1 | SHP-2026-9999 | SKU-550 | 5 | adet",
            "2 | SHP-2026-0100 | SKU-550 | 5 | koli",
        ],
    )
    write_pdf(
        s3_dir / "s3_receipt_02_conflicting.pdf",
        "MESOFT LOJISTIK A.S. - TESLIM TUTANAGI #2 (CELISKILI SURUM)",
        [
            "Sevk No: SHP-2026-0100 | Tutanak No: TSL-2026-002",
            "Satir | Urun Kodu | Teslim Miktari | Birim",
            "1 | SKU-550 | 40 | adet",
        ],
    )


if __name__ == "__main__":
    main()
