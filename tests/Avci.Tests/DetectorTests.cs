using Avci.Audit;
using Avci.Core;
using Avci.Fetch;

namespace Avci.Tests;

public class DetectorTests
{
    private const int Year = 2026;

    private static string Html(string body, string head = "") => $"""
        <!doctype html><html lang="tr"><head><meta charset="utf-8"><title>Örnek İşletme</title>
        <meta name="viewport" content="width=device-width"><meta name="description" content="Örnek">{head}</head>
        <body><h1>Örnek</h1><p>Yıllardır mahallemizde hizmet veriyoruz. Ekibimiz deneyimli ustalardan oluşur, her müşteriye özen gösterir.
        Kaliteli malzeme, temiz ortam ve uygun fiyat ilkemizdir. Pazartesi - Cumartesi açığız, pazar günleri kapalıyız. Bu metin
        sayfanın sunucuda çizildiğini göstermek için yeterince uzundur ve hiçbir iletişim bilgisi içermez.</p>{body}</body></html>
        """;

    private static AuditReport Run(string html, string sector = "Kuaför", int status = 200, bool truncated = false, string url = "https://ornek.test/", params (string Url, string Html)[] inner)
    {
        var pages = new List<HtmlPage> { Fixtures.Page(new Uri(url), html, status, truncated) };
        pages.AddRange(inner.Select(i => Fixtures.Page(new Uri(i.Url), i.Html)));
        return new Auditor().Audit(new Business("t", "Örnek", sector), pages, Year);
    }

    private static Presence P(AuditReport r, string id) => r.Get(id)!.Presence;

    [Theory]
    [InlineData("<noscript><iframe src=\"https://www.googletagmanager.com/ns.html?id=GTM-ABC1234\"></iframe></noscript>")]
    [InlineData("<script async src=\"https://www.googletagmanager.com/gtag/js?id=AW-123456789\"></script>")]
    [InlineData("<script src=\"https://www.google-analytics.com/analytics.js\"></script>")]
    [InlineData("<script defer src=\"https://static.cloudflareinsights.com/beacon.min.js/vcd15cbe\" data-cf-beacon='{\"token\":\"x\"}'></script>")]
    [InlineData("<script src=\"/_vercel/insights/script.js\" defer></script>")]
    [InlineData("<script async src=\"https://olcum.ornek.test/gtm.js?id=GTM-XYZ9876\"></script>")]
    [InlineData("<script type=\"rocketlazyloadscript\">(function(c){c.clarity=c.clarity||function(){};c.clarity('set','x','y');})(window);</script>")]
    [InlineData("<script type=\"text/plain\" data-cookieconsent=\"statistics\">ym(12345678, 'init', {});</script>")]
    [InlineData("<script>var _paq = window._paq = window._paq || []; _paq.push(['trackPageView']);</script>")]
    [InlineData("<script src=\"https://static.parastorage.com/services/wix-thunderbolt/dist/main.js\"></script>")]
    public void Analytics_is_found_however_it_is_loaded(string snippet) => Assert.Equal(Presence.Present, P(Run(Html(snippet)), "analytics"));

    [Fact]
    public void Writing_about_analytics_is_not_analytics() =>
        Assert.Equal(Presence.Absent, P(Run(Html("<p>Google Analytics ve Meta Pixel hakkında yazımız.</p>")), "analytics"));

    [Theory]
    [InlineData("<p>Bize ulaşın: 444 1 234</p>")]
    [InlineData("<p>Çağrı merkezi 0850 123 45 67</p>")]
    [InlineData("<p>+90 (212) 555 11 22</p>")]
    [InlineData("<p>0532-111-2233</p>")]
    [InlineData("<p>bilgi(at)ornek.test</p>")]
    [InlineData("<a href=\"/cdn-cgi/l/email-protection#abc\">[email&#160;protected]</a>")]
    [InlineData("<a href=\"tel:02165551122\">Ara</a>")]
    public void Contact_is_found_in_many_forms(string snippet) => Assert.Equal(Presence.Present, P(Run(Html(snippet)), "contact"));

    [Fact]
    public void Opening_hours_are_not_a_phone_number() => Assert.Equal(Presence.Absent, P(Run(Html("<p>09:00 - 20:00 arası açığız, 2019'dan beri.</p>")), "contact"));

