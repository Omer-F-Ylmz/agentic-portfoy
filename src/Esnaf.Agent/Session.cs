using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Esnaf.Agent;

public enum PendingKind
{
    Book,
    Cancel,
    Reschedule
}

public sealed record PendingAction(
    string Id,
    PendingKind Kind,
    int Turn,
    DateTimeOffset ExpiresAtUtc,
    string Summary,
    int? ServiceId = null,
    int? StaffId = null,
    DateTimeOffset? StartUtc = null,
    string? Name = null,
    string? Phone = null,
    string? Code = null)
{
    /// <summary>What the reply must mention for the visitor to have seen this action: service, staff, day and hour.</summary>
    public IReadOnlyList<string> KeyFacts { get; init; } = [];
}

public sealed class EsnafSession(int businessId, string clientKey = "")
{
    private readonly Dictionary<string, PendingAction> _pending = [];

    public int BusinessId { get; } = businessId;

    /// <summary>Who is talking (the visitor's network address), for limits that must outlive one conversation.</summary>
    public string ClientKey { get; } = clientKey;
    public int Turn { get; private set; }
    public string LastUserMessage { get; private set; } = "";
    public int FailedVerifications { get; set; }
    public bool HandedOff { get; set; }

    /// <summary>At most one action waits for consent, so a "yes" can only mean the summary the visitor just read.</summary>
    public IReadOnlyDictionary<string, PendingAction> Pending => _pending;

    /// <summary>Turn whose reply showed the waiting summary; consent counts only in the turn right after it.</summary>
    public int? ShownTurn { get; private set; }

    /// <summary>The model tried to apply something the visitor has not just seen; the reply must show it again.</summary>
    public bool SummaryRequested { get; set; }

    public void BeginTurn(string userMessage)
    {
        Turn++;
        LastUserMessage = userMessage;
        SummaryRequested = false;
        if (Consent.IsRefusal(userMessage)) ClearPending();
    }

    public PendingAction AddPending(Func<string, PendingAction> create)
    {
        ArgumentNullException.ThrowIfNull(create);
        ClearPending();
        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
        var p = create(id);
        _pending[id] = p;
        SummaryRequested = true;
        return p;
    }

    public void ClearPending()
    {
        _pending.Clear();
        ShownTurn = null;
    }

    /// <summary>
    /// Makes sure the visitor reads what they are asked to approve. When the model's reply leaves out the service, staff,
    /// day or hour of the waiting action, the summary is added to the reply by code.
    /// </summary>
    public string ShowPending(string reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        var p = _pending.Values.FirstOrDefault();
        if (p is null) return reply;
        var lower = reply.ToLower(Consent.Tr);
        var shown = p.KeyFacts.Count > 0 && p.KeyFacts.All(f => Mentions(lower, f.ToLower(Consent.Tr)));
        if (!shown && !SummaryRequested) return reply;
        if (!shown) reply = reply.TrimEnd() + "\n\nOnayınıza sunulan işlem: " + p.Summary + "\nOnaylıyor musunuz?";
        ShownTurn = Turn;
        return reply;
    }

    /// <summary>"3 mart" must not be found inside "13 mart"; "03 mart" is the same day.</summary>
    private static bool Mentions(string text, string fact) =>
        Regex.IsMatch(text, @"(?<![\p{L}\p{N}])" + (char.IsAsciiDigit(fact[0]) ? "0?" : "") + Regex.Escape(fact), RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
}

/// <summary>
/// Counts wrong code + phone attempts across conversations. A six-digit code can be guessed if every new conversation starts
/// from zero, so the count is kept per phone and per visitor and a correct answer does not reset it.
/// </summary>
public sealed class VerificationGuard(TimeProvider time)
{
    public const int MaxPerPhone = 8;
    public const int MaxPerClient = 15;
    public static readonly TimeSpan Window = TimeSpan.FromHours(6);
    private const int MaxKeys = 20_000;
    private readonly ConcurrentDictionary<string, (int Count, DateTimeOffset Since)> _fails = new(StringComparer.Ordinal);

    public bool IsLocked(string phone, string client) => Count("p:" + phone) >= MaxPerPhone || (client.Length > 0 && Count("c:" + client) >= MaxPerClient);

    public void Fail(string phone, string client)
    {
        if (_fails.Count > MaxKeys) Sweep();
        Add("p:" + phone);
        if (client.Length > 0) Add("c:" + client);
    }

    private int Count(string key) => _fails.TryGetValue(key, out var v) && time.GetUtcNow() - v.Since < Window ? v.Count : 0;

    private void Add(string key)
    {
        var now = time.GetUtcNow();
        _fails.AddOrUpdate(key, (1, now), (_, v) => now - v.Since >= Window ? (1, now) : (v.Count + 1, v.Since));
    }

    private void Sweep()
    {
        var now = time.GetUtcNow();
        foreach (var kv in _fails.Where(kv => now - kv.Value.Since >= Window).ToList()) _fails.TryRemove(kv.Key, out _);
    }
}

public static partial class Consent
{
    internal static readonly CultureInfo Tr = new("tr-TR");

    /// <summary>The whole message must be a yes. "Tamam ama 15:00 olsun", "olur mu?" and "kabul etmiyorum" are not.</summary>
    public static bool IsExplicitYes(string message, PendingKind kind = PendingKind.Book)
    {
        ArgumentNullException.ThrowIfNull(message);
        var m = message.Trim().ToLower(Tr);
        if (m.Length is 0 or > 80 || !Yes().IsMatch(m)) return false;
        return kind == PendingKind.Cancel || !m.Contains("iptal", StringComparison.Ordinal);
    }

    /// <summary>A clear no drops the waiting action, so a later "yes" to something else cannot apply it.</summary>
    public static bool IsRefusal(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return No().IsMatch(message.Trim().ToLower(Tr));
    }

    [GeneratedRegex(@"^(?:evet|onaylıyorum|onayla|onaylarım|kabul ediyorum|kabul|tamam|tamamdır|olur|ok|okey)(?:[\s,.!]+(?:evet|onaylıyorum|onayla|onaylarım|kabul ediyorum|kabul|tamam|tamamdır|olur|lütfen|teşekkürler|teşekkür ederim|sağ olun|sağolun|doğru|uygun|bilgiler doğru|randevuyu oluşturun|randevuyu oluştur|oluşturun|oluştur|değiştirin|değiştir|randevuyu iptal edin|randevuyu iptal et|iptal edin|iptal et)){0,4}[\s,.!]*$", RegexOptions.CultureInvariant)]
    private static partial Regex Yes();

    [GeneratedRegex(@"^(?:hayır|yok|istemiyorum|vazgeçtim|vazgeç|onaylamıyorum|kabul etmiyorum|iptal etme)(?!\p{L})", RegexOptions.CultureInvariant)]
    private static partial Regex No();
}
