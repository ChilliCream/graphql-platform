using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class ReferencedErrorIdentityTests
{
    private const string Imports = """
        using Foam;
        using static Foam.Flow;

        """;

    private const string FirstLibrary = """
        namespace Shared { public interface IFault; }
        namespace First
        {
            public sealed record Rejected : Shared.IFault;

            [Step]
            public sealed partial record Fail(int Value)
            {
                private Result<int> Execute() => Error(new Rejected());
            }
        }
        """;

    private const string SecondLibrary = """
        namespace Second;

        public sealed record Denied : Shared.IFault;

        [Step]
        public sealed partial record Fail(int Value)
        {
            private Result<int> Execute() => Error(new Denied());
        }
        """;

    private const string Consumer = """
        #pragma warning disable CS8509
        [Step]
        public sealed partial record Run(int Value)
        {
            private IStep<int> Execute() => new Second.Fail(Value)
                .Then(value => new First.Fail(value))
                .OrElse(error => error switch { Shared.IFault fault => Ok(70) });
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_RejectTheSwitch_When_TheOtherErrorImplementsADifferentInterface(bool metadataOnly)
    {
        // arrange
        var first = Library(FirstLibrary, "First").EmitReference(metadataOnly);
        var second = Library(
            "namespace Shared { internal interface IFault; }\nnamespace Second {\n"
            + SecondLibrary.Replace("namespace Second;", "", StringComparison.Ordinal) + "}",
            "Second").EmitReference(metadataOnly);
        var test = CreateConsumer(first, second);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["FOAM310"], run.GeneratorDiagnostics.Select(issue => issue.Id).Distinct().ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_AcceptTheSwitch_When_BothErrorsImplementTheSameInterface(bool metadataOnly)
    {
        // arrange
        var first = Library(FirstLibrary, "First").EmitReference(metadataOnly);
        var second = Library(SecondLibrary, "Second", first).EmitReference(metadataOnly);
        var test = CreateConsumer(first, second);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    private static CompilationTest CreateConsumer(MetadataReference first, MetadataReference second)
    {
        var test = new CompilationTest(Imports + Consumer, reference: first, withImplementationOutput: true);
        test.AddReference(second);
        return test;
    }

    private static RunResult Library(string source, string name, MetadataReference? reference = null)
    {
        var run = new CompilationTest(Imports + source, name, reference, withImplementationOutput: true).Run();
        run.AssertValid();
        return run;
    }
}
