using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Deterministically collects Roslyn syntax mutation candidates across verified <c>*.g.cs</c>
/// methods (relational boundaries, logical connectives, arithmetic operators, boolean literals,
/// and logical negation) while skipping non-compilable string arithmetic mutations.
/// </summary>
internal static class MutationSiteCollector
{
    public const int MaxMutantsPerMethod = 64;

    public static List<MutantCandidate> CollectForMethod(
        int syntaxTreeIndex,
        string specFileName,
        string typeFullName,
        MethodDeclarationSyntax methodSyntax,
        SemanticModel semanticModel)
    {
        var collector = new CollectorWalker(
            syntaxTreeIndex,
            specFileName,
            typeFullName,
            methodSyntax.Identifier.ValueText,
            methodSyntax.SyntaxTree.FilePath,
            semanticModel);

        if (methodSyntax.Body is not null)
        {
            collector.Visit(methodSyntax.Body);
        }
        else if (methodSyntax.ExpressionBody is not null)
        {
            collector.Visit(methodSyntax.ExpressionBody);
        }

        return collector.Candidates;
    }

    public static bool TryApplyMutation(
        CSharpCompilation compilation,
        SyntaxTree originalTree,
        MutantCandidate candidate,
        out CSharpCompilation? mutated)
    {
        mutated = null;
        SyntaxNode root = originalTree.GetRoot();
        SyntaxNode? targetNode = root.DescendantNodes()
            .FirstOrDefault(n => n.Span == candidate.OriginalSpan && n.IsKind(candidate.OriginalKind));
        if (targetNode is null)
        {
            return false;
        }

        SyntaxNode newRoot = root.ReplaceNode(targetNode, candidate.ReplacementNode);
        SyntaxTree replacedTree = originalTree.WithRootAndOptions(newRoot, originalTree.Options);
        CSharpCompilation candidateCompilation = compilation.ReplaceSyntaxTree(originalTree, replacedTree);
        if (replacedTree.GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error)
            || candidateCompilation.GetSemanticModel(replacedTree).GetDiagnostics().Any(static d => d.Severity == DiagnosticSeverity.Error))
        {
            return false;
        }

