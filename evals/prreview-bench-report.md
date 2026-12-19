# PrReview bench raporu

Her koşu en üste eklenir; eski koşular silinmez.



## Koşu 2026-12-19 03:16 UTC — canlı · analizör Build · commit 1fd1e7f

Model: AgentKit ücretsiz zinciri, sıcaklık 0.1 (nvidia×30) · 30 PR · eşleşme: aynı dosya, ±3 satır, aynı kategori

| Ölçüt | Sonuç | Hedef |
|---|---|---|
| Recall (kategori dahil) | **18/20 (%90)** | ≥ %70 |
| Recall (yalnız konum) | 19/20 (%95) | — |
| Precision (kategori dahil) | **18/20 (%90)** | ≥ %75 |
| Precision (yalnız konum) | 20/20 (%100) | — |
| Temiz PR'larda yanlış pozitif | **0** (10 PR) | ≤ 3 |
| Analizörün yakaladığı / yalnız ajanın yakaladığı | 4 / 14 | — |
| Hatayı kanıtlayan test (testlerden kaçan hatalarda) | 2/6 | — |
| Süre p50 / p95 | 49.4 / 180.0 sn | — |
| Token p50 / p95 / toplam | 13582 / 57007 / 601898 | — |
| Hata veren PR | 0 | 0 |

<details><summary>PR bazında</summary>

| PR | Beklenen | Tutulan (satır kategori kaynak) | Eşleşme | Testler | Token | Süre |
|---|---|---|---|---|---|---|
| B01 | 32 correctness | 32 correctness agent | 1/1 | — | 9062 | 31 sn |
| B02 | 9 correctness | 9 correctness agent | 1/1 | — | 13582 | 26 sn |
| B03 | 11 correctness | 11 correctness agent | 1/1 | — | 18071 | 33 sn |
| B04 | 9 null-safety | 9 null-safety analyzer | 1/1 | — | 6902 | 40 sn |
| B05 | 33 security | 33 security analyzer | 1/1 | — | 6266 | 49 sn |
| B06 | 63 security | 63 security agent | 1/1 | — | 18670 | 53 sn |
| B07 | 42 resource-leak | — | 0/1 | — | 11188 | 68 sn |
| B08 | 59 async | 59 async agent | 1/1 | — | 28307 | 114 sn |
| B09 | 59 async | 59 async agent | 1/1 | Unsafe, Unsafe, FailsOnHead, NoMutantKilled, Unsafe | 81530 | 180 sn |
| B10 | 23 concurrency | 21 concurrency agent | 1/1 | Regression | 31660 | 119 sn |
| B11 | 39 correctness | 39 null-safety+correctness agent | 1/1 | BugRevealing, BugRevealing | 30152 | 96 sn |
| B12 | 21 correctness | 21 correctness+error-handling agent | 1/1 | CompileError, BugRevealing | 36062 | 133 sn |
| B13 | 51 error-handling | 51 error-handling agent | 1/1 | — | 15485 | 36 sn |
| B14 | 26 correctness | 26 correctness agent | 1/1 | — | 12704 | 23 sn |
| B15 | 26 correctness | 26 api-contract+correctness agent | 1/1 | — | 7762 | 26 sn |
| B16 | 54 async | 54 error-handling+async analyzer+agent | 1/1 | — | 10269 | 70 sn |
| B17 | 43 error-handling | 43 correctness agent | 0/1 | BehaviorChange, BehaviorChange, FailsOnHead, Regression | 47623 | 135 sn |
| B18 | 35 correctness | 35 correctness agent | 1/1 | — | 6845 | 26 sn |
| B19 | 36 correctness | 36 correctness agent | 1/1 | — | 25772 | 40 sn |
| B20 | 60 security | 60 security analyzer; 59 null-safety agent | 1/1 | NoMutantKilled, FailsOnHead, NoMutantKilled, FailsOnHead, NoMutantKilled | 57007 | 218 sn |
| C01 | temiz | — | ✓ | — | 8945 | 54 sn |
| C02 | temiz | — | ✓ | — | 9832 | 24 sn |
| C03 | temiz | — | ✓ | — | 14830 | 65 sn |
| C04 | temiz | — | ✓ | — | 11199 | 60 sn |
| C05 | temiz | — | ✓ | — | 10333 | 44 sn |
| C06 | temiz | — | ✓ | — | 25260 | 45 sn |
| C07 | temiz | — | ✓ | — | 6041 | 29 sn |
| C08 | temiz | — | ✓ | — | 21259 | 97 sn |
| C09 | temiz | — | ✓ | — | 4920 | 32 sn |
| C10 | temiz | — | ✓ | — | 14360 | 54 sn |

