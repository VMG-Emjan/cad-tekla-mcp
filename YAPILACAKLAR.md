# Kalınan yer ve sıradaki işler

Son güncelleme: 04.12.2026 (öğleden sonra)

## Kalınan yer

**Sorun:** `export_drawings_dwg` v1.0.0'da DWG dosyası yazıyor ama içi boş. AutoCAD komut satırı (accoreconsole) dökümünde
yalnız 2 VIEWPORT ve içi boş blok tanımları vardı (GA'da 36 550, assembly'de 1 448 blok, hepsi yalnız `ENDBLK`); çizgi,
yazı ve sınırlar yoktu.

**Neden (Tekla dll'lerinin IL'i incelenerek ve ilk-şans istisna izlemesiyle bulundu):**

1. Motor (`DwgFileUpdater.ExportDwgToFile` → `DwgDatabaseUpdater.RefreshDwgDatabaseFromTSDatabase`) çizim çizgilerini
   Tekla'dan gRPC ile alıyor (`DrawingPresentationModelInterface.Connection`, port kayıt defterinden). Bu kısım sağlam:
   bir assembly çiziminde 12 görünüş, 712 parça geldi.
2. Her parça `DwgDatabaseUpdater.CheckObject` ile bloğa çevriliyor. `RunningInConsole == false` iken bu metot
   `Application.Current.Dispatcher.Invoke(...)` çağırıyor; köprüde WPF `Application` olmadığı için null →
   `NullReferenceException`. Çağıran döngü istisnayı **sessizce yutuyor** (`catch { }`), blok boş kalıyor.
   Ölçüm: bir assembly çiziminde 1 459 kez.
3. `RunningInConsole = true` tek başına yetmiyor: parça ayarı katman kurallarından geliyor
   (`Updater.GetSettings`), kural yoksa ya da `IncludeInExport=false` ise parça atlanıyor. Tekla'nın `standard.dwgsetting`
   dosyasında tek bir "her şeyi dahil et" kuralı var.

**Lab doğrulaması (ayrı bir deneme exe'siyle, gerçek Tekla'da):** `RunningInConsole = true` + `standard.dwgsetting`
kuralı + `SnapshotToModelSpace = true` → aynı assembly çizimi 204 KB / 0 varlık yerine 747 KB / ~13 000 varlık
(10 002 LINE, 665 TEXT, 67 HATCH, 82 CIRCLE, 44 ARC, 664 WIPEOUT, model uzayında 1 459 INSERT; sınırlar 0,0 – 1189,841).

**Depoda yapılanlar:**

- Çekirdek (1. tur):
  - `DwgExportSettings.ExportAllLayerRulesXml`: Tekla standard kuralının aynısı; ayar dosyasında kural yoksa bu kullanılır
    (`UsesBuiltInLayerRules = true`). `Defaults()` artık `SnapshotToModelSpace = true` (Tekla standard ile aynı).
  - Testler: ayar testleri güncellendi/eklendi; kararsız iki test düzeltildi (köprü bağlantısı 1 sn sınırına takılıyordu;
    ortam değişkeni değiştiren test sınıfları artık paralel koşmuyor). 283/283, art arda 4 koşuda geçti.
- Köprü (2. tur, aynı gün):
  - `DwgEngine` statik yapıcısında `DwgDatabaseUpdater.RunningInConsole = true`.
  - Ayar dosyasındaki kurallar boş ya da okunamazsa yerleşik "her şeyi dahil et" kuralı kullanılır ve uyarı verilir.
  - Yeni `Services/DwgContent.cs`: yazılan DWG, Tekla'nın Teigha host'u ile geri okunup viewport dışındaki varlıklar sayılır.
  - `DwgExportService`: sayı katman şablonunun kendi sayısından büyük değilse çizim `failed` olur ve dosya hedefe taşınmaz
    (geçici klasörde kalır). Yeni yazılan dosya okunamazsa da `failed` olur. Denetim hiç çalışamazsa (Tekla iç yapısı
    değişmişse) dosyalar kaydedilir ve sonuçta kaç dosyanın denetlenmediği yazılır.
  - Bağımsız inceleme (`ecc:csharp-reviewer`): kritik bulgu yok. Kilit riski, şablon nedeniyle gizlenen boşluk ve okunamayan
    dosya bulguları düzeltildi.
  - 283/283 test geçiyor.

- Köprü (3. tur, aynı gece) — **takılma nedeni:** Tekla motoru `catch` içinde `Trace.Assert(false, ileti)` çağırıyor;
  köprüde varsayılan dinleyici bunu ekranda modal "Assertion Failed" kutusu olarak açıp köprüyü kilitliyordu (Tekla
  "Creating marks..." de bekliyordu). Yeni `TeklaTrace`: köprü başında tüm dinleyicileri kaldırır, iletileri günlüğe yazar,
  kutu açmaz; bir çizimde motor hata bildirirse sonuçta uyarı (ya da hata iletisine ek) olur. .NET 4.8'de
  `Trace.Assert(false, …)` ile denendi: kutu açılmadı, ileti günlüğe ve sonuca geldi. 283/283 test.

- Köprü (4. tur, 04.12 sabah) — **gRPC portu:** motor çizgileri Tekla'nın sunum sunucusundan alıyor; portu kayıt
  defterinden okuyor ve Tekla bu değeri her oturumda yazmıyor. Yeni `PresentationPort`: bağlantı olmazsa yalnız çalışan
  Tekla'nın dinlediği portlarda Ping atar, cevap vereni iş için yazar, iş bitince eski değeri geri koyar (kullanıcı onayı:
  "Evet, yazsın"). Ayrıca denetlenemeyen DWG artık başarılı sayılmıyor (Codex önerisi).
