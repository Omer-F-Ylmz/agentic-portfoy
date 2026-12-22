using Nobetci.Core;

namespace Nobetci.Tests;

public class MoneyTests
{
    [Fact]
    public void Prints_in_turkish_format() => Assert.Equal("1.234.567,05 TL", new Money(123456705).ToString());

    [Fact]
    public void Fractions_of_a_kurus_are_an_input_error()
    {
        Assert.Equal(125050, Money.FromLira(1250.50m).Kurus);
        Assert.Throws<FormatException>(() => Money.FromLira(10.005m));
        Assert.Throws<FormatException>(() => Money.FromLira(decimal.MaxValue / 1000));
    }

    [Fact]
    public void Overflow_is_never_silent() => Assert.Throws<OverflowException>(() => new Money(long.MaxValue) + new Money(1));
}

public class LedgerTests
{
    private static DateOnly D(int m, int d, int y = 2026) => new(y, m, d);

    private static DebtItem Debt(int id, string period, decimal amount, DateOnly due) => new(id, period, "Aidat", Money.FromLira(amount), due.AddDays(-14), due);

    private static ReceiptItem Paid(int id, DateOnly day, decimal amount, string? period = null) => new(id, day, Money.FromLira(amount), period);

    [Fact]
    public void Thirty_days_late_costs_five_percent()
    {
        var s = Ledger.Compute([Debt(1, "2026-09", 1000, D(9, 15))], [], D(10, 15));
        Assert.Equal(Money.FromLira(50), s.FeeLeft);
        Assert.Equal(Money.FromLira(1050), s.Left);
        Assert.Equal(1, s.OverdueCount);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1.67)]
    [InlineData(10, 16.67)]
    [InlineData(45, 75)]
    [InlineData(90, 150)]
    public void Fee_runs_by_the_day_and_never_compounds(int days, decimal fee) =>
        Assert.Equal(Money.FromLira(fee), Ledger.Compute([Debt(1, "2026-09", 1000, D(9, 15))], [], D(9, 15).AddDays(days)).FeeLeft);

    [Fact]
    public void Due_date_on_a_holiday_moves_to_the_next_working_day()
    {
        // 29 October 2026 is Republic Day, a Thursday.
        Assert.Equal(D(10, 30), Ledger.EffectiveDue(D(10, 29)));
        Assert.True(Ledger.Compute([Debt(1, "2026-10", 1000, D(10, 29))], [], D(10, 30)).FeeLeft.IsZero);
        Assert.Equal(D(8, 17), Ledger.EffectiveDue(D(8, 15)));
    }

    [Fact]
    public void Partial_payment_covers_the_fee_first_and_then_the_principal()
    {
        var s = Ledger.Compute([Debt(1, "2026-09", 1000, D(9, 15))], [Paid(1, D(10, 15), 450)], D(10, 15));
        var line = Assert.Single(s.Lines);
        Assert.Equal((Money.FromLira(50), Money.FromLira(400), Money.FromLira(600)), (line.FeePaid, line.PrincipalPaid, line.PrincipalLeft));
        var later = Ledger.Compute([Debt(1, "2026-09", 1000, D(9, 15))], [Paid(1, D(10, 15), 450)], D(11, 14));
        Assert.Equal(Money.FromLira(30), later.FeeLeft);
    }

    [Fact]
    public void Payment_smaller_than_the_fee_leaves_the_principal_and_the_rest_of_the_fee()
    {
        var s = Ledger.Compute([Debt(1, "2026-09", 1000, D(9, 15))], [Paid(1, D(10, 15), 20)], D(10, 15));
        Assert.Equal((Money.FromLira(1000), Money.FromLira(30)), (s.PrincipalLeft, s.FeeLeft));
    }

    [Fact]
    public void Oldest_debt_is_paid_first_unless_the_payer_names_a_month()
    {
        DebtItem[] debts = [Debt(1, "2026-09", 1000, D(9, 15)), Debt(2, "2026-10", 1000, D(10, 15))];
        var oldest = Ledger.Compute(debts, [Paid(1, D(10, 14), 1048.33m)], D(10, 14));
        Assert.Equal([Money.Zero, Money.FromLira(1000)], oldest.Lines.Select(l => l.PrincipalLeft));
        var named = Ledger.Compute(debts, [Paid(1, D(10, 14), 1000, "2026-10")], D(10, 14));
        Assert.Equal([Money.FromLira(1000), Money.Zero], named.Lines.Select(l => l.PrincipalLeft));
    }

    [Fact]
    public void Money_paid_ahead_waits_as_credit_and_pays_the_next_charge()
    {
        DebtItem[] debts = [Debt(1, "2026-09", 1000, D(9, 15)), Debt(2, "2026-10", 1000, D(10, 15))];
        var before = Ledger.Compute(debts, [Paid(1, D(9, 10), 1500)], D(9, 20));
        Assert.Equal(Money.FromLira(500), before.Credit);
        var after = Ledger.Compute(debts, [Paid(1, D(9, 10), 1500)], D(10, 5));
        Assert.Equal((Money.Zero, Money.FromLira(500)), (after.Credit, after.PrincipalLeft));
    }

    [Fact]
    public void Rate_above_the_legal_limit_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Ledger.Compute([], [], D(1, 1), 0.0501m));
        Assert.Throws<ArgumentOutOfRangeException>(() => Ledger.Compute([], [], D(1, 1), -0.01m));
        Assert.True(Ledger.Compute([Debt(1, "2026-09", 1000, D(9, 15))], [], D(12, 15), 0m).FeeLeft.IsZero);
    }

    [Fact]
    public void Random_histories_keep_every_kurus()
    {
        var rnd = new Random(20261222);
        for (var run = 0; run < 400; run++)
        {
            var debts = Enumerable.Range(1, rnd.Next(1, 9)).Select(i =>
            {
                var issued = D(1, 1).AddDays(rnd.Next(0, 300));
                return new DebtItem(i, issued.ToString("yyyy-MM"), "Aidat", new Money(rnd.Next(1, 500_000)), issued, issued.AddDays(rnd.Next(0, 30)));
            }).ToList();
            var receipts = Enumerable.Range(1, rnd.Next(0, 9)).Select(i =>
                new ReceiptItem(i, D(1, 1).AddDays(rnd.Next(0, 340)), new Money(rnd.Next(1, 700_000)), rnd.Next(3) == 0 ? debts[rnd.Next(debts.Count)].Period : null)).ToList();
            var asOf = D(1, 1).AddDays(rnd.Next(0, 364));

            var s = Ledger.Compute(debts, receipts, asOf);
            Assert.Equal(s.Received, s.Lines.Sum(l => l.PrincipalPaid + l.FeePaid) + s.Credit);
            Assert.All(s.Lines, l =>
            {
                Assert.True(l.PrincipalLeft >= Money.Zero && l.PrincipalPaid >= Money.Zero && l.FeeLeft >= Money.Zero && l.FeePaid >= Money.Zero, l.ToString());
                Assert.True(l.PrincipalPaid <= l.Principal);
            });
            Assert.True(s.Credit.IsZero || s.Left.IsZero, "alacak varken borç açık kalmaz");
            var shuffled = Ledger.Compute(debts.OrderBy(_ => rnd.Next()), receipts.OrderBy(_ => rnd.Next()), asOf);
            Assert.Equal(s.Lines, shuffled.Lines);
            Assert.True(Ledger.Compute(debts, receipts, asOf.AddDays(1)).Lines.Where(l => debts.Single(d => d.Id == l.DebtId).IssuedOn <= asOf).Sum(l => l.Fee) >= s.Lines.Sum(l => l.Fee));
        }
    }
}

