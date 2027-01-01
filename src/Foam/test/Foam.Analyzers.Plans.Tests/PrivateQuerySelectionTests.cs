using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class PrivateQuerySelectionTests
{
    private const string OneFrom = "from _ in Authorization.Check<Writable>(stage)";
    private const string TwoFroms = OneFrom + " from n in Ok(1)";
    private const string Where = "from n in Ok(1) where Authorization.Check<Writable>(stage)";
    private const string NoCheck = "from _ in Ok()";
    private const string RecordClass = "sealed partial record";
    private const string RecordStruct = "readonly partial record struct";

    private const string Save = "Stages.Write.Save(1, stage)";
    private const string SaveTwice = "Stages.Write.Save(2, stage)";

    public static MatrixTheoryData<
        (string ReturnType, string ResultType, string Selection),
        string,
        string,
        bool
    > Selections
        => new(
            [
                ("void", "Unit", Save),
                ("Unit", "Unit", Save),
                ("int", "int", Save),
                ("int", "int", "(" + Save + ")"),
                ("int", "int", Save + "!"),
                ("int", "int", "stage.Id > 0 ? " + Save + " : " + SaveTwice),
                ("int", "int", "stage.Id switch { > 0 => " + Save + ", _ => " + SaveTwice + " }")
            ],
            [RecordClass, RecordStruct],
            [OneFrom, TwoFroms, Where],
            [false, true]);

    [Theory]
    [MemberData(nameof(Selections))]
    public async Task Run_Should_RunTheSelectedStep_When_AForeignExtensionSuppliesARecoveryType(
        (string ReturnType, string ResultType, string Selection) result,
        string record,
        string prefix,
        bool inHelper)
    {
        // arrange
        var body = result.ReturnType switch
        {
            "void" => "Stage.Written += Index * 7;",
            "Unit" => "Stage.Written += Index * 7; return default;",
            _ => "Stage.Written += Index * 7; return 9;"
        };
        var test = Create(
            record,
            result.ReturnType,
            result.ResultType,
            prefix,
            inHelper,
            body,
            selection: result.Selection);

        // act
        var observed = await RunAsync(test.Run(allowAuthoredErrors: true));

        // assert
        var expected = result.ResultType == "int" ? "ok:9:7" : "ok:Unit { }:7";
        Assert.Equal([expected, expected], observed);
    }

    [Theory]
    [InlineData(7, "ok:Unit { }:7")]
    [InlineData(0, "error:Refused { }:0")]
    public async Task Run_Should_PreserveTheSelectedOutcome_When_TheStepNeedsACheckAndScope(int id, string expected)
    {
        // arrange
        var test = Create(
            RecordStruct,
            "Result<Unit>",
            "Unit",
            OneFrom,
            inHelper: true,
            """
            if (Stage.Id == 0)
            {
                return Error(new Refused());
            }
            Stage.Written = scope.Value;
            return Ok();
            """,
            guarded: true,
            provideScope: true,
            id);

        // act
        var observed = await RunAsync(test.Run(allowAuthoredErrors: true));

        // assert
        Assert.Equal([expected, expected], observed);
    }

    [Theory]
    [InlineData(NoCheck, true, "FOAM401")]
    [InlineData(OneFrom, false, "FOAM501")]
    public async Task Analyze_Should_RejectTheSelectedStep_When_ItsRequirementsAreMissing(
        string prefix,
        bool provideScope,
        string expected)
    {
        // arrange
        var test = Create(
            RecordStruct,
            "void",
            "Unit",
            prefix,
            inHelper: true,
            "Stage.Written = scope.Value;",
            guarded: true,
            provideScope);

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal(expected, Assert.Single(issues, IsError).Id);
    }

    private static bool IsError(Diagnostic issue) => issue.Severity == DiagnosticSeverity.Error;

    private static async Task<string[]> RunAsync(RunResult run)
    {
        var token = TestContext.Current.CancellationToken;
        var diagnostics = await run.AnalyzeAsync();
        Assert.All(
            diagnostics.Concat(run.Output.GetDiagnostics(token)),
            issue => Assert.False(IsError(issue), issue.ToString()));
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream, cancellationToken: token);
        Assert.True(emit.Success, string.Join('\n', emit.Diagnostics));
        stream.Position = 0;
        var loader = new AssemblyLoadContext(nameof(PrivateQuerySelectionTests), isCollectible: true);
        try
        {
            var job = loader.LoadFromStream(stream).GetType("Shop.Job")!;
            return await (Task<string[]>)job.GetMethod("Probe")!.Invoke(null, null)!;
        }
        finally
        {
            loader.Unload();
        }
    }

    private static CompilationTest Create(
        string record,
        string returnType,
        string resultType,
        string prefix,
        bool inHelper,
        string body,
        bool guarded = false,
        bool provideScope = false,
        int id = 7,
        string selection = Save)
    {
        var query = $"{prefix} select {selection}";
        var helper = inHelper ? $"private IStep<{resultType}> SelectWrite(Stage stage) {{ return {query}; }}" : "";
        var execute = inHelper ? "SelectWrite(Stage)" : query.Replace("stage", "Stage", StringComparison.Ordinal);
        if (provideScope)
        {
            execute = $"Provide({execute}, new WriteScope(7))";
        }
        var test = new CompilationTest(
            $$"""
            global using System.Threading.Tasks;
            global using Foam;
            global using Unit = Foam.Unit;
            global using static Foam.Flow;
            namespace Shop;

            public sealed record Stage(int Id)
            {
                public int Written { get; set; }
            }
            public sealed record Refused;
            public sealed record Denied;
            public sealed record WriteScope(int Value);
            public sealed class Writable;
            public sealed record SearchVector;
            public static class SearchVectorExtensions
            {
                public static SearchVector Save(this SearchVector vector, string token) => vector;
                public static SearchVector Save(this SearchVector vector, string[] tokens) => vector;
            }

            public static partial class Authorization
            {
                [Step] public readonly partial record struct Check<T>([Proves(nameof(T))] Stage Stage)
                {
                    private async Task<Result<Unit>> Execute()
                    {
                        await Task.Yield();
                        return Stage.Id >= 0 ? Ok() : Error(new Denied());
                    }
                }
            }
            public static partial class Stages
            {
                {{(guarded ? "[Requires<WriteScope>]" : "")}}
                public static partial class Write
                {
                    [Step] internal {{record}} Save(
                        int Index, {{(guarded ? "[Requires<Writable>] " : "")}}Stage Stage)
                    {
                        private {{returnType}} Execute({{(guarded ? "[Scoped] WriteScope scope" : "")}}) { {{body}} }
                    }
                }
            }
            """,
            withRuntimeAsync: true,
            withImplementationOutput: true,
            languageVersion: Microsoft.CodeAnalysis.CSharp.LanguageVersion.LatestMajor);
        test.Add(
            $$"""
            namespace Shop;
            [Step] public sealed partial record Job(Stage Stage)
            {
                {{helper}}
                private IStep<{{resultType}}> Execute() => {{execute}};

                public static async Task<string[]> Probe()
                    => [await Run(Plan), await Run(Plan.RewriteWithoutCompiledMethods())];

                private static async Task<string> Run(Plan<Job, {{resultType}}> plan)
                {
                    var stage = new Stage({{id}});
                    var result = await StepRuntime.Default.RunAsync(plan, new Job(stage), default);
                    return result.IsOk
                        ? $"ok:{result.Value}:{stage.Written}"
                        : $"error:{result.Error.Value}:{stage.Written}";
                }
            }
            """,
            "Job.cs");
        return test;
    }
}
