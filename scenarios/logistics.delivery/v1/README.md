# S3 · Lojistik — Kısmi Teslimat Mutabakatı (`logistics.delivery@v1`)

- **Politika:** `LocalOnly` (sıfır dış model çağrısı)
- **Roller:** `dispatch_note` (1, tekrarlanan satırlar), `delivery_receipt` (1..20, tekrarlanan satırlar)
- **Çalıştırma (çevrimdışı):**
  1. Örnek PDF'leri üret: `python ml-pipeline/scripts/generate_scenario_demo_pdfs.py`
  2. Panelde **Cases & Scenarios** → **Lojistik — Kısmi Teslimat Mutabakatı** ile yeni iş oluştur.
  3. `scenarios/logistics.delivery/v1/samples/` altındaki 100 adetlik sevk irsaliyesi ile 60 adetlik ve 35 adetlik teslim tutanaklarını ekle (`5 adet` açık oluşur; 35 adetlik tutanağın kopyası eklense de açık değişmez).
  4. 5 adetlik üçüncü tutanak eklendiğinde açık kapanır (`Pass`). Başka sevk veya `koli` birimli satırlar toplama girmez; aynı tutanak numarasında çelişkili miktarlar `Unknown` olur.
