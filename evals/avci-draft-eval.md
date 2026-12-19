# AVCI.NET taslak değerlendirmesi

48 bench sitesi × 2 kanal. Model zinciri: groq → mistral → nvidia → groq-small → gemini → openrouter. Bulgular statik denetimden, çizilmiş sayılarak (taslak katmanını sınamak için).

| Ölçüt | Sonuç | Hedef |
|---|---|---|
| Taslak kural uyumu | **100.0 %** (82/82) | %100 |
| Bağsız iddia | **0** | 0 |
| Modelin yazdığı (ilk ya da düzeltilmiş) | 67 | — |
| Şablona düşen | 15 | — |
| Reddedilip geri gönderilen model yanıtı | 84 | — |
| Taslak yazılmayan (bakım, kanıtlı eksik yok) | 14 | — |
| p95 süre | 61289 ms | — |

Filtrenin en sık reddettiği şeyler:

- bağsız iddia: 30
- önce tanıtım: 27
- yanıt JSON değil ya da alanlar eksik: 19
- eksikler tek tek sayılmaz: 14
- ret satırı yok ya da değiştirilmiş: 6
- WhatsApp 600 karakteri geçiyor (607): 2
- metin 2 nokta diyor, bağlı bulgu 3: 2
- 'https: 1
- WhatsApp 600 karakteri geçiyor (626): 1
- gönderen adı yok: 1

Örnek model taslağı (s02, private/nvidia/nemotron-3.5-super-120b-a12b):

```
Konu: Sitenizde iyileştirme alanı gördüm - Deniz Örnekçi

Merhaba,
Ben Deniz Örnekçi, web tasarımcısıyım. Sitenizde altı noktada iyileştirme alanı gördüm. Bu alanların arasında online randevu ve WhatsApp iletişim gibi kullanıcı deneyimini doğrudan etkileyen konular da bulunabilir. Çalışmalarımı https://tasarim.example/isler adresinden, hizmet paketlerimi ise https://tasarim.example/paketler adresinden inceleyebilirsiniz. Kısa bir görüşme yaparak nasıl ilerleyebileceğimizi konuşmak isterim.

Deniz Örnekçi, web tasarımcısı, deniz@tasarim.example, 0555 000 00 00

Bu tür mesajlar almak istemiyorsanız "İSTEMİYORUM" yazmanız yeterli; listemizden hemen çıkarırım.
```
