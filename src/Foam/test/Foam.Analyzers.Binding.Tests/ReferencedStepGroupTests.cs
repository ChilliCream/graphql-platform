using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class ReferencedStepGroupTests
{
    private const string Library = """
        using Foam;
        using static Foam.Flow;
        namespace Lib;

        public sealed record Missing;
        public sealed record Client(int Id);
        public sealed class WriteScope;
        public sealed class MayDelete;
        public sealed class FactoryFact;

        public static class Commands
        {
            [Requires<WriteScope>, StepContract([], [], [], [], true)]
            public sealed record Remove(IStep<int> Body, [Requires<MayDelete>] Client Client) : IStep<int>
            {
                private static readonly Plan<Remove, int> s_plan = new(
                    PlanNode.CallAsync<Remove, IStep<int>, int>(static (ref step, _) => step.Body,
                        contract: new() { DispatchedChildInput = 0 }));

                IPlan<int> IStep<int>.Plan => s_plan;
            }
        }

        public static class CommandsExtensions
        {
            extension(Commands)
            {
                [StepFactory]
                public static Commands.Remove Remove(IStep<int> body, Client client) => new(body, client);
            }
        }

        [Requires<FactoryFact>]
        public static class CommandsStepExtensions
        {
            [StepFactory]
            public static Commands.Remove Remove(this IStep<int> body, Client client) => new(body, client);
        }

        public static partial class ClientsStepExtensions
        {
            [StepFactory]
            public static Clients.Accept Accept(this IStep<Unit> body, [Ensures<MayDelete>] Client client)
                => new(client);
        }

        public static partial class Clients
        {
            [Step] public readonly partial record struct Find(int Id)
            {
                private Result<Client> Execute() => Id > 0 ? Ok(new Client(Id)) : Error(new Missing());
            }

            [Step] public readonly partial record struct Hold<T>(T Value)
            {
                private T Execute() => Value;
            }

            [Step] public sealed partial record Observe<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => Next;
            }

            [Step] public sealed partial record Check([Ensures<MayDelete>] Client Client)
            {
                private static bool Allowed([Proves<MayDelete>] Client client) => client.Id > 0;
                private IStep<Unit> Execute() => Allowed(Client) ? Ok() : Error(new Missing());
            }

            [Step] public sealed partial record Accept(Client Client)
            {
                private void Execute() { }
            }

            [Step] public sealed partial record Commit([Requires<MayDelete>] Client Client)
            {
                private int Execute() => Client.Id;
            }

            public static partial class Unscoped
            {
                [Step] public sealed partial record Save<T>([Requires<MayDelete>] T Value)
                {
                    private int Execute() => 1;
                }
            }

            [Requires<WriteScope>]
            public static partial class Write
            {
                [Step] public readonly partial record struct Delete([Requires<MayDelete>] Client Client)
                {
                    private int Execute() => Client.Id;
                }
            }
        }
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_ImportTheRecordContract_When_AGroupedStepIsCalledAcrossAssemblies(bool metadata)
    {
        // arrange
        var library = new CompilationTest(Library, "Library").Run();
        library.AssertValid();
        var reference = Reference(library, metadata);
        (string Directives, string Body)[] calls =
        [
            ("using Lib;", "Clients.Find(Id)"),
            ("using static Lib.ClientsExtensions;", "Find(Id)"),
            ("global using static Lib.ClientsExtensions;", "Find(Id)"),
            ("using Lib;", "Clients.Find(Id).Observe()"),
            ("using Lib;", "new Clients.Find(Id)")
        ];

        // act and assert
        foreach (var (directives, body) in calls)
        {
            var run = Consumer(reference, directives, body, "Lib.Client").Run();
            run.AssertValid();
            Assert.Equal(["Lib.Missing"], ErrorCases(run));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_ImportTheGroupAcrossAnExternAlias_When_TheReferenceHasNoGlobalAlias(bool metadata)
    {
        // arrange
        var library = new CompilationTest(Library, "Library").Run();
        library.AssertValid();
        var reference = Reference(library, metadata).WithAliases(["Library"]);
        const string source = """
            extern alias Library;
            using Library::Lib;
            """;

        // act
        var run = Consumer(reference, source, "Clients.Find(Id)", "Client", client: "Client").Run();

        // assert
        run.AssertValid();
        Assert.Equal(["Lib.Missing"], ErrorCases(run));
    }

    [Theory]
    [InlineData(false, "Clients.Check(Client).Then(_ => Clients.Write.Delete(Client))", "FOAM501")]
    [InlineData(true, "Clients.Check(Client).Then(_ => Clients.Write.Delete(Client))", "FOAM501")]
    [InlineData(false, "Provide(Clients.Write.Delete(Client), new WriteScope())", "FOAM401")]
    [InlineData(true, "Provide(Clients.Write.Delete(Client), new WriteScope())", "FOAM401")]
    [InlineData(
        false,
        "Provide(Clients.Check(Client).Then(_ => Clients.Write.Delete(Client)), new WriteScope())",
        null)]
    [InlineData(true, "Provide(Clients.Check(Client).Then(_ => Clients.Write.Delete(Client)), new WriteScope())", null)]
    [InlineData(
        false,
        "Provide(Clients.Check(Client).Then(_ => new Clients.Write.Delete(Client)), new WriteScope())",
        null)]
    [InlineData(
        true,
        "Provide(Clients.Check(Client).Then(_ => new Clients.Write.Delete(Client)), new WriteScope())",
        null)]
    public void Link_Should_EnforceTheImportedScopeAndInputFact_When_AGroupedStepRequiresBoth(
        bool metadata,
        string body,
        string? expected)
    {
        // arrange
        var library = new CompilationTest(Library, "Library").Run();
        library.AssertValid();
        var test = Consumer(Reference(library, metadata), "using Lib;", body, "int");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(expected is null ? [] : [expected], run.GeneratorDiagnostics.Select(issue => issue.Id));
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(issue => issue.Severity == DiagnosticSeverity.Error));
    }

    [Theory]
    [InlineData(false, "Clients.Commit(new Client(7))", "Client")]
    [InlineData(true, "Clients.Commit(new Client(7))", "Client")]
    [InlineData(false, "Clients.Unscoped.Save(new Client(7))", "Value")]
    [InlineData(true, "Clients.Unscoped.Save(new Client(7))", "Value")]
    public async Task Analyze_Should_ReportFOAM410_When_TheApplicationRunsAReferencedGuardedStep(
        bool metadata,
        string call,
        string input)
    {
        // arrange
        var library = new CompilationTest(Library, "Library").Run();
        library.AssertValid();
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Lib;
            namespace App;
            public static class Caller
            {
                public static async System.Threading.Tasks.Task Run(IStepExecutor executor)
                    => await executor.ExecuteAsync({{call}});
            }
            """,
            reference: Reference(library, metadata));

        // act
        var run = test.Run();
        var diagnostic = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal(
            ("FOAM410", input, "Lib.MayDelete"),
            (diagnostic.Id, diagnostic.Properties["foam.input"], diagnostic.Properties["foam.fact"]));
    }

    [Theory]
    [InlineData(false, "Clients.Commit(Client)")]
    [InlineData(true, "Clients.Commit(Client)")]
    [InlineData(false, "Clients.Unscoped.Save(Client)")]
    [InlineData(true, "Clients.Unscoped.Save(Client)")]
    public void Link_Should_EnforceTheRecordInputFact_When_AReferencedGuardedStepIsComposed(bool metadata, string call)
    {
        // arrange
        var library = new CompilationTest(Library, "Library").Run();
        library.AssertValid();
        var reference = Reference(library, metadata);

        // act
        var missing = Consumer(reference, "using Lib;", call, "int").Run();
        var checkedCall = Consumer(reference, "using Lib;", $"Clients.Check(Client).Then(_ => {call})", "int").Run();

        // assert
        Assert.Equal("FOAM401", Assert.Single(missing.GeneratorDiagnostics).Id);
        checkedCall.AssertValid();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_UseTheRecordRequirements_When_AnotherFactoryReturnsTheGroupedStep(bool metadata)
    {
        // arrange
        var library = new CompilationTest(Library, "Library").Run();
        library.AssertValid();
        var reference = Reference(library, metadata);
        const string body = "Clients.Check(Client).Then(_ => Ok(Client.Id).Remove(Client))";

        // act
        var missing = Consumer(reference, "using Lib;", body, "int").Run();
        var covered = Consumer(reference, "using Lib;", $"Provide({body}, new WriteScope())", "int").Run();

        // assert
        Assert.Equal("FOAM501", Assert.Single(missing.GeneratorDiagnostics).Id);
        covered.AssertValid();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_IgnoreTheGuarantee_When_AnAuthoredFactoryClaimsItForAGeneratedStep(bool metadata)
    {
        // arrange
        var library = new CompilationTest(Library, "Library").Run();
        library.AssertValid();
        var test = Consumer(
            Reference(library, metadata),
            "using Lib;",
            "Ok().Accept(Client).Then(_ => Clients.Commit(Client))",
            "int");

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM401", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Theory]
    [InlineData(false, false, "FOAM405")]
    [InlineData(true, false, "FOAM405")]
    [InlineData(false, true, "FOAM405")]
    [InlineData(true, true, "FOAM405")]
    [InlineData(false, false, "FOAM408")]
    [InlineData(true, false, "FOAM408")]
    [InlineData(false, true, "FOAM408")]
    [InlineData(true, true, "FOAM408")]
    public void Link_Should_NotGrantAnInputProof_When_TheReferencedStepDeclarationIsRejected(
        bool metadata,
        bool privateFact,
        string rejected)
    {
        // arrange
        var accessibility = privateFact ? "private" : "public";
        var (signature, execute, call) =
            rejected == "FOAM405"
                ? ("", "IStep<bool> Execute() => Ok(true)", "Clients.Bad(client)")
                : ("<T>", "T Execute() => Value", "Clients.Bad<bool>(client, true)");
        var extra = rejected == "FOAM405" ? "" : ", T Value";
        var library = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            namespace Lib;
            public sealed record Client(int Id);
            public static partial class Clients
            {
                {{accessibility}} sealed class MayDelete;

                [Step] public sealed partial record Bad{{signature}}(
                    [Proves<MayDelete>(When = true)] Client Client{{extra}})
                {
                    private {{execute}};
                }

                [Step] public sealed partial record Commit([Requires<MayDelete>] Client Client)
                {
                    private int Execute() => Client.Id;
                }
            }
            """,
            "Library");
        library.SetOptions(
            library.Compilation.Options.WithSpecificDiagnosticOptions([new(rejected, ReportDiagnostic.Warn)]));
        var producer = library.Run();
        var test = Consumer(
            Reference(producer, metadata),
            "using Lib;",
            $"from client in Ok(Client) from allowed in {call} "
                + "from result in allowed ? (IStep<int>)Clients.Commit(client) : Ok(0) select result",
            "int");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(rejected, Assert.Single(producer.GeneratorDiagnostics).Id);
        Assert.Contains(Assert.Single(run.GeneratorDiagnostics).Id, new[] { "FOAM401", "FOAM403" });
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(issue => issue.Severity == DiagnosticSeverity.Error));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_CheckOnlyPositionalConditions_When_AReferencedRecordHasNoFactory(bool guarded)
    {
        // arrange
        var requires = guarded ? "[Requires<PositionalFact>]" : "";
        var library = new CompilationTest(
            $$"""
            using Foam;
            namespace Lib;
            public sealed class PositionalFact;
            public sealed class AuthoredFact;
            public static class Clients
            {
                [Step, StepContract]
                public sealed record Delete({{requires}} int Value) : IStep<int>
                {
                    private static readonly Plan<Delete, int> s_plan = new(
                        PlanNode.LeafAsync<Delete, int>(static (ref step, _) => new(Flow.Ok(step.Value)),
                            CallContract.Empty, []));
                    public Delete([Requires<AuthoredFact>] string other) : this(other.Length) { }
                    IPlan<int> IStep<int>.Plan => s_plan;
                }
            }
            """,
            "Library").Compilation;
        using var image = new MemoryStream();
        var emit = library.Emit(
            image,
            options: new Microsoft.CodeAnalysis.Emit.EmitOptions(metadataOnly: true),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join('\n', emit.Diagnostics));
        var test = new CompilationTest(
            """
            using Foam;
            using Lib;
            public static class Caller
            {
                public static async System.Threading.Tasks.Task Run(IStepExecutor executor)
                    => await executor.ExecuteAsync(new Clients.Delete(7));
            }
            """,
            reference: MetadataReference.CreateFromImage(image.ToArray()));

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal(
            guarded ? [("FOAM410", "Lib.PositionalFact")] : [],
            issues.Select(issue => (issue.Id, issue.Properties["foam.fact"])));
    }

    [Theory]
    [InlineData(false, "Then")]
    [InlineData(true, "Then")]
    [InlineData(false, "Do")]
    [InlineData(true, "Do")]
    public async Task Link_Should_ReportFOAM206_When_AReferencedGenericStepIsUsedAsAQualifiedMethodGroup(
        bool metadata,
        string operation)
    {
        // arrange
        var library = new CompilationTest(Library, "Library").Run();
        library.AssertValid();
        var test = Consumer(Reference(library, metadata), "using Lib;", $"Ok(Id).{operation}(Clients.Hold)", "int");

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues);
        var site = issue
            .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(issue.Location.SourceSpan);
        Assert.Equal(("FOAM206", "Clients.Hold"), (issue.Id, site));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_ReportAFactoryBindingError_When_TheReferencedMemberBindsToAType(bool metadata)
    {
        // arrange
        var library = new CompilationTest(Library, "Library").Run();
        library.AssertValid();
        var test = Consumer(Reference(library, metadata), "using Lib;", "Ok(Id).Then(Clients.Hold<int>)", "int");

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal("FOAM206", Assert.Single(issues).Id);
        Assert.Equal(
            ["CS0119"],
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error)
                .Select(static issue => issue.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_RunThePlan_When_AReferencedGenericGroupedStepIsCalledWithInferredArguments(
        bool metadata)
    {
        // arrange
        var library = new CompilationTest(Library, "Library", withImplementationOutput: true).Run();
        library.AssertValid();
        var test = Consumer(
            Reference(library, metadata),
            "using Lib;",
            "Clients.Hold(Id).Then(x => Clients.Hold(x))",
            "int",
            withImplementationOutput: true);
        test.Add(
            """
            using System.Threading.Tasks;
            using Foam;
            using Lib;
            namespace App;
            public static class Probe
            {
                public static async Task<int> ExecuteAsync()
                    => (await new StepExecutor().ExecuteAsync(new Run(7, new Client(7)))).Value;
            }
            """,
            "Probe.cs");

        // act
        var run = test.Run();
        run.AssertValid();
        var issues = await run.AnalyzeAsync();
        var context = new AssemblyLoadContext(nameof(ReferencedStepGroupTests), isCollectible: true);
        int value;
        try
        {
            Load(library, context);
            var probe = Load(run, context).GetType("App.Probe", throwOnError: true)!;
            value = await (Task<int>)probe.GetMethod("ExecuteAsync")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }

        // assert
        Assert.Empty(issues);
        Assert.Equal(7, value);
    }

    [Theory]
    [InlineData(false, "Hold<int>(Id)", false, false, null)]
    [InlineData(true, "Hold<int>(Id)", false, false, null)]
    [InlineData(false, "Hold(Id)", false, false, null)]
    [InlineData(true, "Hold(Id)", false, false, null)]
    [InlineData(false, "Hold<long>(Id).Map(value => (int)value)", true, false, null)]
    [InlineData(true, "Hold<long>(Id).Map(value => (int)value)", true, false, null)]
    [InlineData(false, "Hold(Id)", true, false, "Lib.IntFailure")]
    [InlineData(true, "Hold(Id)", true, false, "Lib.IntFailure")]
    [InlineData(false, "Hold(Id)", false, true, null)]
    [InlineData(true, "Hold(Id)", false, true, null)]
    public void Link_Should_SelectTheImportedOverload_When_AGroupedFactoryIsCalledByName(
        bool metadata,
        string call,
        bool overloaded,
        bool alias,
        string? error)
    {
        // arrange
        var test = ImportedGroupConsumer(metadata, call, overloaded, alias);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(error is null ? [] : [error], ErrorCases(run) ?? []);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_SelectTheImportedOverload_When_AProjectStepHasTheSameName(bool metadata)
    {
        // arrange
        var test = ImportedGroupConsumer(metadata, "Num(Id)", additionalUsing: "using static App.NumbersExtensions;");
        test.Add(
            """
            using Foam;
            using static Foam.Flow;
            namespace App;

            public sealed record LocalFailure;
            public static partial class Numbers
            {
                [Step] public sealed partial record Num(string Value)
                {
                    private Result<int> Execute() => Error(new LocalFailure());
                }
            }
            """,
            "Num.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(["Lib.IntFailure"], ErrorCases(run));
    }

    [Theory]
    [InlineData(false, false, "CanWrite", true)]
    [InlineData(true, false, "CanWrite", true)]
    [InlineData(false, false, "CanRead", false)]
    [InlineData(true, false, "CanRead", false)]
    [InlineData(false, true, "CanWrite", true)]
    [InlineData(true, true, "CanWrite", true)]
    [InlineData(false, true, "CanRead", false)]
    [InlineData(true, true, "CanRead", false)]
    public void Link_Should_UseTheConstructedCondition_When_AnImportedGenericFactoryProvesAnInput(
        bool metadata,
        bool alias,
        string proof,
        bool expected)
    {
        // arrange
        var test = ImportedGroupConsumer(
            metadata,
            $"Ok(Client).Do(client => Check<{proof}>(client)).Then(client => Apply<CanWrite>(client))",
            alias: alias);

        // act
        var run = test.Run();

        // assert
        if (expected)
        {
            run.AssertValid();
        }
        else
        {
            var issue = Assert.Single(run.GeneratorDiagnostics);
            var fact = alias ? "Remote::Lib.CanWrite" : "global::Lib.CanWrite";
            Assert.Equal(("FOAM401", fact), (issue.Id, issue.Properties["foam.fact"]));
        }
    }

    private static CompilationTest ImportedGroupConsumer(
        bool metadata,
        string body,
        bool overloaded = false,
        bool alias = false,
        string additionalUsing = "")
    {
        var overload = overloaded
            ? """
                [Step] public sealed partial record Hold(int Value)
                {
                    private Result<int> Execute() => Error(new IntFailure());
                }
                """
            : "";
        var library = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            namespace Lib;

            public sealed record Client(int Id);
            public sealed record IntFailure;
            public sealed class CanRead;
            public sealed class CanWrite;

            public static partial class G
            {
                [Step] public sealed partial record Hold<T>(T Value)
                {
                    private T Execute() => Value;
                }
                {{overload}}

                [Step] public sealed partial record Num(int Value)
                {
                    private Result<int> Execute() => Error(new IntFailure());
                }

                [Step] public sealed partial record Check<TCondition>([Proves(nameof(TCondition))] Client Client)
                {
                    private void Execute() { }
                }

                [Step] public sealed partial record Apply<TCondition>([Requires(nameof(TCondition))] Client Client)
                {
                    private int Execute() => Client.Id;
                }
            }
            """,
            "Library").Run();
        library.AssertValid();
        var reference = Reference(library, metadata);
        if (alias)
        {
            reference = reference.WithAliases(["Remote"]);
        }

        var directives = alias
            ? "extern alias Remote;\nglobal using static Remote::Lib.GExtensions;\nusing Remote::Lib;"
            : "using static Lib.GExtensions;\nusing Lib;";
        return Consumer(reference, directives + "\n" + additionalUsing, body, "int", "Client");
    }

    private static Assembly Load(RunResult run, AssemblyLoadContext context)
    {
        using var image = new MemoryStream();
        var emit = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        image.Position = 0;
        return context.LoadFromStream(image);
    }

    private static MetadataReference Reference(RunResult library, bool metadata)
        => metadata ? library.EmitReference(metadataOnly: true) : library.Output.ToMetadataReference();

    private static CompilationTest Consumer(
        MetadataReference reference,
        string directives,
        string body,
        string value,
        string client = "Lib.Client",
        bool withImplementationOutput = false)
        => new(
            $$"""
            {{directives}}
            using Foam;
            using static Foam.Flow;
            namespace App;
            [Step] public sealed partial record Run(int Id, {{client}} Client)
            {
                private IStep<{{value}}> Execute() => {{body}};
            }
            """,
            reference: reference,
            withImplementationOutput: withImplementationOutput);

    private static IEnumerable<string>? ErrorCases(RunResult run)
        => run
            .Output.GetTypeByMetadataName("App.Run+Error")
            ?.GetUnionCaseFactories()
            .SelectMany(factory => factory.Parameters)
            .Select(parameter => parameter.Type.ToDisplayString());
}
