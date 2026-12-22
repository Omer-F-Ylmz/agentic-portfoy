using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Nobetci.Core;

/// <summary>Everything a monthly report may say in numbers. The keys are what the writer can use; the values come from the records.</summary>
public static class ReportFacts
{
    public static async Task<IReadOnlyDictionary<string, string>> CollectAsync(NobetciDb db, int siteId, string period, DateOnly today, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (!DateOnly.TryParseExact(period + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from)) throw new NobetciException("Dönem yyyy-AA biçiminde olmalı.");
        if (from > today) throw new NobetciException("Dönem henüz başlamadı.");
        var to = from.AddMonths(1);
        // A month that is still running is reported as it stands today, not with late fees that have not built up yet.
        var asOf = to > today ? today : to.AddDays(-1);
        var before = from.AddMonths(-1);
        var units = await db.Units.AsNoTracking().Where(u => u.SiteId == siteId).Select(u => u.Id).ToListAsync(ct).ConfigureAwait(false);
        var payments = await db.Payments.AsNoTracking().Where(p => units.Contains(p.UnitId) && p.Date >= before && p.Date < to).ToListAsync(ct).ConfigureAwait(false);
        var expenses = await db.Expenses.AsNoTracking().Where(e => e.SiteId == siteId && e.Date >= before && e.Date < to).ToListAsync(ct).ConfigureAwait(false);
        var issued = (await db.Charges.AsNoTracking().Where(c => units.Contains(c.UnitId) && c.Period == period).Select(c => c.Amount).ToListAsync(ct).ConfigureAwait(false)).Sum();
        var balances = await DuesService.BalancesAsync(db, siteId, asOf, ct).ConfigureAwait(false);
        var fromUtc = Start(from);
        var toUtc = Start(to);
        var orders = await db.Orders.AsNoTracking().Where(o => o.SiteId == siteId && o.CreatedAtUtc < toUtc).ToListAsync(ct).ConfigureAwait(false);
        var opened = orders.Where(o => o.CreatedAtUtc >= fromUtc).ToList();
        // An old month is told as it ended, not with what happened to its orders since.
        bool OpenAtEnd(WorkOrder o) => !(o.CompletedAtUtc < toUtc) && !(o.CancelledAtUtc < toUtc);
        var closed = orders.Where(o => o.CompletedAtUtc >= fromUtc && o.CompletedAtUtc < toUtc).ToList();
        var budget = await db.Sites.AsNoTracking().Where(s => s.Id == siteId).Select(s => s.MonthlyBudget).SingleAsync(ct).ConfigureAwait(false);

        var income = payments.Where(p => p.Date >= from).Sum(p => p.Amount);
        var incomeBefore = payments.Where(p => p.Date < from).Sum(p => p.Amount);
        var cost = expenses.Where(e => e.Date >= from).Sum(e => e.Amount);
        var costBefore = expenses.Where(e => e.Date < from).Sum(e => e.Amount);
        var late = balances.Where(b => !b.Statement.Overdue.IsZero).ToList();
        var top = opened.GroupBy(o => o.Category).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).FirstOrDefault();
        static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["donem"] = from.ToString("MMMM yyyy", CultureInfo.GetCultureInfo("tr-TR")),
            ["tarih"] = asOf.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture),
            ["daire_sayisi"] = N(units.Count),
            ["tahakkuk"] = issued.ToString(),
            ["tahsilat"] = income.ToString(),
            ["tahsilat_farki"] = Difference(income, incomeBefore),
            ["gider"] = cost.ToString(),
            ["gider_farki"] = Difference(cost, costBefore),
            ["ay_sonucu"] = income == cost ? "başa baş" : income > cost ? (income - cost) + " fazla" : (cost - income) + " açık",
            ["butce"] = budget.ToString(),
            ["butce_durumu"] = cost <= budget ? $"bütçenin {budget - cost} altında" : $"bütçenin {cost - budget} üstünde",
            ["geciken_daire"] = N(late.Count),
            ["geciken_tutar"] = late.Sum(b => b.Statement.Overdue).ToString(),
            ["acilan_is"] = N(opened.Count),
            ["biten_is"] = N(closed.Count),
            ["acik_is"] = N(orders.Count(OpenAtEnd)),
            ["acil_is"] = N(opened.Count(o => o.Priority == Priority.Emergency)),
            ["geciken_is"] = N(opened.Count(o => o.BreachedAtUtc < toUtc)),
            ["en_cok_konu"] = top is null ? "yok" : Labels.Of(top.Key),
            ["en_cok_konu_sayisi"] = N(top?.Count() ?? 0),
        };
    }

    private static DateTimeOffset Start(DateOnly day)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        return new DateTimeOffset(local, Deadlines.ToLocal(new DateTimeOffset(local, TimeSpan.Zero)).Offset).ToUniversalTime();
    }

    private static string Difference(Money now, Money before) =>
        now == before ? "geçen ayla aynı" : now > before ? $"geçen aydan {now - before} fazla" : $"geçen aydan {before - now} az";
}
