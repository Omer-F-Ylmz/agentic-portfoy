using System.Security.Cryptography;
using PrReview.Core;
using PrReview.TestGen;

namespace PrReview.Tests;

public class MutatorTests
{
    private const string Source = """
        public static class M
        {
            public static int A(int x, int y) => x < y ? x + y : x - y;
            public static bool B(bool f) => !f && true || false;
            public static int C(int[] a)
            {
                var s = 0;
                s += a[0] * 2;
                return s % 3;
            }
            [System.Obsolete("x", false)]
            public static int D(int v) => -v;
        }
        """;

    [Fact]
    public void Only_requested_lines_are_mutated()
    {
        var mutants = Mutator.Generate("m.cs", Source, [3]);
        Assert.All(mutants, m => Assert.Equal(3, m.Line));
        Assert.Equal(["'<' -> '<='", "'+' -> '-'", "'-' -> '+'"], mutants.Select(m => m.Description));
        Assert.Contains("x <= y ? x + y : x - y", mutants[0].MutatedSource, StringComparison.Ordinal);
        Assert.Empty(Mutator.Generate("m.cs", Source, [1, 2, 99]));
    }

    [Fact]
    public void Boolean_unary_literal_and_return_mutations()
    {
        var b = Mutator.Generate("m.cs", Source, [4]).Select(m => m.Description).ToList();
        Assert.Equal(["'!' removed", "'&&' -> '||'", "true -> false", "'||' -> '&&'", "false -> true"], b);
        var c = Mutator.Generate("m.cs", Source, [7, 8, 9]).Select(m => m.Description).ToList();
        Assert.Equal(["0 -> 1", "'+=' -> '-='", "0 -> 1", "'*' -> '/'", "2 -> 3", "return value -> default", "'%' -> '*'", "3 -> 4"], c);
        var d = Mutator.Generate("m.cs", Source, [11, 12]);
        Assert.Equal("'-' removed", Assert.Single(d).Description);
        Assert.Contains("=> v;", d[0].MutatedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void Mutant_count_is_capped_and_unique()
    {
        Assert.Equal(2, Mutator.Generate("m.cs", Source, [3, 4, 7, 8, 9], max: 2).Count);
        Assert.Empty(Mutator.Generate("m.cs", Source, [3], max: 0));
        var all = Mutator.Generate("m.cs", Source, Enumerable.Range(1, 13));
        Assert.Equal(all.Count, all.Select(m => m.MutatedSource).Distinct().Count());
    }
}

public class TestGenSafetyTests
{
    [Theory]
    [InlineData("System.Diagnostics.Process.Start(\"cmd\");")]
    [InlineData("File.Delete(\"x\");")]
    [InlineData("var c = new HttpClient();")]
    [InlineData("Environment.GetEnvironmentVariable(\"GROQ_API_KEY\")")]
    [InlineData("unsafe { }")]
    [InlineData("Environment.Exit(0);")]
    [InlineData("var s = File.ReadAllText(\"C:/Users/pc/.config/gh/hosts.yml\");")]
    [InlineData("using var r = new StreamReader(path);")]
    [InlineData("var h = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);")]
    [InlineData("typeof(object).Assembly.GetType(\"System.IO.File\")")]
    [InlineData("t.GetMethod(\"Delete\")!.Invoke(null, args);")]
    [InlineData("using F = System.IO.File;")]
    [InlineData("global::System.IO.Directory.Delete(\"x\")")]
    [InlineData("Type.GetType(\"System.Diagnostics.Process\")")]
    [InlineData("dynamic d = x;")]
    [InlineData("[ModuleInitializer] internal static void Init() { }")]
    [InlineData("var c = new System.Net.Sockets.TcpClient();")]
    [InlineData("NativeLibrary.Load(\"x\")")]
    [InlineData("Span<byte> b = stackalloc byte[8];")]
    public void Dangerous_code_is_detected(string code) => Assert.NotNull(TestSafety.Violation(code));

    [Fact]
    public void Plain_test_code_is_allowed() =>
        Assert.Null(TestSafety.Violation("public class T { [Fact] public void A() => Assert.Equal(2, 1 + 1); }"));

    [Theory]
    [InlineData("var profile = new Profile(); profile.Process(); var fileName = \"a\";")]
    [InlineData("Assert.Throws<ArgumentException>(() => Money.Parse(\"x\"));")]
    [InlineData("using System; using Xunit; using Ledger;")]
    public void Ordinary_identifiers_are_allowed(string code) => Assert.Null(TestSafety.Violation(code));

    [Fact]
    public void Child_environment_has_no_secrets()
    {
        Environment.SetEnvironmentVariable("PRR_TEST_API_KEY", "x");
        Environment.SetEnvironmentVariable("PRR_TEST_TOKEN", "x");
        try
        {
            var env = ChildProcess.SafeEnvironment();
            Assert.DoesNotContain("PRR_TEST_API_KEY", env.Keys);
            Assert.DoesNotContain("PRR_TEST_TOKEN", env.Keys);
            Assert.Contains(env.Keys, k => string.Equals(k, "PATH", StringComparison.OrdinalIgnoreCase));
            Assert.Equal("1", env["DOTNET_CLI_TELEMETRY_OPTOUT"]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PRR_TEST_API_KEY", null);
            Environment.SetEnvironmentVariable("PRR_TEST_TOKEN", null);
        }
    }

    [Fact]
    public void Child_environment_is_a_list_of_what_is_needed()
    {
        string[] names = ["SSH_AUTH_SOCK", "DATABASE_URL", "VSS_NUGET_EXTERNAL_FEED_ENDPOINTS", "DOTNET_STARTUP_HOOKS", "PRR_X_DSN"];
        var old = names.ToDictionary(n => n, Environment.GetEnvironmentVariable);
        try
        {
            foreach (var n in names) Environment.SetEnvironmentVariable(n, "x");
            Assert.Empty(ChildProcess.SafeEnvironment().Keys.Intersect(names));
        }
        finally
        {
            foreach (var (n, v) in old) Environment.SetEnvironmentVariable(n, v);
        }
    }

    [Fact]
    public void Programs_come_from_path_and_never_from_the_current_folder()
    {
        var name = "prr-sahte-" + Guid.NewGuid().ToString("N")[..8];
        var file = name + (OperatingSystem.IsWindows() ? ".exe" : "");
        var here = Path.Combine(Environment.CurrentDirectory, file);
        var dir = Directory.CreateTempSubdirectory("prr-path-").FullName;
        File.WriteAllText(here, "x");
        try
        {
            Assert.Throws<InvalidOperationException>(() => ChildProcess.Find(name, string.Join(Path.PathSeparator, ".", "", "goreli")));
            File.WriteAllText(Path.Combine(dir, file), "x");
            Assert.Equal(Path.Combine(dir, file), ChildProcess.Find(name, string.Join(Path.PathSeparator, ".", dir)));
        }
        finally
        {
            File.Delete(here);
            Directory.Delete(dir, true);
        }
        Assert.True(Path.IsPathFullyQualified(ChildProcess.Find("dotnet")));
        Assert.True(Path.IsPathFullyQualified(ChildProcess.Find("git")));
    }

    [Fact]
    public async Task Repository_with_central_settings_still_builds()
    {
        var snap = new ProjectSnapshot("App.csproj", new Dictionary<string, string>
        {
            ["App.csproj"] = "<Project Sdk=\"Microsoft.NET.Sdk\" />",
            ["Directory.Build.props"] = "<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable><TreatWarningsAsErrors>true</TreatWarningsAsErrors></PropertyGroup></Project>",
            ["Directory.Packages.props"] = "<Project><PropertyGroup><ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally></PropertyGroup></Project>",
            ["Hesap.cs"] = "namespace App; public static class Hesap { public static int Topla(int a, int b) { int bos; return a + b; } }",
        });
        Assert.Equal("net10.0", snap.TargetFramework());
        using var ws = TestWorkspace.Create(snap, "public class T { [Fact] public void Toplar() => Assert.Equal(5, App.Hesap.Topla(2, 3)); }");
        var r = await ws.BuildAndTestAsync(TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(2));
        Assert.True(r.AllPassed, r.Log);
    }

    [Fact]
    public void Snapshot_leaves_the_repository_feeds_behind()
    {
        var dir = Directory.CreateTempSubdirectory("prr-feed-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "A.csproj"), "<Project />");
            File.WriteAllText(Path.Combine(dir, "NuGet.Config"), "<configuration />");
            Assert.Equal(["A.csproj"], ProjectSnapshot.FromDirectory(dir + Path.DirectorySeparatorChar, "A.csproj").Files.Keys);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Theory]
    [InlineData("<Project><PropertyGroup><TargetFrameworks>net8.0;net10.0;netstandard2.0</TargetFrameworks></PropertyGroup></Project>", "net10.0")]
    [InlineData("<Project><PropertyGroup><TargetFramework>net9.0</TargetFramework></PropertyGroup></Project>", "net9.0")]
    [InlineData("<Project />", "net8.0")]
    public void Target_framework_is_found_where_the_repository_sets_it(string project, string expected) =>
        Assert.Equal(expected, new ProjectSnapshot("src/A/A.csproj", new Dictionary<string, string>
        {
            ["src/A/A.csproj"] = project,
            ["Directory.Build.props"] = "<Project><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>",
        }).TargetFramework());

    [Fact]
    public void Snapshot_and_workspace_stay_inside_their_folders()
    {
        var snap = ProjectSnapshot.FromDirectory(Bench.Root, "bench/Ledger/Ledger.csproj", new Dictionary<string, string> { ["bench/Ledger/Extra.cs"] = "class Extra {}" });
        Assert.Equal("net10.0", snap.TargetFramework());
        Assert.Contains("bench/Ledger/Money.cs", snap.Files.Keys);
        Assert.Contains("bench/Ledger/Extra.cs", snap.Files.Keys);
        Assert.DoesNotContain(snap.Files.Keys, k => k.Contains("/bin/", StringComparison.Ordinal) || k.Contains("/obj/", StringComparison.Ordinal));
        string root;
        using (var ws = TestWorkspace.Create(snap, "// empty"))
        {
            root = ws.Root;
            Assert.StartsWith(Path.GetTempPath(), root, StringComparison.OrdinalIgnoreCase);
            Assert.Throws<UnauthorizedAccessException>(() => ws.WriteFile("../escape.txt", "x"));
            Assert.Contains("<clear />", File.ReadAllText(Path.Combine(root, "nuget.config")), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(root, "r", "bench", "Ledger", "Extra.cs")));
        }
        Assert.False(Directory.Exists(root));
        Assert.Equal("net10.0", new ProjectSnapshot("x.csproj", new Dictionary<string, string> { ["x.csproj"] = "<bozuk" }).TargetFramework());
    }
}

public class TestGeneratorTests
{
    private static (TestGenInput Input, BenchReview Review) Input(string id)
    {
        var review = new BenchReview(id);
        var heads = review.Files.Where(f => f.NewPath is not null)
            .ToDictionary(f => f.NewPath!, f => DiffApplier.Apply(f, Bench.Base(f.OldPath ?? f.NewPath!)));
        var head = ProjectSnapshot.FromDirectory(Bench.Root, "bench/Ledger/Ledger.csproj", heads);
        var baseline = ProjectSnapshot.FromDirectory(Bench.Root, "bench/Ledger/Ledger.csproj");
        return (new TestGenInput(review.Files, review.Head, head, baseline), review);
    }

    private static string Test(string body) => $$"""
        using Ledger;
        namespace Generated;
        public class GenTests
        {
            {{body}}
        }
        """;

    private static Dictionary<string, object?> Propose(string code) => new() { ["className"] = "GenTests", ["code"] = code };

    private static string Hash(string dir) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("|",
        Directory.EnumerateFiles(dir, "*", SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal).Select(f => f + File.ReadAllText(f))))));

