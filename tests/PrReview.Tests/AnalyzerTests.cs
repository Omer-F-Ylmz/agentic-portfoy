using System.Text.Json;
using PrReview.Analyzers;
using PrReview.Core;

namespace PrReview.Tests;

internal static class Bench
{
    public static string Root { get; } = FindRoot();

    private static string FindRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "AgentKit.slnx"))) return d.FullName;
        throw new InvalidOperationException("Depo kökü bulunamadı");
    }

    public static string Base(string repoPath) =>
        File.ReadAllText(Path.Combine(Root, repoPath.Replace('/', Path.DirectorySeparatorChar))).Replace("\r\n", "\n", StringComparison.Ordinal);

    public static string Patch(string id) => File.ReadAllText(Path.Combine(Root, "bench", "prs", id, "change.patch"));

    public static JsonElement Expected(string id) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "bench", "prs", id, "expected.json"))).RootElement;

    public static IEnumerable<string> Ids() =>
        Directory.EnumerateDirectories(Path.Combine(Root, "bench", "prs")).Select(Path.GetFileName).Order(StringComparer.Ordinal)!;

    public static (DiffIndex Index, Dictionary<string, string[]> NewFiles, Dictionary<string, string[]> OldFiles) Apply(string id)
    {
        var files = UnifiedDiffParser.Parse(Patch(id));
        var newFiles = new Dictionary<string, string[]>(StringComparer.Ordinal);
        var oldFiles = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var f in files)
        {
            var old = Base(f.OldPath!);
            oldFiles[f.OldPath!] = old.TrimEnd('\n').Split('\n');
            newFiles[f.NewPath!] = DiffApplier.Apply(f, old).TrimEnd('\n').Split('\n');
        }
        return (new DiffIndex(files), newFiles, oldFiles);
    }

    public static string Fixture(string name, string root) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "fixtures", name))
            .Replace("file:///REPO", new Uri(Path.GetFullPath(root)).AbsoluteUri.TrimEnd('/'), StringComparison.Ordinal);
}

public class BenchIntegrityTests
{
    public static TheoryData<string> AllIds() => [.. Bench.Ids()];

    [Fact]
    public void Bench_has_20_seeded_and_10_clean_prs()
    {
        var ids = Bench.Ids().ToList();
        Assert.Equal(30, ids.Count);
        Assert.Equal(20, ids.Count(i => Bench.Expected(i).GetProperty("seeded").GetBoolean()));
        Assert.All(ids, i => Assert.Equal(i, Bench.Expected(i).GetProperty("id").GetString()));
    }

    [Theory]
    [MemberData(nameof(AllIds))]
    public void Patch_applies_cleanly_and_expected_lines_are_commentable(string id)
    {
        var (index, newFiles, _) = Bench.Apply(id);
        Assert.NotEmpty(index.Files);
        var expected = Bench.Expected(id);
        var bugs = expected.GetProperty("bugs").EnumerateArray().ToList();
        Assert.Equal(expected.GetProperty("seeded").GetBoolean(), bugs.Count > 0);
        foreach (var bug in bugs)
        {
            var file = bug.GetProperty("file").GetString()!;
            var line = bug.GetProperty("line").GetInt32();
            Assert.True(index.IsCommentable(file, line), $"{id}: {file}:{line} diff içinde değil");
            Assert.Contains(bug.GetProperty("category").GetString()!, FindingFilter.Categories);
            Assert.InRange(line, 1, newFiles[file].Length);
        }
    }
}

