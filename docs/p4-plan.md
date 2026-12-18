# P4 — .NET PR İnceleme ve Test Ajanı (PrReview)

## Amaç
Bir .NET pull request'ini okuyup **gerçek hataları** (yanlış koşul, null, kaynak sızıntısı, async hataları, güvenlik) satır yorumu olarak bulan ve değişen kod için **çalışan, anlamlı xUnit testleri** öneren ajan. Wrapper'dan farkı: Roslyn ile anlamsal bağlam, derleyip test koşarak doğrulama, mutasyonla test kalitesi ölçümü, kanıtlı ölçüm (tohumlanmış hata seti üzerinde precision/recall).

## Dağıtım kararı
API anahtarları GitHub'a yazılmayacağı için ajan **yerel .NET aracı** (`dotnet tool`, komut `prr`) olarak çalışır: kullanıcının PC'sinde, anahtarlar yerel ortamda, GitHub erişimi `gh` oturumuyla. Varsayılan **kuru çalışma** (yorumlar terminale/markdown'a); `--post` ile PR'a inceleme olarak gönderilir (kullanıcının açık komutu).

## Kapsam (v0.1)
| Parça | İçerik |
|---|---|
| `src/PrReview.Core` | Diff ayrıştırıcı (unified diff → dosya/hunk/satır eşlemesi), Roslyn çalışma alanı (MSBuildWorkspace) ile değişen semboller, çağıranlar/çağrılanlar, ilgili testler; bulgu modeli (dosya, satır, önem, kategori, kanıt, öneri) |
| `src/PrReview.Analyzers` | Deterministik ön kontroller: derleme uyarıları, .NET analizörleri (CA güvenlik/güvenilirlik), değişen satırlara düşen tanılar; LLM'e yalnız bunların dışındakini bırakır |
| `src/PrReview.Agent` | AgentKit üzerinde araçlı ajan: `read_symbol`, `find_references`, `read_test`, `run_build`, `run_tests(filter)`; bulgu başına kanıt zorunlu (kod alıntısı + neden); güven puanı < eşik olan bulgu yorum olmaz |
| `src/PrReview.TestGen` | Değişen public metotlar için test önerisi → geçici worktree'de derle + koş → geçen testleri mutasyon (operatör/koşul değiştirme) ile sına; mutasyonu öldürmeyen test atılır |
| `src/PrReview.Cli` | `prr review <repo#pr|yerel-dal>`, `--post`, `--tests`, `--max-comments`, `--json`; çıktı markdown + SARIF |
| `bench/` | Tohumlanmış hata seti: örnek bir .NET kütüphanesinde 30 PR (20 hatalı, 10 temiz), her hatanın beklenen dosya/satır/kategorisi |
| `tests/PrReview.Tests` | Diff ayrıştırıcı (özellik tabanlı), Roslyn bağlamı, bulgu filtreleme, sahte LLM ile uçtan uca, CLI |

## Kabul kriterleri
| Ölçüt | Hedef |
|---|---|
| Hata bulma (bench, 20 hatalı PR) | recall ≥ %70 (doğru dosya ± 3 satır + doğru kategori) |
| Gürültü | precision ≥ %75; 10 temiz PR'da toplam yanlış pozitif ≤ 3 |
| Test üretimi | önerilen testlerin ≥ %80'i derlenir ve geçer; tutulan testlerin mutasyon öldürme oranı ≥ %60 |
| Kanıt | her yorumda kod alıntısı + gerekçe; uydurma satır numarası 0 (diff dışına düşen yorum reddedilir) |
| Güvenlik | ajan yalnız okuma + derleme/test (sandbox: geçici worktree, ağ yok); `--post` dışında GitHub'a yazma yok; PR içeriği güvenilmez veri (injection testleri) |
| Maliyet | 0 TL (ücretsiz LLM zinciri), PR başına token bütçesi |
| Testler | ≥ 120, CI yeşil |

## Fazlar
- **F1 Diff + Roslyn bağlamı:** ayrıştırıcı, satır eşleme, değişen semboller, referanslar; testler.
- **F2 Deterministik katman:** derleme + analizör tanılarını değişen satırlara eşle; bench repo iskeleti ve 30 PR.
- **F3 İnceleme ajanı:** araçlar, kanıt zorunluluğu, güven eşiği, diff dışı yorum reddi; sahte LLM testleri; canlı smoke.
- **F4 Test üretimi:** worktree, derle/koş, mutasyon filtresi.
- **F5 CLI + bench ölçümü:** precision/recall, yanlış pozitif, test kalitesi, gecikme; Rust adayı ölçümü (diff ayrıştırma ve büyük repo taraması).
- **F6 Güvenlik + kapanış:** tehdit modeli (PR'dan gelen injection, komut çalıştırma, yol), README, sürüm.
