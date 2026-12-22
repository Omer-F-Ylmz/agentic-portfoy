using Microsoft.CodeAnalysis;
using PrReview.Core;

namespace PrReview.Tests;

public class CodeContextTests
{
    private const string Orders = """
        namespace Shop;

        public sealed class OrderService
        {
            private readonly List<decimal> _items = new();

            public OrderService(int capacity)
            {
                Capacity = capacity;
            }

            public int Capacity { get; }

            public decimal Total()
            {
                var sum = 0m;
                foreach (var i in _items) sum += i;
                return sum;
            }

            internal void Add(decimal price) => _items.Add(price);

            private sealed class Audit
            {
                public string Note() => "x";
            }
        }
        """;

    private const string Caller = """
        namespace Shop;

        public static class Checkout
        {
            public static decimal Run(OrderService s)
            {
                s.Add(10m);
                return s.Total();
            }
        }
        """;

    private const string Tests = """
        namespace Shop.Tests;

        public class OrderServiceTests
        {
            public void Total_is_zero() => _ = new Shop.OrderService(1).Total();
        }
        """;

    private static CodeContext Ctx() => CodeContext.FromSources([
        ("src/Shop/OrderService.cs", Orders),
        ("src/Shop/Checkout.cs", Caller),
        ("tests/Shop.Tests/OrderServiceTests.cs", Tests),
    ]);

    [Fact]
    public async Task Changed_method_body_maps_to_method()
    {
        using var ctx = Ctx();
        var s = Assert.Single(await ctx.ChangedSymbolsAsync("src/Shop/OrderService.cs", [17, 18]));
        Assert.Equal("method", s.Kind);
        Assert.Equal("Total", s.Name);
        Assert.Equal("OrderService.Total()", s.DisplayName);
        Assert.Equal([17, 18], s.ChangedLines);
        Assert.True(s.IsPublicApi);
        Assert.Equal((14, 19), (s.StartLine, s.EndLine));
    }

    [Fact]
    public async Task Several_members_are_grouped_and_ordered()
    {
        using var ctx = Ctx();
        var symbols = await ctx.ChangedSymbolsAsync("src/Shop/OrderService.cs", [21, 9, 12, 5]);
        Assert.Equal(["field", "constructor", "property", "method"], symbols.Select(s => s.Kind));
        Assert.False(symbols[0].IsPublicApi);
        Assert.False(symbols[3].IsPublicApi);
        Assert.Equal("Add", symbols[3].Name);
    }

    [Fact]
    public async Task Nested_type_member_and_type_lines()
    {
        using var ctx = Ctx();
        var nested = Assert.Single(await ctx.ChangedSymbolsAsync("src/Shop/OrderService.cs", [25]));
        Assert.Equal("Note", nested.Name);
        Assert.False(nested.IsPublicApi);
        var type = Assert.Single(await ctx.ChangedSymbolsAsync("src/Shop/OrderService.cs", [3]));
        Assert.Equal("type", type.Kind);
        Assert.Equal("OrderService", type.Name);
    }

    [Fact]
    public async Task Lines_outside_declarations_and_unknown_files_give_nothing()
    {
        using var ctx = Ctx();
        Assert.Empty(await ctx.ChangedSymbolsAsync("src/Shop/OrderService.cs", [1, 0, 500]));
        Assert.Empty(await ctx.ChangedSymbolsAsync("nope.cs", [3]));
    }

    [Fact]
    public async Task References_cover_callers_and_tests()
    {
        using var ctx = Ctx();
        var total = Assert.Single(await ctx.ChangedSymbolsAsync("src/Shop/OrderService.cs", [17]));
        var refs = await ctx.ReferencesAsync(total);
        Assert.Equal(2, refs.Count);
        var caller = refs.Single(r => !r.InTestCode);
        Assert.Equal(("src/Shop/Checkout.cs", 8), (caller.Path, caller.Line));
        Assert.Equal("return s.Total();", caller.LineText);
        Assert.Equal("Checkout.Run(OrderService)", caller.EnclosingMember);
        Assert.Contains(refs, r => r.InTestCode && r.Path.StartsWith("tests/", StringComparison.Ordinal));
        Assert.Single(await ctx.ReferencesAsync(total, max: 1));
    }

    [Fact]
    public async Task References_of_internal_method_and_field()
    {
        using var ctx = Ctx();
        var symbols = await ctx.ChangedSymbolsAsync("src/Shop/OrderService.cs", [5, 21]);
        var fieldRefs = await ctx.ReferencesAsync(symbols[0]);
        Assert.Equal([17, 21], fieldRefs.Select(r => r.Line));
        var addRefs = await ctx.ReferencesAsync(symbols[1]);
        Assert.Equal(7, Assert.Single(addRefs).Line);
    }

    [Fact]
    public async Task Snippet_and_lines()
    {
        using var ctx = Ctx();
        var snippet = await ctx.SnippetAsync("src/Shop/OrderService.cs", 14, 15);
        Assert.Equal("    public decimal Total()\n    {", snippet!.ReplaceLineEndings("\n"));
        Assert.Equal("", await ctx.SnippetAsync("src/Shop/OrderService.cs", 40, 50));
        var lines = await ctx.LinesAsync("src/Shop/Checkout.cs");
        Assert.Equal("        return s.Total();", lines![7]);
        Assert.Null(await ctx.LinesAsync("nope.cs"));
    }

