using PrReview.Core;
using PrReview.TestGen;

namespace PrReview.Cli;

/// <summary>
/// Decides whether building the PR can run code the PR author controls. Compiling plain C# runs nothing;
/// MSBuild files, scripts, analyzers, source generators and inline tasks do.
/// </summary>
public static class BuildGate
{
    private static readonly string[] InertExtensions = [".cs", ".md", ".txt", ".sln", ".slnx"];
    private static readonly string[] GeneratorMarkers = ["Microsoft.CodeAnalysis", "IsRoslynComponent", "OutputItemType", "<Analyzer "];
    private static readonly string[] CodeRunningMarkers = ["TaskFactory", "<Exec", "UsingTask", "PreBuildEvent", "PostBuildEvent"];
    private static readonly string[] BuildExtensions = [".csproj", ".props", ".targets", ".proj", ".projitems", ".tasks", ".fsproj", ".vbproj"];

    public static string? Check(ChangeSet change, IEnumerable<string> projects)
    {
        ArgumentNullException.ThrowIfNull(change);
        ArgumentNullException.ThrowIfNull(projects);
        var changed = change.Files.SelectMany(f => new[] { f.NewPath, f.OldPath }).OfType<string>().Select(DiffIndex.Normalize).Distinct(StringComparer.Ordinal).ToList();
        foreach (var path in changed)
        {
            var name = Path.GetFileName(path);
            if (!InertExtensions.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase)) || name.StartsWith("Directory.", StringComparison.OrdinalIgnoreCase))
                return "derleme/betik dosyası değişti: " + path;
        }
        if (!changed.Any(p => p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))) return null;

        foreach (var (rel, text) in BuildFiles(change.BaseRoot, projects))
        {
            if (GeneratorMarkers.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase))) return "analizör/kaynak üretici projesi: " + rel;
            if (CodeRunningMarkers.Any(m => text.Contains(m, StringComparison.OrdinalIgnoreCase))) return "derlemede kod çalıştıran hedef: " + rel;
        }
        return null;
    }

    /// <summary>
    /// Every build file that the temporary copy will hold: the projects, all projects they reference and the files of the
    /// folders above them. A step in a referenced project can run a tool whose source the PR changed.
    /// </summary>
    private static IEnumerable<(string Path, string Text)> BuildFiles(string root, IEnumerable<string> projects)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in projects)
            foreach (var (path, text) in ProjectSnapshot.FromDirectory(root, project).Files)
                if (BuildExtensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase)) && seen.Add(path))
                    yield return (path, text);
    }
}
