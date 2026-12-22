using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Xml;
using System.Xml.Linq;

namespace TrBiz.Core;

public enum RateKind
{
    ForexBuying,
    ForexSelling,
    BanknoteBuying,
    BanknoteSelling
}

public sealed record TcmbRate(
    string Code,
    string Name,
    int Unit,
    decimal? ForexBuying,
    decimal? ForexSelling,
    decimal? BanknoteBuying,
    decimal? BanknoteSelling)
{
    public decimal? PerUnit(RateKind kind)
    {
        var raw = kind switch
        {
            RateKind.ForexBuying => ForexBuying,
            RateKind.ForexSelling => ForexSelling,
            RateKind.BanknoteBuying => BanknoteBuying,
            RateKind.BanknoteSelling => BanknoteSelling,
            _ => null
        };
        return raw is { } v ? v / Unit : null;
    }
}

public sealed record TcmbBulletin(DateOnly Date, string BulletinNo, IReadOnlyDictionary<string, TcmbRate> Rates)
{
    public TcmbRate Get(string code) =>
        Rates.TryGetValue(code.Trim().ToUpperInvariant(), out var r)
            ? r
            : throw new KeyNotFoundException($"Bu döviz kodu TCMB bülteninde yok. Mevcut kodlar: {string.Join(", ", Rates.Keys.Order())}");
}

public sealed record ConversionResult(decimal Amount, string From, string To, decimal Result, decimal EffectiveRate, RateKind RateKind, DateOnly BulletinDate);

public sealed class TcmbUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

public sealed class RateUnavailableException(string message) : Exception(message);

public interface ITcmbClient
{
    Task<TcmbBulletin> GetBulletinAsync(DateOnly? date = null, CancellationToken ct = default);
}

public sealed class TcmbClient : ITcmbClient
{
    public const int MaxLookbackDays = 10;
    private static readonly DateOnly MinDate = new(1996, 4, 16);
    private readonly HttpClient _http;
    private readonly TimeProvider _time;
    private readonly TimeSpan _todayTtl;
    private readonly TimeSpan _callTimeout;
    /// <summary>A null bulletin is a remembered "no bulletin that day": without it every question about a holiday asks TCMB again for each day it walks back.</summary>
    private readonly ConcurrentDictionary<string, (TcmbBulletin? Bulletin, DateTimeOffset Expires)> _cache = new();
    private readonly Queue<DateTimeOffset> _recentCalls = new();
    private readonly Lock _callGate = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<TcmbBulletin?>>> _inflight = new();
    private int _networkCalls;

    public TcmbClient(HttpClient http, TimeProvider? time = null, TimeSpan? todayTtl = null, TimeSpan? callTimeout = null)
    {
        _http = http;
        _time = time ?? TimeProvider.System;
        _todayTtl = todayTtl ?? TimeSpan.FromHours(1);
        _callTimeout = callTimeout ?? TimeSpan.FromSeconds(10);
        _http.BaseAddress ??= new Uri("https://www.tcmb.gov.tr/kurlar/");
        if (_http.Timeout > TimeSpan.FromSeconds(10)) _http.Timeout = TimeSpan.FromSeconds(10);
        _http.MaxResponseContentBufferSize = MaxResponseBytes;
    }

    public const int MaxResponseBytes = 2_000_000;
    public const int MaxCachedBulletins = 1000;

    /// <summary>All clients together. TCMB blocks addresses that ask too often, and then nobody gets a rate.</summary>
    public const int MaxCallsPerMinute = 60;
    private static readonly TimeSpan MissingTtl = TimeSpan.FromHours(12);

    public int NetworkCalls => Volatile.Read(ref _networkCalls);

