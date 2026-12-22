"""Generates bench/avci-sites: synthetic business sites with hand-labelled truth for the AVCI.NET detectors.

Each site is described by features; the truth for each detector is what a careful human would conclude from the page
as served (static HTML), including the cases where the honest answer is "cannot tell" (Unknown). Run:
    python tools/avci_fixtures.py
"""
import json
import os
import shutil

ROOT = os.path.join(os.path.dirname(__file__), "..", "bench", "avci-sites")
YEAR = 2026

DETECTORS = ["maintenance", "https", "mobile", "seo-basics", "local-schema", "analytics", "booking", "contact", "whatsapp",
             "social", "menu-catalog", "ecommerce", "performance", "freshness"]
SCRIPT_SENSITIVE = {"analytics", "booking", "contact", "whatsapp", "social", "menu-catalog", "ecommerce", "freshness"}
BOOKING_SECTORS = {"beauty", "health", "food", "lodging"}

SECTOR_NAME = {"beauty": "Bayan Kuaförü", "health": "Diş Kliniği", "food": "Pastane", "retail": "Butik Giyim", "service": "Muhasebe Bürosu",
               "lodging": "Butik Otel", "auto": "Oto Lastik"}

ANALYTICS = {
    "gtm": "<script>(function(w,d,s,l,i){w[l]=w[l]||[];var f=d.getElementsByTagName(s)[0],j=d.createElement(s);j.async=true;"
           "j.src='https://www.googletagmanager.com/gtm.js?id='+i;f.parentNode.insertBefore(j,f);})(window,document,'script','dataLayer','GTM-K7Q2XWZ');</script>",
    "ga4": "<script async src=\"https://www.googletagmanager.com/gtag/js?id=G-8XK2M4P1QZ\"></script>"
           "<script>window.dataLayer=window.dataLayer||[];function gtag(){dataLayer.push(arguments);}gtag('js',new Date());gtag('config','G-8XK2M4P1QZ');</script>",
    "cfbeacon": "<script defer src='https://static.cloudflareinsights.com/beacon.min.js' data-cf-beacon='{\"token\": \"ORNEK\"}'></script>",
    "vercel": "<script defer src=\"/_vercel/insights/script.js\"></script>",
    "posthog": "<script>!function(t,e){};posthog.init('phc_abc123',{api_host:'https://eu.i.posthog.com'})</script>",
    "plausible": "<script defer data-domain=\"ornek.test\" src=\"https://plausible.io/js/script.js\"></script>",
    "clarity": "<script type=\"text/javascript\">(function(c,l,a,r,i,t,y){c[a]=c[a]||function(){(c[a].q=c[a].q||[]).push(arguments)};"
               "t=l.createElement(r);t.async=1;t.src=\"https://www.clarity.ms/tag/\"+i;})(window, document, \"clarity\", \"script\", \"k2j3h4\");</script>",
    "yandex": "<script>(function(m,e,t,r,i,k,a){})(window, document, \"script\", \"https://mc.yandex.ru/metrika/tag.js\", \"ym\");ym(98765432, \"init\", {});</script>",
    "meta": "<script>!function(f,b,e,v,n,t,s){}(window, document,'script','https://connect.facebook.net/en_US/fbevents.js');fbq('init', '1234567890');</script>",
    "hotjar": "<script>(function(h,o,t,j,a,r){h._hjSettings={hjid:3456789,hjsv:6};a=o.getElementsByTagName('head')[0];"
              "r=o.createElement('script');r.src=t+h._hjSettings.hjid+j;})(window,document,'https://static.hotjar.com/c/hotjar-','.js?sv=');</script>",
    "sgtm": "<script async src=\"https://olcum.ornek.test/gtm.js?id=GTM-ABCD123\"></script>",
    "shopify": "<script src=\"https://cdn.shopify.com/s/files/1/0001/theme.js\"></script><script>Shopify.shop = \"butik.myshopify.com\";</script>",
}