public class SarifReaderTests
{
    private static readonly string Root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "prr-sarif-root"));

    private static string Uri(string rel) => new Uri(Path.Combine(Root, rel)).AbsoluteUri;

    [Fact]
    public void Reads_real_compiler_sarif()
    {
        var d = Assert.Single(SarifReader.Read(Bench.Fixture("B16.sarif", Root), Root));
        Assert.Equal(("CA2016", "bench/Ledger/Statements.cs", 54, "warning"), (d.Id, d.Path, d.Line, d.Level));
        Assert.False(string.IsNullOrWhiteSpace(d.Message));
    }

    [Fact]
    public void Clean_change_has_no_results() => Assert.Empty(SarifReader.Read(Bench.Fixture("C04.sarif", Root), Root));

    [Fact]
    public void Skips_suppressed_duplicate_outside_and_incomplete_results()
    {
        const string template = """
            {"runs":[{"tool":{"driver":{"name":"t"}},"results":[
              {"ruleId":"CA1","level":"warning","message":{"text":"a"},"locations":[{"physicalLocation":{"artifactLocation":{"uri":"URI_A"},"region":{"startLine":3}}}]},
              {"ruleId":"CA1","level":"warning","message":{"text":"a"},"locations":[{"physicalLocation":{"artifactLocation":{"uri":"URI_A"},"region":{"startLine":3}}}]},
              {"ruleId":"CA2","suppressions":[{"kind":"inSource"}],"locations":[{"physicalLocation":{"artifactLocation":{"uri":"URI_A"},"region":{"startLine":4}}}]},
              {"ruleId":"CA3","locations":[{"physicalLocation":{"artifactLocation":{"uri":"file:///elsewhere/x.cs"},"region":{"startLine":1}}}]},
              {"ruleId":"CA4","locations":[{"physicalLocation":{"artifactLocation":{"uri":"src/B.cs"},"region":{"startLine":9}}}]},
              {"ruleId":"CA5","locations":[{"physicalLocation":{"artifactLocation":{"uri":"src/B.cs"}}}]},
              {"level":"error","locations":[]}
            ]},{"results":"bozuk"}]}
            """;
        var json = template.Replace("URI_A", Uri("src/A.cs"), StringComparison.Ordinal);
        var diags = SarifReader.Read(json, Root);
        Assert.Equal(["CA1", "CA4"], diags.Select(d => d.Id));
        Assert.Equal("src/B.cs", diags[1].Path);
        Assert.Equal("t", diags[0].Tool);
    }

    [Fact]
    public void Empty_and_malformed_documents()
    {
        Assert.Empty(SarifReader.Read("{}", Root));
        Assert.Empty(SarifReader.Read("""{"runs":[]}""", Root));
        Assert.ThrowsAny<JsonException>(() => SarifReader.Read("{", Root));
        Assert.Null(SarifReader.ToRelative("../../x.cs", Root));
    }
}

public class DiagnosticMapperTests
{
    [Theory]
    [InlineData("CS8602", "null-safety")]
    [InlineData("CA2100", "security")]
    [InlineData("CA5351", "security")]
    [InlineData("CA2016", "async")]
    [InlineData("CA2000", "resource-leak")]
    [InlineData("CA1862", "correctness")]
    [InlineData("CA1822", "performance")]
    public void Known_rules_are_classified(string id, string category) =>
        Assert.Equal(category, DiagnosticMapper.Classify(id)!.Category);

    [Theory]
    [InlineData("CA1707")]
    [InlineData("IDE0005")]
    [InlineData("CS0246")]
    public void Style_and_unknown_rules_are_ignored(string id) => Assert.Null(DiagnosticMapper.Classify(id));

