using System.Globalization;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Floorplan.Tool.Verification;

/// <summary>
/// Metadata identifying a verified target method eligible for branch instrumentation.
/// </summary>
internal sealed record InstrumentedMethodTarget(
    string SpecFileName,
    string TypeFullName,
    string MethodName,
    TextSpan Span);

/// <summary>
/// Roslyn <see cref="CSharpSyntaxRewriter"/> that inserts deterministic <c>__FloorplanBranchTracker</c>
/// probes into verified <c>*.g.cs</c> methods without altering runtime semantics or C# type inference.
/// </summary>
internal sealed class BranchInstrumentationRewriter(
    IReadOnlyDictionary<TextSpan, InstrumentedMethodTarget> targetsBySpan,
    string filePath,
    List<BranchPoint> branchPoints) : CSharpSyntaxRewriter
{
    public const string TrackerTypeName = BranchProbeSyntax.TrackerTypeName;

    private InstrumentedMethodTarget? _activeTarget;

    public static string BuildTrackerSource(int branchCount) => BranchProbeSyntax.BuildTrackerSource(branchCount);

    public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node)
    {
        if (!targetsBySpan.TryGetValue(node.Span, out InstrumentedMethodTarget? target))
        {
            return node;
        }

        InstrumentedMethodTarget? previous = _activeTarget;
        _activeTarget = target;
        try
        {
            return base.VisitMethodDeclaration(node);
        }
        finally
        {
            _activeTarget = previous;
        }
    }

    public override SyntaxNode? VisitIfStatement(IfStatementSyntax node)
    {
        if (_activeTarget is null)
        {
            return node;
        }

        int line = GetLineNumber(node);
        string snippet = TruncateSnippet(node.Condition.ToString());
        int trueId = RegisterBranch(line, "if-true", snippet);
        int falseId = RegisterBranch(line, "if-false", snippet);

        ExpressionSyntax visitedCondition = (ExpressionSyntax)Visit(node.Condition);
        StatementSyntax visitedThen = (StatementSyntax)Visit(node.Statement);
        BlockSyntax instrumentedThen = BranchProbeSyntax.PrependHit(visitedThen, trueId);

        ElseClauseSyntax instrumentedElse;
        if (node.Else is not null)
        {
            StatementSyntax visitedElseStmt = (StatementSyntax)Visit(node.Else.Statement);
            instrumentedElse = node.Else.WithStatement(BranchProbeSyntax.PrependHit(visitedElseStmt, falseId));
        }
        else
        {
            instrumentedElse = SyntaxFactory.ElseClause(
                SyntaxFactory.Block(BranchProbeSyntax.CreateHitStatement(falseId)));
        }

        return node
            .WithCondition(visitedCondition)
            .WithStatement(instrumentedThen)
            .WithElse(instrumentedElse);
    }

    public override SyntaxNode? VisitConditionalExpression(ConditionalExpressionSyntax node)
    {
        if (_activeTarget is null)
        {
            return node;
        }

        ExpressionSyntax visitedCond = (ExpressionSyntax)Visit(node.Condition);
        ExpressionSyntax visitedTrue = (ExpressionSyntax)Visit(node.WhenTrue);
        ExpressionSyntax visitedFalse = (ExpressionSyntax)Visit(node.WhenFalse);

        // Preserve C# flow-scoped definite assignment when the condition binds pattern or out variables.
        if (BranchProbeSyntax.ContainsFlowScopedBinding(node.Condition))
        {
            return node
                .WithCondition(visitedCond)
                .WithWhenTrue(visitedTrue)
                .WithWhenFalse(visitedFalse);
        }

        int line = GetLineNumber(node);
        string snippet = TruncateSnippet(node.Condition.ToString());
        int trueId = RegisterBranch(line, "ternary-true", snippet);
        int falseId = RegisterBranch(line, "ternary-false", snippet);

        ExpressionSyntax wrappedCond = BranchProbeSyntax.CreateCondInvocation(trueId, falseId, visitedCond);

        return node
            .WithCondition(wrappedCond)
            .WithWhenTrue(visitedTrue)
            .WithWhenFalse(visitedFalse);
    }

    public override SyntaxNode? VisitSwitchExpressionArm(SwitchExpressionArmSyntax node)
    {
        if (_activeTarget is null)
        {
            return node;
        }

        int line = GetLineNumber(node);
        string snippet = TruncateSnippet(node.Pattern.ToString());
        int armId = RegisterBranch(line, "switch-arm", snippet);

        ExpressionSyntax visitedExpr = (ExpressionSyntax)Visit(node.Expression);
        ExpressionSyntax touchCall = BranchProbeSyntax.CreateTouchInvocation(armId);

        WhenClauseSyntax whenClause = node.WhenClause is not null
            ? BranchProbeSyntax.AppendTouchGuard(node.WhenClause, (ExpressionSyntax)Visit(node.WhenClause.Condition), touchCall)
            : BranchProbeSyntax.CreateTouchWhenClause(touchCall);

        return node
            .WithWhenClause(whenClause)
            .WithExpression(visitedExpr);
    }

    public override SyntaxNode? VisitSwitchStatement(SwitchStatementSyntax node)
    {
        if (_activeTarget is null)
        {
            return node;
        }

        bool hasDefault = node.Sections.Any(static s => s.Labels.Any(static l => l is DefaultSwitchLabelSyntax));
        if (base.VisitSwitchStatement(node) is not SwitchStatementSyntax visited)
        {
            return node;
        }

        if (hasDefault)
        {
            return visited;
        }

        int line = GetLineNumber(node);
        int fallthroughId = RegisterBranch(line, "switch-default", TruncateSnippet(node.Expression.ToString()));
        return visited.WithSections(visited.Sections.Add(BranchProbeSyntax.CreateImplicitDefaultSection(fallthroughId)));
    }

    public override SyntaxNode? VisitSwitchSection(SwitchSectionSyntax node)
    {
        if (_activeTarget is null)
        {
            return node;
        }

        int line = GetLineNumber(node);
        string snippet = TruncateSnippet(string.Join(", ", node.Labels.Select(static l => l.ToString().Trim())));
        int sectionId = RegisterBranch(line, "switch-case", snippet);

        if (base.VisitSwitchSection(node) is not SwitchSectionSyntax visited)
        {
            return node;
        }

        SyntaxList<StatementSyntax> statements = visited.Statements.Insert(0, BranchProbeSyntax.CreateHitStatement(sectionId));
        return visited.WithStatements(statements);
    }

    private int RegisterBranch(int lineNumber, string kind, string snippet)
    {
        if (_activeTarget is not InstrumentedMethodTarget target)
        {
            throw new InvalidOperationException("Cannot register branch outside an active instrumented method target.");
        }

        int id = branchPoints.Count;
        branchPoints.Add(new BranchPoint(
            id,
            target.SpecFileName,
            target.TypeFullName,
            target.MethodName,
            filePath,
            lineNumber,
            kind,
            snippet));
        return id;
    }

    private static int GetLineNumber(SyntaxNode node)
    {
        return node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
    }

    private static string TruncateSnippet(string raw)
    {
        string normalized = raw.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return normalized.Length <= 60 ? normalized : string.Concat(normalized.AsSpan(0, 57), "...");
    }
}