def page(title, body, head_extra="", viewport=True, desc=True, lang="tr", schema=None, analytics=None):
    head = [f"<meta charset=\"utf-8\">", f"<title>{title}</title>" if title else "<title></title>"]
    if viewport:
        head.append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">")
    if desc:
        head.append(f"<meta name=\"description\" content=\"{title} - İstanbul\">")
    if schema == "jsonld":
        head.append("<script type=\"application/ld+json\">{\"@context\":\"https://schema.org\",\"@type\":\"HairSalon\",\"name\":\"" + title + "\"}</script>")
    elif schema == "graph":
        head.append("<script type=\"application/ld+json\">{\"@context\":\"https://schema.org\",\"@graph\":[{\"@type\":\"WebSite\",\"name\":\"x\"},"
                    "{\"@type\":[\"Restaurant\",\"Bakery\"],\"name\":\"" + title + "\"}]}</script>")
    elif schema == "website-only":
        head.append("<script type=\"application/ld+json\">{\"@context\":\"https://schema.org\",\"@type\":\"WebSite\",\"name\":\"x\"}</script>")
    elif schema == "broken":
        head.append("<script type=\"application/ld+json\">{\"@type\": \"LocalBusiness\", bozuk</script>")
    if analytics:
        head.append(ANALYTICS[analytics])
    head.append(head_extra)
    return f"<!doctype html>\n<html lang=\"{lang}\">\n<head>\n" + "\n".join(head) + "\n</head>\n<body>\n" + body + "\n</body>\n</html>\n"


FILLER = ("<section><h2>Hakkımızda</h2><p>Yıllardır mahallemizde güler yüzlü hizmet veriyoruz. Ekibimiz alanında deneyimli "
          "ustalardan oluşur ve her müşterimize özen gösterir. Kaliteli malzeme, temiz ortam ve uygun fiyat ilkemizdir.</p>"
          "<p>Açık olduğumuz saatler: Pazartesi - Cumartesi 09:00 - 20:00. Pazar günleri kapalıyız.</p></section>")


def footer(year):
    if year is None:
        return "<footer><p>İstanbul</p></footer>"
    if year == "js":
        return "<footer><p>© <span id=\"y\"></span> Tüm hakları saklıdır.</p><script>document.getElementById('y').textContent=new Date(2026, 5, 1).getFullYear()</script></footer>"
    if isinstance(year, tuple):
        return f"<footer><p>© {year[0]} - {year[1]} Tüm hakları saklıdır.</p></footer>"
    return f"<footer><p>© {year} Tüm hakları saklıdır.</p></footer>"


BOOKING = {
    "fresha": "<section><h2>Randevu</h2><iframe src=\"https://www.fresha.com/book-now/ornek-salon-abc123\" width=\"100%\" height=\"600\"></iframe></section>",
    "calendly": "<p><a class=\"btn\" href=\"https://calendly.com/ornek-klinik/muayene\">Randevu seçin</a></p>",
    "form": "<form action=\"/randevu\" method=\"post\"><h3>Randevu Formu</h3><input name=\"ad\" placeholder=\"Adınız\">"
            "<input type=\"date\" name=\"tarih\"><select name=\"saat\"><option>10:00</option></select><button>Gönder</button></form>",
    "cta": "<p><a class=\"btn\" href=\"/iletisim\">Hemen Rezervasyon Yap</a></p>",
    "yemeksepeti": "<p><a href=\"https://www.yemeksepeti.com/restaurant/abc1/ornek-pastane\">Yemeksepeti'nden sipariş</a></p>",
    "text": "<p>Randevu için lütfen bizi arayın.</p>",
    "js-widget": "<section><h2>Online Randevu</h2><div id=\"booking-widget\"></div><script src=\"/assets/booking-loader.js\"></script></section>",
}

CONTACT = {
    "tel": "<p><a href=\"tel:+902165551122\">0216 555 11 22</a></p>",
    "mailto": "<p><a href=\"mailto:info@ornek.test\">info@ornek.test</a></p>",
    "cfemail": "<p><a href=\"/cdn-cgi/l/email-protection#1a73747c755a75687f74713473\"><span class=\"__cf_email__\" data-cfemail=\"1a73747c755a\">[email&#160;protected]</span></a></p>",
    "text-phone": "<p>Telefon: 0532 111 22 33</p>",
    "text-email": "<p>E-posta: iletisim@ornek.test</p>",
    "obfuscated": "<p>Yazın: bilgi [at] ornek [dot] test</p>",
    "form": "<form><input type=\"email\" name=\"eposta\"><textarea name=\"mesaj\"></textarea><button>Gönder</button></form>",
}

