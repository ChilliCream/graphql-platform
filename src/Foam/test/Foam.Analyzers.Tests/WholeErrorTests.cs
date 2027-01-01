using System.Runtime.Loader;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class WholeErrorTests
{
    private const string Source = """
        using Foam;
        using static Foam.Flow;
        using static Demo.SExtensions;
        namespace Demo;

        public interface IAbsent;
        public record Missing(int Id) : IAbsent;
        public record Hidden(int Id) : Missing(Id);
        public record Denied;
        public record Offline(bool Retry);
        public record CreateFailed;
        public record Gone;

        public static partial class S
        {
            [Step] public partial record Load(int Id)
            {
                private Result<int> Execute() => Id switch
                {
                    1 => Error(new Hidden(Id)),
                    2 => Error(new Denied()),
                    _ => Error(new Offline(true))
                };
            }

            [Step] public partial record Create(int Id)
            {
                private Result<int> Execute() => Id > 0 ? Ok(Id) : Error(new CreateFailed());
            }
        }
        """;

    [Theory]
    [InlineData("MapError")] // Baseline guard.
    [InlineData("OrElse")]
    public void Fix_Should_UseFluentStyle_When_LocatedInsideWholeErrorOperatorInQuery(string name)
    {
        // arrange
        var token = TestContext.Current.CancellationToken;
        var tree = CSharpSyntaxTree.ParseText(
            $$"""
            partial record Read
            {
                private IStep<int> Execute() => from x in S.A().{{name}}(error => error) select x;
            }
            """,
            cancellationToken: token);
        var site = tree.GetRoot(token)
            .DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Single(call => call.Expression.ToString() == "S.A")
            .GetLocation();
        var fix = new FixSuggestion.KeepValue("S.B()", "value", "S.C(value)", "result");

        // act
        var issue = FoamDiagnosticBuilder
            .Create(Errors.UnexecutedStep, site)
            .What("Cannot compose the expression.")
            .FixWithMessage(fix, "Compose the step: '{0}'.")
            .BuildDiagnostic();

        // assert
        const string expected = "S.B().Then(value => S.C(value))";
        Assert.Equal(expected, issue.Properties["foam.fix"]);
        Assert.Contains($"Compose the step: '{expected}'.", issue.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generate_Should_KeepOnlyEscapingErrors_When_AnArmPassesThroughTheFailure()
    {
        // arrange
        var test = new CompilationTest(
            Source
                + """

                [Step] public partial record Read(int Id)
                {
                    private IStep<int> Execute() => Load(Id).OrElse(error => error switch
                    {
                        Missing m => Create(m.Id),
                        _ => error
                    });
                }
                """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(["CreateFailed", "Denied", "Offline"], ErrorTypes(run.Output));
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_KeepKnownErrors_When_AMapErrorArmHasAnOpenType()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            namespace Demo;

            public sealed record Missing;
            public sealed record Gone;

            [Step] public sealed partial record Load
            {
                private Result<int> Execute() => Error(new Missing());
            }

            [Step] public sealed partial record Read(object? Replacement, bool Known)
            {
                private IStep<int> Execute() => new Load().MapError(error => error switch
                {
                    Missing when Known => new Gone(),
                    _ => Replacement!
                });
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var contract = Assert.Single(
            run.Output.GetTypeByMetadataName("Demo.Read")!.GetAttributes(),
            attribute => attribute.AttributeClass?.Name == "StepContractAttribute");
        Assert.Contains(
            contract.NamedArguments,
            argument => argument.Key == "HasOpenErrors" && argument.Value.Value is true);
        Assert.Equal(
            ["Demo.Gone", "Demo.Missing"],
            contract
                .ConstructorArguments[0]
                .Values.Select(error => Assert.IsType<ITypeSymbol>(error.Value, exactMatch: false).ToDisplayString()));
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("new Token(), _ => new Derived()", "Derived,Root")]
    [InlineData("Key switch { true => new Derived(), false => new Derived() }, _ => new Base()", "Base,Derived")]
    public void Generate_Should_TrackIdentityThroughMappedArmConversions(string arms, string expected)
    {
        var run = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            namespace Demo;

            public record Root;
            public record Base : Root;
            public sealed record Derived : Base;
            public readonly record struct Token
            {
                public static implicit operator Derived(Token _) => Load.Payload;
            }

            [Step] public sealed partial record Load
            {
                public static readonly Derived Payload = new();
                private Result<int> Execute() => Error<Root>(Payload);
            }

            [Step] public sealed partial record Read(bool Key)
            {
                private IStep<int> Execute() => new Load().MapError(error => error switch { _ when Key => {{arms}} });
            }
            """).Run();
        run.AssertValid();
        Assert.Equal(expected.Split(','), ErrorTypes(run.Output));
    }

    [Theory]
    [InlineData("IAbsent _ => new Gone(), _ => error", "Denied,Gone,Offline")]
    [InlineData("(Missing { } or Denied) => new Gone(), _ => error", "Gone,Offline")]
    [InlineData("Missing when Id > 0 => new Gone(), _ => error", "Denied,Gone,Hidden,Offline")]
    [InlineData(
        "Offline { Retry: true } => new Gone(), Offline { Retry: false } => new Gone(), _ => error",
        "Denied,Gone,Hidden,Offline")]
    [InlineData("Missing => new Gone(), _ => default!", "Gone")]
    [InlineData("Missing => new Gone(), _ => (default!)", "Gone")]
    [InlineData("Missing => new Gone(), _ => Id > 0 ? new() : default!", "Gone")]
    [InlineData("Missing => error, _ => new Gone()", "Gone,Hidden")]
    [InlineData("Missing => error switch { Missing => error, _ => new Gone() }, _ => new Gone()", "Gone,Hidden")]
    public void Generate_Should_TrackMatchingAndCoverageSeparately_When_MappingErrors(string arms, string errors)
    {
        // arrange
        var test = new CompilationTest(
            Source
                + $$"""

                [Step] public partial record Read(int Id)
                {
                    private IStep<int> Execute() => Load(Id).MapError(error => (error switch { {{arms}} }));
                }
                """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(errors.Split(','), ErrorTypes(run.Output));
    }

    [Fact]
    public void Generate_Should_RefreshCoverage_When_AnErrorBaseChangesInAnotherFile()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            namespace Demo;
            [Step] public partial record Load
            {
                private Result<int> Execute() => Error(new Derived());
            }
            [Step] public partial record Read
            {
                private IStep<int> Execute() => new Load().OrElse(error => error switch { Base => Ok(1), _ => error });
            }
            """);
        test.Add("namespace Demo; public class Base; public class Derived : Base;", "Errors.cs");
        test.Add("class Other;", "Other.cs");
        var before = test.Run();
        before.AssertValid();
        Assert.Empty(ErrorTypes(before.Output));

        // act
        test.Replace("Errors.cs", "namespace Demo; public class Base; public class Derived;");
        var edited = test.Run();
        test.Replace("Other.cs", "class Unrelated;");
        var unrelated = test.Run();

        // assert
        Assert.Empty(edited.GeneratorDiagnostics);
        Assert.Empty(unrelated.GeneratorDiagnostics);
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(
            "CS8121",
            Assert.Single(edited.Output.GetDiagnostics(token), d => d.Severity == DiagnosticSeverity.Error).Id);
        Assert.Equal(
            "CS8121",
            Assert.Single(unrelated.Output.GetDiagnostics(token), d => d.Severity == DiagnosticSeverity.Error).Id);
        Assert.Equal(["Derived"], ErrorTypes(edited.Output));
        Assert.Equal(["Derived"], ErrorTypes(unrelated.Output));
        Assert.Equal(1, unrelated.Count("Foam.Link", IncrementalStepRunReason.Cached));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Generate_Should_ImportTheErrorContract_When_TheSourceComesFromAnotherAssembly(bool open)
    {
        // arrange
        var upstream = new CompilationTest(
            open
                ? Source
                    + """

                    [Step] public partial record Bridge(int Id, object Replacement)
                    {
                        private IStep<int> Execute() => Load(Id).MapError(error => error switch
                        {
                            Denied => Replacement,
                            _ => error
                        });
                    }
                    """
                : Source).Run();
        upstream.AssertValid();
        Assert.Empty(await upstream.AnalyzeAsync());
        var consumer = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            using Demo;
            namespace Client;
            [Step] public partial record Read(object Replacement)
            {
                private IStep<int> Execute() => {{(open ? "new Demo.Bridge(1, Replacement)" : "Demo.S.Load(1)")}}
                    .OrElse(e => e switch { Demo.Missing => Ok(42), _ => e });
            }
            """,
            reference: upstream.EmitReference());

        // act
        var run = consumer.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var error = run.Output.GetTypeByMetadataName("Client.Read+Error")!;
        var provider = Assert.Single(error.GetTypeMembers("IUnionMembers"));
        Assert.Equal(
            open ? ["Demo.Denied", "Demo.Offline", "Foam.Failure"] : ["Demo.Denied", "Demo.Offline"],
            provider
                .GetMembers("Create")
                .OfType<IMethodSymbol>()
                .Select(member => member.Parameters[0].Type.ToDisplayString()));
        if (open)
        {
            var contract = Assert.Single(
                run.Output.GetTypeByMetadataName("Client.Read")!.GetAttributes(),
                attribute => attribute.AttributeClass?.Name == "StepContractAttribute");
            Assert.Contains(
                contract.NamedArguments,
                argument => argument.Key == "HasOpenErrors" && argument.Value.Value is true);
            // The opaque replacement can also be the Denied payload that reached its arm.
            Assert.Equal(
                ["Demo.Denied", "Demo.Offline"],
                contract
                    .ConstructorArguments[0]
                    .Values.Select(error =>
                        Assert.IsType<ITypeSymbol>(error.Value, exactMatch: false).ToDisplayString()
                    ));
        }
    }

    [Theory]
    [InlineData(false, 1)]
    [InlineData(true, 5)]
    public void Generate_Should_ImportOpenness_When_AnOpenContractListsNoKnownErrors(bool scoped, int argumentCount)
    {
        // arrange
        var upstream = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            namespace Upstream;

            public sealed record Lease;
            public sealed record Missing;

            [Step] public sealed partial record Load
            {
                private Result<int> Execute({{(scoped ? "[Scoped] Lease lease" : "")}}) => Error(new Missing());
            }

            [Step] public sealed partial record Open
            {
                private IStep<int> Execute() => new Load().MapError(_ => new object());
            }
            """).Run();
        upstream.AssertValid();
        var consumer = new CompilationTest(
            """
            using Foam;
            namespace Client;

            [Step] public sealed partial record Read
            {
                private IStep<int> Execute() => new Upstream.Open().OrElse(error => error);
            }
            """,
            reference: upstream.EmitReference());

        // act
        var run = consumer.Run();

        // assert
        run.AssertValid();
        var exported = Assert.Single(
            upstream.Output.GetTypeByMetadataName("Upstream.Open")!.GetAttributes(),
            attribute => attribute.AttributeClass?.Name == "StepContractAttribute");
        Assert.Equal(argumentCount, exported.ConstructorArguments.Length);
        Assert.Empty(exported.ConstructorArguments[0].Values);
        Assert.Contains(
            exported.NamedArguments,
            argument => argument.Key == "HasOpenErrors" && argument.Value.Value is true);
        var imported = Assert.Single(
            run.Output.GetTypeByMetadataName("Client.Read")!.GetAttributes(),
            attribute => attribute.AttributeClass?.Name == "StepContractAttribute");
        Assert.Empty(imported.ConstructorArguments[0].Values);
        Assert.Contains(
            imported.NamedArguments,
            argument => argument.Key == "HasOpenErrors" && argument.Value.Value is true);
    }

    [Theory]
    [InlineData(
        "Load(1).Then(value => Create(value)).OrElse(error => error switch { Missing => Ok(3), _ => error })",
        "CreateFailed,Denied,Offline")]
    [InlineData("Load(1).Map(value => value + 1).OrElse(_ => Create(5))", "CreateFailed")]
    [InlineData(
        "from value in Load(1).OrElse(error => error switch { Missing => Ok(3), _ => error }) select value",
        "Denied,Offline")]
    public void Generate_Should_KeepTheSourceContract_When_RecoveringInAComposition(string expression, string errors)
    {
        // arrange
        var test = new CompilationTest(
            Source
                + $$"""

                [Step] public partial record Read
                {
                    private IStep<int> Execute() => {{expression}};
                }
                """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(errors.Split(','), ErrorTypes(run.Output));
    }

    [Theory]
    [InlineData(
        "Load(Id).Map(x => x + 2).OrElse(e => e switch { Missing or Denied => Ok(0), _ => e }).Map(v => v * 10)",
        "Offline")]
    [InlineData(
        "Load(Id).Map(x => x + 2).MapError(e => e switch { Missing => new Gone(), _ => e }).Map(v => v * 10)",
        "Denied,Gone,Offline")]
    [InlineData(
        "Load(Id).Map(x => x + 2).OrElse(e => e switch { Missing => Ok(0), _ => e }).Then(v => Create(v))",
        "CreateFailed,Denied,Offline")]
    [InlineData("Load(Id).Map(x => x + 2).OrElse(_ => Ok(0)).Map(v => v * 10)", "")]
    [InlineData(
        "from v in Load(Id).Map(x => x + 2).OrElse(e => e switch { Missing => Ok(0), _ => e }) select v * 10",
        "Denied,Offline")]
    [InlineData(
        "Load(Id).Map(x => x).OrElse(e => e switch { Missing => Ok(0), _ => e }).Map(v => v * 10)",
        "Denied,Offline")]
    [InlineData(
        "Load(Id).Map(int (x) => x + 2).OrElse(e => e switch { Missing => Ok(0), _ => e }).Map(v => v * 10)",
        "Denied,Offline")]
    [InlineData(
        "from x in Load(Id) let y = x + 2 from v in Load(y).OrElse(e => e switch { Missing => Ok(0), _ => e }) select v * 10",
        "Denied,Hidden,Offline")]
    [InlineData("Load(Id).Map(x => x + 2).OrElse(e => e switch { Missing => Ok(0), _ => e })", "Denied,Offline")]
    [InlineData(
        "Load(Id).Map(x => (x, x + 1)).OrElse(e => e switch { Missing => Ok((0, 0)), _ => e }).Map(t => t.Item1 + t.Item2)",
        "Denied,Offline")]
    [InlineData(
        "Load(Id).Map(x => (A: x, B: x + 1)).MapError(e => e switch { Missing => new Gone(), _ => e }).Map(t => t.A + t.B)",
        "Denied,Gone,Offline")]
    public void Generate_Should_KeepTheComputedValueType_When_ComposingAfterRecovery(string expression, string errors)
    {
        // arrange
        var test = new CompilationTest(
            Source
                + $$"""

                [Step] public partial record Read(int Id)
                {
                    private IStep<int> Execute() => {{expression}};
                }
                """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(errors.Split(',', StringSplitOptions.RemoveEmptyEntries), ErrorTypes(run.Output));
    }

    [Theory]
    [InlineData("OrElse(_ => Ok(new { A = 0 }))")]
    [InlineData("MapError(e => e switch { Missing => new Gone(), _ => e })")]
    public void Generate_Should_RejectTheAuthoredMap_When_RecoveryConsumesAnAnonymousValue(string recovery)
    {
        // arrange
        const string projection = "new { A = x }";
        var test = new CompilationTest(
            Source
                + $$"""

                [Step] public partial record Read(int Id)
                {
                    private IStep<int> Execute() => Load(Id).Map(x => {{projection}}).{{recovery}}.Map(v => v.A);
                }
                """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        Assert.Contains("Use a named type or tuple", issue.GetMessage());
        var tree = Assert.Single(run.Input.SyntaxTrees);
        Assert.Equal(tree.FilePath, issue.Location.GetLineSpan().Path);
        Assert.Equal(
            projection,
            tree.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
    }

    [Theory]
    [InlineData("OrElse(e => e switch { Missing => Ok((0, 0)), _ => e })")]
    [InlineData("MapError(e => e switch { Missing => new Gone(), _ => e })")]
    public void Generate_Should_ReportUnresolvedType_When_WholeErrorRecoveryConsumesAnUnresolvedTuple(string recovery)
    {
        // arrange
        const string query = "from x in Load(Id) select (x, x + 1)";
        var test = QueryRecovery(query, recovery, "v.Item1 + v.Item2");

        // act
        var run = test.Run();

        // assert
        AssertQueryRecoveryRejection(run, query, "FOAM201", "cannot name the type");
    }

    [Fact]
    public void Generate_Should_ReportAnonymousType_When_WholeErrorRecoveryConsumesAnAnonymousValue()
    {
        // arrange
        const string query = "from x in Load(Id) select new { A = x }";
        var test = QueryRecovery(query, "OrElse(e => e switch { Missing => Ok(new { A = 0 }), _ => e })", "v.A");

        // act
        var run = test.Run();

        // assert
        AssertQueryRecoveryRejection(run, query, "FOAM222", "anonymous type");
    }

    private static CompilationTest QueryRecovery(string query, string recovery, string continuation)
    {
        return new CompilationTest(
            Source
                + $$"""

                [Step] public partial record Read(int Id)
                {
                    private IStep<int> Execute() => ({{query}}).{{recovery}}.Map(v => {{continuation}});
                }
                """);
    }

    private static void AssertQueryRecoveryRejection(RunResult run, string query, string code, string reason)
    {
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal(code, issue.Id);
        Assert.Contains("Use a named type or tuple", issue.GetMessage());
        Assert.Contains(reason, issue.GetMessage());
        var tree = Assert.Single(run.Input.SyntaxTrees);
        Assert.Equal(tree.FilePath, issue.Location.GetLineSpan().Path);
        Assert.Equal(query, tree.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
    }

    [Fact]
    public void Generate_Should_UseTheLetType_When_RecoveryConsumesAQueryTuple()
    {
        // arrange
        var test = new CompilationTest(
            Source
                + """

                [Step] public partial record Read(int Id)
                {
                    private IStep<int> Execute() => (from x in Load(Id) let t = (x, x + 1) select t)
                        .OrElse(e => e switch { Missing => Ok((0, 0)), _ => e })
                        .Map(v => v.Item1 + v.Item2);
                }
                """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_KeepTheAliasedProjection_When_RecoveryConsumesTheValue(bool mapError)
    {
        // arrange
        var test = CreateProjectionRecovery(externAlias: true, mapError);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_RejectTheFileLocalProjection_When_RecoveryConsumesTheValue(bool mapError)
    {
        // arrange
        var test = CreateProjectionRecovery(externAlias: false, mapError);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        Assert.Contains("Generated code cannot name the file-local type 'global::Demo.Box'", issue.GetMessage());
        var tree = Assert.Single(run.Input.SyntaxTrees);
        Assert.Equal(tree.FilePath, issue.Location.GetLineSpan().Path);
        Assert.Equal(
            "new Box(x)",
            tree.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
    }

    private static CompilationTest CreateProjectionRecovery(bool externAlias, bool mapError)
    {
        var reference = externAlias
            ? new CompilationTest("namespace Library; public record Box(int Value);", name: "Library")
                .Run()
                .EmitReference()
                .WithAliases(["Lib"])
            : null;
        var type = externAlias ? "Lib::Library.Box" : "Box";
        var projection = $"Load(Id).Map(x => new {type}(x))";
        var recovery = mapError
            ? "MapError(e => e switch { Missing => new Gone(), _ => e })"
            : $"OrElse(e => e switch {{ Missing => Ok(new {type}(0)), _ => e }})";
        return new CompilationTest(
            (externAlias ? "extern alias Lib;\n" : "")
                + Source
                + $$"""

                {{(externAlias ? "" : "file record Box(int Value);")}}
                [Step] public partial record Read(int Id)
                {
                    private IStep<int> Execute() => {{projection}}.{{recovery}}.Map(v => v.Value);
                }
                """,
            reference: reference);
    }

    [Fact]
    public void Generate_Should_KeepTheDeclaredBase_When_OnlyADerivedTypeIsHandled()
    {
        // arrange
        var test = new CompilationTest(
            Source
                + """

                [Step] public partial record LoadDeclaredBase
                {
                    private Result<int> Execute() => Error<Missing>(new Hidden(1));
                }
                [Step] public partial record Read
                {
                    private IStep<int> Execute() => new LoadDeclaredBase().OrElse(e => e switch { Hidden => Ok(42), _ => e });
                }
                """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(["Missing"], ErrorTypes(run.Output));
    }

    [Theory]
    [InlineData("Next.OrElse(_ => { return Ok(1); })", "FOAM201")]
    [InlineData("Next.OrElse(e => e switch { string => e, _ => Ok(1) })", "FOAM507")]
    public void Generate_Should_RejectUnsupportedHandling_When_ComposingAnOpenChild(
        string expression,
        string diagnostic)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            [Step] public partial record Wrap(IStep<int> Next)
            {
                private IStep<int> Execute() => {{expression}};
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Contains(run.GeneratorDiagnostics, issue => issue.Id == diagnostic);
    }

    [Theory]
    [InlineData("new Open(Replacement).OrElse(error => error switch { _ => Ok(1) })", false, "")]
    [InlineData("new Open(Replacement).OrElse(Create(0))", false, "CreateFailed", "FOAM304")]
    [InlineData("new Open(Replacement).MapError(_ => new Gone())", false, "Gone")]
    [InlineData("new Open(Replacement).OrElse(error => error)", true, "Denied,Failure,Hidden,Offline")]
    [InlineData(
        "new Open(Replacement).OrElse(error => error switch { _ when Handle => Ok(1), _ => error })",
        true,
        "Denied,Failure,Hidden,Offline")]
    [InlineData("Load(2).OrElse(_ => new Open(Replacement))", true, "Denied,Failure,Hidden,Offline")]
    [InlineData("new Handwritten().OrElse(error => error)", true, "Failure")]
    [InlineData("new Handwritten().OrElse(_ => Ok(1))", false, "")]
    [InlineData("Load(2).OrElse(_ => new Handwritten())", true, "Failure")]
    public void Generate_Should_TrackOnlyEscapingOpenness_When_RecoveringFromAnOpenContract(
        string expression,
        bool open,
        string errors,
        string? diagnostic = null)
    {
        // arrange
        var test = new CompilationTest(
            Source
                + $$"""

                public sealed record Handwritten : IStep<int>
                {
                    private static readonly Plan<Handwritten, int> s_plan = new(
                        PlanNode.LeafAsync<Handwritten, int>(
                            static (ref step, context) => step.Execute(context),
                            CallContract.Empty,
                            []));

                    IPlan<int> IStep<int>.Plan => s_plan;

                    private System.Threading.Tasks.ValueTask<Result<int>> Execute(StepContext context)
                        => new((Result<int>)Error(new Denied()));
                }

                [Step] public partial record Open(object Replacement)
                {
                    private IStep<int> Execute() => Load(2).MapError(_ => Replacement);
                }

                [Step] public partial record Read(object Replacement, bool Handle)
                {
                    private IStep<int> Execute() => {{expression}};
                }
                """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(diagnostic is null ? [] : [diagnostic], run.GeneratorDiagnostics.Select(static issue => issue.Id));
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity >= DiagnosticSeverity.Warning));
        var step = run.Output.GetTypeByMetadataName("Demo.Read")!;
        Assert.Equal(!open, step.AllInterfaces.Any(static type => type is { Name: "IStep", Arity: 2 }));
        Assert.Equal(errors.Split(',', StringSplitOptions.RemoveEmptyEntries), ErrorTypes(run.Output));
        Assert.Equal(
            open,
            run.GetSource("Foam.Root.Demo.Read").Contains("HasOpenErrors = true", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Ok(1)", false, false)]
    [InlineData("Ok(1)", true, false)]
    [InlineData("new Always()", false, false)]
    [InlineData("new Always()", true, false)]
    [InlineData("Ok(1)", false, true)]
    [InlineData("Ok(1)", true, true)]
    [InlineData("new Always()", false, true)]
    [InlineData("new Always()", true, true)]
    [InlineData("Create(0).OrElse(_ => Ok(1))", false, false)]
    public async Task Analyze_Should_WarnFOAM309_When_TheSourceHasNoErrors(string source, bool map, bool query)
    {
        // arrange
        var handler = map ? "MapError" : "OrElse";
        var call = $"{source}.{handler}(error => error switch {{ _ => {(map ? "new Gone()" : "Ok(2)")} }})";
        var expression = query ? $"from x in {call} select x + 2" : call;
        var test = new CompilationTest(
            Source
                + $$"""

                [Step] public partial record Always
                {
                    private Result<int> Execute() => Ok(1);
                }

                [Step] public partial record Read
                {
                    private IStep<int> Execute() => {{expression}};
                }
                """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        var value = await RunReadAsync(run);

        // assert
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM309", issue.Id);
        Assert.Equal(DiagnosticSeverity.Warning, issue.Severity);
        Assert.Equal("Error handler on a step without errors", issue.Descriptor.Title.ToString());
        Assert.Equal(
            $"'{handler}' handles the errors of a step that has none. '{source}' cannot fail. "
                + $"Remove the '{handler}' call."
                + DiagnosticMessages.Docs("FOAM309"),
            issue.GetMessage());
        Assert.Equal("", issue.Properties["foam.fix"]);
        var tree = Assert.Single(run.Input.SyntaxTrees);
        Assert.Equal(tree.FilePath, issue.Location.GetLineSpan().Path);
        Assert.Equal(call, tree.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
        Assert.Equal(query ? 3 : 1, value);
    }

    [Theory]
    [InlineData("Ok(1)")]
    [InlineData("new Always()")]
    public async Task Analyze_Should_WarnFOAM309_When_ABareFallbackFollowsASourceWithoutErrors(string source)
    {
        // arrange
        var call = $"{source}.OrElse(S.Create(2))";
        var test = new CompilationTest(
            Source
                + $$"""

                [Step] public partial record Always
                {
                    private Result<int> Execute() => Ok(1);
                }

                [Step] public partial record Read
                {
                    private IStep<int> Execute() => {{call}};
                }
                """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        var value = await RunReadAsync(run);

        // assert
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM309", issue.Id);
        Assert.Equal(DiagnosticSeverity.Warning, issue.Severity);
        Assert.Equal(
            $"'OrElse' handles the errors of a step that has none. '{source}' cannot fail. "
                + "Remove the 'OrElse' call."
                + DiagnosticMessages.Docs("FOAM309"),
            issue.GetMessage());
        var tree = Assert.Single(run.Input.SyntaxTrees);
        Assert.Equal(tree.FilePath, issue.Location.GetLineSpan().Path);
        Assert.Equal(call, tree.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
        Assert.Equal(1, value);
    }

    [Fact]
    public async Task Analyze_Should_ReportUnknownFOAM304_When_ABareFallbackFollowsAWrappedHandwrittenStep()
    {
        // arrange
        var test = new CompilationTest(
            Source
                + """

                public sealed record Handwritten : IStep<int>
                {
                    private static readonly Plan<Handwritten, int> s_plan = new(
                        PlanNode.LeafAsync<Handwritten, int>(
                            static (ref step, context) => step.Execute(context),
                            CallContract.Empty,
                            []));

                    IPlan<int> IStep<int>.Plan => s_plan;

                    private System.Threading.Tasks.ValueTask<Result<int>> Execute(StepContext context)
                        => new((Result<int>)Error(new Denied()));
                }

                [Step] public partial record Wrap
                {
                    private IStep<int> Execute() => new Handwritten();
                }

                [Step] public partial record Read
                {
                    private IStep<int> Execute() => new Wrap().OrElse(S.Create(2));
                }
                """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        var value = await RunReadAsync(run);

        // assert
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM304", issue.Id);
        Assert.Equal(DiagnosticSeverity.Warning, issue.Severity);
        Assert.Equal(
            "Fallback 'S.Create(2)' in 'Demo.Read' handles every declared error. "
                + "'new Wrap()' can produce 'unknown'. Do not recover unrelated errors by default."
                + DiagnosticMessages.Docs("FOAM304"),
            issue.GetMessage());
        Assert.Equal("", issue.Properties["foam.fix"]);
        Assert.Equal(2, value);
    }

    // Guards: the declared or open failure can reach the last handler.
    [Theory]
    [InlineData("Create(0).OrElse(_ => Ok(7))", 7)]
    [InlineData("Create(1).MapError(_ => new Gone())", 1)]
    [InlineData("new Handwritten().OrElse(_ => Ok(7))", 7)]
    [InlineData("Create(0).OrElse(error => error).OrElse(_ => Ok(7))", 7)]
    public async Task Analyze_Should_NotWarnFOAM309_When_TheSourceCanFail(string expression, int expected)
    {
        // arrange
        var test = new CompilationTest(
            Source
                + $$"""

                public sealed record Handwritten : IStep<int>
                {
                    private static readonly Plan<Handwritten, int> s_plan = new(
                        PlanNode.LeafAsync<Handwritten, int>(
                            static (ref step, context) => step.Execute(context),
                            CallContract.Empty,
                            []));

                    IPlan<int> IStep<int>.Plan => s_plan;

                    private System.Threading.Tasks.ValueTask<Result<int>> Execute(StepContext context)
                        => new((Result<int>)Error(new Denied()));
                }

                [Step] public partial record Read
                {
                    private IStep<int> Execute() => {{expression}};
                }
                """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        var value = await RunReadAsync(run);

        // assert
        Assert.Empty(diagnostics);
        Assert.Equal(expected, value);
    }

    // Guards: the rejection at the source should remain the primary diagnostic.
    [Theory]
    [InlineData("S.AlwaysTypo()", new[] { "FOAM210" })]
    [InlineData("Always()", new[] { "FOAM202" })]
    [InlineData("Unsupported()", new[] { "FOAM201", "FOAM206", "FOAM212" })]
    public async Task Analyze_Should_NotWarnFOAM309_When_TheSourceHasAnErrorDiagnostic(string source, string[] ids)
    {
        // arrange
        var test = new CompilationTest(
            "using static Other.SExtensions;\n"
                + Source
                + $$"""

                public static partial class S
                {
                    [Step] public partial record Always
                    {
                        private Result<int> Execute() => Ok(1);
                    }
                }

                [Step] public partial record Read
                {
                    internal static IStep<int> Unsupported() => Ok(1);

                    private IStep<int> Execute() => {{source}}.OrElse(_ => Ok(2));
                }
                """);
        test.Add(
            """
            using Foam;
            namespace Other;
            public static partial class S
            {
                [Step] public partial record Always
                {
                    private Result<int> Execute() => Flow.Ok(2);
                }
            }
            """,
            "Other.cs");

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal(ids, diagnostics.Select(static issue => issue.Id));
    }

    // Guards: an open child is not a source without errors.
    [Theory]
    [InlineData("OrElse(_ => Ok(1))")]
    [InlineData("MapError(_ => new Gone())")]
    public async Task Analyze_Should_NotWarnFOAM309_When_TheSourceIsAWrapperChild(string handler)
    {
        // arrange
        var test = new CompilationTest(
            Source
                + $$"""

                [Step] public partial record Wrap(IStep<int> Next)
                {
                    private IStep<int> Execute() => Next.{{handler}};
                }
                """);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("new Always(2)")]
    [InlineData("_ => new Always(2)")]
    public async Task Analyze_Should_NotWarnFOAM304_When_ARecoveryOnAnOpenChildCannotFail(string fallback)
    {
        // arrange
        var test = new CompilationTest(
            Source
                + $$"""

                [Step] public partial record Always(int Value)
                {
                    private int Execute() => Value;
                }

                [Step] public partial record Wrap(IStep<int> Next)
                {
                    private IStep<int> Execute() => Next.OrElse(e => e switch { string => Ok(1), _ => e }).OrElse({{fallback}});
                }
                """);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("new Rec(2)", "new Rec(N - 1)", 1)] // B13: self recursion
    [InlineData("new Rec(2)", "new Other(N - 1)", 2)] // C17: mutual recursion
    [InlineData("new Other(2)", "new Rec(N - 1)", 1)] // Transitive dependency
    [InlineData("new Wrap(new Other(2))", "new Rec(N - 1)", 1)] // Wrapper child
    public async Task Analyze_Should_NotWarnFOAM309_When_TheSourceDependsOnACycle(
        string source,
        string recursiveCall,
        int cyclicDiagnostics)
    {
        // arrange
        var test = new CompilationTest(
            Source
                + $$"""

                [Step] public partial record Rec(int N)
                {
                    private IStep<int> Execute() => {{recursiveCall}};
                }

                [Step] public partial record Other(int N)
                {
                    private IStep<int> Execute() => new Rec(N);
                }

                [Step] public partial record Wrap(IStep<int> Child)
                {
                    private IStep<int> Execute() => Child;
                }

                [Step] public partial record Read
                {
                    private IStep<int> Execute() => {{source}}.OrElse(error => error switch { _ => Ok(2) });
                }
                """);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal(Enumerable.Repeat("FOAM203", cyclicDiagnostics), diagnostics.Select(static issue => issue.Id));
    }

    [Theory]
    [InlineData("Ok(1).OrElse(_ => Ok(2).OrElse(_ => Ok(3)))")]
    [InlineData("Ok(1).OrElse(_ => Ok(2).MapError(_ => new Gone()))")]
    public async Task Analyze_Should_WarnAtTheOuterCall_When_ADeadHandlerContainsAnother(string expression)
    {
        // arrange
        var test = new CompilationTest(
            Source
                + $$"""

                [Step] public partial record Read
                {
                    private IStep<int> Execute() => {{expression}};
                }
                """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        var value = await RunReadAsync(run);

        // assert
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM309", issue.Id);
        var tree = Assert.Single(run.Input.SyntaxTrees);
        Assert.Equal(
            expression,
            tree.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
        Assert.Equal(1, value);
    }

    [Fact]
    public async Task Analyze_Should_WarnAtBothCalls_When_DeadHandlersAreChainedRatherThanNested()
    {
        // arrange
        const string inner = "Ok(1).OrElse(_ => Ok(2))";
        const string outer = inner + ".MapError(_ => new Gone())";
        var test = new CompilationTest(
            Source
                + $$"""

                [Step] public partial record Read
                {
                    private IStep<int> Execute() => {{outer}};
                }
                """);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var text = Assert.Single(run.Input.SyntaxTrees).GetText(TestContext.Current.CancellationToken);
        Assert.Equal([inner, outer], diagnostics.Select(issue => text.ToString(issue.Location.SourceSpan)));
        Assert.All(diagnostics, static issue => Assert.Equal("FOAM309", issue.Id));
    }

    [Fact]
    public async Task Analyze_Should_WarnFOAM309_When_AnUnrelatedErrorFollowsTheHandler()
    {
        // arrange (A36)
        var test = new CompilationTest(
            Source
                + """

                [Step] public partial record Read
                {
                    private IStep<int> Execute() => Ok(1).OrElse(_ => Ok(2)).Then(_ => S.Typo());
                }
                """);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal(["FOAM309", "FOAM210"], diagnostics.Select(static issue => issue.Id));
    }

    // Guards for m6x.11: B05/D01 (local), B06/D04 (imported), C16 (Then), D05 (MapError).
    [Theory]
    [InlineData(false, false, false, "Denied")]
    [InlineData(true, false, false, "String")]
    [InlineData(false, true, false, "Denied")]
    [InlineData(false, false, true, "Gone")]
    public async Task Analyze_Should_NotWarnFOAM309_When_ASourceWrapsAHandwrittenStep(
        bool imported,
        bool chained,
        bool mapError,
        string expectedError)
    {
        // arrange
        var wrapped = chained ? "Ok(1).Then(_ => new Handwritten())" : "new Handwritten()";
        var producerSource = $$"""
            using Foam;
            using static Foam.Flow;
            namespace Library;

            public sealed record Denied;
            public sealed record Handwritten : IStep<int>
            {
                private static readonly Plan<Handwritten, int> s_plan = new(
                    PlanNode.LeafAsync<Handwritten, int>(
                        static (ref step, context) => step.Execute(context),
                        CallContract.Empty,
                        []));

                IPlan<int> IStep<int>.Plan => s_plan;

                private System.Threading.Tasks.ValueTask<Result<int>> Execute(StepContext context)
                    => new((Result<int>)Error({{(imported ? "\"denied\"" : "new Denied()")}}));
            }

            [Step] public partial record Wrap
            {
                private IStep<int> Execute() => {{wrapped}};
            }
            """;
        var handler = mapError
            ? "MapError(error => error switch { _ => new Gone() })"
            : "OrElse(error => error switch { _ => Ok(2) })";
        const string source = "new Library.Wrap()";
        using var libraryImage = new MemoryStream();
        MetadataReference? reference = null;
        var cancellationToken = TestContext.Current.CancellationToken;
        if (imported)
        {
            var producer = new CompilationTest(producerSource, "Library").Run();
            producer.AssertValid();
            var emit = producer.Output.Emit(libraryImage, cancellationToken: cancellationToken);
            Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
            reference = MetadataReference.CreateFromImage(libraryImage.ToArray());
        }
        var test = new CompilationTest(
            Source
                + $$"""

                [Step] public partial record Read
                {
                    private IStep<int> Execute() => {{source}}.{{handler}};
                }

                [Step] public partial record Unhandled
                {
                    private IStep<int> Execute() => {{source}};
                }
                """,
            reference: reference);
        if (!imported)
        {
            test.Add(producerSource, "Library.cs");
        }

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        using var image = new MemoryStream();
        var emission = run.Output.Emit(image, cancellationToken: cancellationToken);
        Assert.True(emission.Success, string.Join(Environment.NewLine, emission.Diagnostics));
        Assert.Empty(emission.Diagnostics.Where(static issue => issue.Severity >= DiagnosticSeverity.Warning));
        image.Position = 0;
        var context = new AssemblyLoadContext(nameof(WholeErrorTests), isCollectible: true);
        try
        {
            if (imported)
            {
                libraryImage.Position = 0;
                context.LoadFromStream(libraryImage);
            }
            var assembly = context.LoadFromStream(image);
            var read =
                Assert.IsType<IStep<int>>(Activator.CreateInstance(assembly.GetType("Demo.Read")!), exactMatch: false);
            var unhandled =
                Assert.IsType<IStep<int>>(
                    Activator.CreateInstance(assembly.GetType("Demo.Unhandled")!),
                    exactMatch: false);
            var result = await TestExecutor.ExecuteAsync(read, cancellationToken: cancellationToken);
            var original = await TestExecutor.ExecuteAsync(unhandled, cancellationToken: cancellationToken);

            // assert
            Assert.Empty(diagnostics);
            Assert.Equal(mapError ? "Denied" : expectedError, original.Error.Value.GetType().Name);
            if (mapError)
            {
                Assert.Equal(expectedError, result.Error.Value.GetType().Name);
            }
            else
            {
                Assert.Equal(2, result.Value);
            }
        }
        finally
        {
            context.Unload();
        }
    }

    private static async Task<int> RunReadAsync(RunResult run)
    {
        using var image = new MemoryStream();
        var emission = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emission.Success, string.Join(Environment.NewLine, emission.Diagnostics));
        Assert.Empty(emission.Diagnostics.Where(static issue => issue.Severity >= DiagnosticSeverity.Warning));
        image.Position = 0;
        var context = new AssemblyLoadContext(nameof(WholeErrorTests), isCollectible: true);
        try
        {
            var type = context.LoadFromStream(image).GetType("Demo.Read", throwOnError: true)!;
            var step = Assert.IsType<IStep<int>>(Activator.CreateInstance(type), exactMatch: false);
            return (await TestExecutor.ExecuteAsync(step)).Value;
        }
        finally
        {
            context.Unload();
        }
    }

    private static string[] ErrorTypes(Compilation output)
        => output
            .GetTypeByMetadataName("Demo.Read+Error")
            ?.GetUnionCaseFactories()
            .Select(static ctor => ctor.Parameters[0].Type.Name)
            .OrderBy(static name => name, StringComparer.Ordinal)
            .ToArray()
        ?? [];
}
