using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Nobetci.Core;
using Omer.AgentKit;

namespace Nobetci.Agent;

/// <summary>What leaves for a model provider: no phone, e-mail, account or identity number, and no name of a resident.</summary>
public static partial class Pii
{
    private const string Person = "[kişi]";

    public static string Redact(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var t = EmailRx().Replace(text, "[e-posta]");
        t = IbanRx().Replace(t, "[iban]");
        t = NumberRx().Replace(t, "[numara]");
        return TitledRx().Replace(t, Person + " $2");
    }

    /// <param name="names">The parts of residents' names, folded; see <see cref="NamesAsync"/>.</param>
    public static string Redact(string text, IReadOnlySet<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var t = Redact(text);
        if (names.Count == 0) return t;
        var words = WordRx().Matches(t);
        var hide = new bool[words.Count];
        for (var i = 0; i < words.Count; i++)
        {
            if (!names.Contains(TrFold.Fold(words[i].Value))) continue;
            // Many names are also things (Deniz, Demir, Işık). Two in a row are a person; a single one is a person when it is
            // written like a name in the middle of a sentence or carries an apostrophe.
            if (i + 1 < words.Count && names.Contains(TrFold.Fold(words[i + 1].Value)) && Between(t, words[i], words[i + 1]) == " ") hide[i] = hide[i + 1] = true;
            else if (IsNameLike(t, words[i])) hide[i] = true;
        }
        var sb = new System.Text.StringBuilder(t.Length);
        var at = 0;
        for (var i = 0; i < words.Count; i++)
        {
            if (!hide[i]) continue;
            var joined = i > 0 && hide[i - 1] && Between(t, words[i - 1], words[i]) == " ";
            if (!joined) sb.Append(t, at, words[i].Index - at).Append(Person);
            at = words[i].Index + words[i].Length;
        }
        return sb.Append(t, at, t.Length - at).ToString();
    }