WHATSAPP = {
    "link": "<a class=\"wa\" href=\"https://wa.me/905321112233?text=Merhaba\">WhatsApp</a>",
    "api": "<a href=\"https://api.whatsapp.com/send?phone=905321112233\">Bize yazın</a>",
    "widget": "<div class=\"whatsapp-float\"><img src=\"/wa.png\" alt=\"\"></div>",
}

SOCIAL = {
    "instagram": "<a href=\"https://www.instagram.com/ornekisletme/?utm_source=site\">Instagram</a>",
    "facebook": "<a href=\"https://facebook.com/ornekisletme\">Facebook</a>",
    "share-only": "<a href=\"https://www.facebook.com/sharer/sharer.php?u=https://ornek.test\">Paylaş</a><a href=\"https://twitter.com/intent/tweet?url=x\">Tweet</a>",
    "root-only": "<a href=\"https://instagram.com/\">Instagram</a>",
}

MENU = {
    "link": "<nav><a href=\"/menu\">Menümüz</a></nav>",
    "pdf": "<p><a href=\"/files/fiyat-listesi.pdf\">Fiyat Listesi</a></p>",
    "qr": "<p><a href=\"https://qrmenu.ornek-hizmet.test/pastane\">QR</a></p>",
    "section": "<section><h2>Menü</h2><ul><li>Profiterol 120 TL</li><li>Ekler 60 TL</li><li>Su böreği 90 TL</li></ul></section>",
}

ECOM = {
    "woo": "<link rel=\"stylesheet\" href=\"/wp-content/plugins/woocommerce/assets/css/woocommerce.css\">",
    "cart": "<div class=\"urun\"><h3>Elbise</h3><span>899 TL</span><button class=\"btn\">Sepete Ekle</button></div>",
    "trendyol": "<p><a href=\"https://www.trendyol.com/magaza/ornek-butik-m-123456\">Trendyol mağazamız</a></p>",
    "jsonld": "<script type=\"application/ld+json\">{\"@type\":\"Product\",\"name\":\"Gömlek\",\"offers\":{\"price\":\"499\"}}</script>",
}

MAINT = {
    "yapim": "<div class=\"wrap\"><h1>Web sitemiz yapım aşamasında</h1><p>Çok yakında hizmetinizdeyiz.</p></div>",
    "yenileniyor": "<h1>Sitemiz yenileniyor</h1><p>Kısa süre sonra yeni yüzümüzle karşınızdayız.</p>",
    "park": "<h1>ornek-pastane.com</h1><p>This domain is for sale! Buy this domain today.</p>",
    "nginx": "<h1>Welcome to nginx!</h1><p>If you see this page, the nginx web server is successfully installed.</p>",
}


def site(id, sector, **f):
    return {"id": id, "sector": sector, **f}


