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
    /// <summary>The same summary in rows, for a page that shows a card instead of a sentence.</summary>
    public IReadOnlyList<CardLine> Lines { get; init; } = [];

    /// <summary>What the reply must mention for the visitor to have seen this action: service, staff, day and hour.</summary>
    public IReadOnlyList<string> KeyFacts { get; init; } = [];
}

public sealed record CardLine(string Label, string Value);

/// <summary>What waits for a yes ("onay") or was just done ("oldu"). It is made from the action itself, never from the model's words.</summary>
public sealed record ReplyCard(string Kind, string Title, IReadOnlyList<CardLine> Lines, string? Code = null);

public sealed class EsnafSession(int businessId, string clientKey = "")
{
    private readonly Dictionary<string, PendingAction> _pending = [];

    public int BusinessId { get; } = businessId;

    /// <summary>Who is talking (the visitor's network address), for limits that must outlive one conversation.</summary>
    public string ClientKey { get; } = clientKey;
    public int Turn { get; private set; }
    public string LastUserMessage { get; private set; } = "";
    public int FailedVerifications { get; set; }
    public bool HandedOff => HandoffId is not null;

    /// <summary>The note the owner has from this conversation; what the visitor says later is added to it.</summary>
    public int? HandoffId { get; set; }

    /// <summary>Turn in which something was last passed on.</summary>
    public int HandoffTurn { get; set; }

    /// <summary>At most one action waits for consent, so a "yes" can only mean the summary the visitor just read.</summary>
    public IReadOnlyDictionary<string, PendingAction> Pending => _pending;

    /// <summary>Turn whose reply showed the waiting summary; consent counts only in the turn right after it.</summary>
    public int? ShownTurn { get; private set; }

    /// <summary>What was really booked, changed or cancelled in this turn, in words for the visitor.</summary>
    public string? Applied { get; private set; }

    private ReplyCard? _done;

    /// <summary>The card that belongs to the last reply, if it asked for a yes or carried one out.</summary>
    public ReplyCard? Card => _done ?? (ShownTurn == Turn && _pending.Values.FirstOrDefault() is { } p
        ? new ReplyCard("onay", p.Kind switch { PendingKind.Book => "Randevu", PendingKind.Cancel => "Randevu iptali", _ => "Saat değişikliği" }, p.Lines)
        : null);

    /// <summary>True once this conversation has made or looked up a real appointment, so that talk about one can be true.</summary>
    public bool KnowsAppointment { get; set; }

    /// <summary>The action whose summary stood in the last reply; the only one a yes can mean.</summary>
    public PendingAction? WaitingForYes => ShownTurn == Turn - 1 ? _pending.Values.FirstOrDefault(p => p.Turn < Turn) : null;

    /// <summary>The model tried to apply something the visitor has not just seen; the reply must show it again.</summary>
    public bool SummaryRequested { get; set; }

    public void BeginTurn(string userMessage)
    {
        Turn++;
        LastUserMessage = userMessage;
        SummaryRequested = false;
        Applied = null;
        _done = null;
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

    public void SetApplied(string message, ReplyCard card) => (Applied, KnowsAppointment, _done) = (message, true, card);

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
    private readonly Omer.AgentKit.WindowCounter _fails = new(time, Window);

    public bool IsLocked(string phone, string client) => _fails.Count("p:" + phone) >= MaxPerPhone || (client.Length > 0 && _fails.Count("c:" + client) >= MaxPerClient);

    public void Fail(string phone, string client)
    {
        _fails.Add("p:" + phone);
        if (client.Length > 0) _fails.Add("c:" + client);
    }
}

/// <summary>Sentences in which a reply says that something was done. Only the code knows whether it was.</summary>
public static partial class Claims
{
    public static bool SaysAppointmentChanged(string reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        return Changed().IsMatch(reply.ToLower(Consent.Tr));
    }

    public static bool SaysHandedOff(string reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        return HandedOff().IsMatch(reply.ToLower(Consent.Tr));
    }

