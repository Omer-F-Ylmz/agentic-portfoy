using Esnaf.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;

namespace Esnaf.Tests;

public sealed class BookingFixture : IAsyncDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"esnaf-{Guid.NewGuid():N}.db");
    public FakeTimeProvider Time { get; } = new(SlotEngineTests.Utc(2026, 3, 16, 8));
    public BookingService Booking { get; }
    public int BusinessId { get; private set; }
    public int OtherBusinessId { get; private set; }
    public int Haircut { get; private set; }
    public int Coloring { get; private set; }
    public int Ayse { get; private set; }
    public int Mehmet { get; private set; }

    public BookingFixture()
    {
        Booking = new BookingService(NewDb, Time);
        using var db = NewDb();
        db.Database.EnsureCreated();
        var haircut = new Service { Name = "Saç kesimi", DurationMinutes = 30, PriceTry = 500m };
        var coloring = new Service { Name = "Boya", DurationMinutes = 90, PriceTry = 1800m };
        var ayse = new StaffMember { Name = "Ayşe", Services = [haircut, coloring], Hours = Week("09:00", "19:00", "13:00", "14:00", DayOfWeek.Sunday) };
        var mehmet = new StaffMember { Name = "Mehmet", Services = [haircut], Hours = Week("10:00", "20:00", null, null, DayOfWeek.Monday) };
        var b = new Business { Name = "Demo Kuaför", Services = [haircut, coloring], Staff = [ayse, mehmet], ClosedDays = [new ClosedDay { Date = new DateOnly(2026, 3, 25), Reason = "Bakım" }] };
        var other = new Business { Name = "Başka İşletme" };
        db.AddRange(b, other);
        db.SaveChanges();
        (BusinessId, OtherBusinessId, Haircut, Coloring, Ayse, Mehmet) = (b.Id, other.Id, haircut.Id, coloring.Id, ayse.Id, mehmet.Id);
    }

    public EsnafDb NewDb() => new(new DbContextOptionsBuilder<EsnafDb>().UseSqlite($"Data Source={_path};Default Timeout=60").Options);

    public Task<Customer> Customer(string phone = "0532 111 22 33", bool consent = true, int? business = null) =>
        Booking.UpsertCustomerAsync(business ?? BusinessId, "Deniz", phone, consent);

    public Task<Appointment> Book(int customerId, DateTimeOffset start, int? staff = null, int? service = null) =>
        Booking.BookAsync(new BookingRequest(BusinessId, service ?? Haircut, staff ?? Ayse, start, customerId));

    private static List<WorkingHours> Week(string open, string close, string? bs, string? be, DayOfWeek off) =>
        Enum.GetValues<DayOfWeek>().Where(d => d != off).Select(d => new WorkingHours
        {
            Day = d,
            Open = TimeOnly.Parse(open),
            Close = TimeOnly.Parse(close),
            BreakStart = bs is null ? null : TimeOnly.Parse(bs),
            BreakEnd = be is null ? null : TimeOnly.Parse(be)
        }).ToList();

    public ValueTask DisposeAsync()
    {
        SqliteConnection.ClearAllPools();
        foreach (var f in new[] { _path, _path + "-wal", _path + "-shm", _path + "-journal" })
            if (File.Exists(f)) File.Delete(f);
        return ValueTask.CompletedTask;
    }
}

public class BookingTests
{
    private static readonly DateTimeOffset Tue10 = SlotEngineTests.Utc(2026, 3, 17, 10);

    private static async Task<BookingException> Fails(Func<Task> act) => await Assert.ThrowsAsync<BookingException>(act);

    [Fact]
    public async Task Booking_creates_appointment_with_code()
    {
        await using var f = new BookingFixture();
        var c = await f.Customer();
        var a = await f.Book(c.Id, Tue10);
        Assert.Matches("^[0-9]{6}$", a.Code);
        Assert.Equal(Tue10.AddMinutes(30), a.EndUtc);
        Assert.Equal(AppointmentStatus.Booked, a.Status);
    }

