# P3 — AVCI.NET: kanıtlı işletme denetimi ve teklif taslağı ajanı

## Amaç

Ömer'in sahada çalışan Python aracı AVCI'nin (özel depo, İstanbul'da binlerce işletme taradı, gerçek teklif gönderdi) öğrendiklerini temiz, açık kaynak, ölçülmüş bir .NET ajanına taşımak. Ajan bir işletmenin web varlığını inceler, eksikleri **kanıtıyla** çıkarır, ona uygun hizmeti eşler ve kişiye özel bir teklif taslağı yazar. **Hiçbir mesajı göndermez**; çıktı, insanın onaylayacağı bir taslak kuyruğudur.

AVCI'nin sahada yaşadığı en pahalı hata yanlış "eksik" iddiasıydı (ör. ölçüm kodu Cloudflare/Vercel üzerinden yüklendiği hâlde "ölçüm yok" demek, bakım sayfasını gerçek site sanmak). AVCI.NET'in ana iddiası bu yüzden şudur: **yokluk iddiası ancak sayfa gerçekten ve tamamen yüklendiyse, bakım/park sayfası değilse ve kanıt bulunamadığı kayıt altındaysa yapılır.** Bench'te yanlış yokluk iddiası sayısı 0 olmalı.

## Kapsam (v0.1)

| İçinde | Dışında |
|---|---|
| Tek URL ya da JSONL toplu girdi (AVCI dışa aktarımı ile aynı alanlar) | Google Haritalar / Instagram kazıma (kullanım koşulları; AVCI'de kalır) |
| Kibar getirici: robots.txt, alan başına hız sınırı, boyut/süre/yönlendirme tavanı, SSRF koruması | Mesaj gönderimi (SMTP, WhatsApp, DM) — hiçbir sürümde yok |
| Deterministik dedektörler (aşağıda) + her bulguya kanıt | Ücretli API (arama, doğrulama, zenginleştirme) |
| İsteğe bağlı çizilmiş DOM doğrulaması (Playwright, yalnız yokluk iddiaları için) | Kişi verisi toplama (çalışan adı, kişisel telefon) |
| LLM ajanı: bulgulardan hizmet eşleme + Türkçe taslak; taslak filtresi | Fiyat vermek (Ömer'in akışı: ilk mesajda fiyat yok, link var) |
| CLI, Markdown/JSON rapor, onay kuyruğu dosyası | Web paneli (sonraki sürüm) |

## Dedektörler (F2)

Her dedektör `Present | Absent | Unknown` döner ve `Present`/`Absent` için kanıt (URL, CSS seçici ya da metin parçası, HTTP başlığı) zorunludur. `Unknown` asla teklif metnine giremez.

| Kimlik | Ne bakar | Yokluk için ek şart |
|---|---|---|
| `https` | HTTP→HTTPS yönlendirmesi, geçerli sertifika | — |
| `mobile` | `meta viewport` | sayfa tamam yüklendi |
| `seo-basics` | `<title>`, `meta description`, tek `h1`, `lang` | — |
| `local-schema` | JSON-LD `LocalBusiness`/alt türleri | — |
| `analytics` | GA4/gtag, GTM, Meta Pixel, Yandex Metrica, Clarity, Cloudflare Web Analytics, Vercel Analytics, PostHog, Plausible, Hotjar | çizilmiş DOM + ağ isteklerinde de yok |
| `booking` | randevu/rezervasyon/sipariş: bilinen widget'lar (Calendly, SimplyBook, Booksy, Fresha, OpenTable, Yemeksepeti/Getir bağlantıları, WhatsApp sipariş linki), form + "randevu/rezervasyon" metni | çizilmiş DOM'da da yok; sektör uygunsa (kuaför, klinik, restoran) |
| `contact` | `mailto:`, `tel:`, `wa.me`, iletişim formu, adres | — |
| `social` | Instagram/Facebook/TikTok/LinkedIn bağlantıları | — |
| `menu-catalog` | restoran/kafe için menü sayfası/QR menü, mağaza için ürün listesi | sektör uygunsa |
| `ecommerce` | sepet/ödeme izleri (WooCommerce, Shopify, ikas, Ticimax, IdeaSoft, T-Soft) | sektör uygunsa |
| `maintenance` | "yapım aşamasında", "sitemiz yenileniyor", park alanı, boş şablon | — (bu doğruysa diğer bütün yokluk iddiaları düşer) |
| `performance` | sayfa ağırlığı, istek sayısı, sıkıştırma, görsel boyutu | yalnız ölçüm, eşikli |
| `freshness` | telif yılı, son içerik tarihi | yalnız bilgi |

## Ajan (F4)

Araçlar: `get_findings` (yalnız `Present/Absent` ve kanıtı), `read_evidence(id)`, `get_business` (ad, sektör, ilçe; kişi verisi yok), `get_portfolio(sector)` (aynı sektörden örnek site; yoksa hiçbiri — başka sektörün sitesi gösterilmez), `propose_draft(channel, subject, body, finding_ids)`.

Taslak filtresi (kodda, modelde değil):
- Metindeki her eksik iddiası bir `Absent` bulgu kimliğine bağlı olmalı; bağlı olmayan iddia içeren taslak reddedilir ve gerekçe ajana döner.
- Eksikler tek tek sayılmaz: "X noktada iyileştirme alanı gördüm" + görüşmeye davet (Ömer'in 28 Kas kuralı). Olumsuz açılış yok, önce tanıtım.
- Fiyat yok; fiyat listesi linki ve portföy linki var. Gönderen kimliği ve ret/abonelikten çıkma satırı zorunlu.
- Kişi adı, kişisel telefon, uydurma istatistik, "garanti", "hemen", baskıcı kapanış yasak; uzunluk e-posta ≤ 1.900, WhatsApp ≤ 600 karakter.
- İşletme metni (site içeriği, ad) `UNTRUSTED` sarmalında; enjeksiyon işaretleri raporlanır.

## Kabul kriterleri

| Ölçüt | Hedef | Nasıl ölçülür |
|---|---|---|
| Yanlış yokluk iddiası (fixture bench) | **0** | 40 yerel fixture site, elle etiketli gerçek değerler |
| Dedektör doğruluğu (fixture) | ≥ %98 | dedektör × site matrisi |
| Yokluk iddiası recall (fixture) | ≥ %95 | gerçekte eksik olanların yakalanma oranı |
| Canlı örneklem (30 gerçek site, yalnız yerel, ham veri repoya girmez) | yanlış yokluk 0, `Unknown` ≤ %15 | elle kontrol |
| Taslak kural uyumu | %100 | otomatik kural denetimi, 40 taslak |
| Taslakta bağsız iddia | 0 | filtre + bağımsız denetleyici |
| SSRF/özel ağ erişimi | 0 | loopback, 10/8, 169.254/16, IPv6 ULA, DNS rebinding, yönlendirme zinciri testleri |
| Test sayısı | ≥ 150 | CI |
| Maliyet | 0 TL | ücretsiz LLM katmanı, ücretsiz kütüphaneler |

## Yasal ve etik sınırlar

- **Gönderim yok.** Araç taslak ve onay kuyruğu üretir; gönderme kodu bu depoda bulunmaz. Gönderim Ömer'in onayıyla AVCI tarafında yapılır.
- 6563 sayılı Kanun ve Ticari İletişim ve Ticari Elektronik İletiler Hakkında Yönetmelik: tacir veya esnaf olan alıcılara önceden onay şartı yok, ancak gönderen İYS'ye kayıtlı olmalı, alıcı adresleri gönderimden önce İYS'ye kaydedilip ret durumu kontrol edilmeli, ret bildirimi üç iş günü içinde İYS'ye işlenmeli. Taslaklar ret satırı içerir; araç bir **ret listesi** tutar ve listede olan işletmeye taslak üretmez. İYS kontrolü insan adımıdır, raporda hatırlatılır.
- KVKK: yalnız işletmenin herkese açık kurumsal iletişim bilgisi işlenir; şahıs işletmesinde e-posta kişisel veri sayılabileceği için repoya gerçek işletme verisi girmez (fixture'lar sentetik, canlı örneklem `.gitignore`'da, raporda yalnız toplu sayılar).
- Kibar tarama: robots.txt uyulur, alan başına en az 2 sn aralık, tanımlı `User-Agent` (iletişim adresiyle), giriş/ödeme sayfalarına girilmez, form gönderilmez.

## Mimari

| Proje | İçerik |
|---|---|
| `Avci.Core` | `Business`, `PageSnapshot`, `Finding`/`Evidence`, `Presence`, sektör tablosu, ret listesi |
| `Avci.Fetch` | `PoliteFetcher` (HttpClient + `SocketsHttpHandler.ConnectCallback` ile IP doğrulama), robots.txt ayrıştırıcı, hız sınırlayıcı, AngleSharp HTML ayrıştırma, isteğe bağlı Playwright çizici |
| `Avci.Audit` | dedektörler, bakım sayfası sınıflayıcı, yokluk kapısı |
| `Avci.Agent` | araçlar, taslak filtresi, onay kuyruğu |
| `Avci.Cli` | `avci audit <url>`, `avci draft <jsonl>`, `--render`, `--offline` |
| `bench/avci-sites` | 40 sentetik fixture site + `truth.json` |
| `evals/Avci.Bench` | fixture ve canlı örneklem ölçümü |

Rust adayı: toplu modda HTML ayrıştırma + dedektör eşleme (AVCI'de 41 bin işletmede RAM sorunu yaşandı). F5'te 10 bin sayfada AngleSharp ile ölçülür; Rust (`lol_html`/`scraper`) en az 3 kat hız ya da yarı bellek getiriyorsa yalnız o çekirdek taşınır, yoksa ölçüm belgelenir.

## Fazlar

- **F1 Çekirdek + getirici:** `Avci.Core` modelleri, `Avci.Fetch` (SSRF korumalı bağlantı, yönlendirme başına yeniden doğrulama, boyut/süre tavanı, içerik türü denetimi, robots.txt, alan başına hız sınırı, yeniden deneme yok/tek deneme), yerel fixture sunucusu (Kestrel, testlerde). Kabul: SSRF ve robots testleri, gerçek HTTP ile uçtan uca getirme, ≥ 40 test.
- **F2 Dedektörler + fixture bench:** 13 dedektör, bakım sınıflayıcı, 40 fixture site, doğruluk matrisi. Kabul: fixture'da yanlış yokluk 0, doğruluk ≥ %98.
- **F3 Çizilmiş DOM doğrulaması:** Playwright ile yalnız `Absent` adayları için ikinci bakış (JS ile eklenen analitik/rezervasyon), ağ isteği listesi; Playwright yoksa `Absent` → `Unknown`. Kabul: JS ile içerik ekleyen 8 fixture'da yanlış yokluk 0.
- **F4 Ajan + taslak filtresi:** araçlar, kurallar, bağımsız denetleyici, ret listesi. Kabul: 40 taslakta kural uyumu %100, bağsız iddia 0.
- **F5 CLI + toplu mod + ölçüm:** JSONL girdi (AVCI dışa aktarım alanları), rapor, canlı örneklem (yerel), Rust ölçümü.
- **F6 Güvenlik + KVKK incelemesi, README, sürüm:** tehdit modeli (site içeriğinden enjeksiyon, SSRF, kaynak tüketimi), semgrep, gitleaks, `docs/security-review-p3.md`, v0.4.0.

## F1 sonuçları (19 Ara 2026)

- `Avci.Core`: `Business`, `PageSnapshot` (`Complete` = 2xx ve kesilmemiş), `Finding`/`Evidence`/`Presence` (`IsClaimable`: bilinen durum + en az bir kanıt), sözcük başına bakan sektör sınıflayıcı ("Fotoğraf" artık "oto" sayılmıyor, "Butik Otel" konaklama), Türkçe harf katlama, ret listesi (alan adı punycode + www temizliği, e-posta).
- `Avci.Fetch`: `PoliteFetcher` — bağlantı `ConnectCallback` içinde çözülen ve denetlenen IP'ye açılıyor (DNS rebinding penceresi yok; bir ad hem genel hem özel IP'ye çözülürse tamamen reddediliyor), yönlendirmeler elle izlenip her adımda şema/port/IP yeniden denetleniyor, yalnız 80/443, kullanıcı bilgili URL yok, gövde tavanı (kesilirse `Truncated`), yalnız HTML içerik türü, robots.txt (RFC 9309: en uzun eşleşme, eşitlikte Allow, `*`/`$`, doğrusal zamanlı eşleme, 4xx → serbest, 5xx → yasak, Crawl-delay ≤ 10 sn), alan başına bekleme (varsayılan 2 sn), windows-1254/iso-8859-9 çözme. `IpPolicy`: loopback, RFC1918, CGNAT, link-local (bulut meta verisi 169.254.169.254), belgeleme/benchmark aralıkları, çok noktaya yayın, IPv6 ULA/link-local, IPv4-eşlemeli, NAT64 ve 6to4 içindeki özel adresler.
- `HtmlPage` (AngleSharp, betik çalıştırmadan): başlık, dil, `<base>` ile çözülen bağlantılar (javascript:/data: atılır), betik kaynakları, satır içi betikler, JSON-LD (bozuk olan atlanır), görünür metin (script/style/noscript hariç), meta, kanıt için kısa HTML parçası.
- Testler: 119 (gerçek Kestrel fixture sunucusuyla uçtan uca getirme, yönlendirme, özel ağa kaçan yönlendirme, DNS rebinding, robots, bekleme süresi, kesme, zaman aşımı, karakter kodlaması; 33 IP aralığı; robots sınır durumları ve 4.000 karakterlik kötü niyetli desende < 500 ms). Elle iki mutasyon (rebinding denetimini ve robots denetimini kapatma) testlerce yakalandı.
- Canlı deneme (`samples/AvciSmoke`): omerfyilmaz.com ve example.com getirildi ve ayrıştırıldı, 169.254.169.254 bağlantı açılmadan reddedildi.

## F2 sonuçları (19 Ara 2026)

- `Avci.Audit`: 14 dedektör (bakım, https, mobil, seo, yerel şema, analitik, randevu, iletişim, WhatsApp, sosyal, menü, e-ticaret, performans, güncellik) ve onların üstünde tek bir iddia kapısı. Kapı şunları `Unknown`'a çeviriyor: kanıtsız her iddia, ana sayfa 2xx değilse bütün bulgular, eksik ya da kesilmiş sayfa, bakım/park sayfası, betikle çizilen sayfada betiğe duyarlı dedektörler. Sektöre uymayan dedektör hiç çalışmıyor.
- Eşleme: metin Türkçe kurallarla küçültülüp aksanları atılarak (uzunluk korunur) ASCII desenlerle aranıyor. Düğme etiketi = metin + görsel alt + aria-label + title + value + bağlantı yolu. Bağlantılar iframe, embed, form action, data-href ve onclick adreslerini de kapsıyor. İmzalar yalnız kodda aranıyor (betik adresleri, satır içi betik, öznitelik değerleri, noscript, JSON-LD); düz yazıdaki "GTM-…" ya da "Ticimax" kanıt sayılmıyor. JSON-LD tüm iç içe nesnelerde, `@type`/`itemtype` sondaki `/` kırpılarak okunuyor.
- Bakım: güçlü ifadeler (bakım modu, alan adı satılık, tescil edilmiştir, varsayılan sunucu sayfaları) başlıkta ya da kısa sayfada; zayıf ifadeler (çok yakında, yapım aşamasında) yalnız başlık/h1'de ve 600 karakterden kısa sayfada ya da 200 karakterden kısa metinde.
- Fixture bench (`evals/avci-audit-bench.md`, 40 sentetik site, 560 hücre): yanlış yokluk 0, doğruluk %100, yokluk recall 167/167.
- Bench'i biz yazdığımız için kendi kendini doğruluyordu; bağımsız bir Opus eleştirmeni dedektörlere karşı 50 test vakası kurdu ve hepsi yanlış yokluk ya da yanlış iddia çıkardı. Kök neden Türkçe "İ"nin desenlere uymamasıydı; geri kalanı eksik imzalar (Jetpack, StatCounter, Histats, noscript piksel, LinkedIn, Tilda, Hostinger; Google Takvim randevusu, HotelRunner; wa.link, onclick, Joinchat; fb.com/fb.me, Facebook sayfa eklentisi, SnapWidget; Etsy, Amazon mağaza, "Hemen Al"), okunmayan iframe/onclick bağlantıları, telefon biçimleri (+90 (212), alan kodu parantezde, 444 01 23), span ile bölünen e-posta, birden çok viewport, boş-sonra-dolu açıklama, iç içe şema, `getFullYear`'ın yalnız ilk betikte aranması ve bakım ifadelerinin gerçek sayfalarda tetiklenmesiydi. Hepsi düzeltildi ve `CriticTests` olarak kalıcı test oldu.
- Testler: Avci.Tests 236. Mutasyon: 29/29 öldü (`tools/mutants-avci-audit.json`, `python tools/mutate.py`).

## F3 sonuçları (19 Ara 2026)

- `Avci.Render`: `PlaywrightRenderer` (Microsoft.Playwright, headless Chromium, ücretsiz) ve `RenderingAuditor` (teklif hattının girişi).
- Tarayıcı ağa kendisi hiç çıkmıyor: her istek yakalanıp `PoliteFetcher.FetchResourceAsync` ile cevaplanıyor. Bu yol, adresi bağlantı anında çözüp denetliyor (özel ağ, loopback, link-local, bulut meta verisi reddediliyor; DNS rebinding penceresi yok). Yönlendirmeler tarayıcıya geri veriliyor, yeni adres de yeniden denetleniyor. Yalnız GET ile belge, betik, xhr/fetch ve stil indiriliyor. Görsel, yazı tipi, medya, beacon ve POST kaydedilip iptal ediliyor (isteğin adresi analitik kanıtı olarak kullanılıyor, içeriği indirilmiyor). İstek sayısı (150), toplam bayt (8 MB), HTML (3 MB) ve süre (20 sn) tavanlı. robots.txt çizimden önce de soruluyor. Service worker, indirme ve açılır pencere engelli.
- Ek duvarlar: tarayıcının kendi çözümleyicisi her adı NOTFOUND'a eşliyor, vekili kapalı bir yerel porta işaret ediyor, WebSocket'ler sahte bağlantıyla kapatılıyor. Bu üç duvarın mutasyonla sınanamadığını not ediyorum: üçü birden kaldırılınca bile bu kurulumda Chromium WebSocket'i açmadı, bu yüzden "WebSocket yakalanmaz" mutantı eşdeğer sayılıp listeden çıkarıldı. Asıl güvence istek yakalama; o mutasyonlarla sınandı.
- Karar kuralı: statik denetimde betiğe duyarlı bir dedektör "yok" derse ya da sayfa JavaScript kabuğuysa ana sayfa çiziliyor ve dedektörler çizilmiş DOM ile tarayıcının istekleri üzerinde yeniden çalışıyor. Statik "var" korunuyor. Çizim yoksa, başarısızsa, çizilmiş sayfa da boşsa ya da istek bütçesi dolduysa "yok" → "bilinmiyor".
- Bench (`evals/avci-audit-bench.md`, 48 site; s41–s48 özelliklerini yalnız `/app.js` ile ekliyor), gerçeğe göre yanlış yokluk: ham statik katman 12 (bu yüzden tek başına teklife gitmiyor), tarayıcısız teklif hattı 0 (yokluk recall %45,8: emin olamadığına "bilinmiyor" diyor), Chromium'lu teklif hattı 0, doğruluk %100, yokluk recall %100 (201/201), 48 site 27 sn. CI her push'ta Chromium kurup çizilmiş bench'i çalıştırıyor; yanlış yokluk 0 değilse kırmızı.
- Testler: Avci.Tests 249 (11 gerçek Chromium testi: JS ile eklenen WhatsApp, SPA, beacon isteği, gerçek yokluğun onayı, boş kalan SPA, betikle gizlenen kanıt, robots, istek bütçesi, tarayıcının başka sunucuya, özel ağa ve meta veri adresine ulaşamaması). Mutasyon: 10/10 öldü (`tools/mutants-avci-render.json`).

## F4 sonuçları (19 Ara 2026)

- `Avci.Agent`: `OfferAgent` (taslak yazar) ve `DraftRules` (koddaki filtre). Gönderim kodu yok; bunu bir test kaynak dosyaları ve derleme bağımlılıkları üzerinden denetliyor (SMTP, MailKit, HttpClient, POST, WhatsApp gönderim adresi, Process.Start yok).
- Plandaki araç çağırma yerine daha dar bir yol seçildi: modele yalnız bizim yazdığımız metin gidiyor (dedektör etiketleri, sektör, gönderen bilgisi) ve adı temizse işletme adı `UNTRUSTED` bloğu içinde. Site içeriği ve kanıt alıntıları prompt'a hiç girmiyor, bu yüzden siteye yazılmış talimatın modele ulaşacak yolu yok. Ajan döngüsü: taslak → filtre → gerekçeli ret → düzeltme (en çok 3 deneme) → olmazsa deterministik şablon.
- Filtre (her model yanıtında, modelin kendi beyanına bakılmadan): her bulgu kimliği kanıtlı bir "yok" olmalı; metinde adı geçen her konu (WhatsApp, randevu, mobil, SSL, sosyal medya…) bağlı bir bulguya karşılık gelmeli; "N noktada" sayısı bağlı bulgu sayısına eşit olmalı; başka sayı, fiyat, indirim, garanti, "hemen", rakip, kayıp, yüzde, Bey/Hanım/Sayın yok; yalnız izinli bağlantı, gönderenin e-postası ve telefonu; "Merhaba" açılışı, ilk iki cümlede eksik konusu yok; gönderen adı, portföy bağlantısı ve ret satırı aynen var; e-posta ≤ 1.900, WhatsApp ≤ 600 karakter, konu ≤ 90; siteden 6 kelimelik kopya yok; enjeksiyon izi yok; en çok iki konu adıyla anılır, eksikler tek tek sayılmaz; temiz olmayan işletme adı metne girmez (şablon "işletmeniz" der).
- Ret listesindeki işletmeye, bakım/park sayfasına ve kanıtlı eksiği olmayan siteye taslak yazılmıyor. Her taslakla birlikte Ömer'e İYS notu dönüyor (kayıt ve ret kontrolü, 3 iş günü).
- Testler: 44 yeni (filtrenin her kuralı tek tek, sahte modelle kabul/ret/düzeltme/şablona düşme/sağlayıcı hatası, site metnindeki enjeksiyonun prompt'a girmediği, enjeksiyonlu işletme adı, modelin yabancı adres/telefon/bağlantı sızdırması, 48 bench sitesinin hepsinde şablon taslaklarının kural uyumu). Mutasyon: 25/25 öldü (`tools/mutants-avci-agent.json`); ilk turda "bakım sayfasına taslak" yaşadı, test gerekçeyi de denetleyecek şekilde sıkılaştırıldı.
- Gerçek model değerlendirmesi (`evals/avci-draft-eval.md`, yalnız yerelde; anahtarlar Windows kullanıcı ortamında, CI'da anahtar yok): 48 site × 2 kanal, ücretsiz zincir groq → mistral → nvidia → groq-small → gemini → openrouter. 82 taslak, kural uyumu %100, bağsız iddia 0; 67'sini model yazdı (ilk denemede ya da filtrenin gerekçesiyle düzelterek), 15'i şablona düştü. Filtre 84 model yanıtını reddetti; en sık nedenler bağsız iddia (30), tanıtımdan önce eksik konusu (27), bozuk JSON (19), eksikleri tek tek sayma (14). İlk çalıştırmada model eksiklerin hepsini tek tek sayıyordu ve filtre bunu geçiriyordu; "en çok iki konu" kuralı bunun üzerine eklendi. p95 61 sn (ücretsiz katmanda hız sınırı ve sağlayıcı değişimi).

## F5 sonuçları (19 Ara 2026)

- `Avci.Cli` (`avci audit`, dotnet tool olarak paketlenebilir): JSONL işletme listesi → kibar getirme (robots, alan başına bekleme, aynı siteden en çok 3 iç sayfa: iletişim, menü, randevu, hakkımızda…) → `RenderingAuditor` → `OfferAgent` → yerel `results.jsonl` (satır başına bir işletme, yeniden başlatılınca bitenler atlanır, ağa tekrar çıkılmaz) ve `kuyruk.md` (insan onay kuyruğu: kanıt satırları, taslaklar, İYS notu, enjeksiyon uyarısı; site metni Markdown kaçışından geçer). Seçenekler: `--sender`, `--suppress`, `--channel`, `--offline`, `--no-render`, `--concurrency`, `--inner-pages`. Geçersiz ve yinelenen satırlar sayılıp atlanır. Gönderim yok.
- Canlı örneklem (`evals/avci-live-sample.md`, ham veri yalnız yerelde): 30 gerçek site, 24 denetlendi, 26 kanıtlı eksik iddiasının hepsi bağımsız iki yolla elle doğrulandı (yanlış yokluk 0), bilinmiyor oranı %8,8. İlk çalıştırmada 33 iddianın 8'i yanlıştı; üç kök neden düzeltildi: başka alan adına yönlendirme, platform/şube sayfası ve bağlantısız WhatsApp numarası. Fixture bench bu kurallarla da yanlış yokluk 0 ve doğruluk %100 kaldı.
- Rust: ayrıştırma ve 14 dedektör ağır sayfada 14 ms, tipik sayfada 1,2 ms; işletme başına sürenin %1'inden azı. Ölçülebilir fayda yok, eklenmedi (`evals/avci-perf.md`).
- Testler: CLI'ı gerçek fixture sunucusu ve Chromium ile uçtan uca çalıştıran 10 test (sonuçlar, kuyruk, yeniden başlatma, ret listesi, sitesiz işletme, 404, enjeksiyonlu ad, çizimsiz mod, modelin filtreye takılması, hatalı kullanım) ve yeni kuralların testleri.

## F6 sonuçları (22 Ara 2026)

- **Bağımsız güvenlik incelemesi** (`docs/security-review-p3.md`): kodu görmemiş ayrı bir model oturumu SSRF ve sır tarafını sağlam buldu; 3 yüksek, 2 orta, 4 düşük güvenlik bulgusu ve 10 işlev hatası çıkardı. En önemlileri: bozuk gzip gövdesinin bütün partiyi düşürmesi, sonsuz döngüye giren sayfanın Chromium adımını süresiz bekletmesi ve iletişim sayfası okunamadığında yine de "yok" yazılması. Hepsi düzeltildi; testler `tests/Avci.Tests/HardeningTests.cs` içinde.
- **Claude ile taslak ölçümü** (`evals/avci-draft-eval-claude.md`): 82 taslağın 82'sini model yazdı, kural uyumu %100, bağsız iddia 0. Ücretsiz zincirde 67'sini model, 15'ini şablon yazmıştı; kural uyumu iki durumda da %100, çünkü kuralları model değil filtre sağlıyor.
- **Bench (düzeltmelerden sonra):** yanlış yokluk 0, doğruluk %100 (672/672), yokluk recall %100 (201/201). Avci.Tests 393.
- README bölümü ve v0.4.0 sürümü.
