using System.Globalization;

namespace Ledger;

public readonly record struct Money(decimal Amount, string Currency)
{
    public static Money Zero(string currency) => new(0m, currency);

    public Money Add(Money other)
    {
        EnsureSameCurrency(other);
        return this with { Amount = Amount + other.Amount };
    }

    public Money Subtract(Money other)
    {
        EnsureSameCurrency(other);
        return this with { Amount = Amount - other.Amount };
    }

    public Money Round() => this with { Amount = decimal.Round(Amount, 2, MidpointRounding.ToEven) };

    public IReadOnlyList<Money> Allocate(int parts)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(parts, 1);
        var cents = decimal.ToInt64(decimal.Round(Amount * 100m, 0, MidpointRounding.ToEven));
        var baseShare = cents / parts;
        var remainder = cents % parts;
        var result = new List<Money>(parts);
        for (var i = 0; i < parts; i++)
        {
            var share = baseShare + (i < remainder ? 1 : 0);
            result.Add(new Money(share / 100m, Currency));
        }
        return result;
    }

    public bool SameCurrency(Money other) =>
        string.Equals(Currency, other.Currency, StringComparison.OrdinalIgnoreCase);

    public override string ToString() => Amount.ToString("0.00", CultureInfo.InvariantCulture) + " " + Currency;

    private void EnsureSameCurrency(Money other)
    {
        if (!SameCurrency(other))
            throw new InvalidOperationException($"Currency mismatch: {Currency} vs {other.Currency}");
    }
}