    [Fact]
    public async Task Same_slot_twice_is_taken()
    {
        await using var f = new BookingFixture();
        var c = await f.Customer();
        await f.Book(c.Id, Tue10);
        var c2 = await f.Customer("0533 222 33 44");
        Assert.Equal(BookingError.SlotTaken, (await Fails(() => f.Book(c2.Id, Tue10))).Error);
    }

    [Fact]
    public async Task Buffer_conflict_is_taken()
    {
        await using var f = new BookingFixture();
        var c = await f.Customer();
        await f.Book(c.Id, Tue10);
        Assert.Equal(BookingError.SlotTaken, (await Fails(() => f.Book(c.Id, Tue10.AddMinutes(30)))).Error);
        var ok = await f.Book(c.Id, Tue10.AddMinutes(45));
        Assert.NotNull(ok);
    }

    [Fact]
    public async Task Same_time_with_other_staff_is_allowed()
    {
        await using var f = new BookingFixture();
        var c = await f.Customer();
        await f.Book(c.Id, Tue10);
        var b = await f.Book(c.Id, Tue10, f.Mehmet);
        Assert.Equal(f.Mehmet, b.StaffMemberId);
    }

    [Fact]
    public async Task Booking_without_consent_is_refused()
    {
        await using var f = new BookingFixture();
        var c = await f.Customer(consent: false);
        Assert.Equal(BookingError.NoConsent, (await Fails(() => f.Book(c.Id, Tue10))).Error);
    }

    [Fact]
    public async Task Consent_is_recorded_once_with_version()
    {
        await using var f = new BookingFixture();
        var c1 = await f.Customer(consent: true);
        f.Time.Advance(TimeSpan.FromDays(1));
        var c2 = await f.Customer("+90 532 111 22 33", consent: true);
        Assert.Equal(c1.Id, c2.Id);
        Assert.Equal(c1.KvkkConsentAtUtc, c2.KvkkConsentAtUtc);
        Assert.Equal(BookingService.KvkkTextVersion, c2.KvkkTextVersion);
    }

    [Theory]
    [InlineData(12, 0)]
    [InlineData(13, 30)]
    [InlineData(18, 45)]
    [InlineData(8, 0)]
    [InlineData(10, 5)]
    public async Task Unavailable_times_are_refused(int hour, int minute)
    {
        await using var f = new BookingFixture();
        var c = await f.Customer();
        var start = SlotEngineTests.Utc(2026, 3, 17, hour, minute);
        var e = await Fails(() => f.Book(c.Id, start, service: hour == 12 ? f.Coloring : f.Haircut));
        Assert.Equal(BookingError.NotAvailable, e.Error);
    }

    [Fact]
    public async Task Lead_time_blocks_soon_bookings()
    {
        await using var f = new BookingFixture();
        var c = await f.Customer();
        Assert.Equal(BookingError.NotAvailable, (await Fails(() => f.Book(c.Id, SlotEngineTests.Utc(2026, 3, 16, 9)))).Error);
        Assert.NotNull(await f.Book(c.Id, SlotEngineTests.Utc(2026, 3, 16, 10)));
    }

    [Theory]
    [InlineData(2026, 3, 20)]
    [InlineData(2026, 3, 25)]
    [InlineData(2026, 3, 22)]
    public async Task Closed_days_are_refused(int y, int m, int d)
    {
        await using var f = new BookingFixture();
        var c = await f.Customer();
        Assert.Equal(BookingError.NotAvailable, (await Fails(() => f.Book(c.Id, SlotEngineTests.Utc(y, m, d, 11)))).Error);
    }

    [Fact]
    public async Task Staff_not_offering_service_is_not_found()
    {
        await using var f = new BookingFixture();
        var c = await f.Customer();
        Assert.Equal(BookingError.NotFound, (await Fails(() => f.Book(c.Id, Tue10, f.Mehmet, f.Coloring))).Error);
    }

    [Fact]
    public async Task Customer_of_other_business_is_not_found()
    {
        await using var f = new BookingFixture();
        var c = await f.Customer(business: f.OtherBusinessId);
        Assert.Equal(BookingError.NotFound, (await Fails(() => f.Book(c.Id, Tue10))).Error);
    }

