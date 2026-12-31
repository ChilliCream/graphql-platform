using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed partial class LogicalPlanTests
{
    private const string ReadDeclaration = """
        using Foam;
        namespace App;

        public record Missing;
        public interface IStore { }
        public interface IAlternate { }

        public static partial class S
        {
            [Step] public partial record Read(int Id)
            {
                private Result<int> Execute(IStore store) => Id > 0 ? Flow.Ok(Id) : Flow.Error(new Missing());
            }
        }

        """;

    [Fact]
    public async Task Generate_Should_MatchFreshOutput_When_AContinuationCallIsIncompleteAndRepaired()
    {
        // arrange
        var test = new CompilationTest("using static App.SExtensions;\n" + ReadDeclaration);
        const string path = "Inspect.cs";
        const string source = """
            using Foam;
            using static App.SExtensions;
            namespace App;
            [Step] public partial record Inspect(int Id)
            {
                private IStep<int> Execute() => Read(Id).Then(Id => Read(Id));
            }
            """;
        test.Add(source, path);
        var original = test.Run();

        // act
        test.Replace(path, source.Replace("Id => Read(Id)", "Id => Read(Id, )", StringComparison.Ordinal));
        var incomplete = test.Run();
        var fresh = test.RunFresh();
        test.Replace(path, source);
        var repaired = test.Run();

        // assert
        Assert.Equal(Sources(fresh), Sources(incomplete));
        Assert.Equal(Diagnostics(fresh), Diagnostics(incomplete));
        Assert.Equal(Sources(original), Sources(repaired));
        repaired.AssertValid();
        await repaired.GetSnapshot(previous: incomplete, includePreviousDiagnostics: true)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);

        static IEnumerable<(string Hint, string Source)> Sources(RunResult run)
            => run.Result.GeneratedSources.OrderBy(source => source.HintName, StringComparer.Ordinal)
                .Select(source => (source.HintName, source.SourceText.ToString()));

        static IEnumerable<string> Diagnostics(RunResult run)
            => run.Input.GetParseDiagnostics(TestContext.Current.CancellationToken).Concat(run.GeneratorDiagnostics)
                .Select(diagnostic => diagnostic.ToString());
    }

    private static PlanNode ReadPlan(RunResult run, string typeName)
        => InspectPlanType(run, typeName, static type =>
        {
            var plan = type.GetProperty("Plan", BindingFlags.Static | BindingFlags.Public)!.GetValue(null)!;
            return (PlanNode)plan.GetType().GetProperty("Root")!.GetValue(plan)!;
        });

    private static T InspectPlanType<T>(RunResult run, string typeName, Func<Type, T> inspect)
    {
        run.AssertValid();
        using var image = new MemoryStream();
        var result = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        image.Position = 0;
        var context = new AssemblyLoadContext(nameof(LogicalPlanTests), isCollectible: true);
        try
        {
            return inspect(context.LoadFromStream(image).GetType(typeName, throwOnError: true)!);
        }
        finally
        {
            context.Unload();
        }
    }
}
