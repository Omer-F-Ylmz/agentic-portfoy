using Ledger;

namespace Ledger.Tests;

public class MoneyTests
{
    [Fact]
    public void Add_and_subtract_same_currency() =>
        Assert.Equal(new Money(7.5m, "TRY"), new Money(10m, "TRY").Add(new Money(2.5m, "TRY")).Subtract(new Money(5m, "TRY")));

    [Fact]
    public void Currency_mismatch_throws() =>
        Assert.Throws<InvalidOperationException>(() => new Money(1m, "TRY").Add(new Money(1m, "USD")));

    [Theory]
    [InlineData(10, 3, new[] { 3.34, 3.33, 3.33 })]
    [InlineData(0.05, 2, new[] { 0.03, 0.02 })]
    [InlineData(1, 1, new[] { 1.0 })]
    public void Allocate_distributes_every_cent(decimal amount, int parts, double[] expected)
    {
        var shares = new Money(amount, "TRY").Allocate(parts);
        Assert.Equal(expected.Select(e => (decimal)e), shares.Select(s => s.Amount));
        Assert.Equal(amount, shares.Sum(s => s.Amount));
    }

    [Fact]
    public void Allocate_rejects_zero_parts() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new Money(1m, "TRY").Allocate(0));

    [Fact]
    public void Round_is_bankers() => Assert.Equal(2.12m, new Money(2.125m, "TRY").Round().Amount);

    [Fact]
    public void Currency_comparison_is_culture_safe() =>
        Assert.True(new Money(1m, "try").SameCurrency(new Money(1m, "TRY")));

    [Fact]
    public void Formatting_is_invariant() => Assert.Equal("1234.50 EUR", new Money(1234.5m, "EUR").ToString());
}

public class AccountTests
{
    [Fact]
    public void Owner_is_required() => Assert.ThrowsAny<ArgumentException>(() => new Account("a1", null!, "TRY"));

    [Fact]
    public void Withdraw_more_than_balance_throws()
    {
        var a = new Account("a1", " Ayşe ", "TRY");
        a.Deposit(10m);
        Assert.Throws<InvalidOperationException>(() => a.Withdraw(11m));
        Assert.Equal("Ayşe", a.Owner);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void Non_positive_amounts_are_rejected(decimal amount)
    {
        var a = new Account("a1", "x", "TRY");
        Assert.Throws<ArgumentOutOfRangeException>(() => a.Deposit(amount));
        Assert.Throws<ArgumentOutOfRangeException>(() => a.Withdraw(amount));
    }

    [Fact]
    public void Transfer_moves_money()
    {
        var a = new Account("a", "x", "TRY");
        var b = new Account("b", "y", "TRY");
        a.Deposit(100m);
        Account.Transfer(a, b, 40m);
        Assert.Equal((60m, 40m), (a.Balance.Amount, b.Balance.Amount));
    }

    [Fact]
    public void Failed_transfer_changes_nothing()
    {
        var a = new Account("a", "x", "TRY");
        var b = new Account("b", "y", "USD");
        a.Deposit(100m);
        Assert.Throws<InvalidOperationException>(() => Account.Transfer(a, b, 40m));
        Assert.Equal(100m, a.Balance.Amount);
    }
}

public class InventoryTests
{
    [Fact]
    public void Reserve_and_release()
    {
        var inv = new Inventory();
        inv.Restock("sku", 5);
        Assert.True(inv.TryReserve("sku", 3));
        Assert.False(inv.TryReserve("sku", 3));
        inv.Release("sku", 2);
        Assert.Equal(4, inv.Available("sku"));
    }

    [Fact]
    public void Unknown_sku_cannot_be_reserved() => Assert.False(new Inventory().TryReserve("nope", 1));