    [Fact]
    public async Task Fifty_parallel_bookings_yield_exactly_one()
    {
        await using var f = new BookingFixture();
        var customers = new List<Customer>();
        for (var i = 0; i < 50; i++) customers.Add(await f.Customer($"0532 000 {i / 100 % 10}{i / 10 % 10} {i % 10}0"));
        var results = await Task.WhenAll(customers.Select(c => Task.Run(async () =>
        {
            try { await f.Book(c.Id, Tue10); return (BookingError?)null; }
            catch (BookingException e) { return e.Error; }
        })));
        Assert.Equal(1, results.Count(r => r is null));
        Assert.All(results.Where(r => r is not null), r => Assert.Equal(BookingError.SlotTaken, r));
        await using var db = f.NewDb();
        Assert.Equal(1, await db.Appointments.CountAsync());
    }

    [Fact]
    public async Task Cancel_requires_matching_phone()
    {
        await using var f = new BookingFixture();
        var c = await f.Customer();
        var a = await f.Book(c.Id, Tue10);
        Assert.Equal(BookingError.NotFound, (await Fails(() => f.Booking.CancelAsync(f.BusinessId, a.Code, "0555 999 88 77"))).Error);
        Assert.Equal(BookingError.NotFound, (await Fails(() => f.Booking.CancelAsync(f.OtherBusinessId, a.Code, "0532 111 22 33"))).Error);
        var cancelled = await f.Booking.CancelAsync(f.BusinessId, a.Code, "05321112233");
        Assert.Equal(AppointmentStatus.Cancelled, cancelled.Status);
    }

    [Fact]
    public async Task Cancelled_slot_becomes_free()
    {
        await using var f = new BookingFixture();
        var c = await f.Customer();
        var a = await f.Book(c.Id, Tue10);
        await f.Booking.CancelAsync(f.BusinessId, a.Code, c.Phone);
        var again = await f.Book(c.Id, Tue10);
        Assert.NotEqual(a.Code, again.Code);
    }

    [Fact]
    public async Task Cancel_inside_window_is_refused()
    {
        await using var f = new BookingFixture();
        var c = await f.Customer();
        var a = await f.Book(c.Id, Tue10);
        f.Time.SetUtcNow(Tue10.AddMinutes(-90));
        Assert.Equal(BookingError.TooLateToChange, (await Fails(() => f.Booking.CancelAsync(f.BusinessId, a.Code, c.Phone))).Error);
    }

    [Fact]
    public async Task Reschedule_moves_and_frees_old_slot()
    {
        await using var f = new BookingFixture();
        var c = await f.Customer();
        var a = await f.Book(c.Id, Tue10);
        var moved = await f.Booking.RescheduleAsync(f.BusinessId, a.Code, c.Phone, Tue10.AddHours(5));
        Assert.Equal(Tue10.AddHours(5), moved.StartUtc);
        Assert.Equal(a.Code, moved.Code);
        Assert.NotNull(await f.Book(c.Id, Tue10));
    }

    [Fact]
    public async Task Reschedule_to_adjacent_own_slot_is_allowed()
    {
        await using var f = new BookingFixture();
        var c = await f.Customer();
        var a = await f.Book(c.Id, Tue10);
        var moved = await f.Booking.RescheduleAsync(f.BusinessId, a.Code, c.Phone, Tue10.AddMinutes(15));
        Assert.Equal(Tue10.AddMinutes(15), moved.StartUtc);
    }

    [Fact]
    public async Task Reschedule_into_taken_slot_is_refused()
    {
        await using var f = new BookingFixture();
        var c = await f.Customer();
        var a = await f.Book(c.Id, Tue10);
        await f.Book(c.Id, Tue10.AddHours(2));
        Assert.Equal(BookingError.SlotTaken, (await Fails(() => f.Booking.RescheduleAsync(f.BusinessId, a.Code, c.Phone, Tue10.AddHours(2)))).Error);
    }

