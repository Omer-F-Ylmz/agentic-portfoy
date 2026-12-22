using Avci.Audit;
using Avci.Core;
using Avci.Fetch;

namespace Avci.Tests;

/// <summary>Cases an independent reviewer built against the F2 detectors; each one was a false absence or a false claim before the fix.</summary>
public class CriticTests
{
    private const int Year = 2026;

    private static string Html(string body, string head = "", string title = "Örnek İşletme", bool desc = true) => $"""
        <!doctype html><html lang="tr"><head><meta charset="utf-8"><title>{title}</title>
        <meta name="viewport" content="width=device-width">{(desc ? "<meta name=\"description\" content=\"Örnek\">" : "")}{head}</head>
        <body><h1>Örnek</h1><p>Yıllardır mahallemizde hizmet veriyoruz. Ekibimiz deneyimli ustalardan oluşur, her müşteriye özen gösterir.
        Kaliteli malzeme, temiz ortam ve uygun fiyat ilkemizdir. Pazartesi - Cumartesi açığız, pazar günleri kapalıyız. Bu metin
        sayfanın sunucuda çizildiğini göstermek için yeterince uzundur ve başka bilgi içermez. Ayrıca hafta içi her gün
        sabah dokuzdan akşam yediye kadar açık olduğumuzu, kapımızın herkese açık olduğunu da belirtmek isteriz. Mahallenin
        en eski işletmelerinden biri olarak komşularımıza teşekkür ederiz; yıllardır bize gösterdikleri güven için minnettarız.</p>{body}</body></html>
        """;

    private static Finding F(string html, string id, string sector = "Kuaför")
    {
        var page = Fixtures.Page(new Uri("https://ornek.test/"), html);
        return new Auditor().Audit(new Business("t", "Örnek", sector), [page], Year).Get(id)!;
    }

    [Theory]
    [InlineData("analytics", "<script src=\"https://stats.wp.com/e-202652.js\"></script>")]
    [InlineData("analytics", "<script>_stq.push(['view', {blog:'1'}]);</script>")]
    [InlineData("analytics", "<script>var sc_project=123; </script><script src=\"https://www.statcounter.com/counter/counter.js\"></script>")]
    [InlineData("analytics", "<script>var _Hasync= _Hasync|| [];</script>")]
    [InlineData("analytics", "<noscript><img height=\"1\" width=\"1\" src=\"https://www.facebook.com/tr?id=123&ev=PageView\"></noscript>")]
    [InlineData("analytics", "<script src=\"https://snap.licdn.com/li.lms-analytics/insight.min.js\"></script>")]
    [InlineData("analytics", "<script src=\"https://static.tildacdn.com/js/tilda-stat-1.0.min.js\"></script>")]
    [InlineData("analytics", "<link rel=\"stylesheet\" href=\"https://assets.zyrosite.com/a.css\">")]
    [InlineData("booking", "<a href=\"https://calendar.google.com/calendar/appointments/schedules/AcZ\">Takvim</a>")]
    [InlineData("booking", "<iframe src=\"https://calendar.google.com/calendar/appointments/schedules/AcZ?gv=true\"></iframe>")]
    [InlineData("booking", "<a href=\"https://kuafor.hotelrunner.com/bv3/search\">Ara</a>")]
    [InlineData("booking", "<a href=\"/iletisim\">ONLİNE RANDEVU AL</a>")]
    [InlineData("booking", "<a href=\"/x\"><img src=\"r.png\" alt=\"Randevu Al\"></a>")]
    [InlineData("whatsapp", "<a href=\"https://wa.link/abc123\">Yaz</a>")]
    [InlineData("whatsapp", "<button onclick=\"window.open('https://wa.me/905551112233')\">Yaz</button>")]
    [InlineData("whatsapp", "<div class=\"joinchat joinchat--right\"></div>")]
    [InlineData("social", "<a href=\"https://fb.com/ornekisletme\">f</a>")]
    [InlineData("social", "<a href=\"https://fb.me/ornekisletme\">f</a>")]
    [InlineData("social", "<div class=\"fb-page\" data-href=\"https://www.facebook.com/ornekisletme\"></div>")]
    [InlineData("social", "<iframe src=\"https://www.facebook.com/plugins/page.php?href=x\"></iframe>")]
    [InlineData("social", "<iframe src=\"https://snapwidget.com/embed/123\"></iframe>")]
    [InlineData("contact", "<p>Tel: +90 (212) 555 11 22</p>")]
    [InlineData("contact", "<p>Tel: (212) 555 11 22</p>")]
    [InlineData("contact", "<p>Çağrı merkezi 444 01 23</p>")]
    [InlineData("contact", "<p>info<span>@</span>ornek.test</p>")]
    [InlineData("contact", "<form><input name=\"ad\"><input type=\"tel\" name=\"telefon\"><textarea name=\"mesaj\"></textarea></form>")]
    [InlineData("contact", "<iframe src=\"https://docs.google.com/forms/d/e/1FAIpQ/viewform?embedded=true\"></iframe>")]
    public void Reviewer_cases_are_not_absent(string id, string body) => Assert.NotEqual(Presence.Absent, F(Html(body), id).Presence);

