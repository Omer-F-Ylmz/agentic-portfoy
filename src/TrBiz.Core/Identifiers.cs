using System.Numerics;

namespace TrBiz.Core;

public enum IdentifierType
{
    Vkn,
    Tckn,
    Iban
}

public sealed record ValidationResult(IdentifierType Type, bool IsValid, string Masked, string? Reason);

public static class Identifiers
{
    public static ValidationResult Validate(IdentifierType type, string? value)
    {
        var raw = Normalize(value);
        var reason = type switch
        {
            IdentifierType.Vkn => VknError(raw),
            IdentifierType.Tckn => TcknError(raw),
            IdentifierType.Iban => IbanError(raw),
            _ => "Bilinmeyen tür"
        };
        return new(type, reason is null, Mask(type, raw), reason);
    }

    public static string Normalize(string? value) =>
        new string((value ?? string.Empty).Where(c => !char.IsWhiteSpace(c) && c != '-').ToArray()).ToUpperInvariant();

    public static string Mask(IdentifierType type, string raw)
    {
        if (raw.Length <= 4) return new string('*', raw.Length);
        return type == IdentifierType.Iban
            ? raw[..4] + new string('*', raw.Length - 8) + raw[^4..]
            : raw[..2] + new string('*', raw.Length - 4) + raw[^2..];
    }

    private static string? VknError(string v)
    {
        if (v.Length != 10) return "VKN 10 haneli olmalı.";
        if (!v.All(char.IsAsciiDigit)) return "VKN yalnız rakamlardan oluşmalı.";
        var sum = 0;
        for (var i = 0; i < 9; i++)
        {
            var tmp = (v[i] - '0' + 9 - i) % 10;
            if (tmp == 0) continue;
            var x = tmp * (1 << (9 - i)) % 9;
            sum += x == 0 ? 9 : x;
        }
        var check = (10 - sum % 10) % 10;
        return check == v[9] - '0' ? null : "VKN kontrol hanesi tutmuyor.";
    }

    private static string? TcknError(string v)
    {
        if (v.Length != 11) return "TCKN 11 haneli olmalı.";
        if (!v.All(char.IsAsciiDigit)) return "TCKN yalnız rakamlardan oluşmalı.";
        if (v[0] == '0') return "TCKN 0 ile başlayamaz.";
        var d = v.Select(c => c - '0').ToArray();
        var odd = d[0] + d[2] + d[4] + d[6] + d[8];
        var even = d[1] + d[3] + d[5] + d[7];
        var d10 = ((odd * 7 - even) % 10 + 10) % 10;
        if (d10 != d[9]) return "TCKN 10. hane kuralı tutmuyor.";
        var d11 = d.Take(10).Sum() % 10;
        return d11 == d[10] ? null : "TCKN 11. hane kuralı tutmuyor.";
    }

    private static string? IbanError(string v)
    {
        if (!v.StartsWith("TR", StringComparison.Ordinal)) return "Yalnız TR IBAN desteklenir.";
        if (v.Length != 26) return "TR IBAN 26 karakter olmalı.";
        if (!v[2..].All(char.IsAsciiDigit)) return "TR IBAN'da ülke kodundan sonra yalnız rakam olmalı.";
        if (v[9] != '0') return "TR IBAN'da banka kodundan sonraki rezerv hane 0 olmalı.";
        var rearranged = v[4..] + v[..4];
        var numeric = string.Concat(rearranged.Select(c => char.IsAsciiLetter(c) ? (c - 'A' + 10).ToString() : c.ToString()));
        return BigInteger.Parse(numeric) % 97 == 1 ? null : "IBAN kontrol haneleri tutmuyor.";
    }
}