    [Fact]
    public async Task Reschedule_to_other_staff()
    {
        await using var f = new BookingFixture();
        var c = await f.Customer();
        var a = await f.Book(c.Id, Tue10);
        var moved = await f.Booking.RescheduleAsync(f.BusinessId, a.Code, c.Phone, Tue10, f.Mehmet);
        Assert.Equal(f.Mehmet, moved.StaffMemberId);
    }

    [Fact]
    public async Task Upcoming_lists_only_own_future_appointments()
    {
        await using var f = new BookingFixture();
        var me = await f.Customer();
        var other = await f.Customer("0533 222 33 44");
        var a = await f.Book(me.Id, Tue10);
        await f.Book(me.Id, Tue10.AddDays(1));
        await f.Book(other.Id, Tue10.AddHours(4));
        var list = await f.Booking.UpcomingForPhoneAsync(f.BusinessId, me.Phone, a.Code);
        Assert.Equal(2, list.Count);
        Assert.All(list, x => Assert.Equal(me.Id, x.CustomerId));
        Assert.True(list[0].StartUtc < list[1].StartUtc);
    }

    [Fact]
    public async Task Find_slots_excludes_booked_times()
    {
        await using var f = new BookingFixture();
        var c = await f.Customer();
        await f.Book(c.Id, Tue10, f.Ayse);
        var slots = await f.Booking.FindSlotsAsync(f.BusinessId, f.Haircut, new DateOnly(2026, 3, 17), new DateOnly(2026, 3, 17), f.Ayse, 50);
        Assert.DoesNotContain(slots, s => s.StartUtc == Tue10);
        Assert.Contains(slots, s => s.StartUtc == Tue10.AddMinutes(45));
    }

    [Fact]
    public async Task Find_slots_spans_all_capable_staff()
    {
        await using var f = new BookingFixture();
        var slots = await f.Booking.FindSlotsAsync(f.BusinessId, f.Haircut, new DateOnly(2026, 3, 17), new DateOnly(2026, 3, 17), max: 50);
        Assert.Contains(slots, s => s.StaffId == f.Ayse);
        Assert.Contains(slots, s => s.StaffId == f.Mehmet);
        var coloring = await f.Booking.FindSlotsAsync(f.BusinessId, f.Coloring, new DateOnly(2026, 3, 17), new DateOnly(2026, 3, 17), max: 50);
        Assert.All(coloring, s => Assert.Equal(f.Ayse, s.StaffId));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Empty_name_is_invalid(string name)
    {
        await using var f = new BookingFixture();
        var e = await Fails(() => f.Booking.UpsertCustomerAsync(f.BusinessId, name, "0532 111 22 33", true));
        Assert.Equal(BookingError.InvalidInput, e.Error);
    }

    [Fact]
    public async Task Long_name_is_invalid()
    {
        await using var f = new BookingFixture();
        var e = await Fails(() => f.Booking.UpsertCustomerAsync(f.BusinessId, new string('a', 81), "0532 111 22 33", true));
        Assert.Equal(BookingError.InvalidInput, e.Error);
    }
}

public class PhoneTests
{
    [Theory]
    [InlineData("0532 123 45 67", "+905321234567")]
    [InlineData("+90 (532) 123-45-67", "+905321234567")]
    [InlineData("905321234567", "+905321234567")]
    [InlineData("5321234567", "+905321234567")]
    [InlineData("0212 555 11 22", "+902125551122")]
    public void Valid_numbers_normalize(string input, string expected)
    {
        Assert.True(TrPhone.TryNormalize(input, out var p));
        Assert.Equal(expected, p);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("123")]
    [InlineData("0132 123 45 67")]
    [InlineData("+1 415 555 0100")]
    [InlineData("' OR 1=1 --")]
    [InlineData("053212345678901234567890123456789012")]
    public void Invalid_numbers_are_rejected(string? input)
    {
        Assert.False(TrPhone.TryNormalize(input, out _));
    }

    [Fact]
    public void Mask_hides_middle_digits()
    {
        Assert.Equal("+9053******67", TrPhone.Mask("+905321234567"));
    }
}
