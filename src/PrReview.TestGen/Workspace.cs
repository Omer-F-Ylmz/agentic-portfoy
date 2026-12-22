using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using PrReview.Core;

namespace PrReview.TestGen;

public sealed partial record ProjectSnapshot(string ProjectPath, IReadOnlyDictionary<string, string> Files)
{
    private static readonly string[] Skipped = ["bin", "obj", ".git", ".vs", "node_modules", "TestResults"];

    private static readonly string[] BuildConfigFiles = ["Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props", ".editorconfig"];

    /// <summary>
    /// Collects the project, every project it references (transitively) and the build configuration files of the
    /// folders above them up to the repository root. Overrides replace or add files; removed paths are dropped.
    /// </summary>
    public static ProjectSnapshot FromDirectory(string repoRoot, string projectPath, IReadOnlyDictionary<string, string>? overrides = null,
        long maxFileBytes = 1_000_000, IEnumerable<string>? removed = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(repoRoot);
        ArgumentException.ThrowIfNullOrEmpty(projectPath);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(repoRoot));
        string Rel(string full) => Path.GetRelativePath(root, full).Replace('\\', '/');
        bool Inside(string full) => full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        string Read(string full) => overrides is not null && overrides.TryGetValue(Rel(full), out var o) ? o : File.ReadAllText(full);

        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        var projects = new Queue<string>([Path.GetFullPath(Path.Combine(root, projectPath))]);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (projects.Count > 0)
        {
            var project = projects.Dequeue();
            if (!seen.Add(project) || !Inside(project)) continue;
            var projectDir = Path.GetDirectoryName(project)!;
            if (Directory.Exists(projectDir)) CollectDirectory(projectDir, files, Rel, maxFileBytes);
            for (var d = Path.GetDirectoryName(projectDir); d is not null && (Inside(d) || string.Equals(d, root, StringComparison.OrdinalIgnoreCase)); d = Path.GetDirectoryName(d))
            {
                foreach (var name in BuildConfigFiles)
                {
                    var f = Path.Combine(d, name);
                    if (File.Exists(f)) files[Rel(f)] = File.ReadAllText(f).Replace("\r\n", "\n", StringComparison.Ordinal);
                }
                if (string.Equals(d, root, StringComparison.OrdinalIgnoreCase)) break;
            }
            if (!File.Exists(project) && overrides?.ContainsKey(Rel(project)) != true) continue;
            try
            {
                foreach (var reference in XDocument.Parse(Read(project)).Descendants().Where(e => e.Name.LocalName == "ProjectReference"))
                {
                    var include = reference.Attribute("Include")?.Value;
                    if (string.IsNullOrWhiteSpace(include)) continue;
                    projects.Enqueue(Path.GetFullPath(Path.Combine(projectDir, include.Replace('\\', Path.DirectorySeparatorChar))));
                }
            }
            catch (System.Xml.XmlException) { }
        }
        if (overrides is not null)
            foreach (var (k, v) in overrides) files[k] = v;
        if (removed is not null)
            foreach (var r in removed) files.Remove(r);
        return new ProjectSnapshot(projectPath.Replace('\\', '/'), files);
    }

    private static void CollectDirectory(string dir, Dictionary<string, string> files, Func<string, string> rel, long maxFileBytes)
    {
        var stack = new Stack<string>([dir]);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            foreach (var f in Directory.EnumerateFiles(d))
            {
                var info = new FileInfo(f);
                if (info.Length > maxFileBytes || info.Name.Equals("nuget.config", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                files[rel(f)] = File.ReadAllText(f).Replace("\r\n", "\n", StringComparison.Ordinal);
            }
            foreach (var sub in Directory.EnumerateDirectories(d))
                if (!Skipped.Contains(Path.GetFileName(sub), StringComparer.OrdinalIgnoreCase)
                    && !File.GetAttributes(sub).HasFlag(FileAttributes.ReparsePoint))
                    stack.Push(sub);
        }
    }

    /// <summary>From the project file, or from the nearest Directory.Build.props when the repository sets it centrally.</summary>
    public string TargetFramework()
    {
        var dir = Path.GetDirectoryName(ProjectPath)?.Replace('\\', '/') ?? "";
        var candidates = new List<string> { ProjectPath };
        for (var d = dir; ; d = Path.GetDirectoryName(d)?.Replace('\\', '/') ?? "")
        {
            candidates.Add(d.Length == 0 ? "Directory.Build.props" : d + "/Directory.Build.props");
            if (d.Length == 0) break;
        }
        foreach (var file in candidates)
        {
            if (!Files.TryGetValue(file, out var xml)) continue;
            try
            {
                var values = XDocument.Parse(xml).Descendants().Where(e => e.Name.LocalName is "TargetFramework" or "TargetFrameworks").SelectMany(e => e.Value.Split(';'))
                    .Select(v => v.Trim()).Where(v => PlainFramework().IsMatch(v)).ToList();
                if (values.Count > 0) return values.MaxBy(v => double.Parse(v[3..], CultureInfo.InvariantCulture))!;
            }
            catch (System.Xml.XmlException)
            {
            }
        }
        return "net10.0";
    }

    [GeneratedRegex(@"^net\d{1,2}\.\d$", RegexOptions.CultureInvariant)]
    private static partial Regex PlainFramework();
}