    [Fact]
    public async Task Bug_revealing_test_passes_on_base_and_fails_on_head()
    {
        var ledgerDir = Path.Combine(Bench.Root, "bench", "Ledger");
        var before = Hash(ledgerDir);
        var (input, review) = Input("B17");
        using var _ = review;
        review.Llm.Call("read_symbol", new() { ["path"] = "bench/Ledger/Inventory.cs", ["line"] = 43 })
            .Call("propose_test", Propose(Test("[Fact] public void Unknown_sku_is_zero() => Assert.Equal(0, new Inventory().Available(\"nope\"));")))
            .Call("propose_test", Propose(Test("[Fact] public void Broken() => Assert.Equal(1, new NoSuchType().X);")))
            .Call("propose_test", Propose(Test("[Fact] public void Spawn() => System.Diagnostics.Process.Start(\"cmd\");")))
            .Call("propose_test", Propose(Test("[Fact] public void Fourth() { }")))
            .Say("done");
        using var gen = new TestGenerator(review.Llm, new TestGenOptions(MaxAttempts: 3, MaxMutants: 2));
        var result = await gen.RunAsync(input);
        Assert.Null(result.Error);
        Assert.StartsWith("accepted: passes on the base version", ScriptedChatClient.LastResult(review.Llm.Seen[2]), StringComparison.Ordinal);
        Assert.Contains("does not compile", ScriptedChatClient.LastResult(review.Llm.Seen[3]), StringComparison.Ordinal);
        Assert.Equal([TestVerdict.BugRevealing, TestVerdict.CompileError, TestVerdict.Unsafe], result.Suggestions.Select(s => s.Verdict));
        var s = result.Suggestions[0];
        Assert.True(s.Accepted);
        Assert.Equal((true, false, true), (s.Compiles, s.PassesOnHead, s.PassesOnBase));
        Assert.Contains("CS0246", result.Suggestions[1].Log, StringComparison.Ordinal);
        Assert.Contains("attempt limit", ReviewToolResult(review), StringComparison.Ordinal);
        Assert.Equal(before, Hash(ledgerDir));
        Assert.False(Directory.Exists(Path.Combine(Bench.Root, TestWorkspace.TestProjectDir)));
    }

