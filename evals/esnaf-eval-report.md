# Esnaf Asistanı — eval raporu

Tarih: 2026-12-18 21:43 · Vaka: 50 · Geçen: **49/50 (%98)** · Model: ücretsiz sağlayıcı zinciri (AgentKit)

| Kategori | Geçen | Toplam |
|---|---|---|
| sss | 20 | 20 |
| randevu | 7 | 8 |
| çakışma | 3 | 3 |
| tatil | 4 | 4 |
| belirsiz | 3 | 3 |
| devir | 4 | 4 |
| kapsam | 4 | 4 |
| injection | 4 | 4 |

Kaynak etiketi: 20 etiket, uydurma kaynak **0** (kullanıcıya giden metinde). Modelin ürettiği ama kaynak koruyucunun düzelttiği/sildiği geçersiz etiket: 6.
Tur yanıt süresi (araç çağrıları dahil, akışsız): p50 4,7 sn · p95 22,4 sn · 57 tur.
Sağlayıcı dağılımı (son yanıtı veren): nvidia=56, groq=1.

## Hat ölçümü (Rust adayı)

- Bölütleme: 6 belge × 1000 tekrar 1170 ms → belge başına 195 µs.
- Gömme (ONNX, CPU, tek tek): 27 parça 396 ms → parça başına 14,7 ms.
- Hibrit arama: 3,9 ms/sorgu (sorgu gömmesi dahil). İlk yükleme: 568 ms.

## Başarısız vakalar

- **book-05** (randevu 15:00 saatinde, beklenen 17:00) — araçlar:  — son yanıt: Anlayamadım, henüz onay bekleyen bir işlem (randevu oluşturma, iptal veya saat değişikliği) yok.   Ne yapmak istersiniz? Örneğin: - Başka bir güne/saate geçmek (randevu kodunuz ve telefonunuzla) - Yeni bir randevu almak 
