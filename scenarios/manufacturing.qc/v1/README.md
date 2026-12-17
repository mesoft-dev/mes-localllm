# S2 · Üretim — Kalite Kontrol Raporu (`manufacturing.qc@v1`)

- **Politika:** `LocalOnly` (sıfır dış model çağrısı)
- **Roller:** `qc_report` (1, tekrarlanan ölçüm satırları)
- **Çalıştırma (çevrimdışı):**
  1. Örnek PDF'leri üret: `python ml-pipeline/scripts/generate_scenario_demo_pdfs.py`
  2. Panelde **Cases & Scenarios** → **Üretim — Kalite Kontrol Raporu** ile yeni iş oluştur.
  3. `scenarios/manufacturing.qc/v1/samples/s2_qc_report_mixed.pdf` dosyasını ekle ve **Run Local Analysis** çalıştır.
  4. `20,00 ± 0,05 mm` için `20,05 mm` geçer (`Pass`), `20,08 mm` `+0,03 mm` sapma verir (`Mismatch`), boş ölçüm ve bilinmeyen birim satırları `Unknown` olarak incelemeye ayrılır.
