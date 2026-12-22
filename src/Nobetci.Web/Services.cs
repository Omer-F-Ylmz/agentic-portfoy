using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Nobetci.Agent;
using Nobetci.Core;
using Omer.AgentKit;

namespace Nobetci.Web;

public sealed record PanelUser(string Name, PanelRole Role, string PasswordHash);

public sealed class PanelUsers(IReadOnlyList<PanelUser> users)
{
    public const string StampClaim = "nobetci:stamp";

    public int Count => users.Count;

    /// <summary>Changes with the password, so a new password ends the sessions opened with the old one.</summary>
    public static string StampOf(PanelUser user) => Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(user.PasswordHash)))[..16];

    public PanelUser? Find(string? name) => users.FirstOrDefault(u => string.Equals(u.Name, name, StringComparison.Ordinal));

    /// <summary>"ad:manager:hash;ad2:auditor:hash". The hash comes from the hash-password command.</summary>
    public static PanelUsers Parse(string? text)
    {
        var list = new List<PanelUser>();
        foreach (var part in (text ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var f = part.Split(':', 3);
            if (f.Length != 3 || f[0].Length is < 2 or > 40 || !Enum.TryParse<PanelRole>(f[1], ignoreCase: true, out var role) || !Enum.IsDefined(role) || !f[2].StartsWith("pbkdf2$", StringComparison.Ordinal))
                throw new InvalidOperationException("NOBETCI_USERS biçimi: ad:manager|auditor:hash;…");
            if (f[0] is ProposalService.Agent or "sistem" or "sakin" or "kural") throw new InvalidOperationException($"'{f[0]}' kullanıcı adı olamaz; kayıtlarda sistemin kendisi için kullanılıyor.");
            if (list.Exists(u => string.Equals(u.Name, f[0], StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException($"Kullanıcı iki kez tanımlı: {f[0]}");
            list.Add(new PanelUser(f[0], role, f[2]));
        }
        return new PanelUsers(list);
    }
}

public static class ClientAddress
{
    /// <summary>One IPv6 visitor owns a whole /64, so the network is counted and not the single address.</summary>
    public static string Key(IPAddress? ip) => Network(ip, 64);

    /// <summary>A provider hands out a /48 or /56 as easily as a /64, so the wider network has a limit of its own.</summary>
    public static string Site(IPAddress? ip) => Network(ip, 48);

    private static string Network(IPAddress? ip, int prefix)
    {
        if (ip is null) return "yok";
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (ip.AddressFamily != AddressFamily.InterNetworkV6) return ip.ToString();
        var b = ip.GetAddressBytes();
        Array.Clear(b, prefix / 8, 16 - prefix / 8);
        return $"{new IPAddress(b)}/{prefix}";
    }
}

/// <summary>
/// Counts wrong passwords and access codes per account and address. An account-wide lock would let anyone shut a flat or the
/// manager out by typing wrong codes; guessing from many addresses is hopeless anyway against codes with 39 random bits.
/// </summary>
public sealed class AttemptGuard(TimeProvider time)
{
    public const int Max = 10;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(30);
    private readonly WindowCounter _failures = new(time, Window);

    public bool IsLocked(string subject) => _failures.Count(subject) >= Max;

    public void Failed(string subject) => _failures.Add(subject);

    public void Succeeded(string subject) => _failures.Reset(subject);
}

/// <summary>Tokens the whole installation may use in one day; after that the rules work without a model until midnight.</summary>
public sealed class DailyBudgetClient(IChatClient inner, TimeProvider time, long perDay) : DelegatingChatClient(inner)
{
    private readonly Lock _gate = new();
    private DateOnly _day;
    private TokenBudget _budget = new(perDay);

    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        TokenBudget budget;
        lock (_gate)
        {
            var today = Deadlines.LocalDate(time.GetUtcNow());
            if (today != _day) (_day, _budget) = (today, new TokenBudget(perDay));
            budget = _budget;
        }
        budget.EnsureAvailable();
        var list = messages as IList<ChatMessage> ?? [.. messages];
        var response = await base.GetResponseAsync(list, options, cancellationToken).ConfigureAwait(false);
        if (response.Usage?.TotalTokenCount is > 0 and var total) budget.Add(total);
        else budget.Add(TokenBudget.Estimate(list) + TokenBudget.Estimate(response.Messages));
        return response;
    }
}

/// <summary>The model for the whole application, or null when the installation runs on rules alone.</summary>
public sealed record Models(IChatClient? Plain, IChatClient? WithTools);

public sealed class SiteContext
{
    public int Id { get; set; }
    public string Name { get; set; } = "";

    public bool Demo { get; init; }
}

/// <summary>What runs without anyone looking: triage of new messages, deadlines, the morning round and data retention.</summary>
public sealed class Watch(NobetciStore store, SiteContext site, TriageAgent triage, OperationsAgent operations, OrderService orders, PrivacyService privacy, ILogger<Watch> log) : BackgroundService
{
    public static readonly TimeOnly RoundTime = new(7, 0);
    public static readonly TimeSpan CutOffAfter = TimeSpan.FromHours(1);
    private readonly SemaphoreSlim _wake = new(0, 1);
    private readonly SemaphoreSlim _round = new(1, 1);

    /// <summary>One round at a time, whether the clock or a manager starts it. Null when one is already running.</summary>
    public async Task<DailyResult?> RoundAsync(CancellationToken ct = default)
    {
        if (!await _round.WaitAsync(0, ct).ConfigureAwait(false)) return null;
        try
        {
            return await operations.RunAsync(site.Id, ct).ConfigureAwait(false);
        }
        finally
        {
            _round.Release();
        }
    }

    /// <summary>A new message should not wait for the next minute.</summary>
    public void Wake()
    {
        try
        {
            _wake.Release();
        }
        catch (SemaphoreFullException)
        {
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            // The rest of a long queue must not wait a minute after every batch.
            if (await StepAsync(stoppingToken).ConfigureAwait(false)) continue;
            await _wake.WaitAsync(TimeSpan.FromMinutes(1), stoppingToken).ConfigureAwait(false);
        }
    }

    /// <returns>True when new messages are still waiting and the last batch got somewhere, so the next step should follow at once.</returns>
    public async Task<bool> StepAsync(CancellationToken ct = default)
    {
        var more = false;
        await TryAsync("ayıklama", async () =>
        {
            var done = await triage.RunAsync(site.Id, ct).ConfigureAwait(false);
            more = done > 0 && await triage.HasNewAsync(site.Id, ct).ConfigureAwait(false);
            return done;
        }, ct).ConfigureAwait(false);
        await TryAsync("süre kontrolü", async () => await orders.MarkBreachesAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        var local = Deadlines.ToLocal(store.Time.GetUtcNow());
        if (TimeOnly.FromDateTime(local.DateTime) < RoundTime) return more;
        var day = DateOnly.FromDateTime(local.DateTime);
        await TryAsync("sabah nöbeti", () => OnceAsync($"round:{site.Id}:{day:yyyy-MM-dd}", async () =>
        {
            var r = await RoundAsync(ct).ConfigureAwait(false);
            return r is null ? "yönetici başlatmıştı" : $"model {r.ByModel}, kural {r.ByRules}" + (r.ModelFailed ? ", model iş yapmadı" : "");
        }, ct), ct).ConfigureAwait(false);
        await TryAsync("saklama süresi", () => OnceAsync($"purge:{day:yyyy-MM-dd}", async () => $"{await privacy.PurgeAsync(ct).ConfigureAwait(false)} kayıt", ct), ct).ConfigureAwait(false);
        // The log leaves the database file behind. Whoever puts back an old copy of the file cannot put back this line.
        await TryAsync("kayıt özeti", () => OnceAsync($"seal:{day:yyyy-MM-dd}", async () =>
        {
            var (seq, hash) = await store.AuditHeadAsync(ct).ConfigureAwait(false);
            return $"denetim izi {seq} kayıt, son özet {hash}";
        }, ct), ct).ConfigureAwait(false);
        return more;
    }

    /// <summary>
    /// The unique key is written first, so a restart or a second instance cannot run the same day twice. A job that was cut off
    /// in the middle is taken over after an hour; all of them can run again without doing anything twice.
    /// </summary>
    private async Task<int> OnceAsync(string key, Func<Task<string>> work, CancellationToken ct)
    {
        var mine = await store.WriteAsync("sistem", async w =>
        {
            var job = await w.Db.Jobs.SingleOrDefaultAsync(j => j.Key == key, ct).ConfigureAwait(false);
            if (job is not null && (job.FinishedAtUtc is not null || job.StartedAtUtc > w.Now - CutOffAfter)) return false;
            if (job is null) w.Db.Jobs.Add(new JobRun { Key = key, StartedAtUtc = w.Now });
            else job.StartedAtUtc = w.Now;
            return true;
        }, ct).ConfigureAwait(false);
        if (!mine) return 0;
        string result;
        try
        {
            result = await work().ConfigureAwait(false);
        }
        catch
        {
            await store.WriteAsync("sistem", async w => await w.Db.Jobs.Where(j => j.Key == key).ExecuteDeleteAsync(CancellationToken.None).ConfigureAwait(false), CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        await store.WriteAsync("sistem", async w =>
        {
            var job = await w.Db.Jobs.SingleAsync(j => j.Key == key, ct).ConfigureAwait(false);
            job.FinishedAtUtc = w.Now;
            job.Result = result;
            return 0;
        }, ct).ConfigureAwait(false);
        log.LogInformation("{Key}: {Result}", key, result);
        return 1;
    }

    private async Task TryAsync(string name, Func<Task<int>> work, CancellationToken ct)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            log.LogWarning(ex, "{Job} tamamlanamadı; bir dakika sonra yeniden denenecek", name);
        }
    }
}

public static class AccessCodes
{
    private const string Alphabet = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";

    public static string New() => RandomNumberGenerator.GetString(Alphabet, 4) + "-" + RandomNumberGenerator.GetString(Alphabet, 4);

    /// <summary>What people type: lower case, spaces, a missing dash.</summary>
    public static string Normalize(string? typed)
    {
        var s = new string((typed ?? "").Where(char.IsAsciiLetterOrDigit).ToArray()).ToUpperInvariant();
        return s.Length == 8 ? s[..4] + "-" + s[4..] : s.Length > 20 ? s[..20] : s;
    }
}
