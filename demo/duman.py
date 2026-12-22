"""Opens every demo page the way a visitor does: python demo/duman.py <folder that holds agentic-portfoy/> [chrome|durgun|firefox|webkit|iphone|chromium path ...]. "durgun" is a visitor who asked for no motion."""
import asyncio
import functools
import http.server
import sys
import threading
import time

from playwright.async_api import async_playwright, expect

ROOT = sys.argv[1]
BROWSERS = sys.argv[2:] or ["chrome"]


class Quiet(http.server.SimpleHTTPRequestHandler):
    def log_message(self, *args):
        pass


server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), functools.partial(Quiet, directory=ROOT))
threading.Thread(target=server.serve_forever, daemon=True).start()
HOME = f"http://127.0.0.1:{server.server_port}/agentic-portfoy/"


async def settles(page, script, wanted):
    for _ in range(20):
        if wanted(await page.evaluate(script)):
            return True
        await page.wait_for_timeout(100)
    return False


async def street(page):
    await expect(page.locator("a.gir")).to_have_count(5)
    for link in await page.locator("a.gir").all():
        answer = await page.request.get(HOME + await link.get_attribute("href"))
        assert answer.ok, answer.url
    before = await page.evaluate("document.documentElement.dataset.vakit")
    await page.click("#vakit")
    assert before != await page.evaluate("document.documentElement.dataset.vakit")
    if await page.locator("#dur").is_visible():
        await page.click("#dur")
        running = "document.getAnimations().filter((a) => a.playState === 'running' && a instanceof CSSAnimation && a.effect.getTiming().iterations === Infinity).length"
        assert await settles(page, running, lambda n: n == 0), "sokak durmadı"
        await page.click("#dur")
        assert await settles(page, running, lambda n: n > 20), "sokak yürümedi"
    for window in await page.locator(".vitrin").all():
        await window.scroll_into_view_if_needed()
        await expect(window).not_to_have_class("vitrin kapali")


async def salon(page):
    await page.wait_for_selector("#bekle", state="detached", timeout=120_000)
    shop, book = page.frame_locator("#musteri"), page.frame_locator("#defter")
    size = page.viewport_size
    for short in ({"width": 1024, "height": 670}, {"width": 375, "height": 667}):
        await page.set_viewport_size(short)
        await expect(shop.locator("#esnaf-input")).to_be_in_viewport(ratio=1)
    await page.set_viewport_size(size)
    for text in ("yarın erkek saç kesimi istiyorum", "16:30", "Deniz Kaya 0532 111 22 33"):
        await shop.locator("#esnaf-input").fill(text)
        await shop.locator("#esnaf-input").press("Enter")
        await shop.locator(".bekliyor").wait_for(state="hidden", timeout=30_000)
        if text.startswith("yarın") and await shop.get_by_text("kapalı").count():
            await shop.locator("#esnaf-input").fill("öbür gün olsun")
            await shop.locator("#esnaf-input").press("Enter")
            await shop.locator(".bekliyor").wait_for(state="hidden", timeout=30_000)
    await shop.get_by_text("Evet, onaylıyorum").click()
    # On a phone the shop and its book share the screen.
    if await page.locator(".secici").is_visible():
        await expect(page.locator("#yeni")).to_be_visible(timeout=30_000)
        await page.locator(".secici").get_by_text("Randevu defteri").click()
    await expect(book.locator("tr", has_text="Deniz Kaya")).to_be_in_viewport(timeout=30_000)
    await expect(page.locator(".ucan")).to_have_count(0)
    await expect(book.locator("tr", has_text="Deniz Kaya")).to_have_css("opacity", "1")


