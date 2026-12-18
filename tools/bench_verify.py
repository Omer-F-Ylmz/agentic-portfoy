"""Applies every bench PR to a fresh copy of bench/, builds it with SARIF output and runs the bench tests.

Writes bench/prs/verify.json (compiles, tests pass/fail, analyzer hits on the PR's added lines) and copies
the SARIF logs of a few PRs into tests/PrReview.Tests/fixtures for the analyzer-layer tests.
Run: python -I tools/bench_verify.py
"""
import json
import pathlib
import shutil
import subprocess
import sys
import tempfile
import time

ROOT = pathlib.Path(__file__).resolve().parent.parent
PRS = ROOT / "bench" / "prs"
FIXTURES = ROOT / "tests" / "PrReview.Tests" / "fixtures"
KEEP_SARIF = {"B04", "B16", "B20", "C04"}


def run(cwd, *args, check=False, timeout=600):
    return subprocess.run(list(args), cwd=cwd, capture_output=True, stdin=subprocess.DEVNULL, timeout=timeout, check=check)


def git(cwd, *args):
    return run(cwd, "git", "-c", "core.hooksPath=", "-c", "core.autocrlf=false", *args, check=True)


def hunk_lines(patch):
    """Returns {path: {new_line: is_added}} for every new-side line inside a hunk."""
    result, path, new_ln = {}, None, 0
    for line in patch.split("\n"):
        if line.startswith("+++ "):
            path = line[6:] if line.startswith("+++ b/") else None
        elif line.startswith("@@ "):
            new_ln = int(line.split("+")[1].split(",")[0].split(" ")[0])
        elif path and line.startswith("+"):
            result.setdefault(path, {})[new_ln] = True
            new_ln += 1
        elif path and (line.startswith(" ") or line == ""):
            result.setdefault(path, {})[new_ln] = False
            new_ln += 1
    return result


def sarif_hits(sarif_path, repo, added):
    hits = []
    if not sarif_path.exists():
        return hits
    data = json.loads(sarif_path.read_text(encoding="utf-8-sig"))
    for run_ in data.get("runs", []):
        for r in run_.get("results", []):
            for loc in r.get("locations", []):
                phys = loc.get("physicalLocation", {})
                uri = phys.get("artifactLocation", {}).get("uri", "")
                line = phys.get("region", {}).get("startLine")
                p = uri.replace("file:///", "").replace("%20", " ")
                try:
                    rel = pathlib.Path(p).resolve().relative_to(repo.resolve()).as_posix()
                except ValueError:
                    continue
                if line in added.get(rel, {}):
                    hits.append(dict(id=r.get("ruleId"), level=r.get("level"), file=rel, line=line, on_added_line=added[rel][line]))
    uniq = {(h["id"], h["file"], h["line"]): h for h in hits}
    return sorted(uniq.values(), key=lambda h: (h["file"], h["line"], h["id"]))


PROPS = """<Project>
  <PropertyGroup Condition="'$(PrrSarifDir)' != ''">
    <ErrorLog>$(PrrSarifDir)/$(MSBuildProjectName)-$([System.Guid]::NewGuid().ToString('N')).sarif,version=2.1</ErrorLog>
  </PropertyGroup>
</Project>
"""


def merge_sarif(files):
    merged = {"$schema": "http://json.schemastore.org/sarif-2.1.0", "version": "2.1.0", "runs": []}
    for f in files:
        merged["runs"] += json.loads(f.read_text(encoding="utf-8-sig")).get("runs", [])
    return merged


def main():
    results = {}
    FIXTURES.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="bench-verify-") as tmp:
        tmp = pathlib.Path(tmp)
        shutil.copy2(ROOT / "Directory.Build.props", tmp / "Directory.Build.props")
        for sub in ("bench/Ledger", "bench/Ledger.Tests"):
            for f in (ROOT / sub).glob("*.*"):
                if f.suffix in (".cs", ".csproj"):
                    dest = tmp / sub / f.name
                    dest.parent.mkdir(parents=True, exist_ok=True)
                    dest.write_bytes(f.read_bytes().replace(b"\r\n", b"\n"))
        git(tmp, "init", "-q")
        git(tmp, "-c", "user.email=b@x", "-c", "user.name=b", "add", "-A")
        git(tmp, "-c", "user.email=b@x", "-c", "user.name=b", "commit", "-q", "-m", "base")
        only = set(sys.argv[1:])
        for pr_dir in sorted(p for p in PRS.iterdir() if p.is_dir()):
            pid = pr_dir.name
            if only and pid not in only:
                continue
            patch = (pr_dir / "change.patch").read_bytes().decode("utf-8").replace("\r\n", "\n")
            (tmp / "change.patch").write_bytes(patch.encode("utf-8"))
            git(tmp, "apply", "--whitespace=nowarn", "change.patch")
            (tmp / "change.patch").unlink()
            sarif_dir = pathlib.Path(tempfile.mkdtemp(prefix="bench-sarif-"))
            props = sarif_dir / "prr.props"
            props.write_text(PROPS, encoding="utf-8")
            t0 = time.time()
            build = run(tmp, "dotnet", "build", "bench/Ledger.Tests", "--no-incremental", "-nologo", "-v", "q",
                        f"-p:PrrSarifDir={sarif_dir}", f"-p:CustomBeforeMicrosoftCommonProps={props}")
            build_s = round(time.time() - t0, 1)
            test = run(tmp, "dotnet", "test", "bench/Ledger.Tests", "--no-build", "-nologo", "-v", "q") if build.returncode == 0 else None
            hits = []
            for s in sorted(sarif_dir.glob("*.sarif")):
                hits += sarif_hits(s, tmp, hunk_lines(patch))
            sarif = merge_sarif(sorted(sarif_dir.glob("*.sarif")))
            results[pid] = dict(compiles=build.returncode == 0, tests_pass=bool(test and test.returncode == 0),
                                build_seconds=build_s, analyzer_hits=hits)
            if pid in KEEP_SARIF:
                data = sarif
                for r in data["runs"]:
                    r["tool"]["driver"].pop("rules", None)
                text = json.dumps(data, ensure_ascii=False, indent=1).replace(tmp.resolve().as_uri(), "file:///REPO").replace(str(tmp.resolve()).replace("\\", "\\\\"), "REPO")
                (FIXTURES / f"{pid}.sarif").write_text(text + "\n", encoding="utf-8")
            shutil.rmtree(sarif_dir, ignore_errors=True)
            print(pid, results[pid]["compiles"], results[pid]["tests_pass"], [h["id"] for h in hits], flush=True)
            git(tmp, "checkout", "--", ".")
            git(tmp, "clean", "-fdq", "-e", "bin", "-e", "obj")
    if only:
        return
    (PRS / "verify.json").write_text(json.dumps(results, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")


if __name__ == "__main__":
    main()
