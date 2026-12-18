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

<!-- ZAP -->

## 6. Kalan risk

- Yerel kullanım için API anahtarı isteğe bağlı; internete açılan her dağıtımda `TRBIZ_API_KEY` zorunlu tutulmalı (README'de).
- Ücretsiz LLM katmanları istem verisini eğitimde kullanabilir; bu sunucu LLM çağırmaz, ancak eval/ajan tarafında gerçek müşteri verisi kullanılmamalı.
- Tevkifat ve tatil tabloları mevzuat değiştikçe güncellenmeli; kaynaklar README'de.

Not: Bu inceleme kodu yazan tarafından yapıldı; bağımsız bir denetim değildir.
