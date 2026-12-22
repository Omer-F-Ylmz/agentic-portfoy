using System.Text.Json;
using System.Text.Json.Nodes;
using PrReview.Agent;
using PrReview.Cli;
using PrReview.Core;

namespace PrReview.Tests;

public class CliParseTests
{
    [Fact]
    public void Parses_pull_request_with_options()
    {
        var (o, e) = Cli.Cli.Parse(["review", "owner/repo#12", "--format", "sarif", "--max-comments", "7", "--analyzers", "inproc", "--tests", "--post", "--scope", "src"]);
        Assert.Null(e);
        Assert.Equal("owner/repo#12", o!.Pr);
        Assert.Equal("sarif", o.Format);
        Assert.Equal(7, o.MaxComments);
        Assert.Equal(AnalyzerMode.InProcess, o.Analyzers);
        Assert.True(o.Tests);
        Assert.True(o.Post);
        Assert.Equal("src", o.Scope);
    }

    [Theory]
    [InlineData(new string[0], "prr review")]
    [InlineData(new[] { "lint" }, "prr review")]
    [InlineData(new[] { "review" }, "Tam olarak bir kaynak")]
    [InlineData(new[] { "review", "a/b#1", "--patch", "x.patch" }, "Tam olarak bir kaynak")]
    [InlineData(new[] { "review", "--base", "main" }, "birlikte")]
    [InlineData(new[] { "review", "not-a-pr" }, "owner/repo#N")]
    [InlineData(new[] { "review", "a/b#1", "c/d#2" }, "birden fazla")]
    [InlineData(new[] { "review", "--patch", "x", "--post" }, "--post yalnız")]
    [InlineData(new[] { "review", "--patch", "x", "--format", "html" }, "--format")]
    [InlineData(new[] { "review", "--patch", "x", "--max-comments", "0" }, "1-100")]
    [InlineData(new[] { "review", "--patch", "x", "--max-comments", "101" }, "1-100")]
    [InlineData(new[] { "review", "--patch", "x", "--max-comments", "-3" }, "1-100")]
    [InlineData(new[] { "review", "--patch", "x", "--analyzers", "fast" }, "bilinmeyen analizör")]
    [InlineData(new[] { "review", "--patch" }, "değer bekliyor")]
    [InlineData(new[] { "review", "--patch", "x", "--yolo" }, "bilinmeyen seçenek")]
    public void Rejects_bad_arguments(string[] args, string expected)
    {
        var (o, e) = Cli.Cli.Parse(args);
        Assert.Null(o);
        Assert.Contains(expected, e, StringComparison.Ordinal);
    }

    [Fact]
    public void Max_comments_boundaries_are_accepted()
    {
        Assert.Equal(1, Cli.Cli.Parse(["review", "--patch", "x", "--max-comments", "1"]).Options!.MaxComments);
        Assert.Equal(100, Cli.Cli.Parse(["review", "--patch", "x", "--max-comments", "100"]).Options!.MaxComments);
    }

    [Theory]
    [InlineData("owner/repo#5", "owner", "repo", 5)]
    [InlineData("my-org/my.repo_x#123", "my-org", "my.repo_x", 123)]
    public void Parses_pr_reference(string text, string owner, string repo, int number) =>
        Assert.Equal(new PrRef(owner, repo, number), Sources.ParsePr(text));

    [Theory]
    [InlineData("owner/repo")]
    [InlineData("owner/repo#0")]
    [InlineData("owner/repo#x")]
    [InlineData("-owner/repo#1")]
    [InlineData("o/r#1;rm")]
    [InlineData("o/../r#1")]
    [InlineData("o/..#1")]
    public void Rejects_bad_pr_reference(string text) => Assert.Null(Sources.ParsePr(text));

    [Theory]
    [InlineData("main", true)]
    [InlineData("feature/x-1", true)]
    [InlineData("HEAD~2", true)]
    [InlineData("--upload-pack=evil", false)]
    [InlineData("-x", false)]
    [InlineData("a b", false)]
    [InlineData("a;b", false)]
    [InlineData("", false)]
    public void Validates_git_refs(string reference, bool ok) => Assert.Equal(ok, Sources.IsSafeRef(reference));

