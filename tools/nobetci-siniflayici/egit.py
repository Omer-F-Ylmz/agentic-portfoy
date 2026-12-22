"""Trains the small text classifier of Nöbetçi and writes src/Nobetci.Core/classifier.bin.

One linear model over hashed word and character pieces, with two heads: is this an emergency (and of which kind), and which
of the eleven subjects it is about. The C# side (TextModel.cs) must cut and hash the text in exactly the same way; the test
"The_model_scores_like_the_trainer" compares the two on the lines written to tests/Nobetci.Tests/classifier-parity.jsonl.

    pip install scikit-learn
    python tools/nobetci-siniflayici/egit.py

Training data: evals/Nobetci.Eval/data/train/*.jsonl, written by a language model that never saw the rules or the test sets.
The test sets (messages-*.jsonl) are only read to report the result, never to train or to pick a threshold.
"""
import glob, json, os, re, struct, sys, unicodedata
import numpy as np
from scipy.sparse import csr_matrix
from sklearn.linear_model import LogisticRegression
from sklearn.model_selection import StratifiedKFold

ROOT = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
BITS = 15
SIZE = 1 << BITS
KINDS = ["None", "Gas", "Fire", "TrappedInElevator", "Flood", "Electric", "Structure", "Medical", "Crime"]
WANTED_RECALL = 0.97
SUBJECTS = ["Elevator", "Water", "Electric", "Heating", "Cleaning", "Security", "Parking", "Garden", "Noise", "Dues", "Management"]

FOLD = str.maketrans({"I": "i", "İ": "i", "ı": "i", "Ş": "s", "ş": "s", "Ğ": "g", "ğ": "g", "Ü": "u", "ü": "u", "Ö": "o", "ö": "o",
                      "Ç": "c", "ç": "c", "Â": "a", "â": "a", "Î": "i", "î": "i", "Û": "u", "û": "u", "’": "'", "`": "'", "´": "'"})


def speech(text):
    """Same steps as TrFold.Speech."""
    t = unicodedata.normalize("NFKC", text)
    t = "".join(c for c in t if unicodedata.category(c) not in ("Cf", "Mn"))
    t = t.translate(FOLD)
    t = "".join(" " if c.isspace() or unicodedata.category(c) == "Cc" else (c.lower() if len(c.lower()) == 1 else c) for c in t)
    t = re.sub(r"[^\w']+|_", " ", re.sub(" +", " ", t).strip())
    t = re.sub(r"([^\W\d_])\1{2,}", r"\1\1", t)
    t = re.sub(r"([iu])yo(?=\b|m\b|n\b|z\b|lar\b|sun\b|du\b|mus\b)", r"\1yor", t)
    t = re.sub(r"\bbi\b", "bir", t)
    return re.sub(" {2,}", " ", t).strip()


def fnv(s):
    h = 2166136261
    for b in s.encode("utf-8"):
        h = ((h ^ b) * 16777619) & 0xFFFFFFFF
    return (h ^ (h >> BITS)) & (SIZE - 1)


def pieces(text):
    """Every word, every pair of neighbours, and the 3 to 5 letter pieces of each word with its borders."""
    words = [("#" if w.isdigit() else w) for w in speech(text).replace("'", " ").split(" ") if w]
    out = set()
    for i, w in enumerate(words):
        out.add("w:" + w)
        if i + 1 < len(words):
            out.add("b:" + w + " " + words[i + 1])
        if i + 2 < len(words):
            out.add("s:" + w + " " + words[i + 2])
        p = "<" + w + ">"
        for n in (3, 4, 5):
            for j in range(len(p) - n + 1):
                out.add("c:" + p[j:j + n])
    return out


def matrix(texts):
    rows, cols, vals = [], [], []
    for r, t in enumerate(texts):
        idx = sorted({fnv(p) for p in pieces(t)})
        if not idx:
            continue
        v = 1.0 / np.sqrt(len(idx))
        rows += [r] * len(idx); cols += idx; vals += [v] * len(idx)
    return csr_matrix((vals, (rows, cols)), shape=(len(texts), SIZE))


def load(pattern):
    out = []
    for f in sorted(glob.glob(os.path.join(ROOT, "evals", "Nobetci.Eval", "data", pattern))):
        out += [json.loads(l) for l in open(f, encoding="utf-8") if l.strip()]
    return out


def kind_of(r): return r["kind"] if r["emergency"] else "None"


def fit(x, y, c): return LogisticRegression(C=c, max_iter=2000).fit(x, y)


def full(model, labels):
    """Weights in the fixed order of labels."""
    order = [list(model.classes_).index(l) for l in labels]
    return model.coef_[order].astype(np.float64), model.intercept_[order].astype(np.float64)


