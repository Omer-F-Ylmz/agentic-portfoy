"""Opens every demo page in Chrome the way a visitor does: python demo/duman.py <folder that holds agentic-portfoy/> [chrome path]."""
import asyncio
import functools
import http.server
import sys
import threading

from playwright.async_api import async_playwright, expect

ROOT = sys.argv[1]
CHROME = sys.argv[2] if len(sys.argv) > 2 else None


class Quiet(http.server.SimpleHTTPRequestHandler):
    def log_message(self, *args):
        pass


server = http.server.ThreadingHTTPServer(("127.0.0.1", 0), functools.partial(Quiet, directory=ROOT))
threading.Thread(target=server.serve_forever, daemon=True).start()
HOME = f"http://127.0.0.1:{server.server_port}/agentic-portfoy/"


async def street(page):
    await expect(page.locator("a.gir")).to_have_count(5)
    for link in await page.locator("a.gir").all():
        answer = await page.request.get(HOME + await link.get_attribute("href"))
        assert answer.ok, answer.url
    before = await page.evaluate("document.documentElement.dataset.vakit")
    await page.click("#vakit")
    assert before != await page.evaluate("document.documentElement.dataset.vakit")


async def salon(page):
    await page.wait_for_selector("#bekle", state="detached", timeout=120_000)
    shop, book = page.frame_locator("#musteri"), page.frame_locator("#defter")
    for text in ("yarın erkek saç kesimi istiyorum", "16:30", "Deniz Kaya 0532 111 22 33"):
        await shop.locator("#esnaf-input").fill(text)
        await shop.locator("#esnaf-input").press("Enter")
        await shop.locator(".bekliyor").wait_for(state="hidden", timeout=30_000)
        if text.startswith("yarın") and await shop.get_by_text("kapalı").count():
            await shop.locator("#esnaf-input").fill("öbür gün olsun")
            await shop.locator("#esnaf-input").press("Enter")
            await shop.locator(".bekliyor").wait_for(state="hidden", timeout=30_000)
    await shop.get_by_text("Evet, onaylıyorum").click()
    await expect(book.locator("tr", has_text="Deniz Kaya")).to_be_visible(timeout=30_000)


async def apartment(page):
    await page.wait_for_selector("#bekle", state="detached", timeout=120_000)
    frame = page.frame_locator("#sayfa")
    await page.get_by_text("Çürük yumurta gibi kokuyor").click()
    await expect(frame.locator('[name="Message"]')).to_have_value("Merdiven boşluğunda çürük yumurta gibi kokuyor, başım dönüyor")
    await frame.locator("main button[type=submit]").first.click()
    await expect(frame.get_by_text("Acil bildiriminiz alındı")).to_be_visible(timeout=30_000)
    await page.get_by_text("Yönetici olup gör").click()
    await expect(frame.get_by_text("gaz kokusu").first).to_be_visible(timeout=30_000)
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


async def printer(page):
    await expect(page.locator("#durum")).to_have_text("Derleyici hazır.", timeout=120_000)
    await expect(page.locator(".not")).to_have_count(1, timeout=30_000)
    await page.locator("#hazir button").nth(4).click()
    await expect(page.locator(".not .onem")).to_have_text("Kritik", timeout=30_000)
    await page.click("#hepsi")
    await expect(page.locator("#tablo")).to_contain_text("20 hatanın 20 tanesi işaretlendi", timeout=180_000)


async def garage(page):
    await expect(page.locator("#durum")).to_contain_text("3 eksik", timeout=120_000)
    await page.evaluate("document.querySelector('#hepsi').scrollIntoView({ block: 'center' })")
    await page.wait_for_timeout(500)
    await page.click("#hepsi")
    await expect(page.locator("#sayac")).to_contain_text("bir kez bile “yok” denmedi", timeout=120_000)


async def missing(page):
    await expect(page.locator("h1")).to_have_text("Bu kapı numarası yok")


async def main():
    failed = 0
    async with async_playwright() as p:
        browser = await p.chromium.launch(executable_path=CHROME, channel=None if CHROME else "chrome", args=["--no-sandbox"])
        for path, walk in (("", street), ("esnaf/", salon), ("nobetci/", apartment), ("trbiz/", office), ("prr/", printer), ("avci/", garage), ("404.html", missing)):
            page = await browser.new_page(viewport={"width": 1366, "height": 900})
            wrong = []
            page.on("console", lambda m: wrong.append(m.text) if m.type == "error" else None)
            page.on("pageerror", lambda e: wrong.append(str(e)))
            page.on("request", lambda r: wrong.append("dışarı istek: " + r.url) if not r.url.startswith((HOME, "data:", "blob:", "about:")) else None)
            try:
                await page.goto(HOME + path)
                await walk(page)
                for width in (390, 768, 1440):
                    await page.set_viewport_size({"width": width, "height": 900})
                    over = await page.evaluate("document.documentElement.scrollWidth - innerWidth")
                    if over > 0:
                        wrong.append(f"{width} genişlikte {over} px taşıyor")
            except Exception as e:
                wrong.append(f"{type(e).__name__}: {e}"[:900])
            print(("HATA " if wrong else "tamam ") + "/" + path, *wrong, sep="\n  " if wrong else " ")
            failed += bool(wrong)
            await page.close()
        await browser.close()
    sys.exit(failed)


asyncio.run(main())
