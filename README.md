# Tekla MCP

Tekla Structures 2026 için **MCP sunucusu**. Claude Code (ya da başka bir MCP istemcisi) açık Tekla oturumundan çizim
listesini okur, PDF basar, DWG'ye aktarır, model görünüşlerini ve bir aks aralığındaki parçaları sorgular, kullanıcının
onayladığı makroları çalıştırır. Ekran tıklaması (computer use) gerekmez.

Tasarım gereği **salt okunur**: hiçbir araç modeli kaydetmez, model nesnelerini değiştirmez, dosya silmez; çıktılar yalnız
verilen klasöre yazılır.

> **Durum:** v1.0.0'da `export_drawings_dwg` **boş DWG** üretiyordu (katmanlar ve viewport'lar var, çizim içeriği yok).
> Nedenleri bulundu ve düzeltildi (aşağıda *DWG dışa aktarma: araştırma* 5–8). Artık her dosya kaydedilmeden önce içerik
> açısından denetleniyor; boş çıkan dosya hedefe yazılmıyor. **Gerçek Tekla'da doğrulandı:** bir assembly çizimi
> (~13 000 varlık) ve GA (~464 000 varlık) dolu DWG olarak alındı. **Tekla arayüzüyle kör karşılaştırma:** Trimble'ın
> "Engineering LOD350 Sample Project" modelindeki 4 GA çizimi hem MCP ile hem Tekla'nın "Export drawings" diyaloğuyla
> (aynı `standard` ayarı) alındı; AutoCAD dökümleri (varlık sayıları, sınırlar, katmanlar, bütün yazılar) dördünde de
> birebir aynı, üçünde dosya boyutu da byte byte aynı. Toplu iş henüz denenmedi: [YAPILACAKLAR.md](YAPILACAKLAR.md).

## Ne yapar

| Araç | Ne yapar | Tekla'ya etkisi |
|---|---|---|
| `tekla_status` | Tekla çalışıyor mu, açık model, sürüm, açık çizim, makro/plot klasörleri, meşgul mü | Yok (okuma) |
| `list_drawings` | Çizim listesi: id, tür (ga/assembly/single/cast_unit/multi), mark, ad, başlıklar, pafta boyutu, tarihler, güncellik, plot dosya adı. Filtre + sayfalama | Yok (okuma) |
| `print_drawings_pdf` | Seçili çizimleri PDF basar (`DrawingHandler.PrintDrawing`) | Tekla çizimin "çıktı tarihi"ni işleyebilir |
| `export_drawings_dwg` | Seçili çizimleri 2D DWG'ye aktarır (Tekla'nın kendi DWG motoru) | Çizimi arka planda açar, **kaydetmeden** kapatır |
| `list_views` | Model görünüşleri: derinlik (up/down), work area | Yok (okuma) |
| `get_view_properties` | Bir görünüşün tüm özellikleri (koordinat sistemleri, filtre, görünürlük) | Yok (okuma) |
| `query_parts` | Kutu ya da aks aralığındaki (`"G/2-6"`) parçalar: profil, ad, malzeme, sınıf, faz, poz, boy, sınırlar | Yok (okuma) |
| `run_macro` | Kullanıcının **onayladığı** (SHA-256) makroyu çalıştırır | Makronun yaptığı kadar |

Çıktı araçlarının ortak parametreleri: `output_dir` (mutlak yol), çizim seçimi (`drawing_ids` | `use_tekla_selection` |
filtre | `all_drawings=true` — tam olarak biri), `name_template` (`{plot_file_name}` `{mark}` `{name}` `{title1..3}` `{kind}` `{id}`),
`group_by_kind` (paket klasörleri: `1-General Arrangement Drawings`, `2-Assembly Drawings`, `3-Single Drawings`, …),
`kind_folders`, `overwrite`, `skip_existing`, `dry_run`, `offset`/`limit` (sonuçtaki `next_offset` ile devam).

## Güvenlik kuralları ve nasıl uygulandıkları

