using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace Esnaf.Core;

public enum BookingError
{
    NotFound,
    NoConsent,
    NotAvailable,
    SlotTaken,
    TooLateToChange,
    TooManyBookings,
    InvalidInput
}

public sealed class BookingException(BookingError error, string message) : Exception(message)
{
    public BookingError Error { get; } = error;
}

public static partial class TrPhone
{
    public static bool TryNormalize(string? input, out string e164)
    {
        e164 = "";
        if (string.IsNullOrWhiteSpace(input) || input.Length > 32) return false;
        var digits = NonDigits().Replace(input, "");
        if (digits.StartsWith("90") && digits.Length == 12) digits = digits[2..];
        else if (digits.StartsWith('0') && digits.Length == 11) digits = digits[1..];
        if (digits.Length != 10 || digits[0] is not ('2' or '3' or '4' or '5' or '8')) return false;
        e164 = "+90" + digits;
        return true;
    }

    public static string Normalize(string input) =>
        TryNormalize(input, out var p) ? p : throw new BookingException(BookingError.InvalidInput, "Telefon numarası geçersiz. Örnek: 0532 123 45 67");

    public static string Mask(string e164) => e164.Length > 6 ? e164[..5] + new string('*', e164.Length - 7) + e164[^2..] : "***";

    [GeneratedRegex(@"\D")]
    private static partial Regex NonDigits();
}

public sealed record BookingRequest(int BusinessId, int ServiceId, int StaffId, DateTimeOffset StartUtc, int CustomerId, string? ContactName = null);

public sealed class BookingService(Func<EsnafDb> dbFactory, TimeProvider time)
{
    public const string KvkkTextVersion = "2026-12";
    public const int MaxNameLength = 80;

    /// <summary>Phones are not verified, so without a cap one visitor could fill the calendar with made-up bookings.</summary>
    public const int MaxActivePerCustomer = 3;

    public async Task<Customer> UpsertCustomerAsync(int businessId, string name, string phone, bool kvkkConsent, CancellationToken ct = default)
    {
        name = name.Trim();
        if (name.Length is 0 or > MaxNameLength) throw new BookingException(BookingError.InvalidInput, "Ad 1-80 karakter olmalı.");
        var normalized = TrPhone.Normalize(phone);
        await using var db = dbFactory();
        var c = await db.Customers.SingleOrDefaultAsync(x => x.BusinessId == businessId && x.Phone == normalized, ct);
        var now = time.GetUtcNow();
        if (c is null)
        {
            c = new Customer { BusinessId = businessId, Name = name, Phone = normalized, CreatedAtUtc = now };
            db.Customers.Add(c);
        }
        if (kvkkConsent && c.KvkkConsentAtUtc is null)
        {
            c.KvkkConsentAtUtc = now;
            c.KvkkTextVersion = KvkkTextVersion;
        }
        await db.SaveChangesAsync(ct);
        return c;
    }

    public async Task<IReadOnlyList<Slot>> FindSlotsAsync(int businessId, int serviceId, DateOnly from, DateOnly to, int? staffId = null, int max = 10, CancellationToken ct = default, TimeOnly? after = null, TimeOnly? before = null)
    {
        await using var db = dbFactory();
        var (business, service, staff) = await LoadAsync(db, businessId, serviceId, staffId, ct);
        var rules = SlotRules.From(business);
        var now = time.GetUtcNow();
        var lo = Day(from, rules).AddDays(-1);
        var hi = Day(to, rules).AddDays(2);
        var busy = await BusyAsync(db, staff.Select(s => s.StaffId).ToArray(), lo, hi, null, ct);
        return SlotEngine.Find(rules, service.DurationMinutes, staff, busy, now, from, to, max, after, before);
    }

