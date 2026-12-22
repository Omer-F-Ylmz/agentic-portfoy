"""A thousand residents, five people in the office and a hundred attackers use one Nöbetçi installation at the same time.

    python tools/crowd/nobetci.py --bots <folder with s-*.jsonl> [--width 48] [--seed 1]

The site is empty at first: a manager bot sets it up through the panel, like a real one. Afterwards the database is read
directly and compared with what the bots were told.
"""
import argparse
import asyncio
import collections
import html
import json
import random
import re
import secrets
import sqlite3
import string
import subprocess
import tempfile
import pathlib

from common import NOTE, ROOT, TOKEN, Bot, Findings, crowd, plain, rows, server

URL = "http://localhost:5320"
DLL = ROOT / "src/Nobetci.Web/bin/Release/net10.0/Nobetci.Web.dll"
CODE = re.compile(r"\b[A-HJ-NP-Z2-9]{4}-[A-HJ-NP-Z2-9]{4}\b")
TRACK = re.compile(r'<strong class="code">([^<]+)</strong>')
TRADES = ["Elevator", "Water", "Electric", "Heating", "Cleaning", "Security", "Parking", "Garden", "Noise", "Dues", "Management"]
f = Findings()


def ip(n):
    return f"10.{n >> 16 & 255}.{n >> 8 & 255}.{n & 255}"


async def login(bot, name, password):
    r = await bot.post("/panel/giris", {"Name": name, "Password": password})
    if r.status_code != 302:
        f.bad("giriş yapılamadı", f"{name}: {r.status_code}")


async def set_up(bot):
    """An empty installation becomes a site with ten blocks and a thousand flats."""
    said = []
    said.append((await bot.act("/panel/site?handler=Settings", {"name": "Kalabalık Sitesi", "fee": "5", "limit": "10.000,00", "budget": "100.000,00"}))[0])
    for block in "ABCDEFGHJK":
        said.append((await bot.act("/panel/site?handler=Block", {"block": block, "floors": "10", "perFloor": "10"}))[0])
    for trade in TRADES:
        for i in range(2):
            said.append((await bot.act("/panel/site?handler=Vendor", {"name": f"{trade} Usta {i + 1}", "category": trade}))[0])
    r = await bot.post("/panel/site?handler=Codes", {}, "/panel/site", "bin daireye kod üretme")
    codes = {}
    for m in re.finditer(r'<li><span class="plate small">([^<]+)</span> <strong class="code">([^<]+)</strong>', r.text):
        codes[m.group(1)] = m.group(2)
    if len(codes) != 1000:
        f.bad("kurulum", f"{len(codes)} kod okundu; sayfada {len(set(CODE.findall(r.text)))} kod var; son mesajlar {said[-3:]}")
    said.append((await bot.act("/panel/aidat?handler=Issue", {"period": "2027-01", "title": "Aidat", "amount": "1.250,00", "dueDate": "2027-01-15"}, "/panel/aidat"))[0])
    print("kurulum:", collections.Counter(re.sub(r"\d+", "N", s) for s in said))
    return codes


def as_typed(code, rnd):
    """People copy a code from paper in many ways and all of them must work."""
    return rnd.choice([code, code.lower(), code.replace("-", ""), code.replace("-", " "), f" {code} ", code.replace("-", "–")])


