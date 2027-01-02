using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class CallStepTypeTests
{
    private const string Library = """
        using System.Threading.Tasks;
        using Foam;
        namespace Library;

        public static partial class S
        {
            [Step] public sealed partial record Fetch
            {
                private async ValueTask<int> Execute() { await Task.Yield(); return 3; }
            }
        }
        """;

    private const string Leaves = """
        public static partial class S
        {
            [Step] public sealed partial record Read
            {
                private async Task<int> Execute() { await Task.Yield(); return 1; }
            }

            [Step] public sealed partial record Echo<T>(T Input)
            {
                private async Task<T> Execute() { await Task.Yield(); return Input; }
            }
        }
        """;

    private const string AsyncLeaf = "async Task<int> Execute() { await Task.Yield(); return 1; }";

    [Theory]
    [InlineData("new S.Read()", "new S.Echo<int>(2)", "new Library.S.Fetch()")]
    [InlineData("Read()", "Echo<int>(2)", "Fetch()")]
    public void Generate_Should_RecordStepTypeAndLocation_When_ACompositionCallsAsyncLeaves(
        string read,
        string echo,
        string fetch)
    {
        // arrange
        var producer = new CompilationTest(Library, "CallStepTypeLibrary").Run();
        var test = new CompilationTest(
            $$"""
            using System.Threading.Tasks;
            using Foam;
            using Library;
            using static App.SExtensions;
            using static Library.SExtensions;
            namespace App;

            {{Leaves}}

            [Step] public sealed partial record Pipeline
            {
                private IStep<int> Execute()
                    => from first in {{read}}
                       from second in {{echo}}
                       from third in {{fetch}}
                       select first + second + third;
            }
            """,
            reference: producer.EmitReference()).Run();

        // act
        var calls = ReadCalls(test, producer);

        // assert
        Assert.Equal(["App.S+Read at 24", "App.S+Echo`1[System.Int32] at 25", "Library.S+Fetch at 26"], calls);
    }

    [Theory]
    [InlineData("async Task<int> Execute() { await Task.Yield(); return 1; }")]
    [InlineData("int Execute() => 1;")]
    public void Generate_Should_RecordTheAliasedStepType_When_AConstructorArgumentConverts(string execute)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Threading.Tasks;
            using Foam;
            using Wide = App.Echo<long>;
            namespace App;

            [Step] public sealed partial record Echo<T>(T Input)
            {
                private {{execute}}
            }

            [Step] public sealed partial record Pipeline
            {
                private IStep<int> Execute() => new Wide(2);
            }
            """).Run();

        // act
        var calls = ReadCalls(test);

        // assert
        Assert.Equal(["App.Echo`1[System.Int64] at 13"], calls);
    }

    [Theory]
    [InlineData("@class", AsyncLeaf, "new S.@class()", "App.S+class at 23")]
    [InlineData("@class", AsyncLeaf, "@class()", "App.S+class at 23")]
    [InlineData("@class<T>(T Input)", AsyncLeaf, "new S.@class<int>(1)", "App.S+class`1[System.Int32] at 23")]
    [InlineData("@class", "int Execute() => 1;", "new S.@class()", "App.S+class at 23")]
    [InlineData("@class", "int Execute() => 1;", "@class()", "App.S+class at 23")]
    [InlineData(
        "@class",
        "Task<int> Execute(IService service) => Task.FromResult(1);",
        "@class()",
        "App.S+class at 23")]
    [InlineData("@class", "IStep<int> Execute() => new Read();", "new S.@class()", "App.S+class at 23, App.Read at 17")]
    [InlineData("@class", "IStep<int> Execute() => new Read();", "@class()", "App.S+class at 23, App.Read at 17")]
    public void Generate_Should_RecordTheStepType_When_AStepIsNamedLikeAKeyword(
        string declaration,
        string execute,
        string call,
        string expected)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Threading.Tasks;
            using Foam;
            using static App.SExtensions;
            namespace App;

            public interface IService;

            [Step] public sealed partial record Read
            {
                private int Execute() => 1;
            }

            public static partial class S
            {
                [Step] public sealed partial record {{declaration}}
                {
                    private {{execute}}
                }
            }

            [Step] public sealed partial record Pipeline
            {
                private IStep<int> Execute() => {{call}};
            }
            """).Run();

        // act
        var calls = ReadCalls(test);

        // assert
        Assert.Equal(expected, string.Join(", ", calls));
    }

    private static string[] ReadCalls(RunResult run, RunResult? producer = null)
    {
        run.AssertValid();
        var context = new AssemblyLoadContext(nameof(CallStepTypeTests), isCollectible: true);
        try
        {
            if (producer is not null)
            {
                Load(producer.Output);
            }

            var type = Load(run.Output).GetType("App.Pipeline", throwOnError: true)!;
            var plan = type.GetProperty("Plan")!.GetValue(null)!;
            var visitor = new CallVisitor();
            visitor.Visit((PlanNode)plan.GetType().GetProperty("Root")!.GetValue(plan)!);
            return [.. visitor.Calls];
        }
        finally
        {
            context.Unload();
        }

        Assembly Load(Compilation compilation)
        {
            using var image = new MemoryStream();
            var emit = compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Empty(emit.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning));
            image.Position = 0;
            return context.LoadFromStream(image);
        }
    }

    private sealed class CallVisitor : PlanVisitor
    {
        public List<string> Calls { get; } = [];

        protected override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
        {
            // Without a recorded step type, the call shows the type its factory is declared to return.
            Calls.Add($"{node.Contract?.StepType ?? typeof(TStep)} at {node.Location?.Line}");
            return base.VisitCall(node);
        }
    }
}