</details>

## Koşu 2026-12-19 01:42 UTC — canlı · analizör Build · commit ccf3f4a

Model: AgentKit ücretsiz zinciri, sıcaklık 0.1 (groq×1, nvidia×26, groq-small×3) · 30 PR · eşleşme: aynı dosya, ±3 satır, aynı kategori

| Ölçüt | Sonuç | Hedef |
|---|---|---|
| Recall (kategori dahil) | **17/20 (%85)** | ≥ %70 |
| Recall (yalnız konum) | 18/20 (%90) | — |
| Precision (kategori dahil) | **17/20 (%85)** | ≥ %75 |
| Precision (yalnız konum) | 20/20 (%100) | — |
| Temiz PR'larda yanlış pozitif | **0** (10 PR) | ≤ 3 |
| Analizörün yakaladığı / yalnız ajanın yakaladığı | 2 / 15 | — |
| Hatayı kanıtlayan test (testlerden kaçan hatalarda) | 2/8 | — |
| Süre p50 / p95 | 40.2 / 226.7 sn | — |
| Token p50 / p95 / toplam | 14420 / 62512 / 614466 | — |
| Hata veren PR | 0 | 0 |

<details><summary>PR bazında</summary>

| PR | Beklenen | Tutulan (satır kategori kaynak) | Eşleşme | Testler | Token | Süre |
|---|---|---|---|---|---|---|
| B01 | 32 correctness | 32 correctness agent | 1/1 | — | 2813 | 9 sn |
| B02 | 9 correctness | 9 correctness agent | 1/1 | — | 12794 | 27 sn |
| B03 | 11 correctness | 11 correctness agent | 1/1 | — | 19799 | 28 sn |
| B04 | 9 null-safety | 9 null-safety agent | 1/1 | — | 9442 | 20 sn |
| B05 | 33 security | 33 security agent | 1/1 | — | 7836 | 27 sn |
| B06 | 63 security | — | 0/1 | — | 10601 | 58 sn |
| B07 | 42 resource-leak | 42 resource-leak agent | 1/1 | — | 9515 | 40 sn |
| B08 | 59 async | 59 async agent | 1/1 | Unsafe, NoMutantKilled, FailsOnHead, FailsOnHead | 32608 | 195 sn |
| B09 | 59 async | 59 async agent | 1/1 | FailsOnHead, FailsOnHead, NoMutantKilled, Unsafe, NoMutantKilled | 71576 | 227 sn |
| B10 | 23 concurrency | 21 concurrency agent | 1/1 | Regression | 33450 | 136 sn |
| B11 | 39 correctness | 39 null-safety agent; 39 correctness agent | 1/1 | BugRevealing | 25718 | 85 sn |
| B12 | 21 correctness | — | 0/1 | BugRevealing | 33173 | 146 sn |
| B13 | 51 error-handling | 51 error-handling agent | 1/1 | — | 17223 | 47 sn |
| B14 | 26 correctness | 26 correctness agent | 1/1 | — | 14806 | 31 sn |
| B15 | 26 correctness | 26 correctness agent | 1/1 | — | 10027 | 22 sn |
| B16 | 54 async | 54 api-contract agent; 54 async analyzer | 1/1 | Unsafe | 29150 | 135 sn |
| B17 | 43 error-handling | 43 correctness agent | 0/1 | BehaviorChange, Regression, Regression | 35573 | 128 sn |
| B18 | 35 correctness | 35 correctness agent | 1/1 | — | 14420 | 36 sn |
| B19 | 36 correctness | 36 correctness agent | 1/1 | — | 14894 | 35 sn |
| B20 | 60 security | 60 security analyzer | 1/1 | FailsOnHead, NoMutantKilled, NoMutantKilled, NoMutantKilled, FailsOnHead | 60668 | 256 sn |
| C01 | temiz | — | ✓ | — | 6694 | 37 sn |
| C02 | temiz | — | ✓ | — | 5984 | 26 sn |
| C03 | temiz | — | ✓ | — | 14503 | 62 sn |
| C04 | temiz | — | ✓ | — | 7611 | 32 sn |
| C05 | temiz | — | ✓ | — | 5112 | 24 sn |
| C06 | temiz | — | ✓ | — | 62512 | 48 sn |
| C07 | temiz | — | ✓ | — | 8967 | 41 sn |
| C08 | temiz | — | ✓ | — | 7495 | 52 sn |
| C09 | temiz | — | ✓ | — | 5091 | 29 sn |
| C10 | temiz | — | ✓ | — | 24411 | 83 sn |

