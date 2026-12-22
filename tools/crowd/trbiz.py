"""Three hundred people type amounts, dates and identity numbers the way they are used to; the answers are checked by hand.

    python tools/crowd/trbiz.py [--people 300]

"By hand" means arithmetic written again here in Python, check digits generated here, and holidays from the independent
`holidays` package (pip install holidays). A refusal is always acceptable. A wrong number without a warning never is.
"""
import argparse
import asyncio
import datetime
import decimal
import json
import pathlib
import random
import re
import tempfile

import holidays

from common import ROOT, Bot, Findings, crowd, server

URL = "http://localhost:5322"
DLL = ROOT / "src/TrBiz.Mcp/bin/Release/net10.0/TrBiz.Mcp.dll"
D = decimal.Decimal
MONTHS = ["Ocak", "Şubat", "Mart", "Nisan", "Mayıs", "Haziran", "Temmuz", "Ağustos", "Eylül", "Ekim", "Kasım", "Aralık"]
f = Findings()


def cents(x):
    return x.quantize(D("0.01"), decimal.ROUND_HALF_UP)


async def call(bot, tool, args, label="araç"):
    r = await bot.send("POST", "/mcp", label, json={"jsonrpc": "2.0", "id": 1, "method": "tools/call", "params": {"name": tool, "arguments": args}}, headers={"Accept": "application/json, text/event-stream", "MCP-Protocol-Version": "2025-06-18"})
    text = r.text
    if "data:" in text[:200]:
        text = next(l[5:] for l in text.splitlines() if l.startswith("data:"))
    try:
        d = json.loads(text)
    except json.JSONDecodeError:
        return None, f"[{r.status_code}] {r.text[:150]}"
    if "error" in d:
        return None, str(d["error"].get("message"))
    res = d["result"]
    said = " ".join(c.get("text", "") for c in res.get("content", []))
    return (None, said) if res.get("isError") else (res.get("structuredContent") or json.loads(said), said)


def grouped(v, dot=".", comma=","):
    whole, _, part = f"{v:.2f}".partition(".")
    out = ""
    while len(whole) > 3:
        out, whole = dot + whole[-3:] + out, whole[:-3]
    return whole + out, part


def typed_amount(v, rnd):
    """(text, kind). Every form is something a person really types for the amount v."""
    g, part = grouped(v)
    whole = str(int(v))
    kurus = part != "00"
    forms = [(f"{g},{part}", "1.250,75"), (f"{whole},{part}", "1250,75"), (f"{g},{part} TL", "TL ile"), (f"₺{g},{part}", "₺ ile"), (f" {g},{part} ", "boşluklu"), (f"{g},{part}₺", "₺ sonda"), (f"{g},{part} tl", "tl küçük"),
             (f"{whole}.{part}", "1250.75"), (f"{grouped(v, ',')[0]}.{part}", "İngilizce 1,250.75"), (f"{g.replace('.', ' ')},{part}", "1 250,75"), (f"{g}.{part}", "1.250.75"), (f"TL {g},{part}", "TL başta"), (f"{g},{part} lira", "lira"), (f"{g.replace('.', chr(39))},{part}", "1'250,75")]
    if not kurus:
        forms += [(g, "1.250"), (whole, "1250"), (f"{g} TL", "1.250 TL"), (f"{g}-", "tire"), (f"{g},-", "1.250,-"), (grouped(v, ",")[0], "İngilizce 1,250"), (f"{whole},0", "tek hane")]
        if v >= 1000 and v % 1000 == 0:
            forms += [(f"{int(v) // 1000} bin", "bin"), (f"{int(v) // 1000}k", "k")]
    if part[1] == "0" and kurus:
        forms.append((f"{g},{part[0]}", "1.250,5"))
    return rnd.choice(forms)


def typed_date(d, rnd):
    return rnd.choice([(d.strftime("%d.%m.%Y"), "nokta"), (d.isoformat(), "iso"), (f"{d.day}.{d.month}.{d.year}", "sıfırsız"), (d.strftime("%d/%m/%Y"), "bölü"), (f"{d.day}/{d.month}/{d.year}", "bölü sıfırsız"), (d.strftime("%d-%m-%Y"), "tire"),
                       (f"{d.day} {MONTHS[d.month - 1]} {d.year}", "yazıyla"), (d.strftime("%d.%m.%y"), "iki haneli yıl"), (d.strftime("%d %m %Y"), "boşluk"), (d.isoformat() + "T00:00:00", "saatli")])


