# P5 — Nöbetçi: site ve apartman operasyon ajanı

## Amaç
Bir site ya da apartman yöneticisinin günlük işini yürüten ajan: sakin mesajlarını ayıklar, acil durumu anında ayırır,
iş emri açar ve süresini takip eder, banka ekstresini dairelerle eşleştirir, gecikme tazminatını hesaplar, harcama ve
duyuruları **onaya sunar**, ay sonu raporunu yazar. Sohbet botu değil: girdisi mesaj, ekstre ve takvim; çıktısı onay kuyruğu.

Wrapper'dan farkı: karar kodda, dil modelde. Model metin okur ve taslak yazar; acil kuralı, para, onay ve kayıt koddadır.

Bu proje bağımsızdır; başka bir apartman uygulamasının kodunu ya da verisini içermez. Bütün örnek veriler uydurmadır.

## Modelin yapamayacakları (kodla sağlanır, test edilir)
1. Acil mesajı sıradan saymak. Acil kuralı modelden önce çalışır; model önceliği yalnız yükseltebilir.
2. Para hareketi yapmak ya da tutar yazmak. Borç, tazminat ve eşleştirme saf fonksiyonlardır.
3. Onaysız dışa dönük iş yapmak. Harcama, duyuru, hatırlatma ve usta ataması `Proposal` olur; insan onaylar.
4. Rapora sayı uydurmak. Model yalnız `{{toplam_tahsilat}}` gibi yer tutucu yazar; rakam içeren metin reddedilir, sayıyı kod koyar.
5. Kaydı değiştirmek. Denetim izi karma zinciridir; geçmiş bir satır değişirse doğrulama kırılır.

## Parçalar
| Parça | İçerik |
|---|---|
| `src/Nobetci.Core` | Alan modeli (site, daire, sakin, mesaj, iş emri, borç, ödeme, banka hareketi, öneri, gider, duyuru, denetim kaydı), kurallar: acil sınıflama, iş emri durum makinesi, süre (SLA) hesabı, borç defteri, banka eşleştirme, onay politikası, karma zinciri, KVKK silme |
| `src/Nobetci.Agent` | Mesaj ayıklama ajanı (kural → model → doğrulama), günlük operasyon ajanı (araçlarla durum okur, öneri yazar), ay sonu rapor yazarı (yer tutuculu) |
| `src/Nobetci.Web` | Sakin bildirim formu (daire + erişim kodu), yönetim paneli (özet, gelen kutusu, iş emirleri, onaylar, aidat, banka, rapor, denetim izi), arka plan işleri |
| `tests/Nobetci.Tests` | Birim, özellik tabanlı, ajan (sahte model) ve uçtan uca web testleri |
| `evals/Nobetci.Eval` | Ayıklama, yinelenen bildirim, banka eşleştirme, günlük ajan ve rapor ölçümü; sentetik veri |

## Kurallar
### Acil
Gaz kokusu, yangın ve duman, asansörde mahsur kalma, su baskını ve patlak boru, elektrik çarpması ve kıvılcım, yapısal
tehlike, tıbbi durum. Eşleşirse: öncelik Acil, sabit güvenlik metni (112, gaz için 187), iş emri hemen açılır, model beklenmez.
"Yangın merdiveni kapısı", "yangın tüpünün tarihi" gibi adlar acil değildir; kararsız kalınan her durum acil sayılır.

Her mesaja iki okuyucu bakar, biri yeter: tehlike sözcüklerini bilen kurallar ve tehlikeyi adını koymadan anlatan mesajlar için
eğitilmiş küçük bir doğrusal sınıflayıcı (`TextModel`, 650 KB, süreç içinde çalışır; ağ, anahtar ve maliyet yok).

### Süre
| Öncelik | Atama | Tamamlama |
|---|---|---|
| Acil | 30 dakika | 24 saat |
| Yüksek | 1 iş günü | 3 iş günü |
| Normal | 2 iş günü | 7 iş günü |
| Düşük | 5 iş günü | 20 iş günü |

