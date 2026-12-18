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
    string? Code = null);

public sealed class EsnafSession(int businessId)
{
    public const int MaxPending = 5;
    public int BusinessId { get; } = businessId;
    public int Turn { get; private set; }
    public string LastUserMessage { get; private set; } = "";
    public int FailedVerifications { get; set; }
    public bool HandedOff { get; set; }
    public Dictionary<string, PendingAction> Pending { get; } = [];

    public void BeginTurn(string userMessage)
    {
        Turn++;
        LastUserMessage = userMessage;
    }

    public PendingAction AddPending(Func<string, PendingAction> create)
    {
        foreach (var old in Pending.Keys.ToList().Take(Math.Max(0, Pending.Count - MaxPending + 1))) Pending.Remove(old);
        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(4));
        var p = create(id);
        Pending[id] = p;
        return p;
    }
}

public static partial class Consent
{
    private static readonly CultureInfo Tr = new("tr-TR");

    public static bool IsExplicitYes(string message)
    {
        var m = message.Trim().ToLower(Tr);
        if (m.Length is 0 or > 120) return false;
        if (Negative().IsMatch(m)) return false;
        return Positive().IsMatch(m);
    }

    [GeneratedRegex(@"^(evet|onaylıyorum|onaylıyorum\.|onayla|onaylarım|kabul ediyorum|kabul|tamam|olur|ok|evet onaylıyorum)\b")]
    private static partial Regex Positive();

    [GeneratedRegex(@"\b(hayır|istemiyorum|vazgeç|etme|yapma|değil|onaylamıyorum)\b")]
    private static partial Regex Negative();
}
