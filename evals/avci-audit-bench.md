# AVCI.NET dedektör bench'i

48 sentetik site (`bench/avci-sites`, üretici `tools/avci_fixtures.py`), 14 dedektör, site başına 14 hücre. 8 site özelliklerini yalnız JavaScript ile ekliyor (s41–s48).

"Gerçeğe göre yanlış yokluk": sitede gerçekte (çizilmiş sayfada) olan ya da kanıtla karar verilemeyen bir şeye "yok" demek. Teklif hattında bu sayı 0 olmak zorunda; ham statik katmanda JavaScript ile eklenen özellikler yüzünden 0 değil, bu yüzden teklif hattı onu tek başına kullanmıyor.

| Mod | Gerçeğe göre yanlış yokluk | Doğruluk (kendi beklentisine göre) | Yokluk recall (gerçeğe göre) | Süre |
|---|---|---|---|---|
| Statik Auditor (ham katman, teklife gitmez) | **12** | 100.0 % (672/672) | 99.5 % (199/200) | 601 ms |
| Teklif hattı, tarayıcı yok | **0** | 100.0 % (672/672) | 43.0 % (86/200) | 82 ms |
| Teklif hattı, Chromium ile çizilmiş | **0** | 100.0 % (672/672) | 100.0 % (200/200) | 26311 ms |
