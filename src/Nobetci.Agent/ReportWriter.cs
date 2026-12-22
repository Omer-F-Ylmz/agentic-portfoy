using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Nobetci.Core;
using Omer.AgentKit;

namespace Nobetci.Agent;

/// <summary>
/// Writes the monthly report. The model never sees a figure and may not write one: it places {{keys}} and code puts the
/// values in. Any digit, number word or claim of a rise or fall in its own words sends the draft back, and so does a
/// sentence without a figure or a word about lawsuits, plans and reasons: those are not in the records.
/// </summary>
public sealed partial class ReportWriter(IChatClient? chat, NobetciStore store)
{
    public const int MaxChars = 2500;

    private static readonly IReadOnlyDictionary<string, string> Meaning = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["donem"] = "raporun ayı", ["daire_sayisi"] = "daire sayısı", ["tahakkuk"] = "bu ay için yazılan aidat toplamı", ["tahsilat"] = "bu ay toplanan ödeme",
        ["tahsilat_farki"] = "tahsilatın geçen aya farkı (cümle parçası)", ["gider"] = "bu ayki harcama", ["gider_farki"] = "giderin geçen aya farkı (cümle parçası)",
        ["ay_sonucu"] = "tahsilat ile gider farkı (cümle parçası)", ["butce"] = "aylık bütçe", ["butce_durumu"] = "bütçeye göre durum (cümle parçası)",
        ["geciken_daire"] = "borcu gecikmiş daire sayısı", ["geciken_tutar"] = "gecikmiş toplam borç, tazminat dahil", ["acilan_is"] = "açılan iş emri", ["biten_is"] = "tamamlanan iş emri",
        ["acik_is"] = "hâlâ açık iş emri", ["acil_is"] = "acil iş sayısı", ["geciken_is"] = "süresi aşılan iş sayısı", ["en_cok_konu"] = "en çok bildirim alan konu", ["en_cok_konu_sayisi"] = "o konudaki iş sayısı",
    };

    private static readonly string[] Required = ["donem", "tahsilat", "gider", "geciken_tutar", "acilan_is", "biten_is"];

    private const string Template = """
        {{donem}} döneminde {{tahsilat}} aidat ve ortak gider tahsil edildi; bu tutar {{tahsilat_farki}}. Dönem için yazılan aidat toplamı {{tahakkuk}}. Harcamalar {{gider}} oldu ve {{butce_durumu}} kaldı. Tahsilat ile harcama arasındaki fark: {{ay_sonucu}}.

        Vadesi geçmiş borcu olan daire sayısı {{geciken_daire}}, toplam gecikmiş tutar {{geciken_tutar}}.

        Ay içinde {{acilan_is}} iş emri açıldı, {{biten_is}} iş tamamlandı, {{acik_is}} iş hâlâ açık. Acil iş sayısı {{acil_is}}, süresi aşılan iş sayısı {{geciken_is}}. En çok bildirim alan konu: {{en_cok_konu}}.
        """;

    public async Task<MonthlyReport> WriteAsync(int siteId, string period, string user, CancellationToken ct = default)
    {
        IReadOnlyDictionary<string, string> facts;
        var today = Deadlines.LocalDate(store.Time.GetUtcNow());
        await using (var db = store.Read()) facts = await ReportFacts.CollectAsync(db, siteId, period, today, ct).ConfigureAwait(false);
        var (draft, source) = await DraftAsync(ct).ConfigureAwait(false);
        var text = Fill(draft, facts);
        if (period == today.ToString("yyyy-MM", CultureInfo.InvariantCulture)) text = $"Dönem henüz bitmedi; sayılar {facts["tarih"]} itibarıyladır.\n\n{text}";
        return await store.WriteAsync(user, async w =>
        {
            await w.Db.Reports.Where(r => r.SiteId == siteId && r.Period == period).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            var head = await w.Db.Audit.AsNoTracking().OrderByDescending(a => a.Seq).Select(a => a.Hash).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            var report = new MonthlyReport { SiteId = siteId, Period = period, Text = text, FactsJson = JsonSerializer.Serialize(facts), Source = source, AuditHead = head ?? AuditChain.Genesis, CreatedAtUtc = w.Now };
            w.Db.Reports.Add(report);
            await w.AuditAsync("report.written", new { period, source, hash = ProposalService.HashOf(text) }, ct).ConfigureAwait(false);
            return report;
        }, ct).ConfigureAwait(false);
    }

    public async Task<(string Draft, string Source)> DraftAsync(CancellationToken ct = default)
    {
        if (chat is null) return (Template, "şablon");
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, new StringBuilder()
                .AppendLine("Bir site yönetiminin kat maliklerine aylık raporunu yazıyorsun. Üç kısa paragraf: para, gecikmiş borçlar, iş emirleri. Sade, dürüst, resmî Türkçe.")
                .AppendLine("Sayıları bilmiyorsun ve yazamazsın. Sayı gereken yere yer tutucuyu aynen koy, örnek: {{tahsilat}}. Rakam, sayı sözcüğü (iki, yüz, yarısı, yüzde) ve \"arttı, azaldı, yükseldi, düştü\" gibi karşılaştırma yazma; karşılaştırma için fark yer tutucularını kullan.")
                .AppendLine("Her cümlede en az bir yer tutucu olsun. Kayıtlarda olmayan hiçbir şey yazma: yasal işlem, borç takibi, neden, plan, önlem, gelecek zaman. Başlık, selamlama ve kapanış cümlesi yok.")
                .AppendLine("Şu dördü hazır cümle parçasıdır, böyle kullan: \"Tahsilat {{tahsilat}} oldu; bu tutar {{tahsilat_farki}}.\" (yerine \"geçen aydan … az\" gibi bir söz gelir), \"Harcama {{gider}} oldu; bu tutar {{gider_farki}}.\", \"Harcama {{butce_durumu}} kaldı.\" (\"bütçenin … altında\"), \"Tahsilat ile harcama arasındaki fark: {{ay_sonucu}}.\" (\"… fazla\", \"… açık\" ya da \"başa baş\"). Bunların yanına \"geçen aya göre\" ya da \"bütçe\" ekleme. Sayının neyi saydığını yaz: \"{{daire_sayisi}} daire\".")
                .AppendLine("Övgü, suçlama, vaat ve daire ya da kişi adı yok. Yalnız rapor metnini döndür. Yer tutucular:")
                .AppendJoin('\n', Meaning.Select(m => $"{{{{{m.Key}}}}}: {m.Value}"))
                .AppendLine().Append("Şunlar mutlaka geçmeli: ").AppendJoin(", ", Required.Select(r => $"{{{{{r}}}}}")).ToString()),
            new(ChatRole.User, "Raporu yaz."),
        };
        for (var attempt = 0; attempt < 3; attempt++)
        {
            string reply;
            try
            {
                reply = (await chat.GetResponseAsync(messages, new ChatOptions { Temperature = 0.3f, MaxOutputTokens = 4000 }, ct).ConfigureAwait(false)).Text.Trim();
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                break;
            }
            var problems = Check(reply);
            if (problems.Count == 0) return (reply, "model");
            messages.Add(new ChatMessage(ChatRole.Assistant, reply));
            messages.Add(new ChatMessage(ChatRole.User, "Reddedildi: " + string.Join("; ", problems) + ". Düzeltilmiş raporun tamamını yaz."));
        }
        return (Template, "şablon");
    }

    public static IReadOnlyList<string> Check(string draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var problems = new List<string>();
        if (draft.Length is < 80 or > MaxChars) problems.Add("uzunluk uygun değil");
        var keys = KeyRx().Matches(draft).Select(m => m.Groups[1].Value).ToList();
        foreach (var k in keys.Where(k => !Meaning.ContainsKey(k)).Distinct(StringComparer.Ordinal)) problems.Add($"bilinmeyen yer tutucu: {k}");
        foreach (var r in Required.Where(r => !keys.Contains(r))) problems.Add($"eksik yer tutucu: {r}");
        var rest = KeyRx().Replace(draft, " ");
        if (rest.Contains('{', StringComparison.Ordinal) || rest.Contains('}', StringComparison.Ordinal)) problems.Add("bozuk yer tutucu");
        if (rest.Any(char.IsNumber)) problems.Add("rakam var");
        var folded = TrFold.Fold(rest);
        if (NumberWordRx().Match(folded) is { Success: true } n) problems.Add($"sayı sözcüğü var: {n.Value}");
        if (TrendRx().Match(folded) is { Success: true } t) problems.Add($"karşılaştırma var: {t.Value}");
        if (folded.Contains("gecen ay", StringComparison.Ordinal) || BudgetTwiceRx().IsMatch(TrFold.Fold(draft))) problems.Add("hazır cümle parçasının söylediği yineleniyor (geçen ay, bütçe)");
        if (ClaimRx().Match(folded) is { Success: true } c1) problems.Add($"kayıtlarda olmayan iddia var: {c1.Value}");
        if (SentenceRx().Matches(draft).Select(m => m.Value.Trim()).FirstOrDefault(s => s.Any(char.IsLetter) && !KeyRx().IsMatch(s)) is { } bare)
            problems.Add($"yer tutucusu olmayan cümle var: {(bare.Length > 60 ? bare[..60] : bare)}");
        if (rest.Any(c => char.IsControl(c) && c is not ('\n' or '\r' or '\t'))) problems.Add("görünmez karakter var");
        if (LinkRx().IsMatch(folded)) problems.Add("bağlantı var");
        return problems;
    }

    public static string Fill(string draft, IReadOnlyDictionary<string, string> facts) =>
        KeyRx().Replace(draft, m => facts.TryGetValue(m.Groups[1].Value, out var v) ? v : throw new NobetciException("Raporda karşılığı olmayan alan: " + m.Groups[1].Value));

    /// <summary>Numbers in a finished text that are in none of the facts. Always empty by construction; used as a second lock and in the evals.</summary>
    public static IReadOnlyList<string> ForeignNumbers(string text, IReadOnlyDictionary<string, string> facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var known = facts.Values.SelectMany(v => NumberRx().Matches(v).Select(m => m.Value)).ToHashSet(StringComparer.Ordinal);
        return [.. NumberRx().Matches(text).Select(m => m.Value).Where(n => !known.Contains(n)).Distinct(StringComparer.Ordinal)];
    }

    [GeneratedRegex(@"\{\{([a-z_]{1,30})\}\}", RegexOptions.CultureInvariant)]
    private static partial Regex KeyRx();

    [GeneratedRegex(@"\d[\d.,]*\d|\d", RegexOptions.CultureInvariant)]
    private static partial Regex NumberRx();

    [GeneratedRegex(@"\b(?:iki|uc|dort|bes|alti|yedi|sekiz|dokuz|on|yirmi|otuz|kirk|elli|altmis|yetmis|seksen|doksan|yuz|bin|milyon|yarisi|yarim|yari|ceyrek\w*|yuzde\w*|kat(?:i|ina|indan)|onlarca|yuzlerce|binlerce|duzine)\b", RegexOptions.CultureInvariant)]
    private static partial Regex NumberWordRx();

    [GeneratedRegex(@"\b(?:artti|artmis|artis|artarak|azaldi|azalmis|azalis|azalarak|yukseldi|yukselmis|yukselis|dustu|dusmus|dusus|geriledi|iyilesti|kotulesti|katlandi|rekor)\w*", RegexOptions.CultureInvariant)]
    private static partial Regex TrendRx();

    /// <summary>A report once said "legal proceedings are under way" about a debt nobody had sued for. The figures were right; the sentence was not.</summary>
    [GeneratedRegex(@"\b(?:(?:yasal|hukuk|icra|dava|avukat|mahkeme|haciz|hacz|ihtar|sorusturma|takib|takip|planlan|hedeflen|onlem|tedbir|basari|baslatil)\w*|sayesinde|nedeniyle|sebebiyle|yuzunden|\w{2,}(?:ecek|acak)(?:tir|ler|lar|lerdir|lardir)?)\b", RegexOptions.CultureInvariant)]
    private static partial Regex ClaimRx();

    /// <summary>"The budget is … below the budget": the phrase already names it.</summary>
    [GeneratedRegex(@"butce\w*[ ,]+(?:\w+[ ,]+){0,2}\{\{butce_durumu", RegexOptions.CultureInvariant)]
    private static partial Regex BudgetTwiceRx();

    [GeneratedRegex(@"[^.!?\n]+", RegexOptions.CultureInvariant)]
    private static partial Regex SentenceRx();

    [GeneratedRegex(@"https?:|www\.|@", RegexOptions.CultureInvariant)]
    private static partial Regex LinkRx();
}