    [Fact]
    public void Contact_on_an_inner_page_counts()
    {
        var r = Run(Html("<a href=\"/iletisim\">İletişim</a>"), inner: ("https://ornek.test/iletisim", Html("<a href=\"tel:+902125551122\">Ara</a>")));
        Assert.Equal(Presence.Present, P(r, "contact"));
        Assert.Contains("iletisim", r.Get("contact")!.Evidence[0].Url, StringComparison.Ordinal);
    }

    [Fact]
    public void Absence_needs_every_page_complete()
    {
        var r = Run(Html(""), inner: ("https://ornek.test/iletisim", Html("")));
        Assert.Equal(Presence.Absent, P(r, "contact"));
        var pages = new List<HtmlPage> { Fixtures.Page(new Uri("https://ornek.test/"), Html("")), Fixtures.Page(new Uri("https://ornek.test/iletisim"), Html(""), truncated: true) };
        var gated = new Auditor().Audit(new Business("t", "Örnek", "Kuaför"), pages, Year);
        Assert.Equal(Presence.Unknown, P(gated, "contact"));
        Assert.Equal("bir iç sayfa eksik yüklendi", gated.Get("contact")!.Note);
    }

    [Theory]
    [InlineData("https://web.whatsapp.com/send?phone=905321112233")]
    [InlineData("whatsapp://send?phone=905321112233")]
    [InlineData("https://wa.me/905321112233")]
    public void WhatsApp_links_are_found(string href) => Assert.Equal(Presence.Present, P(Run(Html($"<a href=\"{href}\">WA</a>")), "whatsapp"));

    [Theory]
    [InlineData("<a href=\"https://www.instagram.com/p/C1abc/\">gönderi</a>", Presence.Present)]
    [InlineData("<a href=\"https://www.facebook.com/sharer/sharer.php?u=x\">paylaş</a>", Presence.Absent)]
    [InlineData("<a href=\"https://instagram.com\">ig</a>", Presence.Absent)]
    [InlineData("<a href=\"https://x.com/intent/post?text=a\">x</a>", Presence.Absent)]
    public void Social_links_must_point_to_an_account(string snippet, Presence expected) => Assert.Equal(expected, P(Run(Html(snippet)), "social"));

    [Theory]
    [InlineData("<a href=\"/urunlerimiz\">Ürünlerimiz</a>")]
    [InlineData("<a href=\"/pastalar\">Pastalarımız</a>")]
    [InlineData("<a href=\"/fiyatlar\">Fiyatlar</a>")]
    [InlineData("<a href=\"/menu.pdf\">PDF</a>")]
    public void Food_catalogue_pages_count_as_menu(string snippet) => Assert.Equal(Presence.Present, P(Run(Html(snippet), "Pastane"), "menu-catalog"));

    [Fact]
    public void Anchor_only_menu_link_needs_a_real_section()
    {
        Assert.Equal(Presence.Absent, P(Run(Html("<a href=\"#\">Menü</a>"), "Kafe"), "menu-catalog"));
        Assert.Equal(Presence.Present, P(Run(Html("<a href=\"#menu\">Menü</a><h2 id=\"menu\">Menümüz</h2><ul><li>Çay 20 TL</li><li>Kahve 60 TL</li><li>Tost 90 TL</li></ul>"), "Kafe"), "menu-catalog"));
    }

    [Fact]
    public void Sector_scoped_detectors_do_not_run_elsewhere()
    {
        var r = Run(Html(""), "Muhasebe Bürosu");
        Assert.Null(r.Get("booking"));
        Assert.Null(r.Get("menu-catalog"));
        Assert.Null(r.Get("ecommerce"));
        Assert.NotNull(r.Get("analytics"));
        Assert.Null(Run(Html(""), "Kuaför").Get("ecommerce"));
    }

    [Theory]
    [InlineData("<a href=\"https://wa.me/905321112233?text=randevu\">Randevu Al</a>", Presence.Present)]
    [InlineData("<a href=\"tel:+902165551122\">Rezervasyon yap</a>", Presence.Unknown)]
    [InlineData("<p>Randevu için arayın.</p>", Presence.Unknown)]
    [InlineData("<button>Book now</button>", Presence.Present)]
    [InlineData("<script src=\"https://widget.booksy.com/widget.js\"></script>", Presence.Present)]
    [InlineData("", Presence.Absent)]
    public void Booking_claims_are_conservative(string snippet, Presence expected) => Assert.Equal(expected, P(Run(Html(snippet)), "booking"));

