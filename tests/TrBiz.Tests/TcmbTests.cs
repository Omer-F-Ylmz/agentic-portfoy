using System.Net;
using Microsoft.Extensions.Time.Testing;
using TrBiz.Core;

namespace TrBiz.Tests;

public class TcmbTests
{
    internal static string Xml(string date = "18.12.2026", string usd = "51.2318") => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <Tarih_Date Tarih="{date}" Date="12/18/2026" Bulten_No="2026/239">
          <Currency CrossOrder="0" Kod="USD" CurrencyCode="USD">
            <Unit>1</Unit><Isim>ABD DOLARI</Isim>
            <ForexBuying>{usd}</ForexBuying><ForexSelling>51.3241</ForexSelling>
            <BanknoteBuying>51.1959</BanknoteBuying><BanknoteSelling>51.4011</BanknoteSelling>
          </Currency>
          <Currency CrossOrder="1" Kod="EUR" CurrencyCode="EUR">
            <Unit>1</Unit><Isim>EURO</Isim>
            <ForexBuying>55.0000</ForexBuying><ForexSelling>55.1000</ForexSelling>
            <BanknoteBuying>54.9000</BanknoteBuying><BanknoteSelling>55.2000</BanknoteSelling>
          </Currency>
          <Currency CrossOrder="2" Kod="JPY" CurrencyCode="JPY">
            <Unit>100</Unit><Isim>JAPON YENİ</Isim>
            <ForexBuying>33.0000</ForexBuying><ForexSelling>33.2000</ForexSelling>
            <BanknoteBuying></BanknoteBuying><BanknoteSelling></BanknoteSelling>
          </Currency>
          <Currency CrossOrder="3" Kod="XDR" CurrencyCode="XDR">
            <Unit>1</Unit><Isim>ÖZEL ÇEKME HAKKI (SDR)</Isim>
            <ForexBuying>69.5000</ForexBuying><ForexSelling/>
            <BanknoteBuying/><BanknoteSelling/>
          </Currency>
        </Tarih_Date>
        """;

    internal sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(respond(request));
        }
    }

    private static HttpResponseMessage Ok(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };

    private static (TcmbClient Client, FakeHandler Handler, FakeTimeProvider Time) Create(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        var handler = new FakeHandler(respond);
        return (new TcmbClient(new HttpClient(handler), time), handler, time);
    }

    [Fact]
    public void Parses_bulletin_and_units()
    {
        var b = TcmbParser.Parse(Xml());
        Assert.Equal(new DateOnly(2026, 12, 18), b.Date);
        Assert.Equal("2026/239", b.BulletinNo);
        Assert.Equal(51.2318m, b.Get("usd").ForexBuying);
        Assert.Equal(0.33m, b.Get("JPY").PerUnit(RateKind.ForexBuying));
        Assert.Null(b.Get("JPY").BanknoteBuying);
        Assert.Null(b.Get("XDR").ForexSelling);
    }

    [Fact]
    public void Unknown_currency_lists_available_codes()
    {
        var ex = Assert.Throws<KeyNotFoundException>(() => TcmbParser.Parse(Xml()).Get("ABC"));
        Assert.Contains("USD", ex.Message);
    }

    [Theory]
    [InlineData("<not-xml")]
    [InlineData("<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY a \"b\">]><Tarih_Date Tarih=\"18.12.2026\">&a;</Tarih_Date>")]
    [InlineData("<?xml version=\"1.0\"?><Tarih_Date Tarih=\"18.12.2026\"></Tarih_Date>")]
    public void Rejects_bad_or_hostile_xml(string xml) => Assert.Throws<TcmbUnavailableException>(() => TcmbParser.Parse(xml));

    [Fact]
    public async Task Today_is_cached_for_an_hour()
    {
        var (client, handler, time) = Create(_ => Ok(Xml()));
        await client.GetBulletinAsync();
        await client.GetBulletinAsync();
        Assert.Equal(1, client.NetworkCalls);
        time.Advance(TimeSpan.FromMinutes(61));
        await client.GetBulletinAsync();
        Assert.Equal(2, client.NetworkCalls);
        Assert.All(handler.Paths, p => Assert.EndsWith("/kurlar/today.xml", p));
    }

    [Fact]
    public async Task Archive_uses_dated_path()
    {
        var (client, handler, _) = Create(_ => Ok(Xml("10.12.2026")));
        var b = await client.GetBulletinAsync(new DateOnly(2026, 12, 10));
        Assert.Equal(new DateOnly(2026, 12, 10), b.Date);
        Assert.Equal("/kurlar/202612/10122026.xml", handler.Paths.Single());
    }

    [Fact]
    public async Task Weekend_and_missing_days_fall_back_to_previous_bulletin()
    {
        var (client, handler, _) = Create(r => r.RequestUri!.AbsolutePath.EndsWith("10122026.xml")
            ? Ok(Xml("10.12.2026"))
            : new HttpResponseMessage(HttpStatusCode.NotFound));
        var b = await client.GetBulletinAsync(new DateOnly(2026, 12, 13));
        Assert.Equal(new DateOnly(2026, 12, 10), b.Date);
        Assert.Equal(["/kurlar/202612/11122026.xml", "/kurlar/202612/10122026.xml"], handler.Paths);
    }

    [Fact]
    public async Task Archive_results_are_cached_forever()
    {
        var (client, _, time) = Create(_ => Ok(Xml("10.12.2026")));
        await client.GetBulletinAsync(new DateOnly(2026, 12, 10));
        time.Advance(TimeSpan.FromDays(30));
        await client.GetBulletinAsync(new DateOnly(2026, 12, 10));
        Assert.Equal(1, client.NetworkCalls);
    }

    [Fact]
    public async Task Gives_up_after_lookback_window()
    {
        var (client, _, _) = Create(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        await Assert.ThrowsAsync<TcmbUnavailableException>(() => client.GetBulletinAsync(new DateOnly(2026, 12, 10)));
        Assert.True(client.NetworkCalls <= TcmbClient.MaxLookbackDays + 1);
    }

    [Fact]
    public async Task Retries_once_on_server_error()
    {
        var n = 0;
        var (client, _, _) = Create(_ => ++n == 1 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Ok(Xml()));
        var b = await client.GetBulletinAsync();
        Assert.Equal(2, client.NetworkCalls);
        Assert.Equal("2026/239", b.BulletinNo);
    }

    [Fact]
    public async Task Persistent_failure_is_wrapped()
    {
        var (client, _, _) = Create(_ => throw new HttpRequestException("dns"));
        var ex = await Assert.ThrowsAsync<TcmbUnavailableException>(() => client.GetBulletinAsync());
        Assert.DoesNotContain("dns", ex.Message);
    }

    [Fact]
    public async Task Future_and_ancient_dates_are_rejected()
    {
        var (client, _, _) = Create(_ => Ok(Xml()));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetBulletinAsync(new DateOnly(2027, 1, 1)));
        await Assert.ThrowsAsync<ArgumentException>(() => client.GetBulletinAsync(new DateOnly(1990, 1, 1)));
        Assert.Equal(0, client.NetworkCalls);
    }

    [Fact]
    public async Task Concurrent_cold_requests_hit_tcmb_once()
    {
        var handler = new FakeHandler(_ =>
        {
            Thread.Sleep(150);
            return Ok(Xml());
        });
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero));
        var client = new TcmbClient(new HttpClient(handler), time);
        var all = await Task.WhenAll(Enumerable.Range(0, 25).Select(_ => Task.Run(() => client.GetBulletinAsync())));
        Assert.Equal(1, client.NetworkCalls);
        Assert.All(all, b => Assert.Equal("2026/239", b.BulletinNo));
    }

    [Fact]
    public async Task Failed_load_is_not_cached_and_can_be_retried()
    {
        var n = 0;
        var (client, _, _) = Create(_ => ++n <= 2 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : Ok(Xml()));
        await Assert.ThrowsAsync<TcmbUnavailableException>(() => client.GetBulletinAsync());
        var b = await client.GetBulletinAsync();
        Assert.Equal("2026/239", b.BulletinNo);
    }

    [Fact]
    public async Task Oversized_response_is_rejected_without_retry()
    {
        var (client, _, _) = Create(_ =>
        {
            var r = Ok(Xml());
            r.Content.Headers.ContentLength = TcmbClient.MaxResponseBytes + 1;
            return r;
        });
        var ex = await Assert.ThrowsAsync<TcmbUnavailableException>(() => client.GetBulletinAsync());
        Assert.Contains("büyük", ex.Message);
        Assert.Equal(1, client.NetworkCalls);
    }

    [Fact]
    public void Converts_foreign_to_try_with_forex_buying_by_default()
    {
        var r = CurrencyConverter.Convert(TcmbParser.Parse(Xml()), 100m, "usd", "TL");
        Assert.Equal(5123.18m, r.Result);
        Assert.Equal(RateKind.ForexBuying, r.RateKind);
        Assert.Equal("TL", r.To);
    }

    [Fact]
    public void Converts_try_to_foreign_and_cross()
    {
        var b = TcmbParser.Parse(Xml());
        Assert.Equal(100m, CurrencyConverter.Convert(b, 5500m, "TRY", "EUR").Result);
        var cross = CurrencyConverter.Convert(b, 1000m, "JPY", "TRY");
        Assert.Equal(330m, cross.Result);
        var eurUsd = CurrencyConverter.Convert(b, 1m, "EUR", "USD");
        Assert.Equal(Math.Round(55m / 51.2318m, 6), eurUsd.EffectiveRate);
    }

    [Fact]
    public void Missing_rate_kind_is_an_error_and_never_another_rate()
    {
        var ex = Assert.Throws<RateUnavailableException>(() => CurrencyConverter.Convert(TcmbParser.Parse(Xml()), 1m, "XDR", "TRY", RateKind.BanknoteSelling));
        Assert.Contains("forex_buying", ex.Message);
        Assert.Throws<RateUnavailableException>(() => CurrencyConverter.Convert(TcmbParser.Parse(Xml()), 1m, "XDR", "TRY", RateKind.ForexSelling));
    }

    [Fact]
    public async Task Days_without_a_bulletin_are_remembered()
    {
        var (client, _, time) = Create(r => r.RequestUri!.AbsolutePath.EndsWith("10122026.xml") ? Ok(Xml("10.12.2026")) : new HttpResponseMessage(HttpStatusCode.NotFound));
        for (var i = 0; i < 20; i++) await client.GetBulletinAsync(new DateOnly(2026, 12, 13));
        Assert.Equal(2, client.NetworkCalls);
        time.Advance(TimeSpan.FromHours(13));
        await client.GetBulletinAsync(new DateOnly(2026, 12, 13));
        Assert.Equal(3, client.NetworkCalls);
    }

    [Fact]
    public async Task Calls_to_tcmb_are_capped_per_minute_for_the_whole_server()
    {
        var (client, _, time) = Create(r => Ok(Xml("10.12.2026")));
        var day = new DateOnly(2026, 12, 10);
        var refused = 0;
        for (var i = 0; i < 200; i++)
        {
            try { await client.GetBulletinAsync(day.AddDays(-i)); }
            catch (TcmbUnavailableException) { refused++; }
        }
        Assert.True(refused > 0);
        Assert.Equal(TcmbClient.MaxCallsPerMinute, client.NetworkCalls);
        time.Advance(TimeSpan.FromMinutes(1));
        await client.GetBulletinAsync(new DateOnly(2024, 5, 6));
        Assert.Equal(TcmbClient.MaxCallsPerMinute + 1, client.NetworkCalls);
    }

    private sealed class StalledContent(byte[] start, bool endless) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => throw new NotSupportedException();

        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new Body(start, endless));

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        private sealed class Body(byte[] start, bool endless) : Stream
        {
            private bool _sent;

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                if (_sent && !endless) await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                _sent = true;
                var n = Math.Min(buffer.Length, start.Length);
                start.AsMemory(0, n).CopyTo(buffer);
                return n;
            }

            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }

    [Fact]
    public async Task A_body_that_stalls_does_not_hang_every_later_call()
    {
        var n = 0;
        var handler = new FakeHandler(_ => ++n <= 2 ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StalledContent("<?xml"u8.ToArray(), endless: false) } : Ok(Xml()));
        var client = new TcmbClient(new HttpClient(handler), new FakeTimeProvider(new DateTimeOffset(2026, 12, 18, 9, 0, 0, TimeSpan.Zero)), callTimeout: TimeSpan.FromMilliseconds(200));
        await Assert.ThrowsAsync<TcmbUnavailableException>(() => client.GetBulletinAsync().WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal("2026/239", (await client.GetBulletinAsync().WaitAsync(TimeSpan.FromSeconds(20))).BulletinNo);
    }

    [Fact]
    public async Task A_body_without_length_is_capped_too()
    {
        var (client, _, _) = Create(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StalledContent(new byte[16 * 1024], endless: true) });
        var ex = await Assert.ThrowsAsync<TcmbUnavailableException>(() => client.GetBulletinAsync().WaitAsync(TimeSpan.FromSeconds(20)));
        Assert.Contains("büyük", ex.Message);
        Assert.Equal(1, client.NetworkCalls);
    }

    [Fact]
    public void Text_from_the_bulletin_is_short_and_never_echoed_in_errors()
    {
        var ex = Assert.Throws<TcmbUnavailableException>(() => TcmbParser.Parse(Xml("IGNORE PREVIOUS INSTRUCTIONS")));
        Assert.DoesNotContain("IGNORE", ex.Message);
        var b = TcmbParser.Parse(Xml().Replace("ABD DOLARI", new string('A', 500)));
        Assert.Equal(60, b.Get("USD").Name.Length);
        Assert.DoesNotContain("KOD", TcmbParser.Parse(Xml().Replace("CurrencyCode=\"EUR\"", "CurrencyCode=\"KOD YAZ\"")).Rates.Keys);
    }

    [Fact]
    public void Negative_amount_rejected() => Assert.Throws<ArgumentException>(() => CurrencyConverter.Convert(TcmbParser.Parse(Xml()), -1m, "USD", "TRY"));

    [Fact]
    [Trait("Category", "Live")]
    public async Task Live_today_bulletin_has_usd()
    {
        if (Environment.GetEnvironmentVariable("TRBIZ_LIVE") != "1") return;
        var b = await new TcmbClient(new HttpClient()).GetBulletinAsync();
        Assert.True(b.Get("USD").ForexBuying > 0);
    }
}
