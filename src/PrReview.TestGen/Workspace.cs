using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace PrReview.TestGen;

public sealed record ProjectSnapshot(string ProjectPath, IReadOnlyDictionary<string, string> Files)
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
        var root = Path.GetFullPath(repoRoot);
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
                if (info.Length > maxFileBytes || f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                files[rel(f)] = File.ReadAllText(f).Replace("\r\n", "\n", StringComparison.Ordinal);
            }
            foreach (var sub in Directory.EnumerateDirectories(d))
                if (!Skipped.Contains(Path.GetFileName(sub), StringComparer.OrdinalIgnoreCase)
                    && !File.GetAttributes(sub).HasFlag(FileAttributes.ReparsePoint))
                    stack.Push(sub);
        }
    }

    public string TargetFramework()
    {
        if (!Files.TryGetValue(ProjectPath, out var xml)) return "net10.0";
        try
        {
            var tf = XDocument.Parse(xml).Descendants().FirstOrDefault(e => e.Name.LocalName is "TargetFramework")?.Value;
            return string.IsNullOrWhiteSpace(tf) ? "net10.0" : tf.Trim();
        }
        catch (System.Xml.XmlException)
        {
            return "net10.0";
        }
    }
}

public sealed record ProcessResult(int ExitCode, bool TimedOut, string Output, TimeSpan Elapsed);

/// <summary>A temp copy of a project closure for an analyzer build; restore uses only the local NuGet cache.</summary>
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

public static partial class ProcessRunner
{
    public static IReadOnlyDictionary<string, string> SafeEnvironment()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry e in Environment.GetEnvironmentVariables())
        {
            var name = (string)e.Key;
            if (SecretName().IsMatch(name)) continue;
            env[name] = (string?)e.Value ?? "";
        }
        env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        env["DOTNET_NOLOGO"] = "1";
        env["MSBUILDDISABLENODEREUSE"] = "1";
        env["DOTNET_CLI_UI_LANGUAGE"] = "en";
        return env;
    }

    public static async Task<ProcessResult> RunAsync(string workingDirectory, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct = default)
    {
        var psi = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment.Clear();
        foreach (var (k, v) in SafeEnvironment()) psi.Environment[k] = v;
        var sw = Stopwatch.StartNew();
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("dotnet başlatılamadı");
        p.StandardInput.Close();
        var output = new StringBuilder();
        var outTask = PumpAsync(p.StandardOutput, output);
        var errTask = PumpAsync(p.StandardError, output);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        var timedOut = false;
        try
        {
            await p.WaitForExitAsync(cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            timedOut = true;
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            await p.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        await Task.WhenAll(outTask, errTask).ConfigureAwait(false);
        string text;
        lock (output) text = output.ToString();
        return new ProcessResult(timedOut ? -1 : p.ExitCode, timedOut, text.Length > 20_000 ? text[^20_000..] : text, sw.Elapsed);
    }

    private static async Task PumpAsync(StreamReader reader, StringBuilder sink)
    {
        var buffer = new char[4096];
        int n;
        while ((n = await reader.ReadAsync(buffer).ConfigureAwait(false)) > 0)
            lock (sink) sink.Append(buffer, 0, n);
    }

    [GeneratedRegex("(KEY|TOKEN|SECRET|PASSWORD|PASSWD|CREDENTIAL|_PAT$|CONNECTIONSTRING)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretName();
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
    public const string TestProjectDir = "prr-tests";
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
        ws.WriteFile("Directory.Build.props", """
            <Project>
              <PropertyGroup>
                <RunAnalyzers>false</RunAnalyzers>
                <EnableNETAnalyzers>false</EnableNETAnalyzers>
                <TreatWarningsAsErrors>false</TreatWarningsAsErrors>
                <NuGetAudit>false</NuGetAudit>
                <GenerateDocumentationFile>false</GenerateDocumentationFile>
              </PropertyGroup>
            </Project>
            """);
        ws.WriteFile("Directory.Build.targets", "<Project />");
        ws.WriteFile("Directory.Packages.props", "<Project><PropertyGroup><ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup></Project>");
        ws.WriteFile("nuget.config", OfflineNuGetConfig());
        var projectRef = Path.GetRelativePath(Path.Combine(root, TestProjectDir), Path.Combine(root, project.ProjectPath)).Replace('/', '\\');
        ws.WriteFile($"{TestProjectDir}/PrrTests.csproj", $"""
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
        ws.WriteFile($"{TestProjectDir}/GeneratedTests.cs", testCode);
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

    public void WriteFile(string relativePath, string content)
    {
        var full = Path.GetFullPath(Path.Combine(Root, relativePath));
        if (!full.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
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
        var build = await ProcessRunner.RunAsync(Root,
            ["build", $"{TestProjectDir}/PrrTests.csproj", "-nologo", "-v", "q", "--disable-build-servers", "-p:UseSharedCompilation=false"],
            buildTimeout, ct).ConfigureAwait(false);
        if (build.TimedOut || build.ExitCode != 0)
            return new TestRunResult(false, build.TimedOut, 0, 0, 0, Errors(build.Output));
        var results = Path.Combine(Root, "results-" + Guid.NewGuid().ToString("N")[..6]);
        var test = await ProcessRunner.RunAsync(Root,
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
