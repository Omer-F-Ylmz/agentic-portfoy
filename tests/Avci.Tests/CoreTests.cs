using System.Diagnostics;
using System.Net;
using Avci.Core;
using Avci.Fetch;

namespace Avci.Tests;

public class SectorTests
{
    [Theory]
    [InlineData("Bayan Kuaförü", SectorKind.Beauty)]
    [InlineData("BERBER", SectorKind.Beauty)]
    [InlineData("Güzellik Salonu", SectorKind.Beauty)]
    [InlineData("Diş Kliniği", SectorKind.Health)]
    [InlineData("Veteriner", SectorKind.Health)]
    [InlineData("Pastane & Fırın", SectorKind.Food)]
    [InlineData("Kafe", SectorKind.Food)]
    [InlineData("Tesbih Mağazası", SectorKind.Retail)]
    [InlineData("Fotoğraf Stüdyosu", SectorKind.Service)]
    [InlineData("Oto Lastik", SectorKind.Automotive)]
    [InlineData("Butik Otel", SectorKind.Lodging)]
    [InlineData("Otel", SectorKind.Lodging)]
    [InlineData("", SectorKind.Unknown)]
    [InlineData(null, SectorKind.Unknown)]
    [InlineData("Uzay ajansı", SectorKind.Unknown)]
    [InlineData("Diş", SectorKind.Health)]
    [InlineData("Diş Hekimi", SectorKind.Health)]
    [InlineData("Dış Cephe Kaplama", SectorKind.Unknown)]
    [InlineData("Dış Ticaret", SectorKind.Unknown)]
    [InlineData("Dış Giyim Mağazası", SectorKind.Retail)]
    [InlineData("SPA", SectorKind.Beauty)]
    [InlineData("Otobüs firması", SectorKind.Unknown)]
    [InlineData("Oto Yıkama", SectorKind.Automotive)]
    public void Classifies_sectors_by_word_start(string? sector, SectorKind expected) => Assert.Equal(expected, Sectors.Classify(sector));

    [Fact]
    public void Folds_turkish_letters() => Assert.Equal("cagsiogu istanbul", Sectors.Fold("ÇAĞŞIÖĞÜ İstanbul"));

    [Fact]
    public void Sector_needs_are_scoped()
    {
        Assert.True(Sectors.NeedsBooking(SectorKind.Beauty));
        Assert.False(Sectors.NeedsBooking(SectorKind.Retail));
        Assert.True(Sectors.NeedsMenu(SectorKind.Food));
        Assert.False(Sectors.NeedsMenu(SectorKind.Health));
        Assert.True(Sectors.NeedsShop(SectorKind.Retail));
        Assert.False(Sectors.NeedsShop(SectorKind.Food));
    }
}

public class SuppressionTests
{
    [Theory]
    [InlineData("https://www.Ornek.com.tr/iletisim", "ornek.com.tr")]
    [InlineData("ornek.com.tr", "ornek.com.tr")]
    [InlineData("http://WWW.ornek.com.", "ornek.com")]
    [InlineData("", null)]
    [InlineData("   ", null)]
    public void Normalizes_hosts(string input, string? expected) => Assert.Equal(expected, SuppressionList.NormalizeHost(input));

    [Fact]
    public void Idn_hosts_are_punycoded() => Assert.StartsWith("xn--", SuppressionList.NormalizeHost("https://çiçekçi.com"), StringComparison.Ordinal);

    [Fact]
    public void Matches_businesses_and_emails()
    {
        var s = new SuppressionList();
        s.Add("www.ornek.com");
        s.Add("Info@Baska.com ");
        Assert.True(s.Contains(new Business("1", "Örnek", "kafe", Website: "https://ornek.com/menu")));
        Assert.False(s.Contains(new Business("2", "Diğer", "kafe", Website: "https://ornek2.com")));
        Assert.False(s.Contains(new Business("3", "Sitesiz", "kafe")));
        Assert.True(s.ContainsEmail("info@baska.com"));
        Assert.Equal(2, s.Count);
    }

