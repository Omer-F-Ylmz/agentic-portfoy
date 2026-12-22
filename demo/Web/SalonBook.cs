using Esnaf.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Tarayici;

/// <summary>A salon with an empty book looks closed. A few invented customers are written in before the visitor arrives.</summary>
internal static class SalonBook
{
    private static readonly (string Name, string Phone, string Service, int Slot)[] Guests =
    [
        ("Zeynep Arslan", "0555 111 22 33", "Kadın saç kesimi", 4),
        ("Mert Demir", "0555 222 33 44", "Erkek saç kesimi", 9),
        ("Nurhan Çelik", "0555 333 44 55", "Tek renk boya", 7),
        ("Onur Şahin", "0555 444 55 66", "Sakal tıraşı", 50),
        ("Elif Yıldız", "0555 777 88 99", "Kadın saç kesimi", 40),
    ];

    public static async Task FillAsync(IServiceProvider services)
    {
        var (open, time) = (services.GetRequiredService<Func<EsnafDb>>(), services.GetRequiredService<TimeProvider>());
        var booking = new BookingService(open, time);
        await using var db = open();
        var salon = await db.Businesses.Include(b => b.Services).FirstAsync();
        var tomorrow = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime).AddDays(1);
        foreach (var (name, phone, wanted, slot) in Guests)
        {
            var service = salon.Services.Single(s => s.Name == wanted);
            var free = await booking.FindSlotsAsync(salon.Id, service.Id, tomorrow, tomorrow.AddDays(3), null, 80);
            if (free.Count == 0) continue;
            var at = free[Math.Min(slot, free.Count - 1)];
            var guest = await booking.UpsertCustomerAsync(salon.Id, name, phone, true);
            await booking.BookAsync(new BookingRequest(salon.Id, service.Id, at.StaffId, at.StartUtc, guest.Id));
        }
        db.Handoffs.Add(new Handoff
        {
            BusinessId = salon.Id, Reason = "şikâyet ya da özel istek", CustomerName = "Sevgi Kaya", Phone = "+905556667788", CreatedAtUtc = time.GetUtcNow().AddHours(-3),
            Summary = "Geçen haftaki boyanın rengi istediğimden koyu çıktı, düzeltilmesini istiyorum",
        });
        await db.SaveChangesAsync();
    }
}
