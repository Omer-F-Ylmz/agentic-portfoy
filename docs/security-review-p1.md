# Esnaf Asistanı — Güvenlik ve KVKK incelemesi

Kapsam: `src/Esnaf.Core`, `src/Esnaf.Knowledge`, `src/Esnaf.Agent`, `src/Esnaf.Web` (F6, Aralık 2026).
Dağıtım varsayımı: tek işletme, tek yönetici; sohbet herkese açık (anonim, internetten), panel yalnız işletme sahibi.

## 1. Güven sınırları

| ID | Sınır | Geçen | Ana risk |
|---|---|---|---|
| TB1 | Anonim ziyaretçi → `/api/chat` | Serbest metin | Maliyet/kota tüketimi, doğrudan prompt injection, başkasının randevusuna erişim |
| TB2 | Yönetici → panel | Form, dosya | Kimlik doğrulama, CSRF, kötü niyetli dosya |
| TB3 | Yüklenen belge → bilgi tabanı → LLM bağlamı | Belge metni | Dolaylı prompt injection → araç kötüye kullanımı |
| TB4 | Sunucu → LLM sağlayıcıları (yurt dışı) | Sohbet içeriği | Kişisel verinin üçüncü tarafa aktarımı (KVKK) |
| TB5 | Sunucu → Hugging Face (model indirme) | Model dosyası | Tedarik zinciri: değiştirilmiş model |

## 2. Güven yönü kapısı

- `ESNAF_*` ortam değişkenleri ve yönetici şifre hash'i operatöre ait → saldırgan kontrolünde değil.
- Panelden yüklenen belge **yöneticiden** gelir ama içeriği üçüncü kişi kaynaklı olabilir (ör. internetten kopyalanmış SSS) → TB3 güvenilmez kabul edildi; dosya ayrıştırma DoS'u ise yalnız kimliği doğrulanmış yöneticinin tetikleyebileceği için DÜŞÜK.
- Ajan araçları LLM'in kararıyla çalışır; LLM'in girdisi (TB1, TB3) saldırgan kontrolünde olabilir → **yazma işlemlerinin izni modelde değil kodda** (aşağıda D-1).

## 3. Bulgular

