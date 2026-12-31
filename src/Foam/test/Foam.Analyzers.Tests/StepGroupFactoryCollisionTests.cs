using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class StepGroupFactoryCollisionTests
{
    private const string Header = """
        using Foam;
        namespace Shop;

        """;

    private const string First = """
        public static partial class A_B
        {
            [Step] public sealed partial record Find(int Id)
            {
                private int Execute() => Id;
            }
        }
        """;

    private const string Second = """
        public static partial class A
        {
            public static partial class B
            {
                [Step] public sealed partial record Find(int Id)
                {
                    private int Execute() => Id;
                }
            }
        }
        """;

    private const string Wrapper = """
        public static partial class Foo
        {
            [Step] public sealed partial record Forward<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => Next;
            }
        }
        """;

    private const string NextWrapper = """
        public static partial class FooStep
        {
            [Step] public sealed partial record Forward<TValue>(IStep<TValue> Next)
            {
                private IStep<TValue> Execute() => Next;
            }
        }
        """;

    [Theory]
    [InlineData(false, "Shop.A_B", "Shop.A.B", "Find", "Shop.A_BExtensions", "B")]
    [InlineData(true, "Shop.Foo", "Shop.FooStep", "Forward", "Shop.FooStepExtensions", "FooStep")]
    public void Generate_Should_ReportTheFactoryConflict_When_TwoGroupsProduceTheSameSignature(
        bool wrapper,
        string first,
        string second,
        string factory,
        string holder,
        string location)
    {
        // arrange
        var test = new CompilationTest(Header + (wrapper ? Wrapper : First), withImplementationOutput: true);
        test.Add(Header + (wrapper ? NextWrapper : Second), "Second.cs");

        // act
        var run = test.Run();
        var compilerErrors = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics.Concat(compilerErrors));
        Assert.Equal("FOAM108", issue.Id);
        Assert.Equal(
            $"Step groups '{first}' and '{second}' generate the same '{factory}' factory in '{holder}'. "
                + "Rename one of the step groups. See https://chillicream.com/docs/foam/diagnostics/foam108 "
                + "or docs/diagnostics/foam108.md in the Foam package.",
            issue.GetMessage());
        Assert.Equal("Second.cs", issue.Location.GetLineSpan().Path);
        var tree = run.Input.SyntaxTrees.Single(tree => tree.FilePath == "Second.cs");
        Assert.Equal(location, tree.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
    }

    [Theory]
    [InlineData(false, "Find", "Read")]
    [InlineData(true, "Forward", "Pass")]
    [InlineData(false, "int Id", "string Id")]
    public void Generate_Should_KeepBothFactories_When_TheirSignaturesDiffer(bool wrapper, string before, string after)
    {
        // arrange
        var test = new CompilationTest(Header + (wrapper ? Wrapper : First), withImplementationOutput: true);
        var second = (wrapper ? NextWrapper : Second).Replace(before, after, StringComparison.Ordinal);
        if (after == "string Id")
        {
            second = second.Replace("=> Id;", "=> Id.Length;", StringComparison.Ordinal);
        }
        test.Add(Header + second, "Second.cs");
        var firstCall = wrapper ? "Foo.Forward(Flow.Ok(1)).Forward()" : "A_B.Find(1)";
        var secondCall = after switch
        {
            "Pass" => "FooStep.Pass(Flow.Ok(1))",
            "Read" => "A.B.Read(1)",
            _ => "A.B.Find(\"text\")"
        };
        test.Add(
            Header
                + $$"""
                public static class Consumer
                {
                    public static IStep<int> First() => {{firstCall}};
                    public static IStep<int> Second() => {{secondCall}};
                }
                """,
            "Consumer.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_AgreeWithAFreshRun_When_AnEditCreatesAndRemovesAFactoryConflict()
    {
        // arrange
        var different = Header + First.Replace("Find", "Load", StringComparison.Ordinal);
        var test = new CompilationTest(different, withImplementationOutput: true);
        test.Add(Header + Second, "Second.cs");
        test.Run().AssertValid();

        // act
        test.Replace("Steps.cs", Header + First);
        var conflicting = test.Run();
        var freshConflict = test.RunFresh();
        test.Replace("Steps.cs", different);
        var restored = test.Run();
        var freshRestored = test.RunFresh();

        // assert
        Assert.Equal("FOAM108", Assert.Single(conflicting.GeneratorDiagnostics).Id);
        Assert.Equal(
            freshConflict.GeneratorDiagnostics.Select(Describe),
            conflicting.GeneratorDiagnostics.Select(Describe));
        Assert.Equal(
            freshConflict.Result.GeneratedSources.Select(Source),
            conflicting.Result.GeneratedSources.Select(Source));
        restored.AssertValid();
        Assert.Equal(
            freshRestored.Result.GeneratedSources.Select(Source),
            restored.Result.GeneratedSources.Select(Source));
    }

    private static (string, string, FileLinePositionSpan) Describe(Diagnostic diagnostic)
        => (diagnostic.Id, diagnostic.GetMessage(), diagnostic.Location.GetLineSpan());

    private static (string, string) Source(GeneratedSourceResult source)
        => (source.HintName, source.SourceText.ToString());
}