async def apartment(page):
    await page.wait_for_selector("#bekle", state="detached", timeout=120_000)
    frame = page.frame_locator("#sayfa")
    await page.get_by_text("Çürük yumurta gibi kokuyor").click()
    await expect(frame.locator('[name="Message"]')).to_have_value("Merdiven boşluğunda çürük yumurta gibi kokuyor, başım dönüyor")
    await frame.locator("main button[type=submit]").first.click()
    await expect(frame.get_by_text("Acil bildiriminiz alındı")).to_be_visible(timeout=30_000)
    await page.get_by_text("Yönetici olup gör").click()
    await expect(frame.get_by_text("gaz kokusu").first).to_be_visible(timeout=30_000)
    await frame.locator('.lobby a[href="/panel/site"]').click()
    await frame.get_by_role("button", name="Yeni kod üret").first.click()
    await expect(frame.get_by_text("Yeni erişim kodları")).to_be_visible(timeout=60_000)
    await expect(frame.locator(".codes li")).to_have_count(1)
    await frame.locator('.lobby a[href="/panel/kayitlar"]').click()
    await expect(frame.get_by_text("Yeni erişim kodu üretildi").first).to_be_visible(timeout=30_000)
    assert '{"' not in await frame.locator("table").inner_text(), "kayıtlarda çevrilmemiş ayrıntı var"
    await page.get_by_text("Örnek banka ekstresini yükle").click()
    await expect(frame.get_by_text("yeni hareket")).to_be_visible(timeout=30_000)
    await page.get_by_text("18.500 TL’lik harcama iste").click()
    await expect(page.locator("#soz")).to_contain_text("denetçi de onaylamadan", timeout=60_000)
    await page.click("[data-rol=denetci]")
    card = frame.locator(".proposal", has_text="18.500").first
    await expect(card).to_be_visible(timeout=30_000)
    await card.get_by_role("button", name="Onayla").click()
    await expect(frame.locator("table", has_text="Uygulandı").first).to_be_visible(timeout=30_000)


async def office(page):
    await expect(page.locator("#fis")).to_contain_text("15.000,00", timeout=120_000)
    await expect(page.locator("#damga")).not_to_be_empty()
    await page.click("#boz")
    await expect(page.locator("#damga")).to_have_class("damga kotu")
    await page.fill("#fatura [name=tutar]", "elli")
    await expect(page.locator("#fatura .yanlis")).to_contain_text("Sayı okunamadı")
    await expect(page.locator("#fis")).to_be_empty()
    await page.fill("#fatura [name=tutar]", "250")
    await expect(page.locator("#fis .son dd")).to_have_text("300,00 TL")
    await page.fill("#kimlik [name=deger]", " ")
    await expect(page.locator("#kimliknot")).to_have_text("Bir numara yazın.")
    await expect(page.locator("#damga")).to_be_empty()
    for day in ("2027-11-05", "2025-03-30"):
        await page.fill("#tarih", day)
        await expect(page.locator("#yaprak .sayi")).to_have_text(str(int(day[-2:])))
    await expect(page.locator("#yaprak .hal")).to_contain_text("Ramazan Bayramı")
    await expect(page.locator(".kopuk")).to_have_count(0)


async def printer(page):
    await expect(page.locator("#durum")).to_have_text("Derleyici hazır.", timeout=120_000)
    # A proof that leaves the wire is a copy for the eye and has no id.
    notes = page.locator("#satirlar .not")
    await expect(notes).to_have_count(1, timeout=30_000)
    await page.locator("#hazir button").nth(4).click()
    await expect(notes.locator(".onem")).to_have_text("Kritik", timeout=30_000)
    await page.click("#geri")
    code = await page.locator("#metin").input_value()
    for broken, said in ((code.rstrip()[:-1], "} bekleniyor"), (code.replace(";", "", 1).rstrip(), "derlenmiyor")):
        await page.fill("#metin", broken)
        await page.click("#gonder")
        await expect(notes.first).to_contain_text(said, timeout=30_000)
    await page.fill("#metin", "")
    await page.click("#gonder")
    await expect(page.locator("#bozdurum")).to_contain_text("Dosya boş")
    await page.click("#hepsi")
    await expect(page.locator("#tablo")).to_contain_text("20 hatanın 20 tanesi işaretlendi", timeout=180_000)
    await expect(page.locator("#ip i")).to_have_count(30)