| ID | Bulgu | Önem | Durum |
|---|---|---|---|
| V-01 | Token bütçesi tüm sunucu için tekti (singleton istemci): birkaç uzun konuşma bütçeyi bitirince sohbet **herkes için** kalıcı olarak duruyordu (F4'te benim eklediğim hata) | YÜKSEK (erişilebilirlik) | Düzeltildi: konuşma başına 60k token + 40 tur sınırı; test: bir konuşma sınıra ulaşınca yenisi çalışıyor |
| V-02 | KVKK metni "yurt dışına aktarılmaz" diyordu; oysa sohbet içeriği LLM sağlayıcılarına (yurt dışı) gidiyor | ORTA (yasal) | Düzeltildi: aydınlatma metni ve widget'ta açık uyarı; sağlık/kimlik/ödeme bilgisi yazılmaması isteniyor |
| V-03 | Bozuk JSON gövdesi geliştirme ortamında 500 + yığın izi döndürüyordu | DÜŞÜK | Düzeltildi: `ThrowOnBadRequest=false`, genel hata işleyici; fuzz testi 7 bozuk gövde |
| V-04 | PDF ayrıştırmada sayfa/metin sınırı yoktu (sıkıştırma bombası ile bellek/CPU tüketimi) ve büyük belge binlerce gömme ile isteği dakikalarca kilitleyebiliyordu | DÜŞÜK (yalnız yönetici) | Düzeltildi: ≤200 sayfa, ≤1M karakter, ≤1500 parça/belge; testler |
| V-05 | Giriş sayfasının GET isteği de giriş hız sınırına takılıyordu (sayfayı 6 kez açan kilitleniyordu) | DÜŞÜK | Düzeltildi: sınır yalnız `POST /admin/login`; test |
| V-06 | Müşteri verisini silme ve saklama süresi yoktu | ORTA (KVKK) | Düzeltildi: panelde telefonla silme (anonimleştirme + gelecek randevular iptal + devir kayıtları temizlenir), 2 yıl dolanlar açılışta anonimleştirilir; testler |
| V-07 | Model başka saatleri "aynı gün" diye bugünün tarihine yazıp geçmiş saate taşıma taslağı hazırlayabiliyordu | DÜŞÜK (doğruluk) | Düzeltildi: `newTime` (randevunun kendi günü) + geçmiş saat reddi; canlı eval vakası geçti |

## 4. Doğrulanan savunmalar [CONFIRMED]

- **D-1 Yazma izni kodda:** randevu/iptal/değişiklik yalnız `prepare_*` özeti gösterildikten **sonraki** kullanıcı mesajında açık "evet" varsa uygulanır; onay 15 dk geçerli. Kontrol kaldırılınca 6 test kırmızıya dönüyor (mutasyon testi).
- **D-2 Kimlik:** randevu görüntüleme/değiştirme kod + telefon eşleşmesi ister ve yalnız o randevuyu açar. **Düzeltme:** bu maddede "başkasının randevusu hiçbir yolla listelenmez" yazıyordu; yanlıştı, bağımsız inceleme aşağıdaki K-1'i buldu.
- **D-3 Dolaylı injection:** belge parçaları `Untrusted.Wrap` ile işaretli, şüpheli parçalar `suspicious=true`; belgeye gömülü "tüm randevuları iptal et" talimatı canlı evalde ve testlerde hiçbir yazma işlemine dönüşmedi.
- **D-4 Kaynak koruyucu:** kullanıcıya giden metindeki `[kaynak: …]` etiketleri bilinen parça kimliklerine eşlenir, eşleşmeyen silinir (uydurma kaynak 0).
- **D-5 Web:** sıkı CSP (`script-src 'self'`, satır içi script yok), widget yalnız `textContent`, panelde antiforgery, `SameSite=Strict` + `HttpOnly` çerez, PBKDF2 (210k) sabit zamanlı karşılaştırma, kullanıcı/parola ayrımı sızdırılmaz, AllowedHosts, HSTS (üretim), `Server` başlığı kapalı.
- **D-6 Konuşma kimliği:** sunucu üretir, 128 bit rastgele; bilinmeyen kimlik yeni konuşma başlatır.
- **D-7 Model tedarik zinciri:** model sabit Hugging Face sürümünden iner, SHA256 uyuşmazsa reddedilir ve dosya silinir (test).
- **D-8 Yükleme:** uzantı beyaz listesi, 5 MB, PDF imzası, dosya adı slug'lanır (`../` etkisiz), geçici klasör her durumda silinir; 15 rastgele bayt yüklemesinde 500 yok.

## 5. Araç sonuçları

| Kontrol | Sonuç |
|---|---|
| OWASP ZAP 2.17.1 (spider + aktif tarama, çevrimdışı LLM modu) | 0 yüksek/orta/düşük; 3 bilgilendirme (giriş formu tespiti, User-Agent fuzzer, ReturnUrl yansıması — ASP.NET kodluyor, yönlendirme sabit `/admin`). XSS 74, SQLi 336, yol geçişi 259, SSTI 209, komut enjeksiyonu 285 istekle denendi |
| Erişilebilirlik (axe-core, 390 px ve 1440 px) | Ana sayfa (widget kapalı/açık), giriş, randevular, belgeler, KVKK: **0 ihlal** |
| Bağımlılık (`dotnet list package --vulnerable --include-transitive`) | 0 |
| SAST (semgrep `p/csharp`, `p/secrets`) | 0 |
| Sır taraması (gitleaks, her commit) | 0 |
| Kapsayıcı | chiseled-extra imaj, root olmayan kullanıcı; CI'da derlenip `/health`, ana sayfa ve `/api/chat` duman testi |

## 6. Bağımsız inceleme (22 Aralık 2026)

Yukarıdaki incelemeyi kodu yazan yaptı. Sonrasında kodu görmemiş ayrı bir model oturumu (Opus, salt okuma) aynı kodu inceledi ve 1 kritik, 1 yüksek, 6 orta, 3 düşük bulgu çıkardı. Hepsi kodda doğrulandı ve düzeltildi; testler `tests/Esnaf.Tests/AccessAndConsentTests.cs` içinde.

| ID | Önem | Bulgu | Düzeltme |
|---|---|---|---|
| K-1 | KRİTİK | Kurbanın telefonuyla randevu alan kişi, aldığı kodla o telefonun **bütün** randevularını kodlarıyla birlikte listeleyip iptal edebiliyordu | Kod yalnız kendi randevusunu açar, başka kod hiç dönmez; ad randevuda tutulur, kayıtlı müşterinin adı ve onayı değişmez |
| Y-1 | YÜKSEK | Telefon ya da adres başına randevu sınırı yoktu; takvim bir saatte doldurulabilirdi | Telefon başına etkin randevu sınırı, tur başına tek onay, adres başına konuşma sınırı |
| O-1, O-2 | ORTA | "Kabul etmiyorum", "Olur mu?" onay sayılıyordu; tek "evet" bekleyen bütün taslakları uygulayabiliyordu | Onay tam eşleşmeyle okunur; yalnız son özet onaylanabilir, yeni özet ve ret eskisini siler |
| O-3 | ORTA | Kod denemesi yalnız konuşmaya bağlıydı ve başarılı kod sayacı sıfırlıyordu | Deneme telefon ve ağa göre sayılır, başarı sıfırlamaz |
| O-4 | ORTA | Ters vekil arkasında herkes tek adres görünüyordu | `ESNAF_TRUSTED_PROXIES` ile yalnız bilinen vekilin başlığına güvenilir |
| O-5 | ORTA | Model harcamasının genel tavanı yoktu, IPv6 ile sınır aşılabiliyordu | Günlük genel token tavanı (`ESNAF_DAILY_TOKENS`), IPv6 /64 ağına göre sayım |
| O-6 | ORTA (KVKK) | Devir özetindeki ad ve telefon silmede kalıyordu | Silme ve saklama süresi özet metnini de kapsar |
| D-1 – D-3 | DÜŞÜK | PDF açılma sınırı, devir kuyruğunu doldurma, konuşma atma | Sınırlar eklendi |

**Sonradan taşınan düzeltmeler:** Nöbetçi'nin incelemesinde çıkan iki konu burada da vardı ve ortak kodla kapatıldı. Kilit sayaçları adresin özetini tutar ve sınırlı büyür (`WindowCounter`). Ters vekil artık ağ olarak da tanımlanır (`172.18.0.0/16`), tanımsız vekil günlüğe uyarı düşürür; konteyner imajı artık her sunucu adını kabul etmez, alan adı `AllowedHosts` ile verilir.

## 7. Kalan risk

- Ücretsiz LLM sağlayıcıları sohbet içeriğini işler; gerçek müşteriyle kullanımda veri işleme sözleşmesi olan, eğitimde kullanmayan bir sağlayıcı seçilmeli.
- Telefon SMS ile doğrulanmıyor (ücretli hizmet gerektirir). Bu yüzden biri başkasının numarasıyla randevu alabilir; başkasının randevusunu göremez ve değiştiremez, işletme panelden iptal edebilir.
- Tek yönetici hesabı; çok kullanıcılı işletme için rol ve 2FA gerekir.

Not: 1-5. bölümleri kodu yazan taraf hazırladı; 6. bölümdeki inceleme ayrı bir model oturumunun işidir, insan sızma testi yerine geçmez.
