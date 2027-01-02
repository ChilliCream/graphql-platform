using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class PrivateScopeForwardTests
{
    [Theory]
    [InlineData(false, "G.Open(G.Commit(6))", "")]
    [InlineData(true, "G.Open(G.Commit(6))", "")]
    [InlineData(false, "G.Forward(G.Commit(6))", "")]
    [InlineData(true, "G.Forward(G.Commit(6))", "")]
    [InlineData(false, "new Outside<int>(G.Commit(6))", "Outside")]
    [InlineData(true, "new Outside<int>(G.Commit(6))", "Outside")]
    [InlineData(false, "Other.Forward(G.Commit(6))", "Other")]
    [InlineData(true, "Other.Forward(G.Commit(6))", "Other")]
    [InlineData(false, "new Twice<int>(G.Commit(6))", "Twice")]
    [InlineData(true, "new Twice<int>(G.Commit(6))", "Twice")]
    public async Task Run_Should_ProvideThePrivateScope_When_AWrapperForwardsItsChild(
        bool generic,
        string body,
        string forwarder)
    {
        // arrange
        var test = Fixture(generic, body, forwarder);

        // act
        var run = test.Run();
        run.AssertValid();
        var value = await ExecuteAsync(run);

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(13, value);
        Assert.Single(ExportedScopes(run, "App.G+Open`1"));
        Assert.Single(ExportedScopes(run, "App.G+Forward`1"));
        if (forwarder.Length != 0)
        {
            Assert.Empty(ExportedScopes(run, forwarder == "Other" ? "App.Other+Forward`1" : $"App.{forwarder}`1"));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_NotExportThePrivateType_When_AnUnusedForwarderCannotNameIt(bool generic)
    {
        // arrange
        var test = Fixture(generic, "G.Open(G.Commit(6))", "Outside");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(ExportedScopes(run, "App.Outside`1"));
    }

    [Theory]
    [InlineData(false, "G.Commit(6)", "")]
    [InlineData(true, "G.Commit(6)", "")]
    [InlineData(false, "G.Pass(G.Commit(6))", "")]
    [InlineData(true, "G.Pass(G.Commit(6))", "")]
    [InlineData(true, "G.OtherScope(G.Commit(6))", "")]
    [InlineData(true, "new Wrong<int>(G.Commit(6))", "Wrong")]
    [InlineData(false, "G.Maybe(G.Commit(6), false)", "")]
    [InlineData(true, "G.Maybe(G.Commit(6), false)", "")]
    public void Link_Should_ReportFOAM501_When_AWrapperDoesNotGuaranteeTheRequiredScope(
        bool generic,
        string body,
        string forwarder)
    {
        // arrange
        var test = Fixture(generic, body, forwarder);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM501", Assert.Single(run.GeneratorDiagnostics).Id);
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
    }

    private static CompilationTest Fixture(bool generic, string body, string forwarder)
    {
        var required = generic ? "PTx<int>" : "PTx";
        var declaration = generic ? "PTx<T>" : "PTx";
        var other = generic ? "PTx<string>" : "PTx";
        const string outside = """
            [Step] public sealed partial record Outside<T>(IStep<T> Child)
            {
                private IStep<T> Execute() => G.Open(Child);
            }
            """;
        var consumers = forwarder switch
        {
            "Outside" => outside,
            "Other" => """
                public static partial class Other
                {
                    [Step] public sealed partial record Forward<T>(IStep<T> Child)
                    {
                        private IStep<T> Execute() => G.Open(Child);
                    }
                }
                """,
            "Twice" => outside
                + """

                    [Step] public sealed partial record Twice<T>(IStep<T> Child)
                    {
                        private IStep<T> Execute() => new Outside<T>(Child);
                    }
                    """,
            "Wrong" => """
                [Step] public sealed partial record Wrong<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => G.OtherScope(Child);
                }
                """,
            _ => ""
        };
        return new CompilationTest(
            $$"""
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;
            namespace App;

            public static partial class G
            {
                private sealed record {{declaration}}(int Offset);

                [Step, Requires<{{required}}>]
                public sealed partial record Commit(int Value)
                {
                    private int Execute(StepContext context) => Value + context.GetScoped<{{required}}>().Offset;
                }

                [Step] public sealed partial record Open<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Provide(Child, new {{required}}(7));
                }

                [Step] public sealed partial record Forward<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => G.Open(Child);
                }

                [Step] public sealed partial record OtherScope<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Provide(Child, new {{other}}(100));
                }

                [Step] public sealed partial record Pass<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child;
                }

                [Step] public sealed partial record Maybe<T>(IStep<T> Child, bool Enabled)
                {
                    private IStep<T> Execute() => Enabled ? Provide(Child, new {{required}}(7)) : Child;
                }
            }

            {{consumers}}

            [Step] public sealed partial record Run
            {
                private IStep<int> Execute() => {{body}};
            }

            public static class Probe
            {
                public static async Task<int> ExecuteAsync()
                    => (await new StepExecutor().ExecuteAsync(new Run())).Value;
            }
            """,
            withImplementationOutput: true);
    }

    private static IEnumerable<TypedConstant> ExportedScopes(RunResult run, string metadataName)
    {
        var type = run.Output.GetTypeByMetadataName(metadataName)!;
        var arguments = type.GetAttributes()
            .Single(attribute => attribute.AttributeClass?.Name == "StepContractAttribute")
            .ConstructorArguments;
        return arguments.Length == 5 ? arguments[3].Values : [];
    }

    private static async Task<int> ExecuteAsync(RunResult run)
    {
        using var image = new MemoryStream();
        var emitted = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        image.Position = 0;
        var context = new AssemblyLoadContext(nameof(PrivateScopeForwardTests), isCollectible: true);
        try
        {
            var probe = context.LoadFromStream(image).GetType("App.Probe", throwOnError: true)!;
            return await Assert.IsType<Task<int>>(
                probe.GetMethod("ExecuteAsync")!.Invoke(null, null),
                exactMatch: false);
        }
        finally
        {
            context.Unload();
        }
    }
}
