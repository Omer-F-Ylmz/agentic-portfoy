using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Nobetci.Core;

public sealed record UnitBalance(int UnitId, string Code, Statement Statement);

public sealed class DuesService(NobetciStore store)
{
    /// <summary>Issues one charge per unit for a month. Running it again for the same period and title adds nothing.</summary>
    public Task<int> IssueAsync(int siteId, string period, string title, Money amount, DateOnly dueDate, string user, CancellationToken ct = default)
    {
        if (!DateOnly.TryParseExact(period + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) throw new NobetciException("Dönem yyyy-AA biçiminde olmalı.");
        if (amount <= Money.Zero) throw new NobetciException("Tutar sıfırdan büyük olmalı.");
        var name = OrderService.Plain(title, 60);
        if (name.Length < 2) throw new NobetciException("Borç adı gerekli.");
        return store.WriteAsync(user, async w =>
        {
            var today = Deadlines.LocalDate(w.Now);
            if (dueDate < today) throw new NobetciException("Son ödeme tarihi geçmişte olamaz.");
            var units = await w.Db.Units.Where(u => u.SiteId == siteId).Select(u => u.Id).ToListAsync(ct).ConfigureAwait(false);
            var have = await w.Db.Charges.Where(c => units.Contains(c.UnitId) && c.Period == period && c.Title == name).Select(c => c.UnitId).ToListAsync(ct).ConfigureAwait(false);
            var added = units.Except(have).ToList();
            foreach (var id in added) w.Db.Charges.Add(new Charge { UnitId = id, Period = period, Title = name, Amount = amount, IssuedOn = today, DueDate = dueDate });
            if (added.Count > 0) await w.AuditAsync("dues.issued", new { period, units = added.Count, kurus = amount.Kurus, dueDate }, ct).ConfigureAwait(false);
            return added.Count;
        }, ct);
    }

    public Task<int> RecordPaymentAsync(int siteId, int unitId, Money amount, DateOnly date, string? period, string user, CancellationToken ct = default)
    {
        if (amount <= Money.Zero) throw new NobetciException("Tutar sıfırdan büyük olmalı.");
        return store.WriteAsync(user, async w =>
        {
            if (!await w.Db.Units.AnyAsync(u => u.Id == unitId && u.SiteId == siteId, ct).ConfigureAwait(false)) throw new NobetciException("Daire bulunamadı.");
            var today = Deadlines.LocalDate(w.Now);
            if (date > today) throw new NobetciException("Ödeme tarihi gelecekte olamaz.");
            if (date < today.AddYears(-10)) throw new NobetciException("Ödeme tarihi on yıldan eski olamaz.");
            var payment = new Payment { UnitId = unitId, Amount = amount, Date = date, Period = period };
            w.Db.Payments.Add(payment);
            await w.Db.SaveChangesAsync(ct).ConfigureAwait(false);
            await w.AuditAsync("payment.recorded", new { payment = payment.Id, unit = unitId, kurus = amount.Kurus, date }, ct).ConfigureAwait(false);
            return payment.Id;
        }, ct);
    }

    public static async Task<Statement> StatementAsync(NobetciDb db, int unitId, DateOnly asOf, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var unit = await db.Units.AsNoTracking().SingleAsync(u => u.Id == unitId, ct).ConfigureAwait(false);
        return (await BalancesAsync(db, unit.SiteId, asOf, ct, unitId).ConfigureAwait(false)).Single().Statement;
    }

    public static async Task<IReadOnlyList<UnitBalance>> BalancesAsync(NobetciDb db, int siteId, DateOnly asOf, CancellationToken ct = default, int? onlyUnit = null)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rates = await RatesAsync(db, siteId, ct).ConfigureAwait(false);
        var units = await db.Units.AsNoTracking().Where(u => u.SiteId == siteId && (onlyUnit == null || u.Id == onlyUnit)).ToListAsync(ct).ConfigureAwait(false);
        var ids = units.ConvertAll(u => u.Id);
        var charges = (await db.Charges.AsNoTracking().Where(c => ids.Contains(c.UnitId)).ToListAsync(ct).ConfigureAwait(false)).ToLookup(c => c.UnitId);
        var payments = (await db.Payments.AsNoTracking().Where(p => ids.Contains(p.UnitId)).ToListAsync(ct).ConfigureAwait(false)).ToLookup(p => p.UnitId);
        return [.. units.OrderBy(u => u.Block, StringComparer.Ordinal).ThenBy(u => u.No).Select(u => new UnitBalance(u.Id, u.Code, Ledger.Compute(
            charges[u.Id].Select(c => new DebtItem(c.Id, c.Period, c.Title, c.Amount, c.IssuedOn, c.DueDate)),
            payments[u.Id].Select(p => new ReceiptItem(p.Id, p.Date, p.Amount, p.Period)), asOf, rates)))];
    }