async def garage(page):
    await expect(page.locator("#durum")).to_contain_text("3 eksik", timeout=120_000)
    await page.evaluate("document.querySelector('#hepsi').scrollIntoView({ block: 'center' })")
    await page.wait_for_timeout(500)
    await page.click("#hepsi")
    await expect(page.locator("#sayac")).to_contain_text("bir kez bile “yok” denmedi", timeout=120_000)
    await page.click("#kendi")
    await page.fill("#yapistir textarea", "Kahvecimize hoş geldiniz")
    await page.click("#denetle")
    assert "HTML etiketi yok" in await page.locator("#yapistir textarea").evaluate("(t) => t.validationMessage")
    await page.fill("#yapistir textarea", "<html><body></body></html>")
    await page.click("#denetle")
    await expect(page.locator("#durum")).to_contain_text("0 eksik")
    await expect(page.locator("#dayanak")).to_contain_text("boş")


async def missing(page):
    await expect(page.locator("h1")).to_have_text("Bu kapı numarası yok")


# Text that has no room is written one letter under the other, and nothing overflows then.
SQUEEZED = """() => {
  const found = [], walker = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
  for (let n; (n = walker.nextNode());) {
    const text = n.data.trim();
    if (text.length < 6) continue;
    const range = document.createRange();
    range.selectNodeContents(n);
    const lines = new Set([...range.getClientRects()].filter((r) => r.width && r.height > 6).map((r) => Math.round(r.top))).size;
    if (lines > 3 && text.length / lines < 3) found.push(text.slice(0, 30));
  }
  return found;
}"""


async def cramped(page, width):
    wrong = []
    for frame in page.frames:
        # The site on the lift is somebody else's page and runs no script.
        if frame.parent_frame and await (await frame.frame_element()).get_attribute("sandbox") is not None:
            continue
        over = await frame.evaluate("document.documentElement.scrollWidth - innerWidth")
        if over > 0:
            wrong.append(f"{width} genişlikte {over} px taşıyor: {frame.name or frame.url[-30:]}")
        wrong += [f"{width} genişlikte harf harf alt alta: {t}" for t in await frame.evaluate(SQUEEZED)]
    return wrong


async def launch(p, name):
    if name == "chrome":
        return await p.chromium.launch(channel="chrome", args=["--no-sandbox"]), {}
    if name == "durgun":
        return await p.chromium.launch(channel="chrome", args=["--no-sandbox"]), {"viewport": {"width": 1366, "height": 900}, "reduced_motion": "reduce"}
    if name == "firefox":
        return await p.firefox.launch(), {}
    if name == "webkit":
        return await p.webkit.launch(), {}
    if name == "iphone":
        return await p.webkit.launch(), p.devices["iPhone 15"]
    return await p.chromium.launch(executable_path=name, args=["--no-sandbox"]), {}


async def visit(browser, device, name):
    failed = 0
    for path, walk in (("", street), ("esnaf/", salon), ("nobetci/", apartment), ("trbiz/", office), ("prr/", printer), ("avci/", garage), ("404.html", missing)):
        context = await browser.new_context(**(device or {"viewport": {"width": 1366, "height": 900}}))
        page = await context.new_page()
        wrong = []
        page.on("console", lambda m: wrong.append(m.text) if m.type == "error" else None)
        page.on("pageerror", lambda e: wrong.append(str(e)))
        page.on("request", lambda r: wrong.append("dışarı istek: " + r.url) if not r.url.startswith((HOME, "data:", "blob:", "about:")) else None)
        started = time.monotonic()
        try:
            await page.goto(HOME + path)
            await walk(page)
            for width in (320, 390, 768, 1440):
                await page.set_viewport_size({"width": width, "height": 900})
                wrong += await cramped(page, width)
                for side in await page.locator(".secici button:visible").all():
                    await side.click()
                    wrong += await cramped(page, width)
        except Exception as e:
            wrong.append(f"{type(e).__name__}: {e}"[:900])
        print(f"{'HATA ' if wrong else 'tamam'} {name} /{path} {time.monotonic() - started:.0f} sn", *wrong, sep="\n  ", flush=True)
        failed += bool(wrong)
        await context.close()
    return failed


async def main():
    failed = 0
    async with async_playwright() as p:
        for name in BROWSERS:
            browser, device = await launch(p, name)
            failed += await visit(browser, device, name)
            await browser.close()
    sys.exit(failed)


asyncio.run(main())