    public async Task<Appointment> BookAsync(BookingRequest r, CancellationToken ct = default)
    {
        await using var db = dbFactory();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (business, service, staff) = await LoadAsync(db, r.BusinessId, r.ServiceId, r.StaffId, ct);
        var customer = await db.Customers.SingleOrDefaultAsync(c => c.Id == r.CustomerId && c.BusinessId == r.BusinessId, ct)
            ?? throw new BookingException(BookingError.NotFound, "Müşteri bulunamadı.");
        if (customer.KvkkConsentAtUtc is null)
            throw new BookingException(BookingError.NoConsent, "Randevu için kişisel verilerin işlenmesine onay gerekli.");
        var now = time.GetUtcNow();
        var active = await db.Appointments.CountAsync(a => a.CustomerId == customer.Id && a.Status == AppointmentStatus.Booked && a.StartUtc > now, ct);
        if (active >= MaxActivePerCustomer)
            throw new BookingException(BookingError.TooManyBookings, $"Bir telefonla en fazla {MaxActivePerCustomer} aktif randevu alınabilir; daha fazlası için işletmeyi arayın.");
        var appt = await PlaceAsync(db, business, service, staff[0], r.StartUtc, null, ct);
        appt.CustomerId = customer.Id;
        appt.ContactName = r.ContactName is { Length: > 0 } n ? n.Trim()[..Math.Min(n.Trim().Length, MaxNameLength)] : customer.Name;
        appt.Code = await NewCodeAsync(db, r.BusinessId, ct);
        db.Appointments.Add(appt);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return appt;
    }

    public async Task<Appointment> FindAsync(int businessId, string code, string phone, CancellationToken ct = default)
    {
        await using var db = dbFactory();
        return await FindTrackedAsync(db, businessId, code, phone, ct);
    }

    public async Task<Appointment> CancelAsync(int businessId, string code, string phone, CancellationToken ct = default)
    {
        await using var db = dbFactory();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var a = await FindTrackedAsync(db, businessId, code, phone, ct);
        if (a.Status == AppointmentStatus.Cancelled) return a;
        var business = await db.Businesses.SingleAsync(b => b.Id == businessId, ct);
        EnsureChangeable(a, business);
        a.Status = AppointmentStatus.Cancelled;
        a.CancelledAtUtc = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return a;
    }

    public async Task<Appointment> RescheduleAsync(int businessId, string code, string phone, DateTimeOffset newStartUtc, int? newStaffId = null, CancellationToken ct = default)
    {
        await using var db = dbFactory();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var a = await FindTrackedAsync(db, businessId, code, phone, ct);
        if (a.Status != AppointmentStatus.Booked) throw new BookingException(BookingError.NotFound, "Aktif randevu bulunamadı.");
        var (business, service, staff) = await LoadAsync(db, businessId, a.ServiceId, newStaffId ?? a.StaffMemberId, ct);
        EnsureChangeable(a, business);
        var placed = await PlaceAsync(db, business, service, staff[0], newStartUtc, a.Id, ct);
        a.StaffMemberId = placed.StaffMemberId;
        a.StartUtc = placed.StartUtc;
        a.EndUtc = placed.EndUtc;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return a;
    }

