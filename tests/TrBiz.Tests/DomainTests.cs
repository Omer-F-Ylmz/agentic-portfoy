using TrBiz.Core;

namespace TrBiz.Tests;

public class HolidayTests
{
    [Theory]
    [InlineData(2025)]
    [InlineData(2026)]
    [InlineData(2027)]
    public void Every_supported_year_has_all_fixed_and_religious_days(int year)
    {
        var list = TrHolidays.For(year);
        Assert.Contains(list, h => h.Date == new DateOnly(year, 1, 1));
        Assert.Contains(list, h => h.Date == new DateOnly(year, 4, 23));
        Assert.Contains(list, h => h.Date == new DateOnly(year, 5, 1));
        Assert.Contains(list, h => h.Date == new DateOnly(year, 5, 19));
        Assert.Contains(list, h => h.Date == new DateOnly(year, 7, 15));
        Assert.Contains(list, h => h.Date == new DateOnly(year, 8, 30));
        Assert.Contains(list, h => h.Date == new DateOnly(year, 10, 29));
        Assert.Contains(list, h => h.Date == new DateOnly(year, 10, 28) && h.Kind == HolidayKind.HalfDay);
        Assert.Equal(3, list.Count(h => h.Kind == HolidayKind.HalfDay));
        Assert.Equal(3, list.Count(h => h.Name.Contains("Ramazan Bayramı") && h.Kind == HolidayKind.Full));
        Assert.Equal(4, list.Count(h => h.Name.Contains("Kurban Bayramı") && h.Kind == HolidayKind.Full));
        Assert.Equal(list.OrderBy(h => h.Date), list);
        Assert.Equal(list.Count, list.Select(h => h.Date).Distinct().Count());
    }

    [Theory]
    [InlineData("2025-03-29", HolidayKind.HalfDay, "Ramazan")]
    [InlineData("2025-03-30", HolidayKind.Full, "Ramazan Bayramı 1")]
    [InlineData("2025-06-05", HolidayKind.HalfDay, "Kurban")]
    [InlineData("2025-06-09", HolidayKind.Full, "Kurban Bayramı 4")]
    [InlineData("2026-03-19", HolidayKind.HalfDay, "Ramazan")]
    [InlineData("2026-03-20", HolidayKind.Full, "Ramazan Bayramı 1")]
    [InlineData("2026-05-26", HolidayKind.HalfDay, "Kurban")]
    [InlineData("2026-05-27", HolidayKind.Full, "Kurban Bayramı 1")]
    [InlineData("2026-05-30", HolidayKind.Full, "Kurban Bayramı 4")]
    [InlineData("2027-03-08", HolidayKind.HalfDay, "Ramazan")]
    [InlineData("2027-03-11", HolidayKind.Full, "Ramazan Bayramı 3")]
    [InlineData("2027-05-15", HolidayKind.HalfDay, "Kurban")]
    [InlineData("2027-05-16", HolidayKind.Full, "Kurban Bayramı 1")]
    public void Religious_holidays_match_diyanet_calendar(string date, HolidayKind kind, string name)
    {
        var h = TrHolidays.Find(DateOnly.Parse(date));
        Assert.NotNull(h);
        Assert.Equal(kind, h.Kind);
        Assert.Contains(name, h.Name);
    }

    [Fact]
    public void Overlapping_holidays_are_merged()
    {
        var h = TrHolidays.Find(new DateOnly(2027, 5, 19))!;
        Assert.Equal(HolidayKind.Full, h.Kind);
        Assert.Contains("Kurban Bayramı 4", h.Name);
        Assert.Contains("Gençlik", h.Name);
    }

    [Theory]
    [InlineData(2024)]
    [InlineData(2028)]
    public void Unsupported_years_throw_clear_error(int year)
    {
        var ex = Assert.Throws<UnsupportedYearException>(() => TrHolidays.For(year));
        Assert.Contains("2025-2027", ex.Message);
    }

    [Fact]
    public void Plain_day_is_not_holiday() => Assert.Null(TrHolidays.Find(new DateOnly(2026, 2, 10)));
}

