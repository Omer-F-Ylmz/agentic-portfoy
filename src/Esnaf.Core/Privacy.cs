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
        await SecureDeleteAsync(db, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = time.GetUtcNow();
        var national = normalized[3..];
        var handoffs = (await db.Handoffs.Where(h => h.BusinessId == businessId && h.Summary != ErasedSummary).ToListAsync(ct))
            .Where(h => h.Phone == normalized || Digits(h.Summary).Contains(national, StringComparison.Ordinal) || Digits(h.Reason).Contains(national, StringComparison.Ordinal))
            .ToList();
        foreach (var h in handoffs)
        {
            h.Phone = null;
            h.CustomerName = null;
            h.Reason = "(silindi)";
            h.Summary = ErasedSummary;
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
            await AnonymizeAsync(db, customer, ct);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new ErasureResult(customer is not null || handoffs.Count > 0, cancelled, handoffs.Count);
    }

    public async Task<int> PurgeExpiredAsync(TimeSpan? retention = null, CancellationToken ct = default)
    {
        var cutoff = time.GetUtcNow() - (retention ?? DefaultRetention);
        await using var db = dbFactory();
        await SecureDeleteAsync(db, ct);
        var candidates = await db.Customers.Where(c => c.Name != ErasedName).ToListAsync(ct);
        var purged = 0;
        foreach (var c in candidates)
        {
            var appts = await db.Appointments.Where(a => a.CustomerId == c.Id).Select(a => a.StartUtc).ToListAsync(ct);
            var last = appts.Count == 0 ? c.CreatedAtUtc : appts.Max();
            if (last >= cutoff) continue;
            await AnonymizeAsync(db, c, ct);
            purged++;
        }
        var oldHandoffs = await db.Handoffs.Where(h => h.Summary != ErasedSummary && h.Summary != ExpiredSummary).ToListAsync(ct);
        foreach (var h in oldHandoffs.Where(h => h.CreatedAtUtc < cutoff))
        {
            h.Phone = null;
            h.CustomerName = null;
            h.Reason = "(silindi)";
            h.Summary = ExpiredSummary;
        }
        await db.SaveChangesAsync(ct);
        return purged;
    }

    public const string ErasedSummary = "(KVKK talebiyle silindi)";
    public const string ExpiredSummary = "(saklama süresi doldu)";

    /// <summary>The model writes the summary, so a phone number can sit in the text while the phone field is empty.</summary>
    private static string Digits(string s) => new(s.Where(char.IsAsciiDigit).ToArray());

    /// <summary>Without this SQLite only unlinks the old row and the deleted name and phone stay readable in the file.</summary>
    private static async Task SecureDeleteAsync(EsnafDb db, CancellationToken ct)
    {
        await db.Database.OpenConnectionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("PRAGMA secure_delete=ON", ct);
    }

    private static async Task AnonymizeAsync(EsnafDb db, Customer c, CancellationToken ct)
    {
        foreach (var a in await db.Appointments.Where(a => a.CustomerId == c.Id && a.ContactName != null).ToListAsync(ct)) a.ContactName = null;
        c.Name = ErasedName;
        c.Phone = "silindi-" + c.Id.ToString(CultureInfo.InvariantCulture);
        c.KvkkConsentAtUtc = null;
        c.KvkkTextVersion = null;
    }
}
