using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed partial class LogicalPlanTests
{
    private const string ContinuationDeclarations = """
        using Foam;
        namespace App;

        public record Gone;
        public interface IEarlier { }
        public interface IStore { }
        public interface ICleanup { }

        [Step] public partial record Earlier
        {
            private Result<int> Execute(IEarlier service) => Flow.Ok(0);
        }

        [Step] public partial record Read(int Value)
        {
            private Result<int> Execute(IStore store, [Scoped] int? resource, StepContext context) => Flow.Ok(Value);
        }

        [Step] public partial record Release
        {
            private Result<Unit> Execute(ICleanup service) => Flow.Ok();
        }

        """;

    [Fact]
    public void Generate_Should_MatchRuntimeDependencyKeys_When_NullableAnnotationsDiffer()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            namespace App;

            public interface IRepo<T> { }
            public sealed class Repo : IRepo<string> { }

            [Step] public partial record First
            {
                private Result<int> Execute(IRepo<string> repo) => Flow.Ok(0);
            }

            [Step] public partial record Second
            {
                private Result<int> Execute(IRepo<string?> repo, IRepo<int?> values, int? service,
                    [Scoped] int? resource, [Scoped] IRepo<string?>? scopedRepo) => Flow.Ok(resource ?? -1);
            }

            [Step] public partial record Caller
            {
                private IStep<int> Execute() => new First().Then(_ => Flow.Provide<int, IRepo<string>>(
                    Flow.Provide(new Second(), 42), new Repo()));
            }
            """);

        // act
        var plan = ReadDependencyNodes(test);

        // assert
        const string repo = "global::App.IRepo<global::System.String>";
        AssertStringRepoKey(Assert.Single(plan.GetCall("First").Contract.Services));
        var second = plan.GetCall("Second");
        Assert.Collection(second.Contract.Services,
            key =>
            {
                Assert.Equal("App.IRepo`1", key.GetGenericTypeDefinition().FullName);
                Assert.Equal(typeof(int?), Assert.Single(key.GenericTypeArguments));
            },
            AssertStringRepoKey,
            key => Assert.Equal(typeof(int?), key));
        Assert.Equal([repo, "global::System.Int32"], second.Contract.OptionalResources);
        Assert.Collection(second.ProvisionKeys, AssertStringRepoKey,
            key => Assert.Equal(typeof(int), key));
        var caller = plan.GetCall("Caller").Contract;
        Assert.Empty(caller.Services);
        Assert.Empty(caller.OptionalResources);
    }

    [Fact]
    public void Generate_Should_MatchRuntimeProvisionKeys_When_AContinuationInfersTheResourceType()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            namespace App;

            public interface IRepo<T> { }
            public sealed class Repo : IRepo<string?> { }

            [Step] public partial record Open
            {
                private Result<IRepo<string?>> Execute() => Flow.Ok<IRepo<string?>>(new Repo());
            }

            [Step] public partial record Read
            {
                private Result<int> Execute([Scoped] IRepo<string?>? repo) => Flow.Ok(repo is null ? -1 : 42);
            }

            [Step] public partial record Caller
            {
                private IStep<int> Execute() => new Open().Then(repo => Flow.Provide(new Read(), repo));
            }
            """);

        // act
        var plan = ReadDependencyNodes(test);

        // assert
        var read = plan.GetCall("Read");
        AssertStringRepoKey(Assert.Single(read.ProvisionKeys));
        Assert.Equal(["global::App.IRepo<global::System.String>"], read.Contract.OptionalResources);
        Assert.Empty(plan.GetCall("Caller").Contract.OptionalResources);
    }

    [Fact]
    public void Generate_Should_NameTheProvidedResource_When_ItsTypeIsUnknown()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using static Foam.Flow;
            namespace App;

            [Step] public partial record Read
            {
                private Result<int> Execute() => Ok(42);
            }

            [Step] public partial record Caller
            {
                private IStep<int> Execute() => Provide(new Read(), missing);
            }
            """);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics, issue => issue.Id == "FOAM509");
        Assert.Equal("'App.Caller' supplies resource 'missing' with no known type. "
            + "'Provide(new Read(), missing)' does not expose a concrete scoped resource type. Pass a value with the concrete resource type. Do not use dynamic for the resource. "
            + "See https://chillicream.com/docs/foam/diagnostics/foam509 or docs/diagnostics/foam509.md in the Foam package.",
            diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("Flow.Ok(Id)", "new { Id }", new[] { "FOAM509" })]
    [InlineData("S.Read()", "new { Id }", new[] { "FOAM509" })]
    [InlineData("new S.Read()", "new { Id }", new[] { "FOAM509" })]
    [InlineData("Flow.Ok(Id)", "new { Id }", new[] { "FOAM509" }, "Flow.Ok(0).Then(_ => $provide)")]
    [InlineData("Flow.Ok(Id)", "new ProjectScope(Id)", new string[0])]
    public async Task Generate_Should_ReportOnlyTheResourceError_When_ProvideCannotNameTheResource(
        string child, string resource, string[] expectedIds, string composition = "$provide")
    {
        // arrange
        var call = $"Flow.Provide({child}, {resource})";
        var expression = composition.Replace("$provide", call, StringComparison.Ordinal);
        var test = new CompilationTest($$"""
            using Foam;
            namespace App;

            public sealed record ProjectScope(int Id);

            public static partial class S
            {
                [Step] public sealed partial record Read
                {
                    private Result<int> Execute() => Flow.Ok(42);
                }
            }

            [Step] public sealed partial record Caller(int Id)
            {
                private IStep<int> Execute() => {{expression}};
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal(expectedIds, diagnostics.Select(static issue => issue.Id));
        var text = run.Input.SyntaxTrees.Single().GetText(TestContext.Current.CancellationToken);
        Assert.All(diagnostics, issue => Assert.Equal(call, text.ToString(issue.Location.SourceSpan)));
        if (expectedIds.Length == 0)
        {
            run.AssertValid();
        }
    }

    [Fact]
    public void Generate_Should_RecordProvisionKeys_When_AWrapperProvidesAResource()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            namespace App;

            [Step] public partial record ProvideValue(IStep<int> Next)
            {
                private IStep<int> Execute() => Flow.Provide(Next, 42);
            }

            [Step] public partial record Read
            {
                private Result<int> Execute([Scoped] int? resource) => Flow.Ok(resource ?? -1);
            }

            [Step] public partial record Caller
            {
                private IStep<int> Execute() => new ProvideValue(new Read());
            }
            """);

        // act
        var plan = ReadDependencyNodes(test);

        // assert
        Assert.Equal(["global::System.Int32"], plan.GetCall("ProvideValue").Contract.ProvidesResources);
    }

    [Fact]
    public void Generate_Should_KeepAnExactProvisionKey_When_TheProvidedTypeIsNullable()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            namespace App;

            [Step] public partial record Read
            {
                private Result<int> Execute([Scoped] int? resource) => Flow.Ok(resource ?? -1);
            }

            [Step] public partial record Caller
            {
                #pragma warning disable CS8714
                private IStep<int> Execute() => Flow.Provide<int, int?>(new Read(), 42);
                #pragma warning restore CS8714
            }
            """);

        // act
        AddDependencyCaller(test, "new Caller()");
        var run = test.Run();

        // assert
        run.AssertValid();
        var plan = ReadDependencyNodes(run);
        Assert.Equal(typeof(int?), Assert.Single(plan.GetCall("Read").ProvisionKeys));
        Assert.Equal(["global::System.Int32"], plan.GetCall("Caller").Contract.OptionalResources);
    }

    // Use the struct check to keep a terminal Fail in the plan without a success path.
    [Theory]
    [InlineData(
        "new Earlier().Then<int, Result<Unit>>(_ => Flow.Error(new Gone())).Then(_ => new Read(0))",
        "unsupported Finally")]
    [InlineData(
        "from x in new Earlier().Then<int, Result<Unit>>(_ => Flow.Error(new Gone())) from y in new Read(0) select y",
        "unsupported Sequence/Query")]
    public void Generate_Should_RejectThePlan_When_AContinuationCannotRun(string work, string reason)
    {
        // arrange
        var test = new CompilationTest(ContinuationDeclarations + $$"""
            [Step] public partial record Caller
            {
                private IStep<int> Execute() => ({{work}}).Finally(new Release());
            }
            """);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.StartsWith("'App.Caller' cannot compose '", diagnostic.GetMessage(), StringComparison.Ordinal);
        Assert.Equal(reason, diagnostic.Properties["foam.planNodeRejection"]);
        Assert.DoesNotContain(run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Generate_Should_IncludePossibleDependencies_When_OneSourcePathCanSucceed()
    {
        // arrange
        var test = new CompilationTest(
            ContinuationDeclarations
                + """
                [Step] public partial record Caller(bool ShouldFail)
                {
                    private IStep<int> Execute() => (ShouldFail
                        ? new Earlier().Then<int, Result<Unit>>(_ => Flow.Error(new Gone()))
                        : Flow.Ok()).Then(_ => new Read(1)).Finally(new Release());
                }
                """);

        // act
        var plan = ReadDependencyNodes(test, "new Caller(false)");

        // assert
        var caller = plan.GetCall("Caller").Contract;
        Assert.Empty(caller.Services);
        Assert.All(plan.GetCalls("Release"), release =>
            Assert.Equal("App.ICleanup", Assert.Single(release.Contract.Services).FullName));
        Assert.All(plan.GetCalls("Earlier"), earlier =>
            Assert.Equal("App.IEarlier", Assert.Single(earlier.Contract.Services).FullName));
        Assert.Equal(["global::System.Int32"], caller.OptionalResources);
        Assert.True(caller.HasCompleteServices);
        var reads = plan.GetCalls("Read").ToArray();
        Assert.NotEmpty(reads);
        Assert.All(reads, read =>
        {
            Assert.Equal("App.IStore", Assert.Single(read.Contract.Services).FullName);
            Assert.Equal(["global::System.Int32"], read.Contract.OptionalResources);
            Assert.False(read.Contract.HasCompleteServices);
        });
    }

    private static void AssertStringRepoKey(Type key)
    {
        Assert.Equal("App.IRepo`1", key.GetGenericTypeDefinition().FullName);
        Assert.Equal(typeof(string), Assert.Single(key.GenericTypeArguments));
    }

    private static DependencyVisitor ReadDependencyNodes(CompilationTest test, string step = "new Caller()")
    {
        AddDependencyCaller(test, step);
        return ReadDependencyNodes(test.Run());
    }

    private static void AddDependencyCaller(CompilationTest test, string step)
    {
        // A composition's aggregate contract is exposed on its caller's call node, not its own root.
        test.Add($$"""
            using Foam;
            namespace App;

            [Step] public partial record Outer
            {
                private IStep<int> Execute() => {{step}};
            }
            """, "Outer.cs");
    }

    private static DependencyVisitor ReadDependencyNodes(RunResult run)
    {
        var visitor = new DependencyVisitor();
        visitor.Visit(ReadPlan(run, "App.Outer"));
        return visitor;
    }

    private sealed class DependencyVisitor : PlanVisitor
    {
        private readonly List<(string Name, CallContract? Contract, Type[] ProvisionKeys)> _calls = [];
        private readonly List<Type> _provisionKeys = [];

        public (CallContract Contract, Type[] ProvisionKeys) GetCall(string name) => Assert.Single(GetCalls(name));

        public IEnumerable<(CallContract Contract, Type[] ProvisionKeys)> GetCalls(string name)
            => _calls.Where(call => call.Name == name)
                .Select(call => (Assert.IsType<CallContract>(call.Contract), call.ProvisionKeys));

        protected override PlanNode VisitCall<TRoot, TStep, TResult>(
            CallNode<TRoot, TStep, TResult> node)
        {
            _calls.Add((typeof(TStep).Name, node.Contract, _provisionKeys.ToArray()));
            return base.VisitCall(node);
        }

        protected override PlanNode VisitProvide<TRoot, TResource, TResult>(
            ProvideNode<TRoot, TResource, TResult> node)
        {
            Visit(node.Resource);
            _provisionKeys.Add(typeof(TResource));
            Visit(node.Body);
            _provisionKeys.RemoveAt(_provisionKeys.Count - 1);
            return node;
        }
    }
}