/// <summary>
/// A temp copy of a project closure for an analyzer build. Restore uses only the local NuGet cache: the repository's own
/// NuGet settings are not copied, so no feed is contacted and none of its credentials are needed.
/// </summary>
public sealed class AnalysisWorkspace : IDisposable
{
    private AnalysisWorkspace(string root) => Root = root;

    public string Root { get; }

    public static AnalysisWorkspace Create(ProjectSnapshot project)
    {
        ArgumentNullException.ThrowIfNull(project);
        var root = Path.Combine(Path.GetTempPath(), "prr-an-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(root);
        foreach (var (rel, content) in project.Files)
        {
            var full = Path.GetFullPath(Path.Combine(root, rel));
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }
        File.WriteAllText(Path.Combine(root, "nuget.config"), TestWorkspace.OfflineNuGetConfig());
        return new AnalysisWorkspace(root);
    }

    public void Dispose()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(Root)) Directory.Delete(Root, true);
                return;
            }
            catch (IOException) { Thread.Sleep(300); }
            catch (UnauthorizedAccessException) { Thread.Sleep(300); }
        }
    }
}

public sealed record TestRunResult(bool Built, bool TimedOut, int Total, int Passed, int Failed, string Log)
{
    public bool AllPassed => Built && !TimedOut && Total > 0 && Failed == 0 && Passed == Total;
}

/// <summary>
/// A throwaway copy of one project plus a generated xUnit project, in the temp folder.
/// Restore only uses the local NuGet cache; analyzers and NuGet audit are off so nothing reaches the network.
/// Generated test code is still executed: run this only on trusted input or inside a sandbox.
/// </summary>
public sealed partial class TestWorkspace : IDisposable
{
    public const string TestProjectDir = "t";
    private const string SourceDir = "r";

    /// <summary>
    /// Settings given on the command line win over every file of the repository, so its own Directory.Build and central
    /// package version files stay in place and the project still builds the way it does at home.
    /// </summary>
    private static readonly string[] BuildSettings =
    [
        "-p:RunAnalyzers=false", "-p:EnableNETAnalyzers=false", "-p:TreatWarningsAsErrors=false", "-p:NuGetAudit=false",
        "-p:GenerateDocumentationFile=false", "-p:UseSharedCompilation=false",
    ];

    private readonly ProjectSnapshot _project;

    private TestWorkspace(string root, ProjectSnapshot project)
    {
        Root = root;
        _project = project;
    }

    public string Root { get; }