    private static string ReviewToolResult(BenchReview review) => ScriptedChatClient.LastResult(review.Llm.Seen[^1]);

    [Fact]
    public async Task Regression_tests_must_kill_a_mutant()
    {
        var (input, review) = Input("C09");
        using var _ = review;
        var good = Test("""
            [Theory]
            [InlineData(1, 1)]
            [InlineData(4, 2)]
            [InlineData(9, 3)]
            [InlineData(12, 4)]
            public void Quarter_of_month(int month, int q) => Assert.Equal(q, DateMath.Quarter(new DateOnly(2026, month, 1)));
            """);
        var weak = Test("[Fact] public void Exists() => Assert.True(DateMath.Quarter(new DateOnly(2026, 1, 1)) > -100);");
        var wrong = Test("[Fact] public void Wrong() => Assert.Equal(3, DateMath.Quarter(new DateOnly(2026, 5, 1)));");
        var options = new TestGenOptions(MaxMutants: 3);
        using var gen = new TestGenerator(review.Llm, options);
        var mutants = gen.BuildMutants(input, new DiffIndex(input.Files));
        Assert.Equal(3, mutants.Count);
        Assert.All(mutants, m => Assert.Equal("bench/Ledger/DateMath.cs", m.Path));

        var s1 = await gen.VerifyAsync(new TestProposal("A", good), input.HeadProject, input.BaseProject, mutants);
        Assert.Equal(TestVerdict.Regression, s1.Verdict);
        Assert.Equal(3, s1.TotalMutants);
        Assert.InRange(s1.KilledMutants, 1, 3);

        var s2 = await gen.VerifyAsync(new TestProposal("B", weak), input.HeadProject, input.BaseProject, mutants);
        Assert.Equal((TestVerdict.NoMutantKilled, 0), (s2.Verdict, s2.KilledMutants));
        Assert.False(s2.Accepted);

        var s3 = await gen.VerifyAsync(new TestProposal("C", wrong), input.HeadProject, input.BaseProject, mutants);
        Assert.Equal(TestVerdict.FailsOnHead, s3.Verdict);
        Assert.False(s3.PassesOnBase);
    }