    public static async Task<FeeRates> RatesAsync(NobetciDb db, int siteId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var steps = await db.LateFees.AsNoTracking().Where(r => r.SiteId == siteId).ToListAsync(ct).ConfigureAwait(false);
        return steps.Count == 0 ? Ledger.LegalMonthlyRate : new FeeRates(steps.Select(s => (s.From, s.Monthly)));
    }

    public static async Task<decimal> CurrentRateAsync(NobetciDb db, int siteId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        return await db.LateFees.AsNoTracking().Where(r => r.SiteId == siteId).OrderByDescending(r => r.From).Select(r => (decimal?)r.Monthly).FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? Ledger.LegalMonthlyRate;
    }

    /// <summary>The reminder is written by code from the ledger. No model takes part, and no other flat is mentioned.</summary>
    public static Reminder? ReminderFor(UnitBalance balance, string siteName)
    {
        ArgumentNullException.ThrowIfNull(balance);
        var s = balance.Statement;
        if (s.Overdue.IsZero) return null;
        var lines = s.Lines.Where(l => Ledger.EffectiveDue(l.DueDate) < s.AsOf && !l.Left.IsZero)
            .Select(l => $"{l.Period} {l.Title}: {l.PrincipalLeft}" + (l.FeeLeft.IsZero ? "" : $" ve {l.FeeLeft} gecikme tazminatı"));
        var body = $"Merhaba, {siteName} {balance.Code} numaralı daire için {s.AsOf:dd.MM.yyyy} itibarıyla vadesi geçmiş {s.Overdue} ödeme görünüyor. {string.Join("; ", lines)}. " +
                   "Ödediyseniz dekontu yönetime iletmeniz yeterli. Ödeme planı için yönetimle görüşebilirsiniz.";
        return new Reminder(balance.UnitId, s.Overdue.Kurus, body);
    }
}

public sealed record ImportResult(int Added, int AlreadyThere, int Matched, int Suggested, IReadOnlyList<string> Errors);

public sealed class BankService(NobetciStore store, SenderKeys keys)
{
    /// <summary>Rows written in one transaction. A resident's emergency must not wait for a whole year of bank rows.</summary>
    private const int BatchRows = 200;

    /// <summary>
    /// Reads a statement in batches. If it stops half way, uploading the same file again goes on where it stopped, because every
    /// row is known by its reference.
    /// </summary>
    public async Task<ImportResult> ImportAsync(int siteId, string csv, string user, CancellationToken ct = default)
    {
        var file = StatementCsv.Parse(csv);
        var today = Deadlines.LocalDate(store.Time.GetUtcNow());
        var errors = file.Errors.ToList();
        errors.AddRange(file.Rows.Where(r => r.Date > today).Select(r => $"{r.Date:dd.MM.yyyy} tarihli satır atlandı: gelecek tarih"));
        int before;
        await using (var db = store.Read()) before = await db.Transactions.Where(t => t.SiteId == siteId).MaxAsync(t => (int?)t.Id, ct).ConfigureAwait(false) ?? 0;
        int added = 0, there = 0, matched = 0, suggested = 0;
        foreach (var batch in file.Rows.Where(r => r.Date <= today).OrderBy(r => r.Date).Chunk(BatchRows))
        {
            var r = await store.WriteAsync(user, w => ImportBatchAsync(w, siteId, batch, before, ct), ct).ConfigureAwait(false);
            (added, there, matched, suggested) = (added + r.Added, there + r.AlreadyThere, matched + r.Matched, suggested + r.Suggested);
        }
        await store.WriteAsync(user, async w =>
        {
            await w.AuditAsync("bank.imported", new { added, there, matched, suggested }, ct).ConfigureAwait(false);
            return 0;
        }, ct).ConfigureAwait(false);
        return new ImportResult(added, there, matched, suggested, errors);
    }

