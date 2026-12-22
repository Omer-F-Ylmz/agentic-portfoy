using System.Globalization;

namespace Nobetci.Core;

/// <summary>An amount in whole kuruş. Dues and payments never pass through floating point.</summary>
public readonly record struct Money(long Kurus) : IComparable<Money>
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");

    public static Money Zero => default;

    public bool IsZero => Kurus == 0;

    public decimal Lira => Kurus / 100m;

    /// <summary>Exact conversion: an amount with a fraction of a kuruş is an input error and not something to round away.</summary>
    public static Money FromLira(decimal lira)
    {
        var kurus = lira * 100m;
        if (kurus != decimal.Truncate(kurus)) throw new FormatException("Tutar kuruştan küçük kesir içeriyor.");
        if (Math.Abs(kurus) > 100_000_000_000m) throw new FormatException("Tutar çok büyük.");
        return new Money((long)kurus);
    }

    public static Money Round(decimal kurus) => new((long)decimal.Round(kurus, 0, MidpointRounding.AwayFromZero));

    public static Money Min(Money a, Money b) => a.Kurus <= b.Kurus ? a : b;

    public static Money operator +(Money a, Money b) => new(checked(a.Kurus + b.Kurus));

    public static Money operator -(Money a, Money b) => new(checked(a.Kurus - b.Kurus));

    public static bool operator <(Money a, Money b) => a.Kurus < b.Kurus;

    public static bool operator >(Money a, Money b) => a.Kurus > b.Kurus;

    public static bool operator <=(Money a, Money b) => a.Kurus <= b.Kurus;

    public static bool operator >=(Money a, Money b) => a.Kurus >= b.Kurus;

    public int CompareTo(Money other) => Kurus.CompareTo(other.Kurus);

    public override string ToString() => Lira.ToString("#,##0.00", Tr) + " TL";
}

public static class MoneySum
{
    public static Money Sum(this IEnumerable<Money> items) => items.Aggregate(Money.Zero, (a, b) => a + b);

    public static Money Sum<T>(this IEnumerable<T> items, Func<T, Money> of) => items.Select(of).Sum();
}
