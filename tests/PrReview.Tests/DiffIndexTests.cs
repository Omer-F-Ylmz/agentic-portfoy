using PrReview.Core;

namespace PrReview.Tests;

public class DiffIndexTests
{
    private const string Diff = """
        diff --git a/src/S.cs b/src/S.cs
        --- a/src/S.cs
        +++ b/src/S.cs
        @@ -10,5 +10,4 @@
         a
         b
        -c
        +C
         d
        -e
        @@ -30,2 +30,3 @@
         x
        +y
         z
        diff --git a/gone.cs b/gone.cs
        deleted file mode 100644
        --- a/gone.cs
        +++ /dev/null
        @@ -1 +0,0 @@
        -q

        """;

    private static DiffIndex Index() => new(UnifiedDiffParser.Parse(Diff));

    [Theory]
    [InlineData(10, true)]
    [InlineData(12, true)]
    [InlineData(13, true)]
    [InlineData(14, false)]
    [InlineData(9, false)]
    [InlineData(31, true)]
    [InlineData(33, false)]
    public void Commentable_lines_are_inside_hunks(int line, bool expected) =>
        Assert.Equal(expected, Index().IsCommentable("src/S.cs", line));

    [Fact]
    public void Path_normalisation_and_unknown_files()
    {
        var index = Index();
        Assert.True(index.IsCommentable("src\\S.cs", 12));
        Assert.True(index.IsCommentable("./src/S.cs", 12));
        Assert.False(index.IsCommentable("other.cs", 12));
        Assert.Null(index.Get("gone.cs"));
        Assert.Single(index.Files);
    }

    [Fact]
    public void Added_and_touched_lines()
    {
        var index = Index();
        Assert.Equal([12, 31], index.AddedLines("src/S.cs"));
        Assert.Equal([12, 13, 31], index.TouchedNewLines("src/S.cs"));
        Assert.Empty(index.TouchedNewLines("nope.cs"));
    }

    [Fact]
    public void Applier_rejects_mismatched_base()
    {
        var f = UnifiedDiffParser.Parse("--- a/f\n+++ b/f\n@@ -1 +1 @@\n-a\n+b\n")[0];
        Assert.Equal("b\n", DiffApplier.Apply(f, "a\n"));
        Assert.Throws<DiffApplyException>(() => DiffApplier.Apply(f, "zzz\n"));
        Assert.Throws<DiffApplyException>(() => DiffApplier.Apply(f, ""));
    }
}