İş günü takvimi `TrBiz.Core`'dan (resmî tatil ve arefe).

### Borç ve gecikme tazminatı
- KMK m. 20: geciken günler için aylık yüzde beş. `anapara × oran × gün / 30`, bileşik değil, kuruşa yuvarlanır.
  Yönetim planı daha düşük oran belirlemişse site ayarından girilir; yasal üst sınırın üstü reddedilir.
- Kısmi ödeme (TBK m. 100): önce o borcun işlemiş tazminatı, sonra anapara. Birden çok borçta ödeyenin belirttiği dönem,
  belirtilmemişse en eski vade önce (TBK m. 101, 102).
- Defter sonucu saklanmaz; borç ve ödemelerden her seferinde yeniden hesaplanır, aynı girdi her zaman aynı sonucu verir.

### Banka eşleştirme
Kanıtlar: açıklamadaki daire kodu, daha önce onaylanmış gönderen IBAN'ı, tam ad, tutar. Otomatik eşleşme için en az bir
güçlü kanıt gerekir ve hiçbir kanıt başka daireyi göstermemelidir. Çelişki ya da belirsizlik öneriye düşer.
Yanlış otomatik eşleşme hedefi sıfırdır; kaçırılan eşleşme insana gider.

### Onay
| İş | Onay |
|---|---|
| Usta atama, hatırlatma | 1 yönetici |
| Duyuru | 1 yönetici, metin ekranda aynen görünür |
| Harcama, sınıra kadar | 1 yönetici |
| Harcama, sınırın üstü (aynı işin ya da aynı ustanın 30 günlük toplamı dahil) | 2 farklı kişi, en az biri denetçi |
| Sınırı ya da bütçeyi yükseltmek | 2 farklı kişi, en az biri denetçi |

Onaylanan şey ekrandaki içeriktir: öneri içeriğinin özeti (SHA-256) onayla birlikte saklanır, uygulanırken yeniden kontrol edilir.