public class BusinessCalendarTests
{
    [Theory]
    [InlineData("2026-12-18", DayStatus.BusinessDay)]
    [InlineData("2026-12-19", DayStatus.Weekend)]
    [InlineData("2026-12-20", DayStatus.Weekend)]
    [InlineData("2026-01-01", DayStatus.Holiday)]
    [InlineData("2026-03-19", DayStatus.HalfDay)]
    [InlineData("2026-10-28", DayStatus.HalfDay)]
    [InlineData("2026-03-21", DayStatus.Holiday)]
    public void Inspect_classifies_days(string date, DayStatus expected) =>
        Assert.Equal(expected, BusinessCalendar.Inspect(DateOnly.Parse(date)).Status);

    [Fact]
    public void Half_day_counts_as_business_day() => Assert.True(BusinessCalendar.Inspect(new DateOnly(2026, 3, 19)).IsBusinessDay);

    [Fact]
    public void January_2026_has_21_business_days()
    {
        var r = BusinessCalendar.Between(new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 31));
        Assert.Equal(21, r.BusinessDays);
        Assert.Equal(9, r.WeekendDays);
        Assert.Single(r.HolidaysOnWeekdays);
    }

    [Fact]
    public void Ramazan_week_2026()
    {
        var r = BusinessCalendar.Between(new DateOnly(2026, 3, 16), new DateOnly(2026, 3, 22));
        Assert.Equal(4, r.BusinessDays);
        Assert.Equal(1, r.HalfDays);
        Assert.Equal(2, r.WeekendDays);
        Assert.Equal(new DateOnly(2026, 3, 20), Assert.Single(r.HolidaysOnWeekdays).Date);
    }

    [Fact]
    public void Kurban_week_2026_skips_four_weekday_holidays()
    {
        var r = BusinessCalendar.Between(new DateOnly(2026, 5, 25), new DateOnly(2026, 5, 31));
        Assert.Equal(2, r.BusinessDays);
        Assert.Equal(1, r.HalfDays);
        Assert.Equal(3, r.HolidaysOnWeekdays.Count);
    }

    [Fact]
    public void Exclude_start_drops_first_day()
    {
        var a = BusinessCalendar.Between(new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 18));
        var b = BusinessCalendar.Between(new DateOnly(2026, 12, 14), new DateOnly(2026, 12, 18), includeStart: false);
        Assert.Equal(5, a.BusinessDays);
        Assert.Equal(4, b.BusinessDays);
    }

    [Fact]
    public void Same_day_range_counts_one() => Assert.Equal(1, BusinessCalendar.Between(new DateOnly(2026, 12, 18), new DateOnly(2026, 12, 18)).BusinessDays);

    [Fact]
    public void Reversed_range_throws() => Assert.Throws<ArgumentException>(() => BusinessCalendar.Between(new DateOnly(2026, 12, 18), new DateOnly(2026, 12, 1)));

    [Fact]
    public void Too_long_range_throws() => Assert.Throws<ArgumentException>(() => BusinessCalendar.Between(new DateOnly(2025, 1, 1), new DateOnly(2028, 12, 31)));

    [Fact]
    public void Range_into_unsupported_year_throws() => Assert.Throws<UnsupportedYearException>(() => BusinessCalendar.Between(new DateOnly(2027, 12, 28), new DateOnly(2028, 1, 5)));

    [Fact]
    public void Full_year_2026_count_is_consistent()
    {
        var r = BusinessCalendar.Between(new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31));
        Assert.Equal(365, r.BusinessDays + r.WeekendDays + r.HolidaysOnWeekdays.Count);
    }

    [Theory]
    [InlineData("2026-12-18", 2026, 12, 18)]
    [InlineData("18.12.2026", 2026, 12, 18)]
    [InlineData("8.3.2027", 2027, 3, 8)]
    [InlineData(" 2026-01-02 ", 2026, 1, 2)]
    [InlineData("22 Aralık 2026", 2026, 12, 22)]
    [InlineData("22 ARALIK 2026", 2026, 12, 22)]
    [InlineData("1 kasim 2026", 2026, 11, 1)]
    [InlineData("5 Ağu 2026", 2026, 8, 5)]
    [InlineData("22/1/2027", 2027, 1, 22)]
    [InlineData("22-12-2026", 2026, 12, 22)]
    [InlineData("22 12 2026", 2026, 12, 22)]
    [InlineData("22.12.26", 2026, 12, 22)]
    [InlineData("2026/12/22", 2026, 12, 22)]
    [InlineData("22.12.2026 14:30", 2026, 12, 22)]
    [InlineData("2026-12-22T09:05:00", 2026, 12, 22)]
    [InlineData("29.02.2028", 2028, 2, 29)]
    public void TrDate_parses_formats(string text, int y, int m, int d) => Assert.Equal(new DateOnly(y, m, d), TrDate.Parse(text));

    [Theory]
    [InlineData("2026-13-01")]
    [InlineData("31.02.2026")]
    [InlineData("dün")]
    [InlineData("")]
    [InlineData("29.02.2027")]
    [InlineData("22.12-2026")]
    [InlineData("22.12.99")]
    [InlineData("22 Arabalık 2026")]
    [InlineData("22 Foo 2026")]
    [InlineData("12/22/2026")]
    [InlineData("2026-12-22T22:00:00Z")]
    [InlineData("2026-12-22T22:00:00+03:00")]
    [InlineData("0000-01-01")]
    [InlineData("22.12.2026 ve sonrası")]
    [InlineData("٢٢.١٢.٢٠٢٦")]
    public void TrDate_rejects_invalid(string text) => Assert.False(TrDate.TryParse(text, out _));
}

