"""Owners of small businesses hand in their own web pages, and AVCI says what is missing on them.

    python tools/crowd/avci.py --bots <folder with w-*.jsonl> [--render]

Each owner also said what a careful visitor finds on the page. The worst mistake AVCI can make is an offer that says "you have no
WhatsApp button" to somebody who has one, so a wrong "absent" is counted apart from everything else.
"""
import argparse
import collections
import json
import pathlib
import re
import subprocess
import tempfile

from common import ROOT, Findings, rows

BENCH = ROOT / "evals/Avci.Bench/bin/Release/net10.0/Avci.Bench.dll"
NAMES = {"whatsapp": "whatsapp", "social": "social", "contact": "contact", "booking": "booking", "analytics": "analytics", "schema": "local-schema", "menu": "menu-catalog", "shop": "ecommerce", "mobile": "mobile", "maintenance": "maintenance"}
f = Findings()


def truth(row):
    has = row["has"]
    word = {True: "Present", False: "Absent", None: "n/a"}
    t = {NAMES[k]: word[has.get(k)] for k in NAMES}
    year = has.get("year")
    t["freshness"] = "Unknown" if not isinstance(year, int) else "Present" if year >= 2025 else "Absent" if year <= 2023 else "Unknown"
    return t


def main():
    a = argparse.ArgumentParser()
    a.add_argument("--bots", required=True)
    a.add_argument("--render", action="store_true")
    a = a.parse_args()
    owners = [r for r in rows(a.bots, "w-*.jsonl") if isinstance(r.get("html"), str) and isinstance(r.get("has"), dict)]
    print(f"{len(owners)} site: {dict(collections.Counter(r['group'] for r in owners))}")
    folder = pathlib.Path(tempfile.mkdtemp(prefix="kalabalik-a-"))
    sites = []
    for i, r in enumerate(owners):
        sid = f"s{i:03d}"
        (folder / sid).mkdir()
        (folder / sid / "index.html").write_text(r["html"], encoding="utf-8", newline="\n")
        t = truth(r)
        sites.append({"id": sid, "sector": r["sector"], "url": f"https://{sid}.ornek.test/", "status": 200, "truncated": False, "pages": ["index.html"], "assets": [], "js_only": [], "expected": t, "expected_norender": t, "expected_render": t})
    (folder / "truth.json").write_text(json.dumps({"year": 2026, "sites": sites}, ensure_ascii=False), encoding="utf-8")
    out = subprocess.run(["dotnet", str(BENCH), "--sites", str(folder), *(["--render"] if a.render else [])], cwd=ROOT, capture_output=True).stdout.decode("utf-8", "replace").replace("\r\n", "\n")
    parts = re.split(r"\n(?=[^\n|-][^\n]*, beklentiden sapan hücreler:)", out)
    name = "Chromium ile çizilmiş" if a.render else "tarayıcı yok"
    if name not in out:
        raise SystemExit("bench çıktısı okunamadı: " + out[-500:])
    part = next((p for p in parts[1:] if name in p.split("\n", 1)[0]), "")
    asked = collections.Counter()
    for s in sites:
        for d, v in s["expected"].items():
            if v in ("Present", "Absent"):
                asked[(d, v)] += 1
    off = collections.Counter()
    for sid, d, want, got, why in re.findall(r"- (s\d+) `([\w-]+)`: beklenen ([\w/]+), çıkan ([\w/]+) \((.*)\)", part):
        r = owners[int(sid[1:])]
        off[(d, want, got)] += 1
        line = f"{sid} [{r['group']}/{r['sector']}] {d}: {why} | sahibi: {r.get('why')}"
        if want == "Present" and got == "Absent":
            f.bad("YANLIŞ YOKLUK: sitede olan şeye yok dedi", line)
        elif want == "Absent" and got == "Present":
            f.bad("olmayan şeye var dedi", line)
        elif want == "Unknown" and got == "Absent":
            f.bad("belirsiz şeye yok dedi", line)
    for (d, v), n in sorted(asked.items()):
        wrong = {g: off[(d, v, g)] for g in ("Present", "Absent", "Unknown", "n/a") if off[(d, v, g)]}
        f.ok(f"{d}, gerçekte {'var' if v == 'Present' else 'yok'}: {n - sum(wrong.values())}/{n} doğru" + (f" {wrong}" if wrong else ""), n)
    f.report("AVCI: kalabalık" + (" (çizilmiş)" if a.render else ""), 40)
    print("klasör:", folder)


main()
