using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class PrivateConditionTests
{
    private const string Group = """
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;

        namespace Shop;

        public sealed record Client(int Id);

        public static partial class Clients
        {
            private sealed class MayDelete;

            [Step]
            public sealed partial record Check([Proves<MayDelete>] Client Client)
            {
                private void Execute() { }
            }

            [Step]
            public sealed partial record Delete([Requires<MayDelete>] Client Client)
            {
                private int Execute() => Client.Id;
            }
        }

        """;
    private const string Checked = """
        [Step]
        public sealed partial record Checked(int Id)
        {
            private IStep<Client> Execute() => Ok(new Client(Id)).Do(client => Clients.Check(client));
        }
        """;
    private const string ScopedSteps = """
        public static partial class Clients
        {
            private sealed class WriteScope;

            [Step, Requires<WriteScope>]
            public sealed partial record Save(int Id)
            {
                private int Execute() => Id;
            }

            [Step]
            public sealed partial record Write(int Id)
            {
                private IStep<int> Execute() => Provide(new Save(Id), new WriteScope());
            }
        }
        """;

    [Theory]
    [InlineData("where Clients.Check(client)", "select Clients.Delete(client)")]
    [InlineData("where new Clients.Check(client)", "select new Clients.Delete(client)")]
    public async Task Run_Should_RunTheGuardedStep_When_AnOutsideOperationChecksTheClient(string check, string select)
    {
        // arrange
        var test = Caller($"from client in Ok(new Client(Id)) {check} {select}");

        // act
        var result = await ExecuteAsync(test.Run());

        // assert
        Assert.Equal(7, result);
    }

    [Theory]
    [InlineData("Clients.Delete(new Client(Id))")]
    [InlineData("new Clients.Delete(new Client(Id))")]
    public void Generate_Should_RequireTheCheck_When_AnOutsideOperationSkipsIt(string body)
    {
        // arrange
        var test = Caller(body);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM401", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Fact]
    public async Task Analyze_Should_RejectDirectExecution_When_TheFactoryOmitsAPrivateRequirement()
    {
        // arrange
        var test = new CompilationTest(
            Group
                + """
                public static class Caller
                {
                    public static async Task<int> InvokeAsync()
                        => (await new StepExecutor().ExecuteAsync(Clients.Delete(new Client(7)))).Value;
                }
                """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal("FOAM410", Assert.Single(diagnostics).Id);
    }

    [Fact]
    public void Generate_Should_LeaveTheGuaranteeBehind_When_TheCompositionIsOutsideTheGroup()
    {
        // arrange
        var test = Caller("new Checked(Id).Then(client => Clients.Delete(client))", Checked);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM401", Assert.Single(run.GeneratorDiagnostics).Id);
        Assert.Empty(CompilerErrors(run));
    }

    [Fact]
    public async Task Run_Should_KeepTheGuarantee_When_TheCompositionIsInsideTheGroup()
    {
        // arrange
        var test = Caller(
            "Clients.Checked(Id).Then(client => Clients.Delete(client))",
            "public static partial class Clients { " + Checked + " }");

        // act
        var result = await ExecuteAsync(test.Run());

        // assert
        Assert.Equal(7, result);
    }

    [Fact]
    public void Compile_Should_RejectAnOutsideProof_When_TheConditionIsPrivate()
    {
        // arrange
        var test = new CompilationTest(
            Group
                + """
                [Step]
                public sealed partial record Pretend([Proves<Clients.MayDelete>] Client Client)
                {
                    private void Execute() { }
                }
                """);

        // act
        var errors = CompilerErrors(test.Run());

        // assert
        var error = Assert.Single(errors);
        Assert.Equal("CS0122", error.Id);
        Assert.Equal("Steps.cs", error.Location.SourceTree!.FilePath);
    }

    [Fact]
    public void Generate_Should_RejectAPrivateCondition_When_TheStepIsNotInAGroup()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;

            [Step]
            public sealed partial record Delete([Requires<Delete.MayDelete>] int Id)
            {
                private sealed class MayDelete;

                private int Execute() => Id;
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM222", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Fact]
    public async Task Run_Should_KeepClosedGenericConditions_When_ATypeArgumentIsPrivate()
    {
        // arrange
        var test = Caller(
            "Ok(new Client(Id)).Do(client => Clients.Check(client)).Then(client => Clients.Delete(client))",
            group: Group.Replace("<MayDelete>", "<Permission<MayDelete>>", StringComparison.Ordinal)
                + "internal sealed class Permission<T>;");

        // act
        var result = await ExecuteAsync(test.Run());

        // assert
        Assert.Equal(7, result);
    }

    [Fact]
    public async Task Run_Should_ResolveTheScope_When_ItsTypeIsPrivateToTheGroup()
    {
        // arrange
        var test = Caller("Clients.Write(Id)", ScopedSteps);

        // act
        var result = await ExecuteAsync(test.Run());

        // assert
        Assert.Equal(7, result);
    }

    [Fact]
    public void Generate_Should_RequireTheScope_When_ACompositionCallsTheScopedStepDirectly()
    {
        // arrange
        var test = Caller("Clients.Save(Id)", ScopedSteps);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM501", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Fact]
    public async Task Run_Should_CreateTheValue_When_TheCheckIsNestedWithItsPrivateConstructor()
    {
        // arrange
        var test = Caller(
            "Clients.Grant.Check(new Client(Id)).Map(grant => grant.Client.Id)",
            """
            public static partial class Clients
            {
                public sealed partial record Grant
                {
                    private Grant(Client client) => Client = client;

                    public Client Client { get; }

                    [Step]
                    public sealed partial record Check(Client Client)
                    {
                        private Grant Execute() => new(Client);
                    }
                }
            }
            """);

        // act
        var result = await ExecuteAsync(test.Run());

        // assert
        Assert.Equal(7, result);
    }

    private static CompilationTest Caller(string body, string extra = "", string group = Group)
        => new(
            group
                + "\n"
                + extra
                + $$"""

                [Step]
                public sealed partial record Run(int Id)
                {
                    private IStep<int> Execute() => {{body}};

                    public static async Task<int> InvokeAsync()
                        => (await new StepExecutor().ExecuteAsync(new Run(7))).Value;
                }
                """);

    private static Diagnostic[] CompilerErrors(RunResult run)
        => [
            .. run
                .Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
        ];

    private static async Task<int> ExecuteAsync(RunResult run)
    {
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        using var stream = new MemoryStream();
        var emitted = run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        stream.Position = 0;
        var context = new AssemblyLoadContext(nameof(PrivateConditionTests), isCollectible: true);
        try
        {
            var type = context.LoadFromStream(stream).GetType("Shop.Run")!;
            return await (Task<int>)type.GetMethod("InvokeAsync")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }
    }
}
