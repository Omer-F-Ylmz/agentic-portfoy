# PrReview canlı smoke

Tarih: 2026-12-18 22:33 UTC · model zinciri: ücretsiz sağlayıcılar (AgentKit) · analizör: süreç içi Roslyn

| PR | Beklenen | Tutulan bulgu | Eşleşme | Reddedilen | Token | Süre | Araçlar |
|---|---|---|---|---|---|---|---|
| B05 | 33 security | 33 security (agent) | evet | — | 2933 | 2.4 sn | 1 |
| B10 | 23 concurrency | 21 concurrency (agent) | evet | — | 3038 | 1.8 sn | 1 |
| C01 | temiz | — | evet | — | 10589 | 38.0 sn | 3 |

Sonuç: 3/3 PR beklenenle eşleşti.

## B05 — FindByAccount sorgusunu basitleştir

- **High security** `bench/Ledger/Storage.cs:33` (agent, güven 0.95): Kullanıcı girdisi doğrudan SQL sorgusuna ekleniyor, bu SQL enjeksiyonuna ve hatalı sorguya yol açar.  
  kanıt: `cmd.CommandText = "SELECT day, description, amount FROM entries WHERE account = '" + account + "' ORDER BY day";`
- araçlar: report_finding

## B10 — TryReserve: kilidi kaldırarak hızlandır

- **High concurrency** `bench/Ledger/Inventory.cs:21` (agent, güven 0.95): Lock kaldırıldığı için aynı anda birden fazla thread TryReserve çağırdığında stok değeri tutarsız olabilir, aşırı rezervasyon ve negatif stok oluşabilir.  
  kanıt: `if (!_stock.TryGetValue(sku, out var available) || available < quantity)`
- araçlar: report_finding

## C01 — Money.Negate

- araçlar: find_references, read_symbol, read_lines

