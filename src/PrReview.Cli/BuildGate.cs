using PrReview.Core;

namespace PrReview.Cli;

/// <summary>
/// Decides whether building the PR can run code the PR author controls. Compiling plain C# runs nothing;
/// MSBuild files, scripts, analyzers, source generators and inline tasks do.
/// </summary>
public static class BuildGate
{
    private static readonly string[] InertExtensions = [".cs", ".md", ".txt", ".sln", ".slnx"];
    private static readonly string[] GeneratorMarkers = ["Microsoft.CodeAnalysis", "IsRoslynComponent", "OutputItemType=\"Analyzer\"", "<OutputItemType>Analyzer"];
    private static readonly string[] CodeRunningMarkers = ["TaskFactory", "<Exec", "UsingTask"];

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

        foreach (var file in BuildFiles(change.BaseRoot, projects))
        {
            var text = File.ReadAllText(file);
            var rel = Path.GetRelativePath(change.BaseRoot, file).Replace('\\', '/');
            if (GeneratorMarkers.Any(m => text.Contains(m, StringComparison.Ordinal))) return "analizör/kaynak üretici projesi: " + rel;
            if (CodeRunningMarkers.Any(m => text.Contains(m, StringComparison.Ordinal))) return "derlemede kod çalıştıran hedef: " + rel;
        }
        return null;
    }

    private static IEnumerable<string> BuildFiles(string root, IEnumerable<string> projects)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in projects)
        {
            var full = Path.GetFullPath(Path.Combine(root, project.Replace('/', Path.DirectorySeparatorChar)));
            if (File.Exists(full) && seen.Add(full)) yield return full;
            for (var dir = Path.GetDirectoryName(full); dir is not null && dir.StartsWith(root, StringComparison.OrdinalIgnoreCase); dir = Path.GetDirectoryName(dir))
            {
                foreach (var f in Directory.EnumerateFiles(dir, "Directory.Build.*").Concat(Directory.EnumerateFiles(dir, "*.targets")))
                    if (seen.Add(f)) yield return f;
                if (string.Equals(dir.TrimEnd(Path.DirectorySeparatorChar), root.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) break;
            }
        }
    }
}
