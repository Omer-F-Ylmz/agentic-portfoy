using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace PrReview.TestGen;

public sealed record Mutant(string Path, int Line, string Description, string MutatedSource);

public static class Mutator
{
    private static readonly Dictionary<SyntaxKind, string> BinarySwaps = new()
    {
        [SyntaxKind.LessThanToken] = "<=",
        [SyntaxKind.LessThanEqualsToken] = "<",
        [SyntaxKind.GreaterThanToken] = ">=",
        [SyntaxKind.GreaterThanEqualsToken] = ">",
        [SyntaxKind.EqualsEqualsToken] = "!=",
        [SyntaxKind.ExclamationEqualsToken] = "==",
        [SyntaxKind.PlusToken] = "-",
        [SyntaxKind.MinusToken] = "+",
        [SyntaxKind.AsteriskToken] = "/",
        [SyntaxKind.SlashToken] = "*",
        [SyntaxKind.PercentToken] = "*",
        [SyntaxKind.AmpersandAmpersandToken] = "||",
        [SyntaxKind.BarBarToken] = "&&",
        [SyntaxKind.PlusEqualsToken] = "-=",
        [SyntaxKind.MinusEqualsToken] = "+=",
    };

    public static IReadOnlyList<Mutant> Generate(string path, string source, IEnumerable<int> lines, int max = 20)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(lines);
        if (max <= 0) return [];
        var wanted = lines.ToHashSet();
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Preview));
        var root = tree.GetRoot();
        var text = tree.GetText();
        var edits = new List<(TextSpan Span, string Replacement, string Description)>();

        int LineOf(int position) => text.Lines.GetLineFromPosition(position).LineNumber + 1;

        foreach (var node in root.DescendantNodes())
        {
            if (node.Ancestors().Any(a => a is AttributeSyntax)) continue;
            switch (node)
            {
                case BinaryExpressionSyntax b when BinarySwaps.TryGetValue(b.OperatorToken.Kind(), out var op) && wanted.Contains(LineOf(b.OperatorToken.SpanStart)):
                    edits.Add((b.OperatorToken.Span, op, $"'{b.OperatorToken.Text}' -> '{op}'"));
                    break;
                case AssignmentExpressionSyntax a when BinarySwaps.TryGetValue(a.OperatorToken.Kind(), out var aop) && wanted.Contains(LineOf(a.OperatorToken.SpanStart)):
                    edits.Add((a.OperatorToken.Span, aop, $"'{a.OperatorToken.Text}' -> '{aop}'"));
                    break;
                case PrefixUnaryExpressionSyntax u when u.Kind() is SyntaxKind.LogicalNotExpression or SyntaxKind.UnaryMinusExpression && wanted.Contains(LineOf(u.SpanStart)):
                    edits.Add((u.Span, u.Operand.ToString(), $"'{u.OperatorToken.Text}' removed"));
                    break;
                case LiteralExpressionSyntax l when wanted.Contains(LineOf(l.SpanStart)):
                    switch (l.Kind())
                    {
                        case SyntaxKind.TrueLiteralExpression:
                            edits.Add((l.Span, "false", "true -> false"));
                            break;
                        case SyntaxKind.FalseLiteralExpression:
                            edits.Add((l.Span, "true", "false -> true"));
                            break;
                        case SyntaxKind.NumericLiteralExpression when l.Token.Value is int n && n < int.MaxValue:
                            edits.Add((l.Span, (n + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), $"{n} -> {n + 1}"));
                            break;
                    }
                    break;
                case ReturnStatementSyntax r when r.Expression is not null && wanted.Contains(LineOf(r.SpanStart))
                                                  && r.Expression is not LiteralExpressionSyntax { RawKind: (int)SyntaxKind.DefaultLiteralExpression }:
                    edits.Add((r.Span, "return default!;", "return value -> default"));
                    break;
            }
        }

        var result = new List<Mutant>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (span, replacement, description) in edits.OrderBy(e => e.Span.Start).ThenBy(e => e.Description, StringComparer.Ordinal))
        {
            var mutated = string.Concat(source.AsSpan(0, span.Start), replacement, source.AsSpan(span.End));
            if (mutated == source || !seen.Add(mutated)) continue;
            result.Add(new Mutant(path, LineOf(span.Start), description, mutated));
            if (result.Count >= max) break;
        }
        return result;
    }
}
