# Kalınan yer ve sıradaki işler

Son güncelleme: 03.12.2026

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

- `DwgExportSettings.ExportAllLayerRulesXml`: Tekla standard kuralının aynısı; ayar dosyasında kural yoksa bu kullanılır
  (`UsesBuiltInLayerRules = true`). `Defaults()` artık `SnapshotToModelSpace = true` (Tekla standard ile aynı).
- Testler: ayar testleri güncellendi/eklendi; kararsız iki test düzeltildi (köprü bağlantısı 1 sn sınırına takılıyordu;
  ortam değişkeni değiştiren test sınıfları artık paralel koşmuyor). 283/283, art arda 4 koşuda geçti.

**Henüz yapılmayanlar:** köprü (`DwgEngine`) değişmedi; `dist` yeniden yayınlanmadı; gerçek Tekla'da köprüyle
yeniden denenmedi.

## Sıradaki işler

1. **`DwgEngine`'e bayrak:** yapıcıda (ya da `Export` başında)
   `DrawingExport.Dwg.Update.Core.DwgDatabaseUpdater.RunningInConsole = true;`
2. **Boş çıktıyı yakalayan denetim** (yeni `Services/DwgContent.cs`): yazılan DWG'yi Teigha ile açıp viewport dışındaki
   varlıkları say; 0 ise o çizimi `failed` say ("DWG boş üretildi"), dosyayı hedefe taşıma. Sayım hata verirse yalnız uyarı.
   Lab'de çalışan kod:

   ```csharp
   var ht = typeof(DwgFileUpdater).Assembly.GetType("DrawingExport.Dwg.Update.TeighaHelpers.TeighaHandler", true); // internal
   var host = (Teigha.TD.OdDbHostAppServices)ht.GetProperty("TeighaHost").GetValue(ht.GetProperty("Instance").GetValue(null));
   using (var t = new DrawingExport.Common.Update.TeighaHelpers.OdDatabaseMemTransact(host.readFile(path)))
   {
       var db = (Teigha.TD.OdDbDatabase)t.Database;
       var bt = (Teigha.TD.OdDbBlockTable)db.getBlockTableId().safeOpenObject();
       var it = bt.newIterator();
       for (it.start(); !it.done(); it.step())
       {
           var btr = (Teigha.TD.OdDbBlockTableRecord)it.getRecordId().safeOpenObject();
           var ei = btr.newIterator();
           for (ei.start(); !ei.done(); ei.step())
               if (ei.objectId().safeOpenObject().isA().name() != "AcDbViewport") count++;
       }
   }
   ```

   Lab sonucu: sağlam dosya 12 983, boş dosya 0.
   Çağrı yeri: `DwgExportService.ExportBatch`, `engine.Export(drawing, staged)` sonrası, `job.Commit` öncesi.
3. `settings.UsesBuiltInLayerRules` ise sonuca uyarı ekle ("ayar dosyasında katman kuralı yok, her şey 0 katmanına").
4. İsteğe bağlı: motorun yuttuğu istisnaları görünür kılmak için DWG işi süresince `AppDomain.FirstChanceException`
   ile `DrawingExport.*` kaynaklı istisnaları say, sonuçta uyarı olarak bildir.
5. Derle, testleri koş; Claude Code oturumlarını kapatıp `scripts\publish.ps1` ile `dist`'i yenile.
6. Gerçek Tekla'da GA + bir assembly çizimini köprüyle aktar; accoreconsole dökümüyle içerik denetle; Tekla arayüzünden
   ("Export drawings") alınmış aynı çizimle katman/ölçek/model–kağıt uzayı karşılaştırması yap.
7. `print_drawings_pdf` çıktısını da görsel denetle (benzer sessiz hata olmadığını doğrulamak için).
8. Tam paket DWG çıkışı: hedef klasör ve ad şablonu kullanıcıdan; önce `dry_run`, sonra 20'şer, `next_offset` ile.
9. README "Durum" bölümünü ve bu dosyayı güncelle; sürümü 1.0.1 yap.
