using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class MochaTests
{
    [Fact]
    public void Generate_Should_RecheckOnlyOneComposition_When_OneMochaQueryDependsOnAnEditedLeaf()
    {
        // arrange
        var test = new CompilationTest(Steps + "\npublic record Gone;", withMocha: true);
        var queries = Enumerable
            .Range(0, 64)
            .Select(i =>
                $$"""
                [Step] public partial record Read{{i}}(int Id) : M.IQuery<Read{{i}}.Result>
                {
                    private IStep<int> Execute() => {{(i == 17 ? "S.Load(Id)" : "Flow.Ok(Id)")}};
                }
                """
            );
        test.Add("using Foam; using M = Mocha.Mediator; namespace Area;\n" + string.Join("\n", queries), "Queries.cs");
        test.Run().AssertValid();

        // act
        test.Replace("Steps.cs", Steps.Replace("new Missing()", "new Gone()") + "\npublic record Gone;");
        var result = test.Run();

        // assert
        result.AssertValid();
        Assert.Equal(1, result.Count("Foam.Analyze.Root", IncrementalStepRunReason.Modified));
        Assert.Equal(63, result.Count("Foam.Analyze.Root", IncrementalStepRunReason.Cached));
        Assert.Equal(1, result.Count("Foam.Mocha.Module", IncrementalStepRunReason.Cached));
        var error = result.Output.GetTypeByMetadataName("Area.Read17+Error")!;
        Assert.Equal(["Gone"], error.GetUnionCaseFactories().SelectMany(c => c.Parameters).Select(p => p.Type.Name));
    }

    private const string OpenErrorMap =
        "S.Load(Id).MapError(error => error switch { Missing => (object)new Gone(), _ => error })";

    private const string Steps = """
        using Foam;
        using M = Mocha.Mediator;
        using static Foam.Flow;

        namespace Area;
        public record Missing;
        public static partial class S
        {
            [Step] public partial record Load(int Id)
            {
                private Result<int> Execute() => Id == 0 ? Error(new Missing()) : Ok(Id);
            }

            [Step] public partial record Change(int Id)
            {
                private Result<int> Execute() => Ok(Id);
            }
        }
        """;

    [Theory]
    [InlineData("Query", "M.IQuery<int>", "private Result<int> Execute() => Ok(1);")]
    [InlineData("Command", "M.ICommand<int>", "private IStep<int> Execute() => S.Change(1);")]
    [InlineData("VoidCommand", "M.ICommand", "private Result<Unit> Execute() => Ok();")]
    [InlineData("FallibleQuery", "M.IQuery<Request.Result>", "private IStep<int> Execute() => S.Load(1);")]
    [InlineData("FallibleCommand", "M.ICommand<Request.Result>", "private IStep<int> Execute() => S.Load(1);")]
    public async Task Generate_Should_RegisterTheHandler_When_TheResponseMatchesTheStep(
        string caseName,
        string contract,
        string body)
    {
        // arrange
        var test = new CompilationTest(Steps + $$"""

            [Step]
            public sealed partial record Request : {{contract}}
            {
                {{body}}
            }
            """, withMocha: true);

        // act
        var result = test.Run();

        // assert
        result.AssertValid();
        Assert.Empty(await result.AnalyzeAsync());
        var handler = result.Output.GetTypeByMetadataName("Area.Request+Handler");
        Assert.Equal("Area.Request.Handler", handler?.ToDisplayString());
        await result.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_RegisterOnlyTheCommand_When_TheCommandContainsAPrivateStep()
    {
        // arrange
        var library = new CompilationTest(
            """
            using Foam;
            using Mocha.Mediator;
            namespace Library;

            public sealed record Missing;

            [Step] public sealed partial record Request(int Id) : ICommand<Request.Result>
            {
                private IStep<int> Execute() => new Find(Id);

                [Step] private sealed partial record Find(int Id)
                {
                    private Result<int> Execute() => Id == 0 ? Flow.Error(new Missing()) : Flow.Ok(Id);
                }
            }
            """,
            "Library",
            withMocha: true,
            withImplementationOutput: true).Run();
        library.AssertValid();
        var test = new CompilationTest(
            """
            using Foam;
            using Library;
            using Mocha.Mediator;
            using System.Threading;
            using System.Threading.Tasks;

            [Step] public sealed partial record Read(int Id)
            {
                private IStep<int> Execute() => new Request(Id);
            }

            public static class Dispatch
            {
                public static ValueTask<Request.Result> SendAsync(ISender sender, CancellationToken token)
                    => sender.SendAsync(new Request(1), token);
            }
            """,
            "Consumer",
            library.EmitReference(metadataOnly: true),
            withMocha: true,
            withImplementationOutput: true);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var handler = library.Output.GetTypeByMetadataName("Library.Request+Handler");
        Assert.Equal("Library.Request.Handler", handler?.ToDisplayString());
        Assert.Null(library.Output.GetTypeByMetadataName("Library.Request+Find+Handler"));
        var error = run.Output.GetTypeByMetadataName("Read+Error")!;
        Assert.Equal(
            ["Library.Missing"],
            error
                .GetUnionCaseFactories()
                .SelectMany(static factory => factory.Parameters)
                .Select(static parameter => parameter.Type.ToDisplayString()));
    }

    [Theory]
    [InlineData("public", "private")]
    [InlineData("private", "internal")]
    [InlineData("private", "public")]
    [InlineData("protected", "public")]
    [InlineData("public", "protected")]
    [InlineData("public", "private protected")]
    public async Task Generate_Should_RejectRegistration_When_AGroupedMessageIsNotVisibleToTheAssembly(
        string groupAccess,
        string stepAccess)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Mocha.Mediator;

            public partial class Steps
            {
                {{groupAccess}} partial class Reads
                {
                    [Step] {{stepAccess}} sealed partial record Run(int Id) : IQuery<int>
                    {
                        private int Execute() => Id;
                    }
                }
            }
            """,
            withMocha: true,
            withImplementationOutput: true);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error));
        Assert.Equal("FOAM222", Assert.Single(diagnostics).Id);
        Assert.Null(
            run.Output.GetTypeByMetadataName(
                "Microsoft.Extensions.DependencyInjection.FoamConsumerStepsMediatorExtensions"));
        Assert.Single(run.Output.GetTypeByMetadataName("Steps+Reads+Run")!.GetMembers("Plan"));
    }

    [Theory]
    [InlineData("int")]
    [InlineData("Run.Result")]
    public async Task Generate_Should_KeepTheCallersPlan_When_ItsPrivateStepIsAMessage(string response)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Mocha.Mediator;

            [Step] public sealed partial record Read(int Id)
            {
                private IStep<int> Execute() => new Run(Id);

                [Step] private sealed partial record Run(int Value) : IQuery<{{response}}>
                {
                    private int Execute() => Value;
                }
            }
            """,
            withMocha: true,
            withImplementationOutput: true);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error));
        var issue = Assert.Single(diagnostics);
        var tree = run.Input.SyntaxTrees.Single();
        var text = tree.GetText(TestContext.Current.CancellationToken);
        Assert.Equal(
            ("FOAM222", tree.FilePath, "Run"),
            (issue.Id, issue.Location.GetLineSpan().Path, text.ToString(issue.Location.SourceSpan)));
        Assert.Contains(run.Result.GeneratedSources, static source => source.HintName == "Foam.PlanNodes.Read.0.g.cs");
        Assert.Single(run.Output.GetTypeByMetadataName("Read+Run")!.GetMembers("Plan"));
    }

    [Theory]
    [InlineData("internal")]
    [InlineData("protected internal")]
    public async Task Generate_Should_RegisterOnlyTheVisibleMessage_When_AGroupAlsoContainsAPrivateMessage(
        string access)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Mocha.Mediator;

            public partial class Steps
            {
                {{access}} partial class Reads
                {
                    [Step] internal sealed partial record Read(int Id) : IQuery<int>
                    {
                        private int Execute() => Id;
                    }
                }
            }
            """,
            withMocha: true);
        var before = test.Run();
        before.AssertValid();
        var module = before.GetSource("Foam.Mocha.Module");

        // act
        test.Add(
            """
            using Foam;
            using Mocha.Mediator;

            public partial class Steps
            {
                [Step] private sealed partial record Run(int Id) : IQuery<int>
                {
                    private int Execute() => Id;
                }
            }
            """,
            "Run.cs");
        var after = test.Run();
        var issues = await after.AnalyzeAsync();

        // assert
        Assert.Empty(
            after
                .Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error));
        Assert.Equal("FOAM222", Assert.Single(issues).Id);
        Assert.Contains("global::Steps.Reads.Read.Handler.Register(builder);", module, StringComparison.Ordinal);
        Assert.Equal(module, after.GetSource("Foam.Mocha.Module"));
    }

    [Theory]
    [InlineData("[Step]", "IQuery<string>", "Flow.Ok(Id)", "FOAM601")]
    [InlineData("[Step]", "IQuery<int>, ICommand<int>", "Flow.Ok(Id)", "FOAM602")]
    [InlineData("[Step]", "IQuery<int>", "Flow.Error(new Missing())", "FOAM222")]
    [InlineData("[Step, Requires<Missing>]", "IQuery<int>", "Flow.Ok(Id)", "FOAM222")]
    public async Task Generate_Should_ReportOneError_When_APrivateMessageHasAnInvalidContract(
        string attributes,
        string contract,
        string body,
        string expected)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Mocha.Mediator;

            public sealed record Missing;

            public static partial class Reads
            {
                {{attributes}} private sealed partial record Run(int Id) : {{contract}}
                {
                    private Result<int> Execute() => {{body}};
                }
            }
            """,
            withMocha: true,
            withImplementationOutput: true);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error));
        Assert.Equal(expected, Assert.Single(diagnostics).Id);
        Assert.Null(run.Output.GetTypeByMetadataName("Reads+Run+Handler"));
    }

    [Theory]
    [InlineData("Sender", "M.ISender sender", "sender.SendAsync(request)")]
    [InlineData("Handler", "Save.Handler handler", "handler.HandleAsync(request, default)")]
    public async Task Analyze_Should_AllowDispatch_When_TheLeafReturnsItsOwnOutcome(
        string caseName,
        string parameter,
        string call)
    {
        // arrange
        var test = new CompilationTest(Steps + $$"""

            [Step] public partial record Save : M.ICommand<int>
            {
                private Result<int> Execute() => Ok(1);
            }
            [Step] public partial record Read : M.IQuery<int>
            {
                private async System.Threading.Tasks.ValueTask<Result<int>> Execute({{parameter}}, Save request)
                {
                    _ = await {{call}};
                    return Ok(1);
                }
            }
            """, withMocha: true);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(diagnostics);
        await run.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Analyze_Should_AllowQuery_When_LeafUsesTheResponse()
    {
        // arrange
        var test = new CompilationTest(Steps + """

            public record GetNumber : M.IQuery<int>;
            [Step] public partial record Read
            {
                private async System.Threading.Tasks.ValueTask<Result<int>> Execute(M.ISender sender)
                {
                    var number = await sender.QueryAsync(new GetNumber());
                    return number == 0 ? Error(new Missing()) : Ok(number);
                }
            }
            """, withMocha: true);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Analyze_Should_RejectDispatch_When_TheCompositionHidesASend()
    {
        // arrange
        var test = new CompilationTest(Steps + """

            [Step] public partial record Save : M.ICommand<int>
            {
                private Result<int> Execute() => Ok(1);
            }
            [Step] public partial record Read(M.ISender Sender)
            {
                private IStep<bool> Execute() => Ok(Sender.SendAsync(new Save()).IsCompleted);
            }
            """, withMocha: true);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal("FOAM207", Assert.Single(issues).Id);
        await run.GetSnapshot(diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Query", "M.IQueryHandler<Query, int>", "new Query()")]
    [InlineData("Command", "M.ICommandHandler<Command>", "new Command()")]
    [InlineData("Response", "M.ICommandHandler<Rename, int>", "new Rename()")]
    public async Task Analyze_Should_RejectDispatch_When_TheReceiverIsAMochaHandlerInterface(
        string caseName,
        string handler,
        string request)
    {
        // arrange
        var test = new CompilationTest(Steps + $$"""

            public record Query : M.IQuery<int>;
            public record Command : M.ICommand;
            public record Rename : M.ICommand<int>;

            [Step] public partial record Read({{handler}} Handler, {{handler}}? Optional)
            {
                private IStep<bool> Execute() => Flow.Ok(
                    Handler.HandleAsync({{request}}, default).IsCompleted ||
                    Optional?.HandleAsync({{request}}, default).IsCompleted == true);
            }
            """, withMocha: true);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal(new[] { ("FOAM207", "Handler.HandleAsync"), ("FOAM207", ".HandleAsync") },
            issues.Select(issue => (issue.Id,
                issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                    .ToString(issue.Location.SourceSpan))));
        await run.GetSnapshot(caseName, diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Analyze_Should_RejectMochaDispatch_When_TheReceiverInheritsTheImplementation()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using Mocha.Mediator;
            using System.Threading;
            using System.Threading.Tasks;

            public record Query : IQuery<int>;

            public class Base
            {
                public virtual ValueTask<int> HandleAsync(Query query, CancellationToken cancellationToken) => new(7);
                public bool HandleAsync(int value) => value > 0;
            }

            public class Handler : Base, IQueryHandler<Query, int>;

            public sealed class OverridingHandler : Handler
            {
                public override ValueTask<int> HandleAsync(Query query, CancellationToken cancellationToken) => new(13);
            }

            public sealed class HidingHandler : Handler
            {
                public new bool HandleAsync(Query query, CancellationToken cancellationToken) => true;
            }

            [Step]
            public partial record Read(Handler Inherited, Handler? Optional, OverridingHandler Overriding,
                HidingHandler Hiding, Base Plain)
            {
                private IStep<bool> Execute() => Flow.Ok(
                    Inherited.HandleAsync(new Query(), default).IsCompleted &&
                    Optional?.HandleAsync(new Query(), default).IsCompleted == true &&
                    Overriding.HandleAsync(new Query(), default).IsCompleted &&
                    Inherited.HandleAsync(1) &&
                    Hiding.HandleAsync(new Query(), default) &&
                    Plain.HandleAsync(new Query(), default).IsCompleted);
            }
            """, withMocha: true);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal(
            [("FOAM207", "Inherited.HandleAsync"), ("FOAM207", ".HandleAsync"),
                ("FOAM207", "Overriding.HandleAsync")],
            issues.Select(issue => (issue.Id,
                issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                    .ToString(issue.Location.SourceSpan))));
        await run.GetSnapshot(diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("AbstractionsOnly", false)]
    [InlineData("WithHost", true)]
    public async Task Analyze_Should_RejectMochaDispatch_When_TheAbstractionsAreReferenced(
        string caseName,
        bool withHost)
    {
        // arrange
        var abstractions = MetadataReference.CreateFromFile(typeof(Mocha.Mediator.ISender).Assembly.Location);
        var test = new CompilationTest("""
            using Foam;
            using Mocha.Mediator;

            [Step]
            public partial record Query : IQuery<int>
            {
                private Result<int> Execute() => Flow.Ok(7);
            }

            [Step]
            public partial record Read(ISender Sender)
            {
                private IStep<bool> Execute() => Flow.Ok(Sender.QueryAsync(new Query()).IsCompleted);
            }
            """, reference: withHost ? null : abstractions, withMocha: withHost);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM207", "Sender.QueryAsync"),
            (issue.Id, issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan)));
        Assert.Equal(withHost ? "Query.Handler" : null, run.Output.GetTypeByMetadataName("Query+Handler")?.ToString());
        Assert.Equal(withHost
                ? ["Foam.Leaf.Query.g.cs", "Foam.Mocha.Module.g.cs", "Foam.PlanNodes.Read.0.g.cs", "Foam.Root.Read.g.cs"]
                : ["Foam.Leaf.Query.g.cs", "Foam.PlanNodes.Read.0.g.cs", "Foam.Root.Read.g.cs"],
            run.Result.GeneratedSources.Select(source => source.HintName).Order(StringComparer.Ordinal));
        await run.GetSnapshot(caseName, diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Global", false)]
    [InlineData("AliasOnly", true)]
    public async Task Analyze_Should_RejectCompositionDispatch_When_MochaIsReferencedGloballyOrThroughAnAlias(
        string caseName,
        bool aliasOnly)
    {
        // arrange
        var abstractions = MetadataReference.CreateFromFile(typeof(Mocha.Mediator.ISender).Assembly.Location);
        var reference = aliasOnly ? abstractions.WithAliases(["RealMocha"]) : abstractions;
        var test = new CompilationTest($$"""
            {{(aliasOnly ? "extern alias RealMocha;\n" : "")}}using Foam;
            using System.Threading;
            using System.Threading.Tasks;
            using Contracts = {{(aliasOnly ? "RealMocha::" : "global::")}}Mocha.Mediator;

            public sealed record Request : Contracts.IQuery<int>;

            public static class Bridge
            {
                public static Contracts.ISender Sender => throw new System.NotSupportedException();
                public static Contracts.ISender? OptionalSender => Sender;
                public static Contracts.IQueryHandler<Request, int> Handler => new Handler();
                public static Handler Overriding => new();
                public static Helper Unrelated => new();
            }

            public class BaseHandler : Contracts.IQueryHandler<Request, int>
            {
                public virtual ValueTask<int> HandleAsync(Request query, CancellationToken cancellationToken) => new(7);
            }

            public sealed class Handler : BaseHandler
            {
                public override ValueTask<int> HandleAsync(Request query, CancellationToken cancellationToken)
                    => new(9);
            }

            public sealed class Helper
            {
                public ValueTask<int> QueryAsync(
                    Contracts.IQuery<int> query, CancellationToken cancellationToken = default)
                    => new(11);
            }

            [Step]
            public sealed partial record Read
            {
                private IStep<bool> Execute() => Flow.Ok(
                    Bridge.Sender.QueryAsync(new Request()).IsCompleted &&
                    Bridge.OptionalSender?.QueryAsync(new Request()).IsCompleted == true &&
                    Bridge.Handler.HandleAsync(new Request(), default).IsCompleted &&
                    Bridge.Overriding.HandleAsync(new Request(), default).IsCompleted &&
                    Bridge.Unrelated.QueryAsync(new Request()).IsCompleted);
            }

            [Step]
            public sealed partial record Leaf
            {
                private Result<bool> Execute() => Flow.Ok(Bridge.Sender.QueryAsync(new Request()).IsCompleted);
            }
            """, reference: reference);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal(!aliasOnly, run.Input.GetTypeByMetadataName("Mocha.Mediator.ISender") is not null);
        Assert.Equal(
            [("FOAM207", "Bridge.Sender.QueryAsync"), ("FOAM207", ".QueryAsync"),
                ("FOAM207", "Bridge.Handler.HandleAsync"),
                ("FOAM207", "Bridge.Overriding.HandleAsync")],
            issues.Select(issue => (issue.Id,
                issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                    .ToString(issue.Location.SourceSpan))));
        await run.GetSnapshot(caseName, diagnostics: issues)
            .Add(aliasOnly ? "RealMocha" : "global", "Mocha.Mediator.Abstractions reference alias")
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("WithMocha", true)]
    [InlineData("WithoutMocha", false)]
    public async Task Analyze_Should_AllowSameNamedCalls_When_TheHandlerInterfaceIsUnrelated(
        string caseName,
        bool withMocha)
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using System.Threading;
            using System.Threading.Tasks;
            namespace App;
            public interface IQueryHandler
            {
                ValueTask<int> HandleAsync(CancellationToken cancellationToken);
            }
            [Step] public partial record Read(IQueryHandler? Handler)
            {
                private IStep<bool> Execute() => Flow.Ok(Handler?.HandleAsync(default).IsCompleted ?? false);
            }
            """, withMocha: withMocha);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
        await run.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("OwnerAlias", "using Owner = Area.Read;", "M.IQuery<Owner.Result>")]
    [InlineData("ResponseAlias", "using Response = Area.Read.Result;", "M.IQuery<Response>")]
    [InlineData("ContractAlias", "using Contract = Mocha.Mediator.IQuery<Area.Read.Result>;", "Contract")]
    public async Task Generate_Should_RegisterAnAliasedResult_When_TheResponseBelongsToTheMessage(
        string caseName,
        string alias,
        string contract)
    {
        // arrange
        var test = new CompilationTest(Steps + """

                [Step] public partial record Read(int Id)
                {
                    private IStep<int> Execute() => S.Load(Id);
                }
                """,
            withMocha: true);
        test.Add(
            $$"""
            using M = Mocha.Mediator;
            {{alias}}
            namespace Area;
            public partial record Read : {{contract}};
            """, "Message.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var handler = run.Output.GetTypeByMetadataName("Area.Read+Handler");
        var handleMethod =
            Assert.IsType<IMethodSymbol>(Assert.Single(handler!.GetMembers("HandleAsync")), exactMatch: false);
        Assert.Equal("System.Threading.Tasks.ValueTask<Area.Read.Result>", handleMethod.ReturnType.ToString());
        await run.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Qualified", "Other.Result", "Area.Other.Result")]
    [InlineData("Unqualified", "Result", "Result")]
    public async Task Inspect_Should_RejectAnUnresolvedResult_When_TheResponseDoesNotReferToTheMessage(
        string caseName,
        string response,
        string displayName)
    {
        // arrange
        var test = new CompilationTest(Steps, withMocha: true);
        test.Add($$"""
            using M = Mocha.Mediator;
            namespace Area;
            public record Other;
            [Foam.Step] public partial record Read : M.IQuery<{{response}}>
            {
                private Foam.Result<int> Execute() => Foam.Flow.Ok(1);
            }
            """, "Read.cs");

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal(
            ("FOAM601", $"Message 'Read' cannot expose response '{displayName}'. Execute produces 'int' and can fail with 'none'. "
                + "Use the generated result as the response: 'IQuery<Read.Result>'. Do not discard declared failures to keep a response-free command. "
                + "See https://chillicream.com/docs/foam/diagnostics/foam601 or docs/diagnostics/foam601.md in the Foam package."),
            (issue.Id, issue.GetMessage()));
        Assert.Null(run.Output.GetTypeByMetadataName("Area.Read+Handler"));
        await run.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("OpenQuery.Result", OpenErrorMap, "FOAM601")]
    [InlineData("int", OpenErrorMap, "FOAM601")]
    [InlineData("OpenQuery.Result", "S.Nope()", "FOAM210")]
    public async Task Generate_Should_RejectTheMessage_When_ItsErrorContractCannotBeVerified(
        string response, string body, string diagnostic)
    {
        // arrange
        var test = new CompilationTest(Steps + $$"""

            public record Gone;
            [Step] public sealed partial record OpenQuery(int Id) : M.IQuery<{{response}}>
            {
                private IStep<int> Execute() => {{body}};
            }
            """, withMocha: true);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal(diagnostic, issue.Id);
        Assert.Equal(DiagnosticSeverity.Error, issue.Severity);
        if (diagnostic == "FOAM601")
        {
            Assert.Contains("Foam cannot determine every error type", issue.GetMessage(), StringComparison.Ordinal);
            Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(d => d.Severity >= DiagnosticSeverity.Warning));
        }

        var query = run.Output.GetTypeByMetadataName("Area.OpenQuery")!;
        Assert.DoesNotContain(query.AllInterfaces, i => i.Name == "IStep" && i.Arity == 2);
        Assert.Null(run.Output.GetTypeByMetadataName("Area.OpenQuery+Error"));
        Assert.Null(run.Output.GetTypeByMetadataName("Area.OpenQuery+Handler"));
        Assert.DoesNotContain(run.Result.GeneratedSources, source => source.HintName == "Foam.Mocha.Module.g.cs");
    }

    [Theory]
    [InlineData("new Upstream.Open(Id, new Missing()).OrElse(error => error switch { _ => Ok(1) })", "Never")]
    [InlineData("new Upstream.Open(Id, new Missing()).OrElse(_ => S.Change(1))", "Never")]
    [InlineData("new Upstream.Open(Id, new Missing()).MapError(_ => new Gone())", "Error")]
    [InlineData("S.Load(Id).MapError(_ => Replacement).MapError(_ => new Gone())", "Error")]
    public async Task Generate_Should_EmitTheMessageHandler_When_AllOpenErrorsAreHandled(string body, string errorType)
    {
        // arrange
        var upstream = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            namespace Upstream;
            public record Missing;
            [Step] public partial record Lookup(int Id)
            {
                private Result<int> Execute() => Id == 0 ? Error(new Missing()) : Ok(Id);
            }
            [Step] public partial record Open(int Id, object Replacement)
            {
                private IStep<int> Execute() => new Lookup(Id).MapError(_ => Replacement);
            }
            """).Run();
        upstream.AssertValid();
        var test = new CompilationTest(
            Steps
                + $$"""

                public record Gone;
                [Step] public sealed partial record ClosedQuery(int Id, object Replacement) : M.IQuery<ClosedQuery.Result>
                {
                    private IStep<int> Execute() => {{body}};
                }
                """,
            withMocha: true,
            reference: upstream.EmitReference());

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.NotNull(run.Output.GetTypeByMetadataName("Area.ClosedQuery+Handler"));
        var query = run.Output.GetTypeByMetadataName("Area.ClosedQuery")!;
        var step = Assert.Single(query.AllInterfaces.Where(static type => type is { Name: "IStep", Arity: 2 }));
        Assert.Equal(errorType, step.TypeArguments[1].Name);
    }

    [Theory]
    [InlineData("CommandDropsError", "M.ICommand<int>", "private IStep<int> Execute() => S.Load(1);", "FOAM601")]
    [InlineData(
        "QueryDropsError",
        "M.IQuery<int>",
        "private Result<int> Execute() => Error(new Missing());",
        "FOAM601")]
    [InlineData("WrongResponse", "M.IQuery<string>", "private Result<int> Execute() => Ok(1);", "FOAM601")]
    [InlineData("CommandDropsValue", "M.ICommand", "private Result<int> Execute() => Ok(1);", "FOAM601")]
    [InlineData(
        "VoidCommandDropsError",
        "M.ICommand",
        "private Result<Unit> Execute() => Error(new Missing());",
        "FOAM601")]
    [InlineData("DualContract", "M.ICommand<int>, M.IQuery<int>", "private Result<int> Execute() => Ok(1);", "FOAM602")]
    [InlineData("ScopedDependency", "M.IQuery<int>", "private Result<int> Execute([Scoped] Missing scope) => Ok(1);", "FOAM502")]
    [InlineData("HandlerCollision", "M.IQuery<int>", "private Result<int> Execute() => Ok(1); public class Handler;", "FOAM107")]
    [InlineData("ErrorCollision", "M.IQuery<Test.Result>", "private Result<int> Execute() => Ok(1); public class Error;", "FOAM107")]
    public async Task Inspect_Should_RejectAnUnsafeEntryPoint_When_DeclaringAStepMessage(
        string caseName,
        string contract,
        string body,
        string expected)
    {
        // arrange
        var test = new CompilationTest(Steps + $$"""

            [Step] public partial record Test : {{contract}}
            {
                {{body}}
            }
            """, withMocha: true);

        // act
        var result = test.Run();

        // assert
        Assert.Equal(expected, Assert.Single(result.GeneratorDiagnostics).Id);
        await result.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(
        "StepPrecondition",
        "[Step, Requires<Missing>] partial record Read : M.IQuery<int> { private Result<int> Execute() => Ok(1); }",
        "FOAM603")]
    [InlineData(
        "ParameterPrecondition",
        "[Step] partial record Read([Requires<Missing>] int Id) : M.IQuery<int> { private Result<int> Execute() => Ok(Id); }",
        "FOAM603")]
    [InlineData(
        "Wrapper",
        "[Step] partial record Read(IStep<int> Next) : M.IQuery<int> { private IStep<int> Execute() => Next; }",
        "FOAM505")]
    [InlineData(
        "GenericLeafValue",
        "[Step] partial record Read<T>(int Id) : M.IQuery<int> { private int Execute() => Id; }",
        "FOAM505")]
    [InlineData(
        "GenericLeafResult",
        "[Step] partial record Read<T>(int Id) : M.IQuery<int> { private Result<int> Execute() => Ok(Id); }",
        "FOAM505")]
    [InlineData(
        "ScopedDependency",
        "[Step] partial record Read : M.IQuery<int> { private IStep<int> Execute() => new RequiresResource(); }",
        "FOAM502")]
    public async Task Inspect_Should_CheckMessageBoundaries_When_AnInterfaceMarksAStep(
        string caseName,
        string source,
        string expected)
    {
        // arrange
        var test = new CompilationTest(Steps + """

            [Step] partial record RequiresResource { private Result<int> Execute([Scoped] Missing resource) => Ok(1); }
            """ + "\n" + source, withMocha: true);

        // act
        var result = test.Run();

        // assert
        Assert.Equal(expected, Assert.Single(result.GeneratorDiagnostics).Id);
        await result.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("int Id", "Message 'Read' requires 'Area.Missing' on its result. ")]
    [InlineData(
        "[Requires<Available>] int Id",
        "Message 'Read' requires 'Area.Available' at entry and 'Area.Missing' on its result. ")]
    public async Task Inspect_Should_ReportFoam603_When_TheMessageRequiresACheckOnItsResult(
        string inputs,
        string message)
    {
        // arrange
        var test = new CompilationTest(
            Steps
                + $$"""

                public sealed class Available;

                [Step] public sealed partial record Read({{inputs}}) : M.IQuery<int>
                {
                    [return: Requires<Missing>]
                    private int Execute() => Id;
                }
                """,
            withMocha: true);

        // act
        var issues = await test.Run().AnalyzeAsync();

        // assert
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM603", issue.Id);
        var explanation = inputs.StartsWith('[')
            ? "Mocha neither supplies the entry proof nor checks the result. Establish both inside 'Read.Execute'."
            : "Mocha gives the result to the sender without that check. Check it inside 'Read.Execute'.";
        Assert.Equal(message + explanation + DiagnosticMessages.Docs("FOAM603"), issue.GetMessage());
    }

    [Theory]
    [InlineData("[Step, Requires<Missing>] public readonly partial record struct Read(int Id)")]
    [InlineData("[Step] public readonly partial record struct Read([Requires<Missing>] int Id)")]
    public async Task Inspect_Should_ReportOnlyTheMessageError_When_AHandlerReceivesAGuardedMessage(string declaration)
    {
        // arrange
        var test = new CompilationTest(
            Steps + "\n" + declaration + " : M.ICommand<int> { private int Execute() => Id; }",
            withMocha: true);

        // act
        var issues = await test.Run().AnalyzeAsync();

        // assert
        Assert.Equal("FOAM603", Assert.Single(issues).Id);
    }

    [Theory]
    [InlineData("Read<T>(int Id) : M.IQuery<string> { private int Execute() => Id; }")]
    [InlineData("Read<T>(int Id) : M.ICommand { private Result<int> Execute() => Error(new Missing()); }")]
    [InlineData("Read<T>([Requires(nameof(T))] int Id) : M.IQuery<string> { private Result<T> Execute() => default; }")]
    [InlineData("Read<T>(int Id) : M.ICommand<int>, M.IQuery<string> { private int Execute() => Id; }")]
    [InlineData("Read<T>(int Id) : M.ICommand<int>, M.IQuery<int> { private int Execute() => Id; }")]
    [InlineData("Read<T>(int Id) : M.IQuery<string> { private IStep<int> Execute() => S.Load(Id); }")]
    [InlineData("Read<T>(IStep<T> Next) : M.IQuery<string> { private IStep<T> Execute() => Next; }")]
    public async Task Inspect_Should_ReportOnlyTheGenericStep_When_ItsMessageInterfacesDoNotFitEither(string step)
    {
        // arrange
        var test = new CompilationTest(Steps + "\n[Step] public sealed partial record " + step, withMocha: true);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        var issue = Assert.Single(diagnostics);
        Assert.Equal("FOAM505", issue.Id);
        Assert.Contains("Move the message interface to a ", issue.GetMessage(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generate_Should_DiscoverAliasedAndInheritedInterfaces_When_DeclaredOnAnotherPart()
    {
        // arrange
        var test = new CompilationTest(Steps + """

                [Step] public sealed partial record Read(int Id)
                {
                    private IStep<int> Execute() => S.Load(Id);
                }
                """,
            name: "Demo.Projects",
            withMocha: true);
        test.Add(
            """
            using M = Mocha.Mediator;
            namespace Area;
            public interface IRequest<T> : M.IQuery<T>;
            public sealed partial record Read : IRequest<Read.Result>;
            """, "Message.cs");

        // act
        var result = test.Run();

        // assert
        result.AssertValid();
        Assert.Empty(await result.AnalyzeAsync());
        var error = result.Output.GetTypeByMetadataName("Area.Read+Error")!;
        Assert.Equal(["Missing"], error.GetUnionCaseFactories().SelectMany(c => c.Parameters).Select(p => p.Type.Name));
        await result.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_ChangeOnlyRegistration_When_TheModuleIsRenamed()
    {
        // arrange
        var test = new CompilationTest(Steps + """

                [Step] public partial record Read(int Id) : M.IQuery<Read.Result>
                {
                    private IStep<int> Execute() => S.Load(Id);
                }
                """,
            withMocha: true);
        test.Add("""[assembly: Mocha.Mediator.MediatorModule("Before")]""", "Module.cs");
        var before = test.Run();
        before.AssertValid();

        // act
        test.Replace("Module.cs", """[assembly: Mocha.Mediator.MediatorModule("After")]""");
        var result = test.Run();

        // assert
        result.AssertValid();
        Assert.Equal(1, result.Count("Foam.Mocha.Module", IncrementalStepRunReason.Modified));
        Assert.Equal(1, result.Count("Foam.Root.Sources", IncrementalStepRunReason.Cached));
        Assert.Equal(2, result.Count("Foam.Leaf.Sources", IncrementalStepRunReason.Cached));
        var registration = result.Output.GetTypeByMetadataName(
            "Microsoft.Extensions.DependencyInjection.FoamAfterStepsMediatorExtensions");
        Assert.Single(registration!.GetMembers("AddAfterSteps"));
        await result.GetSnapshot(previous: before).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_KeepRegistrationCached_When_OnlyAResponseContractChanges()
    {
        // arrange
        var source = Steps + """

                public record Gone;
                [Step] public sealed partial record Read(int Id) : M.IQuery<Read.Result>
                {
                    private IStep<int> Execute() => S.Load(Id);
                }
                """;
        var test = new CompilationTest(source, withMocha: true);
        var before = test.Run();

        // act
        test.Replace("Steps.cs", source.Replace("new Missing()", "new Gone()"));
        var after = test.Run();

        // assert
        before.AssertValid();
        after.AssertValid();
        Assert.Equal(before.GetSource("Foam.Mocha.Module"), after.GetSource("Foam.Mocha.Module"));
        Assert.Equal(1, after.Count("Foam.Mocha.Module", IncrementalStepRunReason.Cached));
        await after.GetSnapshot(previous: before).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_IgnoreSimilarNames_When_MochaIsAbsent()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            namespace Mocha.Mediator { public interface IQuery<T>; public interface IMediatorHostBuilder; }
            [Step] partial record Read : Mocha.Mediator.IQuery<int>
            {
                private Result<int> Execute() => Flow.Ok(1);
            }
            """);

        // act
        var result = test.Run();

        // assert
        result.AssertValid();
        Assert.Equal(["Foam.Leaf.Read.g.cs"], result.Result.GeneratedSources.Select(source => source.HintName));
        await result.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_IgnoreOrdinarySteps_When_MochaIsPresent()
    {
        // arrange
        var test = new CompilationTest(Steps + """

            public interface IQuery<T>;
            [Step] public partial record NotAMessage : IQuery<int>
            {
                private Result<int> Execute() => Ok(2);
            }
            """, withMocha: true);

        // act
        var result = test.Run();

        // assert
        result.AssertValid();
        Assert.Equal(
            ["Foam.Leaf.Area.NotAMessage.g.cs", "Foam.Leaf.Area.S.Change.g.cs", "Foam.Leaf.Area.S.Load.g.cs"],
            result.Result.GeneratedSources.Select(source => source.HintName).Order(StringComparer.Ordinal));
        await result.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }
}
