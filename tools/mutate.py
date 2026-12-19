"""Hand-picked mutation check: applies each mutant, runs a test project, restores the file (with a fresh mtime).

    python tools/mutate.py tests/Avci.Tests mutants.json
mutants.json: [{"file": "...", "old": "...", "new": "...", "name": "..."}]
Exit code 1 if any mutant survives.
"""
import json
import os
import subprocess
import sys
import time

project, spec = sys.argv[1], sys.argv[2]
mutants = json.load(open(spec, encoding="utf-8"))
survivors = []
for m in mutants:
    path = m["file"]
    original = open(path, encoding="utf-8").read()
    if original.count(m["old"]) != 1:
        print("ATLANDI (eşleşme sayısı %d): %s" % (original.count(m["old"]), m["name"]))
        survivors.append(m["name"] + " (eşleşmedi)")
        continue
    try:
        with open(path, "w", encoding="utf-8", newline="") as fh:
            fh.write(original.replace(m["old"], m["new"]))
        build = subprocess.run(["dotnet", "build", project, "-nologo", "-v", "q", "--no-incremental"], capture_output=True, text=True, encoding="utf-8", errors="replace")
        if build.returncode != 0:
            print("DERLENMEDİ: %s" % m["name"])
            continue
        test = subprocess.run(["dotnet", "test", project, "--no-build", "-nologo"], capture_output=True, text=True, encoding="utf-8", errors="replace")
        killed = test.returncode != 0
        failed = [l.strip() for l in test.stdout.splitlines() if "Başarısız " in l and "[" in l][:3]
        print(("ÖLDÜ  " if killed else "YAŞADI") + " " + m["name"] + ("  <- " + "; ".join(failed) if killed else ""))
        if not killed:
            survivors.append(m["name"])
    finally:
        with open(path, "w", encoding="utf-8", newline="") as fh:
            fh.write(original)
        now = time.time()
        os.utime(path, (now, now))
subprocess.run(["dotnet", "build", project, "-nologo", "-v", "q", "--no-incremental"], capture_output=True)
print("yaşayan: %d/%d" % (len(survivors), len(mutants)))
sys.exit(1 if survivors else 0)
