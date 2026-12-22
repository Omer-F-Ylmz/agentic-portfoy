using Microsoft.EntityFrameworkCore;

namespace Nobetci.Core;

public sealed record ErasedPerson(bool Found, int Messages, int Transactions);

/// <summary>
/// Personal data on request and on schedule. Charges, payments and expenses stay, because the accounts must stay true; they
/// hold a flat number and an amount. The audit chain holds no personal data, so it does not have to change. An order keeps its
/// subject, but the words it took from a message go with the message.
/// </summary>
public sealed class PrivacyService(NobetciStore store)
{
    public const string Erased = "(silindi)";

    public async Task<ErasedPerson> EraseResidentAsync(int siteId, int residentId, string user, CancellationToken ct = default)
    {
        var result = await store.WriteAsync(user, async w =>
        {
            await w.Db.Database.ExecuteSqlAsync($"PRAGMA secure_delete = ON", ct).ConfigureAwait(false);
            var person = await w.Db.Residents.SingleOrDefaultAsync(r => r.Id == residentId && w.Db.Units.Any(u => u.Id == r.UnitId && u.SiteId == siteId), ct).ConfigureAwait(false);
            if (person is null) return new ErasedPerson(false, 0, 0);
            var others = await w.Db.Residents.CountAsync(r => r.UnitId == person.UnitId && r.Id != person.Id, ct).ConfigureAwait(false);
            var words = TrFold.Fold(person.Name).Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
            var phone = Digits(person.Phone);
            bool Names(string? text)
            {
                var f = TrFold.Fold(text);
                return (words.Count >= 2 && words.All(x => f.Contains(x, StringComparison.Ordinal))) || (phone.Length == 10 && Digits(text).Contains(phone, StringComparison.Ordinal));
            }

            var messages = 0;
            var orders = new HashSet<int>();
            foreach (var m in await w.Db.Messages.Where(m => m.UnitId == person.UnitId && m.Text != Erased).ToListAsync(ct).ConfigureAwait(false))
            {
                // A flat has one mailbox. When others still live there, only messages that name this person are erased.
                if (others > 0 && !Names(m.Text)) continue;
                m.Text = Erased;
                if (m.WorkOrderId is { } id) orders.Add(id);
                messages++;
            }
            foreach (var o in await w.Db.Orders.Where(o => o.SiteId == siteId).ToListAsync(ct).ConfigureAwait(false))
                if (orders.Contains(o.Id) || Names(o.Title)) Untitle(o);
            foreach (var q in await w.Db.Quotes.Where(q => q.SiteId == siteId && q.Note != "").ToListAsync(ct).ConfigureAwait(false))
                if (Names(q.Note)) q.Note = Erased;
            foreach (var t in await w.Db.OutgoingTexts.Where(t => t.SiteId == siteId).ToListAsync(ct).ConfigureAwait(false))
                if (Names(t.Title + " " + t.Body)) (t.Title, t.Body) = (Erased, Erased);
            foreach (var p in await w.Db.Proposals.Where(p => p.SiteId == siteId).ToListAsync(ct).ConfigureAwait(false))
            {
                if (Names(p.Reason)) p.Reason = Erased;
                if (ProposalService.Read(p.Payload) is not Announcement a || !Names(a.Title + " " + a.Body)) continue;
                // The hash stays as proof of what was approved; the content itself can no longer be approved.
                p.Payload = ProposalService.Write(new Announcement(Erased, Erased));
                if (p.State != ProposalState.Pending) continue;
                (p.State, p.ClosedAtUtc) = (ProposalState.Stale, w.Now);
            }
            var transactions = 0;
            foreach (var t in await w.Db.Transactions.Where(t => t.SiteId == siteId).ToListAsync(ct).ConfigureAwait(false))
            {
                if (!Names(t.Sender) && !Names(t.Description)) continue;
                t.Sender = Erased;
                t.Description = Erased;
                t.SenderKey = null;
                transactions++;
            }
            if (others == 0) w.Db.KnownSenders.RemoveRange(await w.Db.KnownSenders.Where(k => k.UnitId == person.UnitId).ToListAsync(ct).ConfigureAwait(false));
            w.Db.Residents.Remove(person);
            await w.AuditAsync("person.erased", new { resident = residentId, unit = person.UnitId, messages, transactions }, ct).ConfigureAwait(false);
            return new ErasedPerson(true, messages, transactions);
        }, ct).ConfigureAwait(false);
        if (result.Found) await store.TruncateLogAsync(ct).ConfigureAwait(false);
        return result;
    }

    /// <summary>Message texts and sender names older than the retention time lose their content.</summary>
    public async Task<int> PurgeAsync(CancellationToken ct = default)
    {
        var purged = await store.WriteAsync("sistem", async w =>
        {
            await w.Db.Database.ExecuteSqlAsync($"PRAGMA secure_delete = ON", ct).ConfigureAwait(false);
            var cutoff = w.Now.AddDays(-Limits.MessageRetentionDays);
            var day = Deadlines.LocalDate(cutoff);
            var messages = await w.Db.Messages.Where(m => m.ReceivedAtUtc < cutoff && m.Text != Erased).ToListAsync(ct).ConfigureAwait(false);
            foreach (var m in messages) m.Text = Erased;
            var transactions = await w.Db.Transactions.Where(t => t.Date < day && t.Sender != Erased).ToListAsync(ct).ConfigureAwait(false);
            foreach (var t in transactions) (t.Sender, t.Description, t.SenderKey) = (Erased, Erased, null);
            foreach (var o in await w.Db.Orders.Where(o => o.CreatedAtUtc < cutoff).ToListAsync(ct).ConfigureAwait(false)) Untitle(o);
            foreach (var q in await w.Db.Quotes.Where(q => q.CreatedAtUtc < cutoff && q.Note != "").ToListAsync(ct).ConfigureAwait(false)) q.Note = "";
            var count = messages.Count + transactions.Count;
            if (count > 0) await w.AuditAsync("data.purged", new { messages = messages.Count, transactions = transactions.Count }, ct).ConfigureAwait(false);
            return count;
        }, ct).ConfigureAwait(false);
        if (purged > 0) await store.TruncateLogAsync(ct).ConfigureAwait(false);
        return purged;
    }

    /// <summary>An emergency's title is written by the rules and holds nobody's words.</summary>
    private static void Untitle(WorkOrder o)
    {
        if (!OrderService.IsRuleTitle(o.Title)) o.Title = Labels.Of(o.Category);
    }

    private static string Digits(string? s)
    {
        var d = new string((s ?? "").Where(char.IsAsciiDigit).ToArray());
        return d.Length > 10 && s!.Length <= 20 ? d[^10..] : d;
    }
}
