# AVCI.NET canlı örneklem (30 gerçek işletme sitesi)

Ham veri ve çıktı yalnız yerelde (`avci-local/`, `.gitignore`'da). Bu dosyada işletme adı, adres ya da bağlantı yok, yalnız toplu sayılar var (KVKK).

Örneklem: AVCI'nın yerel işletme listesinden, sitesi olan ve 30 farklı Google Haritalar kategorisinden birer işletme (sabit tohumla, `tools/avci_live_sample.py`). Çalıştırma: `avci audit --offline --concurrency 4`, Chromium açık, 19 Aralık 2026.

## Sonuç (düzeltmelerden sonra)

| Ölçüt | Sonuç | Hedef |
|---|---|---|
| Denetlenen | 24 / 30 | — |
| Getirilemeyen | 6 (2 zaman aşımı, 1 HTTP 409, 1 HTTP 403, 1 robots.txt yasağı, 1 TLS hatası) | — |
| Kanıtlı eksik iddiası (bakım dışı) | 26 | — |
| Elle doğrulanan yanlış yokluk | **0 / 26** | 0 |
| Bilinmiyor oranı (denetlenen hücreler) | **%8,8** | ≤ %15 |
| Süre | ~100 sn (30 işletme, 4 eşzamanlı, alan başına 2 sn bekleme) | — |

Doğrulama, AVCI'dan bağımsız iki yolla yapıldı. Sayfa başı iddiaları (meta açıklama, yapısal veri, telif yılı, sayfa boyutu) ham HTML üzerinden ayrı bir Python betiğiyle denetlendi. Betiğe duyarlı iddialar (WhatsApp, sosyal medya, randevu, e-ticaret, analitik) ayrı bir Playwright oturumunda çizilmiş DOM ve ağ istekleri üzerinden denetlendi; gerektiğinde iletişim sayfasına da bakıldı.

## İlk çalıştırmada yakalanan hatalar

İlk çalıştırmada 33 iddianın 8'i savunulamazdı. Hepsinin kökü düzeltildi ve test oldu:

- **Başka alan adına yönlendirme:** satılmış ya da devredilmiş bir alan adı başka bir firmanın sitesine gidiyordu ve eksikler o siteden sayılmıştı (3 iddia). Artık son adres başka bir kayıtlı alan adındaysa denetim "tamamlanamadı" sayılıyor.
- **Platform ya da şube sayfası:** işletmenin "sitesi" bir mekân listesi ya da zincirin şube sayfasıydı, işletmenin kendi ana sayfası değildi (4 iddia). Artık alt sayfa adresinden yokluk iddia edilmiyor.
- **Bağlantısız WhatsApp:** üst bantta "WHATSAPP +90 5xx…" yazıyordu ama bağlantı yoktu (1 iddia). Artık metindeki WhatsApp numarası "var" sayılıyor. Sayfada WhatsApp geçip bağlantı bulunamazsa sonuç "bilinmiyor" oluyor; sosyal medya için de aynısı geçerli.

## Rust ölçümü

`dotnet run --project evals/Avci.Bench -c Release -- --perf [--heavy]` (`evals/avci-perf.md`) sonuçları:

- **Ayrıştırma:** tipik sayfada 0,25 ms, 273 KB'lık ağır sayfada 4,5 ms.
- **14 dedektör:** tipik sayfada 0,9 ms, ağır sayfada 9,2 ms.

Bir işletmenin toplam süresi ağ ve kibar bekleme yüzünden saniyeler sürüyor (robots.txt, ana sayfa, 3 iç sayfa, alan başına 2 sn, gerekirse çizim). İşlemci payı %1'in altında kaldığı için Rust'a taşımanın ölçülebilir faydası yok ve eklenmedi. Ağır sayfada ayrılan 7,8 MB bellek ileride azaltılabilecek tek kalem.