    private async Task<Appointment> PlaceAsync(EsnafDb db, Business business, Service service, StaffSchedule staff, DateTimeOffset startUtc, int? ignoreId, CancellationToken ct)
    {
        var rules = SlotRules.From(business);
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(startUtc, rules.Zone).DateTime);
        var busy = await BusyAsync(db, [staff.StaffId], Day(day, rules).AddDays(-1), Day(day, rules).AddDays(2), ignoreId, ct);
        if (!SlotEngine.IsValid(rules, service.DurationMinutes, staff, busy, time.GetUtcNow(), startUtc, out var reason))
        {
            var buffer = TimeSpan.FromMinutes(business.BufferMinutes);
            var end = startUtc.AddMinutes(service.DurationMinutes);
            var taken = busy.Any(b => startUtc < b.EndUtc + buffer && b.StartUtc - buffer < end);
            throw new BookingException(taken ? BookingError.SlotTaken : BookingError.NotAvailable, reason);
        }
        return new Appointment
        {
            BusinessId = business.Id,
            StaffMemberId = staff.StaffId,
            ServiceId = service.Id,
            StartUtc = startUtc,
            EndUtc = startUtc.AddMinutes(service.DurationMinutes),
            Status = AppointmentStatus.Booked,
            Code = "",
            CreatedAtUtc = time.GetUtcNow()
        };
    }

    private void EnsureChangeable(Appointment a, Business business)
    {
        if (a.StartUtc - time.GetUtcNow() < TimeSpan.FromHours(business.CancelWindowHours))
            throw new BookingException(BookingError.TooLateToChange, $"Randevuya {business.CancelWindowHours} saatten az kaldığı için değişiklik işletmeyle görüşülerek yapılabilir.");
    }

    private static async Task<Appointment> FindTrackedAsync(EsnafDb db, int businessId, string code, string phone, CancellationToken ct)
    {
        code = (code ?? "").Trim();
        if (code.Length != 6 || !code.All(char.IsAsciiDigit) || !TrPhone.TryNormalize(phone, out var p))
            throw new BookingException(BookingError.NotFound, "Randevu kodu ve telefon eşleşmedi.");
        var a = await db.Appointments.Include(x => x.Customer).Include(x => x.Service).Include(x => x.Staff)
            .SingleOrDefaultAsync(x => x.BusinessId == businessId && x.Code == code, ct);
        if (a?.Customer is null || a.Customer.Phone != p)
            throw new BookingException(BookingError.NotFound, "Randevu kodu ve telefon eşleşmedi.");
        return a;
    }

    private static async Task<(Business, Service, List<StaffSchedule>)> LoadAsync(EsnafDb db, int businessId, int serviceId, int? staffId, CancellationToken ct)
    {
        var business = await db.Businesses.Include(b => b.ClosedDays).AsNoTracking().SingleOrDefaultAsync(b => b.Id == businessId, ct)
            ?? throw new BookingException(BookingError.NotFound, "İşletme bulunamadı.");
        var service = await db.Services.AsNoTracking().SingleOrDefaultAsync(s => s.Id == serviceId && s.BusinessId == businessId && s.Active, ct)
            ?? throw new BookingException(BookingError.NotFound, "Hizmet bulunamadı.");
        var staff = await db.Staff.AsNoTracking().Include(s => s.Hours)
            .Where(s => s.BusinessId == businessId && s.Active && s.Services.Any(x => x.Id == serviceId) && (staffId == null || s.Id == staffId))
            .Select(s => new StaffSchedule(s.Id, s.Name, s.Hours.ToList()))
            .ToListAsync(ct);
        if (staff.Count == 0) throw new BookingException(BookingError.NotFound, "Bu hizmeti veren personel bulunamadı.");
        return (business, service, staff);
    }

    private static async Task<List<BusySpan>> BusyAsync(EsnafDb db, int[] staffIds, DateTimeOffset lo, DateTimeOffset hi, int? ignoreId, CancellationToken ct) =>
        await db.Appointments.AsNoTracking()
            .Where(a => staffIds.Contains(a.StaffMemberId) && a.Status == AppointmentStatus.Booked && a.StartUtc < hi && a.EndUtc > lo && a.Id != ignoreId)
            .Select(a => new BusySpan(a.StaffMemberId, a.StartUtc, a.EndUtc))
            .ToListAsync(ct);

    private static async Task<string> NewCodeAsync(EsnafDb db, int businessId, CancellationToken ct)
    {
        for (var i = 0; i < 20; i++)
        {
            var code = RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");
            if (!await db.Appointments.AnyAsync(a => a.BusinessId == businessId && a.Code == code, ct)) return code;
        }
        throw new InvalidOperationException("Randevu kodu üretilemedi.");
    }

    private static DateTimeOffset Day(DateOnly d, SlotRules rules)
    {
        var dt = d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return new DateTimeOffset(dt, rules.Zone.GetUtcOffset(dt)).ToUniversalTime();
    }
}
