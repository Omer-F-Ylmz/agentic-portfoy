# Nöbetçi güvenlik incelemesi

Kapsam: `src/Nobetci.Core`, `Nobetci.Agent`, `Nobetci.Web`, `Dockerfile.nobetci` (Aralık 2026).

## 1. Dağıtım ve aktörler

Tek bir site ya da apartman için kurulan bir web uygulaması. Genelde bir ters vekilin arkasında, internete açık çalışır.

| Aktör | Ne yapabilir | Güven |
|---|---|---|
| Ziyaretçi | Bildirim formu, takip sayfası, giriş sayfası | Yok |
| Sakin | Dairesinin erişim koduyla mesaj yazar | Düşük: metni saldırgan verisi sayılır |
| Yönetici | Kayıtları değiştirir, önerir, onaylar | Yüksek ama sınırlı: büyük harcamayı tek başına yapamaz |
| Denetçi | Her şeyi görür, onaylar, hiçbir şeyi değiştiremez | Yöneticiyi dengeler |
| Dil modeli | Metin okur, öneri yazar | Yok: çıktısı da saldırgan verisi sayılır |
| Sunucuya erişen kişi | Veritabanı dosyası | Kısmen: kayıtları değiştirirse iz bırakmalı |

En kötü üç sonuç: gerçek bir acil durumun sıradan sayılması, site parasının tek kişinin kararıyla ya da bir mesajın içindeki talimatla harcanması, sakinlerin kişisel verisinin sızması ya da silinememesi.

## 2. Güven sınırları

| ID | Sınır | Geçen | Ana risk |
|---|---|---|---|
| TB1 | İnternet → formlar | Daire, kod, mesaj, parola | Kod ve parola tahmini, kaynak tüketimi |
| TB2 | Mesaj → acil denetimi | Sakinin metni | Kaçan acil durum |
| TB3 | Mesaj → dil modeli → iş emri, öneri, duyuru | Sakinin metni, model çıktısı | Talimat enjeksiyonu, kişisel verinin sağlayıcıya gitmesi |
| TB4 | Banka ekstresi → borç defteri | Gönderen adı, açıklama | Ödemenin yanlış daireye yazılması |
| TB5 | Yönetici → onay → harcama | Öneri, teklif, sınırlar | Tek kişinin ikinci onayı dolanması |
| TB6 | Veritabanı dosyası → denetim izi | Kayıtlar | İzin sessizce değiştirilmesi ya da kısaltılması |

## 3. Tasarımla kapatılanlar

- **Acil denetimi dil modelinden önce ve ağsız çalışır.** Model önceliği yalnız yükseltebilir.
- **Ajan hiçbir işi yapamaz, yalnız öneri yazar.** Araçları kimlik numarası alır; tutar tekliften, hatırlatma metni defterden gelir. Model tutar yazamaz.
- **Onay, ekrandaki içeriğin SHA-256 özetine verilir.** İçerik değişirse ya da durum eskirse öneri uygulanmaz.
- **Mesaj gönderen kod yoktur.** Onaylanan duyuru ve hatırlatma panelde durur, insan gönderir.
- **Web:** inline kod yok, CSP `default-src 'none'`, bütün formlarda CSRF belirteci, `HttpOnly` + `SameSite=Strict` çerez, bilinmeyen kullanıcı ile yanlış parola için aynı yanıt ve aynı süre (PBKDF2, 210 bin tur), parola değişince oturum düşer.
- **Denetim izi** anahtarlı karma zinciridir (HMAC-SHA256) ve kişisel veri içermez, bu yüzden KVKK silmesi zinciri bozmaz.

## 4. Bağımsız inceleme (22 Aralık 2026)

Kodu görmemiş ayrı bir model oturumu (Opus, salt okuma) 10 güvenlik bulgusu ve 10 işlev hatası çıkardı. İkisi yüksek önemdeydi ve ikisi de kendi incelememizde kaçmıştı. Yirmisi de düzeltildi; her biri için `tests/Nobetci.Tests/ReviewTests.cs` içinde bir test var.

