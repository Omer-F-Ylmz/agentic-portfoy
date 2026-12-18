using System.Globalization;
using System.Text;

namespace Ledger;

public sealed record Entry(DateOnly Date, string Description, decimal Amount);

public sealed class StatementWriter : IDisposable
{
    private readonly StreamWriter _writer;

    public StatementWriter(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        _writer = new StreamWriter(stream, new UTF8Encoding(false), leaveOpen: false);
    }

    public void Write(Entry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _writer.Write(Format(entry));
        _writer.Write('\n');
    }

    public static string Format(Entry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var description = entry.Description.Replace("\"", "\"\"", StringComparison.Ordinal);
        return string.Create(CultureInfo.InvariantCulture,
            $"{entry.Date:yyyy-MM-dd},\"{description}\",{entry.Amount:0.00}");
    }

    public void Dispose() => _writer.Dispose();
}

public static class StatementFiles
{
    public static async Task WriteAsync(string path, IEnumerable<Entry> entries, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entries);
        await using var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true);
        using var writer = new StatementWriter(stream);
        foreach (var e in entries)
        {
            ct.ThrowIfCancellationRequested();
            writer.Write(e);
        }
    }

    public static async Task<string> ReadAllAsync(string path, CancellationToken ct = default)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
    }

    public static decimal Total(IEnumerable<Entry> entries) => entries.Sum(e => e.Amount);
}
