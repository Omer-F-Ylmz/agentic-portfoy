## Performans ölçümü (Rust adayı)

Makine: 24 çekirdek · .NET 10.0.14 · 2026-12-19

| İş | Boyut | Süre |
|---|---|---|
| Diff ayrıştırma | 66,900 satır, 50 dosya | 33.3 ms |
| Diff indeksi + değişen satırlar | 16,700 satır | 44.8 ms |
| CodeContext yükleme | 2.000 dosya, 48.000 satır | 2309 ms |
| Değişen sembol bulma (ilk, semantik model) | 2 satır | 1446 ms |
| Referans arama (tüm çözümde derleme) | 20 referans | 11192 ms |