public class DeadlineTests
{
    private static readonly DateTimeOffset Friday = new(2026, 12, 18, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Emergencies_run_on_the_clock() =>
        Assert.Equal((Friday.AddMinutes(30), Friday.AddHours(24)), Deadlines.For(Priority.Emergency, Friday));

    [Fact]
    public void Working_days_skip_weekends_and_holidays()
    {
        var (assign, complete) = Deadlines.For(Priority.High, Friday);
        Assert.Equal(new DateTimeOffset(2026, 12, 21, 15, 0, 0, TimeSpan.Zero), assign);
        Assert.Equal(new DateTimeOffset(2026, 12, 23, 15, 0, 0, TimeSpan.Zero), complete);
        // 1 January 2027 is a holiday and a Friday.
        Assert.Equal(new DateOnly(2027, 1, 4), WorkingDays.Add(new DateOnly(2026, 12, 31), 1));
    }

    [Fact]
    public void Years_without_a_published_calendar_still_work() => Assert.Equal(new DateOnly(2031, 1, 6), WorkingDays.Add(new DateOnly(2031, 1, 3), 1));
}

public class OrderFlowTests
{
    [Fact]
    public void Closed_orders_do_not_move()
    {
        Assert.Empty(OrderFlow.Next(OrderState.Verified));
        Assert.False(OrderFlow.Can(OrderState.Open, OrderState.Done));
        Assert.True(OrderFlow.Can(OrderState.Done, OrderState.InProgress));
        Assert.All(Enum.GetValues<OrderState>(), s => Assert.DoesNotContain(s, OrderFlow.Next(s)));
    }
}

public class AuditChainTests
{
    private static List<AuditEntry> Chain(AuditChain c, int n)
    {
        var list = new List<AuditEntry>();
        for (var i = 0; i < n; i++) list.Add(c.Next(list.LastOrDefault(), DateTimeOffset.UnixEpoch.AddMinutes(i), "yonetici", "x", $"{{\"n\":{i}}}"));
        return list;
    }

    [Fact]
    public void Any_change_removal_or_swap_is_found()
    {
        var c = new AuditChain();
        Assert.Null(c.FirstBroken(Chain(c, 20)));
        var edited = Chain(c, 20);
        edited[7].Data = "{\"n\":99}";
        Assert.Equal(8, c.FirstBroken(edited));
        var removed = Chain(c, 20);
        removed.RemoveAt(4);
        Assert.Equal(5, c.FirstBroken(removed));
        var swapped = Chain(c, 20);
        (swapped[2], swapped[3]) = (swapped[3], swapped[2]);
        Assert.Equal(3, c.FirstBroken(swapped));
    }

    [Fact]
    public void Fields_cannot_borrow_characters_from_each_other()
    {
        var c = new AuditChain();
        Assert.NotEqual(c.HashOf(1, default, "ab", "c", "d", "0"), c.HashOf(1, default, "a", "bc", "d", "0"));
    }

    [Fact]
    public void Rebuilding_the_chain_needs_the_key()
    {
        var real = new AuditChain("gizli-anahtar-0123456789"u8.ToArray());
        var forged = Chain(new AuditChain(), 5);
        Assert.Equal(1, real.FirstBroken(forged));
        Assert.Null(real.FirstBroken(Chain(real, 5)));
    }
}
