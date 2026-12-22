# TrBiz MCP — Güvenlik incelemesi (tehdit modeli + av + doğrulama)

Kapsam: `src/TrBiz.Mcp`, `src/TrBiz.Core`, `src/Omer.AgentKit` (commit `8818db7` ve sonrası).
Dağıtım varsayımı: tek kiracılı, salt-okunur araç sunucusu; yerelde stdio veya HTTP, internete açıldığında API anahtarı + ters vekil (reverse proxy) arkasında.

## 1. Veri akışı ve güven sınırları

| ID | Sınır | Geçen veri | Ana risk |
|---|---|---|---|
| TB1 | MCP istemcisi (LLM/ajan, prompt injection'a açık) → `/mcp` | JSON-RPC araç çağrıları | Kaynak tüketimi, girdi kötüye kullanımı, kimliksiz erişim |
| TB2 | Sunucu → `tcmb.gov.tr` | Tarihli XML yolu | SSRF, aşırı istek (TCMB'nin bizi engellemesi) |
| TB3 | TCMB yanıtı → XML ayrıştırıcı | Dış XML | XXE/DTD, bellek tüketimi |
| TB4 | Araç çıktısı → LLM bağlamı | Yapılandırılmış JSON | Dolaylı prompt injection, kişisel veri sızıntısı |
| TB5 | Ters vekil → Kestrel | `X-Forwarded-For` | IP sahteciliğiyle rate limit atlatma |

## 2. Güven yönü kapısı (yüksek önem verilmeden önce)

- Ortam değişkenleri (`TRBIZ_API_KEY`, `TRBIZ_RATE_LIMIT_PER_MINUTE`, `TRBIZ_TRUSTED_PROXIES`) operatöre ait → saldırgan kontrolünde değil, bulgu sayılmadı.
- URL'ye giren tek değişken `DateOnly` olarak ayrıştırılmış tarih; kullanıcı metni URL'ye hiç girmez → **SSRF [REFUTED]**.
- Araç açıklamaları derleme zamanında sabit, dinamik açıklama yok, snapshot testiyle kilitli → **tool poisoning (ASI04) [REFUTED]**.
- Tüm araçlar salt-okunur, yazma/gönderme/dosya aracı yok → **aşırı yetki (LLM06 / ASI02) [REFUTED]**.

## 3. Bulgular

| ID | Bulgu | Dosya | Önem | Durum |
|---|---|---|---|---|
| V-01 | İçerik türü hatalı istekler endpoint rate limiter'ına ulaşmıyordu (yönlendirme 415 ile önce reddediyor) → sınırsız istek | `src/TrBiz.Mcp/Program.cs` | ORTA | Düzeltildi: IP başına global limit; test `Rate_limit_applies_to_malformed_requests_too` |
| V-02 | Soğuk önbellekte eşzamanlı istekler TCMB'ye N kez gidiyordu (thundering herd) → TCMB tarafından engellenme | `src/TrBiz.Core/Tcmb.cs` | ORTA | Düzeltildi: anahtar başına tekil yükleme; test 25 eşzamanlı istek → 1 ağ çağrısı |
| V-03 | Aşırı büyük TCMB yanıtı, boyut kontrolünden önce belleğe alınıyor ve ağ hatası sanılıp tekrar deneniyordu | `src/TrBiz.Core/Tcmb.cs` | DÜŞÜK | Düzeltildi: önce başlık okunur, `Content-Length` kontrolü, tampon tavanı 2 MB, tekrar deneme yok |
| V-04 | Kullanıcı hatası eşlemesi genel `InvalidOperationException`'ı da kapsıyordu → kütüphane iç mesajları istemciye sızabilirdi | `src/TrBiz.Mcp/TrBizTools.cs` | DÜŞÜK | Düzeltildi: yalnız alana özgü istisna türleri |
| V-05 | Ters vekil arkasında tüm istemciler tek IP'yi paylaşır; `X-Forwarded-For`'a koşulsuz güvenmek ise sahteciliğe açar | `src/TrBiz.Mcp/Program.cs` | ORTA (dağıtımda) | Düzeltildi: `TRBIZ_TRUSTED_PROXIES` ile yalnız bilinen vekil; varsayılan kapalı; test sahte XFF ile limitin aşılamadığını doğrular |
| V-06 | `AllowedHosts=*` host başlığı zehirlenmesine açık | `appsettings.json` | DÜŞÜK | Düzeltildi: yerelde `localhost;127.0.0.1`, konteynerde ortamdan; test |
| V-08 | Hata mesajları kullanıcı girdisini olduğu gibi geri yansıtıyordu (`Sayı okunamadı: '<script>…'`) → saldırgan metni araç çıktısı üzerinden LLM bağlamına taşınabilir (LLM01/LLM05) | `TrNumber.cs`, `Calendar.cs`, `Tcmb.cs`, `TrBizTools.cs` | DÜŞÜK | Düzeltildi: hiçbir hata mesajı girdi içermez; fuzz testi 14 argüman × 28 saldırı yükünde yansıma, işlenmemiş istisna ve iç bilgi sızıntısı arar |
| V-07 | MCP SDK bilgi düzeyi günlükleri araç argümanlarını (TCKN/IBAN) içerebilir | `appsettings.json` | DÜŞÜK | Düzeltildi: `ModelContextProtocol` günlük düzeyi `Warning`; araç çıktısında kimlikler maskeli |

## 4. Doğrulanan güçlü yanlar [CONFIRMED]

- XML: `DtdProcessing.Prohibit`, `XmlResolver = null`, karakter tavanı → XXE testi (`Rejects_bad_or_hostile_xml`).
- API anahtarı karşılaştırması sabit zamanlı (`CryptographicOperations.FixedTimeEquals`, SHA-256 özetleri üzerinden).
- Gövde tavanı 64 KB, metin girdileri 64 karakter, tarih aralığı en fazla 3 yıl → hesap maliyeti sınırlı.
- Güvenlik başlıkları: `nosniff`, `DENY`, `no-referrer`, `default-src 'none'`, `no-store`; `Server` başlığı kapalı.
- Konteyner: chiseled (kabuksuz) imaj, root olmayan kullanıcı.
- Bağımlılık: `dotnet list package --vulnerable --include-transitive` → 0; NuGetAudit `all/low` derlemede açık.
- SAST: semgrep (`p/csharp`, `p/owasp-top-ten`, `p/secrets`) 0 bulgu; C# 12 sözdizimindeki parse boşluğu .NET güvenlik analizörleriyle (`AnalysisModeSecurity=All`) kapatıldı, analizörlerin çalıştığı bilinçli MD5 eklemesiyle doğrulandı.
- Sır taraması: gitleaks her commit öncesi; test anahtarı sabit değil, çalışma anında rastgele üretiliyor.

## 5. Dinamik tarama (OWASP ZAP 2.17.1)

Plan: `evals/security/zap-plan.yaml` (requestor ile `/health`, `tools/list` ve 8 aracın gerçek çağrıları tohumlanır; ardından active scan, güç MEDIUM, eşik LOW).

Sonuç (iki koşu): **0 uyarı**, yanıtların %100'ü 2xx, sunucu hatası yok.

| Kural | Gönderilen istek | Uyarı |
|---|---|---|
| Path Traversal | 759–762 | 0 |
| Remote File Include | 445 | 0 |
| HeartBleed | 3 | 0 |
| Pasif kurallar (başlıklar, çerez, CSP, bilgi sızıntısı) | tüm trafik | 0 |

**Kapsam sınırı (dürüst not):** MCP Streamable HTTP, POST yanıtlarını `text/event-stream` olarak döner ve SDK düz JSON yanıt seçeneği sunmaz. ZAP 2.17 bu akış yanıtlarını saldırı tabanı olarak saklayamadığından enjeksiyon kuralları (XSS, SQLi, SSI, ShellShock, RCE, dış yönlendirme) 0 istek gönderip 180 sn kural süresinde durdu. Aynı sırada sunucuya 11 bozuk JSON-RPC varyantı elle gönderildi; hepsi 1–60 ms'de 200/202/400/405/415 döndü, takılma sunucuda değil.

Bu boşluğu kapatmak için ZAP'ın yükleri MCP işleyicisine doğrudan veren bir fuzz testi eklendi (`tests/TrBiz.Tests/FuzzTests.cs`): 14 araç argümanı × 28 yük (SQLi, XSS, yol geçişi, SSRF/metadata URL'si, JNDI, şablon, CRLF, ShellShock, SSI, NUL/RTL karakterleri, aşırı sayılar, geçersiz tarihler, prompt injection metni) = 392 çağrı, uç yıl değerleri ve 8 bozuk JSON-RPC gövdesi. İlk koşu V-08'i buldu; düzeltme sonrası 13/13 yeşil.

## 6. Bağımsız inceleme (22 Aralık 2026)

Kodu görmemiş ayrı bir model oturumu (Opus, salt okuma) kritik ya da yüksek açık bulmadı; 4 orta, 5 düşük bulgu ve 5 işlev hatası çıkardı. Hepsi düzeltildi.

| ID | Önem | Bulgu | Düzeltme |
|---|---|---|---|
| F-01 | YÜKSEK (işlev) | Konteyner imajında ICU ve saat dilimi verisi yoktu; para ve tarih araçları konteynerde **hiç çalışmıyordu**. CI yalnız `/health`'e baktığı için görülmemişti | `chiseled-extra` imaj; CI artık konteynerde gerçekten `calculate_vat` çağırıyor |
| S-01 | ORTA | TCMB gövdesi yolda takılırsa o tarihli bütün istekler sonsuza dek bekliyordu | Gövde okuma da süreye bağlı, sayaçlı akışla en çok 2 MB |
| S-02 | ORTA | Enjeksiyon sezen desen kötü niyetli metinde saniyelerce işlemci yiyordu | Sınırlı desen, zaman aşımı, süre testi |
| S-03 | ORTA | `UNTRUSTED` sarmalı boşluk, görünmez karakter ve tam genişlik harflerle kapatılabiliyordu | Rastgele etiket, normalleştirme, kaynak adının da temizlenmesi |
| S-04 | ORTA | Bulunamayan tarihler önbelleğe alınmıyor, tek istek TCMB'ye 9 istek doğurabiliyordu | Bulunamayanlar da önbellekte, sunucu genelinde TCMB istek tavanı |
| S-05 – S-09 | DÜŞÜK | Bütçe muhasebesi, 401 yanıtların hız sınırına girmemesi, `Origin` denetimi, IPv6 ile sınır aşma, bozuk TCMB tarihinin hataya yansıması | Hepsi düzeltildi (`TRBIZ_ALLOWED_ORIGINS`, /64 sayım) |
| F-02 – F-05 | ORTA–DÜŞÜK (işlev) | Efektif kur yoksa sessizce döviz kuru dönmesi, kısa IBAN'da hata, fatura tarihi açıklaması, paralel eval'de sağlayıcı adı | Hepsi düzeltildi |

Bu inceleme V-03'teki "2 MB tavan" ve V-08'deki "hiçbir hata mesajı girdi içermez" ifadelerinin eksik olduğunu da gösterdi; ikisi de S-01 ve S-09 düzeltmesiyle doğru hâle geldi.

**Sonradan taşınan düzeltme:** Nöbetçi'nin incelemesinde çıkan bir konu burada da vardı ve ortak kodla kapatıldı. Ters vekil artık ağ olarak da tanımlanır (`172.18.0.0/16`), tanımsız vekil günlüğe uyarı düşürür; konteyner imajı artık her sunucu adını kabul etmez, alan adı `AllowedHosts` ile verilir.

## 7. Kalan risk

- Yerel kullanım için API anahtarı isteğe bağlı; internete açılan her dağıtımda `TRBIZ_API_KEY` zorunlu tutulmalı (README'de).
- Ücretsiz LLM katmanları istem verisini eğitimde kullanabilir; bu sunucu LLM çağırmaz, ancak eval/ajan tarafında gerçek müşteri verisi kullanılmamalı.
- Tevkifat ve tatil tabloları mevzuat değiştikçe güncellenmeli; kaynaklar README'de.

Not: 1-5. bölümleri kodu yazan taraf hazırladı; 6. bölüm ayrı bir model oturumunun işidir, insan sızma testi yerine geçmez.
