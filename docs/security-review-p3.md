# AVCI güvenlik incelemesi

Kapsam: `src/Avci.Core`, `Avci.Fetch`, `Avci.Audit`, `Avci.Render`, `Avci.Agent`, `Avci.Cli` (Aralık 2026).

## 1. Dağıtım ve aktörler

AVCI, kullanıcının kendi makinesinde çalışan bir komut satırı aracıdır; dinlediği bir port yoktur. Operatör güvenilirdir. **Saldırgan, taranan sitenin sahibidir:** HTML'i, betikleri, yönlendirmeleri, robots.txt'yi ve yanıt hızını o belirler. İşletme listesi de üçüncü taraf verisidir.

En kötü iki sonuç: aracın kullanıcının ağında başka yerlere istek atması (SSRF) ve sitede **olan** bir özelliğin "yok" diye müşteriye yazılması. İkincisi klasik bir açık değil ama bu ürünün itibarını doğrudan vurur; bu yüzden aynı ciddiyetle ele alındı.

## 2. Güven sınırları

| ID | Sınır | Geçen | Ana risk |
|---|---|---|---|
| TB1 | Site → getirici | Adres, yönlendirme, başlık, gövde | Özel ağa istek, sıkıştırma bombası, takılı kalma |
| TB2 | Site → Chromium | JavaScript | Ağa kaçış, kaynak tüketimi, kilitlenme |
| TB3 | Site → dedektörler | HTML, JSON-LD | Süre tüketimi, yanlış bulgu |
| TB4 | Bulgu → model → taslak | Etiketler, işletme adı | Talimat enjeksiyonu, kanıtsız iddia |
| TB5 | Sonuç → `kuyruk.md`, konsol | Site metni | Biçim ve terminal enjeksiyonu |

## 3. Tasarımla kapatılanlar

- **SSRF:** her bağlantı, çözülen her IP adresi denetlendikten sonra o adrese açılır; yönlendirmeler tek tek yeniden denetlenir. Özel, yerel, bağlantı-yerel ve bulut meta verisi adresleri reddedilir. DNS rebinding penceresi yoktur.
- **Tarayıcı ağa çıkmaz:** Chromium'un her isteği yakalanıp aynı getiriciyle cevaplanır; POST, WebSocket, service worker, indirme ve açılır pencere kapalıdır.
- **Site metni modele gitmez:** prompt'ta yalnız bizim yazdığımız etiketler ve süzgeçten geçmiş işletme adı vardır.
- **Gönderim kodu yoktur:** taslaklar insan kuyruğuna yazılır; bunu bir test kaynak kodunda ve bağımlılıklarda denetler.

## 4. Bağımsız inceleme (22 Aralık 2026)

Kodu görmemiş ayrı bir model oturumu (Opus, salt okuma) SSRF ve sır tarafını sağlam buldu. Çıkardığı 3 yüksek, 2 orta, 4 düşük güvenlik bulgusu ve 10 işlev hatasının tamamı düzeltildi; testler `tests/Avci.Tests/HardeningTests.cs` içinde.

| ID | Önem | Bulgu | Düzeltme |
|---|---|---|---|
| H-01 | YÜKSEK | Bozuk gzip gövdesi ya da yarım kesilen yanıt yakalanmayan istisna doğurup bütün partiyi düşürüyordu; yeniden başlatınca aynı yerde yine düşüyordu | Hata o işletmeye yazılır, parti sürer |
| H-02 | YÜKSEK | Sonsuz döngüye giren sayfa Chromium adımını süresiz bekletiyordu | Her tarayıcı adımı süreye bağlı, aşılırsa bağlam kapatılır |
| H-03 | YÜKSEK | İç içe 150 bin öğe karesel süre ve yığın taşması riski doğuruyordu | Özyinelemesiz, sınırlı metin okuma; aşırı derin sayfa "bilinmiyor" sayılır |
| M-01 | ORTA | Uzun öznitelik yığını desenleri zaman aşımına uğratıyordu | Sınırlı desenler; zaman aşımı "bilinmiyor" olur |
| M-02 | ORTA | Model, konu listesinde olmayan sözcüklerle kanıtsız "yok" yazabiliyordu | Olumsuz cümle yalnız kanıtlı bir bulguya bağlıysa geçer |
| L-01 – L-04 | DÜŞÜK | Sektör alanından enjeksiyon, yazıyla gizlenmiş adres, Markdown kaçışı, konsol kontrol karakterleri | Hepsi düzeltildi |
| F-01 – F-10 | YÜKSEK–DÜŞÜK (işlev) | Yanlış "yok" üreten durumlar: iletişim sayfasının hiç okunmaması ya da okunamadığının yazılmaması, gecikmeli yüklenen betikler, tanınmayan işletme türleri, yarım kalan betik indirmesi | Hepsi düzeltildi; okunamayan sayfa varsa sonuç "yok" değil "bilinmiyor" |

## 5. Doğrulama

- Bench (48 yapay site, Chromium ile): yanlış "yok" 0, doğruluk %100 (672/672), gerçek yokları yakalama %100 (201/201). CI her gönderimde yeniden ölçer; yanlış "yok" 0 değilse kırmızı olur.
- Canlı örneklem (30 gerçek site, düzeltmelerden önce): 26 iddianın hepsi elle doğrulandı. Ayrıntı: `evals/avci-live-sample.md`.

## 6. KVKK ve İYS

- Çıktılar yalnız yerel klasöre yazılır ve `.gitignore` ile depodan dışlanır; depoda gerçek işletme verisi yoktur.
- Ret listesindeki işletmeye taslak yazılmaz. Her taslağın yanında İYS notu vardır: ticari ileti göndermeden önce kayıt ve ret kontrolü kullanıcınındır.

## 7. Kalan risk

- Chromium'un kendisindeki bir açık tarayıcı sürecini ele geçirebilir. Azaltma: Playwright güncel tutulur, tarayıcı ağa çıkamaz.
- Canlı örneklem 30 site; sektöre göre farklı kurulumlarda yeni biçimler çıkabilir. Bu yüzden emin olunamayan her şey "bilinmiyor" yazılır ve gönderim kararı insandadır.