    private async Task<ImportResult> ImportBatchAsync(WriteScope w, int siteId, StatementRow[] rows, int before, CancellationToken ct)
    {
        var references = rows.Select(r => r.Reference).ToList();
        var known = (await w.Db.Transactions.Where(t => t.SiteId == siteId && references.Contains(t.Reference)).Select(t => t.Reference).ToListAsync(ct).ConfigureAwait(false)).ToHashSet(StringComparer.Ordinal);
        var days = rows.Select(r => r.Date).Distinct().ToList();
        var earlier = (await w.Db.Transactions.AsNoTracking().Where(t => t.SiteId == siteId && t.Id <= before && days.Contains(t.Date)).ToListAsync(ct).ConfigureAwait(false)).ToLookup(t => (t.Date, t.Amount));
        var book = await AccountBook.LoadAsync(w.Db, siteId, ct).ConfigureAwait(false);
        int added = 0, there = 0, matched = 0, suggested = 0;
        foreach (var row in rows)
        {
            if (!known.Add(row.Reference))
            {
                there++;
                continue;
            }
            var key = keys.For(row.Iban);
            var m = BankMatcher.Match(row.Date, row.Amount, row.Sender, row.Description, key, book.At(row.Date));
            // Without a bank reference a row is known by its text, and banks word the same payment differently in two files.
            var twin = m.State != TransactionState.Ignored && earlier[(row.Date, row.Amount)].Any(t => (StatementCsv.IsMadeUp(row.Reference) || StatementCsv.IsMadeUp(t.Reference)) &&
                (key is not null && t.SenderKey is not null ? key == t.SenderKey : TrFold.Fold(row.Sender) == TrFold.Fold(t.Sender)));
            if (twin) m = m with { State = TransactionState.Suggested, Reasons = "aynı gün, aynı kişiden, aynı tutarda bir hareket zaten kayıtlı; aynı ödeme olabilir" + (m.Reasons.Length > 0 ? "; " + m.Reasons : "") };
            var t = new BankTransaction
            {
                SiteId = siteId, Reference = row.Reference, Date = row.Date, Amount = row.Amount, Sender = row.Sender, Description = row.Description, SenderKey = key,
                State = m.State, UnitId = m.UnitId ?? (m.Candidates.Count > 0 ? m.Candidates[0] : null), Period = m.Period, Reasons = m.Reasons, DecidedBy = m.State == TransactionState.Matched ? "kural" : null,
            };
            w.Db.Transactions.Add(t);
            await w.Db.SaveChangesAsync(ct).ConfigureAwait(false);
            added++;
            if (m.State == TransactionState.Matched)
            {
                matched++;
                // A paid charge no longer fits the next payment of the same amount.
                book.Paid(await AddPaymentAsync(w, t, m.UnitId!.Value, ct).ConfigureAwait(false));
            }
            else if (m.State == TransactionState.Suggested) suggested++;
        }
        return new ImportResult(added, there, matched, suggested, []);
    }

    /// <summary>All accounts of a site in memory, so that thousands of rows do not read the whole ledger thousands of times.</summary>
    private sealed class AccountBook
    {
        private readonly List<Unit> _units;
        private readonly Dictionary<int, List<DebtItem>> _debts;
        private readonly Dictionary<int, List<ReceiptItem>> _receipts;
        private readonly ILookup<int, string> _senders;
        private readonly FeeRates _rates;
        private readonly List<MatchUnit> _view = [];
        private DateOnly? _day;