public class VatTests
{
    [Fact]
    public void Exclusive_vat()
    {
        var r = Vat.Calculate(12500m, 20m, VatMode.Haric);
        Assert.Equal(new VatResult(12500m, 20m, 2500m, 15000m), r);
    }

    [Fact]
    public void Inclusive_vat()
    {
        var r = Vat.Calculate(15000m, 20m, VatMode.Dahil);
        Assert.Equal(12500m, r.Net);
        Assert.Equal(2500m, r.Vat);
        Assert.Equal(15000m, r.Gross);
    }

    [Fact]
    public void Inclusive_rounding_keeps_gross_exact()
    {
        var r = Vat.Calculate(99.99m, 20m, VatMode.Dahil);
        Assert.Equal(83.33m, r.Net);
        Assert.Equal(16.66m, r.Vat);
        Assert.Equal(r.Gross, r.Net + r.Vat);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(0)]
    public void Common_rates_round_trip(decimal rate)
    {
        var ex = Vat.Calculate(1234.56m, rate, VatMode.Haric);
        var inc = Vat.Calculate(ex.Gross, rate, VatMode.Dahil);
        Assert.Equal(ex.Net, inc.Net);
    }

    [Theory]
    [InlineData(-1, 20)]
    [InlineData(100, -1)]
    [InlineData(100, 101)]
    [InlineData(2_000_000_000_000, 20)]
    public void Invalid_inputs_throw(decimal amount, decimal rate) => Assert.Throws<ArgumentException>(() => Vat.Calculate(amount, rate, VatMode.Haric));
}

public class WithholdingTests
{
    [Fact]
    public void Consulting_nine_tenths()
    {
        var r = Withholding.Calculate(10000m, 20m, Withholding.Find("danismanlik")!);
        Assert.Equal(2000m, r.Vat);
        Assert.Equal(1800m, r.WithheldVat);
        Assert.Equal(200m, r.VatCollectedBySeller);
        Assert.Equal(10200m, r.TotalPaidToSeller);
        Assert.Equal(12000m, r.TotalInvoice);
    }