    [Fact]
    public async Task Run_prints_usage_and_returns_2_on_bad_args()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Assert.Equal(2, await Cli.Cli.RunAsync(["review"], stdout, stderr, TextReader.Null, interactive: false));
        Assert.Equal(2, await Cli.Cli.RunAsync(["review", "--base", "a", "--head", "b", "--repo", Path.Combine(Path.GetTempPath(), "yok-" + Guid.NewGuid())], stdout, stderr, TextReader.Null, interactive: false));
        Assert.Contains("depo klasörü bulunamadı", stderr.ToString(), StringComparison.Ordinal);
        Assert.Contains("Tam olarak bir kaynak", stderr.ToString(), StringComparison.Ordinal);
        Assert.Empty(stdout.ToString());
    }

    [Fact]
    public async Task Version_is_the_version_of_the_program()
    {
        using var stdout = new StringWriter();
        Assert.Equal(0, await Cli.Cli.RunAsync(["--version"], stdout, TextWriter.Null, TextReader.Null, interactive: false));
        Assert.Matches(@"^prr \d+\.\d+\.\d+\s*$", stdout.ToString());
    }

    [Fact]
    public async Task Run_reports_missing_patch_file_as_error()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var code = await Cli.Cli.RunAsync(["review", "--patch", Path.Combine(Path.GetTempPath(), "yok-" + Guid.NewGuid() + ".patch"), "--offline"],
            stdout, stderr, TextReader.Null, interactive: false);
        Assert.Equal(1, code);
        Assert.StartsWith("prr: ", stderr.ToString(), StringComparison.Ordinal);
    }
}