    public static TestWorkspace Create(ProjectSnapshot project, string testCode)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(testCode);
        var root = Path.Combine(Path.GetTempPath(), "prr-ws-" + Guid.NewGuid().ToString("N")[..12]);
        Directory.CreateDirectory(root);
        var ws = new TestWorkspace(root, project);
        foreach (var (rel, content) in project.Files) ws.WriteFile(rel, content);
        ws.WriteTestFile("../nuget.config", OfflineNuGetConfig());
        ws.WriteTestFile("Directory.Build.props", "<Project />");
        ws.WriteTestFile("Directory.Build.targets", "<Project />");
        ws.WriteTestFile("Directory.Packages.props", "<Project />");
        var projectRef = Path.GetRelativePath(Path.Combine(root, TestProjectDir), Path.Combine(root, SourceDir, project.ProjectPath)).Replace('/', '\\');
        ws.WriteTestFile("PrrTests.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>{project.TargetFramework()}</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>disable</Nullable>
                <IsPackable>false</IsPackable>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.14.1" />
                <PackageReference Include="xunit" Version="2.9.3" />
                <PackageReference Include="xunit.runner.visualstudio" Version="3.1.4" />
              </ItemGroup>
              <ItemGroup>
                <Using Include="Xunit" />
              </ItemGroup>
              <ItemGroup>
                <ProjectReference Include="{projectRef}" />
              </ItemGroup>
            </Project>
            """);
        ws.WriteTests(testCode);
        return ws;
    }

    public static string OfflineNuGetConfig()
    {
        var cache = Environment.GetEnvironmentVariable("NUGET_PACKAGES")
                    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        return $"""
            <?xml version="1.0" encoding="utf-8"?>
            <configuration>
              <packageSources>
                <clear />
                <add key="local-cache" value="{System.Security.SecurityElement.Escape(cache)}" />
              </packageSources>
            </configuration>
            """;
    }

    /// <summary>Writes a file of the copied repository; the path is relative to the repository root.</summary>
    public void WriteFile(string relativePath, string content) => Write(Path.Combine(Root, SourceDir), relativePath, content);

    public void WriteTests(string testCode) => WriteTestFile("GeneratedTests.cs", testCode);

    private void WriteTestFile(string name, string content) => Write(Root, Path.Combine(TestProjectDir, name), content);

    private static void Write(string root, string relativePath, string content)
    {
        var full = Path.GetFullPath(Path.Combine(root, relativePath));
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Çalışma alanı dışına yazma reddedildi: " + relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    public void ResetSource(string relativePath)
    {
        if (_project.Files.TryGetValue(relativePath, out var original)) WriteFile(relativePath, original);
    }

    public async Task<TestRunResult> BuildAndTestAsync(TimeSpan buildTimeout, TimeSpan testTimeout, CancellationToken ct = default)
    {
        var build = await ChildProcess.DotnetAsync(Root,
            ["build", $"{TestProjectDir}/PrrTests.csproj", "-nologo", "-v", "q", "--disable-build-servers", "-p:RestoreConfigFile=" + Path.Combine(Root, "nuget.config"), .. BuildSettings],
            buildTimeout, ct).ConfigureAwait(false);
        if (build.TimedOut || build.ExitCode != 0)
            return new TestRunResult(false, build.TimedOut, 0, 0, 0, Errors(build.Output));
        var results = Path.Combine(Root, "results-" + Guid.NewGuid().ToString("N")[..6]);
        var test = await ChildProcess.DotnetAsync(Root,
            ["test", $"{TestProjectDir}/PrrTests.csproj", "--no-build", "-nologo", "-v", "q", "--logger", "trx;LogFileName=r.trx", "--results-directory", results],
            testTimeout, ct).ConfigureAwait(false);
        if (test.TimedOut) return new TestRunResult(true, true, 0, 0, 0, "test timeout");
        var trx = Directory.Exists(results) ? Directory.EnumerateFiles(results, "*.trx", SearchOption.AllDirectories).FirstOrDefault() : null;
        if (trx is null) return new TestRunResult(true, false, 0, 0, 0, Tail(test.Output));
        var counters = XDocument.Load(trx).Descendants().FirstOrDefault(e => e.Name.LocalName == "Counters");
        int Count(string name) => int.TryParse(counters?.Attribute(name)?.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : 0;
        return new TestRunResult(true, false, Count("total"), Count("passed"), Count("failed"), Tail(test.Output));
    }

    private static string Errors(string output)
    {
        var errors = output.Split('\n').Where(l => ErrorLine().IsMatch(l)).Select(l => l.Trim()).Distinct().Take(8).ToList();
        return errors.Count > 0 ? string.Join('\n', errors) : Tail(output);
    }

    private static string Tail(string s) => s.Length > 2000 ? s[^2000..] : s;

    public void Dispose()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Directory.Exists(Root)) Directory.Delete(Root, true);
                return;
            }
            catch (IOException) { Thread.Sleep(300); }
            catch (UnauthorizedAccessException) { Thread.Sleep(300); }
        }
    }

    [GeneratedRegex(@"error (CS|NU|MSB)\d+", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorLine();
}
