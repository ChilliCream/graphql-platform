using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Tests;

public partial class RecoveryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_MatchRuntimeErrorTags_When_EquivalentTypesUseDifferentSyntax(bool useMetadata)
    {
        // arrange
        const string leaves = """
            using Foam;
            using static Foam.Flow;
            namespace Store;

            public record Wrapped<T>;

            [Step] public sealed partial record Load
            {
                private Result<int> Execute() => Error(new Wrapped<((string? Name, dynamic Value) Pair, nint Index)>[0]);
            }
            """;
        const string plans = """
            using Foam;
            using Store;
            using static Foam.Flow;
            namespace App;

            [Step] public sealed partial record Recovered
            {
                private IStep<int> Execute() => new Load()
                    .OrElse(failure => failure switch { Wrapped<((string, object) Item, System.IntPtr Id)>[] => Ok(42), _ => failure });
            }

            [Step] public sealed partial record Mapped
            {
                private IStep<int> Execute() => new Load()
                    .MapError(failure => failure switch { Wrapped<((string, object), nint)>[] => new Wrapped<(string? Name, object Value)>(), _ => failure });
            }

            [Step] public sealed partial record Translated
            {
                private IStep<int> Execute() => new Mapped().OrElse(failure => failure switch { Wrapped<(string, object)> => Ok(43), _ => failure });
            }

            [Step] public sealed partial record RejectNullableTag
            {
                private Result<int> Execute() => Error(new Wrapped<int?>());
            }

            [Step] public sealed partial record Distinct
            {
                private IStep<int> Execute() => new RejectNullableTag().OrElse(failure => failure switch { Wrapped<int> => Ok(44), _ => failure });
            }
            """;
        var dynamicReference = MetadataReference.CreateFromFile(typeof(DynamicAttribute).Assembly.Location);
        var producer = useMetadata ? new CompilationTest(leaves, "Store", dynamicReference).Run() : null;
        var test = new CompilationTest(plans, reference: producer?.EmitReference(metadataOnly: true) ?? dynamicReference);
        if (producer is null)
        {
            test.Add(leaves, "Store.cs");
        }
        var runtimeTest = WithoutGeneratedRecovery(test, "Distinct");
        var context = new AssemblyLoadContext(nameof(RecoveryTests), isCollectible: true);

        try
        {
            // act
            var run = test.Run();
            var diagnostics = await run.AnalyzeAsync();
            var storeAssembly = producer is null ? null : LoadAssembly(context, producer);
            var assembly = LoadAssembly(context, runtimeTest.Run());
            var successes = new List<(int Value, int ErrorCount)>();
            foreach (var name in new[] { "Recovered", "Translated" })
            {
                var step = assembly.GetType($"App.{name}", throwOnError: true)!;
                successes.Add(((await RunStepAsync(step)).Value, step.GetCustomAttribute<StepContractAttribute>()!.Errors.Length));
            }

            var mapped = assembly.GetType("App.Mapped", throwOnError: true)!;
            var distinct = assembly.GetType("App.Distinct", throwOnError: true)!;
            var wrapped = (storeAssembly ?? assembly).GetType("Store.Wrapped`1", throwOnError: true)!;
            var mappedType = wrapped.MakeGenericType(typeof((string, object)));
            var nullableType = wrapped.MakeGenericType(typeof(int?));

            // assert
            Assert.Empty(diagnostics);
            Assert.Equal("Wrapped<int>", RejectedRecoveryPattern(run));
            Assert.Equal([(42, 0), (43, 0)], successes);
            Assert.Equal([mappedType], mapped.GetCustomAttribute<StepContractAttribute>()!.Errors);
            Assert.True(
                SymbolEqualityComparer.Default.Equals(
                    Assert.Single(DeclaredRecoveryErrors(run, "App.RejectNullableTag")),
                    Assert.Single(DeclaredRecoveryErrors(run, "App.Distinct"))));
            Assert.Equal(
                [mappedType, nullableType],
                new[]
                {
                    (await RunStepAsync(mapped)).Error.Type,
                    (await RunAuthoredRecoveryAsync(distinct)).Error.Type
                });
        }
        finally
        {
            context.Unload();
        }
    }

    private static string RejectedRecoveryPattern(RunResult run)
    {
        var issue = Assert.Single(CompilerIssues(run));
        Assert.Equal("CS8121", issue.Id);
        var span = issue.Location.GetMappedLineSpan();
        Assert.Equal("Steps.cs", span.Path);
        var text = run.Input.SyntaxTrees.Single(tree => tree.FilePath == span.Path).GetText(TestContext.Current.CancellationToken);
        return text.ToString(TextSpan.FromBounds(
            text.Lines.GetPosition(span.StartLinePosition), text.Lines.GetPosition(span.EndLinePosition)));
    }

    private static ITypeSymbol[] DeclaredRecoveryErrors(RunResult run, string name)
        => run.Output.GetTypeByMetadataName(name)!.GetAttributes()
            .Single(attribute => attribute.AttributeClass?.Name == nameof(StepContractAttribute))
            .ConstructorArguments[0].Values.Select(static value => (ITypeSymbol)value.Value!).ToArray();

    private static CompilationTest WithoutGeneratedRecovery(CompilationTest test, string record)
    {
        var fork = test.Fork();
        const string path = "Steps.cs";
        var source = test.Compilation.SyntaxTrees.Single(tree => tree.FilePath == path).ToString();
        var declaration = $"public sealed partial record {record}";
        fork.Replace(path, source.Replace($"[Step] {declaration}", declaration, StringComparison.Ordinal));
        return fork;
    }

    private static ValueTask<Result<int>> RunAuthoredRecoveryAsync(Type type)
    {
        var instance = Activator.CreateInstance(type);
        var step =
            (IStep<int>)
                type.GetMethod("Execute", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(instance, null)!;
        return TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);
    }
}
