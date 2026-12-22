using System.ComponentModel;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Omer.AgentKit;
using TrBiz.Core;

namespace TrBiz.Mcp;

public sealed record ExchangeRateResult(string Currency, string Name, int Unit, decimal? ForexBuying, decimal? ForexSelling, decimal? BanknoteBuying, decimal? BanknoteSelling, string BulletinDate, string BulletinNo, string Source);

public sealed record ConvertResult(string Amount, string From, string To, decimal Result, decimal EffectiveRate, string RateKind, string BulletinDate, string Source);

public sealed record DayResult(string Date, bool IsBusinessDay, string Status, string? Reason);

public sealed record HolidayItem(string Date, string Name, string Kind);

public sealed record BusinessDaysOutput(string Start, string End, int BusinessDays, int HalfDays, int WeekendDays, IReadOnlyList<HolidayItem> WeekdayHolidays);

public sealed record HolidaysOutput(int Year, IReadOnlyList<HolidayItem> Holidays, string Note);

public sealed record VatOutput(decimal Net, decimal RatePercent, decimal Vat, decimal Gross, string Mode);

public sealed record WithholdingOption(string Code, string Name, string Ratio);

public sealed record WithholdingOutput(
    string Status,
    string? JobType,
    string? Ratio,
    string? Section,
    decimal? Net,
    decimal? Vat,
    decimal? WithheldVat,
    decimal? VatCollectedBySeller,
    decimal? TotalPaidToSeller,
    decimal? TotalInvoice,
    IReadOnlyList<WithholdingOption>? Options,
    string Note);

public sealed record IdentifierOutput(string Type, bool IsValid, string Masked, string? Reason);

[McpServerToolType]
public sealed class TrBizTools(ITcmbClient tcmb)
{
    public const int MaxInputLength = 64;
    private const string TcmbSource = "TCMB gösterge niteliğindeki döviz kurları (tcmb.gov.tr/kurlar)";

    [McpServerTool(Name = "get_exchange_rate", ReadOnly = true, UseStructuredContent = true)]
    [Description("Official Central Bank of Turkey (TCMB) exchange rate for a currency against TRY (döviz kuru). Returns forex/banknote buying and selling rates and the bulletin date. Weekends and holidays return the previous published bulletin. TCMB publishes at 15:30, so earlier in the day today returns the previous business day; bulletinDate says which day the rate belongs to.")]
    public async Task<ExchangeRateResult> GetExchangeRate(
        [Description("ISO currency code, e.g. USD, EUR, GBP, JPY")] string currency,
        [Description("Optional date: yyyy-MM-dd or dd.MM.yyyy. Omit for today.")] string? date = null,
        CancellationToken ct = default) => await Guarded(async () =>
    {
        Limit(currency, date);
        var bulletin = await tcmb.GetBulletinAsync(ParseOptionalDate(date), ct);
        var r = bulletin.Get(currency);
        return new ExchangeRateResult(r.Code, r.Name, r.Unit, r.ForexBuying, r.ForexSelling, r.BanknoteBuying, r.BanknoteSelling, Iso(bulletin.Date), bulletin.BulletinNo, TcmbSource);
    });

    [McpServerTool(Name = "convert_currency", ReadOnly = true, UseStructuredContent = true)]
    [Description("Convert an amount between TRY and foreign currencies (or between two foreign currencies) using official TCMB rates (kur çevirme). Default rate is forex buying (döviz alış), as used for invoices under Turkish tax law. Uses the bulletin of the given date; for an invoice pass the date whose bulletin applies and show bulletinDate to the user.")]
    public async Task<ConvertResult> ConvertCurrency(
        [Description("Amount exactly as the user wrote it; Turkish format allowed, e.g. \"12.500,50\" or \"1000\"")] string amount,
        [Description("Source currency code, e.g. USD or TRY")] string from,
        [Description("Target currency code, e.g. TRY or EUR")] string to,
        [Description("Optional date: yyyy-MM-dd or dd.MM.yyyy. Omit for today.")] string? date = null,
        [Description("Rate kind: forex_buying (default), forex_selling, banknote_buying, banknote_selling")] string? rateKind = null,
        CancellationToken ct = default) => await Guarded(async () =>
    {
        Limit(amount, from, to, date, rateKind);
        var value = ParseAmount(amount);
        var kind = ParseRateKind(rateKind);
        var bulletin = await tcmb.GetBulletinAsync(ParseOptionalDate(date), ct);
        var r = CurrencyConverter.Convert(bulletin, value, from, to, kind);
        return new ConvertResult(TrNumber.Format(value), r.From, r.To, r.Result, r.EffectiveRate, Snake(kind), Iso(r.BulletinDate), TcmbSource);
    });

