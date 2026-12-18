using System.Text;
using PrReview.Core;

namespace PrReview.Tests;

public class RealGitDiffTests
{
    [Fact]
    public void Real_git_modification_round_trips()
    {
        using var repo = new GitRepo();
        repo.Write("src/A.cs", "class A\n{\n    int X() => 1;\n}\n");
        repo.Commit();
        repo.Write("src/A.cs", "class A\n{\n    int X() => 2;\n    int Y() => 3;\n}\n");
        var f = Assert.Single(UnifiedDiffParser.Parse(repo.Diff()));
        Assert.Equal("src/A.cs", f.Path);
        Assert.Equal("class A\n{\n    int X() => 2;\n    int Y() => 3;\n}\n",
            DiffApplier.Apply(f, "class A\n{\n    int X() => 1;\n}\n"));
    }

    [Fact]
    public void Real_git_rename_with_edit()
    {
        using var repo = new GitRepo();
        var body = string.Join("\n", Enumerable.Range(1, 30).Select(k => $"line {k}")) + "\n";
        repo.Write("eski/Dosya.cs", body);
        repo.Commit();
        File.Delete(Path.Combine(repo.Root, "eski", "Dosya.cs"));
        repo.Write("yeni/Dosya.cs", body.Replace("line 15", "line on beş", StringComparison.Ordinal));
        var f = Assert.Single(UnifiedDiffParser.Parse(repo.Diff()));
        Assert.Equal(FileChangeKind.Renamed, f.Kind);
        Assert.Equal(("eski/Dosya.cs", "yeni/Dosya.cs"), (f.OldPath, f.NewPath));
        Assert.NotNull(f.Similarity);
        Assert.Equal(body.Replace("line 15", "line on beş", StringComparison.Ordinal), DiffApplier.Apply(f, body));
    }

    [Fact]
    public void Real_git_binary_file()
    {
        using var repo = new GitRepo();
        repo.WriteBytes("img.bin", [0, 1, 2, 3, 0, 255]);
        repo.Commit();
        repo.WriteBytes("img.bin", [0, 9, 9, 3, 0, 254, 7]);
        var f = Assert.Single(UnifiedDiffParser.Parse(repo.Diff()));
        Assert.True(f.IsBinary);
        Assert.Throws<DiffApplyException>(() => DiffApplier.Apply(f, ""));
        var withPatch = Assert.Single(UnifiedDiffParser.Parse(repo.Diff("--binary")));
        Assert.True(withPatch.IsBinary);
    }

    [Fact]
    public void Real_git_quoted_turkish_path()
    {
        using var repo = new GitRepo();
        repo.Write("Sipariş İşleri/Ödeme.cs", "a\n");
        repo.Commit();
        repo.Write("Sipariş İşleri/Ödeme.cs", "b\n");
        var raw = repo.Diff();
        Assert.Contains("\\", raw, StringComparison.Ordinal);
        var f = Assert.Single(UnifiedDiffParser.Parse(raw));
        Assert.Equal("Sipariş İşleri/Ödeme.cs", f.Path);
    }

    [Fact]
    public void Real_git_crlf_file_keeps_carriage_returns()
    {
        using var repo = new GitRepo();
        const string before = "a\r\nb\r\nc\r\n";
        const string after = "a\r\nB\r\nc\r\n";
        repo.Write("w.txt", before);
        repo.Commit();
        repo.Write("w.txt", after);
        var f = Assert.Single(UnifiedDiffParser.Parse(repo.Diff()));
        Assert.Equal(after, DiffApplier.Apply(f, before));
    }

    [Fact]
    public void Real_git_added_and_deleted()
    {
        using var repo = new GitRepo();
        repo.Write("gone.cs", "x\ny\n");
        repo.Commit();
        File.Delete(Path.Combine(repo.Root, "gone.cs"));
        repo.Write("born.cs", "yeni\n");
        var files = UnifiedDiffParser.Parse(repo.Diff("--no-renames"));
        Assert.Equal(2, files.Count);
        var born = files.Single(f => f.Kind == FileChangeKind.Added);
        Assert.Equal("yeni\n", DiffApplier.Apply(born, ""));
        var gone = files.Single(f => f.Kind == FileChangeKind.Deleted);
        Assert.Equal("", DiffApplier.Apply(gone, "x\ny\n"));
    }

    [Fact]
    public void Property_random_edits_round_trip_through_real_git()
    {
        var rng = new Random(20261218);
        using var repo = new GitRepo();
        var words = new[] { "var", "x", "=", "1;", "if", "(a)", "{", "}", "return", "ğüşiöç", "İ", "\t", "  ", "//", "\"s\"", "null" };
        for (var iter = 0; iter < 60; iter++)
        {
            var nl = iter % 3 == 0 ? "\r\n" : "\n";
            var oldLines = Enumerable.Range(0, rng.Next(0, 40)).Select(_ => RandomLine(rng, words)).ToList();
            var newLines = Mutate(rng, oldLines, words);
            var oldText = Join(oldLines, nl, rng.Next(4) != 0);
            var newText = Join(newLines, nl, rng.Next(4) != 0);
            var name = $"f{iter}.cs";
            repo.Write(name, oldText);
            repo.Commit($"o{iter}");
            repo.Write(name, newText);
            var diffText = repo.Diff("-U" + rng.Next(0, 5).ToString(System.Globalization.CultureInfo.InvariantCulture));
            repo.Commit($"n{iter}");
            if (oldText == newText) { Assert.Empty(UnifiedDiffParser.Parse(diffText)); continue; }
            var f = Assert.Single(UnifiedDiffParser.Parse(diffText));
            Assert.Equal(newText, DiffApplier.Apply(f, oldText));
            var index = new DiffIndex([f]);
            foreach (var added in index.AddedLines(name))
                Assert.True(index.IsCommentable(name, added));
        }
    }

    private static string RandomLine(Random rng, string[] words) =>
        string.Join(' ', Enumerable.Range(0, rng.Next(0, 6)).Select(_ => words[rng.Next(words.Length)]));

    private static List<string> Mutate(Random rng, List<string> lines, string[] words)
    {
        var result = new List<string>(lines);
        var ops = rng.Next(0, 6);
        for (var k = 0; k < ops; k++)
        {
            var op = rng.Next(3);
            if (op == 0 || result.Count == 0) result.Insert(rng.Next(result.Count + 1), RandomLine(rng, words));
            else if (op == 1) result.RemoveAt(rng.Next(result.Count));
            else result[rng.Next(result.Count)] = RandomLine(rng, words) + "!";
        }
        return result;
    }

    private static string Join(List<string> lines, string nl, bool trailing)
    {
        if (lines.Count == 0) return "";
        var sb = new StringBuilder(string.Join(nl, lines));
        if (trailing) sb.Append(nl);
        return sb.ToString();
    }
}