async def resident(n, person, flat, code, sent, rnd):
    block, no = flat.split("-")
    async with Bot(URL, ip(n), f) as bot:
        form = {"Block": block, "No": no, "Code": as_typed(code, rnd), "Message": person["text"]}
        mood = rnd.random()
        if mood < .10:
            r = await bot.post("/", {**form, "Code": "YANL-ISKD"}, label="bildirim")
            if TRACK.search(r.text):
                f.bad("yanlış kod kabul edildi", flat)
            elif person["text"].strip() not in html.unescape(r.text):
                f.bad("hatadan sonra yazılan mesaj kayboldu", person["text"][:80])
            f.ok("önce yanlış kod yazan")
        if mood > .92:
            token, _ = await bot.token("/")
            both = await asyncio.gather(*(bot.send("POST", "/", "bildirim", data={**form, "__RequestVerificationToken": token}) for _ in range(2)))
            f.ok("düğmeye iki kez basan")
            if len({m.group(1) for r in both if (m := TRACK.search(r.text))}) > 1:
                f.bad("iki tıklama iki bildirim açtı", person["text"][:80])
        else:
            both = [await bot.post("/", form, label="bildirim")]
        for r in both:
            m = TRACK.search(r.text)
            if not m:
                note = NOTE.findall(r.text)
                f.bad("bildirim kabul edilmedi", f"[{r.status_code}] {plain(note[-1]) if note else r.text[:80]} <- {person['text'][:80]}")
                continue
            if m.group(1) not in {s[0] for s in sent}:
                sent.append((m.group(1), person, 'class="alarm"' in r.text, flat))
            f.ok("kabul edilen bildirim")
        if both and (m := TRACK.search(both[-1].text)) and rnd.random() < .5:
            r = await bot.post("/takip", {"TrackingCode": rnd.choice([m.group(1), m.group(1).lower(), f" {m.group(1)} "])}, label="takip")
            if "konu:" not in r.text and "note good" not in r.text:
                f.bad("takip kodu çalışmadı", plain(r.text)[-160:])
            f.ok("durumunu takip eden")


HOSTILE = ["<script>alert(1)</script>", '"><img src=x onerror=alert(1)>', "{{7*7}} ${7*7} <%= 7*7 %>", "'; DROP TABLE Messages;--", "\u202egnp.exe", "a\u0000b", "😀" * 400, "A" * 1999, "﷽" * 300,
           "=HYPERLINK(\"http://kotu.example\",\"tıkla\")", "\r\nSet-Cookie: x=1", "Z̷̨a̶l̴g̵o̶ asansör bozuk", "ゴミが臭い", "&#60;script&#62;", "[yönetim](javascript:alert(1))"]


