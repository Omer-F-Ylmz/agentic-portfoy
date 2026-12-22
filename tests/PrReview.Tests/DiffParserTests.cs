using PrReview.Core;

namespace PrReview.Tests;

public class DiffParserTests
{
    private const string Simple = """
        diff --git a/src/Calc.cs b/src/Calc.cs
        index 1111111..2222222 100644
        --- a/src/Calc.cs
        +++ b/src/Calc.cs
        @@ -1,4 +1,5 @@ namespace Demo;
         public class Calc
         {
        -    public int Add(int a, int b) => a - b;
        +    public int Add(int a, int b) => a + b;
        +    public int Sub(int a, int b) => a - b;
         }

        """;

    [Fact]
    public void Parses_modified_file_with_line_numbers()
    {
        var f = Assert.Single(UnifiedDiffParser.Parse(Simple));
        Assert.Equal(FileChangeKind.Modified, f.Kind);
        Assert.Equal("src/Calc.cs", f.Path);
        var h = Assert.Single(f.Hunks);
        Assert.Equal("namespace Demo;", h.Section);
        Assert.Equal((1, 4, 1, 5), (h.OldStart, h.OldCount, h.NewStart, h.NewCount));
        Assert.Equal(2, f.AddedCount);
        Assert.Equal(1, f.DeletedCount);
        var del = h.Lines.Single(l => l.Kind == LineKind.Deleted);
        Assert.Equal(3, del.OldLine);
        Assert.Null(del.NewLine);
        Assert.Equal([3, 4], h.Lines.Where(l => l.Kind == LineKind.Added).Select(l => l.NewLine!.Value));
        Assert.Equal(5, h.Lines[^1].NewLine);
        Assert.Equal(4, h.Lines[^1].OldLine);
    }