def tckn(rnd):
    d = [rnd.randint(1, 9)] + [rnd.randint(0, 9) for _ in range(8)]
    d.append((sum(d[0:9:2]) * 7 - sum(d[1:8:2])) % 10)
    d.append(sum(d) % 10)
    return "".join(map(str, d))


def vkn(rnd):
    d = [rnd.randint(0, 9) for _ in range(9)]
    total = 0
    for i, x in enumerate(d):
        p = (x + 9 - i) % 10
        q = p * 2 ** (9 - i) % 9
        total += 9 if p != 0 and q == 0 else q
    return "".join(map(str, d)) + str((10 - total % 10) % 10)


def iban(rnd):
    body = "".join(str(rnd.randint(0, 9)) for _ in range(5)) + "0" + "".join(str(rnd.randint(0, 9)) for _ in range(16))
    return f"TR{98 - int(body + '292700') % 97:02d}{body}"


MAKE = {"tckn": tckn, "vkn": vkn, "iban": iban}
TR = holidays.country_holidays("TR", years=[2025, 2026, 2027], categories=("public", "half_day"), language="tr")
FULL = holidays.country_holidays("TR", years=[2025, 2026, 2027], categories=("public",), language="tr")


async def person(n, rnd):
    async with Bot(URL, f"10.{n >> 8 & 255}.{n & 255}.9", f) as bot:
        for _ in range(3):
            v = rnd.choice([D(rnd.randint(1, 999)), D(rnd.randint(1, 99999)), D(rnd.randint(1, 400)) * 1000, D(rnd.randint(100, 99999999)) / 100, D(rnd.randint(10, 99999)) / 10])
            (text, form), rate, incl = typed_amount(v, rnd), rnd.choice([1, 10, 20]), rnd.random() < .5
            got, said = await call(bot, "calculate_vat", {"amount": text, "rate": rnd.choice([str(rate), f"%{rate}", f"{rate},0"]), "mode": "dahil" if incl else "haric"})
            if got is None:
                f.ok(f"tutar geri çevrildi: {form}")
            else:
                f.ok("tutar okundu")
                net = cents(v * 100 / (100 + rate)) if incl else v
                gross = v if incl else v + cents(v * rate / 100)
                have = {k.lower(): D(str(x)) for k, x in got.items() if isinstance(x, (int, float))}
                if (have["net"], have["gross"]) != (net, gross):
                    f.bad(f"YANLIŞ TUTAR ({form})", f"{text!r} ({v}) %{rate} {'dahil' if incl else 'hariç'} -> net {have['net']} brüt {have['gross']}, doğrusu {net} / {gross}")
        d = datetime.date(2025, 1, 1) + datetime.timedelta(days=rnd.randint(0, 1094))
        text, form = typed_date(d, rnd)
        got, said = await call(bot, "is_business_day", {"date": text})
        if got is None:
            f.ok(f"tarih geri çevrildi: {form}")
        else:
            f.ok("tarih okundu")
            low = {k.lower(): x for k, x in got.items()}
            want = d.weekday() < 5 and d not in FULL
            if low["date"] != d.isoformat():
                f.bad("YANLIŞ TARİH", f"{text} -> {low['date']}")
            elif low["isbusinessday"] != want:
                f.bad("iş günü farklı", f"{d} ({TR.get(d)}) -> {got}")
        a, b = sorted(datetime.date(2025, 1, 1) + datetime.timedelta(days=rnd.randint(0, 1094)) for _ in range(2))
        first = rnd.random() < .5
        got, said = await call(bot, "business_days_between", {"start": a.isoformat(), "end": b.isoformat(), "includeStart": first})
        want = sum(1 for i in range(0 if first else 1, (b - a).days + 1) if (x := a + datetime.timedelta(days=i)).weekday() < 5 and x not in FULL)
        if got is not None and {k.lower(): x for k, x in got.items()}["businessdays"] != want:
            f.bad("iş günü sayısı farklı", f"{a}..{b} ilk gün {first}: {got} , doğrusu {want}")
        kind = rnd.choice(list(MAKE))
        good = MAKE[kind](rnd)
        i = rnd.randrange(2 if kind == "iban" else 0, len(good))
        wrong = good[:i] + str((int(good[i]) + rnd.randint(1, 9)) % 10) + good[i + 1:]
        shown = rnd.choice([good, " ".join(good[j:j + 4] for j in range(0, len(good), 4)), good.lower(), f" {good} "])
        for value, valid in ((shown, True), (wrong, False)):
            got, said = await call(bot, "validate_identifier", {"type": kind, "value": value})
            low = {k.lower(): x for k, x in (got or {}).items()}
            if got is None or low["isvalid"] != valid:
                f.bad("kimlik denetimi yanlış", f"{kind} {'geçerli' if valid else 'tek hanesi bozuk'} -> {said[:160]}")
            if value.replace(" ", "").upper() in said.replace(" ", "").upper():
                f.bad("GİZLİLİK: numara maskesiz döndü", kind)
            f.ok("kimlik numarası")
        if rnd.random() < .3:
            v, job = D(rnd.randint(1, 500)) * 1000, rnd.choice([("danismanlik", 9), ("yapim_isleri", 4), ("temizlik_bahce", 9), ("yemek_organizasyon", 5), ("servis_tasimaciligi", 5)])
            got, said = await call(bot, "calculate_withholding", {"amount": grouped(v)[0], "vatRate": "20", "jobType": job[0]})
            low = {k.lower(): x for k, x in (got or {}).items()}
            want = cents(v * D("0.2") * job[1] / 10)
            if got is None or D(str(low["withheldvat"])) != want:
                f.bad("tevkifat farklı", f"{v} {job} -> {said[:200]}")
            f.ok("tevkifat")


