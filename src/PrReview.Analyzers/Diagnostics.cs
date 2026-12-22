using System.Text.Json;
using Microsoft.CodeAnalysis;
using PrReview.Core;

namespace PrReview.Analyzers;

public sealed record AnalyzerDiagnostic(string Id, string Level, string Message, string Path, int Line, string Tool);

public static class SarifReader
{
    public static IReadOnlyList<AnalyzerDiagnostic> Read(string json, string repoRoot, int maxResults = 20_000)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentException.ThrowIfNullOrEmpty(repoRoot);
        var root = System.IO.Path.GetFullPath(repoRoot);
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 64 });
        var result = new List<AnalyzerDiagnostic>();
        var seen = new HashSet<(string, string, int)>();
        if (!doc.RootElement.TryGetProperty("runs", out var runs) || runs.ValueKind != JsonValueKind.Array) return result;
        foreach (var run in runs.EnumerateArray())
        {
            var tool = run.TryGetProperty("tool", out var t) && t.TryGetProperty("driver", out var d) && d.TryGetProperty("name", out var n)
                ? n.GetString() ?? "" : "";
            if (!run.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array) continue;
            foreach (var r in results.EnumerateArray())
            {
                if (result.Count >= maxResults) return result;
                if (r.TryGetProperty("suppressions", out var sup) && sup.ValueKind == JsonValueKind.Array && sup.GetArrayLength() > 0) continue;
                var id = Str(r, "ruleId");
                if (id is null) continue;
                var level = Str(r, "level") ?? "warning";
                var message = r.TryGetProperty("message", out var m) ? Str(m, "text") ?? "" : "";
                if (!r.TryGetProperty("locations", out var locs) || locs.ValueKind != JsonValueKind.Array) continue;
                foreach (var loc in locs.EnumerateArray())
                {
                    if (!loc.TryGetProperty("physicalLocation", out var phys)) continue;
                    var uri = phys.TryGetProperty("artifactLocation", out var art) ? Str(art, "uri") : null;
                    if (uri is null || !phys.TryGetProperty("region", out var region)
                        || !region.TryGetProperty("startLine", out var sl) || !sl.TryGetInt32(out var line)) continue;
                    var rel = ToRelative(uri, root);
                    if (rel is null || !seen.Add((id, rel, line))) continue;
                    result.Add(new AnalyzerDiagnostic(id, level, message, rel, line, tool));
                }
            }
        }
        return result;
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    internal static string? ToRelative(string uri, string root)
    {
        string full;
        if (Uri.TryCreate(uri, UriKind.Absolute, out var u) && u.IsFile) full = u.LocalPath;
        else if (System.IO.Path.IsPathRooted(uri)) full = uri;
        else full = System.IO.Path.Combine(root, Uri.UnescapeDataString(uri));
        full = System.IO.Path.GetFullPath(full);
        var rel = System.IO.Path.GetRelativePath(root, full);
        if (rel.StartsWith("..", StringComparison.Ordinal) || System.IO.Path.IsPathRooted(rel)) return null;
        return rel.Replace('\\', '/');
    }
}

public static class CompilerDiagnostics
{
    internal static readonly IReadOnlySet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
    {
        "CS8600", "CS8601", "CS8602", "CS8603", "CS8604", "CS8618", "CS8625", "CS8629",
        "CS4014", "CS0162", "CS1717", "CS1718", "CS0665", "CS0252", "CS0253", "CS0642",
    };

    public static async Task<IReadOnlyList<AnalyzerDiagnostic>> CollectAsync(CodeContext context, IEnumerable<string> paths, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(paths);
        var compilation = await context.Project.GetCompilationAsync(ct).ConfigureAwait(false);
        if (compilation is null) return [];
        var result = new List<AnalyzerDiagnostic>();
        foreach (var path in paths.Select(DiffIndex.Normalize).Distinct(StringComparer.Ordinal))
        {
            var doc = context.GetDocument(path);
            if (doc is null) continue;
            var tree = await doc.GetSyntaxTreeAsync(ct).ConfigureAwait(false);
            if (tree is null) continue;
            var model = compilation.GetSemanticModel(tree);
            foreach (var d in model.GetDiagnostics(cancellationToken: ct))
            {
                if (!Allowed.Contains(d.Id) || d.Severity < DiagnosticSeverity.Warning) continue;
                var line = d.Location.GetLineSpan().StartLinePosition.Line + 1;
                result.Add(new AnalyzerDiagnostic(d.Id, d.Severity == DiagnosticSeverity.Error ? "error" : "warning",
                    d.GetMessage(System.Globalization.CultureInfo.InvariantCulture), path, line, "roslyn-inproc"));
            }
        }
        return result;
    }
}

public sealed record BuildResult(bool Succeeded, bool TimedOut, TimeSpan Elapsed, IReadOnlyList<AnalyzerDiagnostic> Diagnostics, string OutputTail);

