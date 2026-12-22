using System.Security.Cryptography;
using System.Text;

namespace Omer.AgentKit;

/// <summary>
/// Counts events per key inside a time window, for locks and limits. The keys come from outside, so neither a long key nor
/// very many of them may fill the memory: only a digest of a key is kept, and when the table is full the oldest entries go.
/// </summary>
public sealed class WindowCounter(TimeProvider time, TimeSpan window, int capacity = 20_000)
{
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (int Count, DateTimeOffset Since)> _items = new(StringComparer.Ordinal);

    public int Size
    {
        get
        {
            lock (_gate) return _items.Count;
        }
    }

    /// <summary>Events of this key in the current window. The window starts with the first event.</summary>
    public int Count(string key)
    {
        var id = Digest(key);
        lock (_gate) return _items.TryGetValue(id, out var v) && time.GetUtcNow() - v.Since < window ? v.Count : 0;
    }

    /// <returns>The count with this event.</returns>
    public int Add(string key)
    {
        var id = Digest(key);
        var now = time.GetUtcNow();
        lock (_gate)
        {
            if (_items.TryGetValue(id, out var v) && now - v.Since < window)
            {
                _items[id] = (v.Count + 1, v.Since);
                return v.Count + 1;
            }
            if (_items.Count >= capacity) MakeRoom(now);
            _items[id] = (1, now);
            return 1;
        }
    }

    public void Reset(string key)
    {
        var id = Digest(key);
        lock (_gate) _items.Remove(id);
    }

    /// <summary>Clears a quarter at once, so a flood of new keys does not make every single event walk the whole table.</summary>
    private void MakeRoom(DateTimeOffset now)
    {
        foreach (var id in _items.Where(i => now - i.Value.Since >= window).Select(i => i.Key).ToList()) _items.Remove(id);
        if (_items.Count < capacity) return;
        foreach (var id in _items.OrderBy(i => i.Value.Since).Take(Math.Max(1, capacity / 4)).Select(i => i.Key).ToList()) _items.Remove(id);
    }

    private static string Digest(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)), 0, 16);
    }
}
