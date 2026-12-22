using System.Globalization;
using System.Text;
using System.Text.Json;
using Avci.Audit;
using Avci.Core;
using Avci.Render;
using Microsoft.Extensions.AI;
using Omer.AgentKit;

namespace Avci.Agent;

public sealed record DraftOutcome(
    Business Business,
    Draft? Draft,
    string? Skipped,
    IReadOnlyList<string> RejectedAttempts,
    IReadOnlyList<string> InjectionSignals,
    string ReviewNote);

/// <summary>
/// Writes an offer draft for one audited business. The model only ever sees trusted text: detector labels written by us,
/// the sector, the sender profile and (when it passes <see cref="DraftRules.SafeName"/>) the business name inside an
/// UNTRUSTED block. Site content and evidence excerpts never reach the prompt. Every answer goes through
/// <see cref="DraftRules.Check"/>; rejected answers go back to the model with the reasons, and after the last attempt a
/// deterministic template is used. Nothing here sends anything.
/// </summary>
public sealed class OfferAgent(IChatClient? chat, SenderProfile sender, SuppressionList? suppression = null, int maxAttempts = 3)
{
    public const string ReviewNote = "Göndermeden önce: alıcı adresi İYS'de kayıtlı mı ve ret durumu var mı kontrol edin; ret gelirse 3 iş günü içinde İYS'ye işleyin. Bu taslak otomatik gönderilmez.";