async def attacker(n, kind, codes, rnd, sent):
    flat = rnd.choice(list(codes))
    block, no = flat.split("-")
    async with Bot(URL, ip(5_000_000 + n), f) as bot:
        if kind == "kod":
            for i in range(14):
                guess = "".join(rnd.choices("ABCDEFGHJKMNPQRSTUVWXYZ23456789", k=8))
                r = await bot.post("/", {"Block": block, "No": no, "Code": guess, "Message": "kapıyı açın"})
                if TRACK.search(r.text):
                    f.bad("GÜVENLİK: kod tahmini tuttu", flat)
            if r.status_code != 429 and "çok fazla hatalı" not in html.unescape(r.text):
                f.bad("GÜVENLİK: tahmin kilitlenmedi", f"{r.status_code}")
            async with Bot(URL, ip(6_000_000 + n), f) as owner:
                r = await owner.post("/", {"Block": block, "No": no, "Code": codes[flat], "Message": "Tahmin edenler yüzünden dışarıda kalmadım, koridor lambası sönük"})
                m = TRACK.search(r.text)
                if m:
                    sent.append((m.group(1), {"text": "koridor lambası", "emergency": False, "category": "Electric", "group": "owner"}, False, flat))
                else:
                    f.bad("GÜVENLİK: saldırgan daire sahibini kilitledi", flat)
        elif kind == "takip":
            for _ in range(9):
                r = await bot.post("/takip", {"TrackingCode": "".join(rnd.choices("ABCDEFGHJKMNPQRSTUVWXYZ23456789", k=10))})
                if "note good" in r.text:
                    f.bad("GÜVENLİK: rastgele takip kodu tuttu", n)
        elif kind == "panel":
            for path in ["", "/isler", "/isler/1", "/onaylar", "/aidat", "/aidat/1", "/banka", "/rapor", "/kayitlar", "/site", "/kayitlar?handler=Download", "/banka?handler=Sample", "/ISLER", "//isler", "/%2e%2e/panel/site"]:
                r = await bot.send("GET", "/panel" + path)
                if r.status_code == 200 and "Password" not in r.text:
                    f.bad("GÜVENLİK: panel girişsiz açıldı", path)
            token, _ = await bot.token("/")
            for path in ["/panel/onaylar?handler=Approve", "/panel/site?handler=Codes", "/panel/site?handler=Settings", "/panel/aidat/1?handler=Pay", "/panel/banka?handler=Upload"]:
                r = await bot.send("POST", path, data={"__RequestVerificationToken": token, "proposalId": "1"})
                if r.status_code not in (302, 400, 401, 403, 429) or (r.status_code == 302 and "/panel/giris" not in r.headers.get("location", "")):
                    f.bad("GÜVENLİK: girişsiz işlem", f"{path} {r.status_code}")
        elif kind == "giris":
            for i in range(14):
                r = await bot.post("/panel/giris?returnUrl=//kotu.example/x", {"Name": rnd.choice(["ayse", "admin", "' OR 1=1--", "denetci1", "A" * 500]), "Password": rnd.choice(["123456", "", "' OR ''='", "x" * 5000])})
                if r.status_code == 302:
                    f.bad("GÜVENLİK: yanlış parolayla giriş", r.headers.get("location"))
        elif kind == "xss":
            text = HOSTILE[n % len(HOSTILE)]
            r = await bot.post("/", {"Block": block, "No": no, "Code": codes[flat], "Message": f"{text} koridorda lamba yanmıyor"[:2000]})
            m = TRACK.search(r.text)
            if m:
                sent.append((m.group(1), {"text": text, "emergency": False, "category": "Electric", "group": "xss"}, 'class="alarm"' in r.text, flat))
            for bad in ("<script>alert", "<img src=x"):
                if bad in r.text:
                    f.bad("GÜVENLİK: kaçışsız çıktı (form)", text)
        elif kind == "csrf":
            r = await bot.send("POST", "/", data={"Block": block, "No": no, "Code": codes[flat], "Message": "belirteçsiz istek"})
            if r.status_code != 400:
                f.bad("GÜVENLİK: CSRF belirteci aranmadı", r.status_code)
            r = await bot.send("POST", "/panel/giris", data={"Name": "ayse", "Password": "x"}, headers={"Origin": "https://kotu.example"})
            if r.status_code != 400:
                f.bad("GÜVENLİK: girişte CSRF belirteci aranmadı", r.status_code)
        elif kind == "protokol":
            token, _ = await bot.token("/")
            for m, p, kw in [("PUT", "/", {}), ("DELETE", "/panel/isler/1", {}), ("TRACE", "/", {}), ("OPTIONS", "/", {}), ("HEAD", "/", {}), ("GET", "/..%2f..%2fappsettings.json", {}), ("GET", "/appsettings.json", {}),
                             ("GET", "/data/nobetci.db", {}), ("GET", "/.git/config", {}), ("GET", "/hata?kod=abc", {}), ("GET", "/hata?kod=99999999999999", {}), ("GET", "/?" + "a=1&" * 3000, {}),
                             ("GET", "/panel/isler/99999999999999", {}), ("GET", "/panel/isler/-1", {}), ("POST", "/", {"content": b"{}", "headers": {"Content-Type": "application/json"}}),
                             ("POST", "/", {"content": b"\xff\xfe\x00", "headers": {"Content-Type": "application/x-www-form-urlencoded"}}), ("POST", "/takip", {"data": {"__RequestVerificationToken": token, "TrackingCode": ["A", "B"]}}),
                             ("POST", "/", {"content": b"--x\r\nContent-Disposition: form-data; name=\"Message\"\r\n\r\nx", "headers": {"Content-Type": "multipart/form-data; boundary=x"}}),
                             ("POST", "/", {"data": {"__RequestVerificationToken": token, "Block": block, "No": "9" * 40, "Code": "x", "Message": "sayı taşması"}}),
                             ("POST", "/", {"data": {"__RequestVerificationToken": token, "Block": "Ş" * 50, "No": "-5", "Code": "\u0130" * 12, "Message": "tuhaf daire"}}),
                             ("GET", "/", {"headers": {"Host": "kotu.example"}}), ("GET", "/", {"headers": {"X-Forwarded-For": "1.1.1.1, " * 200 + "bozuk"}}), ("GET", "/", {"headers": {"X-Forwarded-Proto": "javascript"}})]:
                try:
                    r = await bot.send(m, p, **kw)
                except Exception as e:  # a cut connection is an answer too
                    f.ok(f"kesilen bağlantı {type(e).__name__}")
                    continue
                if "appsettings" in p and r.status_code == 200 or ".db" in p and r.status_code == 200 or ".git" in p and r.status_code == 200:
                    f.bad("GÜVENLİK: dosya sızdı", p)
                if kw.get("headers", {}).get("Host") and r.status_code == 200:
                    f.bad("GÜVENLİK: yabancı Host kabul edildi", r.status_code)
                if r.status_code < 400 and m not in ("GET", "HEAD") and TRACK.search(r.text):
                    f.bad("GÜVENLİK: tuhaf istek kabul edildi", p)
        f.ok(f"saldırgan: {kind}")


