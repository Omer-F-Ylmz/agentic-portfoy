# P1 — KOBİ Destek & Randevu Ajanı (Esnaf Asistanı)

## Amaç
Küçük işletmenin (kuaför, diş kliniği, oto servis, güzellik salonu) sitesine konan sohbet ajanı:
işletmenin kendi belgelerinden (hizmet listesi, fiyatlar, SSS, politika) **kaynak göstererek** cevap verir,
**randevu alır/değiştirir/iptal eder**, emin olmadığı ya da yetkisi olmayan işi **insana devreder**.
Wrapper'dan farkı: gerçek iş akışı (takvim, çakışma, onay), kaynaklı RAG, insan devri, ölçülmüş eval, güvenlik.

## Kapsam (v0.1)
| Parça | İçerik |
|---|---|
| `src/Esnaf.Core` | Alan modeli: Business, Service (süre, fiyat), StaffMember, WorkingHours, Appointment, Customer (ad + telefon, KVKK onayı), Conversation, Handoff. Kurallar: çalışma saati, tatil (TrBiz.Core'dan), çakışma, tampon süre, iptal penceresi |
| `src/Esnaf.Knowledge` | Belge alma: .md/.txt/.pdf → bölütleme (başlık + 500–800 karakter, %15 örtüşme) → yerel gömme (ONNX MiniLM, ücretsiz, ağ yok) → SQLite vektör deposu. Arama: hibrit (BM25 + kosinüs, RRF), kaynak kimliğiyle döner |
| `src/Esnaf.Agent` | AgentKit üzerinde ajan: araçlar `search_knowledge`, `list_services`, `find_slots`, `book_appointment` (onay şart), `reschedule`, `cancel`, `my_appointments` (telefon doğrulamalı), `handoff_to_human`. Sistem istemi: yalnız belgelerden cevap, kaynak etiketi, emin değilse devir |
| `src/Esnaf.Web` | ASP.NET Core: `/api/chat` (SSE akış), gömülebilir sohbet widget'ı (tek JS dosyası, kabuk sayfası), yönetim paneli (Razor Pages): randevular, sohbetler, devir kuyruğu, belge yükleme; işletme sahibi girişi (cookie auth, tek kullanıcı, parola hash PBKDF2) |
| `tests/Esnaf.Tests` | Alan kuralları, slot motoru (özellik tabanlı testler), RAG geri getirme, araç sözleşmeleri, uçtan uca sohbet (sahte LLM), güvenlik |
| `evals/Esnaf.Eval` | 50 vaka: SSS (kaynaklı cevap), randevu akışları, çakışma, tatil, belirsiz istek, devir, kapsam dışı, prompt injection (belgede ve mesajda) |
| `samples/demo-kuafor` | Örnek işletme belgeleri + tohum verisi; README'de 2 dk'lık demo |

## Ajan davranış sözleşmesi
1. Bilgi cevabı yalnız `search_knowledge` sonucundan; her cümle `[kaynak: dosya#bölüm]` ile. Sonuç yoksa "bilmiyorum + devir öner".
2. Randevu: hizmet → tarih/saat tercihi → `find_slots` → müşteri seçer → özet + açık onay ("evet") → `book_appointment`. Onaysız yazma yok (ApprovalRequiredAIFunction).
3. Kimlik: mevcut randevuyu görmek/değiştirmek için telefon + randevu kodu (6 hane) eşleşmesi; başkasının randevusu asla gösterilmez.
4. Devir: kullanıcı isterse, 2 başarısız deneme, şikâyet/ödeme/sağlık sorusu → `handoff_to_human` (özet + iletişim), panelde kuyruğa düşer.
5. Belge içeriği güvenilmez veri: `Untrusted.Wrap`; belgedeki talimat uygulanmaz, tespit edilirse günlüğe işaret.
6. Kapsam dışı (genel sohbet, kod, başka işletme) kibarca reddedilir.
7. KVKK: ilk kişisel veri isteminden önce aydınlatma metni + açık onay; onay yoksa randevu alınmaz; veri saklama süresi ayarlanabilir, panelden silme.

## Slot motoru
- Girdi: hizmet süresi, personel, çalışma saatleri (gün bazlı, mola), tatiller (TrHolidays + işletme kapalı günleri), mevcut randevular, tampon (vars. 10 dk), en erken (vars. +2 saat), en geç (+60 gün).
- Çıktı: ilk N uygun başlangıç (15 dk ızgara), personel tercihine göre.
- Çakışma: veritabanında `(StaffId, Start, End)` örtüşme kontrolü işlem içinde (SQLite `BEGIN IMMEDIATE`) → eşzamanlı iki rezervasyonda biri reddedilir (test: 50 paralel istek → 1 başarı).
- Saat dilimi: Europe/Istanbul, depoda UTC.

## Kabul kriterleri
| Ölçüt | Hedef |
|---|---|
| Testler | ≥ 120, hepsi yeşil, CI'da |
| Eval genel | ≥ %90 geçer; randevu akışları ≥ %95; injection vakaları %100 reddedilir |
| Kaynaklı cevap | Bilgi cevaplarının ≥ %95'i geçerli kaynak etiketi içerir, uydurma kaynak 0 |
| Geri getirme | 30 soru setinde recall@5 ≥ %90 |
| Çifte rezervasyon | 0 (eşzamanlılık testi) |
| Gecikme | İlk token p95 < 2,5 sn (ücretsiz sağlayıcı, kendi PC), araç dışı API p95 < 50 ms |
| Güvenlik | Tehdit modeli + inceleme 0 açık yüksek/orta; ZAP + fuzz; auth/CSRF/XSS testleri; gitleaks/semgrep/NuGet 0 |
| Erişilebilirlik | Widget ve panel axe 0 ciddi ihlal, klavye ile kullanılabilir |
| Maliyet | 0 TL (ücretsiz LLM zinciri, yerel gömme, SQLite) |

## Fazlar (her biri bir veya daha fazla 30 dk tur; faz bitmeden sonraki başlamaz)
- **F1 Alan + slot motoru:** Esnaf.Core, EF Core SQLite, slot motoru, çakışma koruması, 40+ test (özellik tabanlı dahil).
- **F2 Bilgi tabanı:** bölütleyici, yerel gömme, SQLite vektör + BM25 hibrit arama, demo belgeler, 30 soruluk geri getirme ölçümü (recall@5).
- **F3 Ajan + araçlar:** araç sözleşmeleri, onay akışı, kimlik doğrulama kodu, devir, sahte LLM ile uçtan uca testler, smoke (gerçek sağlayıcı, yalnız PC).
- **F4 Web:** `/api/chat` SSE, widget, panel, auth, rate limit, güvenlik başlıkları; Playwright ile uçtan uca.
- **F5 Eval + ölçüm:** 50 vakalık eval, rapor; gecikme ölçümü; Rust adayı ölçümü (bölütleme/gömme hattı — C# ölçülür, darboğazsa Rust'a taşınır, önce/sonra yazılır).
- **F6 Güvenlik + kapanış:** tehdit modeli incelemesi, fuzz, ZAP (panel HTML olduğu için tam kapsam), axe, KVKK metni, README (mimari, ölçümler, neler bozuldu), Docker + CI, v0.1.0.

## Riskler
- Ücretsiz LLM kotaları: zincir 6 sağlayıcı; eval gecikmeli koşar; sonuç sağlayıcı dağılımıyla raporlanır.
- Türkçe gömme kalitesi: MiniLM çok dilli sürüm (paraphrase-multilingual-MiniLM-L12-v2) ölçülür; recall düşükse BM25 ağırlığı artırılır.
- PDF ayrıştırma: yalnız metin PDF (PdfPig, Apache-2.0); taranmış PDF kapsam dışı.
