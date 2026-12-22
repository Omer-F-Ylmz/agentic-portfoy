using System.Globalization;
using System.Text.RegularExpressions;

namespace TrBiz.Core;

public enum HolidayKind
{
    Full,
    HalfDay
}

public sealed record Holiday(DateOnly Date, string Name, HolidayKind Kind);

public sealed class UnsupportedYearException(int year)
    : Exception($"{year} yılı için resmî tatil takvimi yok. Desteklenen yıllar: {TrHolidays.MinYear}-{TrHolidays.MaxYear}. Dini bayram tarihleri Diyanet tarafından yayımlandıkça eklenir.")
{
    public int Year { get; } = year;
}

public static class TrHolidays
{
    public const int MinYear = 2025;
    public const int MaxYear = 2027;

    private static readonly Dictionary<int, (DateOnly RamazanArefe, DateOnly KurbanArefe)> Religious = new()
    {
        [2025] = (new DateOnly(2025, 3, 29), new DateOnly(2025, 6, 5)),
        [2026] = (new DateOnly(2026, 3, 19), new DateOnly(2026, 5, 26)),
        [2027] = (new DateOnly(2027, 3, 8), new DateOnly(2027, 5, 15)),
    };

    private static readonly Dictionary<int, IReadOnlyList<Holiday>> Cache = Religious.Keys.ToDictionary(y => y, Build);

    public static bool IsSupported(int year) => year is >= MinYear and <= MaxYear;

    public static IReadOnlyList<Holiday> For(int year) =>
        Cache.TryGetValue(year, out var list) ? list : throw new UnsupportedYearException(year);

    public static Holiday? Find(DateOnly date)
    {
        var list = For(date.Year);
        Holiday? half = null;
        foreach (var h in list)
        {
            if (h.Date != date) continue;
            if (h.Kind == HolidayKind.Full) return h;
            half = h;
        }
        return half;
    }

    private static IReadOnlyList<Holiday> Build(int year)
    {
        var (ramazanArefe, kurbanArefe) = Religious[year];
        var items = new List<Holiday>
        {
            new(new DateOnly(year, 1, 1), "Yılbaşı", HolidayKind.Full),
            new(new DateOnly(year, 4, 23), "Ulusal Egemenlik ve Çocuk Bayramı", HolidayKind.Full),
            new(new DateOnly(year, 5, 1), "Emek ve Dayanışma Günü", HolidayKind.Full),
            new(new DateOnly(year, 5, 19), "Atatürk'ü Anma, Gençlik ve Spor Bayramı", HolidayKind.Full),
            new(new DateOnly(year, 7, 15), "Demokrasi ve Milli Birlik Günü", HolidayKind.Full),
            new(new DateOnly(year, 8, 30), "Zafer Bayramı", HolidayKind.Full),
            new(new DateOnly(year, 10, 28), "Cumhuriyet Bayramı Arifesi (13.00'ten itibaren)", HolidayKind.HalfDay),
            new(new DateOnly(year, 10, 29), "Cumhuriyet Bayramı", HolidayKind.Full),
            new(ramazanArefe, "Ramazan Bayramı Arifesi (13.00'ten itibaren)", HolidayKind.HalfDay),
            new(kurbanArefe, "Kurban Bayramı Arifesi (13.00'ten itibaren)", HolidayKind.HalfDay),
        };
        for (var i = 1; i <= 3; i++)
            items.Add(new(ramazanArefe.AddDays(i), $"Ramazan Bayramı {i}. Gün", HolidayKind.Full));
        for (var i = 1; i <= 4; i++)
            items.Add(new(kurbanArefe.AddDays(i), $"Kurban Bayramı {i}. Gün", HolidayKind.Full));

        return items
            .GroupBy(h => h.Date)
            .Select(Merge)
            .OrderBy(h => h.Date)
            .ToList();
    }

    private static Holiday Merge(IGrouping<DateOnly, Holiday> day)
    {
        var full = day.Where(h => h.Kind == HolidayKind.Full).ToList();
        var chosen = full.Count > 0 ? full : day.ToList();
        return new Holiday(day.Key, string.Join(" + ", chosen.Select(h => h.Name)), chosen[0].Kind);
    }
}

public enum DayStatus
{
    BusinessDay,
    HalfDay,
    Weekend,
    Holiday
}

public sealed record DayInfo(DateOnly Date, DayStatus Status, string? Reason)
{
    public bool IsBusinessDay => Status is DayStatus.BusinessDay or DayStatus.HalfDay;
}

public sealed record BusinessDaysResult(
    DateOnly Start,
    DateOnly End,
    int BusinessDays,
    int HalfDays,
    int WeekendDays,
    IReadOnlyList<Holiday> HolidaysOnWeekdays);

public static class BusinessCalendar
{
    public const int MaxRangeDays = 3 * 366;