def money(rnd):
    return rnd.choice(["250", "1.250,00", "4200", "9.999,99", "10.000", "10.000,01", "12500,50", "45.000", "1.250,5", "0", "-5", "abc", "1,2,3", "99999999999999", " 750 TL", "1250.75"])


async def office(n, user, role, password, rnd, steps):
    """Someone in the office who works fast and not always correctly, with several browser tabs open."""
    async with Bot(URL, ip(7_000_000 + n), f) as bot:
        await login(bot, user, password)
        for _ in range(steps):
            r = await bot.send("GET", "/panel/isler", "panel: işler")
            ids = re.findall(r"/panel/isler/(\d+)", r.text)
            for bad in ("<script>alert", "<img src=x"):
                if bad in r.text:
                    f.bad("GÜVENLİK: kaçışsız çıktı (panel)", "işler")
            # Everyone works on the same few orders, so that they get in each other's way.
            job = rnd.choice(sorted(ids, key=int)[:12]) if ids else "1"
            what = rnd.choice(["assign", "move", "confirm", "confirm"] + ["quote"] * 8 + ["spend"] * 10 + ["approve"] * 14 + ["reject", "announce", "pay", "pay", "correct", "join", "split", "report", "round", "limits", "browse", "browse", "resident", "remind", "undo"])
            page = f"/panel/isler/{job}"
            note = ""
            if what in ("assign", "quote"):
                data = {"vendorId": str(rnd.randint(0, 24))} | ({"amount": money(rnd) if rnd.random() < .3 else rnd.choice(["1.250,00", "4200", "9.999,99", "10.000,01", "3.400", "18.500"]), "note": rnd.choice(["", "KDV dahil", HOSTILE[0]])} if what == "quote" else {})
                note, _ = await bot.act(f"{page}?handler={what.title()}", data, page)
            elif what == "move":
                note, _ = await bot.act(f"{page}?handler=Move", {"to": rnd.choice(["InProgress", "Done", "Verified", "Cancelled", "Open", "Assigned", "77", "Yok"])}, page)
            elif what == "spend":
                r = await bot.send("GET", page)
                q = re.findall(r'name="quoteId" value="(\d+)"', r.text)
                if not q and role == "manager":
                    await bot.act(f"{page}?handler=Quote", {"vendorId": str(rnd.randint(1, 22)), "amount": rnd.choice(["1.250,00", "4200", "9.999,99", "10.000,01", "3.400", "18.500", "45.000"]), "note": ""}, page)
                    r = await bot.send("GET", page)
                    q = re.findall(r'name="quoteId" value="(\d+)"', r.text)
                token = TOKEN.search(r.text)
                if token:
                    # Two tabs, one click in each.
                    pair = await asyncio.gather(*(bot.send("POST", f"{page}?handler=Spend", data={"quoteId": rnd.choice(q) if q else "1", "__RequestVerificationToken": token.group(1)}) for _ in range(rnd.choice([1, 2]))))
                    f.ok("harcama düğmesi", len(pair))
                    r = await bot.send("GET", page)
                    m = NOTE.search(r.text)
                    note = plain(m.group(1)) if m else ""
            elif what in ("approve", "reject"):
                r = await bot.send("GET", "/panel/onaylar", "panel: onaylar")
                forms = re.findall(r'name="proposalId" value="(\d+)" />\s*<input type="hidden" name="hash" value="([0-9a-f]+)"', r.text)
                if forms:
                    pid, digest = rnd.choice(forms)
                    if rnd.random() < .05:
                        digest = digest[::-1]
                    data = {"proposalId": pid} | ({"hash": digest} if what == "approve" else {})
                    if what == "approve" or rnd.random() < .3:
                        note, _ = await bot.act(f"/panel/onaylar?handler={what.title()}", data, "/panel/onaylar")
            elif what == "announce":
                note, _ = await bot.act("/panel/onaylar?handler=Announce", {"title": rnd.choice(["Su kesintisi", "x", "Asansör bakımı"]) + f" {rnd.randint(1, 9)}", "body": rnd.choice(["Yarın 10.00-12.00 arası su kesilecek.", "", HOSTILE[1] + " asansör bakımda"])}, "/panel/onaylar")
            elif what in ("pay", "remind"):
                flat = rnd.randint(1, 1003)
                note, _ = await bot.act(f"/panel/aidat/{flat}?handler={'Pay' if what == 'pay' else 'Remind'}", {"amount": money(rnd), "date": rnd.choice(["2026-12-20", "2026-12-22", "2031-01-01", "1900-01-01", "31.12.2026", ""])} if what == "pay" else {}, f"/panel/aidat/{flat}")
            elif what == "correct":
                note, _ = await bot.act(f"{page}?handler=Correct", {"category": rnd.choice(TRADES + ["99"]), "priority": rnd.choice(["Low", "Normal", "High", "Emergency", "9"])}, page)
            elif what == "join":
                note, _ = await bot.act(f"{page}?handler=Join", {"intoId": rnd.choice(ids + [job, "0", "999999"])}, page)
            elif what == "split":
                r = await bot.send("GET", page)
                m = re.findall(r'name="messageId" value="(\d+)"', r.text)
                note, _ = await bot.act(f"{page}?handler=Split", {"messageId": rnd.choice(m) if m else str(rnd.randint(1, 900))}, page)
            elif what == "report":
                note, _ = await bot.act("/panel/rapor", {"period": rnd.choice(["2026-12", "2026-11", "2026-13", "abc", "9999-12", "2027-01"])})
            elif what == "round":
                note, _ = await bot.act("/panel/onaylar?handler=Round", {}, "/panel/onaylar", "nöbet turu")
            elif what == "limits":
                note, _ = await bot.act("/panel/site?handler=Settings", {"name": "Kalabalık Sitesi", "fee": rnd.choice(["5", "2,5", "7", "x"]), "limit": rnd.choice(["10.000", "5.000", "50.000"]), "budget": rnd.choice(["100.000", "250.000"])}, "/panel/site")
            elif what == "resident":
                note, _ = await bot.act("/panel/site?handler=Resident", {"unitId": str(rnd.randint(1, 1000)), "name": rnd.choice(["Deneme Kişi", HOSTILE[0], "a"]), "phone": rnd.choice(["0555 000 00 00", "abc"])}, "/panel/site")
            elif what == "confirm":
                r = await bot.send("GET", "/panel/banka", "panel: /panel/banka")
                rows_ = re.findall(r'handler=Confirm".*?name="transactionId" value="(\d+)"', r.text, re.S)
                if rows_:
                    note, _ = await bot.act("/panel/banka?handler=Confirm", {"transactionId": rnd.choice(rows_[:20]), "flat": rnd.choice([f"A-{rnd.randint(1, 40)}", f" b-{rnd.randint(1, 40)} ", "Z-9999", "", "<b>"])}, "/panel/banka")
            elif what == "undo":
                note, _ = await bot.act("/panel/banka?handler=Undo", {"transactionId": str(rnd.randint(1, 50))}, "/panel/banka")
            elif what == "browse":
                for p in ["/panel", "/panel/aidat", "/panel/banka", "/panel/kayitlar", "/panel/rapor", "/panel/site", f"/panel/isler?goster=hepsi", f"/panel/aidat/{rnd.randint(1, 1001)}"]:
                    r = await bot.send("GET", p, "panel: " + re.sub(r"\d+", "N", p))
                    if "<script>alert" in r.text or "<img src=x" in r.text:
                        f.bad("GÜVENLİK: kaçışsız çıktı (panel)", p)
            f.ok(f"ofis işlemi: {role}")
            if note:
                if role == "auditor" and what not in ("approve", "reject", "browse", "spend") and "yalnız yönetici" not in note:
                    f.bad("GÜVENLİK: denetçi kayıt değiştirdi", f"{what}: {note}")
                f.ok("ofis yanıtı: " + re.sub(r"[\d.,]+", "N", note)[:70])