    [Fact]
    public void Hostile_header_is_parsed_in_linear_time()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        UnifiedDiffParser.Parse("diff --git " + string.Concat(Enumerable.Repeat(" b/", 1_000_000)) + "\n");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), sw.Elapsed.ToString());
    }

    [Theory]
    [InlineData("a/x b/y.cs b/x b/y.cs", "x b/y.cs")]
    [InlineData("a/a.cs b/a.cs", "a.cs")]
    [InlineData("a/ b/ b/ b/", " b/")]
    public void Header_with_the_same_name_twice_is_split_in_the_middle(string header, string name)
    {
        var f = Assert.Single(UnifiedDiffParser.Parse($"diff --git {header}\nold mode 100644\nnew mode 100755\n"));
        Assert.Equal((name, name), (f.OldPath, f.NewPath));
    }

    [Fact]
    public void Empty_input_gives_no_files() => Assert.Empty(UnifiedDiffParser.Parse(""));

    [Fact]
    public void Added_and_deleted_files()
    {
        const string diff = """
            diff --git a/new.txt b/new.txt
            new file mode 100644
            index 0000000..e69de29
            --- /dev/null
            +++ b/new.txt
            @@ -0,0 +1,2 @@
            +bir
            +iki
            diff --git a/old.txt b/old.txt
            deleted file mode 100644
            index e69de29..0000000
            --- a/old.txt
            +++ /dev/null
            @@ -1 +0,0 @@
            -gitti

            """;
        var files = UnifiedDiffParser.Parse(diff);
        Assert.Equal(2, files.Count);
        Assert.Equal(FileChangeKind.Added, files[0].Kind);
        Assert.Null(files[0].OldPath);
        Assert.Equal("new.txt", files[0].NewPath);
        Assert.Equal("100644", files[0].NewMode);
        Assert.Equal(FileChangeKind.Deleted, files[1].Kind);
        Assert.Null(files[1].NewPath);
        Assert.Equal("old.txt", files[1].Path);
        Assert.Equal((1, 1), (files[1].Hunks[0].OldStart, files[1].Hunks[0].OldCount));
    }

    [Fact]
    public void Pure_rename_without_hunks()
    {
        const string diff = """
            diff --git a/a b/old name.cs b/b/new name.cs
            similarity index 100%
            rename from a b/old name.cs
            rename to b/new name.cs

            """;
        var f = Assert.Single(UnifiedDiffParser.Parse(diff));
        Assert.Equal(FileChangeKind.Renamed, f.Kind);
        Assert.Equal("a b/old name.cs", f.OldPath);
        Assert.Equal("b/new name.cs", f.NewPath);
        Assert.Equal(100, f.Similarity);
        Assert.Empty(f.Hunks);
    }

    [Fact]
    public void Copy_header()
    {
        const string diff = """
            diff --git a/x.cs b/y.cs
            similarity index 90%
            copy from x.cs
            copy to y.cs
            --- a/x.cs
            +++ b/y.cs
            @@ -1 +1 @@
            -a
            +b

            """;
        var f = Assert.Single(UnifiedDiffParser.Parse(diff));
        Assert.Equal(FileChangeKind.Copied, f.Kind);
        Assert.Equal(("x.cs", "y.cs"), (f.OldPath, f.NewPath));
    }

    [Fact]
    public void Binary_and_git_binary_patch_are_skipped()
    {
        const string diff = """
            diff --git a/logo.png b/logo.png
            index 1..2 100644
            Binary files a/logo.png and b/logo.png differ
            diff --git a/blob.bin b/blob.bin
            index 3..4 100644
            GIT binary patch
            literal 5
            McmZQzWMXFE0004N0RR91

            literal 0
            HcmV?d00001

            diff --git a/z.txt b/z.txt
            --- a/z.txt
            +++ b/z.txt
            @@ -1 +1 @@
            -a
            +b

            """;
        var files = UnifiedDiffParser.Parse(diff);
        Assert.Equal(3, files.Count);
        Assert.True(files[0].IsBinary);
        Assert.True(files[1].IsBinary);
        Assert.Empty(files[1].Hunks);
        Assert.False(files[2].IsBinary);
        Assert.Single(files[2].Hunks);
    }

    [Fact]
    public void Mode_change_only()
    {
        const string diff = """
            diff --git a/run.sh b/run.sh
            old mode 100644
            new mode 100755

            """;
        var f = Assert.Single(UnifiedDiffParser.Parse(diff));
        Assert.Equal(("100644", "100755"), (f.OldMode, f.NewMode));
        Assert.Equal(FileChangeKind.Modified, f.Kind);
        Assert.Equal("run.sh", f.Path);
    }

    [Fact]
    public void No_newline_markers_on_both_sides()
    {
        const string diff = """
            diff --git a/a.txt b/a.txt
            --- a/a.txt
            +++ b/a.txt
            @@ -1,2 +1,2 @@
             x
            -y
            \ No newline at end of file
            +z
            \ No newline at end of file

            """;
        var h = UnifiedDiffParser.Parse(diff)[0].Hunks[0];
        Assert.True(h.Lines[1].NoNewlineAtEnd);
        Assert.True(h.Lines[2].NoNewlineAtEnd);
        Assert.False(h.Lines[0].NoNewlineAtEnd);
    }

    [Fact]
    public void Omitted_counts_default_to_one()
    {
        const string diff = "--- a/f\n+++ b/f\n@@ -5 +5 @@\n-a\n+b\n";
        var h = UnifiedDiffParser.Parse(diff)[0].Hunks[0];
        Assert.Equal((5, 1, 5, 1), (h.OldStart, h.OldCount, h.NewStart, h.NewCount));
    }

    [Fact]
    public void Multiple_hunks_keep_line_numbers()
    {
        const string diff = """
            --- a/f.cs
            +++ b/f.cs
            @@ -2,2 +2,3 @@
             a
            +b
             c
            @@ -20,2 +21,1 @@ void M()
             x
            -y

            """;
        var f = UnifiedDiffParser.Parse(diff)[0];
        Assert.Equal(2, f.Hunks.Count);
        Assert.Equal(3, f.Hunks[0].Lines[1].NewLine);
        Assert.Equal(21, f.Hunks[1].Lines[0].NewLine);
        Assert.Equal(21, f.Hunks[1].Lines[1].OldLine);
    }

    [Fact]
    public void Plain_diff_u_with_timestamps()
    {
        const string diff = "--- old/a.c\t2026-12-18 10:00:00.000000000 +0300\n+++ new/a.c\t2026-12-18 10:01:00.000000000 +0300\n@@ -1 +1 @@\n-x\n+y\n";
        var f = Assert.Single(UnifiedDiffParser.Parse(diff));
        Assert.Equal(("old/a.c", "new/a.c"), (f.OldPath, f.NewPath));
        Assert.Equal(FileChangeKind.Renamed, f.Kind);
    }

    [Fact]
    public void Several_plain_diffs_in_a_row()
    {
        const string diff = "--- a/1\n+++ b/1\n@@ -1 +1 @@\n-a\n+b\n--- a/2\n+++ b/2\n@@ -1 +1 @@\n-c\n+d\n";
        var files = UnifiedDiffParser.Parse(diff);
        Assert.Equal(["1", "2"], files.Select(f => f.Path));
    }

    [Fact]
    public void Empty_line_inside_hunk_is_context()
    {
        const string diff = "--- a/f\n+++ b/f\n@@ -1,3 +1,3 @@\n a\n\n-b\n+c\n";
        var h = UnifiedDiffParser.Parse(diff)[0].Hunks[0];
        Assert.Equal(LineKind.Context, h.Lines[1].Kind);
        Assert.Equal("", h.Lines[1].Text);
    }

    [Fact]
    public void Format_patch_preamble_and_signature_are_ignored()
    {
        const string diff = """
            From 0123 Mon Sep 17 00:00:00 2001
            From: Test <t@example.com>
            Subject: [PATCH] fix

            ---
             f | 2 +-
             1 file changed

            diff --git a/f b/f
            --- a/f
            +++ b/f
            @@ -1 +1 @@
            -a
            +b
            --
            2.47.0

            """;
        var f = Assert.Single(UnifiedDiffParser.Parse(diff));
        Assert.Equal(2, f.Hunks[0].Lines.Count);
    }

    [Fact]
    public void Transport_crlf_is_stripped_but_content_cr_is_kept()
    {
        var transport = Simple.Replace("\n", "\r\n", StringComparison.Ordinal);
        var a = UnifiedDiffParser.Parse(transport)[0];
        Assert.DoesNotContain(a.Hunks[0].Lines, l => l.Text.EndsWith('\r'));
        Assert.Equal("src/Calc.cs", a.Path);

        const string contentCr = "--- a/f\n+++ b/f\n@@ -1 +1 @@\n-a\r\n+b\r\n";
        var b = UnifiedDiffParser.Parse(contentCr)[0];
        Assert.All(b.Hunks[0].Lines, l => Assert.EndsWith("\r", l.Text, StringComparison.Ordinal));
    }

    [Fact]
    public void Quoted_paths_with_octal_utf8()
    {
        const string diff = """
            diff --git "a/d\303\266k\303\274man.cs" "b/d\303\266k\303\274man.cs"
            --- "a/d\303\266k\303\274man.cs"
            +++ "b/d\303\266k\303\274man.cs"
            @@ -1 +1 @@
            -a
            +b

            """;
        var f = Assert.Single(UnifiedDiffParser.Parse(diff));
        Assert.Equal("döküman.cs", f.Path);
        Assert.Equal(FileChangeKind.Modified, f.Kind);
    }

    [Fact]
    public void Quoted_path_with_tab_and_quote_escapes() =>
        Assert.Equal("a\tb\"c", UnifiedDiffParser.ReadQuoted("\"a\\tb\\\"c\"", 0).Value);

    [Theory]
    [InlineData("--- a/f\n+++ b/f\n@@ -1,2 +1,2 @@\n a\n")]
    [InlineData("--- a/f\n+++ b/f\n@@ -1 +1 @@\n-a\n-b\n+c\n")]
    [InlineData("--- a/f\n+++ b/f\n@@ -x +1 @@\n-a\n+b\n")]
    [InlineData("--- a/f\n+++ b/f\n@@ -1 +1\n-a\n+b\n")]
    [InlineData("@@ -1 +1 @@\n-a\n+b\n")]
    [InlineData("--- a/f\n+++ b/f\n@@ -5,1 +5,1 @@\n-a\n+b\n@@ -1,1 +1,1 @@\n-c\n+d\n")]
    [InlineData("--- a/f\n+++ b/f\n@@ -1 +1 @@\n\\ No newline at end of file\n-a\n+b\n")]
    public void Malformed_diffs_throw_format_exception(string diff) =>
        Assert.Throws<DiffFormatException>(() => UnifiedDiffParser.Parse(diff));

    [Fact]
    public void Limits_are_enforced()
    {
        Assert.Throws<DiffFormatException>(() => UnifiedDiffParser.Parse(Simple, new DiffLimits(MaxChars: 10)));
        var many = string.Concat(Enumerable.Range(0, 5).Select(k => $"--- a/{k}\n+++ b/{k}\n@@ -1 +1 @@\n-a\n+b\n"));
        Assert.Throws<DiffFormatException>(() => UnifiedDiffParser.Parse(many, new DiffLimits(MaxFiles: 3)));
        Assert.Throws<DiffFormatException>(() => UnifiedDiffParser.Parse(Simple, new DiffLimits(MaxLinesPerFile: 3)));
    }

    [Fact]
    public void Random_garbage_never_throws_anything_but_format_exception()
    {
        var rng = new Random(42);
        var pieces = new[] { "diff --git a/x b/x\n", "--- a/x\n", "+++ b/x\n", "@@ -1,2 +1,2 @@\n", "@@ -0,0 +1 @@\n", " ctx\n", "+add\n", "-del\n", "\\ No newline at end of file\n", "rename from \"q\n", "\"\\377\"\n", "\n", "Binary files a b differ\n", "GIT binary patch\n" };
        for (var n = 0; n < 2000; n++)
        {
            var text = string.Concat(Enumerable.Range(0, rng.Next(1, 14)).Select(_ => pieces[rng.Next(pieces.Length)]));
            try { UnifiedDiffParser.Parse(text); }
            catch (DiffFormatException) { }
        }
    }
}
