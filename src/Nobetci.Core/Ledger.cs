using TrBiz.Core;

namespace Nobetci.Core;

public sealed record DebtItem(int Id, string Period, string Title, Money Amount, DateOnly IssuedOn, DateOnly DueDate);

public sealed record ReceiptItem(int Id, DateOnly Date, Money Amount, string? Period = null);

/// <param name="Fee">Late fee that has built up so far, paid or not.</param>
public sealed record DebtLine(int DebtId, string Period, string Title, DateOnly DueDate, Money Principal, Money PrincipalPaid, Money Fee, Money FeePaid)
{
    public Money PrincipalLeft => Principal - PrincipalPaid;

    public Money FeeLeft => Fee - FeePaid;

    public Money Left => PrincipalLeft + FeeLeft;
}

public sealed record Statement(DateOnly AsOf, IReadOnlyList<DebtLine> Lines, Money Received, Money Credit)
{
    public Money PrincipalLeft => Lines.Sum(l => l.PrincipalLeft);

    public Money FeeLeft => Lines.Sum(l => l.FeeLeft);

    public Money Left => PrincipalLeft + FeeLeft;

    public Money Overdue => Lines.Where(l => Ledger.EffectiveDue(l.DueDate) < AsOf).Sum(l => l.Left);

    public int OverdueCount => Lines.Count(l => Ledger.EffectiveDue(l.DueDate) < AsOf && !l.Left.IsZero);
}

/// <summary>
/// The monthly late fee by date. When a general assembly changes the rate, days before the change keep the old one, so past
/// statements and paid fees do not move.
/// </summary>
public sealed class FeeRates
{
    private readonly (DateOnly From, decimal Monthly)[] _steps;

    public FeeRates(params IEnumerable<(DateOnly From, decimal Monthly)> steps)
    {
        ArgumentNullException.ThrowIfNull(steps);
        _steps = [.. steps.OrderBy(s => s.From)];
        if (_steps.Any(s => s.Monthly is < 0 or > Ledger.LegalMonthlyRate)) throw new ArgumentOutOfRangeException(nameof(steps), "Gecikme tazminatı aylık yüzde beşi geçemez.");
    }

    public static implicit operator FeeRates(decimal monthly) => FromDecimal(monthly);

    public static FeeRates FromDecimal(decimal monthly) => new((DateOnly.MinValue, monthly));

    /// <summary>Sum of rate times days over a span. Before the first step the first rate counts.</summary>
    public decimal Weight(DateOnly from, DateOnly to)
    {
        if (to <= from || _steps.Length == 0) return 0;
        decimal sum = 0;
        for (var i = 0; i < _steps.Length; i++)
        {
            var start = i == 0 || _steps[i].From < from ? from : _steps[i].From;
            var end = i + 1 < _steps.Length && _steps[i + 1].From < to ? _steps[i + 1].From : to;
            if (end > start) sum += _steps[i].Monthly * (end.DayNumber - start.DayNumber);
        }
        return sum;
    }
}

/// <summary>
/// Dues, payments and late fees of one unit, always worked out again from the charges and payments. Nothing calculated is
/// stored, so there is no balance that can drift from the records.
/// </summary>
public static class Ledger
{
    /// <summary>Condominium law no. 634, article 20: five percent a month for the days in delay, simple.</summary>
    public const decimal LegalMonthlyRate = 0.05m;

    private const int DaysInMonth = 30;

    private sealed class Open(DebtItem item, DateOnly due)
    {
        public DebtItem Item { get; } = item;
        public DateOnly Due { get; } = due;
        public Money Left { get; set; } = item.Amount;
        public Money FeeBefore { get; set; }
        public Money FeePaid { get; set; }
        public DateOnly FeeSince { get; set; } = due;

        public Money FeeAt(DateOnly day, FeeRates rates) => day <= FeeSince ? FeeBefore : FeeBefore + Money.Round(Left.Kurus * rates.Weight(FeeSince, day) / DaysInMonth);
    }

