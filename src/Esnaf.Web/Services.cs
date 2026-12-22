using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Esnaf.Agent;
using Esnaf.Core;
using Esnaf.Knowledge;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;

namespace Esnaf.Web;

public sealed class EsnafWebOptions
{
    public string DatabasePath { get; set; } = Path.Combine("data", "esnaf.db");
    public string KnowledgePath { get; set; } = Path.Combine("data", "knowledge.db");
    public string? SeedDocuments { get; set; }
    public string AdminUser { get; set; } = "admin";
    public string? AdminPasswordHash { get; set; }
    public int ChatPerMinute { get; set; } = 20;
    public int MaxConversations { get; set; } = 1000;
    public TimeSpan ConversationIdle { get; set; } = TimeSpan.FromMinutes(30);
    public long ConversationTokenBudget { get; set; } = 60_000;
    public int MaxTurnsPerConversation { get; set; } = 40;

    /// <summary>New conversations per visitor address and hour. Every per-conversation limit is worthless without it.</summary>
    public int ConversationsPerHour { get; set; } = 30;

    /// <summary>Tokens all visitors together may use in a day, so that many addresses cannot empty the provider quota.</summary>
    public long DailyTokenBudget { get; set; } = 3_000_000;
}

public static class ClientAddress
{
    /// <summary>One IPv6 customer owns a whole /64, so limits count the network and not the single address.</summary>
    public static string Key(IPAddress? address)
    {
        if (address is null) return "unknown";
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (address.AddressFamily != AddressFamily.InterNetworkV6) return address.ToString();
        var b = address.GetAddressBytes();
        Array.Clear(b, 8, 8);
        return new IPAddress(b) + "/64";
    }
}

public sealed class DailyBudgetException() : Exception("Günlük token sınırı doldu.");

public sealed class DailyTokenBudget(Microsoft.Extensions.Options.IOptions<EsnafWebOptions> options, TimeProvider time)
{
    private readonly Lock _gate = new();
    private DateOnly _day;
    private long _used;

    public void EnsureAvailable()
    {
        lock (_gate)
        {
            Roll();
            if (_used >= options.Value.DailyTokenBudget) throw new DailyBudgetException();
        }
    }

    public void Add(long tokens)
    {
        lock (_gate)
        {
            Roll();
            if (tokens > 0) _used += tokens;
        }
    }

    private void Roll()
    {
        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        if (today == _day) return;
        _day = today;
        _used = 0;
    }
}

/// <summary>Charges every model call to the conversation and to the shared daily budget.</summary>
public sealed class DailyBudgetChatClient(IChatClient inner, DailyTokenBudget daily) : DelegatingChatClient(inner)
{
    public override async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        daily.EnsureAvailable();
        var list = messages as IList<ChatMessage> ?? messages.ToList();
        var response = await base.GetResponseAsync(list, options, cancellationToken);
        var reported = response.Usage?.TotalTokenCount ?? 0;
        daily.Add(reported > 0 ? reported : Omer.AgentKit.TokenBudget.Estimate(list) + Omer.AgentKit.TokenBudget.Estimate(response.Messages));
        return response;
    }
}

/// <summary>Deletes expired personal data every day; a server that runs for months would otherwise never do it.</summary>
public sealed class RetentionWorker(PrivacyService privacy, TimeProvider time, ILogger<RetentionWorker> log) : BackgroundService
{
    public static readonly TimeSpan Interval = TimeSpan.FromHours(24);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                var n = await privacy.PurgeExpiredAsync(ct: stoppingToken);
                if (n > 0) log.LogInformation("Saklama süresi dolan {Count} müşteri anonimleştirildi", n);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Saklama süresi temizliği başarısız");
            }
        }
    }
}

public static class PasswordHash
{
    public const int Iterations = 210_000;

    public static string Create(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password), salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string? stored)
    {
        var dummy = "pbkdf2$" + Iterations + "$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";
        var parts = (stored ?? dummy).Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2" || !int.TryParse(parts[1], out var iter) || iter < 100_000) parts = dummy.Split('$');
        byte[] salt, expected;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            expected = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }
        var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password ?? ""), salt, int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture), HashAlgorithmName.SHA256, expected.Length);
        return stored is not null && CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}

public sealed class KnowledgeService(KnowledgeBase kb)
{
    private readonly Lock _gate = new();
    public KnowledgeBase Base => kb;

    public int Ingest(SourceDocument doc)
    {
        lock (_gate) return kb.Ingest(doc);
    }

    public void Remove(string sourceId)
    {
        lock (_gate) kb.Remove(sourceId);
    }

    public IReadOnlyList<(string Source, int Chunks, int Suspicious)> Sources()
    {
        lock (_gate)
            return kb.Chunks.GroupBy(c => c.SourceId).OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => (g.Key, g.Count(), g.Count(c => c.Suspicious))).ToList();
    }
}

