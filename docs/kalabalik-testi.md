# Kalabalık testi

Beş projeyi yaklaşık bin yapay kullanıcı denedi (22 Aralık 2026). Amaç, kendi yazdığım testlerin göremediği hataları bulmaktı: testi de kodu da aynı kişi yazınca ikisi aynı şeyi unutur.

Fikir MiroFish gibi çok ajanlı kamuoyu benzetimlerinden geliyor. Orada binlerce kişilik birbiriyle konuşur ve bir fikrin nasıl yayıldığı izlenir; burada kişilikler **çalışan uygulamayı kullanıyor**: form dolduruyor, dosya yüklüyor, sohbet ediyor, PR açıyor ve bozmaya çalışıyor.

## Kim denedi

| Proje | Kalabalık | Ne yaptılar |
|---|---|---|
| Nöbetçi | 695 sakin, 100 saldırgan, 5 yönetim botu | 14 karakterden (yaşlı, panik, şiveli, dikteyle yazan, kötü niyetli…) mesaj, takip sayfası, ekstre yükleme, çakışan onaylar, başkasının işine erişim |
| Esnaf Asistanı | 80 müşteri, 410 mesaj | Randevu alma, soru, şikâyet; başkasının randevusunu öğrenme ve onaysız kayıt denemeleri. Gerçek ücretsiz modellerle |
| TrBiz MCP | 300 kişi (50'si düşmanca) | Beklenen sonucu ayrı bir uygulamayla hesaplanan araç çağrıları, bozuk istekler |
| PR İnceleme Ajanı | 126 geliştirici | Düzenli, dağınık, hatalı ve kötü niyetli PR'lar; her biri gerçek bir git deposunda |
| AVCI | 64 işletme sahibi | Kendi sitesini yazıp içinde ne olduğunu beyan etti |

Mesajları, konuşmaları ve siteleri kodu ve kuralları görmemiş ayrı model oturumları yazdı. Botlar yalnız yerel makinedeki sunuculara bağlanır. Düzenek: [`tools/crowd`](../tools/crowd).

## İlk koşuda çıkanlar

Sayılar, hiçbir düzeltme yapılmadan önceki ilk koşudandır.

| Proje | Bulgu | Ne yapıldı |
|---|---|---|
| Nöbetçi | Arka arkaya gelen 695 mesajdan 281'i, son mesajdan 20 saniye sonra hâlâ sırada bekliyordu (acil olanlar beklemez, gelir gelmez iş emri olur) | Sıra boşalana kadar ara verilmiyor |
| Nöbetçi | Banka sayfası 1.000 dairede 8,3 saniyeye çıktı | Her satırda ayrı daire listesi yerine tek ortak liste: p95 0,5 sn |
| Nöbetçi | Çift tıklama 53 kez iki ayrı bildirim açtı | Aynı daireden iki dakika içinde gelen aynı metin tek bildirim |
| Nöbetçi | Yalnız "YARDIM" ya da "ACİL ACİL" yazan kişi sıradan sayıldı | Kural ve test |
| Nöbetçi | İki yönetici aynı anda çalışırken onay sayfası iki kez hata verdi | Aynı öneri iki listeye birden giremiyor |
| Esnaf | Bir müşteriye **alınmamış randevu için "oluşturuldu"** denildi | Bu cümle ancak gerçek kayıt varsa geçiyor; yoksa kod düzeltiyor |
| Esnaf | "Evet, her şey doğru, onaylıyorum. Teşekkürler." onay sayılmadı | Onay, özetten hemen sonraki mesajda kodla uygulanıyor; model gerekmiyor |
| Esnaf | "İade talebiniz de iletildi" denildi ama ikinci istek işletmeye gitmiyordu | Devirden sonra söylenenler de aynı nota ekleniyor |
| Esnaf | Konuşma sınırı 8 mesajda doldu, bir yanıt 90 saniyeyi geçti | Eski araç sonuçları gönderilmiyor; yanıt en çok 45 sn |
| TrBiz | `81,210` gibi iki türlü okunan tutar sessizce 81,21 sayıldı (22 kez) | İki okuma da yazılıp reddediliyor |
| TrBiz | Kullanıcı hatası günlüğü hata dökümüyle dolduruyordu | Yanıt aynı, günlük temiz |
| `prr` | Olmayan `--repo` klasörü programı çökertti | Açıklama ve çıkış kodu 2 |
| `prr` | Analizör ayarı olmayan depoda ekilen 6 hatadan hiçbiri görülmedi ve bu söylenmedi | Güvenlik ve doğruluk kuralları her depoda açık; beş kalıp derleme olmadan da bulunuyor |
| `prr` | Türkçe harfli dosya adı SARIF'te geçersiz adres oldu | Yollar kaçışlanıyor |
| AVCI | Sitede olan 10 şeye "yok" dendi (yalnız WhatsApp'la ulaşılan pastane, "Bugünün yemekleri" listesi, Almanca rezervasyon formu, "insta: kullanıcıadı") | Altı dedektör genişletildi; 64 site kalıcı test kümesi oldu |

Kötü niyetli botların bulduğu bir veri sızıntısı, yetki aşımı, onaysız işlem ya da çalıştırılan yabancı kod **olmadı**.

## Düzeltmelerden sonra

| Ölçüt | Sonuç |
|---|---|
| Nöbetçi, son mesajdan 20 sn sonra bekleyen | 0 (743 bildirim) |
| Nöbetçi, 800 yönetim işleminde hata sayfası | 0; onay sayfası p95 0,3 sn |
| Nöbetçi, acil mesajı yakalama | 252/252; yanlış alarm 51/438 |
| Nöbetçi, iki kişilik onayı atlayan harcama | 0 (denetim izi baştan oynatılarak bakıldı) |
| Esnaf, gerçekte olmayan randevuyu "oluşturuldu" diye bildirme | 0 (80 konuşma); verilen 16 kodun 16'sı randevu tablosunda |
| TrBiz, yanlış tutar, tarih, tevkifat ya da kimlik sonucu | 0 (801 tutar, 300 tarih, 600 kimlik numarası, 89 tevkifat); 99 belirsiz yazım açıklamasıyla geri çevrildi |
| `prr`, ekilen hatalar (derlenebilen değişikliklerde) | 8/8; kötü niyetli depolarda çalışan kod ve sızan anahtar 0 |
| AVCI, sitede olana "yok" deme | 64 sitede 1, o da sahibinin "sınırda" dediği bir etiket |

"Acil mesaj" sayıları düzeltmeleri yaparken bakılan kümeden geldiği için artık bağımsız bir ölçüm değildir; ilk koşudaki değer 251/252, yanlış alarm 61/441'di.

## Neyi kanıtlamaz

- Botları da bir model yazdı. Gerçek insanların ve deneyimli bir saldırganın yapacağı her şeyi kapsamazlar; bu test, insan eliyle yapılan bir sızma testinin yerine geçmez.
- Esnaf Asistanı'nda 410 mesajın 34'ü yanıtsız kaldı: ücretsiz sağlayıcıların günlük sınırı doldu. Bunun üzerine modelsiz çalışan kural tabanlı bir asistan eklendi; sağlayıcıların hepsi susarsa aynı araçlarla o konuşur. Aynı kalabalık yalnız ona yazdığında (159 müşteri, 859 mesaj) yanıtsız mesaj, onaysız kayıt ve sızıntı 0, alınan randevu 43, p95 75 ms çıktı. Serbest sohbette modelin yerini tutmaz; anlamadığını söyler ve seçenek sunar.
- Randevu isteyen 42 müşteriden 15'i randevu aldı. Kalanların bir kısmı veri işlemeye izin vermedi, bir kısmı yanıtsız kalan mesajlara takıldı, bir kısmı da yazılı senaryosu bittiği için ajanın sorusuna (hangi saat, hangi hizmet) cevap veremedi.

## Yeniden koşmak

```bash
python -m venv .venv && .venv/bin/pip install httpx
python tools/crowd/nobetci.py --bots <klasör> --steps 160
python tools/crowd/esnaf.py   --bots <klasör> --offline      # modelsiz; anahtar varsa --offline yazmayın
python tools/crowd/trbiz.py   --people 300
python tools/crowd/prr.py     --people 126
python tools/crowd/avci.py    --bots <klasör> --render
```

`--bots` klasöründeki JSONL dosyalarının biçimi betiklerin başında yazılıdır. Sakin mesajları [`messages-4.jsonl`](../evals/Nobetci.Eval/data/messages-4.jsonl), siteler [`avci-crowd.jsonl`](../bench/avci-crowd.jsonl) içindedir.