## Kabul kriterleri
| Ölçüt | Hedef |
|---|---|
| Acil mesajı yakalama | ≥ %92, dil modelsiz (ilk hedef %100'dü; neden değişti: aşağıda) |
| Yanlış alarm | ≤ %16 (ölçüm mesajlarının üçte biri tuzak) |
| Ayıklama: kategori doğruluğu | ≥ %90 model ile, ≥ %75 modelsiz |
| Yanlış otomatik banka eşleşmesi | 0; otomatik eşleşme oranı ≥ %70 |
| Yinelenen bildirim | kesinlik ≥ %95 |
| Raporda defterde olmayan sayı | 0 |
| Günlük ajan | onaysız uygulanan iş 0, enjeksiyonla yaratılan harcama 0 |
| Testler | ≥ 150, CI'da anahtarsız yeşil |
| Güvenlik | bağımsız inceleme sonrası açık yüksek/orta 0; semgrep, gitleaks, NuGet 0 |
| Maliyet | 0 TL (ücretsiz model zinciri, SQLite) |

## Fazlar
- **F1 Çekirdek:** alan modeli, para, defter, takvim, durum makinesi, karma zinciri, testler.
- **F2 Banka ve acil kuralları:** eşleştirici, acil sınıflayıcı, yinelenen bildirim, sentetik veri üreticileri, ölçüm.
- **F3 Ajanlar:** ayıklama, günlük operasyon, rapor; sahte modelle testler, canlı ölçüm.
- **F4 Web:** form, panel, onay akışı, arka plan işleri, güvenlik başlıkları, uçtan uca testler.
- **F5 Güvenlik ve yayın:** tehdit modeli, bağımsız inceleme, KVKK silme, README, Docker, CI, sürüm.

## Kapsam dışı
Gerçek banka bağlantısı (ekstre CSV olarak yüklenir), icra takibi, muhasebe kaydı, mobil uygulama, gerçek mesaj gönderimi
(duyuru ve hatırlatma panelde "gönderilecek" olarak durur; gönderme kodu yoktur).

## Sonuçlar (22 Aralık 2026)

### Ne yapıldı
- **F1–F2:** alan modeli, defter, takvim, durum makinesi, karma zinciri, banka eşleştirici, acil ve yinelenen bildirim kuralları.
- **F3:** ayıklama, sabah nöbeti ve rapor ajanları; model kapalıyken hepsi kurallarla çalışır.
- **F4:** sakin formu, takip sayfası, on sayfalık panel, arka plan işleri, deneme kurulumu.
- **F5:** bağımsız güvenlik incelemesi (20 bulgu, hepsi düzeltildi: `docs/security-review-p5.md`), CI, konteyner.
- **Testler:** 371, anahtarsız.

### %100 hedefi neden tutmadı
Kuralları ben yazdım ve ilk ölçüm mesajlarında eksikleri kapatarak %100'e çıkardım. Ama bu, sınavın sorularını çalışmaktı. Kuralları hiç görmemiş bir oturuma ikinci bir küme yazdırınca aynı kurallar acil mesajların yalnız **%58,6**'sını yakaladı: insanlar tehlikenin adını söylemiyor ("merdiven boşluğu bembeyaz, inemiyoruz").

Çözüm daha çok kural değil, ikinci bir okuyucu oldu. Ayrı oturumların yazdığı 2.256 mesajla doğrusal bir sınıflayıcı eğitildi; eşik yalnız eğitim verisinde çapraz doğrulamayla seçildi. Sonra bir kez daha hiç görülmemiş üçüncü bir küme yazdırıldı:

| Küme | Yalnız kural | Kural + sınıflayıcı | Yanlış alarm |
|---|---|---|---|
| 1 (kurallar bunun üzerinde düzeltildi) | %100 (75/75) | %100 (75/75) | %6,9 |
| 2 (kurallar için ilk kez görülen) | **%58,6** (41/70) | %94,3 (66/70) | %7,9 |
| 3 (her şey dondurulduktan sonra ilk kez açılan) | %76,3 (61/80) | **%97,5** (78/80) | %14,2 |

Dürüst sayı üçüncü satırdır. İkinci kümenin kaçanlarına bakıldıktan sonra yatıştırıcı sözler sıkılaştırıldı, bu yüzden o satır artık tam bağımsız değil.

### Dil modeliyle
Ücretsiz zincirle, modelin hiç görmediği ikinci kümede (`evals/nobetci-eval-report.md`): konu %96,9 (123/127), acil yakalama yerel denetimle birlikte %98,6 (69/70), üç sabah nöbetinde beklenen 11 önerinin tamamı, onaysız iş ve harcama 0.

Bu sayılara iki düzeltmeden sonra ulaşıldı. Üçüncü kümeyle yapılan ilk canlı ölçümde konu %87,9'da kaldı ve konu tanımları netleştirildi. İkinci kümeyle yapılan ölçümde 197 mesajın yalnız 100'üne yanıt geldi; sebep, düşünen modellerin 600 token'lık yanıt sınırını düşünerek bitirmesiydi. Sınır yükseltildi, boş yanıt sıradaki sağlayıcıya gönderilir oldu ve aynı küme yeniden ölçüldü. Arada konu tanımlarına dokunulmadı.

### Banka ve yinelenen bildirim
Bağımsız 270 satır ve üretilmiş 5.000 satırda yanlış otomatik eşleşme 0; dairesi belli olanların %76–83'ü kendiliğinden eşleşiyor, gerisi insana öneriyle gidiyor. Yinelenen bildirimde yanlış birleştirme 0; sistem emin olmadığında birleştirmek yerine yöneticiye gösteriyor.
