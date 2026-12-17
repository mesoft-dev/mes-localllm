# mes-localllm geliştirme planı

17 Aralık 2026 · İncelenen sürüm `1c490b8` · Öneriler henüz uygulanmadı.

**Ürün hedefi** — Kurum ağı içinde çalışan, sektörden bağımsız bir belge işleme platformu kurmak. İlk üç örnek sigortada hasar karşılaştırması, üretimde kalite raporu kontrolü ve lojistikte teslimat mutabakatı. Ortak akış tek belgeyi, çoklu belgeleri ve tekrarlanan tablo satırlarını desteklemeli.

**İlk PR için H1'i seç.** Küçük bir değişiklikle uzmanın gerçekten işlem yapabileceği kuyruğu düzeltir. Sonra H2 ve H3 ile yanlış karar ve eksik kayıt riskini azalt. Çok kullanıcılı pilot öncesi G1'i, dış model içeren pilot öncesi G2'yi tamamla.

## 1. Hata ve tutarlılık işleri

Aşağıdakiler kaynak kod incelemesinden çıkan bulgular. Kabul senaryoları yazılacak regresyon testleridir. Eşzamanlılık ve kesinti senaryoları canlı sistemde yeniden üretilmedi.

### [x] H1 · P0 · İnceleme kuyruğunu sayaçla eşitle

- **Bulgu** — `src/MesLocalLlm.Api/Program.cs:368,430–437,575` sayaca yalnızca tamamlanmış ve karar bekleyen belgeleri katıyor. Liste yalnızca kararı süzüyor. Yeni belgenin varsayılan kararı `Pending`. `admin-ui/src/App.tsx:606,706` bunu “Awaiting review” diye gösteriyor. Başarısız bir belge böylece uzmana iş olarak görünebilir.
- **Uygulama** — Sayaç ve liste için ortak bir EF sorgusu kullan. Panelde işlem bitmeden karar etiketini gizle. Başarısızları ayrı işlem durumu filtresinden erişilebilir tut. API'de ham karar filtresine ihtiyaç varsa ayrı bir `awaitingReview` seçeneği ekle.
- **Kabul** — Birer queued, processing, failed, completed/pending ve completed/approved kaydı oluştur. Sayaç ve inceleme filtresi yalnızca completed/pending kaydını döndürsün. Onaydan sonra ikisi de sıfırlansın.

### [x] H2 · P0 · Model yanıtını karar vermeden önce doğrula

- **Bulgu** — `Agents/Models/AgentOutputs.cs` JSON'u nesneye dönüştürüyor. `InsuranceDocumentWorkflow.cs:194,238–243,424–428` enum dönüşümüne güveniyor. Örneğin `"999"` sayısal olarak çözümlenebilir ama tanımlı risk seviyesi değildir. Ayrıca `Pending` geçerli bir kayıt durumu olsa da bitmiş bir denetim sonucu olamaz.
- **Uygulama** — Üç ajan için ayrı doğrulayıcı kullan. İzin verilen metin değerlerini, zorunlu alanları ve güven puanının 0–1 aralığında olduğunu kontrol et. Geçersiz yerel çıktıyı mevcut manuel inceleme akışına bağla. Geçersiz dış model önerisi yerel riski değiştirmesin. Teknik çağrı başarısı ile kullanılabilir yanıtı ayrı izle.
- **Kabul** — `AgentJsonParserTests.cs` ve iş akışı testlerine boş nesne, eksik risk, sayısal kategori, `Pending`, aralık dışı güven ve geçerli yanıt ekle. Hiçbir geçersiz yerel yanıt tek başına uygun kararı üretmesin. Mevcut yüksek risk korunmalı.

### [x] H3 · P0 · Belge silme ve denetim kaydını birlikte tamamla

- **Bulgu** — `Program.cs:606–627` önce `ExecuteDeleteAsync`, sonra günlük için `SaveChangesAsync` çağırıyor. Ortak işlem yok. İki yazma arasındaki kesintide silinen belgeye ait silme olayı eksik kalabilir.
- **Uygulama** — İki yazmayı tek PostgreSQL transaction içine al. Etkilenen satır sayısı bir değilse başarı olayı üretme. Kalıcı olayda belge kimliği, aktör, zaman ve gerekçe tut. Silinen içeriği tekrar kopyalama.
- **Kabul** — Test veritabanında günlük yazımını başarısız kıl. Belge, PDF ve adımlar korunmalı. Başarılı silmede hepsi kalkmalı ve tek olay kalmalı. Aynı belgeye iki silme isteği de tek olay üretmeli.