        mutated = candidateCompilation;
        return true;
    }

    private sealed class CollectorWalker(
        int syntaxTreeIndex,
        string specFileName,
        string typeFullName,
        string methodName,
        string filePath,
        SemanticModel semanticModel) : CSharpSyntaxWalker
    {
        public List<MutantCandidate> Candidates { get; } = [];

        public override void Visit(SyntaxNode? node)
        {
            if (node is null || Candidates.Count >= MaxMutantsPerMethod)
            {
                return;
            }

            if (node is AttributeListSyntax
                or LocalDeclarationStatementSyntax { IsConst: true }
                or CaseSwitchLabelSyntax
                or ConstantPatternSyntax)
            {
                return;
            }

            base.Visit(node);
        }

        public override void VisitBinaryExpression(BinaryExpressionSyntax node)
        {
            TryAddBinaryMutation(node);
            base.VisitBinaryExpression(node);
        }

        public override void VisitLiteralExpression(LiteralExpressionSyntax node)
        {
            if (node.IsKind(SyntaxKind.TrueLiteralExpression))
            {
                AddCandidate(
                    node,
                    "bool-literal",
                    SyntaxFactory.LiteralExpression(SyntaxKind.FalseLiteralExpression).WithTriviaFrom(node));
            }
            else if (node.IsKind(SyntaxKind.FalseLiteralExpression))
            {
                AddCandidate(
                    node,
                    "bool-literal",
                    SyntaxFactory.LiteralExpression(SyntaxKind.TrueLiteralExpression).WithTriviaFrom(node));
            }

            base.VisitLiteralExpression(node);
        }

        public override void VisitPrefixUnaryExpression(PrefixUnaryExpressionSyntax node)
        {
            if (node.IsKind(SyntaxKind.LogicalNotExpression))
            {
                ExpressionSyntax replacement = SyntaxFactory.ParenthesizedExpression(node.Operand).WithTriviaFrom(node);
                AddCandidate(node, "logical-not", replacement);
            }

            base.VisitPrefixUnaryExpression(node);
        }

        private void TryAddBinaryMutation(BinaryExpressionSyntax node)
        {
            (SyntaxKind MutatedKind, SyntaxKind TokenKind, string Label)? mutation = node.Kind() switch
            {
                SyntaxKind.LessThanExpression => (SyntaxKind.LessThanOrEqualExpression, SyntaxKind.LessThanEqualsToken, "relational"),
                SyntaxKind.LessThanOrEqualExpression => (SyntaxKind.LessThanExpression, SyntaxKind.LessThanToken, "relational"),
                SyntaxKind.GreaterThanExpression => (SyntaxKind.GreaterThanOrEqualExpression, SyntaxKind.GreaterThanEqualsToken, "relational"),
                SyntaxKind.GreaterThanOrEqualExpression => (SyntaxKind.GreaterThanExpression, SyntaxKind.GreaterThanToken, "relational"),
                SyntaxKind.EqualsExpression => (SyntaxKind.NotEqualsExpression, SyntaxKind.ExclamationEqualsToken, "equality"),
                SyntaxKind.NotEqualsExpression => (SyntaxKind.EqualsExpression, SyntaxKind.EqualsEqualsToken, "equality"),
                SyntaxKind.LogicalAndExpression => (SyntaxKind.LogicalOrExpression, SyntaxKind.BarBarToken, "logical"),
                SyntaxKind.LogicalOrExpression => (SyntaxKind.LogicalAndExpression, SyntaxKind.AmpersandAmpersandToken, "logical"),
                SyntaxKind.AddExpression => IsStringExpression(node) ? null : (SyntaxKind.SubtractExpression, SyntaxKind.MinusToken, "arithmetic"),
                SyntaxKind.SubtractExpression => (SyntaxKind.AddExpression, SyntaxKind.PlusToken, "arithmetic"),
                SyntaxKind.MultiplyExpression => (SyntaxKind.DivideExpression, SyntaxKind.SlashToken, "arithmetic"),
                SyntaxKind.DivideExpression => (SyntaxKind.MultiplyExpression, SyntaxKind.AsteriskToken, "arithmetic"),
                _ => null,
            };

            if (mutation is null)
            {
                return;
            }

            SyntaxToken newOperator = SyntaxFactory.Token(mutation.Value.TokenKind).WithTriviaFrom(node.OperatorToken);
            BinaryExpressionSyntax replacement = SyntaxFactory.BinaryExpression(
                mutation.Value.MutatedKind,
                node.Left,
                newOperator,
                node.Right);
            AddCandidate(node, mutation.Value.Label, replacement);
        }

        private bool IsStringExpression(BinaryExpressionSyntax node)
        {
            ITypeSymbol? type = semanticModel.GetTypeInfo(node).Type;
            return type?.SpecialType == SpecialType.System_String;
        }

        private void AddCandidate(SyntaxNode original, string operatorKind, SyntaxNode replacement)
        {
            if (Candidates.Count >= MaxMutantsPerMethod)
            {
                return;
            }

            int line = original.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
            Candidates.Add(new MutantCandidate(
                specFileName,
                typeFullName,
                methodName,
                filePath,
                line,
                operatorKind,
                CompactCode(original.ToString()),
                CompactCode(replacement.ToString()),
                syntaxTreeIndex,
                original.Span,
                original.Kind(),
                replacement));
        }

        private static string CompactCode(string raw)
        {
            string normalized = raw.Replace('\r', ' ').Replace('\n', ' ').Trim();
            return normalized.Length <= 80 ? normalized : string.Concat(normalized.AsSpan(0, 77), "...");
        }
    }
}