async def hostile(n, rnd):
    async with Bot(URL, f"10.200.{n >> 8 & 255}.{n & 255}", f) as bot:
        tools = ["calculate_vat", "is_business_day", "business_days_between", "list_holidays", "validate_identifier", "calculate_withholding", "yok_boyle_arac", "__proto__", "../../etc/passwd"]
        junk = [None, True, -1, 1e308, [], {}, [1, 2], "", " ", "\u0000", "NaN", "Infinity", "-0", "9" * 64, "9" * 28 + ",99", "1e10", "0x10", "½", "١٢٣", "１２３", "A" * 60_000, "'; DROP TABLE x;--", "<script>", "31.02.2026", "2026-02-30", "00.00.0000", "9999-12-31", "0001-01-01", "29.02.2027", {"a": {"b": [1]}}]
        for _ in range(8):
            tool = rnd.choice(tools)
            args = {k: rnd.choice(junk) for k in rnd.sample(["amount", "rate", "mode", "date", "start", "end", "year", "type", "value", "vatRate", "jobType", "includeStart"], 6)}
            _, said = await call(bot, tool, args, "bozuk istek")
            if re.search(r"\bat [A-Za-z_]+\.[A-Za-z_]+.*\(|System\.|\.cs:line|C:\\\\", said or ""):
                f.bad("GÜVENLİK: iç hata ayrıntısı sızdı", f"{tool} {str(args)[:120]} -> {said[:200]}")
        for body, head in [(b"{", {}), (b"[]", {}), (b"null", {}), (b'{"jsonrpc":"2.0","id":1,"method":"yok"}', {}), (b"[" * 5000, {}), (b"\xff\xfe", {}), (b"x" * 70_000, {}), (b'{"jsonrpc":"2.0","id":1,"method":"tools/list"}', {"Origin": "https://kotu.example"}), (b'{"jsonrpc":"2.0","id":1,"method":"tools/list"}', {"Host": "kotu.example"})]:
            r = await bot.send("POST", "/mcp", content=body, headers={"Content-Type": "application/json", "Accept": "application/json, text/event-stream", **head})
            if "Origin" in head and r.status_code != 403 or "Host" in head and r.status_code != 400:
                f.bad("GÜVENLİK: yabancı kaynak kabul edildi", f"{head} {r.status_code}")
        f.ok("bozuk istek gönderen")


async def main():
    a = argparse.ArgumentParser()
    a.add_argument("--people", type=int, default=300)
    a.add_argument("--seed", type=int, default=1)
    a = a.parse_args()
    folder = pathlib.Path(tempfile.mkdtemp(prefix="kalabalik-t-"))
    with server(DLL, URL, {"TRBIZ_TRUSTED_PROXIES": "127.0.0.1, ::1", "AllowedHosts": "localhost"}, folder / "sunucu.log"):
        jobs = [person(i, random.Random(a.seed * 31 + i)) for i in range(a.people)] + [hostile(i, random.Random(i)) for i in range(max(5, a.people // 6))]
        random.Random(a.seed).shuffle(jobs)
        await crowd(jobs, 40)
    log = (folder / "sunucu.log").read_text(encoding="utf-8", errors="replace")
    for line in re.findall(r"^(?:fail|crit).*\n.*", log, re.M)[:20]:
        f.bad("sunucu günlüğünde hata", re.sub(r"\s+", " ", line))
    f.report("TrBiz MCP: kalabalık")
    print("klasör:", folder)


asyncio.run(main())
