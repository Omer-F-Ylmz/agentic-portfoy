"""Puts the central bank's bulletins of the last weeks next to the demo: python demo/kurlar.py <site folder>."""
import datetime
import pathlib
import sys
import time
import urllib.error
import urllib.request

BASE = "https://www.tcmb.gov.tr/kurlar/"
DAYS = 60


def fetch(name: str) -> bytes | None:
    for attempt in range(3):
        try:
            with urllib.request.urlopen(urllib.request.Request(BASE + name, headers={"User-Agent": "agentic-portfoy demo"}), timeout=20) as r:
                data = r.read(1_000_000)
                return data if b"<Tarih_Date" in data else None
        except urllib.error.HTTPError as e:
            if e.code == 404:
                return None
        except OSError:
            pass
        time.sleep(2 * (attempt + 1))
    return None


target = pathlib.Path(sys.argv[1]) / "kurlar"
today = fetch("today.xml")
if today is None:
    print("::warning::TCMB bülteni alınamadı; döviz kartı bu yayında kur göstermez.")
    sys.exit(0)
target.mkdir(parents=True, exist_ok=True)
(target / "today.xml").write_bytes(today)
found = 0
for back in range(DAYS):
    day = datetime.date.today() - datetime.timedelta(days=back)
    if day.weekday() > 4:
        continue
    name = f"{day:%Y%m}/{day:%d%m%Y}.xml"
    if (data := fetch(name)) is not None:
        (target / name).parent.mkdir(exist_ok=True)
        (target / name).write_bytes(data)
        found += 1
print(f"{found} bülten")