SITES = [
    site("s01", "beauty", https=True, schema="jsonld", analytics="ga4", booking="fresha", contact="tel", whatsapp="link", social="instagram", year=2026),
    site("s02", "beauty", https=True, analytics=None, booking=None, contact="tel", whatsapp=None, social=None, year=2021),
    site("s03", "beauty", https=False, viewport=False, desc=False, booking="text", contact="text-phone", year=2019),
    site("s04", "health", https=True, analytics="gtm", booking="calendly", contact="mailto", social="facebook", year=(2015, 2026)),
    site("s05", "health", https=True, analytics="cfbeacon", booking="form", contact="cfemail", year=2025),
    site("s06", "food", https=True, schema="graph", analytics="vercel", booking="yemeksepeti", menu="link", contact="tel", year=2026),
    site("s07", "food", https=True, analytics=None, booking=None, menu=None, contact="text-email", year=2022),
    site("s08", "food", https=True, analytics="posthog", menu="pdf", booking="cta", contact="tel", whatsapp="api", year=2026),
    site("s09", "food", https=True, analytics="plausible", menu="qr", contact="obfuscated", year=2026),
    site("s10", "food", https=True, menu="section", booking="js-widget", contact="tel", year=2026),
    site("s11", "retail", https=True, analytics="shopify", ecommerce=None, contact="mailto", social="instagram", year=2026),
    site("s12", "retail", https=True, analytics="meta", ecommerce="woo", contact="tel", year=2026),
    site("s13", "retail", https=True, ecommerce="cart", contact="form", year=2026),
    site("s14", "retail", https=True, ecommerce="trendyol", contact="tel", social="share-only", year=2026),
    site("s15", "retail", https=True, ecommerce=None, contact="tel", year=2026),
    site("s16", "retail", https=True, ecommerce="jsonld", analytics="clarity", contact="tel", year=2026),
    site("s17", "service", https=True, analytics="yandex", contact="tel", social="root-only", year=2026),
    site("s18", "service", https=True, analytics="hotjar", contact=None, year=2018),
    site("s19", "service", https=False, analytics=None, contact="tel", year=2024),
    site("s20", "lodging", https=True, analytics="sgtm", booking=None, contact="tel", whatsapp="widget", year=2026),
    site("s21", "beauty", maintenance="yapim"),
    site("s22", "food", maintenance="yenileniyor"),
    site("s23", "food", maintenance="park", title="ornek-pastane.com"),
    site("s24", "service", maintenance="nginx", title="Welcome to nginx!"),
    site("s25", "beauty", spa=True),
    site("s26", "retail", spa=True, analytics="ga4"),
    site("s27", "beauty", truncated=True, contact="tel"),
    site("s28", "food", status=404),
    site("s29", "auto", https=True, analytics=None, contact="tel", year=2026),
    site("s30", "beauty", https=True, schema="website-only", contact="tel", year=2026, booking=None),
    site("s31", "health", https=True, schema="broken", contact="tel", year="js", booking=None),
    site("s32", "food", https=True, schema="micro", contact="tel", menu=None, year=None),
    site("s33", "beauty", https=True, contact=None, inner={"iletisim": CONTACT["tel"] + WHATSAPP["link"]}, year=2026),
    site("s34", "service", https=True, heavy=True, contact="tel", year=2026),
    site("s35", "retail", https=True, contact="tel", nav_menu=True, ecommerce=None, year=2026),
    site("s36", "food", https=True, contact="tel", lang="tr", charset_note=True, analytics="gtm", menu="link", year=2026),
    site("s37", "beauty", https=True, analytics_text=True, contact="tel", year=2026),
    site("s38", "beauty", https=True, contact="tel", booking="text", year=2026),
    site("s39", "lodging", https=True, contact="tel", booking="cta", year=2026),
    site("s40", "health", https=True, contact="tel", whatsapp="link", year=2023),
    # F3: features that only exist after /app.js runs. The served HTML has none of them.
    site("s41", "beauty", https=True, contact="tel", year=2026, js={"whatsapp": "link", "social": "instagram"}),
    site("s42", "food", https=True, contact="tel", year=2026, js={"menu": "link", "booking": "order"}),
    site("s43", "retail", https=True, contact="tel", year=2026, js={"ecommerce": "cart", "social": "facebook"}),
    site("s44", "health", https=True, year=2026, js={"contact": "tel", "booking": "calendly"}),
    site("s45", "service", https=True, contact="tel", year=2026, js={"analytics": "beacon"}),
    site("s46", "beauty", spa_render=True, js={"whatsapp": "link", "booking": "cta", "contact": "tel", "social": "instagram"}),
    site("s47", "lodging", https=True, contact="tel", year=2026, js={"booking": "cta", "whatsapp": "api", "analytics": "tag"}),
    site("s48", "beauty", https=True, contact="tel", year=2026, js={}),
]

JS_SNIPPETS = {
    "booking": {"order": "<p><a class=\"btn\" href=\"/siparis\">Online Sipariş</a></p>"},
    "analytics": {
        "beacon": None,
        "tag": "<img alt=\"\" width=\"1\" height=\"1\" src=\"https://www.facebook.com/tr?id=1234567890&ev=PageView\">",
    },
}

BEACON = "var b=new Image();b.src='https://www.google-analytics.com/g/collect?v=2&tid=G-JSONLY01&en=page_view';\n"


def js_snippet(key, value):
    special = JS_SNIPPETS.get(key, {})
    if value in special:
        return special[value]
    table = {"booking": BOOKING, "menu": MENU, "ecommerce": ECOM, "contact": CONTACT, "whatsapp": WHATSAPP, "social": SOCIAL}[key]
    return table[value]


