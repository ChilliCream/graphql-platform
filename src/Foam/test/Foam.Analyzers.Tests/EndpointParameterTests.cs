using System.Collections.Immutable;
using Foam.Analyzers.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Tests;

public sealed class EndpointParameterTests
{
    private const string Hint = "Foam.AspNetCore.EndpointParameters";

    [Theory]
    [InlineData("MapGet")]
    [InlineData("MapPost")]
    [InlineData("MapPut")]
    [InlineData("MapPatch")]
    [InlineData("MapDelete")]
    public void Generate_Should_KeepTheParameterTypes_When_AHandlerReturnsAStepOfTheProject(string map)
    {
        // arrange
        var test = Compile($"app.{map}(\"/{{id}}\", (int id, string name) => Find(id));");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["global::System.Int32", "global::System.String"], KeptTypes(run));
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_KeepTheParameterType_When_AFactoryFeedsAGenericHelper()
    {
        // arrange
        var test = Compile(
            """app.MapGet("/", (Key key) => Find(key.Value).Tagged());""",
            """
            internal readonly record struct Key(int Value);
            internal static class Helpers
            {
                public static T Tagged<T>(this T step) where T : class => step;
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["global::Demo.Key"], KeptTypes(run));
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_KeepTheParameterType_When_TheReturnTypeInheritsFromAStep()
    {
        // arrange
        var test = Compile(
            """app.MapGet("/", (Key key) => new Derived(key.Value));""",
            """
            internal readonly record struct Key(int Value);
            [Step]
            internal partial record Open(int Id)
            {
                private int Execute() => Id;
            }
            internal sealed record Derived(int Id) : Open(Id);
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["global::Demo.Key"], KeptTypes(run));
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_WriteNoFile_When_AGenericHelperReturnsAnOrdinaryValue()
    {
        // arrange
        var test = Compile(
            """
            app.MapGet("/", (int id) => Same(id));
            static TValue Same<TValue>(TValue value) => value;
            """);

        // act
        var run = test.Run();

        // assert
        Assert.False(HasKeptTypes(run));
        run.AssertValid();
    }

    [Theory]
    [InlineData("""app.MapGet("/", (Key key) => new S.Find(key.Value));""")]
    [InlineData("""app.MapGet("/", (Key key) => FindKey(key)); static S.Find FindKey(Key key) => new(key.Value);""")]
    [InlineData("""app?.MapGet("/", (Key key) => Find(key.Value));""")]
    [InlineData("""app.MapGet("/", (System.Func<Key, S.Find>)((Key key) => Find(key.Value)));""")]
    [InlineData("""app.MapGet("/", ((Key key) => Find(key.Value))!);""")]
    [InlineData("""app.MapGet("/", delegate (Key key) { return Find(key.Value); });""")]
    public void Generate_Should_KeepTheParameterType_When_TheHandlerUsesAnAlternateForm(string endpoints)
    {
        // arrange
        var test = Compile(endpoints, "internal readonly record struct Key(int Value);");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["global::Demo.Key"], KeptTypes(run));
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_KeepThePropertyTypes_When_AParameterHasAsParameters()
    {
        // arrange
        var test = Compile(
            """app.MapGet("/", ([AsParameters] Query query) => Find(query.Id.Value));""",
            """
            internal class BaseQuery
            {
                public Key Id { get; set; }
            }
            internal sealed class Query : BaseQuery
            {
                public Tag[] Tags { get; set; } = [];
                public Sort? Sort { get; set; }
                private System.DateTime Hidden { get; }
                public static System.DateTimeOffset Static { get; }
            }
            internal readonly record struct Key(int Value);
            internal readonly record struct Sort(int Value);
            internal readonly record struct Tag(int Value);
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(
            ["global::Demo.Key", "global::Demo.Query", "global::Demo.Sort", "global::Demo.Tag"],
            KeptTypes(run));
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_KeepTheElementType_When_AParameterIsAnArrayOrNullable()
    {
        // arrange
        var test = Compile(
            """app.MapGet("/", (Key[] keys, Key? key, int? index) => Find(keys.Length + (index ?? 0)));""",
            "internal readonly record struct Key(int Value);");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["global::Demo.Key", "global::System.Int32"], KeptTypes(run));
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_WriteNoFile_When_TheProjectHasNoStepEndpoint()
    {
        // arrange
        var test = Compile("""app.MapGet("/", (int id) => id); app.MapGet("/text", () => "text");""");

        // act
        var run = test.Run();

        // assert
        Assert.False(HasKeptTypes(run));
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_WriteNoFile_When_ThePackageIsNotReferenced()
    {
        // arrange
        var test = Compile("""app.MapGet("/", (int id) => Find(id));""");
        test.RemoveReference(
            test.Compilation.References.Single(static reference =>
                Path.GetFileName(reference.Display) == "Foam.AspNetCore.dll"
            ));

        // act
        var run = test.Run();

        // assert
        Assert.False(HasKeptTypes(run));
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_SkipTheType_When_GeneratedCodeCannotNameIt()
    {
        // arrange
        var test = Compile(
            """
            app.MapGet("/", (int id, Private key, Local local, T item, Box<T> box, State state, IMarker marker) => Find(id));
            """,
            """
            file sealed record Local;
            internal sealed record Box<T>;
            internal enum State { Open }
            internal interface IMarker;
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["global::System.Int32"], KeptTypes(run));
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_KeepTheParameterType_When_NamedArgumentsAreReordered()
    {
        // arrange
        var test = Compile("""app.MapGet(handler: (System.Guid id) => Find(id.GetHashCode()), pattern: "/");""");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["global::System.Guid"], KeptTypes(run));
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_LeaveNoWarningInGeneratedCode_When_ParameterTypesAreObsoleteOrExperimental()
    {
        // arrange
        var test = Compile(
            """
            #pragma warning disable CS0612, EXP001
            app.MapGet("/", (Old old, Trial trial, [AsParameters] Query query) => Find(1));
            #pragma warning restore CS0612, EXP001
            """,
            """
            [System.Obsolete] internal sealed class Old;
            [System.Diagnostics.CodeAnalysis.Experimental("EXP001")] internal sealed class Trial;
            internal sealed class Query
            {
                #pragma warning disable CS0612, EXP001
                public Old? Old { get; set; }
                public Trial? Trial { get; set; }
                #pragma warning restore CS0612, EXP001
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["global::Demo.Old", "global::Demo.Query", "global::Demo.Trial"], KeptTypes(run));
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic =>
                    diagnostic.Location.SourceTree?.FilePath.EndsWith(Hint + ".g.cs", StringComparison.Ordinal) == true
                    && diagnostic.Severity >= DiagnosticSeverity.Warning
                ));
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_SuppressPreservationWarnings_When_ItKeepsAServiceParameterType()
    {
        // arrange
        var test = Compile(
            """app.MapGet("/", (Repository repository) => Find(repository.Count));""",
            """
            internal sealed class Repository
            {
                public int Count => 1;
                [System.Diagnostics.CodeAnalysis.RequiresUnreferencedCode("Uses reflection.")]
                [System.Diagnostics.CodeAnalysis.RequiresDynamicCode("Emits code.")]
                public void Load() { }
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["global::Demo.Repository"], KeptTypes(run));
        var tree = Assert.Single(
            run.Output.SyntaxTrees,
            static tree => tree.FilePath.EndsWith(Hint + ".g.cs", StringComparison.Ordinal));
        var token = TestContext.Current.CancellationToken;
        var keep = Assert.Single(tree.GetRoot(token).DescendantNodes().OfType<MethodDeclarationSyntax>());
        var method = run.Output.GetSemanticModel(tree).GetDeclaredSymbol(keep, token)!;
        Assert.Equal(
            ["IL2026", "IL2111", "IL3050"],
            method
                .GetAttributes()
                .Where(static attribute => attribute.AttributeClass?.Name == "UnconditionalSuppressMessageAttribute")
                .Select(static attribute => (string?)attribute.ConstructorArguments[1].Value)
                .OrderBy(static id => id, StringComparer.Ordinal));
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_KeepTheInterface_When_ItSuppliesAStaticBinder()
    {
        // arrange
        var test = Compile(
            """app.MapGet("/", (Key key) => Find(1));""",
            """
            internal interface IBinder<T> where T : class, new()
            {
                static System.Threading.Tasks.ValueTask<T?> BindAsync(HttpContext context) => new(new T());
            }
            internal sealed class Key : IBinder<Key>;
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["global::Demo.IBinder<global::Demo.Key>", "global::Demo.Key"], KeptTypes(run));
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_KeepTheInterface_When_ItSuppliesAStringParser()
    {
        // arrange
        var test = Compile(
            """app.MapGet("/", (Key key, int count) => Find(count));""",
            """
            internal interface IParser<T> where T : new()
            {
                static bool TryParse(string? text, out T value)
                {
                    value = new T();
                    return text is not null;
                }
            }
            internal sealed class Key : IParser<Key>;
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(
            ["global::Demo.IParser<global::Demo.Key>", "global::Demo.Key", "global::System.Int32"],
            KeptTypes(run));
        run.AssertValid();
    }

    [Fact]
    public async Task Suppress_Should_HideRDG015_When_TheCallBindsToAFoamOverload()
    {
        // arrange
        var run = Compile("""app.MapGet("/", (int id) => Find(id));""").Run();
        run.AssertValid();

        // act
        var issue = await AnalyzeRequestDelegateWarningAsync(run);

        // assert
        Assert.Equal("RDG015", issue.Id);
        Assert.True(issue.IsSuppressed);
    }

    [Theory]
    [InlineData("""app.MapGet("/", (int id) => id);""")]
    [InlineData("""app.MapPost("/outer", (int id) => { app.MapGet("/", (int i) => i); return Find(id); });""")]
    public async Task Suppress_Should_KeepRDG015_When_TheCallBindsToAspNetCore(string endpoints)
    {
        // arrange
        var run = Compile(endpoints).Run();
        run.AssertValid();

        // act
        var issue = await AnalyzeRequestDelegateWarningAsync(run);

        // assert
        Assert.Equal("RDG015", issue.Id);
        Assert.False(issue.IsSuppressed);
    }

    [Theory]
    [InlineData("""app.MapGet("/", (int id = 3) => Find(id));""")]
    [InlineData("""app.MapGet("/", ((int id = 3) => Find(id)));""")]
    [InlineData("""app.MapGet(handler: (int id = 3) => Find(id), pattern: "/");""")]
    [InlineData("""app?.MapGet("/", (int id = 3) => Find(id));""")]
    [InlineData("""app.MapGet("/", (System.Func<int, S.Find>)((int id = 3) => Find(id)));""")]
    [InlineData("""app.MapGet("/", ((int id = 3) => Find(id))!);""")]
    public async Task Suppress_Should_HideCS9099_When_TheHandlerOfAFoamEndpointHasADefault(string endpoints)
    {
        // arrange
        var run = Compile(endpoints).Run();

        // act
        var warning = await AnalyzeDefaultWarningAsync(run);

        // assert
        Assert.True(warning.IsSuppressed);
    }

    [Theory]
    [InlineData("""System.Func<int, int> other = (int id = 3) => id; app.MapGet("/", other);""")]
    [InlineData("""app.MapGet("/", (System.Func<int, int>)((int id = 3) => id));""")]
    [InlineData("""
        app.MapGet("/", (int id) =>
        {
            System.Func<int, int> other = (int value = 3) => value;
            return Find(other(id));
        });
        """)]
    public async Task Suppress_Should_KeepCS9099_When_TheLambdaIsNotTheFoamHandler(string endpoints)
    {
        // arrange
        var run = Compile(endpoints).Run();

        // act
        var warning = await AnalyzeDefaultWarningAsync(run);

        // assert
        Assert.False(warning.IsSuppressed);
    }

    private static async Task<Diagnostic> AnalyzeDefaultWarningAsync(RunResult run)
    {
        var diagnostics = await run.Output.WithAnalyzers([new StepEndpointSuppressor()], SuppressionOptions())
            .GetAllDiagnosticsAsync(TestContext.Current.CancellationToken);
        Assert.Empty(diagnostics.Where(static issue => issue.Severity == DiagnosticSeverity.Error));
        return Assert.Single(diagnostics, static issue => issue.Id == "CS9099");
    }

    private static string[] KeptTypes(RunResult run)
        => CSharpSyntaxTree
            .ParseText(run.GetSource(Hint))
            .GetRoot(TestContext.Current.CancellationToken)
            .DescendantNodes()
            .OfType<TypeOfExpressionSyntax>()
            .Select(static expression => expression.Type.ToString())
            .ToArray();

    private static bool HasKeptTypes(RunResult run)
        => run.Result.GeneratedSources.Any(static source => source.HintName == Hint + ".g.cs");

    private static async Task<Diagnostic> AnalyzeRequestDelegateWarningAsync(RunResult run)
    {
        var diagnostics = await run.Output
            .WithAnalyzers([new RequestDelegateWarning(), new StepEndpointSuppressor()], SuppressionOptions())
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken);
        return Assert.Single(diagnostics);
    }

    private static CompilationWithAnalyzersOptions SuppressionOptions()
        => new(
            new AnalyzerOptions([]),
            onAnalyzerException: null,
            concurrentAnalysis: true,
            logAnalyzerExecutionTime: false,
            reportSuppressedDiagnostics: true);

    private static CompilationTest Compile(string endpoints, string types = "")
        => new(
            $$"""
            using Foam;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.AspNetCore.Http;
            using Microsoft.AspNetCore.Routing;
            using static Demo.SExtensions;

            namespace Demo;

            internal static class Routes
            {
                public static void Map<T>(IEndpointRouteBuilder app)
                {
                    {{endpoints}}
                }

                private sealed record Private;
            }

            public static partial class S
            {
                [Step]
                internal sealed partial record Find(int Id)
                {
                    private int Execute() => Id;
                }
            }

            {{types}}
            """,
            withAspNetCore: true);

#pragma warning disable RS1036, RS1041 // Test-only analyzer, loaded directly by the test host.
    // Stand in for RDG to test suppression on the final compilation, after the authored factory binds.
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    private sealed class RequestDelegateWarning : DiagnosticAnalyzer
    {
        private static readonly DiagnosticDescriptor s_warning = Diagnostic
            .Create(
                "RDG015",
                "ASP.NET Core",
                "Unable to bind the handler",
                DiagnosticSeverity.Warning,
                DiagnosticSeverity.Warning,
                isEnabledByDefault: true,
                warningLevel: 1)
            .Descriptor;

        public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => [s_warning];

        public override void Initialize(AnalysisContext context)
        {
            context.EnableConcurrentExecution();
            context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
            context.RegisterSyntaxNodeAction(Report, SyntaxKind.InvocationExpression);
        }

        private static void Report(SyntaxNodeAnalysisContext context)
        {
            if (context.Node is InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "MapGet" },
                    ArgumentList.Arguments: [_, { Expression: LambdaExpressionSyntax lambda }]
                })
            {
                context.ReportDiagnostic(Diagnostic.Create(s_warning, lambda.Body.GetLocation()));
            }
        }
    }
#pragma warning restore RS1036, RS1041
}
