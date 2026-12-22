using TrBiz.Core;

namespace Esnaf.Core;

public sealed record BusySpan(int StaffId, DateTimeOffset StartUtc, DateTimeOffset EndUtc);

public sealed record StaffSchedule(int StaffId, string StaffName, IReadOnlyList<WorkingHours> Hours);

public sealed record SlotRules(
    TimeZoneInfo Zone,
    int BufferMinutes,
    int MinLeadMinutes,
    int MaxDaysAhead,
    bool ClosedOnPublicHolidays,
    TimeOnly HalfDayClose,
    IReadOnlySet<DateOnly> ClosedDays)
{
    public const int GridMinutes = 15;

    public static SlotRules From(Business b) => new(
        TimeZoneInfo.FindSystemTimeZoneById(b.TimeZoneId),
        b.BufferMinutes, b.MinLeadMinutes, b.MaxDaysAhead, b.ClosedOnPublicHolidays, b.HalfDayClose,
        b.ClosedDays.Select(c => c.Date).ToHashSet());
}

public sealed record Slot(int StaffId, string StaffName, DateTimeOffset StartUtc, DateTimeOffset EndUtc, DateTimeOffset StartLocal);

public enum DayClosure
{
    Open,
    BusinessClosed,
    PublicHoliday,
    HalfDay,
    CalendarUnknown
}

public static class SlotEngine
{
    public const int MaxResults = 120;

    public static DayClosure Closure(DateOnly date, SlotRules rules)
    {
        if (rules.ClosedDays.Contains(date)) return DayClosure.BusinessClosed;
        if (!rules.ClosedOnPublicHolidays) return DayClosure.Open;
        if (!TrHolidays.IsSupported(date.Year)) return DayClosure.CalendarUnknown;
        return TrHolidays.Find(date)?.Kind switch
        {
            HolidayKind.Full => DayClosure.PublicHoliday,
            HolidayKind.HalfDay => DayClosure.HalfDay,
            _ => DayClosure.Open
        };
    }

    public static IReadOnlyList<Slot> Find(
        SlotRules rules,
        int durationMinutes,
        IReadOnlyList<StaffSchedule> staff,
        IReadOnlyList<BusySpan> busy,
        DateTimeOffset nowUtc,
        DateOnly from,
        DateOnly to,
        int max = 10,
        TimeOnly? after = null,
        TimeOnly? before = null) =>
        FindCore(rules, durationMinutes, staff, busy, nowUtc, from, to, Math.Clamp(max, 1, MaxResults), after, before);

    private static List<Slot> FindCore(
        SlotRules rules,
        int durationMinutes,
        IReadOnlyList<StaffSchedule> staff,
        IReadOnlyList<BusySpan> busy,
        DateTimeOffset nowUtc,
        DateOnly from,
        DateOnly to,
        int max,
        TimeOnly? after = null,
        TimeOnly? before = null)
    {
        if (durationMinutes is <= 0 or > 12 * 60) throw new ArgumentOutOfRangeException(nameof(durationMinutes));
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, rules.Zone).DateTime);
        var last = today.AddDays(rules.MaxDaysAhead);
        if (from < today) from = today;
        if (to > last) to = last;
        var earliest = nowUtc.AddMinutes(rules.MinLeadMinutes);
        var buffer = TimeSpan.FromMinutes(rules.BufferMinutes);
        var duration = TimeSpan.FromMinutes(durationMinutes);
        var busyByStaff = busy.ToLookup(b => b.StaffId);
        var result = new List<Slot>();

        for (var day = from; day <= to && result.Count < max; day = day.AddDays(1))
        {
            var closure = Closure(day, rules);
            if (closure is DayClosure.BusinessClosed or DayClosure.PublicHoliday or DayClosure.CalendarUnknown) continue;
            var daySlots = new List<Slot>();
            foreach (var s in staff)
            {
                foreach (var h in s.Hours.Where(h => h.Day == day.DayOfWeek))
                {
                    var close = closure == DayClosure.HalfDay && rules.HalfDayClose < h.Close ? rules.HalfDayClose : h.Close;
                    var closeMin = (int)close.ToTimeSpan().TotalMinutes;
                    for (var m = AlignUp(h.Open); m + durationMinutes <= closeMin; m += SlotRules.GridMinutes)
                    {
                        var t = new TimeOnly(m / 60, m % 60);
                        var startLocal = Local(day, t, rules.Zone);
                        var start = startLocal.ToUniversalTime();
                        var end = start + duration;
                        if (start < earliest) continue;
                        if ((after is { } a && t < a) || (before is { } b4 && t >= b4)) continue;
                        if (OverlapsBreak(h, t, durationMinutes)) continue;
                        if (busyByStaff[s.StaffId].Any(b => start < b.EndUtc + buffer && b.StartUtc - buffer < end)) continue;
                        daySlots.Add(new Slot(s.StaffId, s.StaffName, start, end, startLocal));
                    }
                }
            }
            result.AddRange(daySlots.OrderBy(x => x.StartUtc).ThenBy(x => x.StaffId).Take(max - result.Count));
        }
        return result;
    }

    public static bool IsValid(SlotRules rules, int durationMinutes, StaffSchedule staff, IReadOnlyList<BusySpan> busy, DateTimeOffset nowUtc, DateTimeOffset startUtc, out string reason)
    {
        var local = TimeZoneInfo.ConvertTime(startUtc, rules.Zone);
        var day = DateOnly.FromDateTime(local.DateTime);
        var time = TimeOnly.FromDateTime(local.DateTime);
        if (time.Minute % SlotRules.GridMinutes != 0 || time.Second != 0 || time.Millisecond != 0)
        {
            reason = "Başlangıç saati 15 dakikalık ızgaraya oturmuyor.";
            return false;
        }
        var slots = FindCore(rules, durationMinutes, [staff], busy, nowUtc, day, day, int.MaxValue);
        if (slots.Any(s => s.StartUtc == startUtc))
        {
            reason = "";
            return true;
        }
        reason = "Bu saat müsait değil.";
        return false;
    }

    private static int AlignUp(TimeOnly t)
    {
        var minutes = t.Hour * 60 + t.Minute + (t.Second > 0 || t.Millisecond > 0 ? 1 : 0);
        return (minutes + SlotRules.GridMinutes - 1) / SlotRules.GridMinutes * SlotRules.GridMinutes;
    }

    private static bool OverlapsBreak(WorkingHours h, TimeOnly start, int durationMinutes)
    {
        if (h.BreakStart is not { } bs || h.BreakEnd is not { } be || be <= bs) return false;
        var s = start.ToTimeSpan();
        var e = s + TimeSpan.FromMinutes(durationMinutes);
        return s < be.ToTimeSpan() && bs.ToTimeSpan() < e;
    }

    private static DateTimeOffset Local(DateOnly day, TimeOnly time, TimeZoneInfo zone)
    {
        var dt = day.ToDateTime(time, DateTimeKind.Unspecified);
        return new DateTimeOffset(dt, zone.GetUtcOffset(dt));
    }
}
