using System.Globalization;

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

public static class TrDate
{
    private static readonly string[] Formats = ["yyyy-MM-dd", "dd.MM.yyyy", "d.M.yyyy", "dd/MM/yyyy"];

    public static bool TryParse(string? text, out DateOnly date) =>
        DateOnly.TryParseExact(text?.Trim(), Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    public static DateOnly Parse(string text) =>
        TryParse(text, out var d) ? d : throw new FormatException($"Tarih okunamadı: '{text}'. Biçim: yyyy-MM-dd veya dd.MM.yyyy");

    public static DateOnly TodayIstanbul(TimeProvider? time = null)
    {
        var tz = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "Turkey Standard Time" : "Europe/Istanbul");
        var now = TimeZoneInfo.ConvertTime((time ?? TimeProvider.System).GetUtcNow(), tz);
        return DateOnly.FromDateTime(now.DateTime);
    }
}
