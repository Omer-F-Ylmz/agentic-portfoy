"""Writes the sample data of the demo pages from the files that the benchmarks use: python demo/veri.py <site folder>."""
import json
import pathlib
import re
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
SITE = pathlib.Path(sys.argv[1]) if len(sys.argv) > 1 else ROOT / "demo" / "site"


def text(path: pathlib.Path) -> str:
    return path.read_text(encoding="utf-8-sig").replace("\r\n", "\n")


def changes() -> dict:
    items = []
    for folder in sorted((ROOT / "bench" / "prs").iterdir()):
        if not (folder / "change.patch").exists():
            continue
        expected = json.loads(text(folder / "expected.json"))
        recording = folder / "recording.json"
        items.append({
            "id": folder.name, "baslik": expected["title"], "yama": text(folder / "change.patch"),
            "hatalar": [{"yol": b["file"], "satir": b["line"], "ozet": b["summary"]} for b in expected["bugs"]],
            "kayit": json.loads(text(recording)) if recording.exists() else None,
        })
    return {"degisiklikler": items, "depo": {f"bench/Ledger/{f.name}": text(f) for f in sorted((ROOT / "bench" / "Ledger").glob("*.cs"))}}


WORDS = {
    "analytics": "ölçüm", "booking": "rezervasyon", "contact": "iletişim", "maintenance": "bakım", "menu": "menü", "mobile": "telefona uyum", "schema": "işletme verisi",
    "shop": "satış", "social": "sosyal medya", "whatsapp": "WhatsApp", "year": "yıl", "true": "var", "false": "yok", "null": "bilinmiyor",
}


def plain(note: str) -> str:
    """The owners' notes name the fields of their answer sheet; a visitor reads words."""
    note = note.replace("booking'i false yapar", "rezervasyon sayılmaz")

    def word(m: re.Match) -> str:
        t = WORDS[m[0].lower()]
        return ("İ" if t[0] == "i" else t[0].upper()) + t[1:] if m[0][0].isupper() else t

    return re.sub(r"\b(?:" + "|".join(WORDS) + r")\b(?!\.com|:)", word, note, flags=re.IGNORECASE)


def sites() -> list:
    items = [json.loads(line) for line in text(ROOT / "bench" / "avci-crowd.jsonl").splitlines() if line.strip()]
    # AuditBenchTests makes the same exception: the page describes a product, not the business, and its owner calls the label debatable.
    next(s for s in items if s["id"] == "k31")["has"]["schema"] = "tartışmalı"
    for s in items:
        s["why"] = plain(s["why"])
    return items


for name, data in (("prr", changes()), ("avci", sites())):
    target = SITE / name / "veri.json"
    target.write_text(json.dumps(data, ensure_ascii=False, separators=(",", ":")), encoding="utf-8")
    print(target, target.stat().st_size)