    /// <summary>
    /// Payments are used in date order. Each one goes first to the period the payer named, then to the oldest due date; within
    /// a debt it covers the fee before the principal (code of obligations, articles 100 to 102). What is left over waits as
    /// credit and pays the next charge on the day it is issued.
    /// </summary>
    public static Statement Compute(IEnumerable<DebtItem> debts, IEnumerable<ReceiptItem> receipts, DateOnly asOf, FeeRates? rates = null)
    {
        ArgumentNullException.ThrowIfNull(debts);
        ArgumentNullException.ThrowIfNull(receipts);
        rates ??= LegalMonthlyRate;

        var debtList = debts.Where(d => d.IssuedOn <= asOf).OrderBy(d => d.IssuedOn).ThenBy(d => d.Id).ToList();
        var receiptList = receipts.Where(r => r.Date <= asOf).OrderBy(r => r.Date).ThenBy(r => r.Id).ToList();
        if (debtList.Any(d => d.Amount < Money.Zero) || receiptList.Any(r => r.Amount < Money.Zero)) throw new ArgumentException("Borç ve ödeme eksi olamaz.");

        var open = new List<Open>();
        var credit = Money.Zero;
        var next = 0;

        void Issue(DateOnly upTo)
        {
            for (; next < debtList.Count && debtList[next].IssuedOn <= upTo; next++)
            {
                var debt = new Open(debtList[next], EffectiveDue(debtList[next].DueDate));
                open.Add(debt);
                credit = Pay(debt, credit, debt.Item.IssuedOn);
            }
        }

        Money Pay(Open debt, Money available, DateOnly day)
        {
            if (available.IsZero) return available;
            var fee = debt.FeeAt(day, rates);
            var toFee = Money.Min(available, fee - debt.FeePaid);
            debt.FeePaid += toFee;
            available -= toFee;
            var toPrincipal = Money.Min(available, debt.Left);
            if (toPrincipal.IsZero) return available;
            debt.FeeBefore = fee;
            if (day > debt.FeeSince) debt.FeeSince = day;
            debt.Left -= toPrincipal;
            return available - toPrincipal;
        }

        foreach (var receipt in receiptList)
        {
            Issue(receipt.Date);
            var left = receipt.Amount;
            foreach (var debt in open.OrderBy(d => d.Item.Period == receipt.Period ? 0 : 1).ThenBy(d => d.Due).ThenBy(d => d.Item.Id).ToList())
                left = Pay(debt, left, receipt.Date);
            credit += left;
        }
        Issue(asOf);

        var lines = open.OrderBy(d => d.Due).ThenBy(d => d.Item.Id)
            .Select(d => new DebtLine(d.Item.Id, d.Item.Period, d.Item.Title, d.Item.DueDate, d.Item.Amount, d.Item.Amount - d.Left, d.FeeAt(asOf, rates), d.FeePaid))
            .ToList();
        return new Statement(asOf, lines, receiptList.Sum(r => r.Amount), credit);
    }

    /// <summary>A due date on a weekend or public holiday moves to the next working day, in favour of the payer.</summary>
    public static DateOnly EffectiveDue(DateOnly due)
    {
        while (!WorkingDays.IsWorkingDay(due)) due = due.AddDays(1);
        return due;
    }
}

public static class WorkingDays
{
    /// <summary>Years after the published holiday calendar fall back to weekends only.</summary>
    public static bool IsWorkingDay(DateOnly day) =>
        TrHolidays.IsSupported(day.Year) ? BusinessCalendar.Inspect(day).IsBusinessDay : day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday);

    public static DateOnly Add(DateOnly from, int days)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(days);
        var day = from;
        while (days > 0)
        {
            day = day.AddDays(1);
            if (IsWorkingDay(day)) days--;
        }
        return day;
    }
}
