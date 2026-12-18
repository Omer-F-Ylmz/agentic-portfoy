using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Esnaf.Core;

public sealed record ErasureResult(bool Found, int CancelledAppointments, int ClearedHandoffs);

public sealed class PrivacyService(Func<EsnafDb> dbFactory, TimeProvider time)
{
    public static readonly TimeSpan DefaultRetention = TimeSpan.FromDays(730);
    public const string ErasedName = "Silindi";

    public async Task<ErasureResult> EraseCustomerAsync(int businessId, string phone, CancellationToken ct = default)
    {
        if (!TrPhone.TryNormalize(phone, out var normalized)) return new ErasureResult(false, 0, 0);
        await using var db = dbFactory();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = time.GetUtcNow();
        var handoffs = await db.Handoffs.Where(h => h.BusinessId == businessId && h.Phone == normalized).ToListAsync(ct);
        foreach (var h in handoffs)
        {
            h.Phone = null;
            h.CustomerName = null;
            h.Summary = "(KVKK talebiyle silindi)";
        }
        var customer = await db.Customers.SingleOrDefaultAsync(c => c.BusinessId == businessId && c.Phone == normalized, ct);
        var cancelled = 0;
        if (customer is not null)
        {
            var future = await db.Appointments.Where(a => a.CustomerId == customer.Id && a.Status == AppointmentStatus.Booked && a.StartUtc > now).ToListAsync(ct);
            foreach (var a in future)
            {
                a.Status = AppointmentStatus.Cancelled;
                a.CancelledAtUtc = now;
            }
            cancelled = future.Count;
            Anonymize(customer);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new ErasureResult(customer is not null || handoffs.Count > 0, cancelled, handoffs.Count);
    }

    public async Task<int> PurgeExpiredAsync(TimeSpan? retention = null, CancellationToken ct = default)
    {
        var cutoff = time.GetUtcNow() - (retention ?? DefaultRetention);
        await using var db = dbFactory();
        var candidates = await db.Customers.Where(c => c.Name != ErasedName).ToListAsync(ct);
        var purged = 0;
        foreach (var c in candidates)
        {
            var appts = await db.Appointments.Where(a => a.CustomerId == c.Id).Select(a => a.StartUtc).ToListAsync(ct);
            var last = appts.Count == 0 ? c.CreatedAtUtc : appts.Max();
            if (last >= cutoff) continue;
            Anonymize(c);
            purged++;
        }
        var oldHandoffs = await db.Handoffs.Where(h => h.Phone != null || h.CustomerName != null).ToListAsync(ct);
        foreach (var h in oldHandoffs.Where(h => h.CreatedAtUtc < cutoff))
        {
            h.Phone = null;
            h.CustomerName = null;
            h.Summary = "(saklama süresi doldu)";
        }
        await db.SaveChangesAsync(ct);
        return purged;
    }

    private static void Anonymize(Customer c)
    {
        c.Name = ErasedName;
        c.Phone = "silindi-" + c.Id.ToString(CultureInfo.InvariantCulture);
        c.KvkkConsentAtUtc = null;
        c.KvkkTextVersion = null;
    }
}