    [Fact]
    public void Old_copyright_with_newer_content_is_not_called_stale()
    {
        Assert.Equal(Presence.Absent, P(Run(Html("<footer>© 2019 Tüm hakları saklıdır</footer>")), "freshness"));
        Assert.Equal(Presence.Unknown, P(Run(Html("<p>Aralık 2025 kampanyası</p><footer>© 2019</footer>")), "freshness"));
        Assert.Equal(Presence.Present, P(Run(Html("<footer>Copyright 2010-2026</footer>")), "freshness"));
        Assert.Equal(Presence.Unknown, P(Run(Html("<footer>© 2031</footer>")), "freshness"));
    }

    [Theory]
    [InlineData("<title>Çok yakında hizmetinizdeyiz</title>", "")]
    [InlineData("", "<h1>Index of /</h1><ul><li>cgi-bin/</li></ul>")]
    [InlineData("", "<h1>Hesap askıya alındı</h1>")]
    public void Maintenance_pages_drop_every_absence(string head, string body)
    {
        var html = $"<!doctype html><html><head>{head}</head><body>{body}</body></html>";
        var r = Run(html);
        Assert.True(r.Maintenance);
        Assert.Equal(Presence.Present, P(r, "maintenance"));
        Assert.DoesNotContain(r.Findings, f => f.Detector != "maintenance" && f.Presence == Presence.Absent);
    }

    [Fact]
    public void Coming_soon_in_a_long_real_page_is_not_maintenance()
    {
        var long_ = string.Concat(Enumerable.Repeat("<p>Ürünlerimiz ve hizmetlerimiz hakkında ayrıntılı bilgi, fiyatlar ve kampanyalar burada.</p>", 40));
        var r = Run(Html("<p>Yeni şubemiz çok yakında hizmetinizde!</p>" + long_));
        Assert.False(r.Maintenance);
        Assert.Equal(Presence.Absent, P(r, "contact"));
    }

    [Fact]
    public void Client_rendered_shell_cannot_prove_absence_of_script_content()
    {
        var html = "<!doctype html><html><head><title>Uygulama</title><meta name=\"viewport\" content=\"width=device-width\"></head><body><div id=\"app\"></div><script src=\"/js/app.3f2.js\"></script></body></html>";
        var r = Run(html);
        Assert.True(r.ClientRendered);
        Assert.Equal(Presence.Unknown, P(r, "analytics"));
        Assert.Equal(Presence.Unknown, P(r, "contact"));
        Assert.Equal(Presence.Present, P(r, "mobile"));
        Assert.Equal(Presence.Absent, P(r, "local-schema"));
        var rendered = new Auditor().Audit(new Business("t", "Örnek", "Kuaför"), [Fixtures.Page(new Uri("https://ornek.test/"), html.Replace("<div id=\"app\">", "<div id=\"app\">Mahallenizin kuaförüne hoş geldiniz", StringComparison.Ordinal))], Year, rendered: true);
        Assert.Equal(Presence.Absent, P(rendered, "contact"));
        Assert.Equal(Presence.Unknown, P(new Auditor().Audit(new Business("t", "Örnek", "Kuaför"), [Fixtures.Page(new Uri("https://ornek.test/"), html)], Year, rendered: true), "contact"));
    }

    [Fact]
    public void Non_success_home_page_yields_nothing_claimable()
    {
        var r = Run(Html("<a href=\"tel:1\">x</a>"), status: 500);
        Assert.Empty(r.Claimable);
        Assert.Equal("ana sayfa HTTP 500", r.Blocker);
        Assert.False(r.Maintenance);
    }

    [Fact]
    public void Truncated_home_keeps_presence_but_drops_absence()
    {
        var r = Run(Html("<a href=\"tel:+902165551122\">Ara</a>"), truncated: true);
        Assert.Equal(Presence.Present, P(r, "contact"));
        Assert.Equal(Presence.Unknown, P(r, "analytics"));
        Assert.Equal("ana sayfa kesildi", r.Get("analytics")!.Note);
    }