    [Fact]
    public void Real_bench_sarif_becomes_an_evidenced_finding_that_passes_the_filter()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "prr-map"));
        var (index, newFiles, _) = Bench.Apply("B16");
        var diags = SarifReader.Read(Bench.Fixture("B16.sarif", root), root);
        var findings = DiagnosticMapper.ToFindings(diags, index, p => newFiles.GetValueOrDefault(p));
        var f = Assert.Single(findings);
        Assert.Equal(("bench/Ledger/Statements.cs", "async", "analyzer"), (f.Path, f.Category, f.Source));
        Assert.Equal("return await reader.ReadToEndAsync().ConfigureAwait(false);", f.Evidence);
        Assert.StartsWith("CA2016:", f.Message, StringComparison.Ordinal);
        var expected = Bench.Expected("B16").GetProperty("bugs")[0];
        Assert.Equal(expected.GetProperty("line").GetInt32(), f.Line);
        Assert.Single(FindingFilter.Apply(findings, index, p => newFiles.GetValueOrDefault(p)).Kept);
    }

    [Fact]
    public void Diagnostic_on_unchanged_line_needs_base_comparison()
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "prr-map4"));
        var (index, newFiles, oldFiles) = Bench.Apply("B04");
        var diags = SarifReader.Read(Bench.Fixture("B04.sarif", root), root);
        Assert.Contains(diags, d => d.Id == "CS8602");
        Assert.Empty(DiagnosticMapper.ToFindings(diags, index, p => newFiles.GetValueOrDefault(p)));

        var withBase = DiagnosticMapper.ToFindings(diags, index, p => newFiles.GetValueOrDefault(p), [], p => oldFiles.GetValueOrDefault(p));
        var f = Assert.Single(withBase);
        Assert.Equal(("null-safety", 9, "Owner = owner.Trim();"), (f.Category, f.Line, f.Evidence));

        var outsideHunk = new AnalyzerDiagnostic("CS8602", "warning", "x", "bench/Ledger/Account.cs", 30, "t");
        Assert.False(index.IsCommentable("bench/Ledger/Account.cs", 30));
        Assert.Empty(DiagnosticMapper.ToFindings([outsideHunk], index, p => newFiles.GetValueOrDefault(p), [], p => oldFiles.GetValueOrDefault(p)));

        var preexisting = new AnalyzerDiagnostic("CS8602", "warning", "x", "bench/Ledger/Account.cs", 10, "t");
        Assert.Empty(DiagnosticMapper.ToFindings(diags, index, p => newFiles.GetValueOrDefault(p), [preexisting], p => oldFiles.GetValueOrDefault(p)));
    }

    [Fact]
    public void Lines_outside_the_diff_and_errors()
    {
        var (index, newFiles, _) = Bench.Apply("B05");
        var outside = new AnalyzerDiagnostic("CA2100", "warning", "m", "bench/Ledger/Storage.cs", 3, "t");
        var added = new AnalyzerDiagnostic("CA1062", "error", "m", "bench/Ledger/Storage.cs", Bench.Expected("B05").GetProperty("bugs")[0].GetProperty("line").GetInt32(), "t");
        var findings = DiagnosticMapper.ToFindings([outside, added], index, p => newFiles.GetValueOrDefault(p));
        var f = Assert.Single(findings);
        Assert.Equal(Severity.High, f.Severity);
        Assert.Contains("+ account +", f.Evidence, StringComparison.Ordinal);
    }

    [Fact]
    public async Task In_process_compiler_diagnostics_find_null_dereference()
    {
        var (_, newFiles, _) = Bench.Apply("B04");
        using var ctx = CodeContext.FromSources([("bench/Ledger/Account.cs", string.Join('\n', newFiles["bench/Ledger/Account.cs"])),
            ("bench/Ledger/Money.cs", Bench.Base("bench/Ledger/Money.cs"))]);
        var diags = await CompilerDiagnostics.CollectAsync(ctx, ["bench/Ledger/Account.cs"]);
        var d = Assert.Single(diags);
        Assert.Equal(("CS8602", 9, "roslyn-inproc"), (d.Id, d.Line, d.Tool));
        Assert.Empty(await CompilerDiagnostics.CollectAsync(ctx, ["bench/Ledger/Money.cs", "nope.cs"]));
    }

    [Fact]
    public async Task Build_runner_collects_sarif_from_every_project()
    {
        var dir = Path.Combine(Path.GetTempPath(), "prr-build-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Probe.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable><ImportDirectoryBuildProps>false</ImportDirectoryBuildProps></PropertyGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(dir, "Probe.cs"), "public static class Probe\n{\n    public static int Len(string? s) => s.Length;\n}\n");
            var result = await BuildRunner.RunAsync(dir, "Probe.csproj", TimeSpan.FromMinutes(3));
            Assert.True(result.Succeeded, result.OutputTail);
            var d = Assert.Single(result.Diagnostics, x => x.Id == "CS8602");
            Assert.Equal(("Probe.cs", 3), (d.Path, d.Line));
            Assert.Empty(Directory.EnumerateFiles(Path.GetTempPath(), "prr-build-*.sarif"));
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}

public class CompileErrorTests
{
    private const string Path = "src/Kasa.cs";
    private const string Good = "class Kasa\n{\n    public int Bakiye;\n\n    public int Ekle(int tutar)\n    {\n        Bakiye += tutar;\n        return Bakiye;\n    }\n}\n";

    private static async Task<IReadOnlyList<Finding>> Change(string from, string to, string good = Good)
    {
        Assert.Contains(from, good, StringComparison.Ordinal);
        var bad = good.Replace(from, to, StringComparison.Ordinal);
        string[] a = good.TrimEnd('\n').Split('\n'), b = bad.TrimEnd('\n').Split('\n');
        var head = a.Zip(b).TakeWhile(p => p.First == p.Second).Count();
        var tail = a.Reverse().Zip(b.Reverse()).TakeWhile(p => p.First == p.Second).Take(Math.Min(a.Length, b.Length) - head).Count();
        var patch = $"--- a/{Path}\n+++ b/{Path}\n@@ -1,{a.Length} +1,{b.Length} @@\n" + string.Concat(a[..head].Select(l => " " + l + "\n")) + string.Concat(a[head..^tail].Select(l => "-" + l + "\n")) +
                    string.Concat(b[head..^tail].Select(l => "+" + l + "\n")) + string.Concat(a[^tail..].Select(l => " " + l + "\n"));
        using var before = CodeContext.FromSources([(Path, good)]);
        using var now = CodeContext.FromSources([(Path, bad)]);
        return await CompileErrors.CollectAsync(new DiffIndex(UnifiedDiffParser.Parse(patch)), before, now, p => p == Path ? b : null);
    }

    [Theory]
    [InlineData("Bakiye += tutar;", "Bakiye += tutar", 7, "CS1002, satır 7: ; bekleniyor.")]
    [InlineData("Bakiye += tutar;", "Bakiye += tutarr;", 7, "CS0103, satır 7: ‘tutarr’ diye bir ad yok.")]
    [InlineData("return Bakiye;", "return \"on\";", 8, "CS0029, satır 8: ‘string’ türü ‘int’ türüne dönüşmez.")]
    [InlineData("        return Bakiye;\n", "", 5, "CS0161, satır 5: Metodun her yolu bir değer döndürmüyor.")]
    public async Task A_change_that_breaks_the_build_is_reported_once_and_in_turkish(string from, string to, int line, string expected)
    {
        var f = Assert.Single(await Change(from, to));
        Assert.Equal((Path, line, Severity.High, "correctness"), (f.Path, f.Line, f.Severity, f.Category));
        Assert.Contains(expected, f.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_brace_is_pinned_to_a_line_of_the_change()
    {
        var f = Assert.Single(await Change("        return Bakiye;\n    }\n", "        return Bakiye;\n"));
        Assert.Contains("} bekleniyor", f.Message, StringComparison.Ordinal);
        Assert.True(f.Evidence.Length >= 3);
    }

    [Fact]
    public async Task Code_that_never_compiled_here_is_left_alone() =>
        Assert.Empty(await Change("Bakiye += tutar;", "Bakiye += tutar + 1;", "using Baska.Paket;\n" + Good));

    [Fact]
    public async Task A_missing_brace_is_seen_even_where_a_package_is_missing() =>
        Assert.Contains("} bekleniyor", Assert.Single(await Change("        return Bakiye;\n    }\n", "        return Bakiye;\n", "using Baska.Paket;\n" + Good)).Message, StringComparison.Ordinal);

    [Fact]
    public async Task A_healthy_change_has_no_error() => Assert.Empty(await Change("Bakiye += tutar;", "Bakiye = checked(Bakiye + tutar);"));

    [Fact]
    public async Task The_whole_review_keeps_the_error()
    {
        const string Money = "bench/Ledger/Money.cs";
        var lines = Bench.Base(Money).TrimEnd('\n').Split('\n');
        var at = Array.FindIndex(lines, l => l.TrimEnd().EndsWith(';'));
        var patch = $"--- a/{Money}\n+++ b/{Money}\n@@ -{at + 1},1 +{at + 1},1 @@\n-{lines[at]}\n+{lines[at].TrimEnd().TrimEnd(';')}\n";
        var r = await new PrReview.Cli.ReviewPipeline(PrReview.Agent.ReviewModels.Create("offline"), new PrReview.Cli.PipelineOptions(PrReview.Cli.AnalyzerMode.InProcess, SourceScope: "bench/Ledger"))
            .RunAsync(PrReview.Cli.ChangeSet.FromPatch(Bench.Root, patch));
        Assert.Contains(r.Review.Kept, f => f.Message.Contains("derlenmiyor", StringComparison.Ordinal));
    }
}

public class PatternFindingTests
{
    private const string Key = "ghp_" + "abcdefghijklmnopqrstuvwxyz0123456789";

    private static async Task<IReadOnlyList<Finding>> Look(string path, string text, bool allAdded = true)
    {
        var lines = text.Split('\n');
        var patch = allAdded
            ? $"--- /dev/null\n+++ b/{path}\n@@ -0,0 +1,{lines.Length} @@\n" + string.Concat(lines.Select(l => "+" + l + "\n"))
            : $"--- a/{path}\n+++ b/{path}\n@@ -1,{lines.Length - 1} +1,{lines.Length} @@\n+{lines[0]}\n" + string.Concat(lines.Skip(1).Select(l => " " + l + "\n"));
        using var head = CodeContext.FromSources(path.EndsWith(".cs", StringComparison.Ordinal) ? [(path, text)] : [("Bos.cs", "")]);
        return await PatternFindings.CollectAsync(new DiffIndex(UnifiedDiffParser.Parse(patch)), head, p => p == path ? lines : null);
    }

    [Theory]
    [InlineData("src/A.cs", "class A { const string K = \"" + Key + "\"; }", Severity.Critical)]
    [InlineData("appsettings.json", "{ \"Token\": \"" + Key + "\" }", Severity.Critical)]
    [InlineData("tests/ATests.cs", "class A { const string K = \"" + Key + "\"; }", Severity.Medium)]
    public async Task A_key_in_any_file_is_reported(string path, string text, Severity severity)
    {
        var f = Assert.Single(await Look(path, text));
        Assert.Equal((path, 1, severity, "security"), (f.Path, f.Line, f.Severity, f.Category));
        Assert.DoesNotContain(Key, f.Message + f.Suggestion, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("class A { public async void Go() { await System.Threading.Tasks.Task.Yield(); } }", "async")]
    [InlineData("class A { void B() { async void Go() { await System.Threading.Tasks.Task.Yield(); } Go(); } }", "async")]
    [InlineData("class A { void B() { try { B(); } catch { } } }", "error-handling")]
    [InlineData("class A { void B() { try { B(); } catch (System.Exception) { } } }", "error-handling")]
    [InlineData("class A { int B(System.Threading.Tasks.Task<int> t) => t.Result; }", "async")]
    [InlineData("class A { void B(System.Threading.Tasks.Task t) { t.Wait(); } }", "async")]
    [InlineData("class A { int B(System.Threading.Tasks.ValueTask<int> t) => t.GetAwaiter().GetResult(); }", "async")]
    [InlineData("class A { int P => System.Threading.Tasks.Task.FromResult(1).Result; }", "async")]
    public async Task Defects_the_sdk_does_not_report_are_found(string code, string category) => Assert.Equal(category, Assert.Single(await Look("A.cs", code)).Category);

    [Theory]
    [InlineData("class A { int B(R r) => r.Result; } class R { public int Result; }")]
    [InlineData("class A { static void Main() { System.Threading.Tasks.Task.Delay(1).Wait(); } }")]
    [InlineData("class A : System.IDisposable { public void Dispose() => System.Threading.Tasks.Task.Delay(1).Wait(); }")]
    [InlineData("class A { async System.Threading.Tasks.Task<int> B(System.Threading.Tasks.Task<int> x, System.Threading.Tasks.Task<int> y) { await System.Threading.Tasks.Task.WhenAll(x, y); return x.Result + y.Result; } }")]
    [InlineData("class A { int B(System.Threading.Tasks.Task<int> t) => t.IsCompletedSuccessfully ? t.Result : 0; }")]
    [InlineData("class A { async void OnClick(object? sender, System.EventArgs e) { await System.Threading.Tasks.Task.Yield(); } }")]
    [InlineData("class A : B { protected override async void Go() { await System.Threading.Tasks.Task.Yield(); } }")]
    [InlineData("class A { async System.Threading.Tasks.Task Go() { await System.Threading.Tasks.Task.Yield(); } }")]
    [InlineData("class A { void B() { try { B(); } catch (System.OperationCanceledException) { } } }")]
    [InlineData("class A { void B() { try { B(); } catch { /* kapanırken olur, önemsiz */ } } }")]
    [InlineData("class A { void B() { try { B(); } catch (System.Exception e) when (e.HResult == 5) { } } }")]
    [InlineData("class A { void B() { try { B(); } catch (System.Exception) { throw; } } }")]
    public async Task Code_with_a_reason_is_left_alone(string code) => Assert.Empty(await Look("A.cs", code));

    [Fact]
    public async Task Old_lines_are_not_the_fault_of_this_change() =>
        Assert.Empty(await Look("A.cs", "using System;\nclass A { async void Go() { await System.Threading.Tasks.Task.Yield(); } }", allAdded: false));

    /// <summary>In a repository that never switched analyzers on, six seeded defects passed as "no findings" in the crowd test.</summary>
    [Theory]
    [InlineData("", true)]
    [InlineData("root = true\n[*.cs]\ndotnet_diagnostic.CA5351.severity = none\n", false)]
    public async Task The_rules_are_on_in_every_repository_unless_it_decided_otherwise(string editorconfig, bool expected)
    {
        var dir = Path.Combine(Path.GetTempPath(), "prr-rules-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Probe.csproj"), """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup><TargetFramework>net10.0</TargetFramework><TreatWarningsAsErrors>true</TreatWarningsAsErrors><EnableNETAnalyzers>false</EnableNETAnalyzers></PropertyGroup>
                </Project>
                """);
            if (editorconfig.Length > 0) File.WriteAllText(Path.Combine(dir, ".editorconfig"), editorconfig);
            File.WriteAllText(Path.Combine(dir, "Probe.cs"), "public static class Probe\n{\n    public static byte[] Hash(byte[] d) => System.Security.Cryptography.MD5.HashData(d);\n    public static void Set(System.Data.Common.DbCommand c, string n) => c.CommandText = \"SELECT * FROM T WHERE N = '\" + n + \"'\";\n}\n");
            var result = await BuildRunner.RunAsync(dir, "Probe.csproj", TimeSpan.FromMinutes(3));
            Assert.True(result.Succeeded, result.OutputTail);
            Assert.Equal(expected, result.Diagnostics.Any(d => d is { Id: "CA5351", Line: 3 }));
            Assert.Contains(result.Diagnostics, d => d is { Id: "CA2100", Line: 4 });
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}