    [Fact]
    public void Loads_file_and_skips_comments()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(path, ["# ret listesi", "", "ornek.com", "a@b.com"]);
            var s = SuppressionList.Load(path);
            Assert.Equal(2, s.Count);
            Assert.Equal(0, SuppressionList.Load(path + ".yok").Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Finding_claimable_needs_evidence_and_known_presence()
    {
        var ev = new[] { new Evidence(EvidenceKind.Selector, "https://a.com", "<meta name=viewport>") };
        Assert.True(new Finding("mobile", Presence.Present, ev).IsClaimable);
        Assert.False(new Finding("mobile", Presence.Unknown, ev).IsClaimable);
        Assert.False(new Finding("mobile", Presence.Absent, []).IsClaimable);
    }
}

public class IpPolicyTests
{
    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("1.1.1.1", true)]
    [InlineData("172.32.0.1", true)]
    [InlineData("100.128.0.1", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("127.10.0.1", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("172.16.0.1", false)]
    [InlineData("172.31.255.255", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("100.64.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("198.18.0.1", false)]
    [InlineData("192.0.2.5", false)]
    [InlineData("::1", false)]
    [InlineData("::", false)]
    [InlineData("fc00::1", false)]
    [InlineData("fd12:3456::1", false)]
    [InlineData("fe80::1", false)]
    [InlineData("ff02::1", false)]
    [InlineData("::ffff:10.0.0.1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("::ffff:8.8.8.8", true)]
    [InlineData("2001:db8::1", false)]
    [InlineData("64:ff9b::a00:1", false)]
    [InlineData("64:ff9b::808:808", true)]
    [InlineData("2002:a00:1::", false)]
    [InlineData("2002:808:808::", true)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("::127.0.0.1", false)]
    [InlineData("2001::1", false)]
    [InlineData("2001:0:a00:1::1", false)]
    [InlineData("2001:20::1", false)]
    [InlineData("3fff::1", false)]
    [InlineData("64:ff9b:1::808:808", false)]
    [InlineData("64:ff9b::1:0:808:808", false)]
    [InlineData("2001:4860:4860::8888", true)]
    public void Only_public_unicast_passes(string address, bool expected) => Assert.Equal(expected, IpPolicy.IsPublic(IPAddress.Parse(address)));
}

public class RobotsTests
{
    private const string Txt = """
        # yorum
        User-agent: *
        Disallow: /admin
        Disallow: /*.pdf$
        Allow: /admin/public
        Crawl-delay: 3

        User-agent: AvciBot
        User-Agent: diger
        Disallow: /ozel/
        Allow: /ozel/acik
        Disallow: /sepet*odeme
        """;

    private static bool Allowed(string robots, string path, string token = "AvciBot") =>
        RobotsTxt.Parse(robots, token).IsAllowed(new Uri("https://ornek.com" + path));

    [Theory]
    [InlineData("/", true)]
    [InlineData("/admin", true)]
    [InlineData("/ozel/x", false)]
    [InlineData("/ozel/acik/sayfa", true)]
    [InlineData("/sepet/2/odeme", false)]
    [InlineData("/sepet", true)]
    [InlineData("/robots.txt", true)]
    public void Specific_group_wins_over_star(string path, bool expected) => Assert.Equal(expected, Allowed(Txt, path));

    [Theory]
    [InlineData("/admin/x", false)]
    [InlineData("/admin/public/x", true)]
    [InlineData("/dosya.pdf", false)]
    [InlineData("/dosya.pdf?v=1", true)]
    [InlineData("/ozel/x", true)]
    public void Star_group_applies_to_others(string path, bool expected) => Assert.Equal(expected, Allowed(Txt, path, "BaskaBot"));

    [Fact]
    public void Crawl_delay_is_read_from_matching_group()
    {
        Assert.Equal(TimeSpan.FromSeconds(3), RobotsTxt.Parse(Txt, "BaskaBot").CrawlDelay);
        Assert.Null(RobotsTxt.Parse(Txt, "AvciBot").CrawlDelay);
    }

    [Fact]
    public void Empty_disallow_allows_everything() => Assert.True(Allowed("User-agent: *\nDisallow:\n", "/her/sey"));

    [Fact]
    public void Disallow_root_blocks_everything() => Assert.False(Allowed("user-agent: *\ndisallow: /\n", "/a"));

    [Fact]
    public void Equal_length_tie_goes_to_allow() => Assert.True(Allowed("User-agent: *\nDisallow: /a\nAllow: /a\n", "/a"));

    [Fact]
    public void Percent_encoding_is_compared_normalized() => Assert.False(Allowed("User-agent: *\nDisallow: /%c3%a7ay\n", "/%C3%A7ay"));

    [Fact]
    public void Pathological_patterns_are_linear()
    {
        var robots = "User-agent: *\nDisallow: /" + string.Concat(Enumerable.Repeat("*a", 200)) + "b\n";
        var path = "/" + new string('a', 4000);
        var sw = Stopwatch.StartNew();
        Assert.True(Allowed(robots, path));
        Assert.True(sw.ElapsedMilliseconds < 500, sw.ElapsedMilliseconds + " ms");
    }

    [Theory]
    [InlineData("/x*", "/xyz", true)]
    [InlineData("/x$", "/x", true)]
    [InlineData("/x$", "/xy", false)]
    [InlineData("/*/z", "/a/b/z", true)]
    [InlineData("/a*b$", "/aXXb", true)]
    [InlineData("/a*b$", "/aXXbc", false)]
    public void Wildcards(string pattern, string path, bool expected) => Assert.Equal(expected, RobotsTxt.Matches(pattern, path));
}

public class HtmlPageTests
{
    private const string Html = """
        <!doctype html>
        <html lang="tr">
        <head>
          <title>  Örnek   Kuaför </title>
          <base href="https://ornek.com/sub/">
          <meta name="description" content=" Kadıköy'de kuaför ">
          <meta property="og:title" content="Örnek">
          <script src="https://www.googletagmanager.com/gtag/js?id=G-1"></script>
          <script>window.dataLayer=[];</script>
          <script type="application/ld+json">{"@type":"HairSalon","name":"Örnek"}</script>
          <script type="application/ld+json">{ bozuk json</script>
          <style>.gizli{}</style>
        </head>
        <body>
          <h1>Merhaba</h1>
          <a href="iletisim">İletişim</a>
          <a href="https://wa.me/905551112233">WhatsApp</a>
          <a href="javascript:alert(1)">kötü</a>
          <a href="mailto:info@ornek.com">Yaz</a>
          <noscript>js yok</noscript>
          <p>Randevu   için   arayın</p>
        </body>
        </html>
        """;

    private static HtmlPage Page() => HtmlPage.Parse(new PageSnapshot(new Uri("https://ornek.com/"), new Uri("https://ornek.com/"), 200, "text/html",
        new Dictionary<string, string>(), Html, [], TimeSpan.Zero, Html.Length, false));

    [Fact]
    public void Extracts_basic_fields()
    {
        var p = Page();
        Assert.Equal("Örnek Kuaför", p.Title);
        Assert.Equal("tr", p.Lang);
        Assert.Equal("Kadıköy'de kuaför", p.Meta("description"));
        Assert.Equal("Örnek", p.Meta("og:title"));
        Assert.Null(p.Meta("keywords"));
    }

    [Fact]
    public void Resolves_links_against_base_and_drops_javascript()
    {
        var p = Page();
        Assert.Contains(p.Links, l => l.Url.ToString() == "https://ornek.com/sub/iletisim");
        Assert.Contains(p.Links, l => l.Url.Host == "wa.me");
        Assert.Contains(p.Links, l => l.Url.Scheme == "mailto");
        Assert.DoesNotContain(p.Links, l => l.Text == "kötü");
    }

    [Fact]
    public void Separates_scripts_and_json_ld()
    {
        var p = Page();
        Assert.Single(p.ScriptSources);
        Assert.Contains(p.InlineScripts, s => s.Contains("dataLayer", StringComparison.Ordinal));
        var ld = Assert.Single(p.JsonLd);
        Assert.Equal("HairSalon", ld.GetProperty("@type").GetString());
    }

    [Fact]
    public void Visible_text_excludes_scripts_styles_and_noscript()
    {
        var p = Page();
        Assert.Contains("Randevu için arayın", p.VisibleText, StringComparison.Ordinal);
        Assert.DoesNotContain("dataLayer", p.VisibleText, StringComparison.Ordinal);
        Assert.DoesNotContain(".gizli", p.VisibleText, StringComparison.Ordinal);
        Assert.DoesNotContain("js yok", p.VisibleText, StringComparison.Ordinal);
    }

    [Fact]
    public void Snippet_returns_short_outer_html_or_null()
    {
        var p = Page();
        Assert.StartsWith("<h1>", p.Snippet("h1"), StringComparison.Ordinal);
        Assert.Null(p.Snippet("table"));
        Assert.Null(p.Snippet("[[bozuk"));
    }
}