/// <summary>
/// Runs <c>dotnet build</c> with a SARIF error log. Building executes MSBuild targets from the repository,
/// so it must only run on trusted code or inside a sandbox (see docs/p4-plan.md, F6).
/// </summary>
public static class BuildRunner
{
    internal const string SarifProps = """
        <Project>
          <PropertyGroup Condition="'$(PrrSarifDir)' != ''">
            <ErrorLog>$(PrrSarifDir)/$(MSBuildProjectName)-$([System.Guid]::NewGuid().ToString('N')).sarif,version=2.1</ErrorLog>
          </PropertyGroup>
          <ItemGroup Condition="'$(PrrSarifDir)' != ''">
            <EditorConfigFiles Include="$(PrrSarifDir)/prr.globalconfig" />
          </ItemGroup>
        </Project>
        """;

    /// <summary>
    /// Rules that are worth a comment in any repository. Most of them are off until somebody switches them on, so without this
    /// list a repository without analyzer settings looked flawless.
    /// </summary>
    internal static readonly string[] AlwaysOn =
    [
        "CA1001", "CA1031", "CA1065", "CA1806", "CA1849", "CA2000", "CA2002", "CA2011", "CA2012", "CA2016", "CA2100", "CA2201", "CA2213", "CA2219", "CA2241", "CA2242",
        "CA2245", "CA2300", "CA2301", "CA2302", "CA2305", "CA2310", "CA2311", "CA2312", "CA2315", "CA2321", "CA2322", "CA2326", "CA2327", "CA2328", "CA2329", "CA2330",
        "CA2350", "CA2351", "CA2352", "CA2353", "CA2354", "CA2355", "CA2356", "CA2361", "CA2362", "CA3001", "CA3002", "CA3003", "CA3004", "CA3005", "CA3006", "CA3007",
        "CA3008", "CA3009", "CA3010", "CA3011", "CA3012", "CA3061", "CA3075", "CA3076", "CA3077", "CA3147", "CA5350", "CA5351", "CA5358", "CA5359", "CA5360", "CA5361",
        "CA5362", "CA5363", "CA5364", "CA5365", "CA5366", "CA5368", "CA5369", "CA5370", "CA5371", "CA5372", "CA5373", "CA5374", "CA5376", "CA5377", "CA5378", "CA5379",
        "CA5380", "CA5381", "CA5382", "CA5383", "CA5384", "CA5385", "CA5386", "CA5387", "CA5388", "CA5389", "CA5390", "CA5391", "CA5393", "CA5395", "CA5396", "CA5397",
        "CA5398", "CA5399", "CA5400", "CA5401", "CA5402", "CA5403", "CA5404", "CA5405",
    ];

    /// <summary>
    /// "suggestion" reaches the error log and cannot break a build that treats warnings as errors. The level is below the one of
    /// a .globalconfig in the repository, and an .editorconfig always wins: what a team has decided for itself stays decided.
    /// </summary>
    internal static string RuleConfig() => "is_global = true\nglobal_level = 50\n" + string.Concat(AlwaysOn.Select(id => $"dotnet_diagnostic.{id}.severity = suggestion\n"));

    public static async Task<BuildResult> RunAsync(string repoRoot, string projectOrSolution, TimeSpan timeout, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(repoRoot);
        ArgumentException.ThrowIfNullOrEmpty(projectOrSolution);
        var work = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "prr-build-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var props = System.IO.Path.Combine(work, "prr.props");
        await File.WriteAllTextAsync(props, SarifProps, ct).ConfigureAwait(false);
        await File.WriteAllTextAsync(System.IO.Path.Combine(work, "prr.globalconfig"), RuleConfig(), ct).ConfigureAwait(false);
        var args = new List<string> { "build", projectOrSolution, "--no-incremental", "-nologo", "-v", "q", "--disable-build-servers", "-p:PrrSarifDir=" + work, "-p:CustomBeforeMicrosoftCommonProps=" + props,
            "-p:EnableNETAnalyzers=true", "-p:RunAnalyzers=true", "-p:RunAnalyzersDuringBuild=true" };
        var offline = System.IO.Path.Combine(repoRoot, "nuget.config");
        if (File.Exists(offline)) args.Add("-p:RestoreConfigFile=" + offline);
        var diags = new List<AnalyzerDiagnostic>();
        ProcessResult run;
        try
        {
            run = await ChildProcess.DotnetAsync(repoRoot, args, timeout, ct).ConfigureAwait(false);
            foreach (var file in Directory.EnumerateFiles(work, "*.sarif").Order(StringComparer.Ordinal))
                diags.AddRange(SarifReader.Read(await File.ReadAllTextAsync(file, ct).ConfigureAwait(false), repoRoot));
        }
        finally
        {
            Directory.Delete(work, recursive: true);
        }
        diags = [.. diags.DistinctBy(d => (d.Id, d.Path, d.Line))];
        var tail = run.Output.Length > 4000 ? run.Output[^4000..] : run.Output;
        return new BuildResult(!run.TimedOut && run.ExitCode == 0, run.TimedOut, run.Elapsed, diags, tail);
    }
}

public sealed record RuleInfo(string Category, Severity Severity);

