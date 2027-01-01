using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class GuardedMethodGroupTests
{
    private const string Library = """
        using System;
        using Foam;
        namespace Lib;

        public sealed class May;
        public sealed record Client(int Id);

        [StepContract]
        public sealed record Hand([Requires<May>] int Value) : IStep<int>
        {
            IPlan<int> IStep<int>.Plan => throw new NotSupportedException();
        }

        [StepContract, Requires<May>]
        public sealed record Scoped(int Value) : IStep<int>
        {
            IPlan<int> IStep<int>.Plan => throw new NotSupportedException();
        }

        [StepContract]
        public sealed record FactoryGuarded(int Value) : IStep<int>
        {
            IPlan<int> IStep<int>.Plan => throw new NotSupportedException();
        }

        [StepContract]
        public sealed record Open(int Value) : IStep<int>
        {
            IPlan<int> IStep<int>.Plan => throw new NotSupportedException();
        }

        public static class Maker
        {
            [StepFactory]
            public static FactoryGuarded WithFactory([Requires<May>] int value) => new(value);
            public static Hand Make(int value) => new(value);
            public static Scoped WithScope(int value) => new(value);
            public static Hand WithClient(this Client client, int value) => new(client.Id + value);
            public static Hand Load(int value) => new(value);
            public static IStep<int> Erase(int value) => new Hand(value);
            public static Open Unmarked([Requires<May>] int value) => new(value);
            public static Open Unguarded(int value) => new(value);
        }

        public static partial class Clients
        {
            public static partial class Write
            {
                [Step] public sealed partial record Delete([Requires<May>] int Id)
                {
                    private int Execute() => Id;
                }
            }
        }
        """;

    [Theory]
    [InlineData("Func<int, IStep<int>>", "Maker.WithFactory", "n => Maker.WithFactory(n)")]
    [InlineData("Func<int, IStep<int>>", "Maker.Make", "n => Maker.Make(n)")]
    [InlineData("Func<int, IStep<int>>", "Maker.WithScope", "n => Maker.WithScope(n)")]
    [InlineData("Func<Client, int, IStep<int>>", "Maker.WithClient", "(c, n) => Maker.WithClient(c, n)")]
    [InlineData("Func<int, IStep<int>>", "client.WithClient", "n => client.WithClient(n)")]
    [InlineData("Func<int, IStep<int>>", "Delete", "n => Clients.Write.Delete(n)")]
    [InlineData("Func<int, IStep<int>>", "Maker.Load", "n => Maker.Load(n)")]
    [InlineData("Handler", "Maker.Make", "n => Maker.Make(n)")]
    [InlineData("void Accept(Handler f) { } void Use() => Accept($);", "Maker.Make", "n => Maker.Make(n)")]
    [InlineData("readonly Func<int, IStep<int>> Field = $;", "Maker.Make", "n => Maker.Make(n)")]
    [InlineData("object Cast() => (Func<int, IStep<int>>)($);", "Maker.Make", "n => Maker.Make(n)")]
    public async Task Analyze_Should_ReportFOAM410_When_AReferencedMethodReturnsAGuardedStepThroughADelegate(
        string member,
        string methodGroup,
        string lambda)
    {
        // arrange
        var library = new CompilationTest(Library, "Library").Run();

        // act
        var diagnostics = await AnalyzeDelegatesAsync(library, member, methodGroup, lambda);

        // assert
        Assert.All(diagnostics, issues => Assert.Equal(["FOAM410"], issues.Select(issue => issue.Id)));
    }

    [Theory]
    [InlineData("Func<int, Hand>", "Maker.Make", "n => Maker.Make(n)")]
    [InlineData("Func<int, IStep<int>>", "Maker.Erase", "n => Maker.Erase(n)")]
    [InlineData("Func<int, IStep<int>>", "Maker.Unmarked", "n => Maker.Unmarked(n)")]
    [InlineData("Func<int, IStep<int>>", "Maker.Unguarded", "n => Maker.Unguarded(n)")]
    public async Task Analyze_Should_AcceptTheDelegate_When_ItsReturnDoesNotExposeAGuard(
        string member,
        string methodGroup,
        string lambda)
    {
        // arrange
        var library = new CompilationTest(Library, "Library").Run();

        // act
        var diagnostics = await AnalyzeDelegatesAsync(library, member, methodGroup, lambda);

        // assert
        Assert.All(diagnostics, Assert.Empty);
    }

    [Fact]
    public async Task Analyze_Should_KeepTheFactoryGuard_When_TheDelegateReturnsTheGeneratedRecord()
    {
        // arrange
        var library = new CompilationTest(Library, "Library").Run();

        // act
        var diagnostics = await AnalyzeDelegatesAsync(
            library,
            "Func<int, Clients.Write.Delete>",
            "Delete",
            "n => Clients.Write.Delete(n)");

        // assert
        Assert.Equal(
            new string[][] { ["FOAM410"], [], ["FOAM410"], [] },
            diagnostics.Select(issues => issues.Select(issue => issue.Id).ToArray()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_ReportOnlyBindingDiagnostics_When_ThenTakesAnUnrecognizedFactory(bool peReference)
    {
        // arrange
        var library = new CompilationTest(Library, "Library").Run();
        var reference = peReference ? library.EmitReference() : library.Output.ToMetadataReference();
        const string source = """
            using Foam;
            using Lib;

            [Step] public sealed partial record Compose(int Value)
            {
                private IStep<int> Execute() => Flow.Ok(Value).Then(Maker.Make);
            }
            """;
        var group = new CompilationTest(source, reference: reference);
        var lambda = new CompilationTest(
            source.Replace("Maker.Make", "n => Maker.Make(n)", StringComparison.Ordinal),
            reference: reference);

        // act
        var groupDiagnostics = await group.Run().AnalyzeAsync();
        var lambdaDiagnostics = await lambda.Run().AnalyzeAsync();

        // assert
        Assert.Equal(["FOAM206", "FOAM210"], groupDiagnostics.Select(issue => issue.Id));
        Assert.Equal(["FOAM206", "FOAM212"], lambdaDiagnostics.Select(issue => issue.Id));
    }

    private static async Task<Diagnostic[][]> AnalyzeDelegatesAsync(
        RunResult library,
        string member,
        string methodGroup,
        string lambda)
    {
        var diagnostics = new List<Diagnostic[]>();
        foreach (var reference in new[] { library.Output.ToMetadataReference(), library.EmitReference() })
        {
            foreach (var expression in new[] { methodGroup, lambda })
            {
                var declaration = member.Contains('$')
                    ? member.Replace("$", expression, StringComparison.Ordinal)
                    : $"{member} Create(Client client) {{ {member} f = {expression}; return f; }}";
                var run = new CompilationTest(
                    $$"""
                    using System;
                    using Foam;
                    using Lib;
                    using static Lib.Clients_WriteExtensions;

                    public sealed class Consumer
                    {
                        private delegate IStep<int> Handler(int n);
                        {{declaration}}
                    }
                    """,
                    reference: reference).Run();
                run.AssertValid();
                diagnostics.Add(await run.AnalyzeAsync());
            }
        }
        return [.. diagnostics];
    }
}
