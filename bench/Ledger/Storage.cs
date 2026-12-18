using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Ledger;

public sealed class LedgerRepository(string connectionString)
{
    public void EnsureSchema()
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "CREATE TABLE IF NOT EXISTS entries (account TEXT NOT NULL, day TEXT NOT NULL, description TEXT NOT NULL, amount TEXT NOT NULL)";
        cmd.ExecuteNonQuery();
    }

    public void Add(string account, Entry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "INSERT INTO entries (account, day, description, amount) VALUES ($a, $d, $t, $m)";
        cmd.Parameters.AddWithValue("$a", account);
        cmd.Parameters.AddWithValue("$d", entry.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        cmd.Parameters.AddWithValue("$t", entry.Description);
        cmd.Parameters.AddWithValue("$m", entry.Amount.ToString(CultureInfo.InvariantCulture));
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<Entry> FindByAccount(string account)
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT day, description, amount FROM entries WHERE account = $a ORDER BY day";
        cmd.Parameters.AddWithValue("$a", account);
        using var reader = cmd.ExecuteReader();
        var result = new List<Entry>();
        while (reader.Read())
        {
            result.Add(new Entry(
                DateOnly.ParseExact(reader.GetString(0), "yyyy-MM-dd", CultureInfo.InvariantCulture),
                reader.GetString(1),
                decimal.Parse(reader.GetString(2), CultureInfo.InvariantCulture)));
        }
        return result;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        connection.Open();
        return connection;
    }
}

public sealed class AttachmentStore(string root)
{
    private readonly string _root = Path.GetFullPath(root);

    public string ResolvePath(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var full = Path.GetFullPath(Path.Combine(_root, name));
        var prefix = _root.EndsWith(Path.DirectorySeparatorChar) ? _root : _root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Attachment path escapes the store root.");
        return full;
    }

    public string Read(string name) => File.ReadAllText(ResolvePath(name));
}