    [Theory]
    [InlineData("<a href=\"/menu\">YEMEK LİSTESİ</a>")]
    [InlineData("<a href=\"/x\"><img src=\"m.png\" alt=\"Menü\"></a>")]
    [InlineData("<a href=\"/mutfak\">Mutfağımız</a>")]
    [InlineData("<a href=\"/rez\">MASA AYIRT</a>")]
    public void Food_reviewer_cases_are_not_absent(string body)
    {
        var html = Html(body);
        var menu = F(html, "menu-catalog", "Restoran");
        var booking = F(html, "booking", "Restoran");
        Assert.True(menu.Presence != Presence.Absent || booking.Presence != Presence.Absent);
    }

    [Theory]
    [InlineData("<button aria-label=\"Sepete ekle\"><svg></svg></button>")]
    [InlineData("<form action=\"/sepet/ekle\" method=\"post\"><button>+</button></form>")]
    [InlineData("<a href=\"https://www.etsy.com/shop/OrnekButik\">Etsy</a>")]
    [InlineData("<a href=\"https://www.amazon.com.tr/stores/Ornek/page/1\">Amazon</a>")]
    [InlineData("<a href=\"/urun/1\">HEMEN AL</a>")]
    public void Shop_reviewer_cases_are_not_absent(string body) => Assert.NotEqual(Presence.Absent, F(Html(body), "ecommerce", "Butik").Presence);

    /// <summary>Sixty-four pages written by strangers: each of these was called missing in the first run, and an offer would have said so.</summary>
    [Theory]
    [InlineData("contact", "Pastane", "<a href=\"https://api.whatsapp.com/send?phone=905550000303\"><svg></svg></a> Sipariş hattı", Presence.Present)]
    [InlineData("contact", "Pastane", "<script type=\"application/ld+json\">{\"@type\":\"Bakery\",\"telephone\":\"0212 555 01 42\"}</script>", Presence.Unknown)]
    [InlineData("menu-catalog", "Pastane", "<h3>Bugünkü tezgah</h3><ul><li>Baklava - kg 1.450 TL</li><li>Kurabiye - kg 520 TL</li><li>Yaş pasta - 780 TL</li></ul>", Presence.Present)]
    [InlineData("menu-catalog", "Lokanta", "<h3>Bugünün yemekleri</h3><ul><li>Kuru fasulye - 140 ₺<li>Tavuk sote - 160 ₺<li>Sütlaç - 80 ₺</ul>", Presence.Present)]
    [InlineData("menu-catalog", "Pastane", "<b>FİYAT LİSTEMİZ</b> (fotoğraf)<img src=\"img/x.jpg\">", Presence.Unknown)]
    [InlineData("menu-catalog", "Pastane", "<img src=\"img/fiyat-listesi-IMG_2231.jpg\">", Presence.Unknown)]
    [InlineData("menu-catalog", "Pastane", "<p>50 TL üzeri ücretsiz teslimat, 20 TL kurye</p>", Presence.Absent)]
    [InlineData("ecommerce", "Takı Mağazası", "<div itemscope itemtype=\"https://schema.org/Product\"><div itemprop=\"offers\" itemscope itemtype=\"https://schema.org/Offer\">280 TL</div></div>", Presence.Present)]
    [InlineData("ecommerce", "Takı Mağazası", "<p>Tüm ürünler Etsy mağazamızda</p>", Presence.Unknown)]
    [InlineData("booking", "Butik Otel", "<form action=\"/buchen.php\"><input type=\"date\" name=\"an\"><input type=\"date\" name=\"ab\"><button>Jetzt buchen</button></form>", Presence.Present)]
    [InlineData("booking", "Butik Otel", "<a href=\"/x\">Jetzt buchen</a>", Presence.Present)]
    [InlineData("booking", "Erkek Berberi", "<iframe src=\"https://randevu.kemalusta.example/widget\"></iframe>", Presence.Present)]
    [InlineData("booking", "Erkek Berberi", "<a href=\"/randevu\"><svg></svg></a>", Presence.Unknown)]
    [InlineData("social", "Butik Giyim", "<p>insta: butik.nehir</p>", Presence.Unknown)]
    [InlineData("social", "Butik Giyim", "<p>Bizi takip edin: @nehirbutik</p>", Presence.Unknown)]
    [InlineData("social", "Butik Giyim", "<p>bilgi@nehirbutik.example</p>", Presence.Absent)]
    public void Things_people_write_in_their_own_way_are_not_called_missing(string id, string sector, string body, Presence expected) =>
        Assert.Equal(expected, F(Html(body), id, sector).Presence);