- **Gerçek Tekla doğrulaması (04.12):** B.1 → 747 KB, 12 975 varlık (AutoCAD dökümü: 9 994 LINE, 665 TEXT, 67 HATCH,
  1 459 INSERT, A0 sınır), görsel olarak tam assembly çizimi. GA → 22 MB, 464 267 varlık, ~3 dk; pafta 23 780 × 841.
  İki işte de port bulundu (65505) ve iş sonunda geri alındı.

**Henüz yapılmayanlar:**

- 7940'ta (B.1, GA) arayüz karşılaştırması yapılmadı. Ama aynı ayarla LOD350'de arayüz çıktısı da antetsiz ve aynı
  pafta konumunda çıktığı için antet eksikliği / pafta kayması büyük olasılıkla Tekla'nın bu ayardaki kendi davranışı.
- **Sürüm 1.0.1 yayınlandı (04.12 13:26):** `releases.0.1` (sunucu + köprü), `--selftest` geçti, Claude Code kaydı bu
  klasöre çevrildi (`--register-claude`, `.claude.json` yedeği alınarak). Sonraki Claude Code oturumu 1.0.1'i kullanır.
  Neden: Claude Code her açılışta sunucuyu `dist`'ten yeniden başlattığı için `dist` hep kilitliydi. Eski `dist` artık
  kullanılmıyor (silmek kullanıcının kararı).
- **Pilot (04.12, kayıtlı MCP araçlarıyla, 7940):** 10 assembly + 10 single → 16 yazıldı, 4 başarısız (B.6, P.1, P.3,
  P.6 — Tekla "önce güncellenmeli" diyerek açmadı; numaralandırma güncel değil, araç güncellemez). Varlık: assembly
  4 749–12 976, single 96–213; 16'sı da görsel olarak tam çizim. Açık çizim / geçici klasör artığı kalmadı, port her işte
  bulunup geri alındı. B.2 ve B.5'te pafta dışında küçük bir nesne var (sınırlar paftadan taşıyor) — Tekla çiziminin
  kendisinden mi, doğrulanmadı.
- **7940 kaydedildi (04.12 13:27, kullanıcı onayı: "7940' ı kaydet sürüm uyarısı almayalım daha"):** model artık 2026
  sürümünde. Öncesinde tam yedek: `Tecla Proje°5-T-ANT-ESM-001\YEDEK_7940_2025-surum_20261204` (5 293 dosya, birebir).
  Tekla ayrıca `.db1.bak` bıraktı. Sonraki açılışta sürüm uyarısının gelmediği doğrulanmalı.
- Tam paket (1020 çizim) yapılmadı: hedef klasör ve ad şablonu kullanıcıdan; numaralandırma güncel olmadığı için bir
  kısım assembly / single başarısız olacak (pilotta 20'de 4).

## Sıradaki işler

1. ~~Derlenmiş sunucu + köprüyle GA ve bir assembly çizimini aktar~~ — **yapıldı (04.12)**, ikisi de dolu. Yeniden denemek
   için (Tekla + model açık, açık çizim yok; Bash'ten — PowerShell 5.1 JSON tırnaklarını düşürür, yollar düz bölüyle):

   ```bash
   R="<depo klasörü, düz bölüyle>"
   export TEKLA_MCP_BRIDGE="$R/src/TeklaMcp.Bridge/bin/Release/net48/TeklaMcp.Bridge.exe"
   OUT="$R/test-output/DWG-fix"
   "$R/tests/TeklaMcp.SmokeTest/bin/Release/net10.0/TeklaMcp.SmokeTest.exe" \
     "$R/src/TeklaMcp.Server/bin/Release/net10.0/TeklaMcp.Server.exe" \
     "export_drawings_dwg={\"output_dir\":\"$OUT\",\"kinds\":[\"ga\"],\"group_by_kind\":true,\"name_template\":\"{mark}\",\"limit\":1}"
   ```

   Beklenen: `written` içinde dosya. Köprü günlüğünde (`%LOCALAPPDATA%\TeklaMcp\logs`) "N drawn entities" satırı olmalı.
2. ~~Tekla arayüzüyle karşılaştırma~~ — **yapıldı (04.12, kör test):** Trimble "Engineering LOD350 Sample Project"
   (Tekla Warehouse, TS 2025 modeli) 4 GA çizimi; MCP ve "Export drawings" (`standard`) çıktılarının AutoCAD dökümleri
   (varlık sayıları, sınırlar, katmanlar, bütün yazılar) 4/4 aynı; dosya boyutu 3/4 byte byte aynı (17'de 32 byte fark,
   içerik aynı). Paketteki 2 DWG Tekla çizim çıktısı değil, modele altlık referansları (saha / temel yerleşimi, vinç) —
   karşılaştırmaya uygun değildi.
3. ~~Sunucuyu yayınla~~ — **yapıldı:** 1.0.1 `releases.0.1`'de, kayıt çevrildi. Yeni Claude Code oturumunda
   `tekla_status` ile 1.0.1'in çalıştığını doğrula.
4. `print_drawings_pdf` çıktısını da görsel denetle (benzer sessiz hata olmadığını doğrulamak için).
5. Tam paket DWG çıkışı: hedef klasör ve ad şablonu kullanıcıdan alınır. Önce `dry_run`, sonra 20'şer, `next_offset` ile
   (pilot 04.12'de geçti: `test-output\RA-pilot`). Başarısızların listesi (numaralandırma) kullanıcıya ayrıca verilir.
6. ~~Sürümü 1.0.1 yap~~ — yapıldı.
7. İsteğe bağlı: DWG işi süresince `AppDomain.FirstChanceException` ile `DrawingExport.*` kaynaklı istisnaları sayıp
   sonuçta uyarı olarak bildir (motorun yuttuğu başka hataları görünür kılmak için).