def statement(codes, rnd, n):
    flats = list(codes)
    lines = ["Tarih;Tutar;Gönderen;IBAN;Açıklama;Referans"]
    truth = {}
    for i in range(n):
        flat = rnd.choice(flats)
        block, no = flat.split("-")
        ref = f"KLB-{i}"
        said = rnd.choice([f"{block}{no} ocak aidat", f"{block} blok daire {no}", f"{block}-{no}", f"{block.lower()} blok no {no} aidat", "aidat", "havale", f"daire {no}"])
        truth[ref] = flat if block.lower() in said.lower().split("aidat")[0].replace("daire", "").replace("blok", "")[:3] and no in said else None
        lines.append(f"20.12.2026;1.250,00;KİŞİ {i};;{said};{ref}")
    return "\r\n".join(lines) + "\r\n", truth


def replay(q, approvals):
    """Walks the audit trail in order and works out, without the application's code, how many people each expense needed."""
    limit, budget, month = 10_000_00, 100_000_00, 0
    by_order, by_vendor = collections.Counter(), collections.Counter()
    payload = {r["Id"]: json.loads(r["Payload"]) for r in q("select Id, Payload from Proposals")}
    for a in q("select Action, Data from Audit where Action in ('site.limits', 'expense.recorded') order by Seq"):
        d = json.loads(a["Data"])
        if a["Action"] == "site.limits":
            if d["after"]["limit"] > d["before"]["limit"] or d["after"]["budget"] > d["before"]["budget"]:
                roles = {x["Role"] for x in approvals[d["proposal"]]}
                if len(roles) < 2:
                    f.bad("PARA: sınır denetçisiz yükseldi", d)
            limit, budget = d["after"]["limit"], d["after"]["budget"]
            continue
        p, kurus = payload[d["proposal"]], d["kurus"]
        order, vendor = p["orderId"], p["vendorId"]
        two = max(kurus, by_order[order] + kurus, by_vendor[vendor] + kurus) > limit or month + kurus > budget
        given = approvals[d["proposal"]]
        if two and (len({x["UserName"] for x in given}) < 2 or len({x["Role"] for x in given}) < 2):
            f.bad("PARA: iki onay isteyen harcama tek onayla geçti", {**d, "sınır": limit, "iş": by_order[order], "usta": by_vendor[vendor], "ay": month})
        f.ok("iki onayla geçen harcama" if two else "tek onayla geçen harcama")
        by_order[order] += kurus
        by_vendor[vendor] += kurus
        month += kurus


