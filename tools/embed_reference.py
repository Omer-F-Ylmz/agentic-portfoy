import hashlib
import json
import os
import sys
import urllib.request

import numpy as np
import onnxruntime as ort
from tokenizers import Tokenizer

REV = "e8f8c211226b894fcb81acc59f3b34ba3efd5f42"
BASE = f"https://huggingface.co/sentence-transformers/paraphrase-multilingual-MiniLM-L12-v2/resolve/{REV}/"
FILES = {"model.onnx": "onnx/model_quint8_avx2.onnx", "tokenizer.json": "tokenizer.json"}
SENTENCES = [
    "Saç kesimi ne kadar sürer?",
    "Randevumu nasıl iptal edebilirim?",
    "Pazar günü açık mısınız?",
]

cache = sys.argv[1]
os.makedirs(cache, exist_ok=True)
hashes = {}
for local, remote in FILES.items():
    path = os.path.join(cache, local)
    if not os.path.exists(path):
        # BASE and the names are constants above.
        # nosemgrep: python.lang.security.audit.dynamic-urllib-use-detected.dynamic-urllib-use-detected
        urllib.request.urlretrieve(BASE + remote, path)
    hashes[local] = hashlib.sha256(open(path, "rb").read()).hexdigest()

tok = Tokenizer.from_file(os.path.join(cache, "tokenizer.json"))
sess = ort.InferenceSession(os.path.join(cache, "model.onnx"))
names = [i.name for i in sess.get_inputs()]
out = []
for s in SENTENCES:
    enc = tok.encode(s)
    ids = np.array([enc.ids], dtype=np.int64)
    mask = np.array([enc.attention_mask], dtype=np.int64)
    feeds = {"input_ids": ids, "attention_mask": mask}
    if "token_type_ids" in names:
        feeds["token_type_ids"] = np.zeros_like(ids)
    h = sess.run(None, feeds)[0][0]
    v = (h * mask[0][:, None]).sum(0) / mask[0].sum()
    v = v / np.linalg.norm(v)
    out.append({"text": s, "ids": enc.ids, "vector": [round(float(x), 6) for x in v]})

print(json.dumps({"hashes": hashes, "inputs": names, "samples": out}, ensure_ascii=False))
