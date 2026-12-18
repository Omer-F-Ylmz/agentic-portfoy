namespace Ledger;

public static class DateMath
{
    public static int BusinessDaysBetween(DateOnly from, DateOnly to)
    {
        if (to < from) throw new ArgumentException("'to' must not be before 'from'.", nameof(to));
        var count = 0;
        for (var d = from; d < to; d = d.AddDays(1))
        {
            if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) count++;
        }
        return count;
    }

    public static DateOnly MonthEnd(DateOnly date) =>
        new(date.Year, date.Month, DateTime.DaysInMonth(date.Year, date.Month));

    public static DateOnly AddMonthsClamped(DateOnly date, int months)
    {
        var first = new DateOnly(date.Year, date.Month, 1).AddMonths(months);
        var day = Math.Min(date.Day, DateTime.DaysInMonth(first.Year, first.Month));
        return new DateOnly(first.Year, first.Month, day);
    }

    public static bool IsOverdue(DateOnly dueDate, DateOnly today) => today > dueDate;
}
