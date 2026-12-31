using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class MapErrorSwitchTests
{
    [Theory]
    [InlineData("error switch { Missing when Key => throw new System.InvalidOperationException(), _ => new Gone() }", "Demo.Gone")]
    [InlineData("throw new System.InvalidOperationException()", "")]
    // The interface cast and boxing both preserve the allocated runtime type.
    [InlineData("error switch { Missing when Key => (IErr)new Gone(), _ => new Boxed() }", "Demo.Boxed,Demo.Gone")]
    public void Generate_Should_TrackOnlyReturnedErrorTypes_When_AnArmThrowsOrBoxes(string body, string types)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            namespace Demo;

            public sealed record Missing;
            public interface IErr;
            public sealed record Gone : IErr;
            public readonly record struct Boxed : IErr;

            public static partial class S
            {
                [Step] public sealed partial record Load
                {
                    private Result<int> Execute() => Error(new Missing());
                }
            }

            [Step] public sealed partial record Map(bool Key)
            {
                private IStep<int> Execute() => S.Load().MapError(error => {{body}});
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var contract = Assert.Single(run.Output.GetTypeByMetadataName("Demo.Map")!.GetAttributes(),
            attribute => attribute.AttributeClass?.Name == "StepContractAttribute");
        Assert.DoesNotContain(
            contract.NamedArguments,
            argument => argument.Key == "HasOpenErrors" && argument.Value.Value is true);
        var errorTypes = contract
            .ConstructorArguments[0]
            .Values.Select(type => Assert.IsType<ITypeSymbol>(type.Value, exactMatch: false).ToDisplayString());
        Assert.Equal(types.Split(',', StringSplitOptions.RemoveEmptyEntries), errorTypes);
    }

    [Fact]
    public void Generate_Should_ReportOneUnnameableType_When_AMapErrorSwitchNeedsAFileLocalType()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            namespace Demo;

            public sealed record Missing;
            file readonly record struct FileWrap(int Value)
            {
                public static implicit operator FileWrap(int value) => new(value);
            }

            public static partial class S
            {
                [Step] public sealed partial record Load
                {
                    private Result<int> Execute() => Error(new Missing());
                }
            }

            [Step] public sealed partial record Map(bool Key)
            {
                private IStep<int> Execute() => S.Load().MapError(error => error switch
                {
                    Missing when Key => new FileWrap(1),
                    _ => 2
                });
            }
            """);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics, d => d.Id == "FOAM222");
        var text = Assert.Single(run.Input.SyntaxTrees).GetText(TestContext.Current.CancellationToken);
        Assert.StartsWith("error switch", text.ToString(diagnostic.Location.SourceSpan), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("default!", null)]
    [InlineData("[1]", "CS9174")]
    public void Generate_Should_RequestAnErrorType_When_AnArmHasNoNaturalType(string arm, string? authoredError)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            namespace Demo;

            public sealed record Missing;

            public static partial class S
            {
                [Step] public sealed partial record Load
                {
                    private Result<int> Execute() => Error(new Missing());
                }
            }

            [Step] public sealed partial record Map
            {
                private IStep<int> Execute() => S.Load().MapError(error => error switch { _ => {{arm}} });
            }
            """);

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics, d => d.Id == "FOAM201");
        var tree = Assert.Single(run.Input.SyntaxTrees);
        Assert.Equal(tree.FilePath, diagnostic.Location.GetLineSpan().Path);
        var text = tree.GetText(TestContext.Current.CancellationToken);
        Assert.Equal(arm, text.ToString(diagnostic.Location.SourceSpan));
        Assert.Contains("Write the error type: '(MyError)...'.", diagnostic.GetMessage(), StringComparison.Ordinal);
        var errors = run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
        if (authoredError is null)
        {
            Assert.Empty(errors);
        }
        else
        {
            Assert.Contains(errors, error => error.Id == authoredError);
            Assert.All(errors, error => Assert.True(run.Input.ContainsSyntaxTree(error.Location.SourceTree)));
        }
    }
}
