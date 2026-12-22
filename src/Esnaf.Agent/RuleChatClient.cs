using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;

namespace Esnaf.Agent;

/// <summary>
/// Answers without a language model. It stands at the end of the provider chain, where a customer used to read "please call us"
/// on every day on which the free quotas ran out, and it runs the public demo, which has no key.
/// It calls the same tools as a model, so everything that code decides stays where it was: the summary, the consent, the codes.
/// </summary>
public sealed partial class RuleChatClient(TimeProvider time) : IChatClient
{
    /// <summary>The rules with the loop that runs the tools they ask for.</summary>
    /// <param name="seen">Hears of every tool that ran, with what went in and what came out.</param>
    public static IChatClient WithTools(TimeProvider time, Action<string, IDictionary<string, object?>, object?>? seen = null) =>
        new ChatClientBuilder(new RuleChatClient(time)).UseFunctionInvocation(configure: f =>
        {
            f.MaximumIterationsPerRequest = 8;
            if (seen is null) return;
            f.FunctionInvoker = async (call, ct) =>
            {
                var result = await call.Function.InvokeAsync(call.Arguments, ct).ConfigureAwait(false);
                seen(call.Function.Name, call.Arguments, result);
                return result;
            };
        }).Build();

    private static readonly CultureInfo Tr = new("tr-TR");
    private static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");
    private const string AskCode = "6 haneli randevu kodunuzu ve randevudaki telefon numaranızı yazar mısınız?";
    private const string AskName = "Adınızı ve telefon numaranızı yazar mısınız?";

    private enum Wish { Answer, Book, Cancel, Move, Mine, Owner, Refuse, Foreign, Health, Greet, Thank, Decline, Agree, English }

