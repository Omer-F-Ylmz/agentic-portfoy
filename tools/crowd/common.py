"""Shared parts of the crowd test: a local server under test, one HTTP client per bot, and a place for findings."""
import asyncio
import collections
import contextlib
import html
import json
import os
import pathlib
import re
import subprocess
import sys
import time

import httpx

ROOT = pathlib.Path(__file__).resolve().parents[2]
sys.stdout.reconfigure(encoding="utf-8")


def rows(folder, pattern):
    """Reads the bots. A model wrote these lines, so a broken one is skipped and counted, not trusted."""
    out, broken = [], 0
    for path in sorted(pathlib.Path(folder).glob(pattern)):
        for line in path.read_text(encoding="utf-8").splitlines():
            line = line.strip().rstrip(",")
            if not line.startswith("{"):
                continue
            try:
                row = json.loads(line)
            except json.JSONDecodeError:
                broken += 1
                continue
            row["group"] = path.stem.split("-", 1)[1]
            out.append(row)
    if broken:
        print(f"{broken} okunamayan satır atlandı")
    return out


class Findings:
    def __init__(self):
        self.counts = collections.Counter()
        self.items = collections.defaultdict(list)
        self.times = collections.defaultdict(list)

    def ok(self, name, n=1):
        self.counts[name] += n

    def bad(self, name, detail):
        self.items[name].append(str(detail)[:400])

    def took(self, name, seconds):
        self.times[name].append(seconds)

    def report(self, title, show=12):
        print(f"\n## {title}\n", flush=True)
        for name, n in sorted(self.counts.items()):
            print(f"- {name}: {n}")
        for name, t in sorted(self.times.items()):
            t = sorted(t)
            print(f"- süre, {name}: n={len(t)} p50={t[len(t) // 2] * 1000:.0f} ms p95={t[int(len(t) * .95)] * 1000:.0f} ms en çok={t[-1] * 1000:.0f} ms")
        print(f"\n### Bulgular: {sum(len(v) for v in self.items.values())}\n")
        for name, found in sorted(self.items.items(), key=lambda x: -len(x[1])):
            print(f"- **{name}** ({len(found)})")
            for d in found[:show]:
                print(f"    - {d}")


@contextlib.contextmanager
def server(dll, url, env, log):
    """Runs one web project on this machine only and stops exactly that process afterwards."""
    dll = pathlib.Path(dll)
    full = {**os.environ, "ASPNETCORE_URLS": url, "ASPNETCORE_ENVIRONMENT": "Production", **env}
    full.pop("AllowedHosts", None)
    with open(log, "w", encoding="utf-8") as out:
        p = subprocess.Popen(["dotnet", str(dll)], cwd=dll.parents[3], env=full, stdout=out, stderr=subprocess.STDOUT, creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0))
        try:
            for _ in range(240):
                if p.poll() is not None:
                    raise RuntimeError(f"sunucu açılmadı, bkz. {log}")
                try:
                    if httpx.get(url + "/health", timeout=2).status_code == 200:
                        break
                except httpx.HTTPError:
                    time.sleep(0.5)
            else:
                raise RuntimeError("sunucu iki dakikada açılmadı")
            yield p
        finally:
            p.terminate()
            p.wait(20)


TOKEN = re.compile(r'name="__RequestVerificationToken"[^>]*value="([^"]+)"')
NOTE = re.compile(r'<p class="note[^"]*"[^>]*>(.*?)</p>', re.S)
TAGS = re.compile(r"<[^>]+>")


def plain(fragment):
    return re.sub(r"\s+", " ", html.unescape(TAGS.sub(" ", fragment))).strip()


class Bot:
    """One visitor with an address and cookies of its own."""

    def __init__(self, url, ip, found, transport=None):
        self.found, self.ip = found, ip
        self.http = httpx.AsyncClient(base_url=url, headers={"X-Forwarded-For": ip}, timeout=90, verify=False, follow_redirects=False, transport=transport)

    async def __aenter__(self):
        return self

    async def __aexit__(self, *_):
        await self.http.aclose()

    async def send(self, method, path, label=None, **kw):
        t = time.perf_counter()
        r = await self.http.request(method, path, **kw)
        if label:
            self.found.took(label, time.perf_counter() - t)
        if r.status_code >= 500:
            self.found.bad("sunucu hatası (5xx)", f"{method} {path} -> {r.status_code} {str(kw)[:200]}")
        return r

    async def token(self, path):
        r = await self.send("GET", path)
        m = TOKEN.search(r.text)
        return (m.group(1) if m else "", r)

    async def post(self, path, data, page=None, label=None, **kw):
        """Opens the page like a person, then sends its form."""
        token, _ = await self.token(page or path.split("?")[0])
        return await self.send("POST", path, label, data={**data, "__RequestVerificationToken": token}, **kw)

    async def act(self, path, data, page=None, label=None):
        """Sends a panel form and returns the message the page shows after the redirect."""
        r = await self.post(path, data, page, label)
        if r.status_code in (301, 302):
            r = await self.send("GET", r.headers["location"])
        m = NOTE.search(r.text)
        return plain(m.group(1)) if m else "", r


async def crowd(jobs, width):
    """Runs the coroutines with at most `width` people at the door at once."""
    gate = asyncio.Semaphore(width)

    async def one(job):
        async with gate:
            await job

    for ex in await asyncio.gather(*(one(j) for j in jobs), return_exceptions=True):
        if isinstance(ex, BaseException):
            print("düzenek hatası:", repr(ex)[:300])