    [GeneratedRegex(@"\brandevu(?:nuz\w*|yu|\s+kaydınız|\s+başarıyla)\b[^.!?\n]{0,80}?(?:(?:oluşturul|alın|onaylan|kaydedil|kesinleş|iptal edil|değiştiril|güncellen|ayarlan|taşın)(?:[dt][ıiuü]|m[ıiuü]ş(?:t[ıiuü]r)?)|oluşturdu[mk]|aldı[mk]|onayladı[mk]|kaydetti[mk]|iptal etti[mk]|değiştirdi[mk]|güncelledi[mk]|ayarladı[mk]|taşıdı[mk])(?!\p{L}|\s+m[ıiuü]\b)", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Changed();

    [GeneratedRegex(@"(?:işletme|salon|yetkili|sahib|müdür)\p{L}*(?:\s+\p{L}+){0,3}\s+(?:ileti(?:ldi|lmiş(?:tir)?|lecek(?:tir)?|yoru[mz])|iletti[mk]|ileteceğ?i[mz]|aktarı(?:ldı|lmış(?:tır)?|lacak(?:tır)?|yoru[mz])|aktardı[mk]|aktaracağı[mz])(?!\p{L}|\s+m[ıiuü]\b)", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex HandedOff();
}

public static partial class Consent
{
    internal static readonly CultureInfo Tr = new("tr-TR");

    /// <summary>
    /// The whole message must be a yes: it opens with one and every other word only repeats it, thanks or addresses the reader.
    /// One word that could change, question or limit the order ("ama", "mı", an hour) and it is no yes.
    /// </summary>
    public static bool IsExplicitYes(string message, PendingKind kind = PendingKind.Book)
    {
        ArgumentNullException.ThrowIfNull(message);
        var m = Decoration().Replace(message.Trim().ToLower(Tr), " ").Trim();
        if (m.Length is 0 or > 80 || !Yes().IsMatch(m)) return false;
        return (kind == PendingKind.Cancel || !m.Contains("iptal", StringComparison.Ordinal))
            && (kind == PendingKind.Reschedule || !(m.Contains("değiştir", StringComparison.Ordinal) || m.Contains("kaydır", StringComparison.Ordinal)));
    }

    /// <summary>A clear no drops the waiting action, so a later "yes" to something else cannot apply it.</summary>
    public static bool IsRefusal(string message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return No().IsMatch(message.Trim().ToLower(Tr));
    }

    [GeneratedRegex(@"[\s,.!;✅👍🙏😊🙂☺️️]+", RegexOptions.CultureInvariant)]
    private static partial Regex Decoration();

    [GeneratedRegex(@"^(?:peki (?:o zaman )?)?(?:evet|onaylıyorum|onaylayın|onayla|onaylarım|onay|kabul ediyorum|kabul|tamamdır|tamam|olur|okey|ok|doğru|aynen|kesinleştirin|olsun yazın|olsun yaz|yes|devam edin)(?: (?:evet|onaylıyorum|onaylayın|onayla|onaylarım|onay|kabul ediyorum|kabul|tamamdır|tamam|olur|aynen|lütfen|teşekkürler|teşekkür ederim|sağ olun|sağolun|eyvallah|kızım|oğlum|evladım|canım|abi|abla|hocam|ya|doğru|uygun|her şey|hepsi|bilgiler|bilgilerim|yazmışsınız|olan|bu|bunu|böyle|öyle|olsun|gitsin|yazın|yaz|kaydedin|kesinleştirin|kesinleştir|devam edin|randevuyu|oluşturun|oluştur|değiştirin|değiştir|kaydırın|kaydır|iptal edin|iptal et|that is correct|correct|please|thank you|thanks)){0,8}$", RegexOptions.CultureInvariant)]
    private static partial Regex Yes();

    [GeneratedRegex(@"^(?:hayır|yok|istemiyorum|vazgeçtim|vazgeç|onaylamıyorum|kabul etmiyorum|iptal etme)(?!\p{L})", RegexOptions.CultureInvariant)]
    private static partial Regex No();
}