    [Fact]
    public void Http_site_is_flagged_with_evidence()
    {
        var r = Run(Html(""), url: "http://ornek.test/");
        var f = r.Get("https")!;
        Assert.Equal(Presence.Absent, f.Presence);
        Assert.Contains("http://ornek.test/", f.Evidence[0].Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void Seo_and_schema_variants()
    {
        var noDesc = Html("").Replace("<meta name=\"description\" content=\"Örnek\">", "<meta property=\"og:description\" content=\"x\">", StringComparison.Ordinal);
        Assert.Equal(Presence.Absent, P(Run(noDesc), "seo-basics"));
        Assert.Equal(Presence.Present, P(Run(Html("", "<script type=\"application/ld+json\">[{\"@type\":\"https://schema.org/Dentist\"}]</script>")), "local-schema"));
        Assert.Equal(Presence.Present, P(Run(Html("<div itemscope itemtype=\"http://schema.org/HairSalon\"></div>")), "local-schema"));
        Assert.Equal(Presence.Absent, P(Run(Html("", "<script type=\"application/ld+json\">{\"@type\":\"WebPage\"}</script>")), "local-schema"));
    }

    [Theory]
    [InlineData("<html></html>")]
    [InlineData("merhaba")]
    [InlineData("<html><head><title>Usta Döner</title></head><body>  </body></html>")]
    public void An_empty_page_proves_nothing(string html)
    {
        var r = Run(html);
        Assert.DoesNotContain(r.Findings, f => f.Detector != Auditor.MaintenanceId && f.Presence == Presence.Absent);
        Assert.Equal("sayfa boş geldi, okunacak içerik yok", r.Blocker);
    }

    [Fact]
    public void Viewport_without_width_is_not_mobile_ready()
    {
        var html = Html("").Replace("width=device-width", "initial-scale=1", StringComparison.Ordinal);
        Assert.Equal(Presence.Absent, P(Run(html), "mobile"));
    }

    [Fact]
    public void Heavy_pages_are_measured_not_guessed()
    {
        var heavy = Html(string.Concat(Enumerable.Range(0, 85).Select(i => $"<script src=\"/j{i}.js\"></script>")));
        Assert.Equal(Presence.Absent, P(Run(heavy), "performance"));
        Assert.Equal(Presence.Present, P(Run(Html("")), "performance"));
        Assert.Equal(Presence.Unknown, P(Run(Html(string.Concat(Enumerable.Range(0, 50).Select(i => $"<script src=\"/j{i}.js\"></script>")))), "performance"));
    }

    [Fact]
    public void Ecommerce_signals()
    {
        Assert.Equal(Presence.Present, P(Run(Html("<a href=\"https://www.shopier.com/ShowProductNew/products.php?id=1\">Satın al</a>"), "Butik"), "ecommerce"));
        Assert.Equal(Presence.Present, P(Run(Html("<input type=\"submit\" value=\"Sepete ekle\">"), "Giyim Mağazası"), "ecommerce"));
        Assert.Equal(Presence.Absent, P(Run(Html("<p>Mağazamızı ziyaret edin.</p>"), "Giyim Mağazası"), "ecommerce"));
    }

    [Fact]
    public void Gate_turns_evidence_free_claims_into_unknown()
    {
        var auditor = new Auditor([new BareDetector(Presence.Absent), new BareDetector(Presence.Present, "b")]);
        var r = auditor.Audit(new Business("t", "x", "Kuaför"), [Fixtures.Page(new Uri("https://ornek.test/"), Html(""))], Year);
        Assert.All(r.Findings, f => Assert.Equal(Presence.Unknown, f.Presence));
    }

    [Fact]
    public void Empty_page_list_is_reported()
    {
        var r = new Auditor().Audit(new Business("t", "x", "Kuaför"), [], Year);
        Assert.Equal("sayfa yok", r.Blocker);
        Assert.Empty(r.Findings);
    }

    private sealed class BareDetector(Presence presence, string id = "a") : IDetector
    {
        public string Id => id;
        public bool ScriptSensitive => false;
        public bool AppliesTo(SectorKind sector) => true;
        public Finding Detect(AuditInput input) => new(Id, presence, []);
    }
}