### [x] H4 · P1 · Mükerrer belge için tek bir kural kullan

- **Bulgu** — `InsuranceDocumentWorkflow.cs:105–113` aynı SHA-256 değerindeki başka herhangi bir başarısız olmayan kaydı buluyor. `Program.cs:462` yalnızca daha eski kayda bakıyor. İki yükleme birlikte kaydedilirse ikisi de diğerini ilk belge sayabilir. Ayrıca ilk belge silinirse liste etiketi değişebilir.
- **Uygulama** — Yükleme sırasında hash bazında işlemleri sırala. İlk kaydı ve sonrakilerin `DuplicateOfId` ilişkisini kalıcılaştır. İlk kayıt silindiğinde geçmişteki eşleşme bilgisini koru. Aynı istek tekrarını yeni bir bilinçli yüklemeden ayırmak için işlem kimliği kullan.
- **Kabul** — Aynı PDF'yi iki farklı adla paralel gönder. Bir asıl ve bir kopya oluşsun. Eşit zaman damgasında da liste, detay ve denetim kaydı tutarlı olsun. Aynı işlem kimliğiyle tekrar tek sonuç döndürsün.

## 2. Güvenlik ve veri yönetimi

Bu bölüm savunma ve ürün gereksinimi önerileridir. Mevcut `LocalOnly` varsayılanını ve yüklemenin kurum politikasını gevşetememesi kuralını bütün sürümlerde koru.

| İş | Uygulama | Kabul ölçütü |
|---|---|---|
| [ ] G1 · P0 · Kişisel hesap ve görev ayrımı | README'deki tek hesap modelinden kişisel hesaplara geç. Uzman kendi dosyasını görsün, yönetici politika belirlesin, denetçi salt okunur olayları görsün. Yetkileri API'de dosya kapsamıyla uygula. Yüksek riskli onayda ikinci kişiyi iste. | Sentetik iki ekip ve üç rolle erişim matrisi testi geçer. Aynı kişi iki onayı veremez. Geçmiş kararların aktörü korunur. |
| [ ] G2 · P0 · Dışarı gidecek içeriği sınırla | README serbest metinde maskeleme sınırını belgeliyor. İlk pilotta yerel kal. Sonraki sürümde maskeli mod için izinli yapılandırılmış alanlardan paket oluştur. Kullanıcıya son halini göster. Onayı içerik özeti ve politika sürümüne bağla. Değişiklikte yeniden onay iste. | Sahte istemciyle LocalOnly modunda sıfır çağrı doğrulanır. Maskeli modda ham PDF, serbest not ve ad alanı bulunmaz. Onaysız ya da değişmiş içerik gönderilmez. |
| [ ] G3 · P1 · Saklama ve silme | PDF, çıkarılmış metin, ajan çıktısı, günlük ve yedek için ayrı saklama çizelgesi oluştur. Süreleri kurum belirlesin. Silme önizlemesi, bekletme kararı ve sonuç raporu ekle. | Deneme çalışması yalnızca adayları sayar. Süresi dolan örnek temizlenir, bekletilen kalır. Geri yükleme tatbikatında silme kayıtları yeniden uygulanır. |
| [ ] G4 · P1 · Denetlenebilir model çağrısı | İş akışında dış istekten önce işaretlenen `DataLeftNetwork` olası aktarımı temsil ediyor. Panelde izin, çağrı girişimi, yanıt ve belirsiz sonucu ayrı göster. Denetim olayına model, kural ve istek kimliği yaz. | Zaman aşımı yerel işlem diye sayılmaz. Başarılı yanıt gibi de görünmez. Yeniden başlatmada belirsiz çağrı otomatik yinelenmez. |

## 3. Sektörden bağımsız mimari ve farklılaşma