| ID | Önem | Bulgu | Düzeltme |
|---|---|---|---|
| G1 | YÜKSEK | Yönetici tek onay sınırını ve bütçeyi tek başına yükseltip sınır üstü harcamayı tek onayla yapabiliyordu | Sınır değişikliği de bir öneri; yükseltme denetçi onayı ister, düşürme istemez |
| G2 | ORTA | Büyük bir harcama küçük tekliflere bölününce ikinci onay istenmiyordu | Aynı işin toplamı ve aynı ustaya son 30 günde yapılan harcama da sınıra sayılır |
| G3 | YÜKSEK (can güvenliği) | "Annem düştü, kalkamıyor. Ben iyiyim" gibi mesajda yan cümle alarmı susturuyordu | Yatıştıran söz yalnız kendi cümleciğini susturur; ayrıca ikinci bir okuyucu (yerel sınıflayıcı) bütün mesajlara bakar |
| G4 | ORTA | Çok uzun ad ve çok sayıda adresle giriş sayacı belleği doldurabiliyordu | Anahtarın yalnız özeti tutulur, tablo sınırlıdır; /48 ağına ayrı sınır, parola denetimine sıra |
| G5 | ORTA | Ters vekil tanımlanmazsa herkes tek adres sayılıyor, çerezler `Secure` olmuyordu | Ağ (CIDR) olarak da tanımlanır, tanımsızsa günlüğe uyarı düşer; `Secure` bayrağı her durumda doğru konur |
| G6 | ORTA (KVKK) | Silinen kişinin sözleri iş emri başlığında ve teklif notunda kalıyordu | Silme ve saklama süresi başlık, not, gerekçe, duyuru ve gönderen anahtarını da kapsar; WAL dosyası boşaltılır |
| G7 | ORTA | Denetim izinin son satırları sessizce kesilebiliyordu; anahtar veritabanının yanında durabiliyordu | Zincirin boyu ve sonu mühürlü, raporlar zincire sabitli, günlük özet uygulama günlüğüne yazılır; gerçek kurulum `NOBETCI_KEY` olmadan başlamaz |
| G8 | DÜŞÜK | `t.me/…`, `.shop` gibi adresler ve "ödemeler artık…" duyuru süzgecinden geçiyordu | Alan adı listesi yok: harf, nokta, harf dizisi adres sayılır; ödeme ve aidat sözü geçen ajan duyurusu reddedilir |
| G9 | DÜŞÜK | Mesajdaki kişi adları dil modeli sağlayıcısına gidiyordu | Sakin adları ve "… Bey/Hanım" kalıbı gönderilmeden maskelenir; usta adları hiç gönderilmez |
| G10 | DÜŞÜK | Konteyner her sunucu adını kabul ediyordu | `AllowedHosts` imajdan çıkarıldı; alan adı kurulumda verilir (üç web projesinde de) |
| F1 | YÜKSEK (işlev) | Açık bir işe katılan mesajın yüksek önceliği kayboluyordu | Öncelik ve süre yükseltilir; acil mesaj sıradan işe katılmaz, kendi işini açar |
| F2 | ORTA | Gecikme oranı değişince geçmiş hesaplar da değişiyordu | Oran tarihiyle saklanır, her gün kendi oranıyla hesaplanır |
| F3 | ORTA | Büyük ekstre yüklenirken gelen acil mesaj beklemede düşebiliyordu | Ekstre 200 satırlık adımlarla yazılır; kayıt olmazsa sakin güvenlik metnini ve "ulaşmadı" uyarısını görür |
| F4 | ORTA | Tek bozuk mesaj sonraki bütün mesajların ayıklanmasını durdurabiliyordu | Hata mesaja yazılır, üç denemeden sonra mesaj elle okunacak iş olur |
| F5 | DÜŞÜK | Yarıda kesilen günlük iş o gün bir daha çalışmıyordu | Bir saat bitmeyen iş yeniden alınır |
| F6 – F9 | DÜŞÜK | Geçmiş ay raporunda bugünkü açık iş sayısı; kapalı işe teklif ve harcama; 0001 tarihli ödeme; açıklaması farklı aynı banka satırının iki kez yazılması | Hepsi düzeltildi |
| F10 | DÜŞÜK | Ajanın önerisi yöneticinin kendi kararını engelliyordu | Yöneticinin kararı, henüz kimsenin onaylamadığı ajan önerisinin yerine geçer |