    [Theory]
    [InlineData("yapim_isleri", 4)]
    [InlineData("danismanlik", 9)]
    [InlineData("bakim_onarim", 7)]
    [InlineData("yemek_organizasyon", 5)]
    [InlineData("isgucu_temin", 9)]
    [InlineData("yapi_denetim", 9)]
    [InlineData("fason_tekstil", 7)]
    [InlineData("temizlik_bahce", 9)]
    [InlineData("servis_tasimaciligi", 5)]
    [InlineData("yuk_tasimaciligi", 2)]
    [InlineData("ticari_reklam", 3)]
    public void Table_rates(string code, int numerator) => Assert.Equal(numerator, Withholding.Find(code)!.Numerator);

    [Fact]
    public void Find_is_case_insensitive_and_trims() => Assert.NotNull(Withholding.Find("  DANISMANLIK "));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bilinmeyen")]
    public void Unknown_code_returns_null(string? code) => Assert.Null(Withholding.Find(code));

    [Fact]
    public void Codes_are_unique() => Assert.Equal(Withholding.Types.Count, Withholding.Types.Select(t => t.Code).Distinct().Count());

    [Fact]
    public void Odd_amount_rounds()
    {
        var r = Withholding.Calculate(333.33m, 20m, Withholding.Find("temizlik_bahce")!);
        Assert.Equal(66.67m, r.Vat);
        Assert.Equal(60.00m, r.WithheldVat);
        Assert.Equal(r.TotalInvoice, r.Net + r.Vat);
        Assert.Equal(r.TotalPaidToSeller, r.Net + r.VatCollectedBySeller);
    }
}

public class IdentifierTests
{
    [Theory]
    [InlineData("1234567890")]
    [InlineData("0000000001")]
    public void Valid_vkn(string v) => Assert.True(Identifiers.Validate(IdentifierType.Vkn, v).IsValid);

    [Theory]
    [InlineData("1234567891", "kontrol")]
    [InlineData("123456789", "10 haneli")]
    [InlineData("12345678AB", "rakam")]
    [InlineData("0000000000", "kontrol")]
    public void Invalid_vkn(string v, string reason)
    {
        var r = Identifiers.Validate(IdentifierType.Vkn, v);
        Assert.False(r.IsValid);
        Assert.Contains(reason, r.Reason);
    }

    [Theory]
    [InlineData("10000000146")]
    [InlineData("100 000 001 46")]
    public void Valid_tckn(string v) => Assert.True(Identifiers.Validate(IdentifierType.Tckn, v).IsValid);

    [Theory]
    [InlineData("10000000145", "11. hane")]
    [InlineData("10000000156", "10. hane")]
    [InlineData("01234567890", "0 ile")]
    [InlineData("1234567890", "11 haneli")]
    public void Invalid_tckn(string v, string reason)
    {
        var r = Identifiers.Validate(IdentifierType.Tckn, v);
        Assert.False(r.IsValid);
        Assert.Contains(reason, r.Reason);
    }

    [Theory]
    [InlineData("TR330006100519786457841326")]
    [InlineData("TR33 0006 1005 1978 6457 8413 26")]
    [InlineData("tr330006100519786457841326")]
    public void Valid_iban(string v) => Assert.True(Identifiers.Validate(IdentifierType.Iban, v).IsValid);

    [Theory]
    [InlineData("TR330006100519786457841327", "kontrol")]
    [InlineData("DE89370400440532013000", "TR")]
    [InlineData("TR3300061005197864578413", "26")]
    [InlineData("TR330006110519786457841326", "rezerv")]
    public void Invalid_iban(string v, string reason)
    {
        var r = Identifiers.Validate(IdentifierType.Iban, v);
        Assert.False(r.IsValid);
        Assert.Contains(reason, r.Reason);
    }

    [Fact]
    public void Values_are_masked()
    {
        Assert.Equal("10*******46", Identifiers.Validate(IdentifierType.Tckn, "10000000146").Masked);
        Assert.Equal("TR33******************1326", Identifiers.Validate(IdentifierType.Iban, "TR330006100519786457841326").Masked);
        Assert.DoesNotContain("0000001", Identifiers.Validate(IdentifierType.Tckn, "10000000146").Masked);
    }
}