    [Fact]
    public void Duplicate_viewport_with_width_counts() =>
        Assert.Equal(Presence.Present, F(Html("", "<meta name=\"viewport\" content=\"initial-scale=1\">").Replace("<meta name=\"viewport\" content=\"width=device-width\">", "<meta name=\"viewport\" content=\"initial-scale=1\"><meta name=\"viewport\" content=\"width=device-width\">"), "mobile").Presence);

    [Fact]
    public void Empty_then_filled_description_counts() =>
        Assert.Equal(Presence.Present, F(Html("", "<meta name=\"description\" content=\"\"><meta name=\"description\" content=\"Gerçek açıklama\">", desc: false), "seo-basics").Presence);

    [Theory]
    [InlineData("{\"@context\":\"https://schema.org\",\"@type\":\"WebPage\",\"mainEntity\":{\"@type\":\"HairSalon\",\"name\":\"x\"}}")]
    [InlineData("{\"@type\":\"ExerciseGym\",\"name\":\"x\"}")]
    [InlineData("{\"@type\":\"Pharmacy\",\"name\":\"x\"}")]
    [InlineData("{\"@type\":\"Corporation\",\"name\":\"x\"}")]
    public void Nested_and_extra_schema_types_count(string json) =>
        Assert.Equal(Presence.Present, F(Html($"<script type=\"application/ld+json\">{json}</script>"), "local-schema").Presence);

    [Theory]
    [InlineData("{\"@type\":\"Bakery\",\"name\":\"x\",}")]
    [InlineData("{\"@type\":\"Bakery\" \"name\":\"x\"}")]
    [InlineData("/* işletme */ {\"@type\":\"Bakery\"}")]
    public void Structured_data_a_search_engine_cannot_read_is_neither_there_nor_missing(string json) =>
        Assert.Equal(Presence.Unknown, F(Html($"<script type=\"application/ld+json\">{json}</script>"), "local-schema").Presence);

    [Fact]
    public void Microdata_type_with_trailing_slash_counts() =>
        Assert.Equal(Presence.Present, F(Html("<div itemscope itemtype=\"https://schema.org/LocalBusiness/\">x</div>"), "local-schema").Presence);

    [Fact]
    public void GetFullYear_in_any_inline_script_blocks_old_copyright_claim() =>
        Assert.NotEqual(Presence.Absent, F(Html("<script>var a=1;</script><footer>© 2019 Örnek <span id=y></span></footer><script>document.getElementById('y').textContent=new Date().getFullYear();</script>"), "freshness").Presence);

    [Fact]
    public void Time_element_with_newer_year_blocks_old_copyright_claim() =>
        Assert.NotEqual(Presence.Absent, F(Html("<time datetime=\"2026-03-01\">1 Mart</time><footer>© 2019 Örnek</footer>"), "freshness").Presence);

    [Theory]
    [InlineData("Çok Yakında!")]
    [InlineData("SİTEMİZ BAKIM MODUNDA")]
    [InlineData("Bakımdayız")]
    [InlineData("Web sitemiz hazırlanmaktadır")]
    [InlineData("Bu alan adı Natro tarafından tescil edilmiştir")]
    public void Short_holding_pages_are_maintenance(string text)
    {
        var html = $"<!doctype html><html lang=\"tr\"><head><title>{text}</title></head><body><h1>{text}</h1></body></html>";
        Assert.Equal(Presence.Present, F(html, Auditor.MaintenanceId).Presence);
    }

    [Theory]
    [InlineData("<p>Projemiz yapım aşamasında; teslim 2027.</p>")]
    [InlineData("<p>Klima bakım çalışması hizmeti veriyoruz.</p>")]
    [InlineData("<p>Kadıköy şubemiz çok yakında açılıyor!</p>")]
    [InlineData("<span class=\"badge\">Coming soon</span>")]
    public void Real_pages_mentioning_soon_are_not_maintenance(string body) =>
        Assert.Equal(Presence.Absent, F(Html(body), Auditor.MaintenanceId).Presence);

