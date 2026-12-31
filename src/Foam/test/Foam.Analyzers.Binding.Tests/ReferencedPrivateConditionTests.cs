using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Tests;

public sealed partial class ReferencedPrivateConditionTests
{
    private const string Imports = """
        using Foam;
        using Shop;
        using static Foam.Flow;
        namespace App;

        """;

    private const string Checked = """
        public static partial class S
        {
            [Step] public sealed partial record Checked(int Id)
            {
                private IStep<Client> Execute()
                    => from client in new Clients.Find(Id)
                       where Clients.Check(client)
                       select client;
            }
        }

        """;

    [Theory]
    [InlineData(false, "public")]
    [InlineData(true, "public")]
    [InlineData(false, "private")]
    [InlineData(true, "private")]
    [InlineData(false, "internal")]
    [InlineData(true, "internal")]
    public async Task Link_Should_RunTheScopedDelete_When_TheImportedCheckProvesTheInput(
        bool metadata,
        string accessibility)
    {
        // arrange
        var library = Library(accessibility);
        var test = Caller(
            Reference(library, metadata),
            """
            from client in new Clients.Find(Id)
            where Clients.Check(client)
            select Ops.Write(Clients.Change.Delete(client))
            """,
            withImplementationOutput: true);
        test.Add(
            """
            using System.Threading.Tasks;
            using Foam;
            namespace App;
            public static class Probe
            {
                public static async Task<string> ExecuteAsync()
                    => (await new StepExecutor().ExecuteAsync(new Run(7))).Value;
            }
            """,
            "Probe.cs");

        // act
        var run = test.Run();
        run.AssertValid();
        var issues = await run.AnalyzeAsync();
        var context = new AssemblyLoadContext(nameof(ReferencedPrivateConditionTests), isCollectible: true);
        string value;
        try
        {
            Load(library, context);
            var probe = Load(run, context).GetType("App.Probe", throwOnError: true)!;
            value = await (Task<string>)probe.GetMethod("ExecuteAsync")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }

        // assert
        Assert.Empty(issues);
        Assert.Equal("deleted 7", value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_SuggestTheCheck_When_TheScopedDeleteHasNoPrivateProof(bool metadata)
    {
        // arrange
        var library = Library("private");
        var test = Caller(
            Reference(library, metadata),
            """
            from client in new Clients.Find(Id)
            from result in Ops.Write(Clients.Change.Delete(client))
            select result
            """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal(("FOAM401", "Shop.Clients.Check"), (issue.Id, issue.Properties["foam.candidates"]));
        Assert.DoesNotContain("[Proves<MayDelete>]", issue.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Link_Should_ReportThePrivateBoundary_When_NoUsableCheckEstablishesTheCondition(
        bool metadata,
        bool compound)
    {
        // arrange
        var library = Library("private", withCheck: compound, compound: compound);
        var filter = compound ? "where Clients.Check(client) " : "";
        var test = Caller(
            Reference(library, metadata),
            $"from client in new Clients.Find(Id) {filter}select Ops.Write(Clients.Change.Delete(client))");

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM403", issue.Id);
        Assert.Contains("Only steps of 'Shop.Clients'", issue.GetMessage(), StringComparison.Ordinal);
        Assert.DoesNotContain("[Proves<", issue.GetMessage(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_NotGrantAProof_When_TheEncodedPrivateTypeCannotBeResolved(bool metadata)
    {
        // arrange
        const string encoded = "private:Shop.Clients.MayDelete";
        var library = Library("private");
        var output = library.Output;
        var factories = output
            .SyntaxTrees.Where(tree => tree.ToString().Contains(encoded, StringComparison.Ordinal))
            .ToArray();
        Assert.NotEmpty(factories);
        foreach (var factory in factories)
        {
            var text = factory
                .ToString()
                .Replace(encoded, "private:Shop.Clients.Unavailable", StringComparison.Ordinal);
            output = output.ReplaceSyntaxTree(factory, factory.WithChangedText(SourceText.From(text)));
        }
        var test = Caller(
            Reference(library with { Output = output }, metadata),
            """
            from client in new Clients.Find(Id)
            where Clients.Check(client)
            select Ops.Write(Clients.Change.Delete(client))
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM403", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_ReportFOAM410_When_TheApplicationRunsTheGuardedRecordDirectly(bool metadata)
    {
        // arrange
        var library = Library("private");
        var test = new CompilationTest(
            Imports
                + """
                public static class Probe
                {
                    public static async System.Threading.Tasks.Task ExecuteAsync(IStepExecutor executor)
                        => await executor.ExecuteAsync(Clients.Commit(new Client(7)));
                }
                """,
            reference: Reference(library, metadata));

        // act
        var run = test.Run();
        var issue = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal(
            ("FOAM410", "Client", "Shop.Clients.MayDelete"),
            (issue.Id, issue.Properties["foam.input"], issue.Properties["foam.fact"]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_EndTheProof_When_AConsumerReturnsThePrivatelyCheckedValue(bool metadata)
    {
        // arrange
        var reference = Reference(Library("private"), metadata);
        var checkedValue = new CompilationTest(Imports + Checked, reference: reference);
        var forwarded = Caller(reference, "new S.Checked(Id).Then(client => Ops.Write(Clients.Change.Delete(client)))");
        forwarded.Add(Imports + Checked, "Checked.cs");

        // act
        var first = checkedValue.Run();
        var second = forwarded.Run();

        // assert
        first.AssertValid();
        Assert.Empty(FactoryAttributes(first, "Checked"));
        Assert.Equal("FOAM401", Assert.Single(second.GeneratorDiagnostics).Id);
        Assert.Empty(
            second
                .Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_KeepThePublicGuarantee_When_AnOutsideCompositionUsesThePrivateCheck(bool metadata)
    {
        // arrange
        var library = Library("private");
        var test = new CompilationTest(
            Imports
                + """
                public static partial class S
                {
                    [Step] public sealed partial record Run([Ensures<Visible>] Client Client)
                    {
                        private IStep<Unit> Execute() => Clients.CheckPublic(Client).Then(_ => Clients.Check(Client));
                    }
                }
                """,
            reference: Reference(library, metadata));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(["Foam.EnsuresAttribute<Shop.Visible>"], FactoryAttributes(run, "Run"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_GrantThePrivateProofOnlyInTheTrueBranch_When_TheCheckReturnsBool(bool metadata)
    {
        // arrange
        var reference = Reference(Library("private"), metadata);
        const string start = "from client in new Clients.Find(Id) from answer in Clients.Answer(client) ";
        const string delete = "Ops.Write(Clients.Change.Delete(client))";

        // act
        var good = Caller(
                reference,
                start + $"from result in answer ? (IStep<string>){delete} : Ok(\"denied\") select result")
            .Run();
        var uncheckedAnswer = Caller(reference, start + $"from result in {delete} select result").Run();

        // assert
        good.AssertValid();
        Assert.Equal("FOAM401", Assert.Single(uncheckedAnswer.GeneratorDiagnostics).Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_ImportAnInferredPrivateGuarantee_When_TheCheckingCompositionIsInsideItsGroup(bool metadata)
    {
        // arrange
        var reference = Reference(Library("private", withRecheck: true), metadata);
        var test = Caller(
            reference,
            """
            from client in new Clients.Find(Id)
            where Clients.Recheck(client)
            select Ops.Write(Clients.Change.Delete(client))
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Fact]
    public void Link_Should_EndTheInputProof_When_ACompositionLeavesItsGroupInTheSameProject()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            namespace Shop;

            public record Client(int Id);
            public sealed record ActiveClient(int Id) : Client(Id);

            public static partial class Clients
            {
                private sealed class MayDelete;

                [Step] public sealed partial record Check([Proves<MayDelete>] ActiveClient Client)
                {
                    private void Execute() { }
                }

                public static partial class Change
                {
                    [Step] public sealed partial record Delete([Requires<MayDelete>] Client Client)
                    {
                        private string Execute() => "deleted " + Client.Id;
                    }
                }
            }

            [Step] public sealed partial record Outside(ActiveClient Client)
            {
                private IStep<Unit> Execute() => Clients.Check(Client);
            }

            [Step] public sealed partial record Run(ActiveClient Client)
            {
                private IStep<string> Execute()
                    => new Outside(Client).Then(_ => Clients.Change.Delete((Client)Client));
            }
            """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM403", issue.Id);
        Assert.Contains(
            "Only steps of 'Shop.Clients' can establish 'MayDelete'",
            issue.GetMessage(),
            StringComparison.Ordinal);
        Assert.DoesNotContain("[Proves<", issue.GetMessage(), StringComparison.Ordinal);
    }

    private static CompilationTest Caller(
        MetadataReference reference,
        string body,
        bool withImplementationOutput = false)
        => new(
            Imports
                + $$"""
                [Step] public sealed partial record Run(int Id)
                {
                    private IStep<string> Execute() => {{body}};
                }
                """,
            reference: reference,
            withImplementationOutput: withImplementationOutput);

    private static RunResult Library(
        string accessibility,
        bool withCheck = true,
        bool compound = false,
        bool withRecheck = false)
    {
        var friend = accessibility == "internal" ? "[assembly: InternalsVisibleTo(\"Consumer\")]" : "";
        var fact = compound ? "Permission<MayDelete>" : "MayDelete";
        var check = withCheck
            ? $$"""
                [Step] public sealed partial record Check([Proves<{{fact}}>] Client Client)
                {
                    private Result<Unit> Execute() => Client.Id > 0 ? Ok() : Error(new Refused());
                }

                [Step] public sealed partial record Answer([Proves<{{fact}}>(When = true)] Client Client)
                {
                    private bool Execute() => Client.Id > 0;
                }
                """
            : "";
        var recheck = withRecheck
            ? """
                [Step] public sealed partial record Recheck(Client Client)
                {
                    private IStep<Unit> Execute() => Clients.Check(Client);
                }
                """
            : "";
        var run = new CompilationTest(
            $$"""
            using System.Runtime.CompilerServices;
            using Foam;
            using static Foam.Flow;
            {{friend}}
            namespace Shop;

            public sealed record Client(int Id);
            public sealed record Refused;
            public sealed class WriteScope;
            public sealed class Visible;
            public sealed class Permission<T>;

            public static partial class Ops
            {
                [Step] public sealed partial record Write<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Provide(Child, new WriteScope());
                }
            }

            public static partial class Clients
            {
                {{accessibility}} sealed class MayDelete;
                {{check}}
                {{recheck}}

                [Step] public sealed partial record Find(int Id)
                {
                    private Client Execute() => new(Id);
                }

                [Step] public sealed partial record CheckPublic([Proves<Visible>] Client Client)
                {
                    private void Execute() { }
                }

                [Step] public sealed partial record Commit([Requires<{{fact}}>] Client Client)
                {
                    private int Execute() => Client.Id;
                }

                [Requires<WriteScope>]
                public static partial class Change
                {
                    [Step] public sealed partial record Delete([Requires<{{fact}}>] Client Client)
                    {
                        private string Execute() => "deleted " + Client.Id;
                    }
                }
            }
            """,
            "Library",
            withImplementationOutput: true).Run();
        run.AssertValid();
        return run;
    }

    private static IEnumerable<string?> FactoryAttributes(RunResult run, string factory)
        => run
            .Output.GetTypeByMetadataName("App.SExtensions")!
            .GetMembers(factory)
            .OfType<IMethodSymbol>()
            .Single()
            .Parameters[0]
            .GetAttributes()
            .Select(static attribute => attribute.ToString());

    private static Assembly Load(RunResult run, AssemblyLoadContext context)
    {
        using var image = new MemoryStream();
        var emitted = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join('\n', emitted.Diagnostics));
        image.Position = 0;
        return context.LoadFromStream(image);
    }

    private static MetadataReference Reference(RunResult library, bool metadata)
        => metadata ? library.EmitReference(metadataOnly: true) : library.Output.ToMetadataReference();
}
