using Foam.Analyzers.Analysis;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class CompositionStyleDetectorTests
{
    [Fact]
    public void At_Should_KeepQueryStyle_When_TheQueryIsAnOrElseFallback()
    {
        var token = TestContext.Current.CancellationToken;
        var tree = CSharpSyntaxTree.ParseText(
            """
            record Read
            {
                IStep<int> Execute() => Load().OrElse(from item in Recover() select item);
            }
            """,
            cancellationToken: token);
        var query = tree.GetRoot(token).DescendantNodes().OfType<QueryExpressionSyntax>().Single();

        Assert.Equal(CompositionStyle.Query, CompositionStyleDetector.At(query.FromClause.Expression.GetLocation()));
    }

    [Theory]
    [InlineData("Choice<int>")]
    [InlineData("Flow.Choice<int>")]
    [InlineData("Ok")]
    [InlineData("Flow.Ok")]
    public void At_Should_KeepQueryStyle_When_TheQueryIsInAComposedBranch(string call)
    {
        // arrange
        var token = TestContext.Current.CancellationToken;
        var tree = CSharpSyntaxTree.ParseText(
            $$"""
            record Read(bool Flag)
            {
                IStep<int> Execute() => {{call}}(Flag ? from item in Load() select item : Recover());
            }
            """,
            cancellationToken: token);
        var query = tree.GetRoot(token).DescendantNodes().OfType<QueryExpressionSyntax>().Single();

        // act
        var style = CompositionStyleDetector.At(query.FromClause.Expression.GetLocation());

        // assert
        Assert.Equal(CompositionStyle.Query, style);
    }

    [Theory]
    [InlineData("ForEach")]
    [InlineData("ParallelForEach")]
    public void At_Should_KeepQueryStyle_When_TheQueryIsALoopBody(string operation)
    {
        var token = TestContext.Current.CancellationToken;
        var tree = CSharpSyntaxTree.ParseText(
            $$"""
            record Read
            {
                IStep<int> Execute() => {{operation}}(Items, item => from value in Load(item) select value);
            }
            """,
            cancellationToken: token);
        var query = tree.GetRoot(token).DescendantNodes().OfType<QueryExpressionSyntax>().Single();

        Assert.Equal(CompositionStyle.Query, CompositionStyleDetector.At(query.FromClause.Expression.GetLocation()));
    }
}
