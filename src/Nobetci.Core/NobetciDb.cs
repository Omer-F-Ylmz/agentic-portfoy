using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Nobetci.Core;

public sealed class NobetciDb(DbContextOptions<NobetciDb> options) : DbContext(options)
{
    public DbSet<Site> Sites => Set<Site>();
    public DbSet<LateFeeStep> LateFees => Set<LateFeeStep>();
    public DbSet<Unit> Units => Set<Unit>();
    public DbSet<Resident> Residents => Set<Resident>();
    public DbSet<ResidentMessage> Messages => Set<ResidentMessage>();
    public DbSet<WorkOrder> Orders => Set<WorkOrder>();
    public DbSet<Vendor> Vendors => Set<Vendor>();
    public DbSet<Quote> Quotes => Set<Quote>();
    public DbSet<Charge> Charges => Set<Charge>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<BankTransaction> Transactions => Set<BankTransaction>();
    public DbSet<KnownSender> KnownSenders => Set<KnownSender>();
    public DbSet<Proposal> Proposals => Set<Proposal>();
    public DbSet<Approval> Approvals => Set<Approval>();
    public DbSet<Expense> Expenses => Set<Expense>();
    public DbSet<OutgoingText> OutgoingTexts => Set<OutgoingText>();
    public DbSet<MonthlyReport> Reports => Set<MonthlyReport>();
    public DbSet<AuditEntry> Audit => Set<AuditEntry>();
    public DbSet<AuditSeal> Seals => Set<AuditSeal>();
    public DbSet<JobRun> Jobs => Set<JobRun>();

    protected override void ConfigureConventions(ModelConfigurationBuilder b)
    {
        b.Properties<DateTimeOffset>().HaveConversion<UtcTicksConverter>();
        b.Properties<DateTimeOffset?>().HaveConversion<NullableUtcTicksConverter>();
        b.Properties<Money>().HaveConversion<MoneyConverter>();
        b.Properties<decimal>().HaveConversion<string>();
        b.Properties<Enum>().HaveConversion<string>();
    }

    protected override void OnModelCreating(ModelBuilder m)
    {
        m.Entity<Unit>().HasIndex(x => new { x.SiteId, x.Block, x.No }).IsUnique();
        m.Entity<Unit>().Ignore(x => x.Code);
        m.Entity<Unit>().HasMany(x => x.Residents).WithOne().HasForeignKey(x => x.UnitId);
        m.Entity<ResidentMessage>().Property(x => x.Text).HasMaxLength(Limits.MessageChars);
        m.Entity<ResidentMessage>().HasIndex(x => x.TrackingCode).IsUnique();
        m.Entity<WorkOrder>().HasMany(x => x.Messages).WithOne().HasForeignKey(x => x.WorkOrderId);
        m.Entity<WorkOrder>().HasOne(x => x.Vendor).WithMany().HasForeignKey(x => x.VendorId);
        m.Entity<WorkOrder>().HasIndex(x => new { x.SiteId, x.State });
        m.Entity<Charge>().HasIndex(x => new { x.UnitId, x.Period, x.Title }).IsUnique();
        m.Entity<Payment>().HasIndex(x => x.UnitId);
        m.Entity<Payment>().HasIndex(x => x.BankTransactionId).IsUnique();
        m.Entity<BankTransaction>().HasIndex(x => new { x.SiteId, x.Reference }).IsUnique();
        m.Entity<KnownSender>().HasIndex(x => new { x.SenderKey, x.UnitId }).IsUnique();
        m.Entity<Proposal>().HasMany(x => x.Approvals).WithOne().HasForeignKey(x => x.ProposalId);
        m.Entity<Proposal>().HasIndex(x => new { x.SiteId, x.Target }).IsUnique().HasFilter("State = 'Pending'");
        m.Entity<Approval>().HasIndex(x => new { x.ProposalId, x.UserName }).IsUnique();
        m.Entity<Expense>().HasIndex(x => x.ProposalId).IsUnique();
        m.Entity<Expense>().HasIndex(x => x.QuoteId).IsUnique();
        m.Entity<MonthlyReport>().HasIndex(x => new { x.SiteId, x.Period }).IsUnique();
        m.Entity<AuditEntry>().HasKey(x => x.Seq);
        m.Entity<AuditEntry>().Property(x => x.Seq).ValueGeneratedNever();
        m.Entity<AuditSeal>().Property(x => x.Id).ValueGeneratedNever();
        m.Entity<LateFeeStep>().HasIndex(x => new { x.SiteId, x.From }).IsUnique();
        m.Entity<JobRun>().HasIndex(x => x.Key).IsUnique();
    }

