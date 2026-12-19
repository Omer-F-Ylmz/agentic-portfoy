# AVCI.NET dedektör bench'i

40 sentetik site (`bench/avci-sites`, üretici `tools/avci_fixtures.py`), 14 dedektör, 560 hücre (484 puanlanan, 76 sektöre uymayan). Süre 439 ms.

| Ölçüt | Sonuç | Hedef |
|---|---|---|
| Yanlış yokluk iddiası | **0** | 0 |
| Doğruluk | **100.0 %** (560/560) | ≥ %98 |
| Yokluk recall | 100.0 % (167/167) | ≥ %95 |
| Yanlış var iddiası | 0 | — |
| Beklenen Unknown (kanıtla karar verilemez) | 69 | — |

| Dedektör | Var | Yok | Bilinmiyor | Hata |
|---|---|---|---|---|
| maintenance | 4 | 35 | 1 | 0 |
| https | 37 | 2 | 1 | 0 |
| mobile | 38 | 1 | 1 | 0 |
| seo-basics | 34 | 1 | 5 | 0 |
| local-schema | 3 | 31 | 6 | 0 |
| analytics | 14 | 19 | 7 | 0 |
| booking | 6 | 11 | 9 | 0 |
| contact | 32 | 1 | 7 | 0 |
| whatsapp | 5 | 27 | 8 | 0 |
| social | 3 | 29 | 8 | 0 |
| menu-catalog | 5 | 2 | 3 | 0 |
| ecommerce | 5 | 2 | 1 | 0 |
| performance | 38 | 1 | 1 | 0 |
| freshness | 24 | 5 | 11 | 0 |

