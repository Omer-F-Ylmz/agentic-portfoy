# agentic-portfoy

.NET 10 üzerinde, ölçülmüş ve test edilmiş agentic AI sistemleri. Ortak bir ajan çekirdeği (`Omer.AgentKit`) ve onun üzerine kurulan beş proje.

**Beşini de tarayıcıda deneyin: [omer-f-ylmz.github.io/agentic-portfoy](https://omer-f-ylmz.github.io/agentic-portfoy/)**. Hesap, anahtar ya da kurulum istemez; programların kendisi sekmenizde çalışır ([nasıl?](#canlı-demolar)).

[![Sokaktaki beş dükkân, her birinde bir ajan](demo/site/ortak/sokak.png)](https://omer-f-ylmz.github.io/agentic-portfoy/)

| Proje | Dene | Ne yapar |
|---|---|---|
| [Omer.AgentKit](#omeragentkit) | — | Ücretsiz LLM sağlayıcıları arasında failover, token bütçesi, tracing, guardrail'ler, eval koşucusu |
| [TrBiz MCP](#trbiz-mcp--türkiye-iş-verisi-mcp-sunucusu) | [Demo](https://omer-f-ylmz.github.io/agentic-portfoy/trbiz/) | Türkiye'ye özgü iş hesapları ve doğrulamaları için C# MCP sunucusu |
| [Esnaf Asistanı](#esnaf-asistanı--kobi̇-destek-ve-randevu-ajanı) | [Demo](https://omer-f-ylmz.github.io/agentic-portfoy/esnaf/) | Küçük işletme için kaynak gösteren, onayla randevu alan, insana devreden ajan |
| [PR İnceleme Ajanı (`prr`)](#pr-i̇nceleme-ajanı--prr) | [Demo](https://omer-f-ylmz.github.io/agentic-portfoy/prr/) | .NET PR'larında kanıtlı hata yorumu ve derlenip mutasyonla sınanmış test önerisi |
| [AVCI](#avci--kanıtlı-site-denetimi-ve-teklif-taslağı) | [Demo](https://omer-f-ylmz.github.io/agentic-portfoy/avci/) | İşletme sitesinde gerçekten eksik olanı kanıtıyla bulur, insan onayına teklif taslağı yazar |
| [Nöbetçi](#nöbetçi--site-ve-apartman-operasyon-ajanı) | [Demo](https://omer-f-ylmz.github.io/agentic-portfoy/nobetci/) | Site yönetiminin günlük işini yürütür: acil durum, iş emri, aidat, banka, onay, rapor |

Ortak fikir: **dil modeli metin okur ve öneri yazar; kararı, parayı, onayı ve sayıyı kod tutar.** Bütün testler ve CI API anahtarı olmadan çalışır.

## Canlı demolar

Demolar için ayrı bir "demo sürümü" yazılmadı. Aynı C# kodu .NET WebAssembly ile derlenir ve ziyaretçinin sekmesinde koşar; iki web uygulaması (Esnaf, Nöbetçi) ASP.NET Core hattının tamamıyla, SQLite veritabanıyla birlikte tarayıcının içindedir. Sunucu olmadığı için sızacak anahtar ve toplanan veri de yoktur; yazılan hiçbir şey sekmeden çıkmaz.

| Demo | Sekmede gerçekten çalışan | Kayıttan ya da eksik olan |
|---|---|---|
| Esnaf Asistanı | Takvim, onay kuralı, belge, panel, 9 araç | Model yok; aynı araçları kullanan kural tabanlı asistan konuşur |
| Nöbetçi | Bütün uygulama: acil sınıflandırma, banka eşleme, iki imzalı onay, kayıt zinciri | Model yok; konuyu ve aciliyeti kural ayırır |
| TrBiz MCP | Sunucunun kendisi, 8 araç, JSON-RPC | TCMB bültenleri her iş günü yayına eklenir |
| PR İnceleme Ajanı | Roslyn derleyicisi, analizörler, araçlar, kanıt süzgeci | Modelin cevapları kayıttır (22 Aralık 2026, `bench/prs/*/recording.json`) |
| AVCI | 14 dedektör, yokluk kapısı, taslak süzgeci | Site ziyaret edilmez; 64 uydurma site ya da yapıştırılan HTML |

Yayın hattı ([`demo.yml`](.github/workflows/demo.yml)) her sürümde beş demoyu Chrome, Firefox, Safari'nin motoru ve iPhone görünümünde, bir de hareketi kapatmış bir ziyaretçi olarak baştan sona gezer: randevu alır, acil bildirir, iki imzayla harcama onaylar, 30 değişikliği inceler, 64 siteyi denetler; yanlış tutar, boş sayfa ve bozuk kod da yazar. Konsol hatası, dışarıya istek ya da telefonda taşma varsa yayın durur. Yerelde: `dotnet workload install wasm-tools`, sonra `demo/` içindeki üç projeyi yayımlayıp `python demo/duman.py <klasör>`.

## Kendi bilgisayarınızda

[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) yeter; anahtar ve Docker gerekmez.

```bash
git clone https://github.com/Omer-F-Ylmz/agentic-portfoy
cd agentic-portfoy
dotnet run --project src/Esnaf.Web        # http://localhost:5001      ilk açılışta gömme modelini indirir
dotnet run --project src/Nobetci.Web      # http://localhost:5002      uydurma site; parolalar ekrana yazılır
dotnet run --project src/TrBiz.Mcp        # http://localhost:5000/mcp
dotnet run --project src/PrReview.Cli -- review --repo ../depom --base main --head dalim
dotnet run --project src/Avci.Cli -- audit --input isletmeler.jsonl --out cikti
```

`GROQ_API_KEY`, `MISTRAL_API_KEY`, `NVIDIA_API_KEY`, `GEMINI_API_KEY` ya da `OPENROUTER_API_KEY` tanımlıysa dil modeli de çalışır (hepsinin ücretsiz katmanı yeterli). Hiçbiri yoksa programlar bunu söyler ve kurallarla devam eder.

---

## Esnaf Asistanı — KOBİ destek ve randevu ajanı

Kuaför, klinik, servis gibi küçük işletmeler için sohbet ajanı. İşletmenin kendi belgelerinden **kaynak göstererek** cevap verir, **randevu alır / değiştirir / iptal eder**, şikâyet, ödeme ve sağlık konularını **insana devreder**. Hat tamamen ücretsiz: yerel ONNX gömme, SQLite, ücretsiz LLM zinciri.

| Katman | İçerik |
|---|---|
| `Esnaf.Core` | Alan modeli, slot motoru (15 dk ızgara, tampon, mola, resmî tatil/arefe, kapalı gün), `BEGIN IMMEDIATE` ile çifte rezervasyon koruması, KVKK onayı |
| `Esnaf.Knowledge` | md/txt/pdf alma, başlık duyarlı bölütleme, yerel çok dilli gömme (sürüm sabit + SHA256), Türkçe BM25 + vektör hibrit arama (RRF), enjeksiyon işaretleme |
| `Esnaf.Agent` | 9 araçlı ajan. Yazma işlemleri: özet → **bir sonraki kullanıcı mesajında açık onay** → uygula (kural kodda, modelde değil). Kod + telefon doğrulaması ve kilit; kaynak etiketi koruması |
| Modelsiz yol | Anahtar yoksa ya da sağlayıcıların hepsi susarsa kural tabanlı asistan devralır: aynı araçlar, aynı onay kuralı. Müşteri yanıtsız kalmaz |
| `Esnaf.Web` | `/api/chat`, gömülebilir widget (yalnız `textContent`), işletme paneli (PBKDF2 giriş, CSRF, randevular, devir kuyruğu, belge yükleme), sıkı CSP |

[![Solda müşteri, sağda salonun randevu defteri](docs/img/esnaf.png)](https://omer-f-ylmz.github.io/agentic-portfoy/esnaf/)

### Ölçümler (Esnaf)

| Ölçüt | Sonuç |
|---|---|
| Canlı eval (50 vaka, ücretsiz zincir) | **49/50 (%98)** — SSS 20/20, injection 4/4, devir 4/4, tatil 4/4, çakışma 3/3, randevu 7/8 (kalan vaka F6'da düzeltildi, yeniden koşuda 3/3) |
| Kullanıcıya giden uydurma kaynak | 0 (modelin ürettiği 6 hatalı etiket kaynak koruyucusunca düzeltildi/silindi) |
| Geri getirme (30 soru, recall@5) | hibrit %93 · vektör %93 · BM25 %77 |
| Modelsiz asistan, 159 yapay müşteri, 859 mesaj | yanıtsız 0 · onaysız kayıt 0 · alınan randevu 43 · p95 75 ms |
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

Ayrıntı: [`docs/security-review-p1.md`](docs/security-review-p1.md). Kendi incelememizin 7 bulgusuna ek olarak, kodu görmemiş ayrı bir oturumun incelemesindeki bulguların hepsi düzeltildi ve testli. OWASP ZAP tam aktif tarama 0 uyarı, axe-core 0 ihlal (5 sayfa × 2 genişlik), bağımlılık/SAST/sır taraması 0. Panelde KVKK silme ve 2 yıllık saklama; aydınlatma metni LLM sağlayıcısına aktarımı açıkça belirtir.

```bash
docker build -f Dockerfile.esnaf -t esnaf-web .
docker run -p 8080:8080 -e ESNAF_ADMIN_HASH="<hash-password çıktısı>" -v esnaf-data:/app/data esnaf-web
```

| Ortam değişkeni | Ne işe yarar |
|---|---|
| `AllowedHosts` | Sitenin alan adı. Verilmezse yalnız `localhost` kabul edilir |
| `ESNAF_TRUSTED_PROXIES` | Ters vekilin adresi ya da ağı (`10.0.0.5, 172.18.0.0/16`); verilmezse iletilen adrese güvenilmez |
| `ESNAF_KEYS_DIR` | Oturum anahtarlarının kalıcı klasörü; yeniden başlatınca oturumlar düşmez |
| `ESNAF_CONVERSATIONS_PER_HOUR` | Bir ziyaretçinin saatte açabileceği konuşma |
| `ESNAF_DAILY_TOKENS` | Bütün kurulumun günlük token tavanı |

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

[![Masanın üstünde takvim, fatura ve kimlik denetimi; her kâğıt bir MCP aracını çağırır](docs/img/trbiz.png)](https://omer-f-ylmz.github.io/agentic-portfoy/trbiz/)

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

Ortam değişkenleri: `TRBIZ_API_KEY` (verilirse `/mcp` için `X-Api-Key` zorunlu), `TRBIZ_RATE_LIMIT_PER_MINUTE` (varsayılan 60/IP), `TRBIZ_ALLOWED_ORIGINS` (tarayıcıdan bağlanabilecek adresler; verilmezse yalnız yerel), `TRBIZ_TRUSTED_PROXIES` (ters vekilin adresi ya da ağı), `AllowedHosts` (sunucunun alan adı; verilmezse yalnız `localhost`).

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
| Bağımsız inceleme | Kodu görmemiş ayrı bir model oturumu | Bulguların hepsi düzeltildi ve testli (raporda tek tek) |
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

[![Prova kâğıdında kırmızı kalemle işaretlenmiş SQL enjeksiyonu](docs/img/prr.png)](https://omer-f-ylmz.github.io/agentic-portfoy/prr/)

### Kurulum ve kullanım

```bash
dotnet pack src/PrReview.Cli -o ./nupkg
dotnet tool install -g PrReview.Cli --add-source ./nupkg

prr review --base main --head feature/x          # yerel iki dal
prr review owner/repo#42 --format sarif --out prr.sarif
prr review owner/repo#42 --post                   # özet gösterir, 'evet' yazılınca COMMENT incelemesi gönderir
prr review --patch change.patch --offline         # LLM yok, yalnız analizör
```

LLM için Groq / NVIDIA / Mistral / Gemini / OpenRouter anahtarlarından herhangi biri ortam değişkeninde olmalı (ücretsiz katmanlar yeterli); yoksa yalnız derleyici ve hazır kurallar çalışır, rapor bunu yazar. `owner/repo#N` için `gh` girişi gerekir.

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

[Demodaki](https://omer-f-ylmz.github.io/agentic-portfoy/prr/) kayıt bu tablodan ayrı, sonraki bir koşudur (22 Aralık 2026). Sayfadaki “otuzunu art arda incele” düğmesi 20 hatanın 20'sini işaretler, 10 temiz değişikliğin 1'ine boşa not düşer.

Test üretici en zayıf parça: testlerden kaçan 8 hatanın 2-3'ünde hatayı kanıtlayan test üretiyor; ham önerilerin yarısı ya beklentiyi yanlış kuruyor ya da hiç mutant öldürmüyor. Kullanıcıya yalnız doğrulanmış testler gösterildiği için yanlış test çıktıya girmiyor. Ayrıntı: [`docs/p4-plan.md`](docs/p4-plan.md).

### Güvenlik

Saldırgan incelenen PR'ın yazarı kabul edilir. PR derleme dosyası (`.csproj`, `Directory.Build.*`, `.targets`, betik) ya da kaynak üretici kodu değiştiriyorsa derleme yapılmaz, süreç içi analize düşülür ve test üretimi atlanır (`--trust-build` ile aşılır). `--tests` PR kodunu çalıştırır; güvenilmeyen PR'larda yalnız tek kullanımlık ortamda kullanılmalı. Model çıktısından mention, link ve bilinen biçimdeki gizli anahtarlar temizlenir; GitHub'a gönderim insan onayı ister. Tehdit modeli, kendi incelememiz ve bağımsız incelemenin bulguları: [`docs/security-review-p4.md`](docs/security-review-p4.md).

---

## AVCI — kanıtlı site denetimi ve teklif taslağı

Bir web tasarımcısının en pahalı hatası, müşteriye sitesinde **olan** bir şeyi "yok" diye yazmaktır. AVCI, işletme sitelerini 14 konuda (mobil uyum, randevu, WhatsApp, yerel şema, analitik…) denetler, her "yok" için kanıt ister ve emin olamadığında "bilinmiyor" der. Sonra yalnız kanıtlı eksiklere dayanan kısa bir teklif taslağı yazar. **Mesaj göndermez;** taslaklar insanın önüne kuyruk olarak gelir.

| Katman | İçerik |
|---|---|
| `Avci.Fetch` | robots.txt'ye ve alan başına beklemeye uyan getirici. Bağlantı, denetlenen IP'ye açılır (SSRF ve DNS rebinding koruması), her yönlendirme yeniden denetlenir |
| `Avci.Audit` | 14 dedektör, bakım sayfası ayırıcı ve tek bir iddia kapısı: kanıtsız, eksik ya da betikle çizilen sayfada "yok" → "bilinmiyor" |
| `Avci.Render` | "Yok" adaylarına Chromium ile ikinci bakış. Tarayıcı ağa hiç çıkmaz; her isteği aynı getirici cevaplar |
| `Avci.Agent` | Taslak yazan ajan ve koddaki filtre: bağsız iddia, uydurma sayı, vaat ve baskı cümlesi içeren taslak geri döner. Site metni modele hiç gitmez |
| `Avci.Cli` | `avci audit`: JSONL işletme listesi → rapor ve onay kuyruğu; yarıda kalırsa kaldığı yerden sürer |

```bash
dotnet pack src/Avci.Cli -o ./nupkg
dotnet tool install -g Avci.Cli --add-source ./nupkg
avci audit --input isletmeler.jsonl --out cikti --sender gonderen.json
```

[![Lifte alınmış site ve 14 parçalı ekspertiz şeması](docs/img/avci.png)](https://omer-f-ylmz.github.io/agentic-portfoy/avci/)

### Ölçümler (AVCI)

| Ölçüt | Sonuç | Hedef |
|---|---|---|
| 48 yapay site, yanlış "yok" | **0** | 0 |
| 48 yapay site, doğruluk | %100 (672/672) | ≥ %98 |
| 48 yapay site, gerçek eksikleri bulma | %100 (200/200), 25 sn | — |
| 64 yabancı site (sahibini bir model oynadı), yanlış "yok" | ilk koşuda 10, düzeltmelerden sonra 1 (tartışmalı etiket) | 0 |
| 30 gerçek site, elle doğrulanan yanlış "yok" | **0 / 26 iddia** | 0 |
| 30 gerçek site, "bilinmiyor" oranı | %8,8 | ≤ %15 |
| Taslakta kural uyumu, bağsız iddia | %100 (82/82), 0 | %100, 0 |
| Taslağı modelin kendisinin yazması | ücretsiz zincir 67/82 · Claude 82/82 (gerisi hazır şablon) | — |

Rust kararı: ayrıştırma ve 14 dedektör ağır sayfada 14 ms; işletme başına sürenin %1'inden azı. Kazanç olmadığı için taşınmadı ([ölçüm](evals/avci-perf.md)).

Raporlar: [bench](evals/avci-audit-bench.md), [canlı örneklem](evals/avci-live-sample.md), [taslaklar](evals/avci-draft-eval.md), [plan](docs/p3-plan.md).

### Neler bozuldu, nasıl düzeltildi (AVCI)

- **Bench kendi kendini doğruluyordu:** siteleri de dedektörleri de aynı kişi yazınca sonuç %100 çıktı. Bağımsız bir eleştirmen 50 vaka kurdu, 50'si de yanlış iddia üretti. Kök neden Türkçe "İ" harfinin desenlere uymamasıydı.
- **Gerçek sitelerde 33 iddianın 8'i yanlıştı:** satılmış alan adı, zincirin şube sayfası ve bağlantısız WhatsApp numarası. Üçü de kural ve test oldu; ikinci koşuda 26 iddianın hepsi doğru.
- **Statik HTML yetmedi:** JavaScript ile eklenen özellikler 12 yanlış "yok" üretti; bu yüzden "yok" ancak çizilmiş sayfada da yoksa yazılıyor.

### Güvenlik (AVCI)

Saldırgan, taranan sitenin sahibi kabul edilir. Bağımsız inceleme 9 güvenlik bulgusu ve 10 işlev hatası çıkardı (bozuk gzip ile bütün partiyi düşürme, sonsuz döngüyle tarayıcıyı kilitleme gibi); hepsi düzeltildi ve testli: [`docs/security-review-p3.md`](docs/security-review-p3.md).

---

## Nöbetçi — site ve apartman operasyon ajanı

Site yöneticisinin günlük işini yürütür: sakinlerin mesajlarını okuyup iş emrine çevirir, **acil durumu dil modelini beklemeden ayırır**, süreleri izler, banka ekstresini dairelerle eşleştirir, gecikme tazminatını hesaplar, her sabah yapılacakları **onaya sunar** ve ay sonu raporunu yazar. Sohbet botu değildir: girdisi mesaj, ekstre ve takvim; çıktısı onay kuyruğudur.

[![Yönetim paneli: iki bloğun cephesi, her pencere bir daire](docs/img/nobetci.png)](https://omer-f-ylmz.github.io/agentic-portfoy/nobetci/)

*Panelin ilk sayfası binanın kendisidir: kırmızı pencere acil iş, sarı açık iş, kepenk gecikmiş aidat. Bütün veriler uydurmadır.*

| Katman | İçerik |
|---|---|
| `Nobetci.Core` | Acil kuralları ve yerel sınıflayıcı, iş emri ve süreler, borç defteri (KMK m. 20, TBK m. 100–102), banka eşleştirici, onay politikası, anahtarlı karma zinciriyle denetim izi, KVKK silme |
| `Nobetci.Agent` | Ayıklama, sabah nöbeti ve rapor ajanları. Hepsi model kapalıyken de kurallarla çalışır |
| `Nobetci.Web` | Sakin formu, takip sayfası, on sayfalık yönetim paneli, arka plan işleri. Betik dosyası yok, CSP `default-src 'none'` |

Modelin **yapamayacağı** şeyler kodla sağlanır: acil bir mesajı sıradan saymak, tutar yazmak, onaysız iş yapmak, rapora sayı uydurmak, mesaj göndermek (gönderen kod yoktur). Büyük harcama ve harcama sınırını yükseltmek iki kişinin, bir yönetici ile bir denetçinin onayını ister.

```bash
docker build -f Dockerfile.nobetci -t nobetci-web .
docker run -p 8080:8080 -e NOBETCI_DEMO=1 nobetci-web     # uydurma site; parolalar günlükte
```

Gerçek kurulumda anahtar ve kullanıcılar önce üretilir; uygulama anahtarsız başlamaz:

```bash
docker run --rm nobetci-web new-key                        # NOBETCI_KEY
docker run --rm nobetci-web hash-password '<parola>'       # kullanıcının özeti
docker run -p 8080:8080 -v nobetci-data:/app/data -e AllowedHosts=site.example.com -e NOBETCI_KEY='<anahtar>' \
  -e NOBETCI_USERS='ayse:manager:<özet>;mehmet:auditor:<özet>' nobetci-web
```

| Ortam değişkeni | Ne işe yarar |
|---|---|
| `NOBETCI_LLM=offline` | Dil modeli kapanır; bütün iş kurallar ve yerel sınıflayıcıyla yürür, hiçbir metin dışarı çıkmaz |
| `NOBETCI_DAILY_TOKENS` | Günlük token tavanı (varsayılan 300.000); dolunca gece yarısına kadar kurallar çalışır |
| `NOBETCI_TRUSTED_PROXIES` | Ters vekilin adresi ya da ağı |
| `NOBETCI_SITE_NAME` | İlk açılışta sitenin adı |

### Ölçümler (Nöbetçi)

Ölçüm verisini, kuralları görmemiş ayrı model oturumları yazdı. Dil modeli olmadan:

| Ölçüt | Sonuç | Hedef |
|---|---|---|
| Acil mesajı yakalama, hiç görülmemiş küme | **%97,5** (78/80); yalnız kuralla %76,3 | ≥ %92 |
| Yanlış alarm, aynı küme (üçte biri tuzak) | %14,2 (20/141) | ≤ %16 |
| Banka: yanlış otomatik eşleşme | **0** (270 bağımsız + 5.000 üretilmiş satır) | 0 |
| Banka: kendiliğinden eşleşme | %76–83; gerisi insana öneriyle gider | ≥ %70 |
| Yinelenen bildirimde yanlış birleştirme | 0 / 20 | ≤ %5 |
| Konuyu bulma | %86,5 | ≥ %75 |
| Onaysız uygulanan iş, enjeksiyonla harcama, raporda uydurma sayı | 0 · 0 · 0 | 0 |

Ücretsiz model zinciri açıkken, modelin hiç görmediği 197 mesajda:

| Ölçüt | Sonuç | Hedef |
|---|---|---|
| Geçerli model yanıtı | 197/197 | — |
| Konuyu bulma | **%96,9** (modelsiz %88,2) | ≥ %90 |
| Acil mesajı yakalama, yerel denetim ve model birlikte | **%98,6** (69/70) | ≥ %95 |
| Sabah nöbeti, 3 koşu | beklenen önerilerin tamamı; onaysız iş 0 | tamamı · 0 |

Raporlar: [ölçüm](evals/nobetci-eval-report.md), [plan ve sonuçlar](docs/p5-plan.md).

### Neler bozuldu, nasıl düzeltildi (Nöbetçi)

- **%100 sanılan acil yakalama aslında %58,6'ydı.** Kuralları ilk kümedeki hatalara bakarak düzeltmiştim; hiç görmediği ikinci kümede kural mesajların yarısına yakınını kaçırdı. İnsanlar tehlikenin adını söylemiyor: "merdiven boşluğu bembeyaz, inemiyoruz". Daha çok kural yazmak yerine süreç içinde çalışan 650 KB'lık bir sınıflayıcı eğitildi ve sonuç üçüncü, dokunulmamış bir kümeyle ölçüldü.
- **Model mesajların yarısında susuyordu:** canlı ölçümlerin birinde 197 mesajın yalnız 100'üne geçerli yanıt geldi ve konu başarısı %92'de kaldı. Düşünen modeller yanıt sınırını düşünerek bitirip boş dönüyordu. Boş yanıt artık yanıt sayılmıyor, sıradaki sağlayıcıya soruluyor.
- **Rapordaki sayılar doğru, cümle uydurmaydı:** model gecikmiş borç için "yasal süreçler işletilmektedir" yazdı. Artık her cümlede kayıttan gelen bir değer olmak zorunda; yasal işlem, neden ve plan sözleri geri çevriliyor.
- **Yan cümle alarmı susturuyordu:** "Annem düştü, kalkamıyor. Ben iyiyim" sıradan sayılıyordu. Yatıştıran söz artık yalnız kendi cümleciğini etkiliyor.
- **Yönetici ikinci onayı dolanabiliyordu:** harcama sınırını kendi yükseltip tek onayla harcayabiliyordu. Sınır da artık onaya tabi.

### Güvenlik ve KVKK (Nöbetçi)

Bağımsız inceleme 10 güvenlik bulgusu ve 10 işlev hatası çıkardı; ikisi yüksekti. Hepsi düzeltildi, her birinin testi var: [`docs/security-review-p5.md`](docs/security-review-p5.md).

---

## Omer.AgentKit

- `LlmRouter`: Groq → Mistral → NVIDIA → Groq (küçük model) → Gemini → OpenRouter sıralı failover, hata veren sağlayıcıya soğuma, boş yanıtta ve akışta ilk parçadan önce yedeğe geçiş. Sıra `AGENTKIT_CHAIN` ile değişir; Claude yalnız orada adı yazılırsa kullanılır
- `TokenBudget` / `BudgetChatClient`: çalıştırma başına token tavanı, aşımda `budget_exhausted`
- `AgentKit.Create(...)`: function invocation + bütçe + OpenTelemetry GenAI tracing hattı
- Guardrail'ler: `Untrusted.Wrap` (dış içeriği veri olarak sarar, sahte kapanış etiketlerini etkisizleştirir), injection sinyali tespiti, araç allowlist'i, onay gerektiren araç, şema doğrulamalı yapılandırılmış çıktı
- `WindowCounter`: kilit ve sınırlar için, saldırganın belleği dolduramayacağı sayaç
- `EvalRunner`: JSONL veri seti → kategori bazlı geçme oranı, token, p95 tablosu

## Test ve kalite

```bash
dotnet test                       # 1.852 test, birim + entegrasyon (LLM gerekmez)
dotnet run --project evals/Nobetci.Eval                     # Nöbetçi kabul kapıları (LLM gerekmez)
dotnet run --project evals/Avci.Bench -- --render           # AVCI bench'i, Chromium ile
TRBIZ_LIVE=1 dotnet test --filter Category=Live
dotnet run --project evals/TrBiz.Eval     # GROQ_API_KEY / GEMINI_API_KEY / OPENROUTER_API_KEY gerekir
pwsh evals/load.ps1                        # 2 süreç, 50 RPS × 30 sn
```

### Kalabalık testi

Beş projeyi yaklaşık bin yapay kullanıcı denedi: 695 apartman sakini, 80 salon müşterisi, 126 geliştirici, 300 iş aracı kullanıcısı, 64 site sahibi ve 100'den çok saldırgan. Kendi testlerimin görmediği 15 hata çıktı; en ciddisi, bir müşteriye **alınmamış randevunun "oluşturuldu"** denmesiydi. Hepsi düzeltildi ve testli. Veri sızıntısı, yetki aşımı ya da onaysız işlem çıkmadı. İlk koşunun ham sayıları, düzeltmeler ve bu testin neyi kanıtlamadığı: [`docs/kalabalik-testi.md`](docs/kalabalik-testi.md).

CI: her gönderimde derleme, bütün testler, AVCI bench'i, Nöbetçi kabul kapıları ve üç konteynerin duman testi; ayrıca haftalık CodeQL taraması ve aylık bağımlılık güncellemesi (Dependabot). API anahtarı CI'a ve GitHub Secrets'a konmaz; canlı model ölçümleri yerelde koşar.

Her projenin güvenlik incelemesi iki aşamalıdır; ikincisini kodu görmemiş ayrı bir model oturumu yapar ve her projede gerçek açıklar bulmuştur. Bildirim: [`SECURITY.md`](SECURITY.md). Lisans: [MIT](LICENSE).
