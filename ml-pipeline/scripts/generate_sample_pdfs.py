"""
Generates synthetic Turkish insurance PDF documents for MesGuard Sigorta A.S. (fictional).
These PDFs can be uploaded directly to the .NET API / Admin UI or used to build LoRA training datasets.
"""

from pathlib import Path
from reportlab.lib.pagesizes import A4
from reportlab.pdfgen import canvas


OUTPUT_DIR = Path(__file__).resolve().parent.parent / "data" / "generated_pdfs"

DOCUMENTS = [
    {
        "filename": "01_kasko_policesi_valid.pdf",
        "title": "MESGUARD SIGORTA A.S. - GENISLETILMIS KASKO POLICESI",
        "lines": [
            "Belge Tipi: Kasko Sigorta Policesi",
            "Police No: MSG-2026-K-884120",
            "Tanzim Tarihi: 12.01.2026 | Vade: 12.01.2026 - 12.01.2027",
            "Sigortali: Ahmet Yilmaz | TCKN: 12345678901",
            "Telefon: +90 532 555 01 10 | E-posta: ahmet.yilmaz@example.com",
            "Arac Plakasi: 34 MSG 2026 | Marka/Model: Toyota Corolla Hybrid 2024",
            "Teminat Limiti: 1.450.000 TL | Prim Tutari: 24.800 TL",
            "Muafiyet Orani: %2 | Ikame Arac: 14 Gun Dahil",
            "Yetkili Acente: Mesoft Sigorta Aracilik Hizmetleri (Levha No: T12345-6789)",
            "Onay Durumu: Elektronik Imzali ve Gecerli",
        ],
    },
    {
        "filename": "02_hasar_ihbar_formu_valid.pdf",
        "title": "MESGUARD SIGORTA A.S. - HASAR IHBAR FORMU",
        "lines": [
            "Belge Tipi: Trafik / Kasko Hasar Ihbar Formu",
            "Hasar Dosya No: HSR-2026-004912",
            "Police No: MSG-2026-K-884120",
            "Olay Tarihi: 04.03.2026 | Ihbar Tarihi: 05.03.2026",
            "Sigortali: Ahmet Yilmaz | TCKN: 12345678901",
            "Olay Yeri: Istanbul / Kadikoy - Bagdat Caddesi",
            "Olay Ozeti: Park halindeki araca geri manevra yapan baska bir arac carpmistir.",
            "Kaza Tespit Tutanagi: Ekte mevcut (KTT-2026-99102)",
            "Tahmini Hasar Tutari: 42.500 TL",
            "Sigortali Imzasi: Mevcut (05.03.2026)",
        ],
    },
    {
        "filename": "03_eksper_raporu_anomalous.pdf",
        "title": "MESGUARD SIGORTA A.S. - EKSPERTIZ RAPORU",
        "lines": [
            "Belge Tipi: Motorlu Arac Ekspertiz Raporu",
            "Rapor No: EXP-2026-7731",
            "Hasar Dosya No: HSR-2026-004912 | Police No: MSG-2026-K-884120",
            "Eksper Adi: Mehmet Demir (Lisans No: E-4491)",
            "Inceleme Tarihi: 08.03.2026",
            "Tespit Edilen Hasar: On tampon ve far degisimi, kaput boyama",
            "Talep Edilen Toplam Onarim Tutari: 1.620.000 TL",
            "NOT: Onarim tutari police teminat limitini (1.450.000 TL) asmakta ve",
            "bildirilen hafif park hasari ile tutarsiz gorunmektedir.",
            "Eksper Islak/E-Imza: EKSIK",
        ],
    },
    {
        "filename": "04_servis_faturasi_missing_tax.pdf",
        "title": "ANADOLU OTO SERVIS LTD. STI. - ONARIM FATURASI",
        "lines": [
            "Belge Tipi: Anlasmali Servis Onarim Faturasi",
            "Fatura No: AOS2026000001842",
            "Fatura Tarihi: 10.03.2026",
            "Vergi Kimlik No (VKN): [BELIRTILMEMIS]",
            "Police No: [EKSIK]",
            "Yapilan Islem: Sol on camurluk degisimi, boya ve iscilik",
            "Parca Tutari: 31.000 TL | Iscilik: 14.000 TL | KDV (%20): 9.000 TL",
            "Genel Toplam: 54.000 TL",
            "Odeme IBAN: TR33 0006 1005 1978 6457 8413 26",
        ],
    },
    {
        "filename": "05_saglik_provizyon_pii.pdf",
        "title": "MESGUARD SIGORTA A.S. - TAMAMLAYICI SAGLIK PROVIZYON TALEBI",
        "lines": [
            "Belge Tipi: Ozel Saglik Provizyon Formu",
            "Police No: MSG-2026-S-551092",
            "Hasta Adi Soyadi: Zeynep Kaya | TCKN: 98765432109",
            "Telefon: +90 533 555 99 88 | E-posta: zeynep.kaya@example.com",
            "IBAN: TR12 0001 0017 4556 7890 1234 56",
            "Hastane: Ozel Marmara Tip Merkezi | Tarih: 11.03.2026",
            "Tani Kodu (ICD-10): M54.5 - Bel Agrisi",
            "Talep Edilen Islem: Lomber MR Goruntuleme + Fizik Tedavi (10 Seans)",
            "Tahmini Tutar: 18.750 TL | KVKK Acik Riza Onayi: Mevcut",
        ],
    },
    {
        "filename": "06_konut_hasar_dilekcesi_complex.pdf",
        "title": "MESGUARD SIGORTA A.S. - KONUT HASAR ITIRAZ DILEKCESI",
        "lines": [
            "Belge Tipi: Konut Sigortasi Hasar Itiraz ve Ek Inceleme Talebi",
            "Police No: MSG-2026-D-332910 | Hasar Dosya No: HSR-2026-005201",
            "Sigortali: Caner Ozturk | TCKN: 45678912345",
            "Konu: Ust kattan kaynaklanan su baskini ve komsu sorumluluk rucu itirazi",
            "Ozet: 22.02.2026 tarihinde ust dairenin tesisat patlamasi sonucu parke ve",
            "elektrik tesisatinda 285.000 TL hasar olusmustur. Eksper raporu yalnızca",
            "110.000 TL onaylamistir. Poliçedeki 'Komsu Mali Mesuliyet' ve 'Dahili Su'",
            "klozlarinin birlikte degerlendirilmesi ve hukuki rucu analizi talep edilmektedir.",
            "Not: Coklu kloz cakismasi nedeniyle ileri duzey hukuki/teknik analiz gerekebilir.",
        ],
    },
]


def render_pdf(filepath: Path, title: str, lines: list[str]) -> None:
    c = canvas.Canvas(str(filepath), pagesize=A4)
    width, height = A4

    c.setFont("Helvetica-Bold", 13)
    c.drawString(48, height - 64, title)
    c.line(48, height - 74, width - 48, height - 74)

    c.setFont("Helvetica", 10.5)
    y = height - 104
    for line in lines:
        c.drawString(48, y, line)
        y -= 22

    c.setFont("Helvetica-Oblique", 8.5)
    c.drawString(48, 42, "Generated synthetic sample for mes-localllm showcase (https://mesoft.dev)")
    c.save()


def main() -> None:
    OUTPUT_DIR.mkdir(parents=True, exist_ok=True)
    for doc in DOCUMENTS:
        out_path = OUTPUT_DIR / doc["filename"]
        render_pdf(out_path, doc["title"], doc["lines"])
        print(f"Created: {out_path}")


if __name__ == "__main__":
    main()