    [McpServerTool(Name = "is_business_day", ReadOnly = true, Idempotent = true, UseStructuredContent = true)]
    [Description("Check whether a date is a business day in Turkey (iş günü mü), considering weekends, official public holidays and half-day eves (arefe, 13:00'ten itibaren tatil).")]
    public DayResult IsBusinessDay(
        [Description("Date: yyyy-MM-dd or dd.MM.yyyy")] string date) => Guarded(() =>
    {
        Limit(date);
        var info = BusinessCalendar.Inspect(TrDate.Parse(date));
        return new DayResult(Iso(info.Date), info.IsBusinessDay, Snake(info.Status), info.Reason);
    });

    [McpServerTool(Name = "business_days_between", ReadOnly = true, Idempotent = true, UseStructuredContent = true)]
    [Description("Count business days between two dates in Turkey (iki tarih arası iş günü), skipping weekends and official holidays. Half-day eves count as business days and are reported separately.")]
    public BusinessDaysOutput BusinessDaysBetween(
        [Description("Start date: yyyy-MM-dd or dd.MM.yyyy")] string start,
        [Description("End date (inclusive): yyyy-MM-dd or dd.MM.yyyy")] string end,
        [Description("Include the start date in the count. Default true.")] bool includeStart = true) => Guarded(() =>
    {
        Limit(start, end);
        var r = BusinessCalendar.Between(TrDate.Parse(start), TrDate.Parse(end), includeStart);
        return new BusinessDaysOutput(Iso(r.Start), Iso(r.End), r.BusinessDays, r.HalfDays, r.WeekendDays, r.HolidaysOnWeekdays.Select(Map).ToList());
    });

    [McpServerTool(Name = "list_holidays", ReadOnly = true, Idempotent = true, UseStructuredContent = true)]
    [Description("List official public holidays in Turkey for a year (resmî tatiller), including religious holidays and half-day eves.")]
    public HolidaysOutput ListHolidays(
        [Description("Year, e.g. 2026")] int year) => Guarded(() =>
        new HolidaysOutput(year, TrHolidays.For(year).Select(Map).ToList(), "İdari izin ve köprü günleri dahil değildir; yarım günler 13.00'ten itibaren tatildir."));

    [McpServerTool(Name = "calculate_vat", ReadOnly = true, Idempotent = true, UseStructuredContent = true)]
    [Description("Calculate Turkish VAT (KDV). mode=haric: amount excludes VAT (KDV hariç); mode=dahil: amount already includes VAT (KDV dahil) and is split into net + VAT.")]
    public VatOutput CalculateVat(
        [Description("Amount exactly as the user wrote it; Turkish format allowed, e.g. \"12.500\"")] string amount,
        [Description("VAT rate percent, e.g. 20, 10 or 1")] string rate,
        [Description("haric (default) or dahil")] string mode = "haric") => Guarded(() =>
    {
        Limit(amount, rate, mode);
        var m = ParseMode(mode);
        var r = Vat.Calculate(ParseAmount(amount), ParseAmount(rate), m);
        return new VatOutput(r.Net, r.RatePercent, r.Vat, r.Gross, m == VatMode.Haric ? "haric" : "dahil");
    });

    [McpServerTool(Name = "calculate_withholding", ReadOnly = true, Idempotent = true, UseStructuredContent = true)]
    [Description("Calculate partial VAT withholding (KDV tevkifatı) for a service invoice. If jobType is missing or unknown, returns status=needs_input with the list of valid job types to ask the user.")]
    public WithholdingOutput CalculateWithholding(
        [Description("Net amount excluding VAT, as the user wrote it, e.g. \"10.000\"")] string amount,
        [Description("VAT rate percent, e.g. 20")] string vatRate,
        [Description("Job type code, e.g. danismanlik, yapim_isleri, temizlik_bahce, yemek_organizasyon, servis_tasimaciligi. Omit if unknown.")] string? jobType = null) => Guarded(() =>
    {
        Limit(amount, vatRate, jobType);
        var net = ParseAmount(amount);
        var rate = ParseAmount(vatRate);
        var type = Withholding.Find(jobType);
        if (type is null)
        {
            var options = Withholding.Types.Select(t => new WithholdingOption(t.Code, t.Name, $"{t.Numerator}/10")).ToList();
            var why = string.IsNullOrWhiteSpace(jobType) ? "İş türü belirtilmedi." : "Verilen iş türü tanınmadı.";
            return new WithholdingOutput("needs_input", null, null, null, null, null, null, null, null, null, options, why + " Kullanıcıya listeden iş türünü sorun.");
        }
        var r = Withholding.Calculate(net, rate, type);
        return new WithholdingOutput("ok", type.Code, $"{type.Numerator}/10", type.Section, r.Net, r.Vat, r.WithheldVat, r.VatCollectedBySeller, r.TotalPaidToSeller, r.TotalInvoice, null,
            "Tevkifat alıcının statüsüne (belirlenmiş alıcı / KDV mükellefi) ve tutar eşiklerine bağlıdır; KDV Genel Uygulama Tebliği ilgili bölümüne bakın. Bu bir hesaplamadır, mali müşavir görüşü değildir.");
    });

