using Foam.Analyzers.Analyzers;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Foam.Analyzers.Tests;

internal static class PlanAssertions
{
    public static void AssertNoResultUseInPlan(this RunResult run)
    {
        var token = TestContext.Current.CancellationToken;
        var symbols = KnownTypeSymbols.GetOrCreate(run.Output);
        var plans = run
            .Output.SyntaxTrees.Where(static tree =>
                tree.FilePath.Contains("Foam.PlanNodes.", StringComparison.Ordinal)
            )
            .ToArray();
        Assert.NotEmpty(plans);
        foreach (var tree in plans)
        {
            var model = run.Output.GetSemanticModel(tree);
            var bodies = tree.GetRoot(token)
                .DescendantNodes()
                .Where(static node =>
                    node is BaseMethodDeclarationSyntax or AccessorDeclarationSyntax or EqualsValueClauseSyntax
                );
            var operations = bodies.SelectMany(body => model.GetOperation(body, token)?.Descendants() ?? []);
            Assert.DoesNotContain(
                operations,
                operation =>
                    operation switch
                    {
                        IInvocationOperation call => CompositionOperations.IsOkOfStep(call.TargetMethod, symbols),
                        IConversionOperation conversion => CompositionOperations.IsGeneratedResultConversion(
                            conversion.OperatorMethod,
                            symbols),
                        _ => false
                    });
        }
    }
}
