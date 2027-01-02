namespace Foam.Analyzers.Tests;

public class ValueTests
{
    [Theory]
    [InlineData("LambdaReturn", "MapError(error => error switch { Missing => (ErrorBase)new Deleted(), _ => error })")]
    [InlineData(
        "GenericArguments",
        "OrElse(error => error switch { Missing => (Result<int>)Error<ErrorBase>(new Deleted()), _ => error })")]
    public async Task Generate_Should_UseTheDeclaredFailureType_When_AnErrorProjectionWidensItsReturn(
        string caseName,
        string mapping)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using static Foam.Flow;
            using static SExtensions;
            public record Missing;
            public abstract record ErrorBase;
            public record Deleted : ErrorBase;
            public static partial class S
            {
                [Step] public partial record Lookup { private Result<int> Execute() => Error(new Missing()); }
            }
            [Step] public partial record Read { private IStep<int> Execute() => Lookup().{{mapping}}; }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var expected = caseName == "LambdaReturn" ? "Deleted" : "ErrorBase";
        var contract = run
            .Output.GetTypeByMetadataName("Read")!
            .GetAttributes()
            .Single(attribute => attribute.AttributeClass!.Name == nameof(StepContractAttribute));
        Assert.Equal(expected, Assert.Single(contract.ConstructorArguments[0].Values).Value!.ToString());
        await run.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("NullableString", "string?")]
    [InlineData("NullableInt", "int?")]
    [InlineData("NullableArray", "string?[]?")]
    public async Task Generate_Should_PreserveTheRuntimeType_When_TheValueCanBeNull(
        string caseName,
        string type)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using static Foam.Flow;
            [Step] public sealed partial record Find
            {
                private IStep<{{type}}> Execute() => Ok<{{type}}>(null);
            }
            """);

        // act
        var result = test.Run();

        // assert
        result.AssertValid();
        await result.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_PreserveSuccessUnion_When_APlanSelectsIt()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using static Foam.Flow;
            using static SExtensions;
            public record Assigned;
            public record AlreadyAssigned;
            public record Missing;
            public static partial class S
            {
                [Step]
                public readonly partial record struct Assign(int Id)
                {
                    public union Success(Assigned, AlreadyAssigned);

                    private Result<Success> Execute()
                        => Id switch
                        {
                            0 => Error(new Missing()),
                            1 => Ok<Success>(new Assigned()),
                            _ => Ok<Success>(new AlreadyAssigned())
                        };
                }
            }
            [Step] public sealed partial record Create(int Id)
            {
                private IStep<S.Assign.Success> Execute() => Assign(Id);
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var result = run
            .Output.GetTypeByMetadataName("Create")!
            .AllInterfaces.Single(type => type.Name == "IStep" && type.Arity == 2);
        Assert.Equal(["S.Assign.Success", "Create.Error"], result.TypeArguments.Select(type => type.ToDisplayString()));
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }
}