        private AccountBook(List<Unit> units, Dictionary<int, List<DebtItem>> debts, Dictionary<int, List<ReceiptItem>> receipts, ILookup<int, string> senders, FeeRates rates) =>
            (_units, _debts, _receipts, _senders, _rates) = (units, debts, receipts, senders, rates);

        public static async Task<AccountBook> LoadAsync(NobetciDb db, int siteId, CancellationToken ct)
        {
            var units = await db.Units.AsNoTracking().Include(u => u.Residents).Where(u => u.SiteId == siteId).ToListAsync(ct).ConfigureAwait(false);
            var mine = db.Units.Where(u => u.SiteId == siteId).Select(u => u.Id);
            var charges = await db.Charges.AsNoTracking().Where(c => mine.Contains(c.UnitId)).ToListAsync(ct).ConfigureAwait(false);
            var payments = await db.Payments.AsNoTracking().Where(p => mine.Contains(p.UnitId)).ToListAsync(ct).ConfigureAwait(false);
            var senders = await db.KnownSenders.AsNoTracking().Where(k => mine.Contains(k.UnitId)).ToListAsync(ct).ConfigureAwait(false);
            return new AccountBook(units,
                charges.GroupBy(c => c.UnitId).ToDictionary(g => g.Key, g => g.Select(c => new DebtItem(c.Id, c.Period, c.Title, c.Amount, c.IssuedOn, c.DueDate)).ToList()),
                payments.GroupBy(p => p.UnitId).ToDictionary(g => g.Key, g => g.Select(p => new ReceiptItem(p.Id, p.Date, p.Amount, p.Period)).ToList()),
                senders.ToLookup(k => k.UnitId, k => k.SenderKey), await DuesService.RatesAsync(db, siteId, ct).ConfigureAwait(false));
        }

        public IReadOnlyList<MatchUnit> At(DateOnly day)
        {
            if (_day == day) return _view;
            _day = day;
            _view.Clear();
            _view.AddRange(_units.Select(u => View(u, day)));
            return _view;
        }

        public void Paid(Payment p)
        {
            if (!_receipts.TryGetValue(p.UnitId, out var list)) _receipts[p.UnitId] = list = [];
            list.Add(new ReceiptItem(p.Id, p.Date, p.Amount, p.Period));
            if (_day is { } day && _units.FindIndex(u => u.Id == p.UnitId) is >= 0 and var i) _view[i] = View(_units[i], day);
        }

        private MatchUnit View(Unit u, DateOnly day)
        {
            var s = Ledger.Compute(_debts.GetValueOrDefault(u.Id) ?? [], _receipts.GetValueOrDefault(u.Id) ?? [], day, _rates);
            return new MatchUnit(u.Id, u.Block, u.No, [.. u.Residents.Select(r => r.Name)], [.. _senders[u.Id]], s.Left, OpenAmounts(s));
        }
    }

    /// <summary>A person decides. The sender's account is remembered (as a keyed digest), so next month needs no one.</summary>
    public Task ConfirmAsync(int siteId, int transactionId, int unitId, string user, CancellationToken ct = default) =>
        store.WriteAsync(user, async w =>
        {
            var t = await FindOpenAsync(w, siteId, transactionId, ct).ConfigureAwait(false);
            if (t.Amount <= Money.Zero) throw new NobetciException("Giden ödeme daireye yazılamaz.");
            if (!await w.Db.Units.AnyAsync(u => u.Id == unitId && u.SiteId == siteId, ct).ConfigureAwait(false)) throw new NobetciException("Daire bulunamadı.");
            t.State = TransactionState.Matched;
            t.UnitId = unitId;
            t.DecidedBy = user;
            await AddPaymentAsync(w, t, unitId, ct).ConfigureAwait(false);
            if (t.SenderKey is { } key && !await w.Db.KnownSenders.AnyAsync(k => k.SenderKey == key && k.UnitId == unitId, ct).ConfigureAwait(false))
                w.Db.KnownSenders.Add(new KnownSender { SenderKey = key, UnitId = unitId });
            return 0;
        }, ct);

