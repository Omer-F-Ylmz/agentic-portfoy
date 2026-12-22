namespace Esnaf.Core;

public sealed class Business
{
    public int Id { get; set; }
    public required string Name { get; set; }
    public string TimeZoneId { get; set; } = "Europe/Istanbul";
    public int BufferMinutes { get; set; } = 10;
    public int MinLeadMinutes { get; set; } = 120;
    public int MaxDaysAhead { get; set; } = 60;
    public int CancelWindowHours { get; set; } = 2;
    public bool ClosedOnPublicHolidays { get; set; } = true;
    public TimeOnly HalfDayClose { get; set; } = new(13, 0);
    public List<Service> Services { get; set; } = [];
    public List<StaffMember> Staff { get; set; } = [];
    public List<ClosedDay> ClosedDays { get; set; } = [];
}

public sealed class Service
{
    public int Id { get; set; }
    public int BusinessId { get; set; }
    public required string Name { get; set; }
    public int DurationMinutes { get; set; }
    public decimal PriceTry { get; set; }
    public bool Active { get; set; } = true;
    public List<StaffMember> Staff { get; set; } = [];
}

public sealed class StaffMember
{
    public int Id { get; set; }
    public int BusinessId { get; set; }
    public required string Name { get; set; }
    public bool Active { get; set; } = true;
    public List<Service> Services { get; set; } = [];
    public List<WorkingHours> Hours { get; set; } = [];
}

public sealed class WorkingHours
{
    public int Id { get; set; }
    public int StaffMemberId { get; set; }
    public DayOfWeek Day { get; set; }
    public TimeOnly Open { get; set; }
    public TimeOnly Close { get; set; }
    public TimeOnly? BreakStart { get; set; }
    public TimeOnly? BreakEnd { get; set; }
}

public sealed class ClosedDay
{
    public int Id { get; set; }
    public int BusinessId { get; set; }
    public DateOnly Date { get; set; }
    public string? Reason { get; set; }
}

public sealed class Customer
{
    public int Id { get; set; }
    public int BusinessId { get; set; }
    public required string Name { get; set; }
    public required string Phone { get; set; }
    public DateTimeOffset? KvkkConsentAtUtc { get; set; }
    public string? KvkkTextVersion { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
}

public enum AppointmentStatus
{
    Booked,
    Cancelled
}

public sealed class Appointment
{
    public int Id { get; set; }
    public int BusinessId { get; set; }
    public int StaffMemberId { get; set; }
    public int ServiceId { get; set; }
    public int CustomerId { get; set; }
    public DateTimeOffset StartUtc { get; set; }
    public DateTimeOffset EndUtc { get; set; }
    public AppointmentStatus Status { get; set; }
    public required string Code { get; set; }

    /// <summary>Name given for this booking. Family members share a phone, so the customer's name is not always the visitor's.</summary>
    public string? ContactName { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? CancelledAtUtc { get; set; }
    public StaffMember? Staff { get; set; }
    public Service? Service { get; set; }
    public Customer? Customer { get; set; }
}

public sealed class Handoff
{
    public int Id { get; set; }
    public int BusinessId { get; set; }
    public string? CustomerName { get; set; }
    public string? Phone { get; set; }
    public required string Reason { get; set; }
    public required string Summary { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset? ResolvedAtUtc { get; set; }
}