    [Fact]
    public async Task Records_interfaces_and_expression_members()
    {
        using var ctx = CodeContext.FromSources([("a.cs", """
            public interface IRepo
            {
                int Count();
            }
            public record Money(decimal Amount)
            {
                public Money Add(Money o) => this with { Amount = Amount + o.Amount };
            }
            public enum State { A, B }
            """)]);
        var s = await ctx.ChangedSymbolsAsync("a.cs", [3, 7, 9]);
        Assert.Equal(["method", "method", "enum"], s.Select(x => x.Kind));
        Assert.Equal("Count", s[0].Name);
        Assert.Equal("Add", s[1].Name);
    }

    [Fact]
    public void From_directory_skips_build_output_and_big_files()
    {
        var root = Path.Combine(Path.GetTempPath(), "prr-dir-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "src", "bin"));
            Directory.CreateDirectory(Path.Combine(root, "src", "obj"));
            File.WriteAllText(Path.Combine(root, "src", "A.cs"), "class A {}");
            File.WriteAllText(Path.Combine(root, "src", "bin", "Gen.cs"), "class Gen {}");
            File.WriteAllText(Path.Combine(root, "src", "obj", "G.cs"), "class G {}");
            File.WriteAllText(Path.Combine(root, "Big.cs"), new string('/', 5000));
            using var ctx = CodeContext.FromDirectory(root, new SourceLoadOptions(MaxFileBytes: 1000));
            Assert.Equal(["src/A.cs"], ctx.Paths);
            Assert.Equal(1, ctx.SkippedFiles);
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("tests/A/B.cs", true)]
    [InlineData("src/Shop.Tests/X.cs", true)]
    [InlineData("src/Shop/MoneyTests.cs", true)]
    [InlineData("src/Shop/MoneyTest.cs", true)]
    [InlineData("src/Shop.UnitTests/X.cs", true)]
    [InlineData("unittests/x.cs", true)]
    [InlineData("src/TestHelpers/X.cs", true)]
    [InlineData("src/Shop.Specs/X.cs", true)]
    [InlineData("src/Contest/X.cs", false)]
    [InlineData("src/Latest/Attestation.cs", false)]
    [InlineData("src/Inspector/Spectre.Console.cs", false)]
    [InlineData("src/Shop/OrderService.cs", false)]
    public void Test_path_heuristic(string path, bool expected) => Assert.Equal(expected, CodeContext.IsTestPath(path));

    [Fact]
    public async Task Changed_symbols_from_real_diff()
    {
        var diff = """
            diff --git a/src/Shop/OrderService.cs b/src/Shop/OrderService.cs
            --- a/src/Shop/OrderService.cs
            +++ b/src/Shop/OrderService.cs
            @@ -16,3 +16,3 @@
                     var sum = 0m;
            -        foreach (var i in _items) sum -= i;
            +        foreach (var i in _items) sum += i;
                     return sum;

            """;
        var index = new DiffIndex(UnifiedDiffParser.Parse(diff));
        using var ctx = Ctx();
        var s = Assert.Single(await ctx.ChangedSymbolsAsync("src/Shop/OrderService.cs", index.TouchedNewLines("src/Shop/OrderService.cs")));
        Assert.Equal("Total", s.Name);
    }

    /// <summary>In a browser the callers are found by reading the files. Both searches have to agree, for every member of the sample project.</summary>
    [Fact]
    public async Task Both_reference_searches_find_the_same_places()
    {
        var bench = Path.Combine(Bench.Root, "bench");
        using var ctx = CodeContext.FromSources([.. Directory.EnumerateFiles(bench, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Path.GetRelativePath(Bench.Root, f).Replace('\\', '/'), File.ReadAllText(f)))]);
        var compilation = await ctx.Project.GetCompilationAsync();
        var members = 0;
        var places = 0;
        foreach (var type in compilation!.GlobalNamespace.GetNamespaceMembers().Where(n => n.Name.StartsWith("Ledger", StringComparison.Ordinal)).SelectMany(n => n.GetTypeMembers()))
        {
            foreach (var member in type.GetMembers().Where(m => !m.IsImplicitlyDeclared && m.CanBeReferencedByName || m is IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.UserDefinedOperator, IsImplicitlyDeclared: false }))
            {
                static string[] Text(IEnumerable<(Document Document, int At)> found) => [.. found.Select(p => $"{p.Document.FilePath}:{p.At}").Distinct().Order(StringComparer.Ordinal)];
                var library = Text(await ctx.FindAsync(member));
                var walk = Text(await ctx.WalkAsync(member));
                // From an interface or a base member the library goes on to every other type that has it, such as each Dispose in the code.
                if (CodeContext.Reached(member).Count() > 1) Assert.Subset(library.ToHashSet(), walk.ToHashSet());
                else Assert.Equal((member.ToDisplayString(), string.Join(' ', library)), (member.ToDisplayString(), string.Join(' ', walk)));
                members++;
                places += library.Length;
            }
        }
        Assert.True(members > 40 && places > 60, $"{members} üye, {places} yer");
    }
}
