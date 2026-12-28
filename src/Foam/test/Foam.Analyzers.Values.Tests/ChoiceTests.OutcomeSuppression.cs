using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed partial class ChoiceTests
{
    private const string OutcomeChoice = "Flag ? Ok(new Project(Id, Name))SUPPRESS : Error(new Rejected(Id))SUPPRESS";
    private const string OutcomeSwitch =
        "Flag switch { true => Ok(new Project(Id, Name))SUPPRESS, _ => Error(new Rejected(Id))SUPPRESS }";

    public static MatrixTheoryData<string, bool> SuppressedOutcomePlans
        => new(
            [
                OutcomeChoice,
                OutcomeSwitch,
                "Choice<Project>(" + OutcomeChoice + ")",
                "Choice<Project>(" + OutcomeSwitch + ")",
                "Load(Id).Then(p => Ok(p)SUPPRESS)",
                "Load(Id).Then<Project, Project>(p => " + OutcomeChoice + ")",
                "Load(Id).Do(CanWrite).Then(p => Rename(p, Name).OrElse(e => Error(e)SUPPRESS))",
                "Load(Id).OrElse(e => Error(e)SUPPRESS)",
                "Load(Id).OrElse(e => (Error(e))SUPPRESS)",
                "Load(Id).OrElse(e => eSUPPRESS)",
                "Load(Id).OrElse(_ => " + OutcomeChoice + ")",
                "Load(Id).OrElse(e => Flag ? Ok(new Project(Id, Name))SUPPRESS : Error(e)SUPPRESS)",
                "Load(Id).OrElse(e => e switch { Missing when Flag => Ok(new Project(Id, Name))SUPPRESS, _ => Error(e)SUPPRESS })",
                "Load(Id).OrElse(e => e switch { Missing when Flag => Ok(new Project(Id, Name))SUPPRESS, _ => eSUPPRESS })",
                "Load(Id).MapError(e => Error(e)SUPPRESS)",
                "Load(Id).MapError(e => eSUPPRESS)",
                "Load(Id).MapError(_ => Error(new Rejected(Id))SUPPRESS)",
                "Load(Id).MapError(e => Flag ? Error(new Rejected(Id))SUPPRESS : Error(e)SUPPRESS)",
                "Load(Id).MapError(e => e switch { Missing when Flag => Error(new Rejected(Id))SUPPRESS, _ => eSUPPRESS })"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(SuppressedOutcomePlans))]
    public async Task Generate_Should_PreserveThePlan_When_AnOutcomeIsSuppressed(string plan, bool imported)
    {
        // arrange
        var library = ReadLibrary(imported);
        var source = Source(plan);

        // act
        var plain = Compile(source.Replace("SUPPRESS", " ", StringComparison.Ordinal), library).Run();
        var suppressed = Compile(source.Replace("SUPPRESS", "!", StringComparison.Ordinal), library).Run();

        // assert
        await AssertValidAsync(plain);
        await AssertValidAsync(suppressed);
        Assert.Equal(ContractErrors(plain), ContractErrors(suppressed));
        var expected = Generated(plain, plan).ToArray();
        var actual = Generated(suppressed, plan).ToArray();
        Assert.Equal(expected.Select(file => file.Name), actual.Select(file => file.Name));
        var cancellationToken = TestContext.Current.CancellationToken;
        var valueSyntax = new OutcomePlanSyntax();
        Assert.All(
            expected.Zip(actual),
            pair =>
            {
                var left = ReadPlan(pair.First.Text);
                var right = ReadPlan(pair.Second.Text);
                if (!left.IsEquivalentTo(right))
                {
                    Assert.Equal(
                        left.DescendantTokens().Select(token => token.Text),
                        right.DescendantTokens().Select(token => token.Text));
                }
            });

        foreach (
            var (id, flag, name) in new[]
            {
                (1, true, "Launch"),
                (1, false, "Taken"),
                (3, true, "Launch"),
                (3, false, "Launch")
            })
        {
            Assert.Equal(
                await ExecuteAsync(plain, library, id, flag, name),
                await ExecuteAsync(suppressed, library, id, flag, name));
        }

        SyntaxNode ReadPlan(string text)
            => valueSyntax.Visit(
                CSharpSyntaxTree.ParseText(text, cancellationToken: cancellationToken).GetRoot(cancellationToken))!;
    }

    public static MatrixTheoryData<(string Plan, string Error), bool> RejectedSuppressedOutcomes
        => new(
            [
                ("Load(Id).OrElse(_ => new Rejected(Id)SUPPRESS)", "FOAM308"),
                ("Load(Id).OrElse(e => Error((object)e)SUPPRESS)", "FOAM306"),
                ("Load(Id).MapError(_ => Ok(new Project(Id, Name))SUPPRESS)", "FOAM307"),
                (
                    "Load(Id).MapError(_ => Flag ? Ok(new Project(Id, Name))SUPPRESS : Error(new Rejected(Id))SUPPRESS)",
                    "FOAM307")
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(RejectedSuppressedOutcomes))]
    public async Task Generate_Should_KeepTheRejection_When_AnOutcomeIsSuppressed(
        (string Plan, string Error) row,
        bool imported)
    {
        // arrange
        var library = ReadLibrary(imported);
        var source = Source(row.Plan);

        // act
        var plain = Compile(source.Replace("SUPPRESS", " ", StringComparison.Ordinal), library).Run();
        var suppressed = Compile(source.Replace("SUPPRESS", "!", StringComparison.Ordinal), library).Run();
        var before = await plain.AnalyzeAsync();
        var after = await suppressed.AnalyzeAsync();

        // assert
        Assert.Contains(before, issue => issue.Id == row.Error && issue.Severity == DiagnosticSeverity.Error);
        Assert.Equal(
            before.Select(issue => (issue.Id, issue.Severity)),
            after.Select(issue => (issue.Id, issue.Severity)));
        Assert.Empty(Errors(plain));
        Assert.Empty(Errors(suppressed));
    }

    // Emission can keep the author's spelling and source mappings without changing the plan.
    private sealed class OutcomePlanSyntax : CSharpSyntaxRewriter
    {
        public override SyntaxNode? VisitParenthesizedExpression(ParenthesizedExpressionSyntax node)
            => Visit(node.Expression);

        public override SyntaxNode? VisitPostfixUnaryExpression(PostfixUnaryExpressionSyntax node)
            => node.IsKind(SyntaxKind.SuppressNullableWarningExpression)
                ? Visit(node.Operand)
                : base.VisitPostfixUnaryExpression(node);

        public override SyntaxNode? VisitObjectCreationExpression(ObjectCreationExpressionSyntax node)
            => node.Type.ToString() == "global::Foam.SourceLocation"
                ? SyntaxFactory.LiteralExpression(SyntaxKind.DefaultLiteralExpression)
                : base.VisitObjectCreationExpression(node);
    }
}