    public async Task CreateAsync(CancellationToken ct = default)
    {
        if (!await Database.EnsureCreatedAsync(ct).ConfigureAwait(false)) return;
        await Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER audit_no_update BEFORE UPDATE ON Audit BEGIN SELECT RAISE(ABORT, 'audit rows are final'); END;
            CREATE TRIGGER audit_no_delete BEFORE DELETE ON Audit BEGIN SELECT RAISE(ABORT, 'audit rows are final'); END;
            """, ct).ConfigureAwait(false);
    }

    private sealed class UtcTicksConverter() : ValueConverter<DateTimeOffset, long>(v => v.UtcTicks, v => new DateTimeOffset(v, TimeSpan.Zero));

    private sealed class NullableUtcTicksConverter() : ValueConverter<DateTimeOffset?, long?>(
        v => v.HasValue ? v.Value.UtcTicks : null, v => v.HasValue ? new DateTimeOffset(v.Value, TimeSpan.Zero) : null);

    private sealed class MoneyConverter() : ValueConverter<Money, long>(v => v.Kurus, v => new Money(v));
}

public static class Limits
{
    public const int MessageChars = 1500;
    public const int TitleChars = 120;
    public const int ReasonChars = 300;
    public const int MessageRetentionDays = 730;
}

public sealed class NobetciException(string message) : Exception(message);

/// <summary>One write: every change and its audit row are saved together or not at all.</summary>
public sealed class WriteScope(NobetciDb db, AuditChain chain, DateTimeOffset now, string actor)
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() },
    };

    private AuditEntry? _last;
    private bool _read;

    public NobetciDb Db { get; } = db;

    public DateTimeOffset Now { get; } = now;

    public string Actor { get; } = actor;

    /// <summary>Data must hold ids, amounts, states and hashes only; no names, phone numbers or message text.</summary>
    public async Task AuditAsync(string action, object data, CancellationToken ct = default)
    {
        if (!_read)
        {
            _last = await Db.Audit.AsNoTracking().OrderByDescending(e => e.Seq).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            _read = true;
        }
        _last = chain.Next(_last, Now, Actor, action, System.Text.Json.JsonSerializer.Serialize(data, Json));
        Db.Audit.Add(_last);
    }

    internal async Task SealAsync(CancellationToken ct)
    {
        if (!_read || _last is null) return;
        var seal = await Db.Seals.SingleOrDefaultAsync(s => s.Id == 1, ct).ConfigureAwait(false);
        if (seal is null) Db.Seals.Add(new AuditSeal { Id = 1, Seq = _last.Seq, Mac = chain.Seal(_last.Seq, _last.Hash) });
        else (seal.Seq, seal.Mac) = (_last.Seq, chain.Seal(_last.Seq, _last.Hash));
    }
}

public sealed class NobetciStore(Func<NobetciDb> factory, AuditChain chain, TimeProvider time)
{
    public TimeProvider Time { get; } = time;

    public NobetciDb Read() => factory();

    /// <summary>SQLite takes the write lock when the transaction starts, so what is read inside cannot be changed by someone else before the save.</summary>
    public async Task<T> WriteAsync<T>(string actor, Func<WriteScope, Task<T>> work, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(actor);
        ArgumentNullException.ThrowIfNull(work);
        await using var db = factory();
        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        var scope = new WriteScope(db, chain, Time.GetUtcNow(), actor);
        var result = await work(scope).ConfigureAwait(false);
        await scope.SealAsync(ct).ConfigureAwait(false);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// The first row that does not fit; one past the last row when rows were cut off the end; 1 when a report remembers a chain
    /// that is no longer there.
    /// </summary>
    public async Task<long?> FirstBrokenAuditRowAsync(CancellationToken ct = default)
    {
        await using var db = factory();
        // One snapshot for the rows and the seal, without the write lock that an ordinary transaction takes.
        await db.Database.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = ((Microsoft.Data.Sqlite.SqliteConnection)db.Database.GetDbConnection()).BeginTransaction(deferred: true);
        await db.Database.UseTransactionAsync(tx, ct).ConfigureAwait(false);
        var rows = await db.Audit.AsNoTracking().OrderBy(e => e.Seq).ToListAsync(ct).ConfigureAwait(false);
        if (chain.FirstBroken(rows) is { } broken) return broken;
        var seal = await db.Seals.AsNoTracking().SingleOrDefaultAsync(s => s.Id == 1, ct).ConfigureAwait(false);
        var pins = await db.Reports.AsNoTracking().Select(r => r.AuditHead).Where(h => h != AuditChain.Genesis).ToListAsync(ct).ConfigureAwait(false);
        if (rows.Count == 0) return seal is null && pins.Count == 0 ? null : 1;
        if (pins.Count > 0 && !pins.ToHashSet(StringComparer.Ordinal).IsSubsetOf(rows.Select(r => r.Hash))) return 1;
        return seal is not null && seal.Seq == rows[^1].Seq && string.Equals(seal.Mac, chain.Seal(seal.Seq, rows[^1].Hash), StringComparison.Ordinal) ? null : rows[^1].Seq + 1;
    }

    public async Task<(long Seq, string Hash)> AuditHeadAsync(CancellationToken ct = default)
    {
        await using var db = factory();
        var last = await db.Audit.AsNoTracking().OrderByDescending(e => e.Seq).FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return last is null ? (0, AuditChain.Genesis) : (last.Seq, last.Hash);
    }

    /// <summary>After an erasure: old pages must not stay behind in the write-ahead log.</summary>
    public async Task TruncateLogAsync(CancellationToken ct = default)
    {
        await using var db = factory();
        await db.Database.ExecuteSqlRawAsync("PRAGMA wal_checkpoint(TRUNCATE)", ct).ConfigureAwait(false);
    }
}