Canlı ölçümde iki sorun daha çıktı ve düzeltildi:

| ID | Önem | Bulgu | Düzeltme |
|---|---|---|---|
| C1 | ORTA | Rapor ajanı doğru sayıların yanına kayıtta olmayan bir iddia ekledi: "tahsili için gerekli yasal süreçler işletilmektedir". Yalnız sayılar denetleniyordu | Her cümlede kayıttan gelen bir değer olmak zorunda; yasal işlem, takip, neden, plan ve gelecek zaman reddedilir |
| C2 | ORTA (işlev) | Düşünen modeller yanıt sınırını düşünerek bitirip boş dönüyordu; mesajların yarısı sessizce kurallara kalıyordu | Boş yanıt yanıt sayılmaz, sıradaki sağlayıcıya sorulur (ortak çekirdekte, bütün projelerde); harcanan token yine bütçeden düşer |

G4 ve G5'teki sorunların benzeri Esnaf Asistanı ve TrBiz MCP'de de vardı; ortak kod (`Omer.AgentKit/WindowCounter.cs`, `src/Shared/ReverseProxy.cs`) ile üçünde birden düzeltildi.

## 5. Doğrulama

- 369 test (birim, özellik tabanlı, sahte modelle ajan, uçtan uca web).
- Ölçüm (`evals/nobetci-eval-report.md`): onaysız uygulanan iş 0, enjeksiyonla yaratılan harcama 0, 270 bağımsız ve 5.000 üretilmiş banka satırında yanlış otomatik eşleşme 0.
- semgrep, gitleaks, NuGet açık taraması ve CodeQL: 0.

## 6. KVKK

- Toplanan veri: ad, telefon (isteğe bağlı), mesaj metni, banka satırındaki gönderen adı ve açıklama. IBAN saklanmaz, yalnız anahtarlı özeti tutulur.
- Silme panelden tek işlemdir. Borç, ödeme ve gider kayıtları daire numarası ve tutarla kalır; hesap doğru kalmak zorundadır.
- Saklama süresi iki yıldır; süresi dolan metinler, başlıklar ve gönderen bilgileri her gün silinir.
- Dil modeli açıksa mesaj metni sağlayıcıya gider; telefon, e-posta, IBAN, kimlik numarası ve sakin adları önce maskelenir. Aydınlatma metni bunu yazar. `NOBETCI_LLM=offline` ile hiçbir şey dışarı çıkmaz.
- **Yedekler:** silme yalnız çalışan veritabanını kapsar. Yedek tutuyorsanız yedeklerin de bir saklama süresi olmalı.

## 7. Kalan risk

- **Kaçan acil durum.** Dolaylı anlatımların hepsi yakalanmaz: hiç görülmemiş kümede 80 acil mesajın 78'i yakalandı. Bu yüzden form, acil durumda 112'yi aramayı her zaman en üstte söyler ve sistem hiçbir yerde 112'nin yerine geçtiğini söylemez.
- **Dosyanın bütünüyle eskisiyle değiştirilmesi.** Eski bir kopya kendi içinde tutarlıdır; bunu ancak dışarıdaki özet gösterir (uygulama günlüğü, basılı rapor, karar defteri).
- **Yönetici ile denetçinin anlaşması.** İkinci onay iki kişinin aynı anda kötü niyetli olmasına karşı koruma sağlamaz; kayıt kalır.
- **Alışılmadık adların maskelenmemesi.** Sakin listesinde olmayan ve "Bey/Hanım" ile anılmayan bir ad sağlayıcıya gidebilir.
- Bu inceleme insan sızma testinin yerine geçmez.
