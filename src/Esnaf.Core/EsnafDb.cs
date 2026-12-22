using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Esnaf.Core;

public sealed class EsnafDb(DbContextOptions<EsnafDb> options) : DbContext(options)
{
    public DbSet<Business> Businesses => Set<Business>();
    public DbSet<Service> Services => Set<Service>();
    public DbSet<StaffMember> Staff => Set<StaffMember>();
    public DbSet<WorkingHours> WorkingHours => Set<WorkingHours>();
    public DbSet<ClosedDay> ClosedDays => Set<ClosedDay>();
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Appointment> Appointments => Set<Appointment>();
    public DbSet<Handoff> Handoffs => Set<Handoff>();

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        b.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
        b.Properties<DateTimeOffset?>().HaveConversion<NullableUtcTicksConverter>();
        b.Properties<decimal>().HaveConversion<string>();
    }

    protected override void OnModelCreating(ModelBuilder m)
    {
        m.Entity<Business>().Property(x => x.Name).HasMaxLength(120);
        m.Entity<Service>().Property(x => x.Name).HasMaxLength(120);
        m.Entity<StaffMember>().Property(x => x.Name).HasMaxLength(120);
        m.Entity<Service>().HasMany(x => x.Staff).WithMany(x => x.Services).UsingEntity("StaffService");
        m.Entity<ClosedDay>().HasIndex(x => new { x.BusinessId, x.Date }).IsUnique();
        m.Entity<Customer>().Property(x => x.Name).HasMaxLength(120);
        m.Entity<Customer>().Property(x => x.Phone).HasMaxLength(16);
        m.Entity<Customer>().HasIndex(x => new { x.BusinessId, x.Phone }).IsUnique();
        m.Entity<Appointment>().Property(x => x.Code).HasMaxLength(6);
        m.Entity<Appointment>().Property(x => x.ContactName).HasMaxLength(120);
        m.Entity<Appointment>().HasIndex(x => new { x.BusinessId, x.Code }).IsUnique();
        m.Entity<Appointment>().HasIndex(x => new { x.StaffMemberId, x.StartUtc });
        m.Entity<Appointment>().HasOne(x => x.Staff).WithMany().HasForeignKey(x => x.StaffMemberId);
        m.Entity<Appointment>().HasOne(x => x.Service).WithMany().HasForeignKey(x => x.ServiceId);
        m.Entity<Appointment>().HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId);
        m.Entity<Handoff>().Property(x => x.Summary).HasMaxLength(2000);
        m.Entity<Handoff>().Property(x => x.Reason).HasMaxLength(200);
    }

    /// <summary>Creates the database, and adds columns that newer versions need to one that already exists.</summary>
    public async Task EnsureSchemaAsync(CancellationToken ct = default)
    {
        if (await Database.EnsureCreatedAsync(ct)) return;
        var columns = await Database.SqlQuery<string>($"SELECT name AS Value FROM pragma_table_info('Appointments')").ToListAsync(ct);
        if (!columns.Contains("ContactName", StringComparer.OrdinalIgnoreCase))
            await Database.ExecuteSqlAsync($"ALTER TABLE Appointments ADD COLUMN ContactName TEXT NULL", ct);
    }

    private sealed class UtcTicksConverter() : ValueConverter<DateTimeOffset, long>(
        v => v.UtcTicks,
        v => new DateTimeOffset(v, TimeSpan.Zero));

    private sealed class NullableUtcTicksConverter() : ValueConverter<DateTimeOffset?, long?>(
        v => v.HasValue ? v.Value.UtcTicks : null,
        v => v.HasValue ? new DateTimeOffset(v.Value, TimeSpan.Zero) : null);
}
