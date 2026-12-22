using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Text;

namespace PrReview.Core;

public sealed record ChangedSymbol(
    string Path,
    string Kind,
    string Name,
    string DisplayName,
    int StartLine,
    int EndLine,
    IReadOnlyList<int> ChangedLines,
    bool IsPublicApi)
{
    internal ISymbol? Symbol { get; init; }
}

public sealed record CodeReference(string Path, int Line, string LineText, string? EnclosingMember, bool InTestCode);

public sealed record SourceLoadOptions(int MaxFiles = 5_000, long MaxFileBytes = 2_000_000)
{
    public static SourceLoadOptions Default { get; } = new();
}

public sealed partial class CodeContext : IDisposable
{
    private static readonly string[] SkippedDirectories = ["bin", "obj", ".git", "node_modules", ".vs", "packages"];
    private const string ImplicitUsings =
        "global using System;\nglobal using System.Collections.Generic;\nglobal using System.IO;\nglobal using System.Linq;\n" +
        "global using System.Net.Http;\nglobal using System.Threading;\nglobal using System.Threading.Tasks;\n";

    private readonly AdhocWorkspace _workspace;
    private readonly Dictionary<string, DocumentId> _docs = new(StringComparer.Ordinal);

    private CodeContext(AdhocWorkspace workspace, Project project, Dictionary<string, DocumentId> docs, int skipped)
    {
        _workspace = workspace;
        Project = project;
        _docs = docs;
        SkippedFiles = skipped;
    }

    public Project Project { get; private set; }
    public int SkippedFiles { get; }
    public IReadOnlyCollection<string> Paths => _docs.Keys;