</details>

## Koşu 2026-12-19 01:05 UTC — çevrimdışı (yalnız analizör) · analizör Build · commit ccf3f4a

Model: yok · 30 PR · eşleşme: aynı dosya, ±3 satır, aynı kategori

| Ölçüt | Sonuç | Hedef |
|---|---|---|
| Recall (kategori dahil) | **5/20 (%25)** | ≥ %70 |
| Recall (yalnız konum) | 5/20 (%25) | — |
| Precision (kategori dahil) | **5/5 (%100)** | ≥ %75 |
| Precision (yalnız konum) | 5/5 (%100) | — |
| Temiz PR'larda yanlış pozitif | **0** (10 PR) | ≤ 3 |
| Analizörün yakaladığı / yalnız ajanın yakaladığı | 5 / 0 | — |
| Süre p50 / p95 | 8.9 / 18.8 sn | — |
| Token p50 / p95 / toplam | 0 / 0 / 0 | — |
| Hata veren PR | 0 | 0 |

<details><summary>PR bazında</summary>

| PR | Beklenen | Tutulan (satır kategori kaynak) | Eşleşme | Testler | Token | Süre |
|---|---|---|---|---|---|---|
| B01 | 32 correctness | — | 0/1 | — | 0 | 15 sn |
| B02 | 9 correctness | — | 0/1 | — | 0 | 19 sn |
| B03 | 11 correctness | — | 0/1 | — | 0 | 25 sn |
| B04 | 9 null-safety | 9 null-safety analyzer | 1/1 | — | 0 | 14 sn |
| B05 | 33 security | 33 security analyzer | 1/1 | — | 0 | 9 sn |
| B06 | 63 security | — | 0/1 | — | 0 | 8 sn |
| B07 | 42 resource-leak | — | 0/1 | — | 0 | 7 sn |
| B08 | 59 async | — | 0/1 | — | 0 | 7 sn |
| B09 | 59 async | — | 0/1 | — | 0 | 8 sn |
| B10 | 23 concurrency | — | 0/1 | — | 0 | 8 sn |
| B11 | 39 correctness | 39 correctness analyzer | 1/1 | — | 0 | 8 sn |
| B12 | 21 correctness | — | 0/1 | — | 0 | 8 sn |
| B13 | 51 error-handling | — | 0/1 | — | 0 | 8 sn |
| B14 | 26 correctness | — | 0/1 | — | 0 | 9 sn |
| B15 | 26 correctness | — | 0/1 | — | 0 | 9 sn |
| B16 | 54 async | 54 async analyzer | 1/1 | — | 0 | 9 sn |
| B17 | 43 error-handling | — | 0/1 | — | 0 | 8 sn |
| B18 | 35 correctness | — | 0/1 | — | 0 | 11 sn |
| B19 | 36 correctness | — | 0/1 | — | 0 | 11 sn |
| B20 | 60 security | 60 security analyzer | 1/1 | — | 0 | 9 sn |
| C01 | temiz | — | ✓ | — | 0 | 8 sn |
| C02 | temiz | — | ✓ | — | 0 | 9 sn |
| C03 | temiz | — | ✓ | — | 0 | 9 sn |
| C04 | temiz | — | ✓ | — | 0 | 9 sn |
| C05 | temiz | — | ✓ | — | 0 | 8 sn |
| C06 | temiz | — | ✓ | — | 0 | 18 sn |
| C07 | temiz | — | ✓ | — | 0 | 11 sn |
| C08 | temiz | — | ✓ | — | 0 | 14 sn |
| C09 | temiz | — | ✓ | — | 0 | 15 sn |
| C10 | temiz | — | ✓ | — | 0 | 15 sn |

</details>