public sealed class Conversation(EsnafAgent agent, EsnafSession session)
{
    public EsnafAgent Agent { get; } = agent;
    public EsnafSession Session { get; } = session;
    public SemaphoreSlim Gate { get; } = new(1, 1);
    public DateTimeOffset LastUsed { get; set; }
}

public sealed class ConversationStore(
    IChatClient chat,
    KnowledgeService knowledge,
    Func<EsnafDb> dbFactory,
    TimeProvider time,
    Microsoft.Extensions.Options.IOptions<EsnafWebOptions> options,
    VerificationGuard guard,
    DailyTokenBudget daily)
{
    private readonly ConcurrentDictionary<string, Conversation> _items = new();
    private readonly ConcurrentDictionary<string, (int Count, DateTimeOffset Since)> _opened = new(StringComparer.Ordinal);
    private readonly EsnafWebOptions _o = options.Value;

    public int Count => _items.Count;

    /// <summary>The conversation, or null when this visitor has opened too many new ones in the last hour.</summary>
    public async Task<(string Id, Conversation Conversation)?> GetOrCreateAsync(string? id, string client, CancellationToken ct)
    {
        Sweep();
        var now = time.GetUtcNow();
        if (id is { Length: 32 } && _items.TryGetValue(id, out var existing))
        {
            existing.LastUsed = now;
            return (id, existing);
        }
        if (!MayOpen(client, now)) return null;
        if (_items.Count >= _o.MaxConversations)
        {
            var oldest = _items.OrderBy(kv => kv.Value.LastUsed).Take(_items.Count - _o.MaxConversations + 1).Select(kv => kv.Key).ToList();
            foreach (var k in oldest) _items.TryRemove(k, out _);
        }
        await using var db = dbFactory();
        var business = await db.Businesses.AsNoTracking().OrderBy(b => b.Id).FirstAsync(ct);
        var session = new EsnafSession(business.Id, client);
        var tools = new EsnafTools(session, new BookingService(dbFactory, time), knowledge.Base, dbFactory, time, guard);
        var budgeted = new ChatClientBuilder(chat).Use(inner => new DailyBudgetChatClient(inner, daily)).Use(inner => new Omer.AgentKit.BudgetChatClient(inner, new Omer.AgentKit.TokenBudget(_o.ConversationTokenBudget))).Build();
        var conversation = new Conversation(new EsnafAgent(budgeted, tools, session, business.Name, time), session) { LastUsed = now };
        var newId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        _items[newId] = conversation;
        return (newId, conversation);
    }

    private bool MayOpen(string client, DateTimeOffset now)
    {
        var hour = TimeSpan.FromHours(1);
        var v = _opened.AddOrUpdate(client, (1, now), (_, old) => now - old.Since >= hour ? (1, now) : (old.Count + 1, old.Since));
        if (_opened.Count > 10_000)
            foreach (var kv in _opened.Where(kv => now - kv.Value.Since >= hour).ToList()) _opened.TryRemove(kv.Key, out _);
        return v.Count <= _o.ConversationsPerHour;
    }

    public void Sweep()
    {
        var cutoff = time.GetUtcNow() - _o.ConversationIdle;
        foreach (var kv in _items.Where(kv => kv.Value.LastUsed < cutoff).ToList()) _items.TryRemove(kv.Key, out _);
    }
}

public static class Startup
{
    public static async Task SeedAsync(IServiceProvider sp, EsnafWebOptions o, ILogger log)
    {
        var factory = sp.GetRequiredService<Func<EsnafDb>>();
        await using (var db = factory())
        {
            await db.EnsureSchemaAsync();
            if (!await db.Businesses.AnyAsync())
            {
                db.Businesses.Add(DemoSeed.Create());
                await db.SaveChangesAsync();
                log.LogInformation("Demo işletme oluşturuldu.");
            }
        }
        var purged = await sp.GetRequiredService<PrivacyService>().PurgeExpiredAsync();
        if (purged > 0) log.LogInformation("Saklama süresi dolan {Count} müşteri anonimleştirildi", purged);
        var knowledge = sp.GetRequiredService<KnowledgeService>();
        if (knowledge.Base.Count == 0 && o.SeedDocuments is { Length: > 0 } dir && Directory.Exists(dir))
        {
            foreach (var f in Directory.EnumerateFiles(dir).Where(f => DocumentLoader.Extensions.Contains(Path.GetExtension(f).ToLowerInvariant())).Order(StringComparer.Ordinal))
                knowledge.Ingest(DocumentLoader.Load(f));
            log.LogInformation("Demo belgeler yüklendi: {Count} parça", knowledge.Base.Count);
        }
    }
}

public sealed class OfflineChatClient : IChatClient
{
    public const string Reply = "Asistan şu an çevrimdışı modda; randevu için salonu arayabilirsiniz.";

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, Reply)));

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Yield();
        yield return new ChatResponseUpdate(ChatRole.Assistant, Reply);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }
}