def app_js(s):
    """The script that adds the site's JS-only features after load."""
    feats = s.get("js") or {}
    code = ""
    html = ""
    for key, value in feats.items():
        snippet = js_snippet(key, value)
        if snippet is None:
            code += BEACON
        else:
            html += snippet
    if s.get("spa_render"):
        inner = f"<h1>Örnek {SECTOR_NAME[s['sector']]}</h1>" + FILLER + html
        return code + "document.getElementById('root').innerHTML=" + json.dumps(inner, ensure_ascii=False) + ";\n"
    return code + "document.body.insertAdjacentHTML('beforeend'," + json.dumps(html, ensure_ascii=False) + ");\n"


def static_view(s):
    v = {k: x for k, x in s.items() if k != "js"}
    if "js" in s:
        v["app"] = True
    if s.get("spa_render"):
        v["spa"] = True
    return v


def reality_view(s):
    v = {k: x for k, x in s.items() if k not in ("js", "spa_render")}
    v.update(s.get("js") or {})
    if v.get("year") == "js":
        v["year"] = YEAR
    return v


def build(s):
    files = build_static(static_view(s))
    if "js" in s:
        files["app.js"] = app_js(s)
    return files


def build_static(s):
    sector = s["sector"]
    title = s.get("title", "Örnek " + SECTOR_NAME[sector])
    if s.get("spa_render"):
        body = "<div id=\"root\"></div><script src=\"/app.js\"></script>"
        return {"index.html": page(title, body)}
    if s.get("maintenance"):
        html = page(title, MAINT[s["maintenance"]], viewport=s.get("viewport", True), desc=False)
        return {"index.html": html}
    if s.get("spa"):
        body = "<div id=\"root\"></div><noscript>Bu siteyi görmek için JavaScript'i etkinleştirin.</noscript><script type=\"module\" src=\"/assets/index-4f2a.js\"></script>"
        return {"index.html": page(title, body, analytics=s.get("analytics"))}
    parts = [f"<header><h1>{title}</h1>"]
    if s.get("nav_menu"):
        parts.append("<nav class=\"menu\"><a href=\"#\">Menü</a><a href=\"/hakkimizda\">Hakkımızda</a></nav>")
    parts.append("</header>")
    parts.append(FILLER)
    if s.get("analytics_text"):
        parts.append("<p>Google Analytics ve Meta Pixel kurulumu hakkında blog yazımızı okuyun.</p>")
    for key, table in (("booking", BOOKING), ("menu", MENU), ("ecommerce", ECOM), ("contact", CONTACT), ("whatsapp", WHATSAPP), ("social", SOCIAL)):
        v = s.get(key)
        if v:
            parts.append(table[v])
    if s.get("inner"):
        parts.append("<nav>" + "".join(f"<a href=\"/{p}\">{p.title()}</a>" for p in s["inner"]) + "</nav>")
    if s.get("schema") == "micro":
        parts.append("<div itemscope itemtype=\"https://schema.org/Bakery\"><span itemprop=\"name\">" + title + "</span></div>")
    if s.get("heavy"):
        parts.append("".join(f"<script src=\"/js/p{i}.js\"></script>" for i in range(90)))
    if s.get("app"):
        parts.append("<script src=\"/app.js\"></script>")
    parts.append(footer(s.get("year")))
    files = {"index.html": page(title, "\n".join(parts), viewport=s.get("viewport", True), desc=s.get("desc", True),
                                lang=s.get("lang", "tr"), schema=None if s.get("schema") == "micro" else s.get("schema"), analytics=s.get("analytics"))}
    for name, html in (s.get("inner") or {}).items():
        files[name + ".html"] = page(name.title() + " - " + title, FILLER + html, analytics=s.get("analytics"))
    return files


