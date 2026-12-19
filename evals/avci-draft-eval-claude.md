# AVCI.NET taslak değerlendirmesi

48 bench sitesi × 2 kanal. Model zinciri: claude. Bulgular statik denetimden, çizilmiş sayılarak (taslak katmanını sınamak için).

| Ölçüt | Sonuç | Hedef |
|---|---|---|
| Taslak kural uyumu | **100.0 %** (82/82) | %100 |
| Bağsız iddia | **0** | 0 |
| Modelin yazdığı (ilk ya da düzeltilmiş) | 82 | — |
| Şablona düşen | 0 | — |
| Reddedilip geri gönderilen model yanıtı | 65 | — |
| Taslak yazılmayan (bakım, kanıtlı eksik yok) | 14 | — |
| p95 süre | 24921 ms | — |

Filtrenin en sık reddettiği şeyler:

- bağsız iddia: 64
- eksikler tek tek sayılmaz: 51
- izin verilmeyen sayı: 3
- metin 5 nokta diyor, bağlı bulgu 2: 3
- metin 6 nokta diyor, bağlı bulgu 2: 2
- metin 3 nokta diyor, bağlı bulgu 2: 1
- yasak ifade: 1

Örnek model taslağı (s02, claude-sonnet-5-5):

```
Konu: Kuaför siteniz için küçük bir iyileştirme fikri

Merhaba,

Adım Deniz Örnekçi, web tasarımcısıyım. Bayan kuaförleri ve güzellik salonları için web siteleri hazırlıyorum.

Sitenize göz atma fırsatım oldu ve altı noktada iyileştirme alanı gördüm. Bunların arasında online randevu ve WhatsApp ile iletişim var; müşterilerinizin size ulaşmasını kolaylaştırabilecek başlıklar. Diğer noktaları görüşmemizde paylaşmak isterim.

Uygun olursanız kısa bir görüşmede bunları konuşabiliriz. Çalışmalarıma buradan bakabilirsiniz: https://tasarim.example/isler
Paketlerimi de şurada bulabilirsiniz: https://tasarim.example/paketler

Zaman ayırıp okuduğunuz için teşekkür ederim. Size uygun bir zamanda dönüş yapmanızı beklerim.

Saygılarımla,
Deniz Örnekçi, web tasarımcısı
deniz@tasarim.example
0555 000 00 00

Bu tür mesajlar almak istemiyorsanız "İSTEMİYORUM" yazmanız yeterli; listemizden hemen çıkarırım.
```