public static class DiagnosticMapper
{
    private static readonly Dictionary<string, RuleInfo> Rules = new(StringComparer.Ordinal)
    {
        ["CA1062"] = new("null-safety", Severity.Medium),
        ["CS4014"] = new("async", Severity.Medium),
        ["CA2012"] = new("async", Severity.Medium),
        ["CA2016"] = new("async", Severity.Low),
        ["CA1849"] = new("async", Severity.Medium),
        ["CA2000"] = new("resource-leak", Severity.Medium),
        ["CA1001"] = new("resource-leak", Severity.Medium),
        ["CA2213"] = new("resource-leak", Severity.Medium),
        ["CA2100"] = new("security", Severity.High),
        ["CA2002"] = new("concurrency", Severity.Medium),
        ["CA1031"] = new("error-handling", Severity.Low),
        ["CA2219"] = new("error-handling", Severity.Medium),
        ["CA1065"] = new("error-handling", Severity.Low),
        ["CA2201"] = new("error-handling", Severity.Low),
        ["CA1304"] = new("correctness", Severity.Low),
        ["CA1305"] = new("correctness", Severity.Low),
        ["CA1307"] = new("correctness", Severity.Low),
        ["CA1309"] = new("correctness", Severity.Low),
        ["CA1310"] = new("correctness", Severity.Low),
        ["CA1311"] = new("correctness", Severity.Low),
        ["CA1862"] = new("correctness", Severity.Low),
        ["CA1806"] = new("correctness", Severity.Low),
        ["CA1508"] = new("correctness", Severity.Low),
        ["CA2011"] = new("correctness", Severity.High),
        ["CA2241"] = new("correctness", Severity.Medium),
        ["CA2242"] = new("correctness", Severity.Medium),
        ["CA2245"] = new("correctness", Severity.Medium),
        ["CS0162"] = new("correctness", Severity.Low),
        ["CS1717"] = new("correctness", Severity.Medium),
        ["CS1718"] = new("correctness", Severity.Medium),
        ["CS0665"] = new("correctness", Severity.Medium),
        ["CS0252"] = new("correctness", Severity.Medium),
        ["CS0253"] = new("correctness", Severity.Medium),
        ["CS0642"] = new("correctness", Severity.Low),
    };

    public static RuleInfo? Classify(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (Rules.TryGetValue(id, out var info)) return info;
        if (id.StartsWith("CS86", StringComparison.Ordinal)) return new("null-safety", Severity.Medium);
        if (id.StartsWith("CA3", StringComparison.Ordinal) || id.StartsWith("CA5", StringComparison.Ordinal) || id.StartsWith("CA23", StringComparison.Ordinal))
            return new("security", Severity.High);
        if (id.StartsWith("CA18", StringComparison.Ordinal) && id != "CA1862") return new("performance", Severity.Low);
        return null;
    }

    /// <summary>
    /// Turns analyzer diagnostics into findings. A diagnostic on an added line is always new. A diagnostic on an
    /// unchanged line inside a hunk (e.g. a null dereference caused by a changed signature) is reported only when
    /// base diagnostics are given and the base had no diagnostic with the same id on the same line text.
    /// </summary>
    public static IReadOnlyList<Finding> ToFindings(
        IEnumerable<AnalyzerDiagnostic> diagnostics,
        DiffIndex index,
        Func<string, IReadOnlyList<string>?> newFileLines,
        IEnumerable<AnalyzerDiagnostic>? baseDiagnostics = null,
        Func<string, IReadOnlyList<string>?>? baseFileLines = null)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(newFileLines);
        HashSet<(string Id, string Path, string Text)>? before = null;
        if (baseDiagnostics is not null && baseFileLines is not null)
        {
            before = [];
            foreach (var b in baseDiagnostics)
            {
                var bl = baseFileLines(DiffIndex.Normalize(b.Path));
                if (bl is not null && b.Line >= 1 && b.Line <= bl.Count)
                    before.Add((b.Id, DiffIndex.Normalize(b.Path), bl[b.Line - 1].Trim()));
            }
        }
        var result = new List<Finding>();
        foreach (var d in diagnostics)
        {
            var info = Classify(d.Id);
            if (info is null) continue;
            if (!index.IsCommentable(d.Path, d.Line)) continue;
            var lines = newFileLines(d.Path);
            if (lines is null || d.Line < 1 || d.Line > lines.Count) continue;
            if (!index.AddedLines(d.Path).Contains(d.Line))
            {
                if (before is null) continue;
                var oldPath = DiffIndex.Normalize(index.Get(d.Path)?.OldPath ?? d.Path);
                if (before.Contains((d.Id, oldPath, lines[d.Line - 1].Trim()))) continue;
            }
            var severity = d.Level == "error" && info.Severity < Severity.High ? Severity.High : info.Severity;
            result.Add(new Finding(DiffIndex.Normalize(d.Path), d.Line, severity, info.Category,
                $"{d.Id}: {CompilerWords.Of(d.Id, d.Message)}", lines[d.Line - 1].Trim(), null, 0.95, "analyzer"));
        }
        return result;
    }
}
