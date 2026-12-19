"""Builds avci-local/canli30.jsonl: a stratified sample of real businesses with websites from the local AVCI data.

The output folder is gitignored (KVKK): real business data never enters the repository. Only aggregate numbers are
reported. Usage: python tools/avci_live_sample.py <adaylar.json> [n]
"""
import collections
import json
import os
import random
import sys

src = sys.argv[1]
n = int(sys.argv[2]) if len(sys.argv) > 2 else 30
items = json.load(open(src, encoding="utf-8"))
with_site = [it for it in items if isinstance(it.get("site"), str) and it["site"].startswith("http")
             and not any(s in it["site"] for s in ("instagram.com", "facebook.com", "wa.me", "linktr.ee", "google.com", "business.site"))]
groups = collections.defaultdict(list)
for it in with_site:
    groups[it.get("kategori") or "diger"].append(it)
rng = random.Random(20261219)
order = sorted(groups)
picked, seen_hosts = [], set()
while len(picked) < n and any(groups.values()):
    for g in order:
        if len(picked) >= n or not groups[g]:
            continue
        it = groups[g].pop(rng.randrange(len(groups[g])))
        host = it["site"].split("/")[2].lower().removeprefix("www.")
        if host in seen_hosts:
            continue
        seen_hosts.add(host)
        picked.append(it)
root = os.path.join(os.path.dirname(__file__), "..", "avci-local")
os.makedirs(root, exist_ok=True)
with open(os.path.join(root, "canli30.jsonl"), "w", encoding="utf-8", newline="\n") as fh:
    for i, it in enumerate(picked, 1):
        fh.write(json.dumps({"id": f"c{i:02d}", "name": it["ad"], "sector": it.get("kategori") or "", "website": it["site"]}, ensure_ascii=False) + "\n")
print(len(picked), "işletme,", len({it.get("kategori") for it in picked}), "kategori")
