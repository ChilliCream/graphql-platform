using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed partial class RouteHandlerTests
{
    private const string LambdaAdvice = "Write the handler as a lambda that returns the step.";
    private const string MappingAdvice =
        "Foam runs steps from MapGet, MapPost, MapPut, MapPatch and MapDelete. Use one of these methods.";
    private const string OpenAdvice =
        "Foam cannot list the errors of 'IStep<int>'. Declare a [Step] whose Execute returns this expression, and return that step.";

    [Theory]
    [InlineData("MapGet(\"/\", (int id) => Find(id))", "MapGet")]
    [InlineData("MapMethods(\"/\", new[] { \"GET\" }, (int id) => Find(id))", "MapMethods")]
    public async Task Analyze_Should_ReportFOAM605_When_ThePackageIsNotReferenced(string mapping, string method)
    {
        // arrange
        var run = Compile($"app.{mapping};", withPackage: false).Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        AssertRouteError(run, issues, method, "The project does not reference 'Foam.AspNetCore'. Add the package.");
    }

    [Theory]
    [InlineData("app.Map(\"/\", (int id) => Find(id));", "Map")]
    [InlineData("app.MapMethods(\"/\", new[] { \"GET\" }, (int id) => Find(id));", "MapMethods")]
    [InlineData("app.MapFallback(\"/\", (int id) => Find(id));", "MapFallback")]
    public async Task Analyze_Should_ReportFOAM605_When_TheMethodHasNoStepOverload(string body, string method)
    {
        // arrange
        var run = Compile(body).Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        AssertRouteError(run, issues, method, MappingAdvice);
    }

    [Theory]
    [InlineData("async (int id) => { await Task.Yield(); return Find(id); }", "Task<Find>")]
    [InlineData("(int id) => new ValueTask<Find>(Find(id))", "ValueTask<Find>")]
    public async Task Analyze_Should_ReportFOAM605_When_TheHandlerIsAsync(string handler, string type)
    {
        // arrange
        var run = Compile($"app.MapGet(\"/\", {handler});").Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        AssertRouteError(
            run,
            issues,
            "MapGet",
            $"The handler returns '{type}'. Return the step without a task, and move the awaited work into a leaf.");
    }

    [Theory]
    [InlineData("Find(id).Map(x => x + 1)", "IStep<int>")]
    [InlineData("Find(id).Then(x => Find(x))", "IStep<int>")]
    [InlineData("FindMaybe(id).IfNull(() => Error(new Missing()))", "IStep<string>")]
    [InlineData("Find(id).OrElse(_ => Find(0))", "IStep<int>")]
    public Task Analyze_Should_ReportFOAM605_When_TheHandlerReturnsAChain(string expression, string type)
        => AssertOpenStepAsync(expression, type);

    [Theory]
    [InlineData("Forward(Find(id))", "Forward<int>")]
    [InlineData("Unknown(Find(id))", "Unknown")]
    public Task Analyze_Should_ReportFOAM605_When_TheHandlerReturnsAWrapperOrAStepWithUnknownErrors(
        string expression,
        string type)
        => AssertOpenStepAsync(expression, type);

    private static async Task AssertOpenStepAsync(string expression, string type)
    {
        // arrange
        var run = Compile($"app.MapGet(\"/\", (int id) => {expression});").Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        AssertRouteError(run, issues, "MapGet", OpenAdvice.Replace("IStep<int>", type, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Find", "", "(int id) => Find(id)")]
    [InlineData("FindStatic", "", "(int id) => FindStatic(id)")]
    [InlineData("FindLocal", "Find FindLocal(int id) => Find(id);", "(int id) => FindLocal(id)")]
    public async Task Analyze_Should_ReportFOAM605_When_TheHandlerIsAMethodGroup(
        string handler,
        string setup,
        string fix)
    {
        // arrange
        var findMethodGroup = handler == "Find";
        var run = Compile($"{setup}\napp.MapGet(\"/\", {handler});", findMethodGroup: findMethodGroup).Run();

        // act
        var issues = await run.AnalyzeAsync();
        var repaired = Compile($"{setup}\napp.MapGet(\"/\", {fix});", findMethodGroup: findMethodGroup).Run();

        // assert
        var issue = AssertRouteError(run, issues, "MapGet", $"'{handler}' is a method group. Write a lambda: '{fix}'.");
        Assert.Equal((handler, fix), (Span(issue), issue.Properties["foam.fix"]));
        repaired.AssertValid();
        Assert.Equal("StepEndpointRouteBuilderExtensions", Mapping(repaired).ContainingType.Name);
        Assert.Empty(await repaired.AnalyzeAsync());
    }

    [Fact]
    public async Task Analyze_Should_KeepTheLambdaOutOfTheFix_When_TheHandlerHasAttributesAndADefault()
    {
        // arrange
        var run = Compile(
                "app.MapGet(\"/\", Handlers.Read);",
                """
                public static class Handlers
                {
                    [Microsoft.AspNetCore.Authorization.Authorize(Policy = "admin")]
                    public static Find Read([FromHeader(Name = "X-Name")] string name = "none") => Find(name.Length);
                }
                """)
            .Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        var issue = AssertRouteError(
            run,
            issues,
            "MapGet",
            "'Handlers.Read' is a method group. Write a lambda: '(string name) => Handlers.Read(name)'. "
                + "Repeat the attributes and default values of 'Handlers.Read' on the lambda.");
        Assert.Equal("", issue.Properties["foam.fix"]);
    }

    [Fact]
    public async Task Analyze_Should_SuggestOnlyALambda_When_TheFactoryIsInAReferencedAssembly()
    {
        // arrange
        var library = new CompilationTest(
            """
            using Foam;
            namespace Library;

            public static partial class Readers
            {
                [Step]
                public sealed partial record Read(string? Name)
                {
                    private int Execute() => Name?.Length ?? 0;
                }
            }
            """,
            "Library").Run();
        var test = Compile("app.MapGet(\"/\", Read);");
        test.Add("global using static Library.ReadersExtensions;", "Imports.cs");
        test.AddReference(library.EmitReference());
        var run = test.Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        const string fix = "(string? name) => Read(name)";
        var issue = AssertRouteError(run, issues, "MapGet", $"'Read' is a method group. Write a lambda: '{fix}'.");
        Assert.Equal(fix, issue.Properties["foam.fix"]);
    }

    [Theory]
    [InlineData(
        "EndpointRouteBuilderExtensions.MapGet(app, handler: (int id) => Find(id), pattern: \"/\");",
        "app.MapGet")]
    [InlineData("app.MapGet(\"/\", (Delegate)((int id) => Find(id)));", "app.MapGet")]
    [InlineData(
        "app.MapGroup(\"/v1\").MapPost(\"/\", (Delegate)((int id) => Find(id)));",
        "app.MapGroup(\"/v1\").MapPost")]
    public Task Analyze_Should_SuggestUsingTheLambdaDirectly_When_TheCallAlreadyHasALambda(string body, string mapping)
        => AssertOrdinaryMappingAsync(
            body,
            mapping.EndsWith("MapPost", StringComparison.Ordinal) ? "MapPost" : "MapGet",
            $"Call '{mapping}' with the lambda itself.");

    [Theory]
    [InlineData(
        "bool flag = typeof(T) == typeof(int); app.MapGet(\"/\", flag ? (int id) => Find(id) : (int id) => Find(2));",
        LambdaAdvice)]
    [InlineData(
        "app.MapGet(\"/\", (int id) => id > 0 ? FindValue(id) : (FindValue?)null);",
        "Return a non-nullable step from the handler.")]
    [InlineData(
        "void MapStep<TStep>(Func<TStep> handler) where TStep : IStep<int> => app.MapGet(\"/\", handler); MapStep(() => Find(1));",
        "Foam cannot list the errors of 'TStep'. Declare a [Step] whose Execute returns this expression, and return that step.")]
    public Task Analyze_Should_ReportFOAM605_When_TheOrdinaryOverloadReturnsAnotherShapeOfStep(
        string body,
        string advice)
        => AssertOrdinaryMappingAsync(body, "MapGet", advice);

    [Fact]
    public async Task Analyze_Should_ReportFOAM605_When_TheHandlerHasMoreThanEightParameters()
    {
        // arrange
        var run = Compile(
                "app.MapGet(\"/\", (int a, int b, int c, int d, int e, int f, int g, int h, int i) => Find(a));")
            .Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        AssertRouteError(
            run,
            issues,
            "MapGet",
            "The handler has 9 parameters, and Foam supports 8. Group them in a type and mark the parameter with [AsParameters].");
    }

    [Fact]
    public Task Analyze_Should_ReportFOAM605_When_TheHandlerIsADelegateVariableOfAnotherShape()
        => AssertOrdinaryMappingAsync(
            "FindHandler handler = FindStatic; app.MapGet(\"/\", handler);",
            "MapGet",
            LambdaAdvice);

    [Fact]
    public Task Analyze_Should_ReportOnce_When_OneCallHasTwoCauses()
        => AssertOrdinaryMappingAsync(
            "app.MapMethods(\"/\", new[] { \"GET\" }, async (int id) => { await Task.Yield(); return Find(id); });",
            "MapMethods",
            MappingAdvice);

    [Theory]
    [InlineData("Find", "Omit the explicit return type so C# can select the Foam overload.")]
    [InlineData("IStep<int>", OpenAdvice)]
    public Task Analyze_Should_ReportFOAM605_When_TheLambdaExplicitlyNamesItsReturnType(string type, string advice)
        => AssertOrdinaryMappingAsync($"app.MapGet(\"/\", {type} (int id) => Find(id));", "MapGet", advice);

    private static async Task AssertOrdinaryMappingAsync(string body, string method, string advice)
    {
        // arrange
        var run = Compile(body).Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        AssertRouteError(run, issues, method, advice);
    }

    [Theory]
    [InlineData("app.MapGet(\"/\", () => Find(1));")]
    [InlineData("app.MapGet(\"/\", (int id) => S.Find(id));")]
    [InlineData("app.MapPost(\"/\", (int id) => Find(id));")]
    [InlineData("app.MapPut(\"/\", (int a, int b, int c, int d, int e, int f, int g, int h) => Find(a));")]
    [InlineData("app.MapGroup(\"/api\").MapPatch(\"/\", (int id) => { return Find(id); });")]
    [InlineData("app?.MapDelete(handler: (int id) => Find(id), pattern: \"/\");")]
    [InlineData("app.MapGet(\"/\", (Func<int, IStep<int, Never>>)(id => Find(id)));")]
    public async Task Analyze_Should_AcceptTheHandler_When_ItBindsToAFoamOverload(string body)
    {
        // arrange
        var run = Compile(body).Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Equal("StepEndpointRouteBuilderExtensions", Mapping(run).ContainingType.Name);
        Assert.Empty(issues);
    }

    [Theory]
    [InlineData("app.MapGet(\"/\", (int id) => id);")]
    [InlineData("app.MapGet(\"/\", FindResult);")]
    [InlineData("app.MapGet(\"/\", (int id) => TypedResults.Ok(Find(id)));")]
    public Task Analyze_Should_AcceptTheHandler_When_ItReturnsNoStep(string body)
        => AssertNoRouteDiagnosticsAsync(Compile(body));

    [Theory]
    [InlineData(
        "app.MapGet(\"/\", async (int id, IStepExecutor executor) => (await executor.ExecuteAsync(Find(id))).Value);")]
    [InlineData("app.MapGet(\"/\", (int id, IStepExecutor executor) => executor.ExecuteAsync((IStep<int>)Find(id)));")]
    public Task Analyze_Should_AcceptTheHandler_When_ItRunsTheStepWithTheExecutor(string body)
        => AssertNoRouteDiagnosticsAsync(Compile(body));

    [Fact]
    public Task Analyze_Should_AcceptTheCall_When_MapGetBelongsToAnotherClass()
        => AssertNoRouteDiagnosticsAsync(Compile("MapGet(\"/\", (int id) => Find(id));"));

    private static async Task AssertNoRouteDiagnosticsAsync(CompilationTest test)
    {
        // arrange
        var run = test.Run();

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
    }

    [Fact]
    public Task Analyze_Should_ReportNothing_When_TheProjectHasNoAspNetCore()
        => AssertNoRouteDiagnosticsAsync(
            new CompilationTest(
                """
                using Foam;

                public static class Routes
                {
                    private static void MapGet(string path, System.Delegate handler) { }
                    public static void Map() => MapGet("/", () => new Find());
                }

                [Step]
                public sealed partial record Find
                {
                    private int Execute() => 1;
                }
                """));

    [Fact]
    public Task Analyze_Should_ReportNothing_When_TheProjectHasNoFoam()
    {
        var test = new CompilationTest(
            """
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Routing;

            public static class Routes
            {
                public static void Map(IEndpointRouteBuilder app) => app.MapGet("/", () => 1);
            }
            """,
            withAspNetCore: true);
        DropReference(test, "Foam.dll");
        DropReference(test, "Foam.AspNetCore.dll");
        return AssertNoRouteDiagnosticsAsync(test);
    }

    private static Diagnostic AssertRouteError(RunResult run, Diagnostic[] issues, string method, string advice)
    {
        run.AssertValid();
        Assert.Equal("EndpointRouteBuilderExtensions", Mapping(run).ContainingType.Name);
        var issue = Assert.Single(issues);
        Assert.Equal(("FOAM605", DiagnosticSeverity.Error), (issue.Id, issue.Severity));
        Assert.Equal(
            $"'{method}' does not run the step that this handler returns. ASP.NET Core writes the step itself as JSON. "
                + advice
                + DiagnosticMessages.Docs("FOAM605"),
            issue.GetMessage());
        return issue;
    }

    private static IMethodSymbol Mapping(RunResult run)
    {
        var token = TestContext.Current.CancellationToken;
        var tree = run.Output.SyntaxTrees.Single(static item => item.FilePath == "Steps.cs");
        var model = run.Output.GetSemanticModel(tree);
        return Assert.Single(
            tree.GetRoot(token)
                .DescendantNodes()
                .OfType<InvocationExpressionSyntax>()
                .Select(node => model.GetSymbolInfo(node, token).Symbol)
                .OfType<IMethodSymbol>(),
            method =>
                method.ContainingType.Name is "EndpointRouteBuilderExtensions" or "StepEndpointRouteBuilderExtensions"
                && method.Parameters.Any(static parameter => parameter.Name == "handler"));
    }

    private static string Span(Diagnostic issue)
        => issue
            .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
            .ToString(issue.Location.SourceSpan);

    private static void DropReference(CompilationTest test, string file)
        => test.RemoveReference(
            test.Compilation.References.Single(reference => Path.GetFileName(reference.Display) == file));

    private static CompilationTest Compile(
        string body,
        string extra = "",
        bool withPackage = true,
        bool findMethodGroup = false)
    {
        const string find = "[Step] public sealed partial record Find(int Id) { private int Execute() => Id; }";
        var test = new CompilationTest(
            $$"""
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Foam;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Mvc;
            using Microsoft.AspNetCore.Routing;
            using static Foam.Flow;
            using static Demo.S;
            using static Demo.SExtensions;
            {{(findMethodGroup ? "using static Demo.LookupsExtensions;" : "")}}

            namespace Demo;

            public static class Routes
            {
                private static {{(findMethodGroup ? "Lookups.Find" : "Find")}} FindStatic(int id) => Find(id);
                private static Result<int> FindResult(int id) => Ok(id);
                private static void MapGet(string route, Delegate handler) { }

                public static void Map<T>(IEndpointRouteBuilder app)
                {
                    {{body}}
                }

                private sealed record Private;
                private enum PrivateColor { Red, Blue }

                private sealed record PrivateKey(int Value)
                {
                    public static bool TryParse(string? text, out PrivateKey key)
                    {
                        key = new(1);
                        return true;
                    }
                }
            }

            public static partial class S
            {
                [Step] public readonly partial record struct FindValue(int Id)
                {
                    private int Execute() => Id;
                }
            }

            {{($"public static partial class {(findMethodGroup ? "Lookups" : "S")} {{ {find} }}")}}

            public static partial class S
            {
                [Step] public sealed partial record FindMaybe(int Id)
                {
                    private string? Execute() => Id == 0 ? null : "found";
                }

                [Step] public sealed partial record Forward<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child;
                }

                [Step] public sealed partial record Unknown(IStep<int> Child)
                {
                    private IStep<int> Execute() => Child;
                }
            }

            public sealed record Missing;
            public delegate {{(findMethodGroup ? "Lookups.Find" : "Find")}} FindHandler(int id);
            {{extra}}
            """,
            withAspNetCore: true);
        if (!withPackage)
        {
            DropReference(test, "Foam.AspNetCore.dll");
        }

        return test;
    }
}
