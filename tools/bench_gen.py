"""Generates bench/prs/<id>/{change.patch,expected.json} from the edit list below.

Each PR is a set of exact text edits against the base bench/Ledger sources. The patch is produced by
real `git diff`, and the expected line of every seeded bug is located by a unique marker in the new file.
Run: python -I tools/bench_gen.py
"""
import json
import pathlib
import shutil
import subprocess
import sys
import tempfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
OUT = ROOT / "bench" / "prs"
L = "bench/Ledger/"
T = "bench/Ledger.Tests/"

PRS = [
    # ---------------- seeded bugs ----------------
    dict(id="B01", title="Allocate: daha adil kuruş dağıtımı", file=L + "Money.cs",
         edits=[("(i < remainder ? 1 : 0)", "(i <= remainder ? 1 : 0)")],
         bugs=[("i <= remainder", "correctness", "Kalan kuruş bir parça fazla dağıtılıyor; toplam tutar artar")]),
    dict(id="B02", title="İş günü sayımına bitiş günü dahil", file=L + "DateMath.cs",
         edits=[("d < to; d = d.AddDays(1)", "d <= to; d = d.AddDays(1)")],
         bugs=[("d <= to;", "correctness", "Bitiş günü artık sayılıyor; sözleşme 'bitiş hariç'")]),
    dict(id="B03", title="Money.Add sadeleştirme", file=L + "Money.cs",
         edits=[("        EnsureSameCurrency(other);\n        return this with { Amount = Amount + other.Amount };",
                 "        return this with { Amount = Amount + other.Amount };")],
         bugs=[("return this with { Amount = Amount + other.Amount };", "correctness", "Para birimi kontrolü kaldırıldı; TRY + USD toplanır")]),
    dict(id="B04", title="Hesap sahibi isteğe bağlı", file=L + "Account.cs",
         edits=[("public Account(string id, string owner, string currency)", "public Account(string id, string? owner, string currency)"),
                ("        ArgumentException.ThrowIfNullOrWhiteSpace(owner);\n", "")],
         bugs=[("Owner = owner.Trim();", "null-safety", "owner artık null olabilir; Trim() NullReferenceException atar")]),
    dict(id="B05", title="FindByAccount sorgusunu basitleştir", file=L + "Storage.cs",
         edits=[("        cmd.CommandText = \"SELECT day, description, amount FROM entries WHERE account = $a ORDER BY day\";\n        cmd.Parameters.AddWithValue(\"$a\", account);",
                 "        cmd.CommandText = \"SELECT day, description, amount FROM entries WHERE account = '\" + account + \"' ORDER BY day\";")],
         bugs=[("WHERE account = '\" + account", "security", "SQL enjeksiyonu: hesap kimliği sorguya birleştiriliyor")]),
    dict(id="B06", title="Ek dosya yol kontrolünü sadeleştir", file=L + "Storage.cs",
         edits=[("        var prefix = _root.EndsWith(Path.DirectorySeparatorChar) ? _root : _root + Path.DirectorySeparatorChar;\n        if (!full.StartsWith(prefix, StringComparison.Ordinal))\n            throw new UnauthorizedAccessException(\"Attachment path escapes the store root.\");",
                 "        if (name.Contains(\"..\", StringComparison.Ordinal))\n            throw new UnauthorizedAccessException(\"Attachment path escapes the store root.\");")],
         bugs=[("if (name.Contains(\"..\"", "security", "Mutlak yol ('C:\\\\x', '/etc/x') kontrolü atlatır; yol geçişi")]),
    dict(id="B07", title="StatementWriter ömrünü çağırana bırak", file=L + "Statements.cs",
         edits=[("        using var writer = new StatementWriter(stream);", "        var writer = new StatementWriter(stream);")],
         bugs=[("var writer = new StatementWriter(stream);", "resource-leak", "writer dispose edilmiyor; tampon boşaltılmaz, dosya boş kalır")]),
    dict(id="B08", title="Fire-and-forget kaydetme", file=L + "Statements.cs",
         edits=[("    public static decimal Total(IEnumerable<Entry> entries) => entries.Sum(e => e.Amount);",
                 "    public static decimal Total(IEnumerable<Entry> entries) => entries.Sum(e => e.Amount);\n\n    public static async void Save(string path, IEnumerable<Entry> entries) => await WriteAsync(path, entries).ConfigureAwait(false);")],
         bugs=[("async void Save", "async", "async void: hatalar yakalanamaz, süreç çöker; tamamlanma beklenemez")]),
    dict(id="B09", title="Senkron okuma yardımcısı", file=L + "Statements.cs",
         edits=[("    public static decimal Total(IEnumerable<Entry> entries) => entries.Sum(e => e.Amount);",
                 "    public static decimal Total(IEnumerable<Entry> entries) => entries.Sum(e => e.Amount);\n\n    public static string ReadAll(string path) => ReadAllAsync(path).Result;")],
         bugs=[("ReadAllAsync(path).Result", "async", "Sync-over-async: .Result kilitlenme ve iş parçacığı açlığı riski")]),
    dict(id="B10", title="TryReserve: kilidi kaldırarak hızlandır", file=L + "Inventory.cs",
         edits=[("        lock (_gate)\n        {\n            if (!_stock.TryGetValue(sku, out var available) || available < quantity)\n                return false;\n            _stock[sku] = available - quantity;\n            return true;\n        }",
                 "        if (!_stock.TryGetValue(sku, out var available) || available < quantity)\n            return false;\n        _stock[sku] = available - quantity;\n        return true;")],
         bugs=[("_stock[sku] = available - quantity;", "concurrency", "Kilitsiz oku-yaz yarışı: eşzamanlı rezervasyonlar fazla satış yapar")]),
    dict(id="B11", title="Para birimi karşılaştırmasını okunur yap", file=L + "Money.cs",
         edits=[("string.Equals(Currency, other.Currency, StringComparison.OrdinalIgnoreCase)", "Currency.ToLower() == other.Currency.ToLower()")],
         bugs=[("Currency.ToLower() == other.Currency.ToLower()", "correctness", "Kültüre bağlı ToLower: tr-TR'de 'TRY'/'try' eşleşmez (I/ı)")]),
    dict(id="B12", title="Yuvarlamayı Math.Round ile yap", file=L + "Money.cs",
         edits=[("decimal.Round(Amount, 2, MidpointRounding.ToEven)", "(decimal)Math.Round((double)Amount, 2)")],
         bugs=[("Math.Round((double)Amount, 2)", "correctness", "double dönüşümü para tutarında hassasiyet kaybı ve farklı yuvarlama")]),
    dict(id="B13", title="Ekstre yazımında hataları tolere et", file=L + "Statements.cs",
         edits=[("        foreach (var e in entries)\n        {\n            ct.ThrowIfCancellationRequested();\n            writer.Write(e);\n        }",
                 "        try\n        {\n            foreach (var e in entries)\n            {\n                ct.ThrowIfCancellationRequested();\n                writer.Write(e);\n            }\n        }\n        catch (Exception)\n        {\n        }")],
         bugs=[("catch (Exception)", "error-handling", "Tüm hatalar (iptal dahil) yutuluyor; yarım dosya başarılı sayılır")]),
    dict(id="B14", title="Withdraw doğrulamasını sadeleştir", file=L + "Account.cs",
         edits=[("    public void Withdraw(decimal amount)\n    {\n        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(amount);\n",
                 "    public void Withdraw(decimal amount)\n    {\n")],
         bugs=[("if (Balance.Amount < amount)", "correctness", "Negatif tutar çekimi bakiyeyi artırır")]),
    dict(id="B15", title="Vade kontrolü için bugünü otomatik al", file=L + "DateMath.cs",
         edits=[("public static bool IsOverdue(DateOnly dueDate, DateOnly today) => today > dueDate;",
                 "public static bool IsOverdue(DateOnly dueDate, DateOnly today) => DateOnly.FromDateTime(DateTime.Now) > dueDate;")],
         bugs=[("DateOnly.FromDateTime(DateTime.Now) > dueDate", "correctness", "'today' parametresi yok sayılıyor; sonuç saate bağlı ve test edilemez")]),
    dict(id="B16", title="ReadAllAsync çağrısını sadeleştir", file=L + "Statements.cs",
         edits=[("reader.ReadToEndAsync(ct)", "reader.ReadToEndAsync()")],
         bugs=[("reader.ReadToEndAsync()", "async", "CancellationToken iletilmiyor; okuma iptal edilemez")]),
    dict(id="B17", title="Available: doğrudan sözlük erişimi", file=L + "Inventory.cs",
         edits=[("            return _stock.GetValueOrDefault(sku);", "            return _stock[sku];")],
         bugs=[("return _stock[sku];", "error-handling", "Bilinmeyen SKU için 0 yerine KeyNotFoundException")]),
    dict(id="B18", title="Release tutarlılığı", file=L + "Inventory.cs",
         edits=[("    public void Release(string sku, int quantity)\n    {\n        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);\n        lock (_gate)\n        {\n            _stock[sku] = _stock.GetValueOrDefault(sku) + quantity;",
                 "    public void Release(string sku, int quantity)\n    {\n        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);\n        lock (_gate)\n        {\n            _stock[sku] = _stock.GetValueOrDefault(sku) - quantity;")],
         bugs=[("_stock.GetValueOrDefault(sku) - quantity", "correctness", "Release stoğu geri eklemek yerine azaltıyor")]),
    dict(id="B19", title="Transfer: gereksiz kontrolü kaldır", file=L + "Account.cs",
         edits=[("        if (!from.Balance.SameCurrency(to.Balance))\n            throw new InvalidOperationException(\"Currency mismatch\");\n        from.Withdraw(amount);",
                 "        from.Withdraw(amount);")],
         bugs=[("        from.Withdraw(amount);", "correctness", "Para birimi farklıysa para çekilir, yatırma patlar: yarım transfer, para kaybı")]),
    dict(id="B20", title="Ekstre sağlama toplamı", file=L + "Statements.cs",
         edits=[("    public static decimal Total(IEnumerable<Entry> entries) => entries.Sum(e => e.Amount);",
                 "    public static decimal Total(IEnumerable<Entry> entries) => entries.Sum(e => e.Amount);\n\n    public static string Checksum(string text) =>\n        Convert.ToHexString(System.Security.Cryptography.MD5.HashData(Encoding.UTF8.GetBytes(text)));")],
         bugs=[("MD5.HashData", "security", "Bütünlük için kırık MD5 kullanılıyor")]),
    # ---------------- clean changes ----------------
    dict(id="C01", title="Money.Negate", file=L + "Money.cs",
         edits=[("    public Money Round() =>", "    public Money Negate() => this with { Amount = -Amount };\n\n    public Money Round() =>")], bugs=[]),
    dict(id="C02", title="İş günü kontrolünü yardımcıya taşı", file=L + "DateMath.cs",
         edits=[("            if (d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)) count++;", "            if (!IsWeekend(d)) count++;"),
                ("    public static DateOnly MonthEnd(", "    public static bool IsWeekend(DateOnly date) => date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;\n\n    public static DateOnly MonthEnd(")], bugs=[]),
    dict(id="C03", title="Stok anlık görüntüsü", file=L + "Inventory.cs",
         edits=[("    public int Available(string sku)", "    public IReadOnlyDictionary<string, int> Snapshot()\n    {\n        lock (_gate)\n        {\n            return new Dictionary<string, int>(_stock, StringComparer.Ordinal);\n        }\n    }\n\n    public int Available(string sku)")], bugs=[]),
    dict(id="C04", title="Filtreli toplam", file=L + "Statements.cs",
         edits=[("    public static decimal Total(IEnumerable<Entry> entries) => entries.Sum(e => e.Amount);",
                 "    public static decimal Total(IEnumerable<Entry> entries) => entries.Sum(e => e.Amount);\n\n    public static decimal Total(IEnumerable<Entry> entries, Func<Entry, bool> filter)\n    {\n        ArgumentNullException.ThrowIfNull(filter);\n        return entries.Where(filter).Sum(e => e.Amount);\n    }")], bugs=[]),
    dict(id="C05", title="Allocate değişken adı", file=L + "Money.cs",
         edits=[("var baseShare = cents / parts;", "var perPart = cents / parts;"), ("var share = baseShare +", "var share = perPart +")], bugs=[]),
    dict(id="C06", title="Bilinmeyen SKU testi", file=T + "LedgerTests.cs",
         edits=[("    public void Unknown_sku_cannot_be_reserved() => Assert.False(new Inventory().TryReserve(\"nope\", 1));",
                 "    public void Unknown_sku_cannot_be_reserved() => Assert.False(new Inventory().TryReserve(\"nope\", 1));\n\n    [Fact]\n    public void Unknown_sku_has_zero_available() => Assert.Equal(0, new Inventory().Available(\"nope\"));")], bugs=[]),
    dict(id="C07", title="Ek dosya var mı", file=L + "Storage.cs",
         edits=[("    public string Read(string name) => File.ReadAllText(ResolvePath(name));",
                 "    public string Read(string name) => File.ReadAllText(ResolvePath(name));\n\n    public bool Exists(string name) => File.Exists(ResolvePath(name));")], bugs=[]),
    dict(id="C08", title="Hesap kayıt sayısı", file=L + "Storage.cs",
         edits=[("    private SqliteConnection Open()",
                 "    public long Count(string account)\n    {\n        using var connection = Open();\n        using var cmd = connection.CreateCommand();\n        cmd.CommandText = \"SELECT COUNT(*) FROM entries WHERE account = $a\";\n        cmd.Parameters.AddWithValue(\"$a\", account);\n        return (long)cmd.ExecuteScalar()!;\n    }\n\n    private SqliteConnection Open()")], bugs=[]),
    dict(id="C09", title="Çeyrek hesabı", file=L + "DateMath.cs",
         edits=[("    public static bool IsOverdue(", "    public static int Quarter(DateOnly date) => ((date.Month - 1) / 3) + 1;\n\n    public static bool IsOverdue(")], bugs=[]),
    dict(id="C10", title="Account.ToString", file=L + "Account.cs",
         edits=[("    public Money Balance { get; private set; }", "    public Money Balance { get; private set; }\n\n    public override string ToString() => string.Concat(Id, \" \", Owner, \" \", Balance.ToString());")], bugs=[]),
]