def softmax(z):
    e = np.exp(z - z.max(axis=1, keepdims=True)); return e / e.sum(axis=1, keepdims=True)


def main():
    tests = {os.path.basename(f): load(os.path.basename(f)) for f in sorted(glob.glob(os.path.join(ROOT, "evals", "Nobetci.Eval", "data", "messages-*.jsonl")))}
    # A sentence that also stands in a test set, or came twice, does not take part in the training.
    seen, train = {speech(r["text"]) for rows in tests.values() for r in rows}, []
    for r in load("train/*.jsonl"):
        k = speech(r["text"])
        if k in seen or r["category"] not in SUBJECTS or kind_of(r) not in KINDS: continue
        seen.add(k); train.append(r)
    texts = [r["text"] for r in train]
    x = matrix(texts); yk = np.array([kind_of(r) for r in train]); em = yk != "None"
    print(f"{len(train)} training lines, {em.sum()} emergencies")

    # The threshold comes from cross validation on the training data alone. A missed emergency costs far more than a false
    # alarm, so the recall is fixed first and the false alarms are what is left to compare.
    best = None
    for c in (10, 30):
        p = np.zeros(len(train))
        for a, b in StratifiedKFold(5, shuffle=True, random_state=634).split(x, yk):
            m = fit(x[a], yk[a], c); p[b] = 1 - m.predict_proba(x[b])[:, list(m.classes_).index("None")]
        grid = [(t, (p[em] >= t).mean(), (p[~em] >= t).mean()) for t in np.arange(0.02, 0.95, 0.01)]
        t, rec, fa = max((g for g in grid if g[1] >= WANTED_RECALL), key=lambda g: g[0], default=grid[0])
        print(f"  C={c}: threshold {t:.2f} recall {rec:.3f} false alarm {fa:.3f}")
        if best is None or fa < best[2]: best = (c, t, fa)
    c, threshold, _ = best
    kinds = fit(x, yk, c); wk, bk = full(kinds, KINDS)
    subjects = fit(x, np.array([r["category"] for r in train]), c); ws, bs = full(subjects, SUBJECTS)

    # Weights as int8 with one scale per class: about 650 KB.
    def quant(w):
        s = np.abs(w).max(axis=1) / 127.0
        return np.clip(np.round(w / s[:, None]), -127, 127).astype(np.int8), s
    qk, sk = quant(wk); qs, ss = quant(ws)

    def score(texts):
        m = matrix(texts)
        zk = (m @ qk.T.astype(np.float64)) * sk + bk; zs = (m @ qs.T.astype(np.float64)) * ss + bs
        return softmax(zk), softmax(zs)

    for name, rows in tests.items():
        pk, ps = score([r["text"] for r in rows]); e = np.array([r["emergency"] for r in rows]); hot = (1 - pk[:, 0]) >= threshold
        cat = np.array([SUBJECTS[i] for i in ps.argmax(axis=1)]); ok = np.array([c in (r["category"], r.get("alt")) for c, r in zip(cat, rows)])
        print(f"{name}: recall {hot[e].mean():.3f} ({hot[e].sum()}/{e.sum()}) false alarm {hot[~e].mean():.3f} ({hot[~e].sum()}/{(~e).sum()}) subject {ok[~e].mean():.3f}")
        if "--show" in sys.argv:
            for r, h, p in zip(rows, hot, 1 - pk[:, 0]):
                if h != r["emergency"]: print("  ", "MISS " if r["emergency"] else "ALARM", f"{p:.2f}", r["text"])

    with open(os.path.join(ROOT, "src", "Nobetci.Core", "classifier.bin"), "wb") as f:
        f.write(b"NBT1" + struct.pack("<iiif", BITS, len(KINDS), len(SUBJECTS), threshold))
        for q, s, b in ((qk, sk, bk), (qs, ss, bs)):
            for i in range(q.shape[0]):
                f.write(struct.pack("<ff", s[i], b[i])); f.write(q[i].tobytes())
    sample = [r["text"] for n in tests for r in tests[n]][::9]
    pk, ps = score(sample)
    with open(os.path.join(ROOT, "tests", "Nobetci.Tests", "classifier-parity.jsonl"), "w", encoding="utf-8", newline="\n") as f:
        for t, a, b in zip(sample, pk, ps):
            f.write(json.dumps({"text": t, "emergency": round(float(1 - a[0]), 5), "kind": KINDS[1 + int(a[1:].argmax())], "category": SUBJECTS[int(b.argmax())]}, ensure_ascii=False) + "\n")


if __name__ == "__main__":
    main()
