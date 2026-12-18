using Esnaf.Core;

namespace Esnaf.Tests;

public class SlotEngineTests
{
    internal static readonly TimeZoneInfo Ist = TimeZoneInfo.FindSystemTimeZoneById(OperatingSystem.IsWindows() ? "Turkey Standard Time" : "Europe/Istanbul");

    internal static SlotRules Rules(int buffer = 10, int lead = 0, int maxDays = 60, bool holidays = true, params DateOnly[] closed) =>
        new(Ist, buffer, lead, maxDays, holidays, new TimeOnly(13, 0), closed.ToHashSet());

    internal static StaffSchedule Staff(int id, string open = "09:00", string close = "18:00", string? bs = null, string? be = null, params DayOfWeek[] days) =>
        new(id, $"P{id}", (days.Length == 0 ? Enum.GetValues<DayOfWeek>() : days).Select(d => new WorkingHours
        {
            Day = d,
            Open = TimeOnly.Parse(open),
            Close = TimeOnly.Parse(close),
            BreakStart = bs is null ? null : TimeOnly.Parse(bs),
            BreakEnd = be is null ? null : TimeOnly.Parse(be)
        }).ToList());

    internal static DateTimeOffset Utc(int y, int mo, int d, int h, int mi = 0)
    {
        var dt = new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Unspecified);
        return new DateTimeOffset(dt, Ist.GetUtcOffset(dt)).ToUniversalTime();
    }

    private static readonly DateTimeOffset Now = Utc(2026, 3, 16, 8);
    private static readonly DateOnly Mon = new(2026, 3, 16);
    private static readonly DateOnly Tue = new(2026, 3, 17);

    private static IReadOnlyList<Slot> Find(SlotRules r, int dur, StaffSchedule[] staff, BusySpan[]? busy = null, DateOnly? from = null, DateOnly? to = null, int max = 50, DateTimeOffset? now = null) =>
        SlotEngine.Find(r, dur, staff, busy ?? [], now ?? Now, from ?? Tue, to ?? from ?? Tue, max);

    [Fact]
    public void Slots_sit_on_15_minute_grid()
    {
        var slots = Find(Rules(), 30, [Staff(1)]);
        Assert.NotEmpty(slots);
        Assert.All(slots, s => Assert.Equal(0, s.StartLocal.Minute % 15));
    }

    [Fact]
    public void Slots_end_by_closing_time()
    {
        var slots = Find(Rules(), 45, [Staff(1)]);
        Assert.Equal(new TimeOnly(17, 15), TimeOnly.FromDateTime(slots[^1].StartLocal.DateTime));
        Assert.Equal(new TimeOnly(9, 0), TimeOnly.FromDateTime(slots[0].StartLocal.DateTime));
    }

    [Fact]
    public void Break_is_excluded()
    {
        var slots = Find(Rules(), 30, [Staff(1, bs: "12:00", be: "13:00")]);
        Assert.DoesNotContain(slots, s => s.StartLocal.Hour == 12);
        Assert.DoesNotContain(slots, s => s.StartLocal.Hour == 11 && s.StartLocal.Minute == 45);
        Assert.Contains(slots, s => s.StartLocal.Hour == 11 && s.StartLocal.Minute == 30);
        Assert.Contains(slots, s => s.StartLocal.Hour == 13 && s.StartLocal.Minute == 0);
    }

    [Fact]
    public void Lead_time_is_respected()
    {
        var slots = Find(Rules(lead: 120), 30, [Staff(1)], from: Mon, to: Mon);
        Assert.Equal(new TimeOnly(10, 0), TimeOnly.FromDateTime(slots[0].StartLocal.DateTime));
    }

    [Fact]
    public void Past_days_are_ignored()
    {
        var slots = Find(Rules(), 30, [Staff(1)], from: Mon.AddDays(-5), to: Mon);
        Assert.All(slots, s => Assert.True(s.StartUtc >= Now));
    }

    [Fact]
    public void Max_days_ahead_is_respected()
    {
        var slots = Find(Rules(maxDays: 3), 30, [Staff(1)], from: Mon.AddDays(4), to: Mon.AddDays(10));
        Assert.Empty(slots);
    }

    [Fact]
    public void Public_holiday_is_closed()
    {
        Assert.Empty(Find(Rules(), 30, [Staff(1)], from: new DateOnly(2026, 3, 20)));
        Assert.Equal(DayClosure.PublicHoliday, SlotEngine.Closure(new DateOnly(2026, 3, 20), Rules()));
    }

    [Fact]
    public void Half_day_closes_at_one_pm()
    {
        var slots = Find(Rules(), 30, [Staff(1)], from: new DateOnly(2026, 3, 19));
        Assert.NotEmpty(slots);
        Assert.All(slots, s => Assert.True(s.StartLocal.TimeOfDay + TimeSpan.FromMinutes(30) <= TimeSpan.FromHours(13)));
    }

    [Fact]
    public void Business_closed_day_is_closed()
    {
        Assert.Empty(Find(Rules(closed: Tue), 30, [Staff(1)]));
    }

    [Fact]
    public void Holidays_can_be_ignored_by_business()
    {
        Assert.NotEmpty(Find(Rules(holidays: false), 30, [Staff(1)], from: new DateOnly(2026, 3, 20)));
    }

    [Fact]
    public void Unknown_calendar_year_yields_no_slots()
    {
        var now = Utc(2027, 12, 30, 8);
        var slots = Find(Rules(), 30, [Staff(1)], from: new DateOnly(2028, 1, 3), to: new DateOnly(2028, 1, 5), now: now);
        Assert.Empty(slots);
        Assert.Equal(DayClosure.CalendarUnknown, SlotEngine.Closure(new DateOnly(2028, 1, 3), Rules()));
    }

    [Fact]
    public void Buffer_blocks_adjacent_slots()
    {
        var busy = new BusySpan(1, Utc(2026, 3, 17, 10), Utc(2026, 3, 17, 11));
        var slots = Find(Rules(buffer: 10), 30, [Staff(1)], [busy]);
        Assert.DoesNotContain(slots, s => s.StartLocal.Hour == 9 && s.StartLocal.Minute == 30);
        Assert.DoesNotContain(slots, s => s.StartLocal.Hour == 11 && s.StartLocal.Minute == 0);
        Assert.Contains(slots, s => s.StartLocal.Hour == 9 && s.StartLocal.Minute == 15);
        Assert.Contains(slots, s => s.StartLocal.Hour == 11 && s.StartLocal.Minute == 15);
    }

    [Fact]
    public void Busy_staff_does_not_block_other_staff()
    {
        var busy = new BusySpan(1, Utc(2026, 3, 17, 9), Utc(2026, 3, 17, 18));
        var slots = Find(Rules(), 30, [Staff(1), Staff(2)], [busy]);
        Assert.NotEmpty(slots);
        Assert.All(slots, s => Assert.Equal(2, s.StaffId));
    }

    [Fact]
    public void Results_are_capped_and_ordered()
    {
        var slots = SlotEngine.Find(Rules(), 15, [Staff(1), Staff(2)], [], Now, Tue, Tue.AddDays(5), 500);
        Assert.Equal(SlotEngine.MaxResults, slots.Count);
        Assert.Equal(slots.OrderBy(s => s.StartUtc).ThenBy(s => s.StaffId), slots);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(721)]
    public void Invalid_duration_throws(int duration)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Find(Rules(), duration, [Staff(1)]));
    }

    [Fact]
    public void Odd_opening_time_aligns_up()
    {
        var slots = Find(Rules(), 30, [Staff(1, open: "09:10")]);
        Assert.Equal(new TimeOnly(9, 15), TimeOnly.FromDateTime(slots[0].StartLocal.DateTime));
    }

    [Fact]
    public void Local_time_maps_to_utc_plus_three()
    {
        var slot = Find(Rules(), 30, [Staff(1)])[0];
        Assert.Equal(TimeSpan.FromHours(3), slot.StartLocal.Offset);
        Assert.Equal(6, slot.StartUtc.UtcDateTime.Hour);
    }

    [Fact]
    public void Day_without_working_hours_has_no_slots()
    {
        Assert.Empty(Find(Rules(), 30, [Staff(1, days: DayOfWeek.Monday)]));
    }

    [Fact]
    public void Off_grid_start_is_invalid()
    {
        Assert.False(SlotEngine.IsValid(Rules(), 30, Staff(1), [], Now, Utc(2026, 3, 17, 10, 5), out var reason));
        Assert.Contains("15", reason);
    }

    [Fact]
    public void Valid_start_is_accepted_even_late_in_long_day()
    {
        Assert.True(SlotEngine.IsValid(Rules(), 15, Staff(1, open: "00:00", close: "23:45"), [], Now, Utc(2026, 3, 17, 23, 15), out _));
    }

    [Fact]
    public void Late_closing_does_not_wrap_past_midnight()
    {
        var slots = Find(Rules(), 30, [Staff(1, open: "22:00", close: "23:59")]);
        Assert.All(slots, s => Assert.True(s.StartLocal.Hour >= 22));
        Assert.Equal(new TimeOnly(23, 15), TimeOnly.FromDateTime(slots[^1].StartLocal.DateTime));
    }
}
