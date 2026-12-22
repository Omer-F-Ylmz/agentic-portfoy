using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using PrReview.Core;

namespace PrReview.Analyzers;

/// <summary>
/// A few defects that need neither a build nor a model: a key in the code, an <c>async void</c> method, a catch block that
/// swallows everything and a thread that blocks on a task. The SDK's analyzers do not report them, and a repository that never switched analyzers on gets nothing
/// from the build at all.
/// </summary>
public static class PatternFindings
{
    private const string Tool = "analyzer";

    public static async Task<IReadOnlyList<Finding>> CollectAsync(DiffIndex index, CodeContext head, Func<string, IReadOnlyList<string>?> newFileLines, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(head);
        ArgumentNullException.ThrowIfNull(newFileLines);
        var result = new List<Finding>();
        foreach (var file in index.Files.Where(f => f.NewPath is not null && !f.IsBinary))
        {
            var path = DiffIndex.Normalize(file.NewPath!);
            var added = index.AddedLines(path).ToHashSet();
            if (added.Count == 0 || newFileLines(path) is not { } lines) continue;
            result.AddRange(Keys(path, added, lines));
            if (head.GetDocument(path) is { } doc && await doc.GetSyntaxRootAsync(ct).ConfigureAwait(false) is { } root)
            {
                result.AddRange(Code(path, added, lines, root));
                if (!CodeContext.IsTestPath(path) && await doc.GetSemanticModelAsync(ct).ConfigureAwait(false) is { } model)
                    result.AddRange(Blocking(path, added, lines, root, model));
            }
        }
        return result;
    }

    private static IEnumerable<Finding> Keys(string path, HashSet<int> added, IReadOnlyList<string> lines)
    {
        foreach (var line in added.Order().Where(n => n <= lines.Count && Secrets.Contains(lines[n - 1])))
            yield return new Finding(path, line, CodeContext.IsTestPath(path) ? Severity.Medium : Severity.Critical, "security",
                "Koda bir erişim anahtarı ya da özel anahtar yazılmış. Depoyu gören herkes kullanabilir ve silinse de geçmişte kalır.", lines[line - 1].Trim(),
                "Anahtarı iptal edip yenileyin; yenisini ortam değişkeninden ya da bir gizli kasadan okuyun.", 0.95, Tool);
    }

    private static IEnumerable<Finding> Code(string path, HashSet<int> added, IReadOnlyList<string> lines, SyntaxNode root)
    {
        foreach (var node in root.DescendantNodes())
        {
            var (token, category, severity, message, suggestion) = node switch
            {
                MethodDeclarationSyntax m when m.Modifiers.Any(SyntaxKind.AsyncKeyword) && IsVoid(m.ReturnType) && !m.Modifiers.Any(SyntaxKind.OverrideKeyword) && !IsHandler(m.ParameterList) => AsyncVoid(m.Identifier),
                LocalFunctionStatementSyntax l when l.Modifiers.Any(SyntaxKind.AsyncKeyword) && IsVoid(l.ReturnType) && !IsHandler(l.ParameterList) => AsyncVoid(l.Identifier),
                CatchClauseSyntax c when c.Filter is null && CatchesAll(c) && c.Block.Statements.Count == 0 && !HasComment(c.Block) =>
                    (c.CatchKeyword, "error-handling", Severity.Medium, "Bu catch bloğu her hatayı sessizce yutuyor; çağıran işlemin başarısız olduğunu bilmiyor.", "Yalnız beklenen hatayı yakalayın ya da en azından kaydedin."),
                _ => default,
            };
            if (category is null) continue;
            var line = token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            if (added.Contains(line) && line <= lines.Count) yield return new Finding(path, line, severity, category, message, lines[line - 1].Trim(), suggestion, 0.95, Tool);
        }
    }

    /// <summary>
    /// <c>.Result</c>, <c>.Wait()</c> and <c>.GetAwaiter().GetResult()</c> on a real task. CA1849 sees them only inside async methods.
    /// Not reported: a task that the same method awaits or asks whether it is finished, <c>Main</c>, and <c>Dispose</c>, which cannot be async.
    /// </summary>
    private static IEnumerable<Finding> Blocking(string path, HashSet<int> added, IReadOnlyList<string> lines, SyntaxNode root, SemanticModel model)
    {
        foreach (var access in root.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
        {
            var called = access.Parent is InvocationExpressionSyntax;
            var task = (access.Name.Identifier.ValueText, called) switch
            {
                ("Result", false) or ("Wait", true) => access.Expression,
                ("GetResult", true) when access.Expression is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetAwaiter" } awaiter } => awaiter.Expression,
                _ => null,
            };
            if (task is null) continue;
            var line = access.Name.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            if (!added.Contains(line) || line > lines.Count || !IsTask(model.GetTypeInfo(task).Type)) continue;
            var owner = access.Ancestors().FirstOrDefault(a => a is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax or PropertyDeclarationSyntax or GlobalStatementSyntax);
            if (owner is null or GlobalStatementSyntax or MethodDeclarationSyntax { Identifier.ValueText: "Main" or "Dispose" }) continue;
            if (Finished(owner, task)) continue;
            yield return new Finding(path, line, Severity.Medium, "async", "Görevin bitmesi iş parçacığı bloke edilerek bekleniyor; yük altında iş parçacığı havuzu tükenir, eşitleme bağlamı olan yerde kilitlenir.",
                lines[line - 1].Trim(), "Metodu async yapıp görevi await ile bekleyin.", 0.9, Tool);
        }
    }

    private static bool IsTask(ITypeSymbol? type) => type?.OriginalDefinition is { ContainingNamespace: var ns, Name: "Task" or "ValueTask" } && ns?.ToDisplayString() == "System.Threading.Tasks";

    private static bool Finished(SyntaxNode owner, ExpressionSyntax task)
    {
        var name = task.ToString();
        return owner.DescendantNodes().Any(n => n switch
        {
            AwaitExpressionSyntax a => a.Expression.DescendantNodesAndSelf().OfType<ExpressionSyntax>().Any(e => e.ToString() == name),
            MemberAccessExpressionSyntax { Name.Identifier.ValueText: "IsCompleted" or "IsCompletedSuccessfully" or "Status" } m => m.Expression.ToString() == name,
            _ => false,
        });
    }

    private static (SyntaxToken, string?, Severity, string, string) AsyncVoid(SyntaxToken name) =>
        (name, "async", Severity.Medium, "async void metodu beklenemez; içinde çıkan hata yakalanamaz ve süreci düşürür.", "Task döndürün. async void yalnız olay işleyicilerde kullanılır.");

    private static bool IsVoid(TypeSyntax type) => type is PredefinedTypeSyntax p && p.Keyword.IsKind(SyntaxKind.VoidKeyword);

    private static bool IsHandler(ParameterListSyntax list) => list.Parameters.Count == 2 && list.Parameters[1].Type?.ToString().TrimEnd('?').EndsWith("EventArgs", StringComparison.Ordinal) == true;

    private static bool CatchesAll(CatchClauseSyntax c) => c.Declaration is null || c.Declaration.Type.ToString() is "Exception" or "System.Exception" or "global::System.Exception";

    private static bool HasComment(BlockSyntax block) => block.DescendantTrivia().Any(t => t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia));
}
