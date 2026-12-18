namespace Esnaf.Core;

public static class DemoSeed
{
    public static Business Create()
    {
        var haircutMen = new Service { Name = "Erkek saç kesimi", DurationMinutes = 30, PriceTry = 500m };
        var haircutWomen = new Service { Name = "Kadın saç kesimi", DurationMinutes = 45, PriceTry = 750m };
        var coloring = new Service { Name = "Tek renk boya", DurationMinutes = 90, PriceTry = 1800m };
        var beard = new Service { Name = "Sakal tıraşı", DurationMinutes = 20, PriceTry = 250m };
        var ayse = new StaffMember { Name = "Ayşe", Services = [haircutWomen, coloring], Hours = Week(9, 19, true) };
        var mehmet = new StaffMember { Name = "Mehmet", Services = [haircutMen, beard], Hours = Week(9, 19, true) };
        return new Business
        {
            Name = "Makas & Fön Kuaför",
            Services = [haircutMen, haircutWomen, coloring, beard],
            Staff = [ayse, mehmet]
        };
    }

    private static List<WorkingHours> Week(int open, int close, bool lunch) =>
        Enum.GetValues<DayOfWeek>().Where(d => d != DayOfWeek.Sunday).Select(d => new WorkingHours
        {
            Day = d,
            Open = new TimeOnly(open, 0),
            Close = new TimeOnly(close, 0),
            BreakStart = lunch ? new TimeOnly(13, 0) : null,
            BreakEnd = lunch ? new TimeOnly(14, 0) : null
        }).ToList();
}
