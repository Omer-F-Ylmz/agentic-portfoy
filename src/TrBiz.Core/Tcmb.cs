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
    private readonly ConcurrentDictionary<string, (TcmbBulletin Bulletin, DateTimeOffset Expires)> _cache = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<TcmbBulletin?>>> _inflight = new();
    private int _networkCalls;

    public TcmbClient(HttpClient http, TimeProvider? time = null, TimeSpan? todayTtl = null)
    {
        _http = http;
        _time = time ?? TimeProvider.System;
        _todayTtl = todayTtl ?? TimeSpan.FromHours(1);
        _http.BaseAddress ??= new Uri("https://www.tcmb.gov.tr/kurlar/");
        if (_http.Timeout > TimeSpan.FromSeconds(10)) _http.Timeout = TimeSpan.FromSeconds(10);
        _http.MaxResponseContentBufferSize = MaxResponseBytes;
    }

    public const int MaxResponseBytes = 2_000_000;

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
        var xml = await FetchAsync(path, allowNotFound, CancellationToken.None).ConfigureAwait(false);
        if (xml is null) return null;
        var bulletin = TcmbParser.Parse(xml);
        var expires = ttl == TimeSpan.MaxValue ? DateTimeOffset.MaxValue : now + ttl;
        if (_cache.Count > 500) _cache.Clear();
        _cache[path] = (bulletin, expires);
        return bulletin;
    }

    private async Task<string?> FetchAsync(string path, bool allowNotFound, CancellationToken ct)
    {
        Exception? last = null;
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                Interlocked.Increment(ref _networkCalls);
                using var response = await _http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotFound && allowNotFound) return null;
                if ((int)response.StatusCode >= 500) throw new HttpRequestException($"TCMB {(int)response.StatusCode}");
                response.EnsureSuccessStatusCode();
                if (response.Content.Headers.ContentLength > MaxResponseBytes) throw new TcmbUnavailableException("TCMB yanıtı beklenenden büyük.");
                return await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            }
            catch (TcmbUnavailableException)
            {
                throw;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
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
        var date = DateOnly.ParseExact(dateText, "dd.MM.yyyy", CultureInfo.InvariantCulture);
        var no = (string?)root.Attribute("Bulten_No") ?? "";

        var rates = new Dictionary<string, TcmbRate>(StringComparer.Ordinal);
        foreach (var c in root.Elements("Currency"))
        {
            var code = ((string?)c.Attribute("CurrencyCode") ?? (string?)c.Attribute("Kod"))?.Trim().ToUpperInvariant();
            if (string.IsNullOrEmpty(code)) continue;
            var unit = int.TryParse((string?)c.Element("Unit"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var u) && u > 0 ? u : 1;
            rates[code] = new TcmbRate(
                code,
                ((string?)c.Element("Isim"))?.Trim() ?? code,
                unit,
                Dec(c, "ForexBuying"),
                Dec(c, "ForexSelling"),
                Dec(c, "BanknoteBuying"),
                Dec(c, "BanknoteSelling"));
        }
        if (rates.Count == 0) throw new TcmbUnavailableException("TCMB bülteninde kur yok.");
        return new TcmbBulletin(date, no, rates);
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
        return rate.PerUnit(kind) ?? rate.PerUnit(RateKind.ForexBuying) ?? throw new RateUnavailableException($"{code} için {kind} kuru yayımlanmamış.");
    }
}
