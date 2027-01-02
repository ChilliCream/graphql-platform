using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Before the factories exist, C# knows only a part of a tuple that takes in the value of an earlier step. Only the
/// linked plan has the type of such an argument.
/// </summary>
public sealed class PartlyBoundArgumentTests
{
    private const string Steps = """
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        using static SExtensions;
        public static partial class S
        {
            [Step] public partial record Later(int Value)
            {
                private async Task<int> Execute()
                {
                    await Task.Yield();
                    return Value;
                }
            }
            [Step] public partial record Two<U>(U A, U B)
            {
                private string Execute() => A + "" + B;
            }
            [Step] public partial record Data<T>(object Other, IStep<T> Child)
            {
                private IStep<T> Execute() => Child.Map(v => Other.Equals((3, 1)) ? v : default!);
            }
        }

        """;

    [Theory]
    [InlineData("{0}", "Two(((long)a, a), (7, 8))")]
    [InlineData("{0}", "Two((7, 8), ((long)a, a))")]
    [InlineData("ForEach(new[] {{ ((long)a, a) }}, i => {0}).Map(l => l[0])", "Two(i, (7, 8))")]
    [InlineData("ForEach(new[] {{ ((long)a, a) }}, i => Later(1).Then(b => {0})).Map(l => l[0])", "Two((7, 8), i)")]
    [InlineData("ForEach(new[] {{ (long)a }}, i => {0}).Map(l => l[0])", "Two((i, a), (7, 8))")]
    [InlineData("ParallelForEach(new[] {{ ((long)a, a) }}, i => {0}).Map(l => l[0])", "Two(i, (7, 8))")]
    public void Generate_Should_AskForTheTypeArguments_When_AnotherArgumentHasAnotherType(string place, string call)
    {
        // arrange
        var test = Read(string.Format(null, place, call));

        // act
        var run = test.Run();

        // assert
        var token = TestContext.Current.CancellationToken;
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM206", issue.Id);
        Assert.Equal(call, issue.Location.SourceTree!.GetText(token).ToString(issue.Location.SourceSpan));
        Assert.Contains(
            "Specify the type arguments explicitly: 'Two<U>(",
            issue.GetMessage(null),
            StringComparison.Ordinal);
        Assert.Empty(
            run.Output.GetDiagnostics(token)
                .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
    }

    [Theory]
    [InlineData("Two((a, 1), (7, 8))", "(3, 1)(7, 8)")]
    [InlineData("Two<(long, int)>(((long)a, a), (7, 8))", "(3, 3)(7, 8)")]
    [InlineData("ForEach(new[] { (a, 1) }, i => Two(i, (7, 8))).Map(l => l[0])", "(3, 1)(7, 8)")]
    public async Task Generate_Should_InferTheTypeArguments_When_TheArgumentsHaveOneType(string body, string expected)
    {
        // arrange
        var test = Read($"{body}.Map(text => text == \"{expected}\" ? 1 : 0)", "int");

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 1);
    }

    [Theory]
    [InlineData("Data<int>((a, 1), Later(1))")]
    [InlineData("Data((a, 1), Later(1))")]
    [InlineData("new S.Data<int>((a, 1), Later(1))")]
    [InlineData("Data<int>((a, 1), Later(1).Map(v => v))")]
    public async Task Generate_Should_PassTheArgument_When_ItStandsBeforeAChildStep(string call)
    {
        // arrange
        var test = Read($"{call}.Map(v => v)", "int");

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 1);
    }

    // The factory of a referenced step exists, so its own type argument is what is missing.
    [Fact]
    public void Generate_Should_AskForTheTypeArguments_When_TheArgumentIsAReferencedStep()
    {
        // arrange
        var token = TestContext.Current.CancellationToken;
        using var image = new MemoryStream();
        var library = new CompilationTest(
            """
            using Foam;
            namespace Shared;
            public static partial class S
            {
                [Step] public partial record Imported<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child.Map(v => v);
                }
            }
            """,
            "Shared").Run();
        Assert.True(library.Output.Emit(image, cancellationToken: token).Success);
        var call = "Shared.S.Imported(Ok((a, 1)))";
        var test = Read(
            $"Data<int>({call}, Later(1)).Map(v => \"\" + v)",
            reference: MetadataReference.CreateFromImage(image.ToArray()));

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM206", issue.Id);
        Assert.Equal(call, issue.Location.SourceTree!.GetText(token).ToString(issue.Location.SourceSpan));
    }

    private static CompilationTest Read(string body, string result = "string", MetadataReference? reference = null)
        => new(
            (reference is null ? "" : "using Shared;\n")
                + Steps
                + $$"""
                [Step] public partial record Read
                {
                    private IStep<{{result}}> Execute() => Later(3).Then(a => {{body}});
                }
                """,
            reference: reference);
}
