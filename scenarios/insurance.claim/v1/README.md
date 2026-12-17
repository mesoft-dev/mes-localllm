# S1 · Sigorta — Hasar Dosyası Karşılaştırması (`insurance.claim@v1`)

- **Politika:** `LocalOnly` (sıfır dış model çağrısı)
- **Roller:** `policy` (1), `adjuster_report` (1), `repair_invoice` (1)
- **Çalıştırma (çevrimdışı):**
  1. Örnek PDF'leri üret: `python ml-pipeline/scripts/generate_scenario_demo_pdfs.py`
  2. Panelde **Cases & Scenarios** → **Sigorta — Hasar Dosyası Karşılaştırması** ile yeni iş oluştur.
  3. `scenarios/insurance.claim/v1/samples/` altındaki poliçe (`100.000 TL`), eksper (`90.000 TL`) ve fatura (`112.000 TL`) PDF'lerini rollerine ekle ve **Run Local Analysis** çalıştır.
  4. İki ayrı fark (`+12.000 TL` limit aşımı ve `+22.000 TL` eksper farkı) görülür; fatura `92.000 TL` olarak düzeltildiğinde yalnızca `+2.000 TL` eksper farkı kalır.