    [Fact]
    public async Task Parallel_reservations_never_oversell()
    {
        var inv = new Inventory();
        inv.Restock("sku", 100);
        var results = await Task.WhenAll(Enumerable.Range(0, 400).Select(_ => Task.Run(() => inv.TryReserve("sku", 1))));
        Assert.Equal(100, results.Count(r => r));
        Assert.Equal(0, inv.Available("sku"));
    }
}

public class DateMathTests
{
    [Theory]
    [InlineData("2026-12-14", "2026-12-21", 5)]
    [InlineData("2026-12-19", "2026-12-21", 0)]
    [InlineData("2026-12-14", "2026-12-14", 0)]
    public void Business_days_end_exclusive(string from, string to, int expected) =>
        Assert.Equal(expected, DateMath.BusinessDaysBetween(DateOnly.Parse(from, System.Globalization.CultureInfo.InvariantCulture), DateOnly.Parse(to, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void Reversed_range_throws() =>
        Assert.Throws<ArgumentException>(() => DateMath.BusinessDaysBetween(new DateOnly(2026, 2, 2), new DateOnly(2026, 2, 1)));

    [Theory]
    [InlineData(2026, 1, 31, 1, 2026, 2, 28)]
    [InlineData(2024, 1, 31, 1, 2024, 2, 29)]
    [InlineData(2026, 3, 15, -3, 2025, 12, 15)]
    public void Add_months_clamps(int y, int m, int d, int add, int ey, int em, int ed) =>
        Assert.Equal(new DateOnly(ey, em, ed), DateMath.AddMonthsClamped(new DateOnly(y, m, d), add));

    [Fact]
    public void Month_end_and_overdue()
    {
        Assert.Equal(new DateOnly(2026, 2, 28), DateMath.MonthEnd(new DateOnly(2026, 2, 10)));
        Assert.False(DateMath.IsOverdue(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 1)));
        Assert.True(DateMath.IsOverdue(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 2)));
    }
}

public sealed class StorageTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ledger-" + Guid.NewGuid().ToString("N")[..8]);

    public StorageTests() => Directory.CreateDirectory(_dir);

    [Fact]
    public async Task Statement_round_trip()
    {
        var path = Path.Combine(_dir, "s.csv");
        await StatementFiles.WriteAsync(path, [new Entry(new DateOnly(2026, 12, 1), "Kira \"Aralık\"", -1500m), new Entry(new DateOnly(2026, 12, 2), "Maaş", 30000m)]);
        var text = await StatementFiles.ReadAllAsync(path);
        Assert.Equal("2026-12-01,\"Kira \"\"Aralık\"\"\",-1500.00\n2026-12-02,\"Maaş\",30000.00\n", text);
    }

    [Fact]
    public async Task Cancelled_write_throws()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            StatementFiles.WriteAsync(Path.Combine(_dir, "c.csv"), [new Entry(default, "x", 1m)], cts.Token));
    }

    [Fact]
    public void Repository_is_parameterised()
    {
        var repo = new LedgerRepository($"Data Source={Path.Combine(_dir, "l.db")};Pooling=False");
        repo.EnsureSchema();
        repo.Add("acc-1", new Entry(new DateOnly(2026, 1, 2), "a", 1.5m));
        repo.Add("acc-2", new Entry(new DateOnly(2026, 1, 1), "b", 2m));
        Assert.Single(repo.FindByAccount("acc-1"));
        Assert.Empty(repo.FindByAccount("x' OR '1'='1"));
        Assert.Equal(3.5m, StatementFiles.Total([.. repo.FindByAccount("acc-1"), .. repo.FindByAccount("acc-2")]));
    }

    [Fact]
    public void Attachments_cannot_escape_root()
    {
        var store = new AttachmentStore(_dir);
        File.WriteAllText(Path.Combine(_dir, "ok.txt"), "hi");
        Assert.Equal("hi", store.Read("ok.txt"));
        Assert.Throws<UnauthorizedAccessException>(() => store.Read(Path.Combine("..", "secret.txt")));
        Assert.Throws<UnauthorizedAccessException>(() => store.ResolvePath(Path.GetFullPath(Path.Combine(_dir, "..", "x"))));
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}
