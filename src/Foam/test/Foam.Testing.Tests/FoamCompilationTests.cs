using Foam.Testing.Compilation;
using Microsoft.CodeAnalysis;

namespace Foam.Testing.Tests;

public sealed class FoamCompilationTests
{
    private const string ReadNumberSource = """
        using Foam;

        namespace Sample;

        [Step]
        public sealed partial record ReadNumber(int Number)
        {
            private Result<int> Execute() => Flow.Ok(Number);
        }
        """;

    [Theory]
    [InlineData("sealed partial record")]
    [InlineData("readonly partial record struct")]
    public void Verify_Should_ReturnNoDiagnostics_When_TheLeafAndCompositionExecuteMethodsArePrivate(string declaration)
    {
        // arrange
        var source = $$"""
            using Foam;
            using static Sample.Steps;

            namespace Sample;

            [Step]
            public {{declaration}} ReadTwice(int Number)
            {
                private IStep<int> Execute() => ReadNumber(Number).Then(value => ReadNumber(value));
            }
            """;

        // act
        var result = FoamCompilation.Verify(ReadNumberSource, source);
        result.ShouldHaveNoFoamDiagnostics();

        // assert
        Assert.Empty(result.Diagnostics);
    }

    [Fact]
    public void ShouldHaveNoFoamDiagnostics_Should_IncludeTheFullMessage_When_AProjectionReturnsAStep()
    {
        // arrange
        const string source = """
            using Foam;
            using static Sample.Steps;

            namespace Sample;

            [Step]
            public sealed partial record Broken(int Number)
            {
                private IStep<ReadNumber> Execute() => ReadNumber(Number).Map(value => ReadNumber(value));
            }
            """;
        var result = FoamCompilation.Verify(ReadNumberSource, source);

        // act
        var exception = Assert.Throws<InvalidOperationException>(result.ShouldHaveNoFoamDiagnostics);

        // assert
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal("Source2.cs", diagnostic.Location.GetLineSpan().Path);
        Assert.Contains(diagnostic.GetMessage(), exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ShouldHaveNoFoamDiagnostics_Should_IncludeEveryMessage_When_TheGeneratorReportsMultipleErrors()
    {
        // arrange
        const string source = """
            using Foam;

            [Step]
            public sealed partial record First(int Plan)
            {
                private Result<int> Execute() => Flow.Ok(0);
            }

            [Step]
            public sealed partial record Second(int Plan)
            {
                private Result<int> Execute() => Flow.Ok(0);
            }
            """;
        var result = FoamCompilation.Verify(source);

        // act
        var exception = Assert.Throws<InvalidOperationException>(result.ShouldHaveNoFoamDiagnostics);

        // assert
        Assert.Collection(result.Diagnostics,
            diagnostic => Assert.Contains("First", diagnostic.GetMessage(), StringComparison.Ordinal),
            diagnostic => Assert.Contains("Second", diagnostic.GetMessage(), StringComparison.Ordinal));
        Assert.All(result.Diagnostics, diagnostic =>
            Assert.Contains(diagnostic.GetMessage(), exception.Message, StringComparison.Ordinal));
    }

    [Fact]
    public void Verify_Should_ReportCompilationErrors_When_ThereAreNoFoamDiagnostics()
    {
        // arrange
        const string source = "public class Sample { public MissingType Value { get; } }";

        // act
        var exception = Assert.Throws<InvalidOperationException>(() => FoamCompilation.Verify(source));

        // assert
        Assert.Contains("CS0246", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Verify_Should_ReportCompilationErrors_When_TheCompilerGivesAnErrorNoLocation()
    {
        // arrange
        const string source = """
            using Foam;

            public class Sample
            {
                public IStep<int> Read(IStep<int> step) => from q in step let let = stackalloc let[1] select let;
            }
            """;

        // act
        var exception = Assert.Throws<InvalidOperationException>(() => FoamCompilation.Verify(source));

        // assert
        Assert.Contains("error CS1575: ", exception.Message, StringComparison.Ordinal);
        Assert.Contains(
            Environment.NewLine + "error CS0214: Pointers and fixed size buffers may only be used in an unsafe context",
            exception.Message,
            StringComparison.Ordinal);
    }
}