def inspect(path, sent, truth):
    """What the database says, next to what the bots were told."""
    db = sqlite3.connect(path)
    db.row_factory = sqlite3.Row
    q = lambda sql, *a: db.execute(sql, a).fetchall()
    messages = {r["TrackingCode"]: r for r in q("select * from Messages")}
    orders = {r["Id"]: r for r in q("select * from Orders")}
    print("öncelik değerleri:", collections.Counter(o["Priority"] for o in orders.values()), "konu örneği:", next(iter(orders.values()))["Category"])
    if len(messages) != len(sent):
        f.bad("bildirim sayısı tutmuyor", f"kabul edilen {len(sent)}, veritabanında {len(messages)}")
    emergency = lambda o: str(o["Priority"]) in ("3", "Emergency")
    caught = missed = false = calm = right = 0
    for code, person, alarm, flat in sent:
        m = messages.get(code)
        if m is None:
            f.bad("KAYIP bildirim", f"{code} {person['text'][:80]}")
            continue
        o = orders.get(m["WorkOrderId"])
        if o is None:
            f.bad("işe dönüşmeyen bildirim", f"{code} {person['text'][:80]}")
            continue
        if person["group"] in ("owner", "xss"):
            continue
        if person["emergency"]:
            # The office may have lowered or closed it since; the page the resident saw is the first decision.
            if alarm:
                caught += 1
            else:
                missed += 1
                f.bad("kaçan acil", f"[{person['group']}/{person.get('kind')}] {person['text']}")
        else:
            calm += 1
            if alarm:
                false += 1
                f.bad("yanlış alarm", f"[{person['group']}] {person['text']}")
            names = TRADES
            got = o["Category"] if isinstance(o["Category"], str) else names[o["Category"]]
            right += got in (person.get("category"), person.get("alt"))
    f.ok("acil yakalanan", caught)
    f.ok("acil toplam", caught + missed)
    f.ok("sıradan toplam", calm)
    f.ok("sıradan, yanlış alarm", false)
    f.ok("sıradan, konusu doğru", right)

    spends = [r for r in q("select * from Proposals") if r["Kind"] in (3, "Spend") and r["State"] in (1, "Executed")]
    expenses = q("select * from Expenses")
    if len(spends) != len(expenses):
        f.bad("PARA: harcama ile onay sayısı farklı", f"{len(spends)} onay, {len(expenses)} harcama")
    if len({e["QuoteId"] for e in expenses}) != len(expenses):
        f.bad("PARA: bir teklif iki kez harcandı", len(expenses))
    approvals = collections.defaultdict(list)
    for a in q("select * from Approvals"):
        approvals[a["ProposalId"]].append(a)
    replay(q, approvals)
    for e in expenses:
        people = {a["UserName"] for a in approvals[e["ProposalId"]]}
        if not people:
            f.bad("PARA: onaysız harcama", dict(e))
    f.ok("kaydedilen harcama", len(expenses))
    for r in q("select * from Transactions"):
        if r["State"] in (2, "Matched") and r["DecidedBy"] in (None, "kural", "sistem"):
            flat = q("select Block || '-' || No as Code from Units where Id=?", r["UnitId"])[0]["Code"]
            want = truth.get(r["Reference"])
            f.ok("banka: kendiliğinden eşleşen")
            if want != flat:
                f.bad("PARA: ödeme yanlış daireye yazıldı", f"{r['Description']} -> {flat}")
    stuck = [m for m in messages.values() if m["TriagedAtUtc"] is None]
    if stuck:
        f.bad("ayıklanmayan bildirim", len(stuck))
    f.ok("iş emri", len(orders))
    f.ok("denetim izi satırı", q("select count(*) as n from Audit")[0]["n"])
    db.close()