| Kural | Uygulama |
|---|---|
| Model kaydedilmez | Köprüde `Save`/`CommitChanges` çağrısı yok. DWG motoru çizimi `CloseActiveDrawing()` ile kapatır = `CloseActiveDrawing(false)` (IL ile doğrulandı), yani kaydetmez. |
| Model nesneleri değişmez | `Modify/Insert/Delete`, numaralandırma, çizim güncelleme yok. Tekla'nın açamadığı çizimler (ör. numaralandırma güncel değil) "failed" olarak raporlanır; güncelleme yapılmaz. |
| Silme yok | Kullanıcı dosyası silinmez. Yalnız aracın kendi **boş** geçici klasörü (`output_dir\.tekla-mcp-staging-*`) iş bitince kaldırılır; dolu kalırsa uyarı verilir, dokunulmaz. |
| Yalnız `output_dir`'e yazılır | Mutlak yerel yol zorunlu; sürücü kökü, `C:\TeklaStructures`, `Program Files`, `Windows`, `ProgramData\Trimble` reddedilir; 8.3 kısa adlar, `:` (ADS), UNC (izin listesinde değilse) reddedilir; junction/symlink ve gerçek (fiziksel) yol `GetFinalPathNameByHandle` ile kontrol edilir; dosya adları temizlenir; her hedef yolun `output_dir` içinde olduğu doğrulanır. İsteğe bağlı izin kökleri: `TEKLA_MCP_OUTPUT_ROOTS`. |
| Üzerine yazma yalnız `overwrite=true` ile | Var olan hedef varsa çağrı **hiçbir şey yazmadan** çakışma listesini döner (`OUTPUT_CONFLICT`). `skip_existing=true` var olanları atlar (devam etmek için). Tekla önce boş geçici klasöre yazar, sonra dosya hedefe taşınır; Tekla hiçbir zaman var olan dosyayı görmez. |
| Makrolar | `run_macro` yalnız SHA-256'sı kullanıcının onay listesinde olan makroyu çalıştırır; onayı yalnız kullanıcı ekleyebilir. Doğrulanan baytlar özel bir kopyaya yazılır, Tekla bitirene kadar yazmaya/silmeye kapalı tutulur ve mutlak yolla çalıştırılır. Statik tarayıcı yalnız bilgi verir. |

