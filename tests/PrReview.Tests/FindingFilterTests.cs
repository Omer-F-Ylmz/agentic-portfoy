using PrReview.Core;

namespace PrReview.Tests;

public class FindingFilterTests
{
    private const string Diff = """
        --- a/src/P.cs
        +++ b/src/P.cs
        @@ -1,6 +1,7 @@
         class P
         {
        -    int A(int x) => x;
        +    int A(int x) => x / 0;
        +    void B(Stream s) { s.Read(new byte[4]); }
             int C() => 1;
             int D() => 2;
         }

        """;

    private static readonly string[] NewLines =
    [
        "class P",
        "{",
        "    int A(int x) => x / 0;",
        "    void B(Stream s) { s.Read(new byte[4]); }",
        "    int C() => 1;",
        "    int D() => 2;",
        "}",
    ];

    private static FilterResult Run(IEnumerable<Finding> findings, FindingFilterOptions? o = null) =>
        FindingFilter.Apply(findings, new DiffIndex(UnifiedDiffParser.Parse(Diff)),
            p => p == "src/P.cs" ? NewLines : null, o);

    private static Finding F(int line, string evidence, Severity sev = Severity.High, string cat = "correctness", double conf = 0.9, string path = "src/P.cs") =>
        new(path, line, sev, cat, "m", evidence, Confidence: conf);

    [Fact]
    public void Same_line_findings_merge_into_one_comment()
    {
        var r = Run([F(3, "x / 0", Severity.Critical, "null-safety"), F(3, "x / 0", Severity.High, "correctness") with { Message = "ikinci", Source = "analyzer" }]);
        var k = Assert.Single(r.Kept);
        Assert.Equal("null-safety", k.Category);
        Assert.Equal(["null-safety", "correctness"], k.AllCategories);
        Assert.Contains("(correctness): ikinci", k.Message, StringComparison.Ordinal);
        Assert.Equal("analyzer+agent", k.Source);
        Assert.Equal(RejectReason.Duplicate, Assert.Single(r.Rejected).Reason);
    }

    [Fact]
    public void Merged_category_blocks_later_duplicate_on_adjacent_line()
    {
        var r = Run([F(3, "x / 0", Severity.Critical, "null-safety"), F(3, "x / 0", Severity.High, "correctness"), F(4, "s.Read", Severity.Medium, "correctness")]);
        Assert.Single(r.Kept);
        Assert.All(r.Rejected, x => Assert.Equal(RejectReason.Duplicate, x.Reason));
    }

    [Fact]
    public void Different_lines_with_different_categories_stay_separate()
    {
        var r = Run([F(3, "x / 0"), F(4, "s.Read", cat: "resource-leak")]);
        Assert.Equal(2, r.Kept.Count);
        Assert.All(r.Kept, k => Assert.Null(k.AlsoCategories));
    }

    [Fact]
    public void Valid_finding_is_kept()
    {
        var r = Run([F(3, "x / 0")]);
        Assert.Single(r.Kept);
        Assert.Empty(r.Rejected);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(0)]
    public void Lines_outside_the_diff_are_rejected(int line) =>
        Assert.Equal(RejectReason.NotInDiff, Assert.Single(Run([F(line, "x / 0")]).Rejected).Reason);

    [Fact]
    public void Other_files_are_rejected() =>
        Assert.Equal(RejectReason.NotInDiff, Assert.Single(Run([F(3, "x / 0", path: "src/Other.cs")]).Rejected).Reason);

    [Fact]
    public void Unknown_category_is_rejected() =>
        Assert.Equal(RejectReason.UnknownCategory, Assert.Single(Run([F(3, "x / 0", cat: "style")]).Rejected).Reason);

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("x")]
    public void Missing_evidence_is_rejected(string evidence) =>
        Assert.Equal(RejectReason.MissingEvidence, Assert.Single(Run([F(3, evidence)]).Rejected).Reason);

    [Fact]
    public void Fabricated_evidence_is_rejected() =>
        Assert.Equal(RejectReason.EvidenceMismatch, Assert.Single(Run([F(3, "items.Count / 0")]).Rejected).Reason);

    [Fact]
    public void Evidence_must_be_near_the_line()
    {
        var far = new FindingFilterOptions(EvidenceWindow: 0);
        Assert.Equal(RejectReason.EvidenceMismatch, Assert.Single(Run([F(3, "int D() => 2;")], far).Rejected).Reason);
        Assert.Single(Run([F(3, "int D() => 2;")]).Kept);
    }

    [Fact]
    public void Evidence_whitespace_is_normalised() =>
        Assert.Single(Run([F(4, "s.Read(new   byte[4]);\n")]).Kept);

    [Fact]
    public void Low_confidence_is_rejected() =>
        Assert.Equal(RejectReason.LowConfidence, Assert.Single(Run([F(3, "x / 0", conf: 0.3)]).Rejected).Reason);

    [Fact]
    public void Duplicates_keep_the_stronger_finding()
    {
        var r = Run([F(3, "x / 0", Severity.Medium), F(4, "s.Read", Severity.Critical), F(3, "x / 0", Severity.High, cat: "security")]);
        Assert.Equal(2, r.Kept.Count);
        Assert.Equal(Severity.Critical, r.Kept[0].Severity);
        Assert.Equal(RejectReason.Duplicate, Assert.Single(r.Rejected).Reason);
        Assert.Equal(Severity.Medium, r.Rejected[0].Finding.Severity);
    }

    [Fact]
    public void Comment_limit_keeps_most_severe()
    {
        var r = Run([F(5, "int C()", Severity.Low, "performance"), F(3, "x / 0", Severity.Critical), F(4, "s.Read", Severity.High, "resource-leak")],
            new FindingFilterOptions(MaxComments: 2));
        Assert.Equal([Severity.Critical, Severity.High], r.Kept.Select(f => f.Severity));
        Assert.Equal(RejectReason.OverLimit, Assert.Single(r.Rejected).Reason);
    }

    [Fact]
    public void Backslash_paths_are_normalised() =>
        Assert.Equal("src/P.cs", Assert.Single(Run([F(3, "x / 0", path: "src\\P.cs")]).Kept).Path);
}