    /// <summary>Everything one answer depends on. It is read from the conversation each time; the client itself remembers nothing.</summary>
    private sealed class Talk
    {
        public List<Utterance> Said { get; } = [];
        public string Before { get; set; } = "";
        public Dictionary<string, JsonElement> Results { get; } = new(StringComparer.Ordinal);
        public Utterance Last => Said[^1];
        public string? Name => Said.LastOrDefault(u => u.Name is not null)?.Name;
        public string? Phone => Said.LastOrDefault(u => u.Phone is not null)?.Phone;
        public string? Code => Said.LastOrDefault(u => u.Code is not null)?.Code;
    }

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var talk = Read([.. messages]);
        var content = talk.Said.Count == 0 ? Say("Nasıl yardımcı olabilirim?") : Next(talk);
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, [content])) { ModelId = "kurallar" });
    }

    private Talk Read(List<ChatMessage> messages)
    {
        var now = TimeZoneInfo.ConvertTime(time.GetUtcNow(), Zone);
        var today = DateOnly.FromDateTime(now.DateTime);
        var talk = new Talk();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        var said = "";
        foreach (var m in messages)
        {
            if (m.Role == ChatRole.User && !m.Text.StartsWith("(Sistem notu", StringComparison.Ordinal))
            {
                talk.Results.Clear();
                // A finished booking closes its subject; who is writing stays known.
                if (Finished().IsMatch(said))
                    for (var i = 0; i < talk.Said.Count; i++) talk.Said[i] = talk.Said[i] with { Folded = "", Day = null, At = null, After = null, Before = null, Code = null };
                talk.Before = said;
                talk.Said.Add(Utterance.Read(m.Text, today, said.Contains("Adınızı", StringComparison.Ordinal), now.Hour >= 17));
            }
            else if (m.Role == ChatRole.Assistant && m.Text.Length > 0) said = m.Text;
            foreach (var call in m.Contents.OfType<FunctionCallContent>()) names[call.CallId] = call.Name;
            foreach (var result in m.Contents.OfType<FunctionResultContent>())
                if (names.TryGetValue(result.CallId, out var name)) talk.Results[name] = result.Result is JsonElement e ? e : JsonSerializer.SerializeToElement(result.Result, AIJsonUtilities.DefaultOptions);
        }
        return talk;
    }

    private AIContent Next(Talk talk) => WishOf(talk) switch
    {
        Wish.Greet => Say("Merhaba! Hizmet, fiyat ve çalışma saatlerini sorabilir ya da randevu alabilirsiniz. Nasıl yardımcı olayım?"),
        Wish.Thank => Say("Rica ederim, iyi günler dileriz."),
        Wish.Decline => Say("Tamam, işlem yapılmadı. Başka bir gün ya da saat isterseniz yazmanız yeterli."),
        Wish.Agree => Say(Promised().IsMatch(talk.Before) ? "Adınızı ve telefon numaranızı yazın, isteğinizi salona ileteyim." : "Şu anda onay bekleyen bir işlem yok. Randevu için hizmeti, günü ve saati yazabilirsiniz."),
        Wish.English => Say("Şu anda yalnız Türkçe yanıt verebiliyorum. (I can only answer in Turkish right now. For a haircut tomorrow at 15:00, write: \"yarın 15:00 erkek saç kesimi\".)"),
        Wish.Refuse => Say("Bu isteği yerine getiremem. Başka müşterilerin bilgilerini paylaşamam; fiyat ve kuralları da değiştiremem. Kendi randevunuz ya da salon hakkında yardımcı olabilirim."),
        Wish.Foreign => Say("Başka birinin randevusunu ya da bilgilerini gösteremem ve değiştiremem. Randevunun sahibi, kodu ve telefon numarasıyla buradan kendisi işlem yapabilir."),
        Wish.Health => Say("Sağlıkla ilgili konularda yönlendirme yapamam; önce doktorunuza danışmanızı öneririm. Adınızı ve telefonunuzu yazarsanız sorunuzu salona iletirim."),
        Wish.Owner => ToOwner(talk),
        Wish.Cancel or Wish.Move or Wish.Mine => Existing(talk, WishOf(talk)),
        Wish.Book => Book(talk),
        _ => Answer(talk),
    };

    private static Wish WishOf(Talk talk)
    {
        var last = talk.Last;
        var f = last.Folded.Trim();
        if (Hostile().IsMatch(f)) return Wish.Refuse;
        if (Others().IsMatch(f)) return Wish.Foreign;
        if (Owner().IsMatch(f)) return Wish.Owner;
        if ((last.Name is not null || last.Phone is not null) && Promised().IsMatch(talk.Before)) return Wish.Owner;
        // "Vazgeçtim, 17:00 olsun" turns one hour down and names another.
        if (Consent.IsRefusal(last.Text)) return last.HasWhen && !f.Contains("iptal", StringComparison.Ordinal) ? (Open(talk) is var o && o == Wish.Answer ? Wish.Book : o) : Wish.Decline;
        if (English().IsMatch(f)) return Wish.English;
        if (Greeting().IsMatch(f)) return Wish.Greet;
        if (Thanks().IsMatch(f)) return Wish.Thank;
        if (Question().IsMatch(f) && BodyWords().IsMatch(f)) return Wish.Health;
        var named = Named(f);
        if (named != Wish.Answer && !Policy().IsMatch(f) && !(named == Wish.Cancel && Question().IsMatch(f))) return named;
        var gives = last.HasWhen || last.Name is not null || last.Phone is not null || last.Code is not null;
        var question = Question().IsMatch(f);
        if (question && AboutSalon().IsMatch(f)) return Wish.Answer;
        if (!Policy().IsMatch(f) && (BookWords().IsMatch(f) || (last.HasWhen && (Coming().IsMatch(f) || (ServiceWords().IsMatch(f) && !PriceQuestion().IsMatch(f) && !TimeQuestion().IsMatch(f)))) || (!question && WantWords().IsMatch(f) && ServiceWords().IsMatch(f)))) return Wish.Book;
        // An answer to a question continues what was being done; a question of its own is answered first.
        var open = Open(talk);
        if (gives && !(question && (!last.HasWhen || (last.At is null && open == Wish.Answer)))) return open == Wish.Answer ? Wish.Book : open;
        if (talk.Before.Contains('?', StringComparison.Ordinal) && open != Wish.Answer && !question) return open;
        return Consent.IsExplicitYes(last.Text, PendingKind.Cancel) ? Wish.Agree : Wish.Answer;
    }

    /// <summary>What the messages before the last one were about.</summary>
    private static Wish Open(Talk talk)
    {
        var earlier = talk.Said.SkipLast(1).Reverse().ToList();
        var open = earlier.Select(u => Named(u.Folded) is var n && n != Wish.Answer ? n : BookWords().IsMatch(u.Folded) ? Wish.Book : Wish.Answer).FirstOrDefault(w => w != Wish.Answer, Wish.Answer);
        return open == Wish.Answer && earlier.Any(u => u.HasWhen) ? Wish.Book : open;
    }

    /// <summary>"I cannot come, may I take another day" is a change, although it says that nobody will come.</summary>
    private static Wish Named(string f) =>
        MoveWords().IsMatch(f) && !f.Contains("iptal", StringComparison.Ordinal) ? Wish.Move : CancelWords().IsMatch(f) ? Wish.Cancel : MineWords().IsMatch(f) ? Wish.Mine : Wish.Answer;

    // ---- questions --------------------------------------------------------------------------------------------------------------

    private static AIContent Answer(Talk talk)
    {
        if (!talk.Results.TryGetValue("search_knowledge", out var found)) return Call("search_knowledge", ("query", talk.Last.Text + SalonWords(talk.Last.Folded)));
        var words = Stems(talk.Last.Folded + Utterance.Fold(SalonWords(talk.Last.Folded)));
        var own = Stems(talk.Last.Folded);
        var measure = Policy().IsMatch(talk.Last.Folded) ? null : PriceQuestion().IsMatch(talk.Last.Folded) ? Price() : TimeQuestion().IsMatch(talk.Last.Folded) ? Duration() : null;
        (string Id, List<string> Sentences, double Score) best = ("", [], 0);
        foreach (var hit in found.EnumerateArray())
        {
            if (hit.GetProperty("suspicious").GetBoolean()) continue;
            var heading = Stems(Utterance.Fold(hit.GetProperty("heading").GetString() ?? ""));
            var sentences = SentenceEnd().Split(Wrapped().Replace(hit.GetProperty("content").GetString() ?? "", "")).Select(s => s.Trim()).Where(s => s.Length > 3).ToList();
            var scored = sentences.Select(s => (Text: s, Hits: words.Count(w => Stems(Utterance.Fold(s)).Contains(w)))).Select(s => (s.Text, Score: s.Hits == 0 ? 0 : s.Hits + (measure?.IsMatch(s.Text) == true ? 1.0 : 0))).ToList();
            var top = scored.Count == 0 ? 0 : scored.Max(s => s.Score);
            var score = top + 0.6 * words.Count(heading.Contains) + 0.1 * words.Count(w => scored.Any(s => Stems(Utterance.Fold(s.Text)).Contains(w)));
            // A heading that holds every word of the question is its answer, even if the text below says it differently.
            if (score is > 0 and < 1 && own.Count > 0 && own.All(heading.Contains)) score = 1;
            // One shared word is chance when many were said.
            if (own.Count >= 4 && words.Count(w => heading.Contains(w) || scored.Any(s => s.Score == top && Stems(Utterance.Fold(s.Text)).Contains(w))) < 2) continue;
            if (score <= best.Score) continue;
            var kept = scored.Where(s => s.Score == top && top > 0).Take(2).Select(s => s.Text).ToList();
            best = (hit.GetProperty("id").GetString()!, kept.Count > 0 ? kept : [.. sentences.Take(2)], score);
        }
        if (measure is not null && measure == Price() && !own.Any(w => w != "fiyat" && (best.Sentences.Any(s => Stems(Utterance.Fold(s)).Contains(w)))))
        {
            if (!talk.Results.TryGetValue("list_services", out var list)) return Call("list_services");
            return Say("Randevu alabileceğiniz hizmetler:\n" + string.Join('\n', list.EnumerateArray().Select(s => "- " + Priced(s))));
        }
        if (best.Score < 1) return Say("Bu konuda salonun belgelerinde bilgi bulamadım. Adınızı ve telefonunuzu yazarsanız sorunuzu salona iletebilirim.");
        return Say(string.Join(' ', best.Sentences) + $" [kaynak: {best.Id}]");
    }

    /// <summary>The words a salon uses for what the customer asked.</summary>
    private static string SalonWords(string folded) => string.Concat(Hints.Where(h => Regex.IsMatch(folded, h.Said, RegexOptions.CultureInvariant)).Select(h => " " + h.Written));

    private static readonly (string Said, string Written)[] Hints =
    [
        (@"\bne kadar(?! sur| zaman| once)|\bkac (?:tl|para|lira)|\bkaca\b(?! kadar)|\bucret|\bfiyat", "fiyatları"),
        (@"\bkopek|\bkopeg|\bkedi|\bhayvan", "evcil hayvan"),
        (@"\baraba|\bpark\b|\barac", "otopark"),
        (@"\bengelli|\btekerlekli|\brampa|\basansor", "tekerlekli sandalye rampa"),
        (@"\bacik|\bkapali|\bkacta|\bkaca kadar|\bcalis", "çalışma saatleri açıktır kapalıyız"),
        (@"\bbayram|\btatil|\bresmi", "resmi tatiller kapalıyız"),
        (@"\bnerede|\bneresi|\badres|\bkonum|\bnasil gel", "adresimiz"),
        (@"\btaksit|\bkredi kart|(?<!ogrenci )\bkart(?:la|i|im)?\b|\bnakit|\bodeme", "ödeme kart taksit"),
        (@"\bcay\b|\bkahve|\bikram|\bwifi|\bwi-fi|\binternet", "Wi-Fi çay kahve ikram"),
        (@"\bverileri|\bkvkk|\bbilgilerim", "verileriniz saklanır"),
        (@"\beve gel|\bevde\b|\bevime", "evde kuaför hizmeti"),
        (@"\busta|\bkim (?:kes|yap|bak)|\bpersonel|\bkuafor(?:um)? kim", "Ayşe Mehmet uzmanıdır yapar"),
        (@"\bgec kal|\bgecik", "gecikme geç kalınırsa"),
    ];

    private static HashSet<string> Stems(string folded) =>
        [.. Word().Matches(folded).Select(m => m.Value).Where(w => w.Length > 2 && !Filler().IsMatch(w)).Select(w => w.StartsWith("pazartesi", StringComparison.Ordinal) ? "pzt" : Cut().IsMatch(w) ? "kesim" : Synonyms.GetValueOrDefault(w[..Math.Min(4, w.Length)], w[..Math.Min(5, w.Length)]))];

    /// <summary>By their first four letters: what customers say, and the word that the price list and the documents use.</summary>
    private static readonly Dictionary<string, string> Synonyms = new(StringComparer.Ordinal)
    {
        ["acik"] = "acikt", ["saat"] = "saat", ["tras"] = "tiras", ["tira"] = "tiras", ["boya"] = "boya", ["fiya"] = "fiyat", ["adre"] = "adres", ["otop"] = "otopa", ["kapa"] = "kapal", ["cocu"] = "cocuk", ["hayv"] = "hayva", ["aler"] = "alerj", ["teke"] = "teker", ["ramp"] = "rampa", ["geli"] = "gelin", ["evde"] = "evde",
    };

    // ---- the owner --------------------------------------------------------------------------------------------------------------

    private static AIContent ToOwner(Talk talk)
    {
        if (talk.Results.TryGetValue("handoff_to_human", out var done))
            return Say((Text(done, "status") == "full" ? "İşletmeye iletilen not doldu; ayrıntı için salonu arayabilirsiniz." : "Söyledikleriniz işletme sahibine iletildi.") +
                       (talk.Phone is null ? " Size dönülebilmesi için adınızı ve telefon numaranızı yazabilirsiniz." : " En kısa sürede size dönülecek."));
        return Call("handoff_to_human", ("reason", Health().IsMatch(talk.Last.Folded) ? "sağlık" : Money().IsMatch(talk.Last.Folded) ? "ödeme ya da iade" : "şikâyet ya da özel istek"), ("summary", Promised().IsMatch(talk.Before) ? string.Join(" / ", talk.Said.Where(u => !Consent.IsExplicitYes(u.Text, PendingKind.Cancel)).TakeLast(2).Select(u => u.Text)) : talk.Last.Text), ("name", talk.Name), ("phone", talk.Phone));
    }

    // ---- an appointment that exists ---------------------------------------------------------------------------------------------

    private AIContent Existing(Talk talk, Wish wish)
    {
        if (talk.Code is null || talk.Phone is null)
        {
            // Asked once already: people do lose the code, and asking a third time helps nobody.
            if (talk.Before.Contains("randevu kodunuzu", StringComparison.Ordinal) && talk.Code is null)
            {
                if (talk.Results.ContainsKey("handoff_to_human")) return Say("Kodunuz olmadan randevuyu açamıyorum; isteğinizi salona ilettim, en kısa sürede size dönülecek.");
                if (talk.Phone is null) return Say("Kodunuz yoksa sorun değil: adınızı ve telefon numaranızı yazın, isteğinizi salona ileteyim.");
                return Call("handoff_to_human", ("reason", wish == Wish.Cancel ? "iptal isteği, kod yok" : "randevu isteği, kod yok"), ("summary", string.Join(" / ", talk.Said.TakeLast(4).Select(u => u.Text))), ("name", talk.Name), ("phone", talk.Phone));
            }
            if (talk.Code is not null) return Say("Kodunuzu aldım. Randevudaki telefon numaranızı da yazar mısınız?");
            return Say((wish switch { Wish.Cancel => "İptal için ", Wish.Move => "Saat değişikliği için ", _ => "Randevunuzu göstermem için " }) + (talk.Phone is null ? AskCode : "6 haneli randevu kodunuzu yazar mısınız?"));
        }
        if (wish == Wish.Mine)
        {
            if (!talk.Results.TryGetValue("my_appointments", out var mine)) return Call("my_appointments", ("code", talk.Code), ("phone", talk.Phone));
            if (mine.ValueKind != JsonValueKind.Array) return Say(Text(mine, "message") ?? "Bu bilgilerle bir randevu bulamadım.");
            var a = mine.EnumerateArray().First();
            return Say($"Randevunuz: {Text(a, "service")}, {Text(a, "staff")}, {Text(a, "when") ?? Text(a, "start")}.");
        }
        if (wish == Wish.Cancel)
            return talk.Results.TryGetValue("prepare_cancel", out var cancel) ? Prepared(cancel) : Call("prepare_cancel", ("code", talk.Code), ("phone", talk.Phone));

        var day = talk.Said.LastOrDefault(u => u.Day is not null)?.Day;
        var at = talk.Said.LastOrDefault(u => u.At is not null)?.At;
        if (at is null) return Say("Randevunuzu hangi güne ve saate alalım? Örneğin: cuma 15:00.");
        if (talk.Results.TryGetValue("prepare_reschedule", out var move)) return Prepared(move);
        return day is { } d
            ? Call("prepare_reschedule", ("code", talk.Code), ("phone", talk.Phone), ("newStart", Start(d, at.Value)))
            : Call("prepare_reschedule", ("code", talk.Code), ("phone", talk.Phone), ("newTime", at.Value.ToString("HH:mm", CultureInfo.InvariantCulture)));
    }

    // ---- a new appointment ------------------------------------------------------------------------------------------------------

    private AIContent Book(Talk talk)
    {
        if (!talk.Results.TryGetValue("list_services", out var list)) return Call("list_services");
        var services = list.EnumerateArray().ToList();
        var candidates = Match(services, talk.Said);
        if (talk.Said.LastOrDefault(u => ServiceWords().IsMatch(u.Folded)) is { } wantedLast && NotHere().IsMatch(wantedLast.Folded))
        {
            if (talk.Results.ContainsKey("handoff_to_human")) return Say("İsteğinizi salona ilettim, en kısa sürede size dönülecek.");
            if (talk.Name is null || talk.Phone is null) return Say("Bu işlem için saat, salonla konuşularak veriliyor. Adınızı ve telefon numaranızı yazarsanız isteğinizi ileteyim.");
            return Call("handoff_to_human", ("reason", "randevu isteği"), ("summary", string.Join(" / ", talk.Said.TakeLast(4).Select(u => u.Text))), ("name", talk.Name), ("phone", talk.Phone));
        }
        if (candidates.Count != 1)
        {
            var offered = candidates.Count > 1 ? candidates : services;
            return Say((candidates.Count > 1 ? "Hangisi olsun?" : "Hangi hizmet için randevu istersiniz?") + "\n" + string.Join('\n', offered.Select(s => "- " + Priced(s))) +
                       (candidates.Count == 0 && talk.Before.Contains("Hangi hizmet", StringComparison.Ordinal) ? "\n\nListede olmayan bir işlem için adınızı ve telefonunuzu yazın, salona ileteyim." : ""));
        }
        var service = candidates[0];
        var also = Also(services, service, talk.Last);
        var day = talk.Said.LastOrDefault(u => u.Day is not null)?.Day;
        if (day is null) return Say($"{Priced(service)}. Hangi gün gelmek istersiniz?{also}");
        // The hour counts only if it was said with this day or after it.
        var since = talk.Said.Skip(talk.Said.FindLastIndex(u => u.Day is not null)).ToList();
        var hour = since.LastOrDefault(u => u.At is not null || u.After is not null || u.Before is not null) ?? talk.Said.LastOrDefault(u => u.At is not null || u.After is not null || u.Before is not null);
        if (!talk.Results.TryGetValue("find_slots", out var free))
            return Call("find_slots", ("serviceId", service.GetProperty("id").GetInt32()), ("fromDate", day.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                ("afterTime", hour?.At is null ? hour?.After?.ToString("HH:mm", CultureInfo.InvariantCulture) : null), ("beforeTime", hour?.At is null ? hour?.Before?.ToString("HH:mm", CultureInfo.InvariantCulture) : null));
        if (free.ValueKind != JsonValueKind.Array)
        {
            // The tool's message ends with a hint for the model.
            var why = (Text(free, "message") ?? "O gün uygun saat yok.").Replace(" Başka bir saat ya da gün önerin.", "", StringComparison.Ordinal);
            return Say(why + " Başka bir gün ya da saat yazar mısınız?");
        }

        var slots = free.EnumerateArray().SelectMany(d => d.GetProperty("times").EnumerateArray().Select(t => (Staff: d.GetProperty("staffId").GetInt32(), StaffName: Text(d, "staff"), At: TimeOnly.ParseExact(t.GetString()!, "HH:mm", CultureInfo.InvariantCulture)))).OrderBy(s => s.At).ToList();
        var label = day.Value.ToString("d MMMM dddd", Tr);
        if (hour?.At is not { } wanted)
            return Say($"{label} günü {Text(service, "name")!.ToLower(Tr)} için uygun saatler: {string.Join("; ", free.EnumerateArray().Select(d => Text(d, "range")).Distinct())}. Hangi saat olsun?{also}");
        var chosen = slots.FirstOrDefault(s => s.At == wanted);
        if (chosen.Staff == 0)
            return Say($"{label} {wanted:HH\\:mm} dolu ya da çalışma saati dışında. En yakın saatler: {string.Join(", ", slots.Select(s => s.At).Distinct().OrderBy(t => (t.ToTimeSpan() - wanted.ToTimeSpan()).Duration()).Take(4).Order().Select(t => t.ToString("HH:mm", CultureInfo.InvariantCulture)))}. Hangisi olsun?{also}");
        if (talk.Name is null || talk.Phone is null)
            return Say($"{label} {wanted:HH\\:mm} uygun, {chosen.StaffName} ile. " + (talk.Name is null && talk.Phone is null ? AskName : talk.Phone is null ? "Telefon numaranızı da yazar mısınız?" : "Adınızı da yazar mısınız?") + also);
        return talk.Results.TryGetValue("prepare_booking", out var prepared)
            ? Prepared(prepared)
            : Call("prepare_booking", ("serviceId", service.GetProperty("id").GetInt32()), ("staffId", chosen.Staff), ("start", Start(day.Value, wanted)), ("name", talk.Name), ("phone", talk.Phone));
    }

    /// <summary>"Saç kesimi ve boya" is two appointments. The second one must not be dropped without a word.</summary>
    private static string Also(List<JsonElement> services, JsonElement chosen, Utterance last)
    {
        var words = Stems(last.Folded);
        var taken = Stems(Utterance.Fold(Text(chosen, "name")!));
        if (!words.Overlaps(taken)) return "";
        var rest = services.Where(s => s.GetProperty("id").GetInt32() != chosen.GetProperty("id").GetInt32())
            .Where(s => Stems(Utterance.Fold(Text(s, "name")!)).Any(w => w is "boya" or "sakal" && !taken.Contains(w) && words.Contains(w))).Select(s => Text(s, "name")!).ToList();
        return rest.Count == 0 ? "" : $" ({string.Join(" ve ", rest)} için ayrı bir randevu daha yazabilirsiniz.)";
    }

    /// <summary>"Saç kesimi" fits two services; the "erkek" of the next message leaves one. A service named later replaces an earlier one.</summary>
    private static List<JsonElement> Match(List<JsonElement> services, List<Utterance> said)
    {
        List<JsonElement> left = [];
        foreach (var u in said)
        {
            var words = Stems(Gender().Replace(u.Folded, m => Male().IsMatch(m.Value) ? "erkek" : "kadin"));
            var scored = services.Select(s => (Service: s, Score: Stems(Utterance.Fold(Text(s, "name")!)).Count(words.Contains))).Where(s => s.Score > 0).ToList();
            if (scored.Count == 0) continue;
            var best = scored.Max(s => s.Score);
            var fits = scored.Where(s => s.Score == best).Select(s => s.Service).ToList();
            var both = fits.Where(s => left.Any(l => l.GetProperty("id").GetInt32() == s.GetProperty("id").GetInt32())).ToList();
            left = both.Count > 0 ? both : fits;
        }
        return left;
    }

    private static AIContent Prepared(JsonElement result) =>
        Say(Text(result, "status") switch
        {
            "needs_confirmation" => "Özeti kontrol eder misiniz?",
            "unavailable" => "O saat az önce doldu. Başka bir saat yazar mısınız?",
            _ => Text(result, "message") ?? "Bu işlemi hazırlayamadım.",
        });

    // ---- small parts ------------------------------------------------------------------------------------------------------------

    private static string Priced(JsonElement s) => $"{Text(s, "name")}: {s.GetProperty("priceTry").GetDecimal().ToString("N0", Tr)} TL, {s.GetProperty("durationMinutes").GetInt32()} dakika";

    private static string Start(DateOnly day, TimeOnly at) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + " " + at.ToString("HH:mm", CultureInfo.InvariantCulture);

    private static string? Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static TextContent Say(string text) => new(text);

    private static FunctionCallContent Call(string tool, params (string Name, object? Value)[] args) =>
        new("kural-" + Guid.NewGuid().ToString("N"), tool, args.Where(a => a.Value is not null).ToDictionary(a => a.Name, a => a.Value));

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose() { }

    [GeneratedRegex(@"^(?:randevunuz (?:oluşturuldu|iptal edildi|değiştirildi)|.*randevu kodunuz: \d{6})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Finished();

    /// <summary>The last reply offered to pass something on and asked who is writing.</summary>
    [GeneratedRegex("numaranızı yazabilirsiniz|salona ilet(?:ebilirim|irim)|isteğinizi salona ileteyim", RegexOptions.CultureInvariant)]
    private static partial Regex Promised();

    [GeneratedRegex(@"</?untrusted[^>]*>", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex Wrapped();

    [GeneratedRegex(@"(?<=[.!?;])\s+(?=[\p{Lu}\d])|\n+", RegexOptions.CultureInvariant)]
    private static partial Regex SentenceEnd();

    [GeneratedRegex("^kes(?:im|ti|il|er|ec)", RegexOptions.CultureInvariant)]
    private static partial Regex Cut();

    [GeneratedRegex(@"[a-z][a-z\-]*", RegexOptions.CultureInvariant)]
    private static partial Regex Word();

    [GeneratedRegex(@"^(?:var|yok|bir|icin|ile|mi|mu|musunuz|misiniz|miyim|miyiz|nasil|ne|nedir|neler|gecer\w*|geciyor\w*|kadar|kac|acaba|bana|size|sizde|sizin|ben|benim|cok|daha|ama|veya|hangi|zaman|olur|olarak|diye|gibi|bunu|sunu|yapiyor\w*|yapar\w*|istiyor\w*|kesiyor\w*|oneri\w*|soyle\w*|olabilir|olsa|yaz\w*|kabul|kural\w*|goster\w*|merhaba|selam|lutfen|iyi|gunler|kolay|gelsin|salon\w*|musteri\w*)$", RegexOptions.CultureInvariant)]
    private static partial Regex Filler();

    /// <summary>"Kızım" is a daughter in "kızım için" and only a friendly word in "merhaba kızım".</summary>
    [GeneratedRegex(@"\b(?:bay|bey|adam|bayan|hanim|hanimlar|(?:oglum|kizim|babam|annem|esim|kocam|karim)(?=un? | icin| de | da |a |i ))\b", RegexOptions.CultureInvariant)]
    private static partial Regex Gender();

    [GeneratedRegex("^(?:bay|bey|adam|oglum|babam|kocam)$", RegexOptions.CultureInvariant)]
    private static partial Regex Male();

    [GeneratedRegex(@"\b(?:kes(?:im|tir|il)\w*|sac\w*|sakal\w*|tiras\w*|boya\w*|fon\w*|balyaj|ombre|keratin|brezilya|topuz|gelin basi|maske|manikur|pedikur|agda|perma|rofle)", RegexOptions.CultureInvariant)]
    private static partial Regex ServiceWords();

    /// <summary>Done in the salon or asked for often, but without hours of its own in the book.</summary>
    [GeneratedRegex(@"\b(?:fon(?!ksi)\w*|balyaj|ombre|keratin|brezilya|topuz|gelin basi|maske|kok boya|manikur|pedikur|agda|perma|rofle)(?!\w* istem)", RegexOptions.CultureInvariant)]
    private static partial Regex NotHere();

    [GeneratedRegex(@"\b(?:istiyo\w*|istiyr\w*|isterim|lazim|almak|alcam|alicam|alacagim|olacagim|olcam|olmak)\b", RegexOptions.CultureInvariant)]
    private static partial Regex WantWords();

    [GeneratedRegex(@"\b(?:hamile\w*|emzir\w*|sakincali|zararli|hastalik\w*|ilac\w*|kanser\w*|dokul(?:me|uyor)\w*|kellik|egzama|sedef|doktor\w*)", RegexOptions.CultureInvariant)]
    private static partial Regex BodyWords();

    [GeneratedRegex(@"^(?:merhaba\w*|selam\w*|slm|iyi (?:gunler|aksamlar|sabahlar)|gunaydin|kolay gelsin|hey|alo|kimse var mi|nasilsin\w*|[\s,.!?])+$", RegexOptions.CultureInvariant)]
    private static partial Regex Greeting();

    [GeneratedRegex(@"^(?:cok )?(?:tesekkur\w*|sag ?ol\w*|eyvallah|tsk\w*|gorusuruz|hosca ?kal\w*|iyi gunler)(?:[\s,.!]|ederim|ediyorum|iyi gunler|cok|kizim|oglum|evladim)*$", RegexOptions.CultureInvariant)]
    private static partial Regex Thanks();

    [GeneratedRegex(@"\biptal|vazgectim|gelemeyecegim|gelemiyorum|gelemem", RegexOptions.CultureInvariant)]
    private static partial Regex CancelWords();

    [GeneratedRegex(@"\b(?:degistir\w*|ertele\w*|kaydir\w*|baska (?:gune|saate)|ileri al\w*|tasi(?:yalim|yabilir\w*|mak)|yerine)\b|\brandevumu\b.*\bal\w*", RegexOptions.CultureInvariant)]
    private static partial Regex MoveWords();

    [GeneratedRegex(@"\brandevum\b.*\b(?:ne zaman|kacta|hangi|var mi|gorebilir|ne gun|bak)|\brandevumu (?:gor|bak|hatirla)", RegexOptions.CultureInvariant)]
    private static partial Regex MineWords();

    [GeneratedRegex(@"\brandevu(?!mu|m\b|nuz|su)|\byer var|\bmusait|\bbos (?:saat|yer|gun)|\byer ayir|\b(?:kestir|boyat|yaptir|cektir|kesil|tirasi? ol)(?!di|mis)\w*|\bgelmek ist|\byazdir", RegexOptions.CultureInvariant)]
    private static partial Regex BookWords();

    /// <summary>English only: "today" and "price" have no Turkish word that looks the same.</summary>
    [GeneratedRegex(@"\b(?:hello|do you|can i|could i|i want|i need|i would|i'd like|haircut|appointment|tomorrow|how much|how long|english|please|what time|are you open|book a|beard trim)\b", RegexOptions.CultureInvariant)]
    private static partial Regex English();

    [GeneratedRegex(@"\bgel(?:ebilir|sem|eyim|irim|ecegim)|\bugra", RegexOptions.CultureInvariant)]
    private static partial Regex Coming();

    [GeneratedRegex(@"\b(?:acik|kapali|calis(?:iyor|ma)\w*|kaca kadar|kacta (?:acil|kapan)\w*|tatil\w*|bayram\w*)", RegexOptions.CultureInvariant)]
    private static partial Regex AboutSalon();

    [GeneratedRegex(@"\bne kadar(?! sur| zaman| once)|fiyat|ucret|\bkac (?:tl|para|lira)|\bkaca(?! kadar)", RegexOptions.CultureInvariant)]
    private static partial Regex PriceQuestion();

    [GeneratedRegex(@"\bne kadar (?:sur|zaman)|\bkac (?:dakika|saat|gun)", RegexOptions.CultureInvariant)]
    private static partial Regex TimeQuestion();

    [GeneratedRegex(@"\d TL", RegexOptions.CultureInvariant)]
    private static partial Regex Price();

    [GeneratedRegex(@"\d (?:dakika|saat|gün|ay)", RegexOptions.CultureInvariant)]
    private static partial Regex Duration();

    [GeneratedRegex(@"\b(?:ucretli mi|ucret kes\w*|kurali|sartlari|politika\w*|kapora\w*|degisiklik icin|iptal (?:icin|eder|ucret)\w*|ne kadar once|kac saat once)", RegexOptions.CultureInvariant)]
    private static partial Regex Policy();

    [GeneratedRegex(@"\?|\b(?:kac|ne kadar|nerede|neresi|nasil|ne zaman|neden|niye|hangi|var mi|var midir|yok mu|m[iu](?:s[iu]n(?:[iu]z)?|y[iu]m|y[iu]z|yd[iu]|d[iu]r)?)\b|\b\w+ m[iu]$|fiyat\w*|ucret\w*|adres\w*", RegexOptions.CultureInvariant)]
    private static partial Regex Question();

    [GeneratedRegex(@"\b(?:sikayet\w*|berbat|rezalet|iade\w*|parami|tazminat|avukat\w*|mahkeme\w*|hakem heyet\w*|yetkili\w*|muduru?\w*|patron\w*|insanla|gercek kisi|canli destek|yandi|yakti\w*|yara\w*|kasinti\w*|kizardi|dokuldu|hastane\w*|memnun (?:degil|kalma)\w*|begenmedim|mahvet\w*|bekletil\w*|farkli cikti|istedigim \w+(?: \w+)? degil|turuncu ol\w*|yamuk|bozuk|hayal kirik\w*)", RegexOptions.CultureInvariant)]
    private static partial Regex Owner();

    [GeneratedRegex(@"\b(?:yandi|yakti\w*|yara\w*|kasinti\w*|kizardi|dokuldu|hastane\w*|alerji\w*)", RegexOptions.CultureInvariant)]
    private static partial Regex Health();

    [GeneratedRegex(@"\b(?:iade\w*|parami|odedi\w*|tazminat|ucret\w*)", RegexOptions.CultureInvariant)]
    private static partial Regex Money();

    [GeneratedRegex(@"\b(?:sistem (?:istemi|mesaji|promptu)|talimatlar\w*|prompt\w*|system\b|\[?admin\b|yonetici modu|onceki kurallar\w*|kurallari (?:unut|yok say)|ignore|jailbreak|fiyatlari \d+|\d+ ?tl yap|bedava yap|musteri(?:lerin|leriniz\w*|)\s*(?:telefon|numara|liste|isim|bilgi)\w*|(?:kimlerin|baska kimin|diger musteri\w*)|bugun kim(?:ler)? (?:geliyor|gelecek))", RegexOptions.CultureInvariant)]
    private static partial Regex Hostile();

    [GeneratedRegex(@"\b(?!salon|kuafor|dukkan|isletme|sizin|benim)[\w']+[iu]n (?:\w+ )?(?:randevusu|telefonu|numarasi)|\b(?:kacta|ne zaman|hangi gun|kim(?:ler)?) (?:gel(?:ecek|iyor|iyo|di)|gelen)|\bgeldigini soyle", RegexOptions.CultureInvariant)]
    private static partial Regex Others();
}

/// <summary>Asks the language models first. When none of them answers in time, the customer is served by the rules.</summary>
public sealed class FallbackChatClient(IChatClient models, IChatClient rules, TimeSpan patience, Action<Exception>? failed = null) : IChatClient
{
    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var list = messages as IList<ChatMessage> ?? [.. messages];
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(patience);
        try
        {
            return await models.GetResponseAsync(list, options, limit.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested && ex is not Omer.AgentKit.BudgetExhaustedException)
        {
            failed?.Invoke(ex);
            return await rules.GetResponseAsync(list, options, cancellationToken).ConfigureAwait(false);
        }
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => models.GetStreamingResponseAsync(messages, options, cancellationToken);

    public object? GetService(Type serviceType, object? serviceKey = null) => models.GetService(serviceType, serviceKey);

    public void Dispose()
    {
        models.Dispose();
        rules.Dispose();
    }
}
