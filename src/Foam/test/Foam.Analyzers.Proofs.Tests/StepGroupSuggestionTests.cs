namespace Foam.Analyzers.Tests;

public sealed class StepGroupSuggestionTests
{
    private const string Group = """
        using Foam;
        using static Foam.Flow;
        namespace Shop;

        public sealed record Client(int Id);

        public static partial class Clients
        {
            private sealed class MayDelete;

            [Step] public sealed partial record Check([Proves<MayDelete>] Client Client)
            {
                private void Execute() { }
            }

            [Step] public sealed partial record Delete([Requires<MayDelete>] Client Client)
            {
                private int Execute() => Client.Id;
            }
        }
        """;

    private const string Caller = """
        using Foam;
        using Shop;
        using static Foam.Flow;
        namespace App;

        [Step] public sealed partial record Run(Client Client)
        {
            private IStep<int> Execute() => Clients.Delete(Client);
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Report_Should_SuggestTheGroupedCheck_When_AConditionWasNotEstablished(bool referenced)
    {
        // arrange
        var test = CreateConditionTest(Group, referenced);

        // act
        var diagnosis = Assert.Single(test.Run().GeneratorDiagnostics);
        var message = diagnosis.GetMessage();
        var expression = Assert.Single(
            message.Split('\''),
            text => text.StartsWith("global::Foam.Flow.Ok", StringComparison.Ordinal));
        test.Replace("Steps.cs", Caller.Replace("Clients.Delete(Client)", expression, StringComparison.Ordinal));

        // assert
        Assert.Equal("FOAM401", diagnosis.Id);
        Assert.Equal("Shop.Clients.Check", diagnosis.Properties["foam.candidates"]);
        var repaired = test.Run();
        repaired.AssertValid();
        Assert.Empty(await repaired.AnalyzeAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Report_Should_DescribeThePrivateBoundary_When_NoStepProvesTheCondition(bool referenced)
    {
        // arrange
        var start = Group.IndexOf("    [Step]", StringComparison.Ordinal);
        var end = Group.IndexOf("    [Step]", start + 1, StringComparison.Ordinal);
        var test = CreateConditionTest(Group.Remove(start, end - start), referenced);
        var input = referenced ? "client" : "Client";

        // act
        var diagnosis = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM403", diagnosis.Id);
        Assert.Equal(
            $"'Clients.Delete(Client)' requires 'MayDelete' on input '{input}' with value 'Client'. "
                + "No visible step establishes it on 'Client'. Only steps of 'Shop.Clients' can establish 'MayDelete'. "
                + "Call one of them on this value first. See https://chillicream.com/docs/foam/diagnostics/foam403 "
                + "or docs/diagnostics/foam403.md in the Foam package.",
            diagnosis.GetMessage());
    }

    [Fact]
    public void Report_Should_SuggestTheGroupedWrapper_When_AScopeIsMissing()
    {
        // arrange
        const string call = "Operators.Save(Id)";
        const string source = """
            using Foam;
            using static Foam.Flow;
            namespace Shop;

            public sealed class WriteScope;

            public static partial class Operators
            {
                [Step] public sealed partial record Write<T>(IStep<T> Next)
                {
                    private IStep<T> Execute() => Provide(Next, new WriteScope());
                }

                [Step, Requires<WriteScope>] public sealed partial record Save(int Id)
                {
                    private int Execute() => Id;
                }
            }

            [Step] public sealed partial record Run(int Id)
            {
                private IStep<int> Execute() => Operators.Save(Id);
            }
            """;
        var test = new CompilationTest(source);

        // act
        var diagnosis = Assert.Single(test.Run().GeneratorDiagnostics);
        var fix = diagnosis.Properties["foam.fix"]!;
        test.Replace("Steps.cs", source.Replace(call, fix, StringComparison.Ordinal));

        // assert
        Assert.Equal("FOAM501", diagnosis.Id);
        Assert.Equal("global::Shop.Operators.Write(Operators.Save(Id))", fix);
        test.Run().AssertValid();
    }

    private static CompilationTest CreateConditionTest(string group, bool referenced)
    {
        if (referenced)
        {
            var library = new CompilationTest(group, name: "Library").Run().EmitReference();
            return new CompilationTest(Caller, reference: library);
        }

        var test = new CompilationTest(Caller);
        test.Add(group, "Shop.cs");
        return test;
    }
}
