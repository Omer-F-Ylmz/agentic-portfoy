using System.Collections.Concurrent;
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
    Microsoft.Extensions.Options.IOptions<EsnafWebOptions> options)
{
    private readonly ConcurrentDictionary<string, Conversation> _items = new();
    private readonly EsnafWebOptions _o = options.Value;

    public int Count => _items.Count;

    public async Task<(string Id, Conversation Conversation)> GetOrCreateAsync(string? id, CancellationToken ct)
    {
        Sweep();
        var now = time.GetUtcNow();
        if (id is { Length: 32 } && _items.TryGetValue(id, out var existing))
        {
            existing.LastUsed = now;
            return (id, existing);
        }
        if (_items.Count >= _o.MaxConversations)
        {
            var oldest = _items.OrderBy(kv => kv.Value.LastUsed).Take(_items.Count - _o.MaxConversations + 1).Select(kv => kv.Key).ToList();
            foreach (var k in oldest) _items.TryRemove(k, out _);
        }
        await using var db = dbFactory();
        var business = await db.Businesses.AsNoTracking().OrderBy(b => b.Id).FirstAsync(ct);
        var session = new EsnafSession(business.Id);
        var tools = new EsnafTools(session, new BookingService(dbFactory, time), knowledge.Base, dbFactory, time);
        var budgeted = new ChatClientBuilder(chat).Use(inner => new Omer.AgentKit.BudgetChatClient(inner, new Omer.AgentKit.TokenBudget(_o.ConversationTokenBudget))).Build();
        var conversation = new Conversation(new EsnafAgent(budgeted, tools, session, business.Name, time), session) { LastUsed = now };
        var newId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        _items[newId] = conversation;
        return (newId, conversation);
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
            await db.Database.EnsureCreatedAsync();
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
    public const string Reply = "Asistan \u015fu an //u00e7evrimd/u0131/u015f/u0131 modda; randevu i/u00e7in salonu arayabilirsiniz.";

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
