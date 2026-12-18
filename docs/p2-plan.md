# P2 — TrBiz MCP: Türkiye İş Verisi MCP Sunucusu (C#)

Amaç: KOBİ ve freelance iş akışlarında gereken Türkiye'ye özgü hesap ve doğrulamaları her MCP istemcisine (Claude Desktop/Code, Cursor, MAF ajanları) standart araçlar olarak açmak. P1, P3 ve P5 bu araçları kullanır.

Ölçülebilir hedef (kabul):
- Deterministik doğruluk %100 (tüm birim testleri yeşil, en az 80 test)
- LLM araç seçimi doğruluğu ≥ %90 (30 doğal dil görevi, doğru araç + doğru argüman)
- p95 < 300 ms (TCMB önbellekten) / 50 RPS yerel yük testi, hata oranı %0
- Güvenlik: semgrep, gitleaks, NuGet açık taraması, OWASP ZAP baseline → 0 yüksek/orta bulgu; araç açıklamaları sabit (tool poisoning yok)
- Stateless: Mcp-Session-Id olmadan çalışır, 2 bağımsız süreçte aynı sonuç

## Araçlar (8)

| Araç | Girdi | Çıktı | Kaynak |
|---|---|---|---|
| `get_exchange_rate` | currency, date? | alış/satış (döviz+efektif), bülten tarihi | TCMB today.xml / arşiv `kurlar/YYYYMM/DDMMYYYY.xml` |
| `convert_currency` | amount (TR biçimli metin), from, to, date? | tutar, kullanılan kur, bülten tarihi | TCMB (TRY çapraz) |
| `is_business_day` | date | iş günü mü, sebep (hafta sonu/tatil/yarım gün) | yerel tatil tablosu |
| `business_days_between` | start, end, includeStart? | iş günü sayısı, yarım günler, atlanan tatiller | yerel tatil tablosu |
| `list_holidays` | year | resmî tatiller + arefe yarım günleri | yerel tatil tablosu (2025–2028) |
| `calculate_vat` | amount, rate, mode (haric/dahil) | matrah, KDV, toplam | — |
| `calculate_withholding` | amount, vatRate, jobType? | KDV, tevkif edilen, satıcıya ödenecek; jobType yoksa `needs_input` + seçenekler | GİB KDV Genel Uygulama Tebliği tevkifat oranları |
| `validate_identifier` | type (vkn/tckn/iban), value | geçerli mi, sebep (yalnız algoritmik, dış sorgu yok) | algoritma |

Ortak kurallar: para girdileri metin alır ve `TrNumber` ile ayrıştırılır (12.500 → 12500); tarih `yyyy-MM-dd` veya `dd.MM.yyyy`; hatalar yapılandırılmış `{error, code, hint}`; hiçbir kişisel veri loglanmaz (TCKN/IBAN maskelenir).

## Mimari

```
src/TrBiz.Core        domain: Holidays, BusinessCalendar, Vat, Withholding, Identifiers, TcmbClient
src/TrBiz.Mcp         ASP.NET Core host: MCP (stateless Streamable HTTP, /mcp) + stdio modu, rate limit, opsiyonel API key, /health
tests/TrBiz.Tests     birim + entegrasyon (in-proc server + McpClient) + canlı TCMB (Category=Live)
evals/TrBiz.Eval      30 NL görev, AgentKit + MCP client araçları → araç seçimi raporu
```

Rust: tatil/iş günü hesabı ve doğrulayıcılar zaten hızlı; yük testinde darboğaz çıkarsa ölçülüp taşınır.

## Fazlar (her faz doğrulanmadan kapanmaz)

F1 Domain + birim testleri
- Tatil tablosu 2025–2028 (sabit milli tatiller + dini bayramlar + 28 Ekim ve arefe yarım günleri), her yıl kaynakla doğrulanır
- BusinessCalendar: iş günü, aralık sayımı, yarım gün sayımı
- Vat (dahil/hariç), Withholding (GİB tablosu, kaynak README'de)
- Identifiers: VKN (10 hane), TCKN (11 hane, 10. ve 11. hane kuralları), TR IBAN (26 karakter, mod-97)
- Kabul: ≥60 birim testi yeşil; her tatil yılı en az 1 bilinen tarih testiyle

F2 TCMB istemcisi
- today + arşiv; hafta sonu/tatil için önceki iş gününe geri gitme (en fazla 10 gün); 1 saat önbellek; 10 sn zaman aşımı; tekrar deneme
- XML ayrıştırma InvariantCulture; Unit (JPY 100) çevirimi
- Kabul: sahte HttpMessageHandler ile ≥12 test + 1 canlı test (Category=Live)

F3 MCP sunucusu
- Stateless HTTP (`/mcp`) + `--stdio`; girdi sınırları; yapılandırılmış hatalar; rate limiter (IP başına 60/dk); opsiyonel `X-Api-Key`; `/health`
- Kabul: McpClient ile in-proc entegrasyon testleri (tools/list 8 araç, her araç ≥1 çağrı), araç adı/açıklama snapshot testi

F4 Eval + yük
- 30 NL görev (JSONL), AgentKit ajanı MCP araçlarıyla; EvalRunner raporu README'ye
- Yük: 50 RPS × 30 sn; 2 süreç stateless testi
- Kabul: araç doğruluğu ≥ %90, p95 < 300 ms, hata %0

F5 Güvenlik
- gitleaks, semgrep (p/csharp, p/owasp-top-ten), `dotnet list package --vulnerable --include-transitive`, OWASP ZAP baseline (yerel Java), güvenlik skill'leriyle kod incelemesi (OWASP API Top 10 + Agentic ASI02/ASI04)
- Kabul: 0 yüksek/orta bulgu; düşükler gerekçeli

F6 Paket + belge
- README (mimari diyagram, araç tablosu, eval/yük tabloları, Claude Desktop/Code kurulumu, "neler bozuldu"), Dockerfile, v0.1.0 etiketi
- Canlı dağıtım: ücretsiz katmanlı host, Ömer onayıyla (hesap gerekir)

## Döngü
- 30 dakikada bir tur kontrolü; her tur bulunduğu fazı bitirip doğrular, sonra sıradakine geçer
- Her tur sonu: build + tüm testler + gitleaks; commit + push
