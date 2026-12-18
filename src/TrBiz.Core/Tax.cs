namespace TrBiz.Core;

public enum VatMode
{
    Haric,
    Dahil
}

public sealed record VatResult(decimal Net, decimal RatePercent, decimal Vat, decimal Gross);

public static class Vat
{
    public const decimal MaxAmount = 1_000_000_000_000m;

    public static VatResult Calculate(decimal amount, decimal ratePercent, VatMode mode)
    {
        Guard(amount, ratePercent);
        if (mode == VatMode.Haric)
        {
            var vat = Round(amount * ratePercent / 100m);
            return new(Round(amount), ratePercent, vat, Round(amount) + vat);
        }
        var net = Round(amount / (1m + ratePercent / 100m));
        return new(net, ratePercent, Round(amount) - net, Round(amount));
    }

    internal static void Guard(decimal amount, decimal ratePercent)
    {
        if (amount < 0) throw new ArgumentException("Tutar negatif olamaz.");
        if (amount > MaxAmount) throw new ArgumentException("Tutar çok büyük.");
        if (ratePercent is < 0 or > 100) throw new ArgumentException("KDV oranı 0 ile 100 arasında olmalı.");
    }

    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}

public sealed record WithholdingType(string Code, string Name, int Numerator, string Section);

public sealed record WithholdingResult(
    WithholdingType Type,
    decimal Net,
    decimal Vat,
    decimal WithheldVat,
    decimal VatCollectedBySeller,
    decimal TotalPaidToSeller,
    decimal TotalInvoice);

public static class Withholding
{
    public static readonly IReadOnlyList<WithholdingType> Types =
    [
        new("yapim_isleri", "Yapım işleri ile birlikte ifa edilen mühendislik-mimarlık ve etüt-proje hizmetleri", 4, "I/C-2.1.3.2.1"),
        new("danismanlik", "Etüt, plan-proje, danışmanlık, denetim ve benzeri hizmetler", 9, "I/C-2.1.3.2.2"),
        new("bakim_onarim", "Makine, teçhizat, demirbaş ve taşıtlara ait tadil, bakım ve onarım hizmetleri", 7, "I/C-2.1.3.2.3"),
        new("yemek_organizasyon", "Yemek servis ve organizasyon hizmetleri", 5, "I/C-2.1.3.2.4"),
        new("isgucu_temin", "İşgücü temin hizmetleri", 9, "I/C-2.1.3.2.5"),
        new("yapi_denetim", "Yapı denetim hizmetleri", 9, "I/C-2.1.3.2.6"),
        new("fason_tekstil", "Fason tekstil ve konfeksiyon, çanta ve ayakkabı dikim işleri", 7, "I/C-2.1.3.2.7"),
        new("turistik_magaza", "Turistik mağazalara verilen müşteri bulma/götürme hizmetleri", 9, "I/C-2.1.3.2.8"),
        new("spor_kulubu", "Spor kulüplerinin yayın, reklam ve isim hakkı gelirlerine konu işlemler", 9, "I/C-2.1.3.2.9"),
        new("temizlik_bahce", "Temizlik, çevre ve bahçe bakım hizmetleri", 9, "I/C-2.1.3.2.10"),
        new("servis_tasimaciligi", "Servis taşımacılığı hizmetleri", 5, "I/C-2.1.3.2.11"),
        new("yuk_tasimaciligi", "Yük taşımacılığı hizmetleri", 2, "I/C-2.1.3.2.11"),
        new("ticari_reklam", "Ticari reklam hizmetleri", 3, "I/C-2.1.3.2.15"),
    ];

    public static WithholdingType? Find(string? code) =>
        string.IsNullOrWhiteSpace(code) ? null : Types.FirstOrDefault(t => string.Equals(t.Code, code.Trim(), StringComparison.OrdinalIgnoreCase));

    public static WithholdingResult Calculate(decimal net, decimal vatRatePercent, WithholdingType type)
    {
        Vat.Guard(net, vatRatePercent);
        var vat = Vat.Round(net * vatRatePercent / 100m);
        var withheld = Vat.Round(vat * type.Numerator / 10m);
        var collected = vat - withheld;
        var roundedNet = Vat.Round(net);
        return new(type, roundedNet, vat, withheld, collected, roundedNet + collected, roundedNet + vat);
    }
}
