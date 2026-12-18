using Esnaf.Core;

namespace Esnaf.Tests;

public class SlotPropertyTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Engine_matches_brute_force_oracle(int seed)
    {
        var rng = new Random(seed);
        for (var iter = 0; iter < 200; iter++)
        {
            var openMin = rng.Next(0, 12 * 4) * 15 + rng.Next(0, 3) * 5;
            var closeMin = Math.Min(openMin + rng.Next(2, 48) * 15, 24 * 60 - 1);
            var hasBreak = rng.Next(2) == 0;
            var bs = openMin + rng.Next(0, Math.Max(1, (closeMin - openMin) / 2));
            var be = bs + rng.Next(15, 90);
            var duration = rng.Next(1, 9) * 15;
            var buffer = rng.Next(0, 4) * 5;
            var lead = rng.Next(0, 3) * 60;
            var day = new DateOnly(2026, 3, 17);
            var hours = new WorkingHours
            {
                Day = day.DayOfWeek,
                Open = new TimeOnly(openMin / 60, openMin % 60),
                Close = new TimeOnly(closeMin / 60, closeMin % 60),
                BreakStart = hasBreak ? new TimeOnly(Math.Min(bs, 1439) / 60, Math.Min(bs, 1439) % 60) : null,
                BreakEnd = hasBreak ? new TimeOnly(Math.Min(be, 1439) / 60, Math.Min(be, 1439) % 60) : null
            };
            var staff = new StaffSchedule(1, "P", [hours]);
            var busy = Enumerable.Range(0, rng.Next(0, 4)).Select(_ =>
            {
                var s = rng.Next(0, 24 * 60 - 30);
                return new BusySpan(1, Local(day, s), Local(day, s + rng.Next(15, 120)));
            }).ToList();
            var now = Local(day, rng.Next(-600, 900));
            var rules = SlotEngineTests.Rules(buffer: buffer, lead: lead);

            var actual = SlotEngine.Find(rules, duration, [staff], busy, now, day, day, SlotEngine.MaxResults)
                .Select(s => s.StartUtc).ToList();
            var expected = Oracle(hours, duration, buffer, busy, now.AddMinutes(lead), day).Take(SlotEngine.MaxResults).ToList();

            Assert.True(expected.SequenceEqual(actual), $"seed {seed} iter {iter}: expected {expected.Count}, got {actual.Count}");
            foreach (var start in actual)
                Assert.True(SlotEngine.IsValid(rules, duration, staff, busy, now, start, out _), $"seed {seed} iter {iter}: IsValid disagrees");
        }
    }

    private static IEnumerable<DateTimeOffset> Oracle(WorkingHours h, int duration, int buffer, List<BusySpan> busy, DateTimeOffset earliest, DateOnly day)
    {
        var open = h.Open.Hour * 60 + h.Open.Minute;
        var close = h.Close.Hour * 60 + h.Close.Minute;
        for (var m = 0; m < 24 * 60; m += 15)
        {
            if (m < open || m + duration > close) continue;
            if (h.BreakStart is { } bs && h.BreakEnd is { } be && be > bs)
            {
                var b0 = bs.Hour * 60 + bs.Minute;
                var b1 = be.Hour * 60 + be.Minute;
                if (m < b1 && b0 < m + duration) continue;
            }
            var start = Local(day, m);
            var end = start.AddMinutes(duration);
            if (start < earliest) continue;
            if (busy.Any(b => start < b.EndUtc.AddMinutes(buffer) && b.StartUtc.AddMinutes(-buffer) < end)) continue;
            yield return start;
        }
    }

    private static DateTimeOffset Local(DateOnly day, int minutes) =>
        SlotEngineTests.Utc(day.Year, day.Month, day.Day, 0).AddMinutes(minutes);
}
