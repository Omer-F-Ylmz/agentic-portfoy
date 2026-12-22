using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Nobetci.Core;

/// <summary>
/// Every step is one row whose hash covers its content and the hash of the row before it, so changing, removing or
/// reordering an old row breaks every row after it. With a key the hash is an HMAC: whoever can write to the database but
/// does not hold the key cannot rebuild the chain. Rows hold numbers and hashes only, never names, phones or message text,
/// so erasing a person's data does not have to touch them.
/// </summary>
public sealed class AuditChain(byte[]? key = null)
{
    public const string Genesis = "0";

    public string HashOf(long seq, DateTimeOffset atUtc, string actor, string action, string data, string previous)
    {
        // Lengths make the fields unambiguous: moving a character from one field to the next gives another hash.
        var text = string.Create(CultureInfo.InvariantCulture, $"{seq}|{atUtc.UtcTicks}|{actor.Length}:{actor}|{action.Length}:{action}|{data.Length}:{data}|{previous}");
        var bytes = Encoding.UTF8.GetBytes(text);
        return Convert.ToHexStringLower(key is null ? SHA256.HashData(bytes) : HMACSHA256.HashData(key, bytes));
    }

    public AuditEntry Next(AuditEntry? last, DateTimeOffset atUtc, string actor, string action, string data)
    {
        var seq = (last?.Seq ?? 0) + 1;
        var previous = last?.Hash ?? Genesis;
        return new AuditEntry { Seq = seq, AtUtc = atUtc, Actor = actor, Action = action, Data = data, PreviousHash = previous, Hash = HashOf(seq, atUtc, actor, action, data, previous) };
    }

    /// <summary>Proof of the length and the end of the chain.</summary>
    public string Seal(long seq, string hash) => HashOf(seq, DateTimeOffset.UnixEpoch, "seal", "seal", "", hash);

    /// <summary>The number of the first row that does not fit, or null when the whole chain holds.</summary>
    public long? FirstBroken(IEnumerable<AuditEntry> ordered)
    {
        ArgumentNullException.ThrowIfNull(ordered);
        var previous = Genesis;
        long expected = 1;
        foreach (var e in ordered)
        {
            if (e.Seq != expected || e.PreviousHash != previous || e.Hash != HashOf(e.Seq, e.AtUtc, e.Actor, e.Action, e.Data, e.PreviousHash)) return expected;
            previous = e.Hash;
            expected++;
        }
        return null;
    }
}
