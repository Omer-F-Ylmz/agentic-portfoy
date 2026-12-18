# agentic-portfoy

.NET 10 üzerinde, ölçülmüş ve test edilmiş agentic AI sistemleri. Ortak bir ajan çekirdeği (`Omer.AgentKit`) ve onun üzerine kurulan projeler.

| Proje | Durum | Ne yapar |
|---|---|---|
| [Omer.AgentKit](#omeragentkit) | ✅ | Ücretsiz LLM sağlayıcıları arasında failover, token bütçesi, tracing, guardrail'ler, eval koşucusu |
| [TrBiz MCP](#trbiz-mcp--türkiye-iş-verisi-mcp-sunucusu) | ✅ | Türkiye'ye özgü iş hesapları ve doğrulamaları için C# MCP sunucusu |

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