    public async Task<TcmbBulletin> GetBulletinAsync(DateOnly? date = null, CancellationToken ct = default)
    {
        var today = TrDate.TodayIstanbul(_time);
        if (date is null || date == today)
        {
            var bulletin = await GetCachedAsync("today.xml", _todayTtl, allowNotFound: false, ct).ConfigureAwait(false);
            return bulletin!;
        }

        var d = date.Value;
        if (d > today) throw new ArgumentException("Gelecek tarihli kur yok.");
        if (d < MinDate) throw new ArgumentException($"TCMB arşivi {MinDate:dd.MM.yyyy} öncesini kapsamaz.");

        for (var i = 0; i <= MaxLookbackDays; i++)
        {
            var day = d.AddDays(-i);
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) continue;
            var path = $"{day:yyyyMM}/{day:ddMMyyyy}.xml";
            var b = await GetCachedAsync(path, TimeSpan.MaxValue, allowNotFound: true, ct).ConfigureAwait(false);
            if (b is not null) return b;
        }
        throw new TcmbUnavailableException($"{d:dd.MM.yyyy} ve öncesindeki {MaxLookbackDays} günde TCMB bülteni bulunamadı.");
    }

    private async Task<TcmbBulletin?> GetCachedAsync(string path, TimeSpan ttl, bool allowNotFound, CancellationToken ct)
    {
        if (_cache.TryGetValue(path, out var hit) && hit.Expires > _time.GetUtcNow()) return hit.Bulletin;

        var lazy = _inflight.GetOrAdd(path, p => new Lazy<Task<TcmbBulletin?>>(() => LoadAsync(p, ttl, allowNotFound)));
        try
        {
            return await lazy.Value.WaitAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            if (lazy.Value.IsCompleted) _inflight.TryRemove(new KeyValuePair<string, Lazy<Task<TcmbBulletin?>>>(path, lazy));
        }
    }

    private async Task<TcmbBulletin?> LoadAsync(string path, TimeSpan ttl, bool allowNotFound)
    {
        var now = _time.GetUtcNow();
        var xml = await FetchAsync(path, allowNotFound).ConfigureAwait(false);
        var bulletin = xml is null ? null : TcmbParser.Parse(xml);
        var expires = bulletin is null ? now + MissingTtl : ttl == TimeSpan.MaxValue ? DateTimeOffset.MaxValue : now + ttl;
        if (_cache.Count >= MaxCachedBulletins)
            foreach (var key in _cache.Keys.Take(MaxCachedBulletins / 10).ToList()) _cache.TryRemove(key, out _);
        _cache[path] = (bulletin, expires);
        return bulletin;
    }

    private void CountCall()
    {
        var now = _time.GetUtcNow();
        lock (_callGate)
        {
            while (_recentCalls.TryPeek(out var first) && now - first >= TimeSpan.FromMinutes(1)) _recentCalls.Dequeue();
            if (_recentCalls.Count >= MaxCallsPerMinute) throw new TcmbUnavailableException("TCMB'ye çok fazla istek gidiyor, bir dakika sonra tekrar deneyin.");
            _recentCalls.Enqueue(now);
        }
        Interlocked.Increment(ref _networkCalls);
    }

    private static async Task<string> ReadLimitedAsync(HttpContent content, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var body = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int n;
        while ((n = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (body.Length + n > MaxResponseBytes) throw new TcmbUnavailableException("TCMB yanıtı beklenenden büyük.");
            body.Write(buffer, 0, n);
        }
        body.Position = 0;
        using var reader = new StreamReader(body, System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
    }

    private async Task<string?> FetchAsync(string path, bool allowNotFound)
    {
        Exception? last = null;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            CountCall();
            using var cts = new CancellationTokenSource(_callTimeout);
            var ct = cts.Token;
            try
            {
                using var response = await _http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotFound && allowNotFound) return null;
                if ((int)response.StatusCode >= 500) throw new HttpRequestException($"TCMB {(int)response.StatusCode}");
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > MaxResponseBytes) throw new TcmbUnavailableException("TCMB yanıtı beklenenden büyük.");
                return await ReadLimitedAsync(response.Content, ct).ConfigureAwait(false);
            }
            catch (TcmbUnavailableException)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException)
            {
                last = ex;
            }
        }
        throw new TcmbUnavailableException("TCMB'ye ulaşılamadı, daha sonra tekrar deneyin.", last);
    }
}