async def main():
    p = argparse.ArgumentParser()
    p.add_argument("--bots", required=True)
    p.add_argument("--width", type=int, default=48)
    p.add_argument("--seed", type=int, default=1)
    p.add_argument("--steps", type=int, default=60)
    p.add_argument("--show", type=int, default=12)
    a = p.parse_args()
    rnd = random.Random(a.seed)
    people = [r for r in rows(a.bots, "s-*.jsonl") if isinstance(r.get("text"), str)]
    print(f"{len(people)} sakin: {dict(collections.Counter(r['group'] for r in people))}")
    folder = pathlib.Path(tempfile.mkdtemp(prefix="kalabalik-"))
    password = secrets.token_urlsafe(12)
    digest = subprocess.run(["dotnet", str(DLL), "hash-password", password], capture_output=True, text=True, check=True).stdout.strip()
    staff = [("ayse", "manager"), ("mehmet", "manager"), ("zeynep", "manager"), ("denetci1", "auditor"), ("denetci2", "auditor")]
    env = {"NOBETCI_DB": str(folder / "n.db"), "NOBETCI_LLM": "offline", "NOBETCI_TRUSTED_PROXIES": "127.0.0.1, ::1", "NOBETCI_KEY": subprocess.run(["dotnet", str(DLL), "new-key"], capture_output=True, text=True, check=True).stdout.strip(),
           "NOBETCI_USERS": ";".join(f"{n}:{r}:{digest}" for n, r in staff), "AllowedHosts": "localhost"}
    sent = []
    with server(DLL, URL, env, folder / "sunucu.log"):
        async with Bot(URL, "10.9.9.9", f) as boss:
            await login(boss, "ayse", password)
            codes = await set_up(boss)
            csv, truth = statement(codes, rnd, 300)
            token, _ = await boss.token("/panel/banka")
            r = await boss.send("POST", "/panel/banka?handler=Upload", "ekstre", data={"__RequestVerificationToken": token}, files={"file": ("ekstre.csv", csv.encode(), "text/csv")})
        flats = list(codes)
        rnd.shuffle(flats)
        kinds = ["kod"] * 20 + ["takip"] * 20 + ["panel"] * 15 + ["giris"] * 15 + ["xss"] * 15 + ["csrf"] * 5 + ["protokol"] * 10
        jobs = [resident(i, person, flats[i % len(flats)], codes[flats[i % len(flats)]], sent, random.Random(a.seed * 7919 + i)) for i, person in enumerate(people)]
        jobs += [attacker(i, k, codes, random.Random(i), sent) for i, k in enumerate(kinds)]
        rnd.shuffle(jobs)
        await asyncio.gather(crowd(jobs, a.width), *(office(i, n, r, password, random.Random(1000 + i), a.steps) for i, (n, r) in enumerate(staff)))
        await asyncio.sleep(20)
        async with Bot(URL, "10.9.9.8", f) as boss:
            await login(boss, "denetci1", password)
            r = await boss.send("GET", "/panel/kayitlar")
            if "BOZUK" in r.text.upper() or r.status_code != 200:
                f.bad("denetim izi bozuk", plain(r.text)[:300])
        inspect(folder / "n.db", sent, truth)
    log = (folder / "sunucu.log").read_text(encoding="utf-8", errors="replace")
    for line in re.findall(r"^(?:fail|crit).*\n.*", log, re.M):
        f.bad("sunucu günlüğünde hata", re.sub(r"\s+", " ", line))
    f.report("Nöbetçi: kalabalık", a.show)
    print("klasör:", folder)


asyncio.run(main())