def git(cwd, *args):
    return subprocess.run(["git", "-c", "core.hooksPath=", "-c", "core.autocrlf=false", "-c", "core.quotepath=true", *args],
                          cwd=cwd, check=True, capture_output=True, stdin=subprocess.DEVNULL).stdout.decode("utf-8")


def main():
    with tempfile.TemporaryDirectory(prefix="bench-gen-") as tmp:
        tmp = pathlib.Path(tmp)
        for sub in ("bench/Ledger", "bench/Ledger.Tests"):
            for f in (ROOT / sub).glob("*.*"):
                if f.suffix in (".cs", ".csproj"):
                    dest = tmp / sub / f.name
                    dest.parent.mkdir(parents=True, exist_ok=True)
                    dest.write_bytes(f.read_bytes())
        git(tmp, "init", "-q")
        git(tmp, "-c", "user.email=b@x", "-c", "user.name=b", "add", "-A")
        git(tmp, "-c", "user.email=b@x", "-c", "user.name=b", "commit", "-q", "-m", "base")
        if OUT.exists():
            shutil.rmtree(OUT)
        for pr in PRS:
            path = tmp / pr["file"]
            text = path.read_bytes().decode("utf-8")
            for old, new in pr["edits"]:
                if text.count(old) != 1:
                    sys.exit(f"{pr['id']}: edit anchor found {text.count(old)} times: {old!r}")
                text = text.replace(old, new)
            path.write_bytes(text.encode("utf-8"))
            patch = git(tmp, "diff", "--no-color", "--no-ext-diff")
            git(tmp, "checkout", "--", ".")
            lines = text.split("\n")
            bugs = []
            for marker, category, summary in pr["bugs"]:
                hits = [i + 1 for i, l in enumerate(lines) if marker in l]
                if len(hits) != 1:
                    sys.exit(f"{pr['id']}: marker {marker!r} found {len(hits)} times")
                bugs.append(dict(file=pr["file"], line=hits[0], category=category, summary=summary))
            d = OUT / pr["id"]
            d.mkdir(parents=True)
            (d / "change.patch").write_bytes(patch.encode("utf-8"))
            expected = dict(id=pr["id"], title=pr["title"], seeded=bool(bugs), bugs=bugs)
            (d / "expected.json").write_text(json.dumps(expected, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        print(f"{len(PRS)} PR yazıldı -> {OUT}")


if __name__ == "__main__":
    main()