    [McpServerTool(Name = "validate_identifier", ReadOnly = true, Idempotent = true, UseStructuredContent = true)]
    [Description("Validate the format and check digits of a Turkish tax number (VKN), national ID (TCKN) or TR IBAN. Purely algorithmic: no registry lookup, value is never stored and is returned masked.")]
    public IdentifierOutput ValidateIdentifier(
        [Description("vkn, tckn or iban")] string type,
        [Description("The value to validate")] string value) => Guarded(() =>
    {
        Limit(type, value);
        var t = type.Trim().ToLowerInvariant() switch
        {
            "vkn" => IdentifierType.Vkn,
            "tckn" or "tc" => IdentifierType.Tckn,
            "iban" => IdentifierType.Iban,
            _ => throw new ArgumentException("type yalnız vkn, tckn veya iban olabilir.")
        };
        var r = Identifiers.Validate(t, value);
        return new IdentifierOutput(Snake(r.Type), r.IsValid, r.Masked, r.Reason);
    });

    private static HolidayItem Map(Holiday h) => new(Iso(h.Date), h.Name, h.Kind == HolidayKind.Full ? "full" : "half_day");

    private static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd");

    private static string Snake<T>(T value) where T : Enum =>
        string.Concat(value.ToString().Select((c, i) => i > 0 && char.IsUpper(c) ? "_" + char.ToLowerInvariant(c) : char.ToLowerInvariant(c).ToString()));

    private static DateOnly? ParseOptionalDate(string? date) => string.IsNullOrWhiteSpace(date) ? null : TrDate.Parse(date);

    private static decimal ParseAmount(string text) =>
        TrNumber.TryParse(text, out var v) ? v : throw new ArgumentException("Sayı okunamadı. Örnek: 12.500 veya 12.500,75");

    private static VatMode ParseMode(string mode) => mode.Trim().ToLowerInvariant() switch
    {
        "haric" or "hariç" or "exclusive" or "" => VatMode.Haric,
        "dahil" or "inclusive" => VatMode.Dahil,
        _ => throw new ArgumentException("mode yalnız haric veya dahil olabilir.")
    };

    private static RateKind ParseRateKind(string? kind) => (kind ?? "").Trim().ToLowerInvariant() switch
    {
        "" or "forex_buying" or "doviz_alis" => RateKind.ForexBuying,
        "forex_selling" or "doviz_satis" => RateKind.ForexSelling,
        "banknote_buying" or "efektif_alis" => RateKind.BanknoteBuying,
        "banknote_selling" or "efektif_satis" => RateKind.BanknoteSelling,
        _ => throw new ArgumentException("rateKind geçersiz.")
    };

    private static void Limit(params string?[] values)
    {
        foreach (var v in values)
            if (v is { Length: > MaxInputLength }) throw new ArgumentException($"Girdi en fazla {MaxInputLength} karakter olabilir.");
    }

    private static T Guarded<T>(Func<T> body)
    {
        try
        {
            return body();
        }
        catch (Exception ex) when (IsUserError(ex))
        {
            throw new McpException(ex.Message);
        }
    }

    private static async Task<T> Guarded<T>(Func<Task<T>> body)
    {
        try
        {
            return await body();
        }
        catch (Exception ex) when (IsUserError(ex))
        {
            throw new McpException(ex.Message);
        }
    }

    private static bool IsUserError(Exception ex) =>
        ex is ArgumentException or FormatException or UnsupportedYearException or KeyNotFoundException or TcmbUnavailableException or RateUnavailableException;
}