    public static CodeContext FromSources(IEnumerable<(string Path, string Text)> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var workspace = new AdhocWorkspace();
        var parse = new CSharpParseOptions(LanguageVersion.Preview);
        var info = ProjectInfo.Create(
            ProjectId.CreateNewId(), VersionStamp.Create(), "review", "review", LanguageNames.CSharp,
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable),
            parseOptions: parse,
            metadataReferences: PlatformReferences());
        var project = workspace.AddProject(info);
        var docs = new Dictionary<string, DocumentId>(StringComparer.Ordinal);
        foreach (var (path, text) in files)
        {
            var p = DiffIndex.Normalize(path);
            if (docs.ContainsKey(p)) continue;
            var doc = workspace.AddDocument(DocumentInfo.Create(
                DocumentId.CreateNewId(project.Id), System.IO.Path.GetFileName(p),
                loader: TextLoader.From(TextAndVersion.Create(SourceText.From(text), VersionStamp.Create(), p)),
                filePath: p));
            docs[p] = doc.Id;
        }
        workspace.AddDocument(project.Id, "__ImplicitUsings.g.cs", SourceText.From(ImplicitUsings));
        return new CodeContext(workspace, workspace.CurrentSolution.GetProject(project.Id)!, docs, 0);
    }

    public static CodeContext FromDirectory(string root, SourceLoadOptions? options = null,
        IReadOnlyDictionary<string, string>? overrides = null, IEnumerable<string>? removed = null, string? prefix = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        options ??= SourceLoadOptions.Default;
        var full = System.IO.Path.GetFullPath(root);
        var scan = prefix is null ? full : System.IO.Path.GetFullPath(System.IO.Path.Combine(full, prefix));
        var files = new List<(string, string)>();
        var skipped = 0;
        var gone = new HashSet<string>(removed ?? [], StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (Directory.Exists(scan))
        {
            foreach (var file in EnumerateSources(scan))
            {
                var fi = new FileInfo(file);
                if (fi.Length > options.MaxFileBytes || files.Count >= options.MaxFiles) { skipped++; continue; }
                var rel = System.IO.Path.GetRelativePath(full, file).Replace('\\', '/');
                if (gone.Contains(rel)) continue;
                seen.Add(rel);
                files.Add((rel, overrides is not null && overrides.TryGetValue(rel, out var o) ? o : File.ReadAllText(file)));
            }
        }
        if (overrides is not null)
            foreach (var (rel, text) in overrides)
                if (!seen.Contains(rel) && rel.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !gone.Contains(rel)
                    && (prefix is null || rel.StartsWith(prefix.TrimEnd('/') + "/", StringComparison.Ordinal)))
                    files.Add((rel, text));
        var ctx = FromSources(files);
        return skipped == 0 ? ctx : new CodeContext(ctx._workspace, ctx.Project, ctx._docs, skipped);
    }

    private static IEnumerable<string> EnumerateSources(string dir)
    {
        var stack = new Stack<string>();
        stack.Push(dir);
        while (stack.Count > 0)
        {
            var d = stack.Pop();
            foreach (var f in Directory.EnumerateFiles(d, "*.cs").Order(StringComparer.Ordinal)) yield return f;
            foreach (var sub in Directory.EnumerateDirectories(d))
            {
                var name = System.IO.Path.GetFileName(sub);
                var attrs = File.GetAttributes(sub);
                if (SkippedDirectories.Contains(name, StringComparer.OrdinalIgnoreCase) || attrs.HasFlag(FileAttributes.ReparsePoint))
                    continue;
                stack.Push(sub);
            }
        }
    }

    private static IEnumerable<MetadataReference> PlatformReferences()
    {
        var tpa = (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? "")
            .Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        return tpa
            .Where(p => System.IO.Path.GetFileName(p) is var n && (n.StartsWith("System.", StringComparison.Ordinal)
                || n is "System.dll" or "netstandard.dll" or "mscorlib.dll" or "Microsoft.Win32.Primitives.dll"))
            .Select(p => MetadataReference.CreateFromFile(p));
    }

    public Document? GetDocument(string path) =>
        _docs.TryGetValue(DiffIndex.Normalize(path), out var id) ? Project.Solution.GetDocument(id) : null;

    public async Task<IReadOnlyList<ChangedSymbol>> ChangedSymbolsAsync(string path, IEnumerable<int> lines, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var doc = GetDocument(path);
        if (doc is null) return [];
        var root = await doc.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        var model = await doc.GetSemanticModelAsync(ct).ConfigureAwait(false);
        var text = await doc.GetTextAsync(ct).ConfigureAwait(false);
        if (root is null || model is null) return [];

        var groups = new Dictionary<SyntaxNode, List<int>>();
        foreach (var line in lines.Distinct().Order())
        {
            if (line < 1 || line > text.Lines.Count) continue;
            var span = text.Lines[line - 1].Span;
            var node = FindDeclaration(root, span);
            if (node is null) continue;
            if (!groups.TryGetValue(node, out var list)) groups[node] = list = [];
            list.Add(line);
        }

        var result = new List<ChangedSymbol>();
        foreach (var (node, changed) in groups.OrderBy(g => g.Key.SpanStart))
        {
            var symbol = DeclaredSymbol(model, node, ct);
            if (symbol is null) continue;
            var lineSpan = node.GetLocation().GetLineSpan();
            result.Add(new ChangedSymbol(
                DiffIndex.Normalize(path),
                KindOf(node),
                symbol.Name,
                symbol.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
                lineSpan.StartLinePosition.Line + 1,
                lineSpan.EndLinePosition.Line + 1,
                changed,
                IsPublicApi(symbol)) { Symbol = symbol });
        }
        return result;
    }

    private static SyntaxNode? FindDeclaration(SyntaxNode root, TextSpan lineSpan)
    {
        var tokens = root.DescendantTokens(lineSpan).Where(t => t.Span.IntersectsWith(lineSpan) || lineSpan.Contains(t.Span)).ToList();
        if (tokens.Count == 0)
        {
            var pos = lineSpan.Start;
            return root.DescendantNodes(n => n.FullSpan.Contains(pos))
                .LastOrDefault(n => n.Span.Contains(pos) && IsDeclaration(n));
        }
        foreach (var token in tokens)
        {
            var decl = Enclosing(token.Parent, token.SpanStart);
            if (decl is not null) return decl;
        }
        return null;
    }

    private static bool IsDeclaration(SyntaxNode n) => n is BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax
        or EnumMemberDeclarationSyntax or BaseFieldDeclarationSyntax or BaseTypeDeclarationSyntax or DelegateDeclarationSyntax;

    private static SyntaxNode? Enclosing(SyntaxNode? node, int position)
    {
        for (var n = node; n is not null; n = n.Parent)
        {
            switch (n)
            {
                case LocalFunctionStatementSyntax:
                    continue;
                case BaseMethodDeclarationSyntax or BasePropertyDeclarationSyntax or EnumMemberDeclarationSyntax:
                    return n;
                case BaseFieldDeclarationSyntax:
                    return n;
                case BaseTypeDeclarationSyntax or DelegateDeclarationSyntax:
                    return n.Span.Contains(position) ? n : null;
            }
        }
        return null;
    }

    private static ISymbol? DeclaredSymbol(SemanticModel model, SyntaxNode node, CancellationToken ct) => node switch
    {
        BaseFieldDeclarationSyntax f => f.Declaration.Variables.Count > 0 ? model.GetDeclaredSymbol(f.Declaration.Variables[0], ct) : null,
        _ => model.GetDeclaredSymbol(node, ct),
    };

    private static string KindOf(SyntaxNode node) => node switch
    {
        ConstructorDeclarationSyntax => "constructor",
        MethodDeclarationSyntax => "method",
        OperatorDeclarationSyntax or ConversionOperatorDeclarationSyntax => "operator",
        DestructorDeclarationSyntax => "finalizer",
        PropertyDeclarationSyntax => "property",
        IndexerDeclarationSyntax => "indexer",
        EventDeclarationSyntax or EventFieldDeclarationSyntax => "event",
        FieldDeclarationSyntax => "field",
        EnumMemberDeclarationSyntax => "enum-member",
        DelegateDeclarationSyntax => "delegate",
        RecordDeclarationSyntax => "record",
        InterfaceDeclarationSyntax => "interface",
        StructDeclarationSyntax => "struct",
        EnumDeclarationSyntax => "enum",
        _ => "type",
    };

    private static bool IsPublicApi(ISymbol symbol)
    {
        for (var s = symbol; s is not null && s is not INamespaceSymbol; s = s.ContainingSymbol)
            if (s.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal))
                return false;
        return true;
    }

    public async Task<IReadOnlyList<CodeReference>> ReferencesAsync(ChangedSymbol changed, int max = 50, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(changed);
        if (changed.Symbol is null) return [];
        var found = await SymbolFinder.FindReferencesAsync(changed.Symbol, Project.Solution, ct).ConfigureAwait(false);
        var result = new List<CodeReference>();
        foreach (var location in found.SelectMany(r => r.Locations)
                     .OrderBy(l => l.Document.FilePath, StringComparer.Ordinal).ThenBy(l => l.Location.SourceSpan.Start))
        {
            if (result.Count >= max) break;
            var doc = location.Document;
            if (doc.FilePath is null || !_docs.ContainsKey(doc.FilePath)) continue;
            var text = await doc.GetTextAsync(ct).ConfigureAwait(false);
            var model = await doc.GetSemanticModelAsync(ct).ConfigureAwait(false);
            var line = text.Lines.GetLineFromPosition(location.Location.SourceSpan.Start);
            var enclosing = model?.GetEnclosingSymbol(location.Location.SourceSpan.Start, ct);
            result.Add(new CodeReference(
                doc.FilePath,
                line.LineNumber + 1,
                line.ToString().Trim(),
                enclosing?.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
                IsTestPath(doc.FilePath)));
        }
        return result;
    }

    public static bool IsTestPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return DiffIndex.Normalize(path).Split('/').Any(seg => TestWord().IsMatch(seg));
    }

    /// <summary>"Test" and "Spec" as words: Shop.Tests, MoneyTests.cs, tests; but not Latest, Contest, Inspector or Spectre.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"(?:(?:^|[._\- ])[Tt]|(?<=[a-z0-9])T)ests?(?:$|[._\- ]|(?=[A-Z0-9]))|(?:(?:^|[._\- ])[Ss]|(?<=[a-z0-9])S)pecs?(?:$|[._\- ]|(?=[A-Z0-9]))|^(?:unit|integration)tests?$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex TestWord();

    public async Task<string?> SnippetAsync(string path, int startLine, int endLine, CancellationToken ct = default)
    {
        var doc = GetDocument(path);
        if (doc is null) return null;
        var text = await doc.GetTextAsync(ct).ConfigureAwait(false);
        startLine = Math.Max(1, startLine);
        endLine = Math.Min(text.Lines.Count, endLine);
        if (startLine > endLine) return "";
        var span = TextSpan.FromBounds(text.Lines[startLine - 1].Start, text.Lines[endLine - 1].End);
        return text.ToString(span);
    }

    public async Task<string[]?> LinesAsync(string path, CancellationToken ct = default)
    {
        var doc = GetDocument(path);
        if (doc is null) return null;
        var text = await doc.GetTextAsync(ct).ConfigureAwait(false);
        return [.. text.Lines.Select(l => l.ToString())];
    }

    public void Dispose() => _workspace.Dispose();
}