    public static DayInfo Inspect(DateOnly date)
    {
        var holiday = TrHolidays.Find(date);
        if (holiday is { Kind: HolidayKind.Full }) return new(date, DayStatus.Holiday, holiday.Name);
        if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) return new(date, DayStatus.Weekend, date.DayOfWeek == DayOfWeek.Saturday ? "Cumartesi" : "Pazar");
        if (holiday is { Kind: HolidayKind.HalfDay }) return new(date, DayStatus.HalfDay, holiday.Name);
        return new(date, DayStatus.BusinessDay, null);
    }

    public static BusinessDaysResult Between(DateOnly start, DateOnly end, bool includeStart = true)
    {
        if (end < start) throw new ArgumentException("Bitiş tarihi başlangıçtan önce olamaz.");
        if (end.DayNumber - start.DayNumber > MaxRangeDays) throw new ArgumentException($"Aralık en fazla {MaxRangeDays} gün olabilir.");

        int business = 0, half = 0, weekend = 0;
        var holidays = new List<Holiday>();
        for (var d = includeStart ? start : start.AddDays(1); d <= end; d = d.AddDays(1))
        {
            var info = Inspect(d);
            switch (info.Status)
            {
                case DayStatus.BusinessDay:
                    business++;
                    break;
                case DayStatus.HalfDay:
                    business++;
                    half++;
                    break;
                case DayStatus.Weekend:
                    weekend++;
                    break;
                case DayStatus.Holiday:
                    if (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) weekend++;
                    else holidays.Add(new Holiday(d, info.Reason!, HolidayKind.Full));
                    break;
            }
        }
        return new(start, end, business, half, weekend, holidays);
    }
}

/// <summary>
/// Reads a date the way it is written in Turkey: the day comes before the month, whatever stands between them. An hour behind
/// the date is left out; an offset is refused, because midnight in another zone is another day here.
/// </summary>
public static partial class TrDate
{
    private static readonly string[] Months = ["ocak", "subat", "mart", "nisan", "mayis", "haziran", "temmuz", "agustos", "eylul", "ekim", "kasim", "aralik"];

    public static bool TryParse(string? text, out DateOnly date)
    {
        date = default;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 64) return false;
        var m = YearFirst().Match(text);
        if (!m.Success) m = DayFirst().Match(text);
        if (!m.Success) m = Named().Match(text);
        if (!m.Success) return false;

        var year = Number(m, "y");
        // "26" is 2026. "99" is more likely to be 1999 than 2099, so nobody is asked to guess.
        if (m.Groups["y"].Length == 2) year = year < 80 ? 2000 + year : 0;
        var month = m.Groups["name"].Success ? MonthOf(m.Groups["name"].Value) : Number(m, "m");
        var day = Number(m, "d");
        if (year < 1 || month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month)) return false;
        date = new DateOnly(year, month, day);
        return true;
    }

    public static DateOnly Parse(string text) =>
        TryParse(text, out var d) ? d : throw new FormatException("Tarih okunamadı. Biçim: yyyy-MM-dd veya dd.MM.yyyy");

    private static int Number(Match m, string group) => int.Parse(m.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture);

    private static int MonthOf(string name)
    {
        var plain = string.Concat(name.ToLower(CultureInfo.GetCultureInfo("tr-TR")).Select(c => c switch { 'ı' => 'i', 'ş' => 's', 'ğ' => 'g', 'ü' => 'u', _ => c }));
        return Array.FindIndex(Months, x => x == plain || (plain.Length == 3 && x.StartsWith(plain, StringComparison.Ordinal))) + 1;
    }

    private const string Hour = @"(?:(?:T|\s+)[0-9]{1,2}[:.][0-9]{2}(?::[0-9]{2}(?:\.[0-9]{1,7})?)?)?\s*$";

    [GeneratedRegex(@"^\s*(?<y>[0-9]{4})(?<sep>[-./])(?<m>[0-9]{1,2})\k<sep>(?<d>[0-9]{1,2})" + Hour, RegexOptions.CultureInvariant, 1000)]
    private static partial Regex YearFirst();

    [GeneratedRegex(@"^\s*(?<d>[0-9]{1,2})(?<sep>[-./ ])(?<m>[0-9]{1,2})\k<sep>(?<y>[0-9]{4}|[0-9]{2})" + Hour, RegexOptions.CultureInvariant, 1000)]
    private static partial Regex DayFirst();

    [GeneratedRegex(@"^\s*(?<d>[0-9]{1,2})[-./ ]\s*(?<name>\p{L}{3,7})\.?[-./ ]\s*(?<y>[0-9]{4})" + Hour, RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Named();

    public static DateOnly TodayIstanbul(TimeProvider? time = null)
    {
        var tz = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "Turkey Standard Time" : "Europe/Istanbul");
        var now = TimeZoneInfo.ConvertTime((time ?? TimeProvider.System).GetUtcNow(), tz);
        return DateOnly.FromDateTime(now.DateTime);
    }
}
