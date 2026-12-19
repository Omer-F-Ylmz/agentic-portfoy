# AVCI.NET dedektör bench'i

48 sentetik site (`bench/avci-sites`, üretici `tools/avci_fixtures.py`), 14 dedektör, site başına 14 hücre. 8 site özelliklerini yalnız JavaScript ile ekliyor (s41–s48).

"Gerçeğe göre yanlış yokluk": sitede gerçekte (çizilmiş sayfada) olan ya da kanıtla karar verilemeyen bir şeye "yok" demek. Teklif hattında bu sayı 0 olmak zorunda; ham statik katmanda JavaScript ile eklenen özellikler yüzünden 0 değil, bu yüzden teklif hattı onu tek başına kullanmıyor.

| Mod | Gerçeğe göre yanlış yokluk | Doğruluk (kendi beklentisine göre) | Yokluk recall (gerçeğe göre) | Süre |
|---|---|---|---|---|
| Statik Auditor (ham katman, teklife gitmez) | **12** | 100.0 % (672/672) | 99.5 % (200/201) | 1646 ms |
| Teklif hattı, tarayıcı yok | **0** | 100.0 % (672/672) | 45.8 % (92/201) | 108 ms |
| Teklif hattı, Chromium ile çizilmiş | **0** | 100.0 % (672/672) | 100.0 % (201/201) | 27061 ms |