Bilinen yan etkiler (Tekla'nın kendi davranışı, dosyaya yazılmaz):
- PDF basmak ve DWG motorunun çizimi açıp kapatması Tekla'da çizimi "değişmiş" gibi işaretleyebilir. Tekla kapanırken
  "değişiklikleri kaydet?" diye sorarsa **Hayır** demek model dosyasını değiştirmez. Eski sürüm modelde **Evet**, modeli
  2026'ya yükseltir (geri alınamaz).
- Sunucu günlükleri `%LOCALAPPDATA%\TeklaMcp\logs` altına yazılır (`TEKLA_MCP_LOG_DIR=off` kapatır). Onaylı makronun
  çalıştırılan kopyası `%LOCALAPPDATA%\TeklaMcp\macro-run\<sha256>\` altındadır.

## Mimari

```
Claude Code ──stdio/MCP──► TeklaMcp.Server.exe (.NET 10)
                                │ named pipe (yalnız aynı Windows kullanıcısı, tek bağlantı, istemci pid doğrulanır)
                                ▼  satır başına bir JSON
                          TeklaMcp.Bridge.exe (.NET Framework 4.8, x64) ──Tekla Open API──► TeklaStructures.exe
                                                                       └─ Tekla DWG motoru (DrawingExport.Dwg.Update + Teigha)
```

- `src/TeklaMcp.Core` (netstandard2.0): protokol, DTO'lar, filtreler, çıktı planlama/yol güvenliği, aks çözümleyici,
  makro onay listesi ve tarayıcı. Tekla'dan bağımsız; testlerin çoğu burada.
- `src/TeklaMcp.Bridge` (net48): Tekla API'sini kullanan tek süreç. Tekla dll'leri NuGet'ten değil **kurulu Tekla'dan**
  çalışma anında yüklenir (`TeklaAssemblyResolver`): Tekla 2026.0.4 NuGet paketi nuget.org'da olmayan
  `Trimble.Remoting 4.0.20`'ye bağlı ve kurulu dll'ler çalışan Tekla ile her zaman aynı sürümdür.
- `src/TeklaMcp.Server` (net10): resmi C# MCP SDK (`ModelContextProtocol` 2.4), araçlar, köprü yönetimi.

Neden iki süreç? Tekla Open API dış uygulamalarda .NET Framework 4.8 ister; MCP SDK en iyi modern .NET'te çalışır.
Ayrık süreç sayesinde Tekla takılırsa sunucu yanıt vermeye devam eder, köprü yeniden başlatılabilir (Tekla'ya dokunmadan).
Protokol stdout yerine named pipe'tan geçer çünkü Tekla'nın DWG motoru (Teigha) ilerlemeyi doğrudan stdout'a basar.

Zaman aşımı "hareketsizlik" temellidir: her ilerleme mesajı sayacı sıfırlar (PDF 5 dk; DWG 60 dk, Tekla motorunun kendi
ilerlemesi de iletilir). Aşılırsa köprüden iptal istenir; köprü çizimler arasında durur ve bitenleri döner (`stopped=true`).
Cevap gelmezse köprü öldürülür (genel 3 dk, DWG'de 30 dk sonra). Köprüyü öldürmek Tekla'yı durdurmaz: DWG motorunun arka
planda açtığı çizim açık kalabilir (`tekla_status` → `open_drawing`). Köprü bir Windows iş nesnesine bağlıdır; sunucu
kapanınca köprü de kapanır. Aynı anda tek işlem çalışır; ikinci çağrı `BUSY` alır.

## DWG dışa aktarma: araştırma

1. Tekla Open API'de DWG dışa aktarma metodu **yok** (yansıma ile tarandı).
2. `Operation.RunMacro` ile makro denendi: makro Tekla sürecinde **ayrı bir AppDomain**'de çalışıyor; "Export drawings"
   diyaloğu Document Manager'da **seçili** çizimleri aktarıyor ve seçim dışarıdan ayarlanamıyor
   (`DocumentManagerController.SetSelectedDrawings` uzaktan çağrılınca WPF iş parçacığı hatası veriyor).
3. Diyaloğun arkasındaki motor: `DrawingExport.Dwg.Update.FileIO.DwgFileUpdater.ExportDwgToFile(drawing, …)` (Tekla bin,
   .NET 4.8, public static). Köprü bu motoru çizim çizim **doğrudan** çağırır; katman kuralları `*.dwgsetting`
   dosyasından (`settings`, varsayılan `standard`) okunur.
4. Motor her çizimi arka planda açıp kaydetmeden kapatır. Bu yüzden Tekla'da açık çizim varken çalışmaz (`DRAWING_OPEN`);
   her çizimden önce yeniden bakar, açık bir çizim görürse durur. Araç hiçbir çizimi kendisi kapatmaz.
5. **Boş DWG sorunu (v1.0.0):** motor çizgileri Tekla'dan gRPC ile alıyor (sunum modeli; sağlam geliyor), sonra her parçayı
   `DwgDatabaseUpdater.CheckObject` ile bloğa çeviriyor. Bu adım `RunningInConsole` bayrağı false iken WPF
   `Application.Current.Dispatcher` kullanıyor; Tekla dışındaki bir süreçte bu null olduğundan **her parça** sessizce
   yutulan bir `NullReferenceException` ile düşüyor. Çözüm: `DwgDatabaseUpdater.RunningInConsole = true` (Tekla'nın konsol
   kullanımı için koyduğu public alan) **ve** en az bir `IncludeInExport=true` katman kuralı (kural yoksa motor her şeyi
   atlar). Lab'de bir assembly çiziminde içerik 0 → ~13 000 varlık (10 000 çizgi, 665 yazı, tarama, blok referansları).
6. **Assert kutusu:** motor `catch` bloklarında `Trace.Assert(false, ileti)` çağırır; Tekla dışındaki bir süreçte bu ekranda
   modal bir kutu açıp işi kilitler. Köprü başlarken tüm trace dinleyicilerini kendi dinleyicisiyle (`TeklaTrace`) değiştirir:
   kutu açılmaz, ileti günlüğe yazılır ve sonuçta uyarı olarak bildirilir.
7. **Sunum sunucusu portu:** motor çizgileri Tekla'daki gRPC "drawing presentation" sunucusundan alır; portu
   `HKCU\Software\Trimble\Tekla Structures\<sürüm>\Drawings\PresentationPlugin\<SESSIONNAME|Default>\GrpcServerPort`
   değerinden okur. Tekla bu değeri her zaman yazmıyor (sunucu çalışırken değer yok → boş DWG). Köprü önce bağlantıyı
   dener; olmazsa yalnız çalışan Tekla sürecinin dinlediği portlarda `Ping` atar, cevap vereni bu iş için yazar ve iş
   bitince eski değeri geri koyar (bu arada Tekla değiştirdiyse dokunmaz).
8. **Boş çıktı denetimi:** motor nesne başına hataları yuttuğu için "dosya yazıldı" içeriğin yazıldığı anlamına gelmez.
   Köprü her DWG'yi Tekla'nın Teigha host'u ile geri okur ve viewport dışındaki varlıkları sayar. Sayı katman
   şablonunun kendi sayısından fazla değilse çizim `failed` olur ve dosya hedef klasöre taşınmaz.

## Teknolojiler

- C# — .NET 10 (sunucu), .NET Framework 4.8 x64 (köprü), netstandard2.0 (çekirdek)
- MCP C# SDK (`ModelContextProtocol` 2.4), System.Text.Json
- Tekla Open API 2026 (kurulu Tekla'dan), Tekla DrawingExport + ODA Teigha (DWG)
- xUnit, coverlet

## Kurulum

Gereken: Windows, Tekla Structures 2026 (`C:\TeklaStructures\2026.0`), .NET 10 SDK, .NET Framework 4.8 Developer Pack.

```powershell
cd <depo klasörü>
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1
```

`dist\TeklaMcp.Server.exe` ve `dist\bridge\TeklaMcp.Bridge.exe` oluşur. Claude Code açıkken sunucu dosyaları kilitli
olabilir; yayından önce Claude Code oturumlarını kapatın.

**Güncelleme (Claude Code açıkken):** Claude Code her açılışta sunucuyu kayıtlı yoldan yeniden başlattığı için kapatıp
açmak kilidi çözmez. Yeni sürümü sürümlü bir klasöre yayınlayıp kaydı oraya çevirin; bir sonraki oturum yeni sürümü
kullanır, eski klasör serbest kalır:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\publish.ps1 -Output "<depo klasörü>\releases\1.0.1"
& "<depo klasörü>\releases\1.0.1\TeklaMcp.Server.exe" --selftest
& "<depo klasörü>\releases\1.0.1\TeklaMcp.Server.exe" --register-claude
```

Claude Code'a kaydetme (kullanıcı kapsamı, ad `tekla`):

```powershell
& "<depo klasörü>\dist\TeklaMcp.Server.exe" --register-claude
```

Bu, `%USERPROFILE%\.claude.json` içindeki `mcpServers.tekla` girdisini ekler (öncesinde `.claude.json.bak-tekla-mcp`
yedeği alınır). `claude` CLI varsa eşdeğeri: `claude mcp add --scope user tekla -- "<dist>\TeklaMcp.Server.exe"`.
Kaldırmak için `--unregister-claude`. Yeni bir Claude Code oturumunda araçlar `mcp__tekla__*` adıyla gelir.

Tanılama (MCP istemcisi olmadan; köprüyü başlatır, ping + salt okunur durum):

```powershell
& "<depo klasörü>\dist\TeklaMcp.Server.exe" --selftest
```

Bir Claude Code agent'ı bu araçları kullanacaksa `tools:` satırına `mcp__tekla__tekla_status, mcp__tekla__list_drawings,
mcp__tekla__print_drawings_pdf, mcp__tekla__export_drawings_dwg, mcp__tekla__list_views, mcp__tekla__get_view_properties,
mcp__tekla__query_parts, mcp__tekla__run_macro` eklenir.

## Kullanım örnekleri

Paket düzeninde DWG (önce kuru çalıştırma, sonra 20'şer):

```
export_drawings_dwg  output_dir="C:\...\DWG"  all_drawings=true  group_by_kind=true  name_template="{mark}"  dry_run=true
export_drawings_dwg  output_dir="C:\...\DWG"  all_drawings=true  group_by_kind=true  name_template="{mark}"  limit=20  offset=0
… offset=next_offset ile next_offset boş olana kadar; yarıda kalırsa skip_existing=true ile devam
```

Aks aralığında ne çelik var:

```
query_parts  grid="G/2-6"  line_depth_mm=1500  include_geometry=false
```

Makro onayı: `run_macro` onaysız makroda `MACRO_NOT_APPROVED` döner; ayrıntıda `add_line` vardır. Kullanıcı bu satırı
`%LOCALAPPDATA%\TeklaMcp\macro-allowlist.txt` dosyasına (ya da `TEKLA_MCP_MACRO_ALLOWLIST`) kendisi ekler. Makro
değişirse özeti değişir ve yeniden onay gerekir.

## Ortam değişkenleri

| Değişken | Anlamı |
|---|---|
| `TEKLA_MCP_BRIDGE` | Köprü exe yolu (varsayılan `dist\bridge\TeklaMcp.Bridge.exe`) |
| `TEKLA_BIN` | Tekla bin klasörü (varsayılan: çalışan Tekla'nın klasörü, yoksa `C:\TeklaStructures\2026.0\bin`) |
| `TEKLA_MCP_OUTPUT_ROOTS` | `;` ile ayrılmış izinli çıktı kökleri. Tanımlıysa `output_dir` bunlardan birinin içinde olmalı; UNC yalnız burada listelenirse |
| `TEKLA_MCP_MACRO_ALLOWLIST` | Makro onay listesi dosyası |
| `TEKLA_MCP_PLOT_NAME_CODEPAGE` | Plot dosya adındaki kodlama onarımı (varsayılan 1250, `0` kapatır). Tekla Lehçe adları bozuk getirir: `Zespó³` → `Zespół`. Yalnız `³ ¹ ¥ £ ¿ ¯ œ Ÿ Œ` gibi işaret karakterleri varsa uygulanır (`Español` değişmez) |
| `TEKLA_MCP_LOG_DIR` | Günlük klasörü, `off` kapatır |

## Hata kodları

`TEKLA_NOT_RUNNING`, `TEKLA_NOT_CONNECTED`, `TEKLA_BUSY` (Tekla yanıt vermiyor/diyalog açık), `BUSY` (başka işlem sürüyor),
`DRAWING_OPEN`, `INVALID_ARGUMENT`, `NOT_FOUND`, `OUTPUT_CONFLICT`, `MACRO_NOT_APPROVED`, `TIMEOUT`, `CANCELLED`,
`BRIDGE_FAILED`, `TEKLA_API_FAILED`, `PROTOCOL_ERROR`, `INTERNAL`. Hata sonucu: `{"error":{"code","message","details","hint"}}`.

## Testler

```powershell
dotnet test TeklaMcp.slnx -c Release
```

283 test: çekirdek mantık (filtre, joker, yol güvenliği, adlandırma, planlama, aks çözümleme, kodlama onarımı, DWG ayarları,
makro onayı/tarayıcı, protokol + iptal), sunucu (köprü istemcisi: zaman aşımı, iptal, BUSY, yeniden başlatma; gerçek
named pipe üzerinden sahte köprü süreci; resmi MCP istemcisiyle uçtan uca araç çağrıları). Satır kapsamı: Core %88,9,
Server %79,3. Tekla API'sine dokunan köprü servisleri birim testle değil gerçek Tekla'da denendi.

Gerçek Tekla duman testi (Tekla açık, model açıkken; yalnız okuma):

```bash
tests/TeklaMcp.SmokeTest/bin/Release/net10.0/TeklaMcp.SmokeTest.exe "<dist>/TeklaMcp.Server.exe" 'query_parts={"grid":"1-2/A-B","limit":3}'
```

Gerçek bir çelik detay modelinde (Tekla 2026 SP6, ~1000 çizim) denenenler: `tekla_status`; `list_drawings` (GA, assembly,
single; plot adı onarımı); `list_views`; `query_parts` (aks aralığında 137 parça); `run_macro` onaysız makroyu reddetti;
eşzamanlı çağrı `BUSY` aldı; ~1000 çizimlik DWG kuru çalıştırması paket klasörlerine planlandı; GA ve bir assembly çizimi
DWG dosyası olarak yazıldı (`AC1024`) — ancak içerik boş çıktı (yukarıdaki *Durum*).

## Bağımsız denetim

Kod iki turda bağımsız denetlendi: Codex CLI (salt okunur) ×2 ve Claude `ecc:csharp-reviewer`, `ecc:security-reviewer`,
`ecc:code-reviewer`. Bulunan başlıca sorunlar ve çözümleri: kara liste tabanlı makro taraması → SHA-256 onay listesi;
toplu işte zaman aşımının köprüyü öldürmesi → hareketsizlik zaman aşımı + işbirlikçi iptal; junction/symlink ile klasör
dışına yazma → fiziksel yol kontrolü (oluşturmadan önce ve taşımadan önce); DWG hatasında kullanıcının çizimini
kapatabilme → araç çizim kapatmaz, durur; bayat önbellek → çıktı işleri her çağrıda tazeler; kuyruktaki isteğin iptalinin
kaybolması; yarım gönderimde bağlantının yeniden kullanılması; `stopped` sonrası yanlış `next_offset`; joker karakterde
regex geri izleme; DTD'li XML; plot adı kodlaması. Kalan kabul edilmiş riskler: aynı kullanıcı haklarıyla çalışan kötü
niyetli bir yerel sürecin iş sırasında klasörleri değiştirmesi (TOCTOU) tam olarak engellenemez; `run_macro` onaylı bir
makronun ne yaptığını denetleyemez (onay kullanıcının sorumluluğundadır).

## Bilinen sınırlamalar

- **Numaralandırma güncel değilse** Tekla assembly/single çizimleri açmayı reddeder; DWG bu çizimlerde "failed" olur.
  Numaralandırma modeli değiştirir; karar kullanıcınındır, araç yapmaz.
- Tüm çizim listesini okumak ~20-30 sn sürer (Tekla API'si çizim başına bir uzak çağrı). Liste 2 dk önbelleklenir;
  çıktı araçları her çağrıda tazeler.
- Tekla'nın plot dosya adları ortam şablonundan gelir (ör. `Zespół B1-`); paket adlandırması için `name_template` kullanın.
- `query_parts` bölge başına en çok 20 000 parça; aks gridi döndürülmüşse arama kutusu genişler (uyarı verilir).
- Aynı anda iki Tekla açıksa araçlar çalışmaz (Open API hangisine bağlanacağını seçemez).
- Bir Tekla oturumunda DWG motoru "Creating marks..." aşamasında takıldı; Tekla kaydedilmeden kapatılıp açılınca düzeldi.

## Sorun giderme

- `--selftest` çalıştırın; köprü başlamıyorsa günlüğe bakın: `%LOCALAPPDATA%\TeklaMcp\logs\tekla-mcp-YYYYMMDD.log`.
- Köprüyü elle denemek: `dist\bridge\TeklaMcp.Bridge.exe --stdio` ve stdin'e `{"id":1,"method":"status"}` yazın
  (yalnız deneme için; DWG motoru stdout'a yazdığından gerçek kullanımda pipe kullanılır).
- `.ps1` dosyalarını Türkçe yol içerebileceği için UTF-8 **BOM** ile kaydedin.

## Proje yapısı

```
src/TeklaMcp.Core           protokol, DTO, filtre, çıktı/yol güvenliği, aks, makro onayı
src/TeklaMcp.Bridge         Tekla API servisleri (Services/), DWG motoru sarmalayıcısı, Win32 yardımcıları
src/TeklaMcp.Server         MCP araçları (Tools/), köprü istemcisi (Bridge/), --register-claude, --selftest
tests/TeklaMcp.Tests        birim + entegrasyon testleri
tests/TeklaMcp.FakeBridge   testlerde köprü yerine geçen süreç
tests/TeklaMcp.SmokeTest    gerçek Tekla'ya karşı duman testi
scripts/publish.ps1         dist\ yayını
YAPILACAKLAR.md             kalınan yer ve sıradaki işler
```

## Veri

Depo **gerçek proje verisi içermez**: testler yapay çizim kayıtları, sahte köprü süreci ve geçici klasörler kullanır.
Tekla dll'leri depoda yoktur (kurulu Tekla'dan yüklenir); `dist/`, `test-output/`, DWG/PDF çıktıları ve günlükler
`.gitignore` ile dışarıda tutulur.