    [Theory]
    [InlineData("analytics", "<p>GTM-500XYZ kodunu nasıl kurarsınız? G-ABC123 ölçüm kimliği yazımız.</p>")]
    [InlineData("analytics", "<img src=\"https://static.wixstatic.com/media/a.jpg\">")]
    [InlineData("ecommerce", "<a href=\"https://wa.me/905551112233\">SATIN AL</a>")]
    [InlineData("ecommerce", "<p>Blogumuzda Ticimax ile WooCommerce'i karşılaştırdık.</p>")]
    public void Prose_and_chat_links_are_not_proof(string id, string body) =>
        Assert.NotEqual(Presence.Present, F(Html(body), id, id == "ecommerce" ? "Butik" : "Kuaför").Presence);

    [Fact]
    public void Long_page_mentioning_maintenance_mode_in_an_article_is_not_maintenance()
    {
        var article = string.Concat(Enumerable.Repeat("<p>Klimanızın kumandasındaki bakım modu filtre temizliği sonrası sıfırlanır; servisimiz her ay yüzlerce cihazı yerinde kontrol eder.</p>", 30));
        Assert.Equal(Presence.Absent, F(Html(article), Auditor.MaintenanceId).Presence);
    }

    [Theory]
    [InlineData("https://ornek.com.tr/", "https://www.ornek.com.tr/tr", false)]
    [InlineData("http://ornek.com/", "https://ornek.com/", false)]
    [InlineData("https://ornek.com/en", "https://ornek.com/en", false)]
    [InlineData("https://ornek.com/", "https://magaza.ornek.com/", false)]
    [InlineData("http://avukat.com/", "https://services.baska-ajans.com/", true)]
    [InlineData("https://ornek.com.tr/", "https://baska.com.tr/", true)]
    [InlineData("https://www.platform.com/en/venues/ceres", "https://www.platform.com/en/istanbul/venues/ceres", true)]
    [InlineData("https://www.pazar.com.tr/magaza-adi.html", "https://www.pazar.com.tr/magaza-adi.html", true)]
    [InlineData("https://zincir.com.tr/ofisler/istanbul/acibadem", "https://zincir.com.tr/ofisler/istanbul/acibadem", true)]
    public void Absences_are_only_claimed_on_the_business_own_home_page(string requested, string final, bool blocked)
    {
        var html = Html("");
        var snap = new PageSnapshot(new Uri(requested), new Uri(final), 200, "text/html", new Dictionary<string, string>(), html, [], TimeSpan.Zero, html.Length, false);
        var report = new Auditor().Audit(new Business("t", "Örnek", "Kuaför"), [HtmlPage.Parse(snap)], Year);
        Assert.Equal(blocked, report.Blocker is not null);
        if (blocked) Assert.DoesNotContain(report.Findings, f => f.Presence == Presence.Absent && f.Detector != Auditor.MaintenanceId);
        else Assert.Contains(report.Findings, f => f.Presence == Presence.Absent && f.Detector == "whatsapp");
    }

    [Theory]
    [InlineData("<div class=\"bar\">2000 TL Üzeri Kargo Bedava! WHATSAPP +905334159738</div>", Presence.Present)]
    [InlineData("<p>Sipariş için WhatsApp hattımız: 0532 111 22 33</p>", Presence.Present)]
    [InlineData("<style>.whatsappOrder { display:flex }</style>", Presence.Unknown)]
    [InlineData("<p>WhatsApp üzerinden de ulaşabilirsiniz.</p>", Presence.Unknown)]
    public void Whatsapp_mentioned_without_a_link_is_never_claimed_absent(string body, Presence expected) =>
        Assert.Equal(expected, F(Html(body), "whatsapp").Presence);

    [Theory]
    [InlineData("<p>Bizi Instagram'da takip edin!</p>", Presence.Unknown)]
    [InlineData("<a href=\"https://www.facebook.com/sharer/sharer.php?u=x\">Facebook'ta paylaş</a>", Presence.Absent)]
    [InlineData("<script src=\"https://connect.facebook.net/en_US/fbevents.js\"></script>", Presence.Absent)]
    public void Social_mentioned_in_text_without_any_link_is_unknown(string body, Presence expected) =>
        Assert.Equal(expected, F(Html(body), "social").Presence);

    [Fact]
    public void Comment_form_is_not_a_contact_form() =>
        Assert.Equal(Presence.Absent, F(Html("<form id=\"commentform\" action=\"/wp-comments-post.php\"><input type=\"email\" name=\"email\"><textarea name=\"comment\"></textarea></form>"), "contact").Presence);

    [Fact]
    public void Order_wording_at_a_hairdresser_is_not_booking() =>
        Assert.NotEqual(Presence.Present, F(Html("<a href=\"/urun\">Sipariş ver</a>"), "booking").Presence);
}
