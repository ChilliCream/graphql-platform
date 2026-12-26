namespace Foam.Analyzers.Tests;

public sealed class CompiledRecoveryTests
{
    [Theory]
    [InlineData("string")]
    [InlineData("object")]
    public void Generate_Should_EmitValidTypeTests_When_AnAsyncSourceReturnsAReferenceTypeError(string selector)
    {
        // arrange
        var test = new CompilationTest($$"""
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            using static Steps;

            [Step] public partial record Lookup
            {
                private async ValueTask<Result<int>> Execute()
                {
                    await Task.Yield();
                    return Error("missing");
                }
            }

            [Step] public partial record Read
            {
                private IStep<int> Execute() => Lookup().OrElse(error => error switch { {{selector}} _ => Ok(42), _ => error });
            }
            """);

        // act
        var run = test.Run();

        // assert
        var diagnostics = run.Output.GetDiagnostics(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Severity >= Microsoft.CodeAnalysis.DiagnosticSeverity.Warning);
        Assert.Empty(run.GeneratorDiagnostics);
    }
}