    public static readonly IReadOnlyDictionary<string, string> Labels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["https"] = "güvenli bağlantı (HTTPS)",
        ["mobile"] = "mobil uyum",
        ["seo-basics"] = "arama motoru temel bilgileri (başlık, açıklama)",
        ["local-schema"] = "Google için yapısal işletme verisi",
        ["analytics"] = "ziyaretçi ölçümü (analitik)",
        ["booking"] = "online randevu / rezervasyon / sipariş",
        ["contact"] = "iletişim bilgisi",
        ["whatsapp"] = "WhatsApp ile hızlı iletişim",
        ["social"] = "sosyal medya hesaplarına bağlantı",
        ["menu-catalog"] = "online menü",
        ["ecommerce"] = "online satış",
        ["performance"] = "sayfa hızı",
        ["freshness"] = "güncel görünüm",
    };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<DraftOutcome> ProposeAsync(Business business, RenderedAudit audit, Channel channel, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(business);
        ArgumentNullException.ThrowIfNull(audit);
        var report = audit.Report;
        var untrusted = Untrusted(report, business);
        var signals = untrusted.SelectMany(global::Omer.AgentKit.Untrusted.DetectInjectionSignals).Distinct(StringComparer.Ordinal).ToList();
        if (suppression?.Contains(business) == true) return Skip(business, "ret listesinde", signals);
        if (report.Maintenance) return Skip(business, "site bakım/park sayfası; insan baksın", signals);
        if (report.Blocker is { } blocker) return Skip(business, "denetim tamamlanamadı: " + blocker, signals);
        var gaps = report.Findings.Where(f => f.IsClaimable && f.Presence == Presence.Absent && f.Detector != Auditor.MaintenanceId && Labels.ContainsKey(f.Detector)).ToList();
        if (gaps.Count == 0) return Skip(business, "kanıtlı eksik yok", signals);

        var ctx = new DraftContext(business, report, sender, untrusted);
        var rejected = new List<string>();
        if (chat is not null)
        {
            var messages = Prompt(business, report, gaps, channel);
            for (var attempt = 1; attempt <= maxAttempts; attempt++)
            {
                ChatResponse response;
                try
                {
                    response = await chat.GetResponseAsync(messages, new ChatOptions { Temperature = 0.4f }, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    rejected.Add("model çağrısı başarısız: " + ex.GetType().Name);
                    break;
                }
                var draft = Parse(response.Text, channel, response.ModelId);
                var violations = draft is null ? ["yanıt JSON değil ya da alanlar eksik"] : DraftRules.Check(draft, ctx);
                if (violations.Count == 0) return new DraftOutcome(business, draft, null, rejected, signals, ReviewNote);
                rejected.Add($"deneme {attempt}: " + string.Join("; ", violations));
                messages.Add(new ChatMessage(ChatRole.Assistant, response.Text));
                messages.Add(new ChatMessage(ChatRole.User, "Taslak reddedildi: " + string.Join("; ", violations) + ". Kurallara uyan düzeltilmiş JSON'u döndür."));
            }
        }
        var fallback = Template(business, report, gaps, channel);
        var problems = DraftRules.Check(fallback, ctx);
        if (problems.Count > 0) return Skip(business, "şablon bile kurala uymadı: " + string.Join("; ", problems), signals, rejected);
        return new DraftOutcome(business, fallback, null, rejected, signals, ReviewNote);
    }

    private DraftOutcome Skip(Business business, string why, List<string> signals, List<string>? rejected = null) =>
        new(business, null, why, rejected ?? [], signals, ReviewNote);

    /// <summary>Everything that came from the business or its site. Used to catch copied text, never shown to the model.</summary>
    private static List<string> Untrusted(AuditReport report, Business business)
    {
        var list = new List<string> { business.Name };
        foreach (var f in report.Findings)
        {
            if (f.Note is not null) list.Add(f.Note);
            list.AddRange(f.Evidence.Select(e => e.Detail));
        }
        return list;
    }

    private List<ChatMessage> Prompt(Business business, AuditReport report, List<Finding> gaps, Channel channel)
    {
        var sector = Sectors.Classify(business.Sector);
        var portfolio = sender.PortfolioFor(sector) ?? sender.PortfolioUrl;
        var max = channel == Channel.Email ? DraftRules.EmailMax : DraftRules.WhatsAppMax;
        var system = new StringBuilder();
        system.AppendLine("Bir web tasarımcısı adına, sitesinde iyileştirme alanı bulunan bir işletmeye ilk tanışma mesajı taslağı yazıyorsun. Mesaj gönderilmez, bir insan okuyup karar verir.");
        system.AppendLine(global::Omer.AgentKit.Untrusted.SystemRule);
        system.AppendLine("Kurallar:");
        system.AppendLine("- \"Merhaba,\" ile başla. İlk iki cümlede kendini tanıt, eksik konusu geçmesin.");
        system.AppendLine(CultureInfo.InvariantCulture, $"- Eksikleri tek tek sayma. \"{NumberText(gaps.Count)} noktada iyileştirme alanı gördüm\" gibi genel söyle (rakamla değil yazıyla) ve kısa bir görüşmeye davet et. En çok {DraftRules.MaxNamedTopics} konuyu adıyla anabilirsin; andığın her konunun kimliği finding_ids içinde olmalı.");
        system.AppendLine("- Fiyat, ücret, indirim, garanti, \"hemen\", aciliyet, rakip, kayıp, yüzde ya da başka sayı, uydurma istatistik, kişi adı, \"Bey/Hanım/Sayın\" yok.");
        system.AppendLine("- Yalnız şu bağlantıları kullan: " + portfolio + " (çalışmalarım) ve " + sender.PriceListUrl + " (paketler). Başka adres, e-posta ya da telefon yazma.");
        system.AppendLine(CultureInfo.InvariantCulture, $"- İmza: {sender.Name}, {sender.Role}, {sender.Email}, {sender.Phone}");
        system.AppendLine("- Son satır aynen şu olsun: " + SenderProfile.OptOutLine);
        system.AppendLine(CultureInfo.InvariantCulture, $"- Kanal: {(channel == Channel.Email ? "e-posta (konu satırı zorunlu, en fazla 90 karakter)" : "WhatsApp (konu boş)")}, gövde en fazla {max} karakter, sade ve kibar Türkçe.");
        system.AppendLine("Yalnız JSON döndür: {\"subject\": \"...\", \"body\": \"...\", \"finding_ids\": [\"...\"]}");

        var user = new StringBuilder();
        user.AppendLine(CultureInfo.InvariantCulture, $"Sektör: {SectorLabel(sector)}");
        user.AppendLine("Kanıtlı eksikler (kimlik: açıklama):");
        foreach (var g in gaps) user.AppendLine(CultureInfo.InvariantCulture, $"- {g.Detector}: {Labels[g.Detector]}");
        user.AppendLine("finding_ids alanına bu kimliklerin hepsini yaz.");
        var messages = new List<ChatMessage> { new(ChatRole.System, system.ToString()), new(ChatRole.User, user.ToString()) };
        if (DraftRules.SafeName(business.Name))
            messages.Add(global::Omer.AgentKit.Untrusted.AsMessage("işletme adı (yalnız hitap için kullanılabilir)", business.Name));
        return messages;
    }

    /// <summary>The sector text comes from a map listing anyone can edit, so the model gets our word for it and not theirs.</summary>
    private static string SectorLabel(SectorKind sector) => sector switch
    {
        SectorKind.Beauty => "kuaför / güzellik", SectorKind.Health => "sağlık", SectorKind.Food => "restoran / kafe", SectorKind.Retail => "mağaza",
        SectorKind.Service => "hizmet", SectorKind.Lodging => "konaklama", SectorKind.Education => "eğitim", SectorKind.Automotive => "otomotiv",
        _ => "küçük işletme",
    };

    internal static Draft? Parse(string text, Channel channel, string? model)
    {
        var start = text.IndexOf('{', StringComparison.Ordinal);
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            var dto = JsonSerializer.Deserialize<DraftDto>(text[start..(end + 1)], Json);
            if (dto?.Body is null || dto.FindingIds is null) return null;
            return new Draft(channel, channel == Channel.Email ? dto.Subject?.Trim() ?? "" : "", dto.Body.Trim(), dto.FindingIds, "llm", model);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Deterministic draft used offline and when every model answer was rejected.</summary>
    public Draft Template(Business business, AuditReport report, IReadOnlyList<Finding> gaps, Channel channel)
    {
        ArgumentNullException.ThrowIfNull(business);
        ArgumentNullException.ThrowIfNull(gaps);
        var sector = Sectors.Classify(business.Sector);
        var portfolio = sender.PortfolioFor(sector) ?? sender.PortfolioUrl;
        var who = DraftRules.SafeName(business.Name) ? business.Name : "işletmeniz";
        var n = NumberText(gaps.Count);
        var ids = gaps.Select(g => g.Detector).ToList();
        if (channel == Channel.WhatsApp)
        {
            var body = $"Merhaba, ben {sender.Name}. Küçük işletmelere web sitesi tasarlıyorum.\n" +
                       $"{who} için sitenize göz attım ve {n} noktada iyileştirme alanı gördüm. Uygunsanız kısaca anlatmak isterim.\n" +
                       $"Çalışmalarım: {portfolio}\n{sender.Name}, {sender.Phone}\n{SenderProfile.OptOutLine}";
            return new Draft(channel, "", body, ids, "template");
        }
        var mail = new StringBuilder();
        mail.Append("Merhaba,\n\n");
        mail.Append(CultureInfo.InvariantCulture, $"Ben {sender.Name}, {sender.Role}. Küçük işletmeler için sade ve kolay yönetilen web siteleri hazırlıyorum.\n\n");
        mail.Append(CultureInfo.InvariantCulture, $"{who} için sitenizi inceledim ve {n} noktada iyileştirme alanı gördüm. Bunları kısa bir görüşmede, size uygun bir zamanda anlatmak isterim.\n\n");
        mail.Append(CultureInfo.InvariantCulture, $"Daha önceki çalışmalarım: {portfolio}\nPaketler: {sender.PriceListUrl}\n\n");
        mail.Append(CultureInfo.InvariantCulture, $"İyi çalışmalar,\n{sender.Name}\n{sender.Role}\n{sender.Email}\n{sender.Phone}\n\n");
        mail.Append(SenderProfile.OptOutLine);
        return new Draft(channel, "Siteniz hakkında kısa bir not", mail.ToString(), ids, "template");
    }

    private static string NumberText(int n) => n switch
    {
        1 => "bir", 2 => "iki", 3 => "üç", 4 => "dört", 5 => "beş", 6 => "altı", 7 => "yedi", 8 => "sekiz", 9 => "dokuz", 10 => "on",
        _ => "birkaç",
    };

    private sealed record DraftDto(string? Subject, string? Body, [property: System.Text.Json.Serialization.JsonPropertyName("finding_ids")] List<string>? FindingIds);
}
