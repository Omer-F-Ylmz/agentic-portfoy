using System.Diagnostics;
using Microsoft.Extensions.AI;
using PrReview.Agent;
using PrReview.Analyzers;
using PrReview.Core;
using PrReview.TestGen;

namespace PrReview.Cli;

public enum AnalyzerMode { None, InProcess, Build }

public sealed record PipelineOptions(
    AnalyzerMode Analyzers = AnalyzerMode.Build,
    bool GenerateTests = false,
    string? SourceScope = null,
    ReviewOptions? Review = null,
    TestGenOptions? TestGen = null,
    TimeSpan? BuildTimeout = null,
    bool TrustBuild = false);

public sealed record ChangeSet(
    IReadOnlyList<FileDiff> Files,
    IReadOnlyDictionary<string, string> HeadFiles,
    IReadOnlyList<string> RemovedFiles,
    string BaseRoot,
    string? Title = null,
    string? Description = null)
{
    public static ChangeSet FromPatch(string baseRoot, string patch, string? title = null, string? description = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(baseRoot);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseRoot));
        var files = UnifiedDiffParser.Parse(patch);
        var heads = new Dictionary<string, string>(StringComparer.Ordinal);
        var removed = new List<string>();
        foreach (var f in files)
        {
            if ((f.NewPath is not null && !SafeRelative(root, f.NewPath)) || (f.OldPath is not null && !SafeRelative(root, f.OldPath)))
                throw new DiffFormatException($"Depo dışına çıkan yol: {f.NewPath ?? f.OldPath}", 0);
            if (f.Kind == FileChangeKind.Renamed && f.OldPath is not null) removed.Add(DiffIndex.Normalize(f.OldPath));
            if (f.NewPath is null)
            {
                removed.Add(DiffIndex.Normalize(f.OldPath!));
                continue;
            }
            if (f.IsBinary) continue;
            var basePath = f.OldPath is null ? null : Path.Combine(root, f.OldPath.Replace('/', Path.DirectorySeparatorChar));
            var baseText = basePath is not null && File.Exists(basePath) ? File.ReadAllText(basePath) : "";
            string head;
            try { head = DiffApplier.Apply(f, baseText); }
            catch (DiffApplyException) when (baseText.Contains('\r', StringComparison.Ordinal))
            {
                head = DiffApplier.Apply(f, baseText.Replace("\r\n", "\n", StringComparison.Ordinal));
            }
            heads[DiffIndex.Normalize(f.NewPath)] = head;
        }
        return new ChangeSet(files, heads, removed, root, title, description);
    }

    internal static bool SafeRelative(string root, string path)
    {
        if (Path.IsPathRooted(path) || path.Contains(':', StringComparison.Ordinal)) return false;
        var full = Path.GetFullPath(Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record ProjectTests(string Project, TestGenResult Result);

public sealed record PipelineResult(
    ReviewResult Review,
    IReadOnlyList<Finding> AnalyzerFindings,
    IReadOnlyList<string> Projects,
    IReadOnlyList<ProjectTests> Tests,
    IReadOnlyList<string> Warnings,
    TimeSpan AnalyzerTime,
    TimeSpan Elapsed);

public sealed class ReviewPipeline(IChatClient model, PipelineOptions? options = null, IChatClient? testModel = null)
{
    private readonly PipelineOptions _o = options ?? new PipelineOptions();

    public async Task<PipelineResult> RunAsync(ChangeSet change, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        var sw = Stopwatch.StartNew();
        var warnings = new List<string>();
        var index = new DiffIndex(change.Files);
        using var head = CodeContext.FromDirectory(change.BaseRoot, overrides: change.HeadFiles, removed: change.RemovedFiles, prefix: _o.SourceScope);
        var projects = FindProjects(change).ToList();

        var unsafeReason = _o.TrustBuild ? null : BuildGate.Check(change, projects);
        var mode = _o.Analyzers;
        if (unsafeReason is not null && mode == AnalyzerMode.Build)
        {
            mode = AnalyzerMode.InProcess;
            warnings.Add($"PR derleme davranışını değiştirebilir ({unsafeReason}); derleme yerine süreç içi analiz kullanıldı. Güveniyorsanız --trust-build.");
        }

        var analyzerWatch = Stopwatch.StartNew();
        IReadOnlyList<Finding> analyzer = [];
        if (mode == AnalyzerMode.Build && projects.Count > 0)
            analyzer = await BuildAnalyzersAsync(change, index, projects, warnings, ct).ConfigureAwait(false);
        else if (mode != AnalyzerMode.None)
            analyzer = await InProcessAnalyzersAsync(change, index, head, _o.SourceScope, ct).ConfigureAwait(false);
        IReadOnlyList<string>? NewLines(string path) => Lines(change.HeadFiles, change.BaseRoot, path, change.RemovedFiles);
        if (mode != AnalyzerMode.None)
            analyzer = [.. analyzer, .. await PatternFindings.CollectAsync(index, head, NewLines, ct).ConfigureAwait(false)];
        analyzerWatch.Stop();

        var review = await new ReviewAgent(model, _o.Review).ReviewAsync(
            new ReviewInput(change.Files, head, analyzer, change.Title, change.Description, NewLines), ct).ConfigureAwait(false);

        var tests = new List<ProjectTests>();
        if (_o.GenerateTests && unsafeReason is not null)
            warnings.Add($"Test üretimi atlandı: PR derleme davranışını değiştirebilir ({unsafeReason}).");
        else if (_o.GenerateTests)
        {
            foreach (var project in projects.Where(p => !CodeContext.IsTestPath(p)))
            {
                var headSnap = ProjectSnapshot.FromDirectory(change.BaseRoot, project, change.HeadFiles, removed: change.RemovedFiles);
                var baseSnap = ProjectSnapshot.FromDirectory(change.BaseRoot, project);
                using var gen = new TestGenerator(testModel ?? model, _o.TestGen);
                tests.Add(new ProjectTests(project, await gen.RunAsync(new TestGenInput(change.Files, head, headSnap, baseSnap), ct).ConfigureAwait(false)));
            }
        }
        return new PipelineResult(review, analyzer, projects, tests, warnings, analyzerWatch.Elapsed, sw.Elapsed);
    }

    internal static IEnumerable<string> FindProjects(ChangeSet change)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var f in change.Files)
        {
            var path = f.NewPath ?? f.OldPath;
            if (path is null || !path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) continue;
            var dir = Path.GetDirectoryName(Path.Combine(change.BaseRoot, path.Replace('/', Path.DirectorySeparatorChar)));
            while (dir is not null && dir.StartsWith(change.BaseRoot, StringComparison.OrdinalIgnoreCase))
            {
                if (Directory.Exists(dir))
                {
                    var proj = Directory.EnumerateFiles(dir, "*.csproj").Order(StringComparer.Ordinal).FirstOrDefault();
                    if (proj is not null)
                    {
                        found.Add(Path.GetRelativePath(change.BaseRoot, proj).Replace('\\', '/'));
                        break;
                    }
                }
                if (string.Equals(dir, change.BaseRoot, StringComparison.OrdinalIgnoreCase)) break;
                dir = Path.GetDirectoryName(dir);
            }
        }
        return found;
    }

    private async Task<IReadOnlyList<Finding>> BuildAnalyzersAsync(ChangeSet change, DiffIndex index, IReadOnlyList<string> projects, List<string> warnings, CancellationToken ct)
    {
        var headDiags = new List<AnalyzerDiagnostic>();
        var baseDiags = new List<AnalyzerDiagnostic>();
        var broken = new List<AnalyzerDiagnostic>();
        var timeout = _o.BuildTimeout ?? TimeSpan.FromMinutes(5);
        foreach (var project in projects)
        {
            IReadOnlyList<AnalyzerDiagnostic> errors = [];
            var headSnap = ProjectSnapshot.FromDirectory(change.BaseRoot, project, change.HeadFiles, removed: change.RemovedFiles);
            using (var ws = AnalysisWorkspace.Create(headSnap))
            {
                var r = await BuildRunner.RunAsync(ws.Root, project, timeout, ct).ConfigureAwait(false);
                if (!r.Succeeded) warnings.Add($"{project}: PR derlemesi başarısız{(r.TimedOut ? " (zaman aşımı)" : "")}");
                headDiags.AddRange(r.Diagnostics);
                if (!r.Succeeded) errors = r.Diagnostics;
            }
            if (!File.Exists(Path.Combine(change.BaseRoot, project))) continue;
            var baseSnap = ProjectSnapshot.FromDirectory(change.BaseRoot, project);
            using (var ws = AnalysisWorkspace.Create(baseSnap))
            {
                var r = await BuildRunner.RunAsync(ws.Root, project, timeout, ct).ConfigureAwait(false);
                if (r.Succeeded) broken.AddRange(errors);
                else warnings.Add($"{project}: base derlemesi başarısız");
                baseDiags.AddRange(r.Diagnostics);
            }
        }
        IReadOnlyList<string>? Now(string p) => Lines(change.HeadFiles, change.BaseRoot, p, change.RemovedFiles);
        return [.. CompileErrors.ToFindings(broken, index, Now), .. DiagnosticMapper.ToFindings(headDiags, index, Now, baseDiags, p => Lines(null, change.BaseRoot, p, []))];
    }

    private static async Task<IReadOnlyList<Finding>> InProcessAnalyzersAsync(ChangeSet change, DiffIndex index, CodeContext head, string? scope, CancellationToken ct)
    {
        var changed = change.Files.Where(f => f.NewPath is not null).Select(f => DiffIndex.Normalize(f.NewPath!)).ToList();
        var headDiags = await CompilerDiagnostics.CollectAsync(head, changed, ct).ConfigureAwait(false);
        var oldPaths = change.Files.Where(f => f.OldPath is not null).Select(f => DiffIndex.Normalize(f.OldPath!)).ToList();
        using var baseCtx = CodeContext.FromDirectory(change.BaseRoot, prefix: scope);
        var baseDiags = await CompilerDiagnostics.CollectAsync(baseCtx, oldPaths, ct).ConfigureAwait(false);
        IReadOnlyList<string>? Now(string p) => Lines(change.HeadFiles, change.BaseRoot, p, change.RemovedFiles);
        return [.. await CompileErrors.CollectAsync(index, baseCtx, head, Now, ct).ConfigureAwait(false), .. DiagnosticMapper.ToFindings(headDiags, index, Now, baseDiags, p => Lines(null, change.BaseRoot, p, []))];
    }

    internal static IReadOnlyList<string>? Lines(IReadOnlyDictionary<string, string>? overrides, string root, string path, IReadOnlyList<string> removed)
    {
        path = DiffIndex.Normalize(path);
        if (removed.Contains(path)) return null;
        if (overrides is not null && overrides.TryGetValue(path, out var text)) return text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (!ChangeSet.SafeRelative(root, path)) return null;
        var full = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(full) ? File.ReadAllText(full).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n') : null;
    }
}