/// <summary>
/// Constructs Roslyn syntax nodes for <c>__FloorplanBranchTracker</c> instrumentation probes.
/// </summary>
internal static class BranchProbeSyntax
{
    public const string TrackerTypeName = "__FloorplanBranchTracker";

    public static string BuildTrackerSource(int branchCount)
    {
        return $$"""
            // <auto-generated/>
            #nullable enable
            internal static class {{TrackerTypeName}}
            {
                public static readonly bool[] Hits = new bool[{{Math.Max(1, branchCount).ToString(CultureInfo.InvariantCulture)}}];

                public static void Hit(int id)
                {
                    Hits[id] = true;
                }

                public static bool Cond(int trueId, int falseId, bool condition)
                {
                    Hits[condition ? trueId : falseId] = true;
                    return condition;
                }

                public static bool Touch(int id)
                {
                    Hits[id] = true;
                    return true;
                }
            }
            """;
    }

    public static bool ContainsFlowScopedBinding(ExpressionSyntax condition)
    {
        return condition.DescendantNodesAndSelf().Any(static n =>
            n is PatternSyntax or DeclarationExpressionSyntax);
    }

    public static ExpressionSyntax CreateCondInvocation(int trueId, int falseId, ExpressionSyntax visitedCond)
    {
        return CreateTrackerInvocation(
            "Cond",
            SyntaxFactory.Argument(CreateIntLiteral(trueId)),
            SyntaxFactory.Argument(CreateIntLiteral(falseId)),
            SyntaxFactory.Argument(visitedCond.WithoutTrivia()))
            .WithTriviaFrom(visitedCond);
    }