public static class TcmbParser
{
    private static readonly XmlReaderSettings Settings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersInDocument = 2_000_000,
    };

    public static TcmbBulletin Parse(string xml)
    {
        XDocument doc;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), Settings);
            doc = XDocument.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new TcmbUnavailableException("TCMB yanıtı geçerli XML değil.", ex);
        }

        var root = doc.Root ?? throw new TcmbUnavailableException("TCMB yanıtı boş.");
        var dateText = (string?)root.Attribute("Tarih") ?? throw new TcmbUnavailableException("Bülten tarihi yok.");
        if (!DateOnly.TryParseExact(dateText, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) throw new TcmbUnavailableException("Bülten tarihi okunamadı.");
        var no = Short((string?)root.Attribute("Bulten_No"), 20);

        var rates = new Dictionary<string, TcmbRate>(StringComparer.Ordinal);
        foreach (var c in root.Elements("Currency"))
        {
            var code = ((string?)c.Attribute("CurrencyCode") ?? (string?)c.Attribute("Kod"))?.Trim().ToUpperInvariant();
            if (code is not { Length: 3 } || !code.All(char.IsAsciiLetterUpper)) continue;
            var unit = int.TryParse((string?)c.Element("Unit"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var u) && u > 0 ? u : 1;
            rates[code] = new TcmbRate(
                code,
                Short((string?)c.Element("Isim"), 60) is { Length: > 0 } name ? name : code,
                unit,
                Dec(c, "ForexBuying"),
                Dec(c, "ForexSelling"),
                Dec(c, "BanknoteBuying"),
                Dec(c, "BanknoteSelling"));
        }
        if (rates.Count == 0) throw new TcmbUnavailableException("TCMB bülteninde kur yok.");
        return new TcmbBulletin(date, no, rates);
    }

    /// <summary>These texts end up in a model's context; TCMB needs a few words, not a paragraph.</summary>
    private static string Short(string? s, int max)
    {
        var t = new string((s ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return t.Length > max ? t[..max] : t;
    }

    private static decimal? Dec(XElement e, string name) =>
        decimal.TryParse((string?)e.Element(name), NumberStyles.Number, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;
}

public static class CurrencyConverter
{
    public static ConversionResult Convert(TcmbBulletin bulletin, decimal amount, string from, string to, RateKind kind = RateKind.ForexBuying)
    {
        if (amount < 0) throw new ArgumentException("Tutar negatif olamaz.");
        if (amount > Vat.MaxAmount) throw new ArgumentException("Tutar çok büyük.");
        var f = from.Trim().ToUpperInvariant();
        var t = to.Trim().ToUpperInvariant();
        var fromTry = RateToTry(bulletin, f, kind);
        var toTry = RateToTry(bulletin, t, kind);
        var effective = fromTry / toTry;
        return new ConversionResult(amount, f, t, Math.Round(amount * effective, 4, MidpointRounding.AwayFromZero), Math.Round(effective, 6), kind, bulletin.Date);
    }

    private static decimal RateToTry(TcmbBulletin b, string code, RateKind kind)
    {
        if (code is "TRY" or "TL") return 1m;
        var rate = b.Get(code);
        return rate.PerUnit(kind) ?? throw new RateUnavailableException(kind is RateKind.BanknoteBuying or RateKind.BanknoteSelling
            ? $"TCMB {code} için efektif kur yayımlamıyor; döviz kuru için rateKind değerini forex_buying ya da forex_selling yapın."
            : $"TCMB {code} için bu kur türünü yayımlamamış.");
    }
}