    public Task IgnoreAsync(int siteId, int transactionId, string user, CancellationToken ct = default) =>
        store.WriteAsync(user, async w =>
        {
            var t = await FindOpenAsync(w, siteId, transactionId, ct).ConfigureAwait(false);
            t.State = TransactionState.Ignored;
            t.UnitId = null;
            t.DecidedBy = user;
            await w.AuditAsync("bank.ignored", new { transaction = t.Id }, ct).ConfigureAwait(false);
            return 0;
        }, ct);

    /// <summary>Takes a wrong match back: the payment is removed and the row waits for a person again.</summary>
    public Task UndoAsync(int siteId, int transactionId, string user, CancellationToken ct = default) =>
        store.WriteAsync(user, async w =>
        {
            var t = await w.Db.Transactions.SingleOrDefaultAsync(x => x.Id == transactionId && x.SiteId == siteId, ct).ConfigureAwait(false) ?? throw new NobetciException("Banka hareketi bulunamadı.");
            if (t.State is not (TransactionState.Matched or TransactionState.Ignored)) throw new NobetciException("Geri alınacak bir karar yok.");
            var payment = await w.Db.Payments.SingleOrDefaultAsync(p => p.BankTransactionId == t.Id, ct).ConfigureAwait(false);
            var unit = payment?.UnitId;
            if (payment is not null) w.Db.Payments.Remove(payment);
            if (t.SenderKey is { } key && unit is not null) w.Db.KnownSenders.RemoveRange(await w.Db.KnownSenders.Where(k => k.SenderKey == key && k.UnitId == unit).ToListAsync(ct).ConfigureAwait(false));
            t.State = TransactionState.Suggested;
            t.DecidedBy = null;
            t.Reasons = "önceki karar geri alındı";
            await w.AuditAsync("bank.undone", new { transaction = t.Id, unit }, ct).ConfigureAwait(false);
            return 0;
        }, ct);

    private static async Task<BankTransaction> FindOpenAsync(WriteScope w, int siteId, int id, CancellationToken ct)
    {
        var t = await w.Db.Transactions.SingleOrDefaultAsync(x => x.Id == id && x.SiteId == siteId, ct).ConfigureAwait(false) ?? throw new NobetciException("Banka hareketi bulunamadı.");
        return t.State is TransactionState.New or TransactionState.Suggested ? t : throw new NobetciException("Bu hareket için karar verilmiş.");
    }

    private static async Task<Payment> AddPaymentAsync(WriteScope w, BankTransaction t, int unitId, CancellationToken ct)
    {
        var payment = new Payment { UnitId = unitId, Amount = t.Amount, Date = t.Date, Period = t.Period, BankTransactionId = t.Id };
        w.Db.Payments.Add(payment);
        await w.AuditAsync("bank.matched", new { transaction = t.Id, unit = unitId, kurus = t.Amount.Kurus, by = t.DecidedBy == "kural" ? "rule" : "person" }, ct).ConfigureAwait(false);
        await w.Db.SaveChangesAsync(ct).ConfigureAwait(false);
        return payment;
    }

    /// <summary>What a payer would normally send: any single open charge with or without its fee, or the oldest ones together.</summary>
    public static IReadOnlyList<Money> OpenAmounts(Statement s)
    {
        ArgumentNullException.ThrowIfNull(s);
        var amounts = new HashSet<Money>();
        Money principal = Money.Zero, all = Money.Zero;
        foreach (var l in s.Lines.Where(l => !l.Left.IsZero))
        {
            principal += l.PrincipalLeft;
            all += l.Left;
            amounts.UnionWith([l.PrincipalLeft, l.Left, principal, all]);
        }
        amounts.Remove(Money.Zero);
        return [.. amounts];
    }
}
