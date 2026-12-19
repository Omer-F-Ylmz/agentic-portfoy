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

## F2 sonuçları (18 Ara 2026)

- **Analizör yolu seçimi:** İki yol ölçüldü. `dotnet build` + SARIF (projenin kendi analizör ayarlarıyla tüm CA kuralları) bench'te PR başına ~2,5 sn; her projeye ayrı SARIF için `CustomBeforeMicrosoftCommonProps` ile geçici props eklenir (tek `ErrorLog` yolu çok projeli derlemede son projenin günlüğüyle eziliyordu, ilk ölçümde 0 bulgu bu yüzdendi). Süreç içi Roslyn yalnız derleyici uyarılarını (nullable, `CS4014`, kendine atama…) verir; paket referansı olmadığı için CA kuralları yok — derleme yapılamayan durumlar için yedek. Derleme depo kodunu çalıştırır; yalnız güvenilir kodda ya da sandbox'ta (F6).
- **Yeni tanı kuralı:** Eklenen satırdaki tanı her zaman yeni sayılır. Değişmemiş satırdaki tanı (ör. imza `string?` olunca alttaki `owner.Trim()`), base'de aynı kimlikli tanı aynı satır metninde yoksa raporlanır.
- **Bench:** `bench/Ledger` (para, hesap, stok, tarih, ekstre, SQLite, ek dosya) + 30 PR (`tools/bench_gen.py` gerçek `git diff` ile üretir). `tools/bench_verify.py` her PR'ı uygular, derler, bench testlerini koşar → `bench/prs/verify.json`.
- **Taban çizgisi (LLM'siz, yalnız analizör):** 30 PR'ın hepsi derleniyor; 10 temiz PR'ın hepsinde bench testleri yeşil ve analizör bulgusu 0. 20 hatalı PR'dan 12'si mevcut testleri kırıyor, 8'i (async void, .Result, kilitsiz yarış, kültür, double yuvarlama, iptal belirteci, KeyNotFound, MD5) testlerden geçiyor. Analizörler 20 hatadan 5'ini doğru satırda yakalıyor (B04 CS8602, B05 CA2100, B11 CA1862, B16 CA2016, B20 CA5351) → recall %25, yanlış pozitif 0. Kalan 15 hata LLM katmanının (F3) işi.

## F3 sonuçları (18 Ara 2026)

- `src/PrReview.Agent`: 5 araçlı ajan (`list_changed_symbols`, `read_symbol`, `find_references`, `read_lines`, `report_finding`). Bulgular yalnız `report_finding` ile toplanır; serbest metin ayrıştırılmaz. Diff yeni satır numaralarıyla verilir (satır uydurmayı azaltır). Diff, PR açıklaması ve okunan kod `UNTRUSTED` bloklarında; ajanın onay/yazma aracı yok. `read_lines` diske hiç dokunmaz, yalnız yüklenmiş depo kaynaklarını sunar (yol geçişi yapısal olarak imkânsız). PR başına token bütçesi; bütçe ya da sağlayıcı hatasında o ana kadarki bulgular + analizör bulguları döner. `PRR_LLM=offline` yalnız analizör.
- Testler (sahte model): doğru bulgu, analizörle tekrar, uydurma kanıt, diff dışı, bilinmeyen kategori, geçersiz önem, 30 bulgu sınırı, diff içindeki enjeksiyon (`</UNTRUSTED>` kaçışı dahil), bütçe aşımı, sağlayıcı hatası, yol geçişi, çevrimdışı mod. 3 mutasyon (diff sarmalama, rapor sınırı, bütçe yakalama) testlerce öldürüldü.
- Canlı smoke (`samples/PrReviewSmoke`, ücretsiz zincir): B05 SQL enjeksiyonu satırında, B10 yarış 2 satır yakınında bulundu, temiz C01'de 0 yorum — 3/3. Token 2,9k / 3,0k / 10,6k; süre 2,4 / 1,8 / 38 sn. Ayrıntı: `evals/prreview-smoke.md`. 3 PR istatistik değil; asıl ölçüm F5'te 30 PR.

## F4 sonuçları (19 Ara 2026)

- `src/PrReview.TestGen`: ajan `propose_test` ile tam xUnit dosyası önerir; her öneri hemen geçici bir çalışma kopyasında (proje + üretilen test projesi) **PR üzerinde ve base üzerinde** derlenip koşulur, sonra değişen satırların mutantlarına karşı sınanır; karar ve nedeni ajana geri döner, ajan düzeltip yeniden gönderebilir (en fazla 5 deneme, 3 kabul).
- Kararlar: `BugRevealing` (base'de geçer, PR'da kalır → hatayı kanıtlayan test), `Regression` (ikisinde de geçer ve en az bir mutantı öldürür), `BehaviorChange` (PR'da geçer, base'de kalır → yeni davranışı mühürlüyor; kabul edilmez, incelemeye sinyal), `NoMutantKilled`, `FailsOnHead`, `CompileError`, `NoTests`, `TimedOut`, `Unsafe`.
- Mutasyon (Roslyn, yalnız değişen satırlar): karşılaştırma, aritmetik, mantıksal, bileşik atama, `!`/tekli eksi kaldırma, true↔false, tamsayı sabit +1, dönüş değeri → `default`. Derlenmeyen mutantlar paydadan çıkar.
- Yalıtım: çalışma kopyası %TEMP%'te, iş bitince silinir; geri yükleme yalnız yerel NuGet önbelleği (`nuget.config` `<clear/>`), analizör ve NuGet audit kapalı (ağ yok); alt süreç ortamından `*KEY*`/`*TOKEN*`/`*SECRET*` değişkenleri silinir; derleme 3 dk, test 90 sn zaman aşımı, süreç ağacı öldürülür; dosya/ağ/süreç/ortam/yansıma API'leri statik olarak reddedilir. Bu gerçek bir sandbox değil; üretilen kod yine çalışır (F6'da ele alınacak).
- Testler: mutasyon üreticisi (her operatör, yalnız istenen satırlar, öznitelik içi atlanır, sınır/tekillik), güvenlik deny-list'i, ortam temizliği, çalışma alanı dışına yazma reddi, gerçek derlemeyle uçtan uca (BugRevealing, CompileError, Unsafe, deneme sınırı, Regression, NoMutantKilled, FailsOnHead, BehaviorChange, 25 sn'de öldürülen sonsuz döngü, sağlayıcı hatası), kaynak ağacının değişmediği (hash). 3 mutasyon (güvenlik kontrolü, mutant koşulu, base karşılaştırması) testlerce öldürüldü.
- Canlı smoke (`dotnet run --project samples/PrReviewSmoke -- --testgen`, `evals/prreview-testgen-smoke.md`): B17'de ajan önce hatayı mühürleyen testi yazdı (BehaviorChange), geri bildirimle düzeltip hatayı kanıtlayan testi üretti (BugRevealing). B12 ve C01'de kabul edilen regresyon testi (B12'nin testi double yuvarlama hatasını yakalamadı). B16'da tek öneri geçici dosya yazdığı için reddedildi, ajan yeniden denemedi. İlk sürümde (geri bildirimsiz) B17 testi hatayı mühürlüyor ve “Regression” diye kabul ediliyordu — base karşılaştırması bu yüzden eklendi.

## F5 sonuçları (19 Ara 2026)

- `src/PrReview.Cli` (`prr`, dotnet tool): kaynak olarak `owner/repo#N` (gh ile ref'ler `refs/prr/*`'a çekilir, geçici `git worktree`), `--patch` ya da `--base/--head`; çıktı Markdown, JSON, SARIF 2.1; `--post` yalnız etkileşimli terminalde, bulgu özeti gösterilip `evet` yazılınca GitHub'a `COMMENT` incelemesi gönderir (onay/ret değil). Model metni yoruma girmeden HTML, @mention ve link sözdiziminden arındırılır. Yama yolları depo dışına çıkarsa reddedilir; ref ve PR adı izinli karakter listesiyle doğrulanır.
- Analizör katmanı PR ve base'i ayrı geçici kopyalarda derler (`AnalysisWorkspace`; geçişli proje referansları ve üst klasördeki `Directory.Build.*`/`Directory.Packages.props`/`.editorconfig` dahil), base'de aynı satırda zaten olan uyarıyı PR'a yazmaz. Derleme sunucusu kapalı, gizli adlı ortam değişkenleri silinir.
- Bench (`evals/PrReview.Bench`, rapor `evals/prreview-bench-report.md`, ham koşular `evals/prreview-bench-runs/`), 30 PR, eşleşme aynı dosya ±3 satır ve aynı kategori:

| | Çevrimdışı (yalnız analizör) | Canlı (analizör + ücretsiz zincir) | Hedef |
|---|---|---|---|
| Recall | 5/20 (%25) | **17/20 (%85)** | ≥ %70 |
| Precision | 5/5 (%100) | **17/20 (%85)**, konum bazında 20/20 | ≥ %75 |
| Temiz PR'larda yanlış pozitif | 0 | **0** | ≤ 3 |
| Uydurma satır numarası | 0 | 0 | 0 |
| Süre p50 / p95 | 8,9 / 18,8 sn | 40 / 227 sn (p95 test üretimli PR'lar) | — |
| Token toplam (30 PR) | 0 | 614k, maliyet 0 TL | 0 TL |

- Kaçırılanlar: B06 (yol birleştirmede güvenlik), B12 (double yuvarlama), B17 (yutulan istisna). B12'yi inceleme kaçırdı ama test üretici hatayı kanıtlayan test yazdı; B17'de test üretici davranış değişikliğini işaretledi. Precision kaybının 3'ü de doğru satırda ama farklı kategoride (ör. B11'de aynı satır hem `null-safety` hem `correctness`).
- Test üretici (testlerden kaçan 8 PR, 21 öneri): 2 hatayı kanıtlayan test (B11, B12), 3 regresyon testi, 1 davranış değişikliği uyarısı; 6 öneri PR'da kaldı, 6'sı hiçbir mutantı öldürmedi, 3'ü güvenlik kuralıyla reddedildi. Kullanıcıya yalnız doğrulanmış testler gösterildiği için çıktıdaki testlerin tamamı derlenip geçiyor; ham önerilerde derlenip PR'da geçen oran 10/18 (%56), hedef %80'in altında. Zayıf modele (groq-small) düşen 3 PR'da 0 kabul var; F6'da test üretimi için küçük modeller zincirden çıkarılıp yeniden ölçülecek.
- Rust ölçümü (`dotnet run --project evals/PrReview.Bench -- --perf`, `evals/prreview-perf.md`): 66.900 satırlık diff 25-33 ms'de ayrışıyor; 2.000 dosyalık bağlam 2,3 sn'de yükleniyor; referans arama 8-11 sn ama bu Roslyn'in semantik derlemesi. Darboğaz ayrıştırma değil derleme, Rust'a taşınacak parça yok; PR başına sürenin çoğu `dotnet build` (iki derleme ≈ 8 sn).

## F6 sonuçları (19 Ara 2026)

- Aynı satırdaki farklı kategorili bulgular tek yoruma birleşiyor (`Finding.AlsoCategories`, başlık `null-safety + correctness`), ikinci bulgu `Duplicate` olarak kayıtlı. Test üretimi için `-small` modeller zincirden çıkarıldı (`ReviewModels.CreateForTests`); sağlayıcıların hepsi geçici düşerse test üretimi 30 sn arayla 2 kez yeniden deneniyor; `NoMutantKilled` geri bildirimi hayatta kalan mutantları (satır + işlem) listeliyor.
- Canlı bench yeniden (30 PR): **recall 18/20 (%90), precision 18/20 (%90), konum bazında 20/20, temiz PR'larda 0 yanlış pozitif**, p50 49 sn, 0 TL. Kaçırılanlar B07 (kaynak sızıntısı) ve B17 (doğru satır, kategori `correctness` yerine beklenen `error-handling`).
- Test üretici (8 kaçan hata): 16 güvenli önerinin 15'i derlendi (%94); base'de geçen (doğru beklenti) oranı 9/16 (%56, hedef %80 karşılanmadı); base'de geçen ve hatayı kanıtlamayan testlerde mutant öldürme 2/6. Hatayı kanıtlayan test B11 ve B12'de üretildi, B17'de davranış değişikliği uyarısı verildi. Kaçan 8 hatanın 4'ü `Statements.cs`'te (async void, sync-over-async, iptal jetonu, MD5) ve dosya/zaman/eşzamanlılık gerektiriyor; güvenlik listesi dosya erişimini yasakladığı için bunlara birim testi yazılamıyor (B09'da 3 öneri `Unsafe`). Fonksiyonel 4 hatanın 3'ü (B11, B12, B17) test üreticiyle işaretlendi. Bu hedef açık kaldı; daha fazla ücretsiz-model turu kazanç vermediği için burada bırakıldı, sınır README'de yazılı.
- Güvenlik incelemesi: [`docs/security-review-p4.md`](security-review-p4.md). Kritik bulgu: varsayılan derleme modu PR'ın `.csproj`/`.targets` dosyalarını derleyip `<Exec>` çalıştırabiliyordu → `BuildGate` (derleme dosyası/kaynak üretici/kod çalıştıran hedef varsa süreç içi analize düş, test üretimini atla, `--trust-build` ile aş). Test güvenlik listesindeki dosya okuma/yansıma/takma ad açıkları kapatıldı, test geri bildirimi ve tüm çıktı metni gizli anahtar biçimlerinden süzülüyor, silinen dosya yolları da depo içi denetiminden geçiyor. semgrep 1 yanlış pozitif, gitleaks temiz.
- `prr` dotnet tool olarak paketlenip kuruldu (`dotnet pack` → `dotnet tool install`), konsol çıktısı UTF-8.
