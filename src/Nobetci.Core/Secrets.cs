using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Nobetci.Core;

/// <summary>PBKDF2 for panel passwords and flat access codes.</summary>
public static class SecretHash
{
    /// <summary>In the browser demo the only person who could steal the hash is the one who chose the password.</summary>
    public static int Iterations { get; } = OperatingSystem.IsBrowser() ? 500 : 210_000;
    private static readonly string Dummy = $"pbkdf2${Iterations}$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";

    public static string Create(string secret)
    {
        ArgumentNullException.ThrowIfNull(secret);
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(secret), salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    /// <summary>Takes the same time for an unknown user or a flat without a code, so the answer does not tell which exist.</summary>
    public static bool Verify(string? secret, string? stored)
    {
        if (!TryRead(stored, out var iterations, out var salt, out var expected))
        {
            stored = null;
            TryRead(Dummy, out iterations, out salt, out expected);
        }
        var actual = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(secret ?? ""), salt, iterations, HashAlgorithmName.SHA256, expected.Length);
        return CryptographicOperations.FixedTimeEquals(actual, expected) && stored is not null;
    }

    private static bool TryRead(string? stored, out int iterations, out byte[] salt, out byte[] hash)
    {
        iterations = 0;
        salt = hash = [];
        var parts = (stored ?? "").Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2" || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out iterations) || iterations > 5_000_000 || iterations < Math.Min(Iterations, 100_000)) return false;
        try
        {
            salt = Convert.FromBase64String(parts[2]);
            hash = Convert.FromBase64String(parts[3]);
        }
        catch (FormatException)
        {
            return false;
        }
        return salt.Length >= 16 && hash.Length == 32;
    }
}

/// <summary>One master key for the installation; every use gets its own key from it.</summary>
public sealed class MasterKey(byte[] key)
{
    private readonly byte[] _key = key.Length >= 32 ? key : throw new ArgumentException("Ana anahtar en az 32 bayt olmalı.", nameof(key));

    public byte[] For(string purpose) => HKDF.DeriveKey(HashAlgorithmName.SHA256, _key, 32, info: Encoding.UTF8.GetBytes("nobetci:" + purpose));

    /// <summary>From the environment when given; otherwise a key file next to the database, made on first use.</summary>
    public static (MasterKey Key, bool FromFile) Load(string? base64, string directory)
    {
        if (!string.IsNullOrWhiteSpace(base64)) return (new MasterKey(Convert.FromBase64String(base64)), false);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "nobetci.key");
        if (!File.Exists(path))
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using var file = new StreamWriter(path, options);
            file.Write(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        }
        // The folder comes from the operator's own setting and the file name is fixed.
        // nosemgrep: csharp.lang.security.filesystem.unsafe-path-combine.unsafe-path-combine
        return (new MasterKey(Convert.FromBase64String(File.ReadAllText(path).Trim())), true);
    }
}