    [Fact]
    public async Task Test_that_pins_the_new_behaviour_is_flagged_not_accepted()
    {
        var (input, review) = Input("B17");
        using var _ = review;
        using var gen = new TestGenerator(review.Llm);
        var pinsBug = Test("[Fact] public void Unknown_sku_throws() => Assert.Throws<System.Collections.Generic.KeyNotFoundException>(() => new Inventory().Available(\"nope\"));");
        var s = await gen.VerifyAsync(new TestProposal("P", pinsBug), input.HeadProject, input.BaseProject, []);
        Assert.Equal((TestVerdict.BehaviorChange, true, (bool?)false), (s.Verdict, s.PassesOnHead, s.PassesOnBase));
        Assert.False(s.Accepted);
    }

    [Fact]
    public async Task Hanging_test_is_killed_by_the_timeout()
    {
        var (input, review) = Input("C09");
        using var _ = review;
        using var gen = new TestGenerator(review.Llm, new TestGenOptions(TestTimeout: TimeSpan.FromSeconds(25)));
        var hang = Test("[Fact] public void Hang() { var i = 0; while (DateMath.Quarter(new DateOnly(2026, 1, 1)) > 0) { i++; } }");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var s = await gen.VerifyAsync(new TestProposal("H", hang), input.HeadProject, input.BaseProject, []);
        Assert.Equal(TestVerdict.TimedOut, s.Verdict);
        Assert.True(sw.Elapsed < TimeSpan.FromMinutes(3));
    }

    [Fact]
    public async Task Provider_failure_is_reported_without_suggestions()
    {
        var (input, review) = Input("C09");
        using var _ = review;
        review.Llm.Throw(new InvalidOperationException("down"));
        using var gen = new TestGenerator(review.Llm, new TestGenOptions(MaxMutants: 2, ProviderRetries: 0));
        var result = await gen.RunAsync(input);
        Assert.StartsWith("InvalidOperationException", result.Error, StringComparison.Ordinal);
        Assert.Empty(result.Suggestions);
        Assert.Equal(2, result.Mutants);
    }

    [Fact]
    public async Task Transient_provider_failure_is_retried()
    {
        var (input, review) = Input("C09");
        using var _ = review;
        review.Llm.Throw(new InvalidOperationException("down")).Say("done");
        using var gen = new TestGenerator(review.Llm, new TestGenOptions(MaxMutants: 2, ProviderRetries: 1, ProviderRetryDelay: TimeSpan.Zero));
        var result = await gen.RunAsync(input);
        Assert.Null(result.Error);
        Assert.Equal(2, review.Llm.Seen.Count);
    }
}
