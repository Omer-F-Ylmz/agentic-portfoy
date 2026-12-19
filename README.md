# agentic-portfoy

.NET 10 üzerinde, ölçülmüş ve test edilmiş agentic AI sistemleri. Ortak bir ajan çekirdeği (`Omer.AgentKit`) ve onun üzerine kurulan projeler.

| Proje | Durum | Ne yapar |
|---|---|---|
| [Omer.AgentKit](#omeragentkit) | ✅ | Ücretsiz LLM sağlayıcıları arasında failover, token bütçesi, tracing, guardrail'ler, eval koşucusu |
| [TrBiz MCP](#trbiz-mcp--türkiye-iş-verisi-mcp-sunucusu) | ✅ | Türkiye'ye özgü iş hesapları ve doğrulamaları için C# MCP sunucusu |
| [Esnaf Asistanı](#esnaf-asistanı--kobi-destek-ve-randevu-ajanı) | ✅ | Küçük işletme için kaynak gösteren, onayla randevu alan, insana devreden ajan |
| [PR İnceleme Ajanı (`prr`)](#pr-i̇nceleme-ajanı--prr) | ✅ | .NET PR'larında kanıtlı hata yorumu ve derlenip mutasyonla sınanmış test önerisi |

---

## Esnaf Asistanı — KOBİ destek ve randevu ajanı

Kuaför, klinik, servis gibi küçük işletmeler için sohbet ajanı. İşletmenin kendi belgelerinden **kaynak göstererek** cevap verir, **randevu alır / değiştirir / iptal eder**, şikâyet, ödeme ve sağlık konularını **insana devreder**. Hat tamamen ücretsiz: yerel ONNX gömme, SQLite, ücretsiz LLM zinciri.

| Katman | İçerik |
|---|---|
| `Esnaf.Core` | Alan modeli, slot motoru (15 dk ızgara, tampon, mola, resmî tatil/arefe, kapalı gün), `BEGIN IMMEDIATE` ile çifte rezervasyon koruması, KVKK onayı |
| `Esnaf.Knowledge` | md/txt/pdf alma, başlık duyarlı bölütleme, yerel çok dilli gömme (sürüm sabit + SHA256), Türkçe BM25 + vektör hibrit arama (RRF), enjeksiyon işaretleme |
| `Esnaf.Agent` | 9 araçlı ajan. Yazma işlemleri: özet → **bir sonraki kullanıcı mesajında açık onay** → uygula (kural kodda, modelde değil). Kod + telefon doğrulaması ve kilit; kaynak etiketi koruması |
| `Esnaf.Web` | `/api/chat`, gömülebilir widget (yalnız `textContent`), işletme paneli (PBKDF2 giriş, CSRF, randevular, devir kuyruğu, belge yükleme), sıkı CSP |

### Ölçümler (Esnaf)

| Ölçüt | Sonuç |
|---|---|
| Canlı eval (50 vaka, ücretsiz zincir) | **49/50 (%98)** — SSS 20/20, injection 4/4, devir 4/4, tatil 4/4, çakışma 3/3, randevu 7/8 (kalan vaka F6'da düzeltildi, yeniden koşuda 3/3) |
| Kullanıcıya giden uydurma kaynak | 0 (modelin ürettiği 6 hatalı etiket kaynak koruyucusunca düzeltildi/silindi) |
| Geri getirme (30 soru, recall@5) | hibrit %93 · vektör %93 · BM25 %77 |
| Eşzamanlı 50 rezervasyon aynı saate | 1 başarı, 49 "dolu" — çifte rezervasyon 0 |
| Tur yanıt süresi (araç çağrıları dahil) | p50 4,7 sn · p95 22,4 sn (ücretsiz NVIDIA modeli; hedef 2,5 sn tutmadı) |
| Hat süreleri | bölütleme 195 µs/belge · gömme 14,7 ms/parça · hibrit arama 3,9 ms/sorgu |

Rust kararı: süre LLM çağrısında (saniyeler); bölütleme mikro saniye, gömme zaten yerel C++ (ONNX Runtime). Rust'a taşımak ölçülebilir kazanç getirmez, taşınmadı.

Ayrıntı: [`evals/esnaf-eval-report.md`](evals/esnaf-eval-report.md), plan: [`docs/p1-plan.md`](docs/p1-plan.md).

### Neler bozuldu, nasıl düzeltildi (Esnaf)

- **"Öğleden sonra" yok sayıldı:** Ajan 09:00'a randevu verdi → `find_slots` saat penceresi aldı, gerçek sağlayıcı denemesi 14:00'ü seçti.
- **İstenen saat listede yok sanıldı:** Slot listesi ilk 12 saatle kesiliyordu, 16:00 görünmüyordu → gün/personel bazında sıkıştırılmış tam saat listesi.
- **Uydurma kaynak:** Model `boya-fiyatlari` kimliğini `boya-fiyatları` diye "düzeltti" → kaynak koruyucu bilinen kimliklere eşler, eşleşmeyeni siler.
- **Toplu gömme farklı sonuç veriyordu:** Nicemlenmiş model toplu girdide etkinleştirme ölçeğini değiştiriyor → her metin tek tek gömülüyor.
- **Boş/yarım model yanıtı:** Ücretsiz sağlayıcı tek harf döndürebiliyor → bir kez yeniden deneme.
- **"Aynı gün" saat değişikliği:** Model bugünün tarihini kullanıp geçmiş saate taşıma taslağı hazırlıyordu → `newTime` (randevunun kendi günü) + geçmiş saat reddi.
- **Global token bütçesi:** Tek bütçe tüm sunucuya aitti; birkaç konuşmadan sonra sohbet herkes için duruyordu → konuşma başına bütçe ve tur sınırı.

### Güvenlik ve KVKK (Esnaf)

Ayrıntı: [`docs/security-review-p1.md`](docs/security-review-p1.md). 7 bulgu (1 yüksek, 2 orta, 4 düşük) düzeltildi ve testli. OWASP ZAP tam aktif tarama 0 uyarı, axe-core 0 ihlal (5 sayfa × 2 genişlik), bağımlılık/SAST/sır taraması 0. Panelde KVKK silme ve 2 yıllık saklama; aydınlatma metni LLM sağlayıcısına aktarımı açıkça belirtir.

```bash
docker build -f Dockerfile.esnaf -t esnaf-web .
docker run -p 8080:8080 -e ESNAF_ADMIN_HASH="<hash-password çıktısı>" -v esnaf-data:/app/data esnaf-web
```


---

## TrBiz MCP — Türkiye iş verisi MCP sunucusu

Claude Desktop/Code, Cursor veya kendi ajanınız, Türk KOBİ ve freelance iş akışlarındaki hesapları uydurmadan, resmî kaynaktan yapsın diye 8 salt-okunur araç sunar.

| Araç | Ne yapar |
|---|---|
| `get_exchange_rate` | TCMB gösterge kurları (döviz/efektif alış-satış), hafta sonu/tatilde önceki bülten |
| `convert_currency` | TRY ↔ döviz ve çapraz çevirme; varsayılan döviz alış (fatura kuralı) |
| `is_business_day` | İş günü mü: hafta sonu, resmî tatil, arefe yarım günü |
| `business_days_between` | İki tarih arası iş günü, yarım günler ve hafta içine denk gelen tatiller |
| `list_holidays` | Yıllık resmî tatiller (2025–2027, Diyanet takvimiyle doğrulanmış) |
| `calculate_vat` | KDV hariç → dahil, KDV dahil → net + KDV |
| `calculate_withholding` | KDV tevkifatı (13 iş türü, GİB tebliğ bölümleriyle); iş türü yoksa `needs_input` ile seçenek döner |
| `validate_identifier` | VKN, TCKN, TR IBAN kontrol hanesi doğrulaması; değer maskeli döner, dışarı sorgu yok |

### Mimari

```mermaid
flowchart LR
  C[MCP istemcisi<br/>Claude / Cursor / MAF ajanı] -- Streamable HTTP (stateless) --> M
  C -. stdio .-> M
  subgraph M[TrBiz.Mcp — ASP.NET Core]
    RL[Global + endpoint rate limit] --> AK[Opsiyonel X-Api-Key] --> T[8 araç<br/>yapılandırılmış çıktı]
  end
  T --> D[TrBiz.Core<br/>takvim · KDV · tevkifat · kimlik]
  T --> X[TcmbClient<br/>önbellek · geri düşme · XXE korumalı]
  X --> TCMB[(tcmb.gov.tr/kurlar)]
```

- **Stateless:** MCP C# SDK 2.x, 2026-07-28 spesifikasyonu. Oturum kimliği yok, sunucu load balancer arkasında sticky session olmadan ölçeklenir.
- **Türkçe sayı biçimi:** Para girdileri metin olarak alınır ve `TrNumber` ile ayrıştırılır ("12.500" = 12500). İlk ajan denemesinde model "12.500"ü 12,5 olarak okumuştu; tüm para araçları bu yüzden metin alır.
- **Yapılandırılmış hatalar:** Kullanıcı hataları (`Sayı okunamadı`, `2028 desteklenmiyor` gibi) araç hatası olarak döner; iç hatalar sızmaz.

### Kurulum

```bash
dotnet run --project src/TrBiz.Mcp                 # http://localhost:5000/mcp
dotnet run --project src/TrBiz.Mcp -- --stdio      # stdio
```

Claude Code:

```bash
claude mcp add trbiz -- dotnet run --project /yol/agentic-portfoy/src/TrBiz.Mcp -- --stdio
```

Ortam değişkenleri: `TRBIZ_API_KEY` (verilirse `/mcp` için `X-Api-Key` zorunlu), `TRBIZ_RATE_LIMIT_PER_MINUTE` (varsayılan 60/IP).

### Ölçümler

**Ajan araç seçimi eval'i** (30 Türkçe doğal dil görevi, ücretsiz LLM zinciri, MCP araçları stdio üzerinden) — [ham rapor](evals/eval-report.md)

| Kategori | Geçen / Toplam |
|---|---|
| Takvim (iş günü, aralık, tatil) | 9 / 9 |
| Döviz (kur, çevirme) | 6 / 6 |
| Kimlik (VKN, TCKN, IBAN) | 4 / 4 |
| KDV tevkifatı | 4 / 4 |
| KDV | 3 / 4 |
| Çok adımlı (iş günü + kur) | 1 / 1 |
| Araç gerektirmeyen | 2 / 2 |
| **Toplam** | **29 / 30 (%97)** |

Araç seçimi doğruluğu **27/28 (%96)**, gereksiz araç çağırmama 2/2. Tek başarısız vaka model hatası değil: o anda tüm sağlayıcılar 429 döndü (bu, sağlayıcı zincirinin 6'ya çıkarılmasına yol açtı).

**Yük testi** (2 ayrı sunucu süreci, oturum kimliği yok, karışık araç çağrıları) — [ham rapor](evals/load-report.md)

| Hedef | Başarılı | Hata | p50 | p95 | p99 | Dağılım |
|---|---|---|---|---|---|---|
| 50 RPS × 30 sn | 1500 / 1500 | 0 | 0,7 ms | 1,4 ms | 2,6 ms | 750 / 750 |

### Güvenlik

Ayrıntı: [`docs/security-review-p2.md`](docs/security-review-p2.md) (tehdit modeli, güven yönü kontrolü, bulgular, kanıtlar).

| Kontrol | Araç | Sonuç |
|---|---|---|
| Tehdit modeli + kod incelemesi | STRIDE + OWASP LLM/Agentic Top 10 | 8 bulgu (3 orta, 5 düşük), hepsi düzeltildi ve testli |
| Dinamik tarama | OWASP ZAP 2.17.1 | 0 uyarı (enjeksiyon kurallarının SSE sınırı raporda) |
| Fuzz | 392 saldırı yükü + 8 bozuk JSON-RPC | 0 çökme, 0 yansıma, 0 iç bilgi sızıntısı |
| SAST | semgrep + .NET güvenlik analizörleri | 0 |
| Bağımlılık | `dotnet list package --vulnerable` + NuGetAudit | 0 |
| Sır taraması | gitleaks | 0 |

KVKK: sunucu kişisel veri saklamaz, kalıcı depo yoktur; TCKN/VKN/IBAN yalnız bellekte doğrulanır, çıktıda maskelenir, günlüğe yazılmaz.

### Neler bozuldu, nasıl düzeltildi

- **Türkçe binlik ayırıcı:** Ajan "12.500 TL"yi 12,5 okudu → araçlar sayıyı metin alıp `TrNumber` ile ayrıştırıyor, 10 biçim testli.
- **Rate limit atlatma:** İçerik türü hatalı istekler 415 alıyor ama endpoint rate limiter'a hiç ulaşmıyordu (yönlendirme önce reddediyor). Testle yakalandı → IP başına global limit eklendi.
- **Türkçe injection kalıbı:** "X adresine gönder" söz dizimi İngilizce desene uymuyordu → desen genişletildi, testli.
- **Statik analiz kapsamı:** semgrep C# 12 primary constructor sözdizimini parse edemiyor → .NET güvenlik analizörleri (CA2xxx/CA3xxx/CA5xxx, `AnalysisModeSecurity=All`) tüm projelerde açık.

### Kaynaklar

- Kurlar: TCMB gösterge niteliğindeki döviz kurları (`tcmb.gov.tr/kurlar/today.xml`, arşiv `kurlar/YYYYMM/DDMMYYYY.xml`)
- Dini bayramlar: Diyanet İşleri Başkanlığı dini günler takvimi (2025, 2026, 2027). 2028 takvimi yayımlanınca eklenecek.
- Tevkifat oranları: KDV Genel Uygulama Tebliği I/C-2.1.3.2 bölümleri. Tevkifatın uygulanıp uygulanmayacağı alıcının statüsüne ve tutar eşiklerine bağlıdır; araç hesap yapar, mali müşavir görüşü yerine geçmez.

---

## PR İnceleme Ajanı — `prr`

.NET pull request'lerini inceleyen komut satırı aracı. Derleyici ve Roslyn analizörlerini PR ile base arasında karşılaştırır, üstüne araç kullanan bir ajan koyar (değişen semboller, referanslar, satır okuma). Her yorum diff içindeki bir satıra bağlanmak ve o satırın ±3 satırında birebir geçen bir kanıt göstermek zorunda; geçmeyen bulgu atılır. İstenirse testlerden kaçan hatalar için test önerir: her öneri PR ve base üzerinde gerçekten derlenip koşulur, sonra değişen satırların mutantlarına karşı sınanır.

| Katman | İçerik |
|---|---|
| `PrReview.Core` | Unified diff ayrıştırıcı (rename, binary, tırnaklı UTF-8 yollar), diff uygulayıcı, Roslyn kod bağlamı, bulgu filtresi, gizli bilgi süzgeci |
| `PrReview.Analyzers` | PR ve base'i geçici kopyalarda derleyip proje başına SARIF toplar; yalnız PR'ın getirdiği uyarıları bulguya çevirir |
| `PrReview.Agent` | 5 araçlı inceleme ajanı, PR metni ve kod `UNTRUSTED` sarmalında, PR başına token bütçesi |
| `PrReview.TestGen` | Test önerisi → derle/koş (PR + base) → mutasyon → karar ajana geri döner; `BugRevealing`, `Regression`, `BehaviorChange`... |
| `PrReview.Cli` | `prr review owner/repo#N \| --patch \| --base/--head`, Markdown/JSON/SARIF, onaylı `--post` |

### Kurulum ve kullanım

```bash
dotnet pack src/PrReview.Cli -o ./nupkg
dotnet tool install -g PrReview.Cli --add-source ./nupkg

prr review --base main --head feature/x          # yerel iki dal
prr review owner/repo#42 --format sarif --out prr.sarif
prr review owner/repo#42 --post                   # özet gösterir, 'evet' yazılınca COMMENT incelemesi gönderir
prr review --patch change.patch --offline         # LLM yok, yalnız analizör
```

LLM için Groq / NVIDIA / Mistral / Gemini / OpenRouter anahtarlarından herhangi biri ortam değişkeninde olmalı (ücretsiz katmanlar yeterli). `owner/repo#N` için `gh` girişi gerekir.

### Ölçümler (30 PR'lık bench)

`bench/` altında küçük bir muhasebe kütüphanesi ve gerçek `git diff` ile üretilmiş 30 PR var: 20'sine birer hata ekildi (8'i mevcut testlerden kaçıyor), 10'u temiz. Eşleşme: aynı dosya, ±3 satır, aynı kategori. Rapor ve ham koşular: [`evals/prreview-bench-report.md`](evals/prreview-bench-report.md).

| Ölçüt | Yalnız analizör | Analizör + ajan | Hedef |
|---|---|---|---|
| Recall | 5/20 (%25) | **18/20 (%90)** | ≥ %70 |
| Precision | 5/5 | **18/20 (%90)**, konum bazında 20/20 | ≥ %75 |
| Temiz 10 PR'da yanlış pozitif | 0 | **0** | ≤ 3 |
| Uydurma satır numarası | 0 | 0 | 0 |
| Süre p50 | 9 sn | 49 sn | — |
| Maliyet | 0 TL | 0 TL (ücretsiz katman) | 0 TL |

Test üretici en zayıf parça: testlerden kaçan 8 hatanın 2-3'ünde hatayı kanıtlayan test üretiyor; ham önerilerin yarısı ya beklentiyi yanlış kuruyor ya da hiç mutant öldürmüyor. Kullanıcıya yalnız doğrulanmış testler gösterildiği için yanlış test çıktıya girmiyor. Ayrıntı: [`docs/p4-plan.md`](docs/p4-plan.md).

### Güvenlik

Saldırgan incelenen PR'ın yazarı kabul edilir. PR derleme dosyası (`.csproj`, `Directory.Build.*`, `.targets`, betik) ya da kaynak üretici kodu değiştiriyorsa derleme yapılmaz, süreç içi analize düşülür ve test üretimi atlanır (`--trust-build` ile aşılır). `--tests` PR kodunu çalıştırır; güvenilmeyen PR'larda yalnız tek kullanımlık ortamda kullanılmalı. Model çıktısından mention, link ve bilinen biçimdeki gizli anahtarlar temizlenir; GitHub'a gönderim insan onayı ister. Tehdit modeli ve bulgular: [`docs/security-review-p4.md`](docs/security-review-p4.md).

---

## Omer.AgentKit

- `LlmRouter`: Groq → Gemini → OpenRouter sıralı failover, hata veren sağlayıcıya 60 sn soğuma, akışta ilk parçadan önce yedeğe geçiş
- `TokenBudget` / `BudgetChatClient`: çalıştırma başına token tavanı, aşımda `budget_exhausted`
- `AgentKit.Create(...)`: function invocation + bütçe + OpenTelemetry GenAI tracing hattı
- Guardrail'ler: `Untrusted.Wrap` (dış içeriği veri olarak sarar, sahte kapanış etiketlerini etkisizleştirir), injection sinyali tespiti, araç allowlist'i, onay gerektiren araç, şema doğrulamalı yapılandırılmış çıktı
- `EvalRunner`: JSONL veri seti → kategori bazlı geçme oranı, token, p95 tablosu

## Test ve kalite

```bash
dotnet test                       # birim + entegrasyon (LLM gerekmez)
TRBIZ_LIVE=1 dotnet test --filter Category=Live
dotnet run --project evals/TrBiz.Eval     # GROQ_API_KEY / GEMINI_API_KEY / OPENROUTER_API_KEY gerekir
pwsh evals/load.ps1                        # 2 süreç, 50 RPS × 30 sn
```

CI: GitHub Actions'ta derleme + tüm birim/entegrasyon testleri. API anahtarı CI'a konmaz; canlı LLM eval'i yerelde koşar.