    public static ExpressionSyntax CreateTouchInvocation(int armId)
    {
        return CreateTrackerInvocation("Touch", SyntaxFactory.Argument(CreateIntLiteral(armId)));
    }

    public static WhenClauseSyntax AppendTouchGuard(WhenClauseSyntax existing, ExpressionSyntax visitedGuard, ExpressionSyntax touchCall)
    {
        ExpressionSyntax combined = SyntaxFactory.BinaryExpression(
            SyntaxKind.LogicalAndExpression,
            SyntaxFactory.ParenthesizedExpression(visitedGuard.WithoutTrivia()),
            SyntaxFactory.Token(SyntaxKind.AmpersandAmpersandToken).WithLeadingTrivia(SyntaxFactory.Space).WithTrailingTrivia(SyntaxFactory.Space),
            touchCall);
        return existing.WithCondition(combined.WithTrailingTrivia(SyntaxFactory.Space));
    }

    public static WhenClauseSyntax CreateTouchWhenClause(ExpressionSyntax touchCall)
    {
        SyntaxToken whenToken = SyntaxFactory.Token(SyntaxKind.WhenKeyword)
            .WithLeadingTrivia(SyntaxFactory.Space)
            .WithTrailingTrivia(SyntaxFactory.Space);
        return SyntaxFactory.WhenClause(whenToken, touchCall.WithTrailingTrivia(SyntaxFactory.Space));
    }

    public static SwitchSectionSyntax CreateImplicitDefaultSection(int fallthroughId)
    {
        return SyntaxFactory.SwitchSection(
            SyntaxFactory.SingletonList<SwitchLabelSyntax>(SyntaxFactory.DefaultSwitchLabel()),
            SyntaxFactory.List<StatementSyntax>([CreateHitStatement(fallthroughId), SyntaxFactory.BreakStatement()]));
    }

    public static BlockSyntax PrependHit(StatementSyntax statement, int id)
    {
        ExpressionStatementSyntax hit = CreateHitStatement(id);
        if (statement is BlockSyntax block)
        {
            return block.WithStatements(block.Statements.Insert(0, hit));
        }

        return SyntaxFactory.Block(hit, statement);
    }

    public static ExpressionStatementSyntax CreateHitStatement(int id)
    {
        return SyntaxFactory.ExpressionStatement(CreateTrackerInvocation("Hit", SyntaxFactory.Argument(CreateIntLiteral(id))));
    }

    private static InvocationExpressionSyntax CreateTrackerInvocation(string methodName, params ArgumentSyntax[] args)
    {
        MemberAccessExpressionSyntax target = SyntaxFactory.MemberAccessExpression(
            SyntaxKind.SimpleMemberAccessExpression,
            SyntaxFactory.AliasQualifiedName(
                SyntaxFactory.IdentifierName(SyntaxFactory.Token(SyntaxKind.GlobalKeyword)),
                SyntaxFactory.IdentifierName(TrackerTypeName)),
            SyntaxFactory.IdentifierName(methodName));
        return SyntaxFactory.InvocationExpression(
            target,
            SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(args)));
    }

    private static LiteralExpressionSyntax CreateIntLiteral(int value)
    {
        return SyntaxFactory.LiteralExpression(SyntaxKind.NumericLiteralExpression, SyntaxFactory.Literal(value));
    }
}