[Amazon Textract](https://docs.aws.amazon.com/textract/latest/dg/how-it-works-analyzing.html) form ve tablo çıkarımı, [Azure Document Intelligence](https://learn.microsoft.com/en-us/azure/ai-services/document-intelligence/concept/analyze-document-response?view=doc-intel-4.0.0) sayfa ve yerleşim bilgisi sunuyor. Bunları temel beklenti kabul et. Pilotlarda ölçülecek fark, kurumun kendi kurallarını üç sektörde aynı yerel kurulumla çalıştırabilmesi ve her bulguyu belgedeki kaynağına kadar izleyebilmesi. Bu karşılaştırma iki ürünün tüm yeteneklerini kapsamıyor.

### Ortak çekirdek ile senaryo arasındaki sınır

| Katman | Ortak sorumluluk | Senaryonun sağladığı bilgi |
|---|---|---|
| Belge alımı | PDF, hash, OCR, sayfa ve metin konumu | Beklenen belge tipleri ve adetleri |
| Yerel çıkarım | Model istemcisi, yapılandırılmış çıktı doğrulama, kaynak eşleme | Alan şeması, Türkçe etiketler, örnekler, isteğe bağlı yerel model |
| Kontrol | Ondalık hesap, birim kontrolü, satır eşleme, eksik veri durumu | Hangi alanların hangi koşulla karşılaştırılacağı |
| İnceleme | Yetki, kuyruk, düzeltme, karar geçmişi, rapor | Ekran başlıkları, gösterilecek kolonlar, bulgu metinleri |
| Veri yönetimi | Kurum politikası, saklama, günlük ve model erişimi | Yalnızca daha sıkı kısıtlar. Üç demoda da `LocalOnly` zorunlu. |

### Uygulama sırası

1. **[ ] Ü1 · Belge ve inceleme kaydı.** `InsuranceDocument` içindeki ortak bilgileri `Document` modeline ayır. `Case` bir inceleme işini, `CaseDocument` o işteki belgenin rolünü temsil etsin. Tek PDF yüklenince de bir iş oluşturulabilsin. `Case` üzerinde senaryo kimliği, sürüm ve durum tut. İşlem hatası, kural sonucu ve insan kararı ayrı kalsın.
2. **[ ] Ü2 · Sürümlü senaryo tanımı.** `IInsuranceAgentWorkflow` yerine ortak bir `IDocumentWorkflow` tanımla. Önerilen `scenarios/<id>/v1/` dizininde belge rolleri, alan şeması, istemler, kurallar ve test örnekleri bulunsun. Tanımları başlangıçta doğrula. Bilinmeyen alan veya işlem içeren senaryoyu etkinleştirme. İlk sürümde kullanıcı senaryoyu seçsin. Her senaryo için ayrı model eğitmek zorunlu olmasın.
3. **[ ] Ü3 · Kanıt ve kurallar.** Her alan için belge, sayfa, varsa tablo satırı, ham değer, normalize değer, birim ve OCR bilgisini sakla. Model değerleri çıkarsın. Hesapları kod yapsın. İlk işlemler zorunlu alan, eşitlik, aralık, fark ve anahtara göre gruplu toplam olsun. Sonuçlar `Pass`, `Mismatch` veya `Unknown` olsun. Eksik veri sıfıra çevrilmesin. Serbest kod çalıştıran kural dosyası kullanma.
4. **[ ] Ü4 · Ortak API ve panel.** `GET /api/scenarios` etkin tanımları listelesin. `POST /api/cases` seçimi kaydetsin. Belge ekleme ve analizi başlatma ayrı adımlar olsun. Panel şemadan alanları ve tablo kolonlarını üretsin. Bulguya tıklanınca PDF sayfası ve alıntı açılsın. Düzeltmede yalnızca ilgili kontrolleri yeniden hesapla. Eski değer, uzman, gerekçe ve kural sürümü korunsun.

**Geçiş planı** — `DocumentCategory`, `DocumentFacts` içindeki poliçe ve hasar kuralları, `AgentOutputs.cs` içindeki sigorta alanları ile mevcut LoRA seçimini sigorta senaryosuna taşı. `ApiDtos.cs`, `admin-ui/src/types.ts` ve `App.tsx` içindeki sabit alanları kademeli değiştir. Eski belgelere `insurance.claim.v1` eşlemesi yap. Geçmiş belgeleri otomatik gruplayıp yeniden analiz etme. Eski API'nin poliçe, hasar ve TL alanlarını geçiş süresince uyumluluk katmanında döndür. Eski belge kimliklerinin, PDF'lerin ve kararların değişmediğini test et.

**Genellik testi** — Dördüncü bir deneme tanımını mevcut işlemlerle yalnızca senaryo dosyaları ekleyerek çalıştır. Çekirdekte yeni enum, veritabanında yeni sektör kolonu veya panelde sektöre özel koşul gerekmemeli. Yeni bir hesap türü gerektiğinde onu ayrı, test edilmiş bir işlem olarak ekle.

## 4. Üç yerel demo senaryosu

Her demo için sentetik PDF'ler, beklenen alanları ve bulguları içeren bir `expected.json` ve kısa çalıştırma yönergesi hazırla. Aşağıdaki sayılar örnek test verisidir. Model ve OCR dosyaları önceden yerelde hazır olsun. Üç demo aynı kurulumda internet bağlantısı olmadan çalışmalı.

### [ ] S1 · Sigorta — Hasar dosyası karşılaştırması

- **Kullanıcı ve belgeler** — Hasar uzmanı bir poliçe, bir eksper raporu ve bir onarım faturası seçer. Belgeleri aynı işe kullanıcı bağlar.
- **Kural** — Poliçe numarasını ve kapsamı doğrula. Aynı para birimi ve hesaplama esasındaki fatura tutarını limit ve eksper tutarıyla ayrı karşılaştır.
- **Kabul** — 100.000 TL limit, 90.000 TL eksper bedeli ve 112.000 TL faturada iki ayrı fark göster. Fatura limitin 12.000 TL, eksper bedelinin 22.000 TL üzerinde. Uzman faturayı 92.000 TL olarak düzeltince yalnızca 2.000 TL eksper farkı kalsın. Para birimi eksikse sonuç belirsiz olsun. Ödeme kararı üretme.
- **Pilot ölçümü** — Dosya başına inceleme süresi ve uzmanların doğruladığı kritik farkların yakalanma oranı.

### [ ] S2 · Üretim — Kalite kontrol raporu

- **Kullanıcı ve belge** — Kalite mühendisi bir ölçüm raporu yükler. Parça kodu, lot, ölçüm adı, nominal değer, tolerans, ölçülen değer ve birim satır bazında çıkarılır.
- **Kural** — Her satırda ölçümü nominal değer ± tolerans aralığıyla karşılaştır. Sınırlar dahil olsun. Türkçe ondalık virgülü destekle. Birimi bilinmeyen satırı incelemeye ayır.
- **Kabul** — Çap 20,00 ± 0,05 mm iken 20,05 mm geçer. 20,08 mm üst sınırı 0,03 mm aşar. Boş ölçüm üçüncü bir satırda belirsiz görünür. Mühendis bulgudan ilgili satıra ulaşır. Lotun serbest bırakılması insana kalır.
- **Pilot ölçümü** — Hatalı satır yakalama oranı ve rapor başına manuel veri girişi süresi.

### [ ] S3 · Lojistik — Kısmi teslimat mutabakatı

- **Kullanıcı ve belgeler** — Depo sorumlusu bir sevk irsaliyesi ve birden fazla teslim tutanağını aynı işe ekler. Sevk numarası, teslim tutanağı numarası, ürün kodu, miktar ve birim çıkarılır.
- **Kural** — Aynı sevk, ürün ve birimdeki benzersiz teslimatları topla. Beklenen miktarla karşılaştır. Çelişkili tutanak sürümlerini manuel incelemeye ayır.
- **Kabul** — 100 adet sevk ve 60 + 35 adet teslim için 5 adet açık göster. İkinci tutanağın kopyası toplamı değiştirmesin. Yeni bir 5 adetlik teslimle açık kapansın. Aynı ürünün başka sevki veya koli birimindeki satırı toplama girmez.
- **Pilot ölçümü** — Sevkiyat başına mutabakat süresi ve yanlış açık bildirimlerinin oranı.

**Ortak demo çıkış ölçütü** — Her senaryo için uygun, çelişkili ve eksik verili en az üç örnek çalıştır. Dokuz örnekte de beklenen kural sonucunu, kaynak sayfasını ve sıfır dış model çağrısını doğrula. Sabit çıkarım verisiyle kural testlerini, gerçek PDF ve yerel modelle uçtan uca kalite ölçümünü ayrı raporla.

## 5. Ölçek ve model kalitesi

**Sigorta veri setinin ölçüm sınırı** — Mevcut veri hazırlama betiğinde altı sınıfın her birinden tek örnek bulunuyor. Değerlendirmeye yalnızca `DisputeAppeal` kalıyor. Bu bölme eğitim akışının çalıştığını denemeye yarar. Altı sınıfta LoRA'nın katkısını ölçmek için T3'teki bağımsız sete ihtiyaç var.

- [ ] **T1 · P1 · Kalıcı iş kuyruğu.** `Program.cs:702–748` OCR ve iş akışını HTTP isteği içinde bekliyor. Açılışta eski işler başarısız işaretleniyor (192–194). PDF ve işi birlikte kaydet, `202` ve iş kimliği dön. Süreli iş sahipliği, sınırlı eşzamanlılık ve aşama kaydı kullan. Panel işlem durumunu izlesin. Testte yerel analiz sırasında işçiyi yeniden başlat. Sonuç tek kez oluşsun. Dış çağrılarda G4 geçerli olsun.
- [ ] **T2 · P1 · Uzun belge kapsamı.** Mevcut 8.000 karakter sınırını aşan belgelerde sayfa gruplarını ayrı değerlendir. Bulguları kaynaklarına göre birleştir. Okunamayan veya işlenmeyen sayfa varsa manuel inceleme bayrağını koru. Yalnızca son sayfada limit değişikliği bulunan bir örneği teste ekle.
- [ ] **T3 · P1 · Model ölçümü.** `ml-pipeline/scripts/prepare_dataset.py:160–162` ilk beş örneği eğitime, kalanı değerlendirmeye ayırıyor. Üretim ve lojistik için ayrıca satır ve belge eşleme doğruluğunu ayrı test kümelerinde ölç. Sigortada ilk hedef olarak altı sınıfın her biri için 20 bağımsız sentetik test belgesi hazırla. Aynı dosya ve şablon ailesini eğitimle paylaşma. Tarama, Türkçe tarih, tutar ve eksik alan alt kümelerini raporla. Temel model ve LoRA'yı aynı ayarlarla karşılaştır. Sınıf bazlı F1, normalize tutar doğruluğu, kaçırılan kritik çelişki sayısı ve p95 süreyi kaydet. Bu küçük set pilot içindir.
- [ ] **T4 · P2 · Panel maliyeti.** `Program.cs:357–373` özet için tüm satırların seçili alanlarını belleğe alıyor. Sayımları SQL'e taşı. Liste sırasına tarih sonrasında benzersiz kimlik ekle. Aynı veriyle 1.000 ve 100.000 sentetik kayıtta sorgu süresi ile bellek tüketimini karşılaştır. Sayımlar eski sonuçlarla eşleşsin.
- [ ] **T5 · P1 · Sürekli doğrulama.** CI'daki .NET ve panel testlerine geçici PostgreSQL ile H1–H4 senaryolarını, sahte modelle G2 ve G4 akışlarını, panelde yükleme → inceleme → karar senaryosunu ekle. Gerçek müşteri dosyası veya ücretli model gerektirmesin.

## 6. Teslim sırası

| Aşama | İşler | Çıkış koşulu |
|---|---|---|
| 1 · Karar güvenilirliği | H1–H4, T5'in ilgili testleri, mevcut sigorta sonuçlarını sabitleme | Kuyruk, liste ve günlük aynı dosya geçmişini gösteriyor. Geçersiz model yanıtları incelemeye düşüyor. |
| 2 · Ortak çekirdek | Ü1–Ü4, S1 ve S2 | Aynı API ve panel hem tek rapor hem çok belgeli dosya işler. Eski sigorta kayıtları açılır. |
| 3 · Yerel demolar | S3, T3, genellik testi | Dokuz örnek çevrimdışı çalışır. Dördüncü deneme tanımı çekirdek değişikliği gerektirmez. |
| 4 · Kurum pilotu | G1, G3, T1, T2, T5 | Yetki, saklama ve yeniden başlatma testleri geçiyor. Uzman süresi ve kritik hata sayısı başlangıçla karşılaştırılıyor. |
| 5 · İsteğe bağlı genişleme | G2, G4 ve T4 | Dış model kapalıyken tüm temel işler sürüyor. Açılırsa izin ve aktarım geçmişi izlenebiliyor. |

Her aşamada mevcut kayıtların yükseltmesini boş ve dolu PostgreSQL üzerinde dene. Yeni alanları eski belgeler için önce isteğe bağlı tut. Şema değişikliklerinde `AppDbContext` ile `SchemaUpgrade` yollarını birlikte güncelle.