    public static async Task<IReadOnlySet<string>> NamesAsync(NobetciDb db, int siteId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var names = await db.Residents.AsNoTracking().Where(r => db.Units.Any(u => u.Id == r.UnitId && u.SiteId == siteId)).Select(r => r.Name).ToListAsync(ct).ConfigureAwait(false);
        return names.SelectMany(n => TrFold.Fold(n).Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(p => p.Length > 1).ToHashSet(StringComparer.Ordinal);
    }

    private static string Between(string text, Match a, Match b) => text[(a.Index + a.Length)..b.Index];

    private static bool IsNameLike(string text, Match word)
    {
        var v = word.Value;
        if (!char.IsUpper(v[0]) || (v.Length > 1 && char.IsUpper(v[1]))) return false;
        var end = word.Index + v.Length;
        if (end < text.Length && text[end] is '\'' or '’') return true;
        var before = text.AsSpan(0, word.Index).TrimEnd();
        return before.Length > 0 && before[^1] is not ('.' or '!' or '?' or ':' or '\n');
    }

    [GeneratedRegex(@"\p{L}+", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex WordRx();

    [GeneratedRegex(@"\b(\p{Lu}[\p{Ll}]{1,20}(?: \p{Lu}[\p{Ll}]{1,20})?) (Bey|Hanım|Hanim|Abla|Abi|Ağabey|Amca|Teyze|Dede|Usta)\b", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex TitledRx();

    [GeneratedRegex(@"[\p{L}\p{N}._%+-]{1,64}\s?@\s?[\p{L}\p{N}-]{1,63}(?:\.[\p{L}\p{N}-]{1,63}){1,4}", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex EmailRx();

    [GeneratedRegex(@"\bTR\s?\d{2}(?:\s?\d){10,24}", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, 1000)]
    private static partial Regex IbanRx();

    [GeneratedRegex(@"(?<!\d)(?!(?:0?[1-9]|[12]\d|3[01])[./](?:0?[1-9]|1[0-2])[./]20\d{2}(?!\d| ?\d))\+?\d(?:[ .()/-]{0,2}\d){6,}(?!\d)", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex NumberRx();
}

public sealed record TriageOutcome(TriageDecision Decision, bool UsedModel, string? ModelProblem);

/// <summary>
/// Turns a message into a work order. Rules answer first and always give a full decision; the model may then improve the
/// category, title and place, and may raise the priority. It can neither lower a priority nor join two orders.
/// </summary>
public sealed partial class TriageAgent(IChatClient? chat, NobetciStore store, OrderService orders)
{
    public const int MaxFailures = 3;

    /// <summary>After this many the caller looks at deadlines again before the next batch.</summary>
    public const int Batch = 50;

    private sealed record Answer(string? Category, string? Priority, string? Title, string? Location);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { AllowTrailingCommas = true, ReadCommentHandling = JsonCommentHandling.Skip };

    /// <summary>
    /// Triages waiting messages, at most <see cref="Batch"/> in one go. None of them is an emergency by the rules: those became
    /// work orders the moment they arrived. One that fails goes to the end of the queue and does not hold up the others; after a
    /// few failures it becomes a work order as it is, for a person to read.
    /// </summary>
    public async Task<int> RunAsync(int siteId, CancellationToken ct = default)
    {
        List<int> waiting;
        await using (var db = store.Read())
            waiting = await db.Messages.AsNoTracking().Where(m => m.SiteId == siteId && m.TriagedAtUtc == null).OrderBy(m => m.TriageFailures).ThenBy(m => m.Id).Select(m => m.Id).Take(Batch).ToListAsync(ct).ConfigureAwait(false);
        var done = 0;
        foreach (var id in waiting)
        {
            try
            {
                await HandleAsync(id, ct).ConfigureAwait(false);
                done++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                if (await FailedAsync(id, ct).ConfigureAwait(false)) done++;
            }
        }
        return done;
    }

    /// <summary>True when a message is waiting that nobody has tried yet.</summary>
    public async Task<bool> HasNewAsync(int siteId, CancellationToken ct = default)
    {
        await using var db = store.Read();
        return await db.Messages.AsNoTracking().AnyAsync(m => m.SiteId == siteId && m.TriagedAtUtc == null && m.TriageFailures == 0, ct).ConfigureAwait(false);
    }

    /// <returns>True when the message was handed to a person.</returns>
    private async Task<bool> FailedAsync(int messageId, CancellationToken ct)
    {
        try
        {
            var failures = await store.WriteAsync(ProposalService.Agent, async w =>
            {
                var m = await w.Db.Messages.SingleOrDefaultAsync(x => x.Id == messageId, ct).ConfigureAwait(false);
                return m is null ? 0 : ++m.TriageFailures;
            }, ct).ConfigureAwait(false);
            if (failures < MaxFailures) return false;
            await orders.ApplyAsync(messageId, new TriageDecision(Category.Management, Priority.High, "Elle okunması gereken mesaj", "", "rule"), ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return false;
        }
    }

    public async Task<int> HandleAsync(int messageId, CancellationToken ct = default)
    {
        ResidentMessage message;
        Unit unit;
        List<OpenOrder> open;
        IReadOnlySet<string> names;
        await using (var db = store.Read())
        {
            message = await db.Messages.AsNoTracking().SingleOrDefaultAsync(m => m.Id == messageId, ct).ConfigureAwait(false) ?? throw new NobetciException("Mesaj bulunamadı.");
            if (message.WorkOrderId is { } done) return done;
            unit = await db.Units.AsNoTracking().SingleAsync(u => u.Id == message.UnitId, ct).ConfigureAwait(false);
            open = await OpenAsync(db, message.SiteId, ct).ConfigureAwait(false);
            names = await Pii.NamesAsync(db, message.SiteId, ct).ConfigureAwait(false);
        }
        var outcome = await DecideAsync(message.Text, unit, open, store.Time.GetUtcNow(), names, ct).ConfigureAwait(false);
        return await orders.ApplyAsync(messageId, outcome.Decision, ct).ConfigureAwait(false);
    }

    public async Task<TriageOutcome> DecideAsync(string text, Unit unit, IReadOnlyList<OpenOrder> open, DateTimeOffset nowUtc, IReadOnlySet<string>? names = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(unit);
        var place = Places.Find(text);
        var where = OrderService.Where(place, unit);
        var category = CategoryRules.Guess(text);
        var priority = CategoryRules.GuessPriority(text, category);
        var decidedBy = "rule";
        var title = $"{Labels.Of(category)}: {OrderService.Plain(text, 70)}";
        string? problem = null;

        if (chat is not null)
        {
            var (answer, why) = await AskAsync(names is null ? Pii.Redact(text) : Pii.Redact(text, names), ct).ConfigureAwait(false);
            problem = why;
            if (answer is not null && Enum.TryParse<Category>(answer.Category, ignoreCase: true, out var c) && Enum.IsDefined(c))
            {
                category = c;
                decidedBy = "model";
                var mine = CategoryRules.GuessPriority(text, c);
                priority = mine > priority ? mine : priority;
                if (Enum.TryParse<Priority>(answer.Priority, ignoreCase: true, out var p) && Enum.IsDefined(p) && p > priority) priority = p;
                if (IsUsableTitle(answer.Title, text)) title = OrderService.Plain(answer.Title, 100);
                else title = $"{Labels.Of(category)}: {OrderService.Plain(text, 70)}";
            }
        }

        var twin = Duplicates.Find(text, category, unit.Block.Length > 0 ? unit.Block : null, nowUtc, open);
        return new TriageOutcome(new TriageDecision(category, priority, title, where, decidedBy, twin is { Certain: true } ? twin.OrderId : null), decidedBy == "model", problem);
    }

    /// <summary>A title is shown to managers and vendors: it must be about the message and hold no address, number or instruction.</summary>
    internal static bool IsUsableTitle(string? title, string message)
    {
        var t = OrderService.Plain(title, 200);
        if (t.Length is < 5 or > 110) return false;
        if (Untrusted.DetectInjectionSignals(t).Count > 0 || ProposalService.HasLink(t) || Pii.Redact(t) != t || t.Contains('[', StringComparison.Ordinal)) return false;
        var words = WordRx().Matches(TrFold.Fold(message)).Select(m => m.Value[..4]).ToHashSet(StringComparer.Ordinal);
        return WordRx().Matches(TrFold.Fold(t)).Any(m => words.Contains(m.Value[..4]));
    }

    private async Task<(Answer? Answer, string? Problem)> AskAsync(string redacted, CancellationToken ct)
    {
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, $$"""
                Bir apartman yönetimine gelen sakin mesajını iş emrine çeviriyorsun. {{Untrusted.SystemRule}}
                Yalnız şu JSON'u döndür: {"category": "...", "priority": "...", "title": "..."}
                category, işi kimin yapacağını söyler. Biri: Elevator (asansör); Water (su, tesisat, gider, sızıntı ve su lekesi); Electric (elektrik, aydınlatma, zil, diyafon);
                Heating (kalorifer, petek, kombi, sıcak su, doğal gaz; petek ya da kombi su damlatsa da); Cleaning (temizlik, çöp, böcek, koku, hayvan pisliği);
                Security (güvenlik görevlisi, kamera, kapı kilidi, kart, bariyer, yangın tüpü ve duman dedektörü); Parking (otopark, araç); Garden (bahçe, havuz, oyun parkı, mangal alanı);
                Noise (gürültü ve komşunun davranışı: alarm sesi, sigara, izmarit, evcil hayvan); Dues (aidat, ek ödeme, borç, makbuz, fatura, gelir gider tablosu);
                Management (toplantı, karar, belge, sigorta, öneri; duvar, korkuluk, cam ve çatı gibi yapı işleri; başka hiçbirine uymayan).
                priority: Emergency (can ya da mal güvenliği şu an tehlikede), High (temel hizmet durmuş ya da zarar büyüyor), Normal, Low (bilgi, öneri).
                title: işi yapacak kişiye 3-10 kelimelik Türkçe başlık. Mesajda olmayan bilgi ekleme; kişi adı, telefon, bağlantı yazma.
                """),
            new(ChatRole.User, Untrusted.Wrap("sakin mesajı", redacted)),
        };
        string reply;
        try
        {
            // The answer is forty tokens long; the rest is for models that think first and would otherwise return nothing.
            reply = (await chat!.GetResponseAsync(messages, new ChatOptions { Temperature = 0f, MaxOutputTokens = 2000 }, ct).ConfigureAwait(false)).Text;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return (null, ex.GetType().Name);
        }
        var start = reply.IndexOf('{', StringComparison.Ordinal);
        var end = reply.LastIndexOf('}');
        if (start < 0 || end <= start) return (null, "JSON yok");
        try
        {
            return (JsonSerializer.Deserialize<Answer>(reply[start..(end + 1)], Json), null);
        }
        catch (JsonException)
        {
            return (null, "JSON bozuk");
        }
    }

    public static async Task<List<OpenOrder>> OpenAsync(NobetciDb db, int siteId, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var active = await db.Orders.AsNoTracking().Include(o => o.Messages).Where(o => o.SiteId == siteId && (o.State == OrderState.Open || o.State == OrderState.Assigned || o.State == OrderState.InProgress))
            .ToListAsync(ct).ConfigureAwait(false);
        return active.ConvertAll(o => new OpenOrder(o.Id, o.Category, [.. o.Messages.OrderBy(m => m.Id).Take(5).Select(m => m.Text)], Places.Find(o.Location).Block, o.CreatedAtUtc));
    }

    [GeneratedRegex(@"\p{L}{4,}", RegexOptions.CultureInvariant)]
    private static partial Regex WordRx();
}