public class GitRefsEndToEndTests
{
    private static async Task Git(string dir, params string[] args)
    {
        var r = await Sources.RunAsync("git", dir, ["-c", "core.hooksPath=" + Path.Combine(dir, ".nohooks"), "-c", "user.name=t", "-c", "user.email=t@t", "-c", "commit.gpgsign=false", .. args]);
        Assert.True(r.Code == 0, r.Err);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reviews_two_local_refs_and_cleans_up_the_worktree(bool keyless)
    {
        var dir = Directory.CreateTempSubdirectory("prr-git-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "src"));
            File.WriteAllText(Path.Combine(dir, "src", "App.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework><Nullable>enable</Nullable></PropertyGroup></Project>");
            File.WriteAllText(Path.Combine(dir, "src", "A.cs"), "namespace App;\npublic static class A\n{\n    public static int Len(string s) => s.Length;\n}\n");
            await Git(dir, "init", "-q", "-b", "main");
            await Git(dir, "add", "-A");
            await Git(dir, "commit", "-q", "-m", "base");
            await Git(dir, "checkout", "-q", "-b", "feature");
            File.WriteAllText(Path.Combine(dir, "src", "A.cs"), "namespace App;\npublic static class A\n{\n    public static int Len(string? s) => s.Length;\n}\n");
            await Git(dir, "commit", "-q", "-am", "nullable");

            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            string[] offline = keyless ? [] : ["--offline"];
            var code = await Cli.Cli.RunAsync(["review", "--base", "main", "--head", "feature", "--repo", dir, .. offline, "--analyzers", "inproc", "--format", "json"],
                stdout, stderr, TextReader.Null, interactive: false, chain: []);
            Assert.True(code == 0, stderr.ToString());
            using var doc = JsonDocument.Parse(stdout.ToString());
            var f = Assert.Single(doc.RootElement.GetProperty("findings").EnumerateArray());
            Assert.Equal("src/A.cs", f.GetProperty("path").GetString());
            Assert.Equal(4, f.GetProperty("line").GetInt32());
            Assert.Equal(0, doc.RootElement.GetProperty("tokens").GetInt64());
            Assert.Equal(keyless, doc.RootElement.GetProperty("warnings").EnumerateArray().Any(w => w.GetString() == Cli.Cli.NoKey));
            var list = await Sources.RunAsync("git", dir, ["worktree", "list"]);
            Assert.Single(list.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries));
            Assert.DoesNotContain("silinemedi", stderr.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(dir, true);
        }
    }
}

public class ChangeSetTests
{
    [Fact]
    public void Applies_bench_patch_against_repo()
    {
        var change = ChangeSet.FromPatch(Bench.Root, Bench.Patch("B05"));
        var file = Assert.Single(change.HeadFiles);
        Assert.StartsWith("bench/Ledger/", file.Key, StringComparison.Ordinal);
        Assert.NotEqual(Bench.Base(file.Key), file.Value.Replace("\r\n", "\n", StringComparison.Ordinal));
        Assert.Empty(change.RemovedFiles);
    }

    [Theory]
    [InlineData("../outside.cs")]
    [InlineData("a/../../outside.cs")]
    [InlineData("C:/Windows/x.cs")]
    public void Rejects_paths_escaping_the_repo(string path)
    {
        var patch = $"diff --git a/{path} b/{path}\nnew file mode 100644\n--- /dev/null\n+++ b/{path}\n@@ -0,0 +1 @@\n+x\n";
        Assert.Throws<DiffFormatException>(() => ChangeSet.FromPatch(Bench.Root, patch));
    }

    [Fact]
    public void Rejects_deleted_path_escaping_the_repo()
    {
        const string Patch = "diff --git a/../x.cs b/../x.cs\ndeleted file mode 100644\n--- a/../x.cs\n+++ /dev/null\n@@ -1 +0,0 @@\n-x\n";
        Assert.Throws<DiffFormatException>(() => ChangeSet.FromPatch(Bench.Root, Patch));
    }

    [Fact]
    public void Tracks_deleted_and_renamed_files()
    {
        const string Patch = "diff --git a/bench/old.txt b/bench/old.txt\ndeleted file mode 100644\n--- a/bench/old.txt\n+++ /dev/null\n@@ -1 +0,0 @@\n-x\n" +
                             "diff --git a/bench/a.txt b/bench/b.txt\nsimilarity index 100%\nrename from bench/a.txt\nrename to bench/b.txt\n";
        var change = ChangeSet.FromPatch(Bench.Root, Patch);
        Assert.Equal(["bench/old.txt", "bench/a.txt"], change.RemovedFiles);
        Assert.Equal("", change.HeadFiles["bench/b.txt"]);
    }

    [Fact]
    public void Finds_nearest_project_for_changed_files()
    {
        var change = ChangeSet.FromPatch(Bench.Root, Bench.Patch("B05"));
        var project = Assert.Single(ReviewPipeline.FindProjects(change));
        Assert.EndsWith("Ledger.csproj", project, StringComparison.Ordinal);
    }
}

public class BuildGateTests
{
    private static string? Gate(string patch) => BuildGate.Check(ChangeSet.FromPatch(Bench.Root, patch), ["bench/Ledger/Ledger.csproj"]);

    private static string Patch(string path, string line = "x") =>
        $"diff --git a/{path} b/{path}\nnew file mode 100644\n--- /dev/null\n+++ b/{path}\n@@ -0,0 +1 @@\n+{line}\n";

    [Fact]
    public void Plain_csharp_change_is_safe_to_build() => Assert.Null(Gate(Bench.Patch("B05")));

    [Theory]
    [InlineData("bench/Ledger/Ledger.csproj")]
    [InlineData("bench/Directory.Build.props")]
    [InlineData("bench/Directory.Build.targets")]
    [InlineData("bench/Ledger/evil.targets")]
    [InlineData("nuget.config")]
    [InlineData("global.json")]
    [InlineData("build.ps1")]
    [InlineData("bench/Ledger/Directory.Build.cs")]
    [InlineData("bench/Ledger/tool.dll")]
    public void Build_affecting_files_are_unsafe(string path) => Assert.Contains(path, Gate(Patch(path)), StringComparison.Ordinal);

    [Fact]
    public void Docs_only_change_is_safe() => Assert.Null(Gate(Patch("bench/NOTES.md")));

    [Fact]
    public void Generator_project_makes_csharp_change_unsafe()
    {
        var dir = Directory.CreateTempSubdirectory("prr-gate-").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "gen"));
            File.WriteAllText(Path.Combine(dir, "gen", "Gen.csproj"), "<Project><ItemGroup><PackageReference Include=\"Microsoft.CodeAnalysis.CSharp\" Version=\"4.0.0\" /></ItemGroup></Project>");
            var change = ChangeSet.FromPatch(dir, Patch("gen/G.cs"));
            Assert.Contains("kaynak üretici", BuildGate.Check(change, ["gen/Gen.csproj"]), StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(dir, "gen", "Gen.csproj"), "<Project><Target Name=\"X\"><Exec Command=\"echo\" /></Target></Project>");
            Assert.Contains("kod çalıştıran", BuildGate.Check(change, ["gen/Gen.csproj"]), StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(dir, "gen", "Gen.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            Assert.Null(BuildGate.Check(change, ["gen/Gen.csproj"]));

            Directory.CreateDirectory(Path.Combine(dir, "lib"));
            File.WriteAllText(Path.Combine(dir, "gen", "Gen.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><ProjectReference Include=\"../lib/Lib.csproj\" /></ItemGroup></Project>");
            File.WriteAllText(Path.Combine(dir, "lib", "Lib.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><PostBuildEvent>arac.exe</PostBuildEvent></PropertyGroup></Project>");
            Assert.Contains("lib/Lib.csproj", BuildGate.Check(change, ["gen/Gen.csproj"]), StringComparison.Ordinal);

            Directory.CreateDirectory(Path.Combine(dir, "gen", "build"));
            File.WriteAllText(Path.Combine(dir, "lib", "Lib.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
            File.WriteAllText(Path.Combine(dir, "gen", "build", "Codegen.targets"), "<Project><usingtask TaskName='Codegen' TaskFactory='RoslynCodeTaskFactory' /></Project>");
            Assert.Contains("gen/build/Codegen.targets", BuildGate.Check(change, ["gen/Gen.csproj"]), StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(dir, "gen", "build", "Codegen.targets"), "<Project><ItemGroup><ProjectReference Include='../lib/Lib.csproj' OutputItemType='Analyzer' /></ItemGroup></Project>");
            Assert.Contains("kaynak üretici", BuildGate.Check(change, ["gen/Gen.csproj"]), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public async Task Pipeline_falls_back_to_inprocess_and_skips_tests_when_build_is_unsafe()
    {
        var patch = Bench.Patch("B05") + Patch("bench/Ledger/evil.targets", "<Project />");
        var result = await new ReviewPipeline(ReviewModels.Create("offline"), new PipelineOptions(AnalyzerMode.Build, GenerateTests: true, SourceScope: "bench"))
            .RunAsync(ChangeSet.FromPatch(Bench.Root, patch));
        Assert.Contains(result.Warnings, w => w.Contains("süreç içi analiz", StringComparison.Ordinal));
        Assert.Contains(result.Warnings, w => w.Contains("Test üretimi atlandı", StringComparison.Ordinal));
        Assert.Empty(result.Tests);
    }
}

public class SecretsTests
{
    [Theory]
    [InlineData("token ghp_abcdefghijklmnopqrstuvwxyz0123456789 son")]
    [InlineData("github_pat_11ABCDEFG0abcdefghijklmnopqrstuvwxyz")]
    [InlineData("key=sk-proj-abcdefghijklmnopqrstuvwxyz12")]
    [InlineData("gsk_abcdefghijklmnopqrstuvwxyz0123")]
    [InlineData("nvapi-abcdefghijklmnopqrstuvwxyz0123")]
    [InlineData("AIzaSyA1234567890abcdefghijklmnopqrstu")]
    [InlineData("AKIA" + "ABCDEFGHIJKLMNOP")]
    [InlineData("-----BEGIN RSA PRIVATE KEY-----\nMIIEow\n-----END RSA PRIVATE KEY-----")]
    public void Redacts_known_secret_shapes(string text)
    {
        var r = Secrets.Redact(text);
        Assert.Contains("[gizli]", r, StringComparison.Ordinal);
        Assert.DoesNotContain("abcdefghijklmnop", r, StringComparison.Ordinal);
    }

    [Fact]
    public void Leaves_normal_text_alone() => Assert.Equal("Bölme sıfıra karşı korunmuyor (sk-1).", Secrets.Redact("Bölme sıfıra karşı korunmuyor (sk-1)."));

    [Fact]
    public void Output_clean_redacts_secrets() => Assert.DoesNotContain("ghp_", Output.Clean("bak ghp_abcdefghijklmnopqrstuvwxyz0123456789"), StringComparison.Ordinal);
}

public class OutputTests
{
    private static PipelineResult Result(params Finding[] kept) => new(
        new ReviewResult(kept, [], [], 1234, TimeSpan.FromSeconds(2), false, [], null),
        [], ["bench/Ledger/Ledger.csproj"], [], ["uyarı"], TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3));

    private static Finding F(string message = "Bölme sıfır kontrolü yok", string? suggestion = null) =>
        new("bench/Ledger/Money.cs", 21, Severity.High, "correctness", message, "return a / b;", suggestion, 0.9);

    [Theory]
    [InlineData("<script>alert(1)</script>merhaba", "<\u200Bscript>alert(1)<\u200B/script>merhaba")]
    [InlineData("@octocat bak", "@\u200Boctocat bak")]
    [InlineData("[tıkla](https://evil.example)", "tıkla")]
    [InlineData("![x](https://evil.example/p.png)ok", "xok")]
    [InlineData("`@kod` içinde", "`@\u200Bkod` içinde")]
    [InlineData("_@octocat_ ve e-posta@x.com", "_@\u200Boctocat_ ve e-posta@\u200Bx.com")]
    [InlineData("<scr<b>ipt>", "<\u200Bscr<\u200Bb>ipt>")]
    [InlineData("&lt;img&#62;", "&\u200Blt;img&\u200B#\u200B62;")]
    [InlineData("#12 ve GH-7", "#\u200B12 ve GH-\u200B7")]
    [InlineData("[a][b] [c]: x", "[a]\u200B[b] [c]\u200B: x")]
    [InlineData("http://evil.example www.evil.example", "http:\u200B//evil.example www\u200B.evil.example")]
    [InlineData("a\u001B[31m\u0007b\u202Ec\u2028d", "a[31mbcd")]
    [InlineData("a < b && c > d, C# kodu", "a < b && c > d, C# kodu")]
    public void Clean_neutralizes_untrusted_text(string input, string expected) => Assert.Equal(expected, Output.Clean(input));

    [Fact]
    public void Long_tags_do_not_slip_through() =>
        Assert.DoesNotMatch("<[A-Za-z/!]", Output.Clean("<img src=x alt=\"" + new string('a', 1500) + "\" onerror=1>"));

    [Fact]
    public void Paths_stay_on_one_line_inside_code_marks() => Assert.Equal("a.cs ## Onay 'x'", Output.PathText("a.cs\n## Onay `x`\u001B"));

    [Fact]
    public void Evidence_cannot_leave_the_code_block_or_carry_secrets()
    {
        var f = F() with { Evidence = "x ``` <b>\u001B[2J ghp_abcdefghijklmnopqrstuvwxyz0123456789" };
        var md = Output.Markdown(Result(f));
        Assert.Equal(2, md.Split("```").Length - 1);
        Assert.DoesNotContain("ghp_", md, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001B', md);
    }

    [Theory]
    [InlineData("::stop-commands::x")]
    [InlineData("  ::add-mask::x")]
    [InlineData("a ##[stop-commands]x")]
    [InlineData("##vso[task.setvariable variable=x]y")]
    public void Report_never_contains_a_ci_command(string evidence)
    {
        var r = Result(F("satır\n" + evidence, evidence) with { Evidence = evidence });
        const string command = @"(?m)^\s*::|##(vso)?\[";
        Assert.DoesNotMatch(command, Output.Markdown(r));
        Assert.DoesNotMatch(command, Output.Json(r));
        Assert.DoesNotMatch(command, Output.Sarif(r));
        using var doc = JsonDocument.Parse(Output.Json(r));
        Assert.Equal(evidence, doc.RootElement.GetProperty("findings")[0].GetProperty("evidence").GetString());
    }

    [Fact]
    public void Repo_folder_may_end_with_a_separator() =>
        Assert.NotEmpty(ChangeSet.FromPatch(Bench.Root + Path.DirectorySeparatorChar, Bench.Patch("B05")).HeadFiles);

    [Fact]
    public void Clean_caps_length() => Assert.Equal(2000, Output.Clean(new string('a', 5000)).Length);

    [Fact]
    public void Markdown_lists_findings_and_cleans_messages()
    {
        var md = Output.Markdown(Result(F("<b>@ali</b> bölme hatası")));
        Assert.Contains("bench/Ledger/Money.cs", md, StringComparison.Ordinal);
        Assert.Contains("21", md, StringComparison.Ordinal);
        Assert.DoesNotContain("<b>", md, StringComparison.Ordinal);
        Assert.DoesNotContain("@ali", md, StringComparison.Ordinal);
    }

    [Fact]
    public void Markdown_says_when_nothing_found() => Assert.Contains("bulgu yok", Output.Markdown(Result()), StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Json_round_trips_findings()
    {
        using var doc = JsonDocument.Parse(Output.Json(Result(F())));
        var finding = doc.RootElement.GetProperty("findings")[0];
        Assert.Equal("bench/Ledger/Money.cs", finding.GetProperty("path").GetString());
        Assert.Equal(21, finding.GetProperty("line").GetInt32());
        Assert.Equal("High", finding.GetProperty("severity").GetString());
    }

    [Fact]
    public void Sarif_has_rule_and_location()
    {
        using var doc = JsonDocument.Parse(Output.Sarif(Result(F())));
        Assert.Equal("2.1.0", doc.RootElement.GetProperty("version").GetString());
        var result = doc.RootElement.GetProperty("runs")[0].GetProperty("results")[0];
        Assert.Equal("prr/correctness", result.GetProperty("ruleId").GetString());
        Assert.Equal("error", result.GetProperty("level").GetString());
        var loc = result.GetProperty("locations")[0].GetProperty("physicalLocation");
        Assert.Equal("bench/Ledger/Money.cs", loc.GetProperty("artifactLocation").GetProperty("uri").GetString());
        Assert.Equal(21, loc.GetProperty("region").GetProperty("startLine").GetInt32());
    }

    [Theory]
    [InlineData("src/Konuşan Kod.cs", "src/Konu%C5%9Fan%20Kod.cs")]
    [InlineData("src/%2e%2e%2fkacis.cs", "src/%252e%252e%252fkacis.cs")]
    public void Sarif_paths_are_valid_addresses(string path, string expected)
    {
        using var doc = JsonDocument.Parse(Output.Sarif(Result(F() with { Path = path })));
        var uri = doc.RootElement.GetProperty("runs")[0].GetProperty("results")[0].GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString()!;
        Assert.Equal(expected, uri);
        Assert.Equal(path, Uri.UnescapeDataString(uri));
    }

    [Fact]
    public void GitHub_review_is_comment_only_on_right_side()
    {
        var payload = Output.GitHubReview(Result(F(suggestion: "b == 0 kontrolü ekle")), "abc123");
        Assert.Equal("abc123", (string?)payload["commit_id"]);
        Assert.Equal("COMMENT", (string?)payload["event"]);
        var c = (JsonObject)payload["comments"]![0]!;
        Assert.Equal("RIGHT", (string?)c["side"]);
        Assert.Equal(21, (int?)c["line"]);
        Assert.Contains("b == 0", (string?)c["body"], StringComparison.Ordinal);
    }
}

public class PostTests
{
    private static PipelineResult Result(int count) => new(
        new ReviewResult([.. Enumerable.Range(1, count).Select(i => new Finding("a.cs", i, Severity.Medium, "correctness", "m", "e", null, 0.9))],
            [], [], 0, TimeSpan.Zero, false, [], null),
        [], [], [], [], TimeSpan.Zero, TimeSpan.Zero);

    private static readonly PrRef Pr = new("o", "r", 7);

    private static async Task<(int Code, string Out, string Err, List<string> Posted)> Run(PipelineResult r, string input, bool interactive)
    {
        var posted = new List<string>();
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        using var stdin = new StringReader(input);
        var code = await Cli.Cli.PostAsync(".", Pr, r, "sha1", stdout, stderr, stdin, interactive, (_, _, json) =>
        {
            posted.Add(json);
            return Task.CompletedTask;
        });
        return (code, stdout.ToString(), stderr.ToString(), posted);
    }

    [Fact]
    public async Task Refuses_without_interactive_terminal()
    {
        var (code, _, err, posted) = await Run(Result(2), "evet\n", interactive: false);
        Assert.Equal(3, code);
        Assert.Contains("onay", err, StringComparison.Ordinal);
        Assert.Empty(posted);
    }

    [Theory]
    [InlineData("hayır\n")]
    [InlineData("e\n")]
    [InlineData("")]
    public async Task Does_not_post_without_explicit_yes(string input)
    {
        var (code, output, _, posted) = await Run(Result(2), input, interactive: true);
        Assert.Equal(0, code);
        Assert.Contains("Gönderilmedi", output, StringComparison.Ordinal);
        Assert.Empty(posted);
    }

    [Fact]
    public async Task Posts_after_yes_with_summary()
    {
        var (code, output, _, posted) = await Run(Result(2), " Evet \n", interactive: true);
        Assert.Equal(0, code);
        Assert.Contains("o/r#7", output, StringComparison.Ordinal);
        Assert.Contains("a.cs:2", output, StringComparison.Ordinal);
        var json = Assert.Single(posted);
        var comments = JsonNode.Parse(json)!["comments"]!.AsArray();
        Assert.Equal(2, comments.Count);
        Assert.All(comments, c => Assert.All(c!["body"]!.GetValue<string>().Split('\n'), line => Assert.Contains("| " + line, output, StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Skips_posting_when_nothing_found()
    {
        var (code, output, _, posted) = await Run(Result(0), "evet\n", interactive: true);
        Assert.Equal(0, code);
        Assert.Contains("bulgu yok", output, StringComparison.Ordinal);
        Assert.Empty(posted);
    }
}

public class PipelineTests
{
    [Fact]
    public async Task Offline_inprocess_pipeline_finds_seeded_null_dereference()
    {
        var change = ChangeSet.FromPatch(Bench.Root, Bench.Patch("B04"));
        var result = await new ReviewPipeline(ReviewModels.Create("offline"), new PipelineOptions(AnalyzerMode.InProcess, SourceScope: "bench/Ledger"))
            .RunAsync(change);
        Assert.Null(result.Review.Error);
        var expected = Bench.Expected("B04").GetProperty("bugs")[0];
        Assert.Contains(result.Review.Kept, k => k.Path == expected.GetProperty("file").GetString()
                                                && Math.Abs(k.Line - expected.GetProperty("line").GetInt32()) <= 3
                                                && k.Category == expected.GetProperty("category").GetString());
    }

    [Fact]
    public async Task Build_pipeline_reports_nothing_on_clean_pr()
    {
        var change = ChangeSet.FromPatch(Bench.Root, Bench.Patch("C01"));
        var result = await new ReviewPipeline(ReviewModels.Create("offline"), new PipelineOptions(AnalyzerMode.Build, SourceScope: "bench"))
            .RunAsync(change);
        Assert.Empty(result.Review.Kept);
        Assert.Single(result.Projects);
        Assert.Empty(result.Warnings);
    }

    [Fact]
    public async Task Build_pipeline_uses_base_diagnostics_to_skip_preexisting_warnings()
    {
        var change = ChangeSet.FromPatch(Bench.Root, Bench.Patch("B16"));
        var result = await new ReviewPipeline(ReviewModels.Create("offline"), new PipelineOptions(AnalyzerMode.Build, SourceScope: "bench"))
            .RunAsync(change);
        var f = Assert.Single(result.Review.Kept);
        Assert.Equal("analyzer", f.Source);
        Assert.Equal(Bench.Expected("B16").GetProperty("bugs")[0].GetProperty("category").GetString(), f.Category);
    }
}