def raw_truth(s):
    """Detector answer before the absence gate."""
    sector = s["sector"]
    t = {}
    maint = bool(s.get("maintenance"))
    spa = bool(s.get("spa"))
    inner = s.get("inner") or {}
    inner_html = "".join(inner.values())
    t["maintenance"] = "Present" if maint else "Absent"
    t["https"] = "Present" if s.get("https", True) else "Absent"
    t["mobile"] = "Present" if s.get("viewport", True) else "Absent"
    t["seo-basics"] = "Present" if (s.get("desc", True) and not maint and s.get("title", "x")) else "Absent"
    # A block that is not valid JSON helps nobody, but "you have no structured data" would be answered with "yes we do".
    t["local-schema"] = {"jsonld": "Present", "graph": "Present", "micro": "Present", "broken": "Unknown"}.get(s.get("schema"), "Absent")
    t["analytics"] = "Present" if s.get("analytics") else "Absent"
    b = s.get("booking")
    t["booking"] = {"text": "Unknown", "js-widget": "Unknown"}.get(b, "Present" if b else "Absent")
    t["contact"] = "Present" if (s.get("contact") or "tel:" in inner_html) else "Absent"
    t["whatsapp"] = "Present" if (s.get("whatsapp") or "wa.me" in inner_html) else "Absent"
    t["social"] = "Present" if s.get("social") in ("instagram", "facebook") else "Absent"
    t["menu-catalog"] = "Present" if s.get("menu") else "Absent"
    t["ecommerce"] = "Present" if (s.get("ecommerce") or s.get("analytics") == "shopify") else "Absent"
    t["performance"] = "Absent" if s.get("heavy") else "Present"
    y = s.get("year")
    if maint or spa or y is None or y == "js":
        t["freshness"] = "Unknown"
    else:
        last = y[1] if isinstance(y, tuple) else y
        t["freshness"] = "Present" if last >= YEAR - 1 else ("Absent" if last <= YEAR - 3 else "Unknown")
    if maint:
        for k in ("mobile",):
            t[k] = "Present" if s.get("viewport", True) else "Absent"
    if spa:
        t["seo-basics"] = "Present"
        t["mobile"] = "Present"
    if s.get("status", 200) != 200:
        t = {k: "Unknown" for k in DETECTORS}
    applies = {
        "booking": sector in BOOKING_SECTORS,
        "menu-catalog": sector == "food",
        "ecommerce": sector == "retail",
    }
    for k, ok in applies.items():
        if not ok:
            t[k] = "n/a"
    return t


def expectations(s):
    """Three answers per detector: the bare static Auditor, the offer pipeline without a browser, and with one."""
    st = static_view(s)
    auditor = gated_truth(st)
    norender = {k: ("Unknown" if v == "Absent" and k in SCRIPT_SENSITIVE else v) for k, v in auditor.items()}
    blocked = s.get("truncated") or s.get("status", 200) != 200 or s.get("maintenance")
    needs = not blocked and (st.get("spa") or any(v == "Absent" for k, v in auditor.items() if k in SCRIPT_SENSITIVE))
    if not needs:
        render = dict(auditor)
    elif s.get("spa"):
        render = norender
    else:
        real = gated_truth(reality_view(s))
        render = {k: (real[k] if k in SCRIPT_SENSITIVE and v != "Present" else v) for k, v in auditor.items()}
    return auditor, norender, render


def gated_truth(s):
    t = raw_truth(s)
    blocked = s.get("truncated") or s.get("status", 200) != 200
    maint = bool(s.get("maintenance"))
    spa = bool(s.get("spa"))
    out = {}
    for k, v in t.items():
        if v == "Absent" and k != "maintenance" and (blocked or maint or (spa and k in SCRIPT_SENSITIVE)):
            v = "Unknown"
        out[k] = v
    return out


def main():
    if os.path.isdir(ROOT):
        shutil.rmtree(ROOT)
    os.makedirs(ROOT)
    truth = {"year": YEAR, "sites": []}
    for s in SITES:
        d = os.path.join(ROOT, s["id"])
        os.makedirs(d)
        files = build(s)
        for name, html in files.items():
            with open(os.path.join(d, name), "w", encoding="utf-8", newline="\n") as fh:
                fh.write(html)
        auditor, norender, render = expectations(s)
        truth["sites"].append({
            "id": s["id"],
            "sector": SECTOR_NAME[s["sector"]],
            "url": ("https" if s.get("https", True) else "http") + f"://{s['id']}.ornek.test/",
            "status": s.get("status", 200),
            "truncated": bool(s.get("truncated")),
            "pages": sorted(n for n in files if n.endswith(".html")),
            "assets": sorted(n for n in files if not n.endswith(".html")),
            "js_only": sorted((s.get("js") or {}).keys()),
            "expected": auditor,
            "expected_norender": norender,
            "expected_render": render,
        })
    with open(os.path.join(ROOT, "truth.json"), "w", encoding="utf-8", newline="\n") as fh:
        json.dump(truth, fh, ensure_ascii=False, indent=2)
    print(len(SITES), "site yazıldı")


if __name__ == "__main__":
    main()
