using Microsoft.EntityFrameworkCore;

namespace Nobetci.Core;

/// <summary>What a manager sets up once and corrects now and then: flats, people, access codes, vendors and limits.</summary>
public sealed class SiteService(NobetciStore store)
{
    public const int MaxUnits = 1000;

    public Task<int> AddBlockAsync(int siteId, string? block, int floors, int perFloor, string user, CancellationToken ct = default)
    {
        var name = (block ?? "").Trim().ToUpperInvariant();
        if (name.Length > 3 || !name.All(char.IsAsciiLetterOrDigit)) throw new NobetciException("Blok adı en çok üç harf ya da rakam olabilir; tek bloklu binada boş bırakın.");
        if (floors is < 1 or > 60 || perFloor is < 1 or > 30) throw new NobetciException("Kat sayısı 1-60, kattaki daire sayısı 1-30 arasında olmalı.");
        return store.WriteAsync(user, async w =>
        {
            var units = await w.Db.Units.Where(u => u.SiteId == siteId).Select(u => new { u.Block, u.No }).ToListAsync(ct).ConfigureAwait(false);
            if (units.Exists(u => u.Block == name)) throw new NobetciException("Bu blok zaten var.");
            if (units.Count > 0 && (name.Length == 0 || units.Exists(u => u.Block.Length == 0))) throw new NobetciException("Birden çok blok varsa her bloğun adı olmalı.");
            if (units.Count + floors * perFloor > MaxUnits) throw new NobetciException($"En çok {MaxUnits} daire eklenebilir.");
            for (var i = 0; i < floors * perFloor; i++) w.Db.Units.Add(new Unit { SiteId = siteId, Block = name, No = i + 1, Floor = i / perFloor + 1 });
            await w.AuditAsync("units.added", new { block = name, units = floors * perFloor }, ct).ConfigureAwait(false);
            return floors * perFloor;
        }, ct);
    }

    public Task<int> AddResidentAsync(int siteId, int unitId, string? name, string? phone, bool isOwner, string user, CancellationToken ct = default)
    {
        var clean = OrderService.Plain(name, 80);
        if (clean.Length < 3) throw new NobetciException("Ad soyad gerekli.");
        var tel = OrderService.Plain(phone, 20);
        if (tel.Any(c => !char.IsAsciiDigit(c) && c is not (' ' or '+' or '(' or ')' or '-'))) throw new NobetciException("Telefon yalnız rakam içerebilir.");
        return store.WriteAsync(user, async w =>
        {
            await RequireUnitAsync(w, siteId, unitId, ct).ConfigureAwait(false);
            var person = new Resident { UnitId = unitId, Name = clean, Phone = tel.Length > 0 ? tel : null, IsOwner = isOwner };
            w.Db.Residents.Add(person);
            await w.Db.SaveChangesAsync(ct).ConfigureAwait(false);
            await w.AuditAsync("person.added", new { resident = person.Id, unit = unitId }, ct).ConfigureAwait(false);
            return person.Id;
        }, ct);
    }

    /// <summary>Only the hash is stored; the code is shown once to the manager who asked for it.</summary>
    public Task SetAccessCodesAsync(int siteId, IReadOnlyDictionary<int, string> hashes, string user, CancellationToken ct = default) =>
        store.WriteAsync(user, async w =>
        {
            foreach (var (unitId, hash) in hashes)
            {
                var unit = await RequireUnitAsync(w, siteId, unitId, ct).ConfigureAwait(false);
                unit.AccessCodeHash = hash;
                await w.AuditAsync("unit.code", new { unit = unitId }, ct).ConfigureAwait(false);
            }
            return 0;
        }, ct);

    public Task<int> AddVendorAsync(int siteId, string? name, Category category, string user, CancellationToken ct = default)
    {
        var clean = OrderService.Plain(name, 80);
        if (clean.Length < 2) throw new NobetciException("Usta ya da firma adı gerekli.");
        return store.WriteAsync(user, async w =>
        {
            var vendor = new Vendor { SiteId = siteId, Name = clean, Category = category };
            w.Db.Vendors.Add(vendor);
            await w.Db.SaveChangesAsync(ct).ConfigureAwait(false);
            await w.AuditAsync("vendor.added", new { vendor = vendor.Id, category }, ct).ConfigureAwait(false);
            return vendor.Id;
        }, ct);
    }

    public Task SetVendorActiveAsync(int siteId, int vendorId, bool active, string user, CancellationToken ct = default) =>
        store.WriteAsync(user, async w =>
        {
            var vendor = await w.Db.Vendors.SingleOrDefaultAsync(v => v.Id == vendorId && v.SiteId == siteId, ct).ConfigureAwait(false) ?? throw new NobetciException("Usta bulunamadı.");
            vendor.Active = active;
            await w.AuditAsync("vendor.active", new { vendor = vendorId, active }, ct).ConfigureAwait(false);
            return 0;
        }, ct);

    /// <param name="monthlyLateFee">As a fraction. The law sets five percent a month as the ceiling. A new rate counts from today on.</param>
    public Task UpdateAsync(int siteId, string? name, decimal monthlyLateFee, string user, CancellationToken ct = default)
    {
        var clean = OrderService.Plain(name, 80);
        if (clean.Length < 2) throw new NobetciException("Site adı gerekli.");
        if (monthlyLateFee is < 0 or > Ledger.LegalMonthlyRate) throw new NobetciException("Gecikme tazminatı aylık yüzde 0 ile 5 arasında olmalı (634 sayılı Kanun, m. 20).");
        return store.WriteAsync(user, async w =>
        {
            var site = await w.Db.Sites.SingleAsync(s => s.Id == siteId, ct).ConfigureAwait(false);
            site.Name = clean;
            var steps = await w.Db.LateFees.Where(r => r.SiteId == siteId).OrderBy(r => r.From).ToListAsync(ct).ConfigureAwait(false);
            var today = Deadlines.LocalDate(w.Now);
            var current = steps.Count == 0 ? Ledger.LegalMonthlyRate : steps[^1].Monthly;
            if (current != monthlyLateFee)
            {
                if (steps.Count == 0) w.Db.LateFees.Add(new LateFeeStep { SiteId = siteId, From = DateOnly.MinValue, Monthly = Ledger.LegalMonthlyRate });
                if (steps.Count > 0 && steps[^1].From == today) steps[^1].Monthly = monthlyLateFee;
                else w.Db.LateFees.Add(new LateFeeStep { SiteId = siteId, From = today, Monthly = monthlyLateFee });
            }
            await w.AuditAsync("site.updated", new { fee = monthlyLateFee, before = current }, ct).ConfigureAwait(false);
            return 0;
        }, ct);
    }

    private static async Task<Unit> RequireUnitAsync(WriteScope w, int siteId, int unitId, CancellationToken ct) =>
        await w.Db.Units.SingleOrDefaultAsync(u => u.Id == unitId && u.SiteId == siteId, ct).ConfigureAwait(false) ?? throw new NobetciException("Daire bulunamadı.");
}
