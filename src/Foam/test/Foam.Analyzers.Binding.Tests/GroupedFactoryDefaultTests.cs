using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class GroupedFactoryDefaultTests
{
    private const string Defaults = """
        decimal Positive = 100m,
        decimal Negative = -3.25m,
        decimal Scaled = 1.50m,
        decimal Largest = decimal.MaxValue,
        decimal FromConst = Rate,
        decimal? Nullable = 100m,
        decimal? Missing = null,
        decimal Zero = 0m,
        decimal ScaledZero = 0.00m,
        decimal? NullableZero = 0m,
        int Last = 7
        """;

    private const string Library = $$"""
        using Foam;
        using static Foam.Flow;
        namespace Lib;

        public static partial class G
        {
            private const decimal Rate = 2.75m;

            [Step]
            public sealed partial record Pay(int N, {{Defaults}})
            {
                private decimal?[] Execute()
                    => [N, Positive, Negative, Scaled, Largest, FromConst, Nullable, Missing, Zero, ScaledZero, NullableZero, Last];
            }

            [Step]
            public sealed partial record Wrap(IStep<int> Child, {{Defaults}})
            {
                private IStep<decimal?[]> Execute()
                    => Child.Map(n => new decimal?[] { n, Positive, Negative, Scaled, Largest, FromConst, Nullable, Missing, Zero, ScaledZero, NullableZero, Last });
            }
        }
        """;

    [Theory]
    [InlineData("same project", "Pay(1)")]
    [InlineData("same project", "G.Pay(1)")]
    [InlineData("same project", "Ok(1).Wrap()")]
    [InlineData("source reference", "Pay(1)")]
    [InlineData("source reference", "G.Pay(1)")]
    [InlineData("source reference", "Ok(1).Wrap()")]
    [InlineData("implementation assembly", "Pay(1)")]
    [InlineData("implementation assembly", "G.Pay(1)")]
    [InlineData("implementation assembly", "Ok(1).Wrap()")]
    [InlineData("reference assembly", "Pay(1)")]
    [InlineData("reference assembly", "G.Pay(1)")]
    [InlineData("reference assembly", "Ok(1).Wrap()")]
    public async Task Execute_Should_PreserveDecimalDefaults_When_AGroupedFactoryOmitsTheInputs(
        string referenceKind,
        string call)
    {
        // arrange
        var source = $$"""
            using System.Threading.Tasks;
            using Foam;
            using Lib;
            using static Foam.Flow;
            using static Lib.GExtensions;
            namespace App;

            [Step]
            public sealed partial record Run
            {
                private IStep<decimal?[]> Execute() => {{call}};
            }

            public static class Probe
            {
                public static async Task<decimal?[]> ExecuteAsync()
                    => (await new StepExecutor().ExecuteAsync(new Run())).Value;
            }
            """;
        var (test, library) = Compile(source, Library, referenceKind);

        // act
        var run = test.Run();
        run.AssertValid();
        var context = new AssemblyLoadContext(nameof(GroupedFactoryDefaultTests), isCollectible: true);
        decimal?[] values;
        try
        {
            var probe = LoadProbe(run, library, context);
            values = await (Task<decimal?[]>)probe.GetMethod("ExecuteAsync")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }

        // assert
        Assert.Equal<decimal?>(
            [1m, 100m, -3.25m, 1.50m, decimal.MaxValue, 2.75m, 100m, null, 0m, 0.00m, 0m, 7m],
            values);
        Assert.Equal(decimal.GetBits(1.50m), decimal.GetBits(values[3]!.Value));
        Assert.Equal(decimal.GetBits(0.00m), decimal.GetBits(values[9]!.Value));
    }

    [Fact]
    public void Explain_Should_DescribeTheAuthoredInputs_When_AGroupedFactoryHasDecimalDefaults()
    {
        // arrange
        const string source = """
            using Foam;
            using Lib;
            namespace App;
            public static class Probe
            {
                public static string Explain() => G.Pay.Plan.Explain();
            }
            """;
        var (test, library) = Compile(source, Library, "reference assembly");
        var run = test.Run();
        run.AssertValid();
        var context = new AssemblyLoadContext(nameof(GroupedFactoryDefaultTests), isCollectible: true);

        try
        {
            var probe = LoadProbe(run, library, context);

            // act
            var explanation = (string)probe.GetMethod("Explain")!.Invoke(null, null)!;

            // assert
            Assert.StartsWith("G.Pay(int N, decimal Positive, decimal Negative, decimal Scaled, ", explanation);
            Assert.DoesNotContain(" = ", explanation, StringComparison.Ordinal);
        }
        finally
        {
            context.Unload();
        }
    }

    [Theory]
    [InlineData("same project", "Limit")]
    [InlineData("source reference", "limit")]
    [InlineData("implementation assembly", "limit")]
    [InlineData("reference assembly", "limit")]
    public void Report_Should_PreserveTheDefaultLiteral_When_AnOmittedInputNeedsACondition(
        string referenceKind,
        string input)
    {
        // arrange
        const string librarySource = """
            using Foam;
            namespace Lib;

            public sealed class Approved;
            public static partial class G
            {
                [Step]
                public sealed partial record Pay([Requires<Approved>] decimal Limit = 1.50m)
                {
                    private decimal Execute() => Limit;
                }
            }
            """;
        const string source = """
            using Foam;
            using static Lib.GExtensions;
            namespace App;

            [Step]
            public sealed partial record Run
            {
                private IStep<decimal> Execute() => Pay();
            }
            """;
        var (test, _) = Compile(source, librarySource, referenceKind);

        // act
        var diagnostic = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM403", diagnostic.Id);
        Assert.StartsWith(
            $"'Pay()' requires 'Approved' on input '{input}' with value '1.50M'.",
            diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("same project")]
    [InlineData("source reference")]
    [InlineData("implementation assembly")]
    [InlineData("reference assembly")]
    public async Task Execute_Should_MatchTheQualifiedFactory_When_NeighboringDefaultsAreOmitted(string referenceKind)
    {
        // arrange
        const string librarySource = """
            using System;
            using System.Runtime.CompilerServices;
            using Foam;
            namespace Lib;

            public enum Mode { Off, On }

            public static partial class G
            {
                [Step]
                public sealed partial record Inspect(
                    (string? Label, int Amount) Data,
                    [CallerMemberName] string Member = "missing",
                    [CallerFilePath] string File = "missing",
                    [CallerLineNumber] int Line = -1,
                    [CallerArgumentExpression(nameof(Data))] string Expression = "missing",
                    Mode Mode = Mode.On,
                    nint Count = 8,
                    DateTime Date = default,
                    string? Note = null)
                {
                    private object?[] Execute() => [Data.Label, Data.Amount, Member, File, Line, Expression, Mode == Mode.On, (long)Count, Date.Ticks, Note];
                }
            }
            """;
        const string source = """
            using System.Threading.Tasks;
            using Foam;
            using Lib;
            using static Lib.GExtensions;
            namespace App;

            public static class Probe
            {
                public static async Task<object?[][]> ExecuteAsync()
                {
                    var executor = new StepExecutor();
                    return [(await executor.ExecuteAsync(G.Inspect((null, 5)))).Value,
                            (await executor.ExecuteAsync(Inspect((null, 5)))).Value];
                }
            }
            """;
        var (test, library) = Compile(source, librarySource, referenceKind);

        // act
        var run = test.Run();
        run.AssertValid();
        var context = new AssemblyLoadContext(nameof(GroupedFactoryDefaultTests), isCollectible: true);
        object?[][] values;
        try
        {
            var probe = LoadProbe(run, library, context);
            values = await (Task<object?[][]>)probe.GetMethod("ExecuteAsync")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }

        // assert
        object?[] expected = [null, 5, "missing", "missing", -1, "missing", true, 8L, 0L, null];
        Assert.Equal(expected, values[0]);
        Assert.Equal(values[0], values[1]);
    }

    [Theory]
    [InlineData("same project")]
    [InlineData("source reference")]
    [InlineData("implementation assembly")]
    [InlineData("reference assembly")]
    public void Bind_Should_PreserveTupleNamesAndNullability_When_TheFactoryIsImported(string referenceKind)
    {
        // arrange
        const string librarySource = """
            using Foam;
            namespace Lib;
            public static partial class G
            {
                [Step]
                public sealed partial record Read((string? Name, string Code) Item, string? Description = null)
                {
                    private string Execute() => Item.Code;
                }
            }
            """;
        const string source = """
            using Lib;
            using static Lib.GExtensions;
            namespace App;
            public static class Probe
            {
                public static void Test()
                {
                    _ = G.Read((null, "code"));
                    _ = Read((null, "code"));
                }
            }
            """;
        var (test, _) = Compile(source, librarySource, referenceKind);

        // act
        var run = test.Run();
        run.AssertValid();
        var tree = run.Output.SyntaxTrees.Single(tree => tree.FilePath == "Steps.cs");
        var model = run.Output.GetSemanticModel(tree);
        var token = TestContext.Current.CancellationToken;
        var methods = tree.GetRoot(token)
            .DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Select(call => Assert.IsType<IMethodSymbol>(
                model.GetSymbolInfo(call, token).Symbol,
                exactMatch: false))
            .ToArray();

        // assert
        Assert.Equal(2, methods.Length);
        Assert.All(
            methods,
            method =>
            {
                var tuple = Assert.IsType<INamedTypeSymbol>(method.Parameters[0].Type, exactMatch: false);
                Assert.Equal(["Name", "Code"], tuple.TupleElements.Select(element => element.Name));
                Assert.Equal(
                    [NullableAnnotation.Annotated, NullableAnnotation.NotAnnotated],
                    tuple.TupleElements.Select(element => element.NullableAnnotation));
                Assert.Equal(NullableAnnotation.Annotated, method.Parameters[1].NullableAnnotation);
            });
    }

    [Fact]
    public void Generate_Should_RejectTheStepInput_When_ItUsesParams()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            public static partial class G
            {
                [Step]
                public sealed partial record Sum(params int[] Values)
                {
                    private int Execute() => Values.Length;
                }
            }
            """);

        // act
        var diagnostic = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM105", diagnostic.Id);
    }

    [Theory]
    [InlineData("same project")]
    [InlineData("source reference")]
    [InlineData("implementation assembly")]
    [InlineData("reference assembly")]
    public void Bind_Should_MatchTheQualifiedFactory_When_TheInputHasAnInteropDateTimeConstant(string referenceKind)
    {
        // arrange
        const string librarySource = """
            using System;
            using System.Runtime.CompilerServices;
            using System.Runtime.InteropServices;
            using Foam;
            namespace Lib;
            public static partial class G
            {
                [Step]
                public sealed partial record Read([Optional, DateTimeConstant(10)] DateTime Date)
                {
                    private long Execute() => Date.Ticks;
                }
            }
            """;
        const string source = """
            using Lib;
            using static Lib.GExtensions;
            namespace App;
            public static class Probe
            {
                public static void Test()
                {
                    _ = G.Read();
                    _ = Read();
                }
            }
            """;
        var (test, _) = Compile(source, librarySource, referenceKind);

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var diagnostics = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToArray();

        // assert
        Assert.Equal(["CS7036", "CS7036"], diagnostics.Select(diagnostic => diagnostic.Id));
    }

    private static (CompilationTest Test, RunResult? Library) Compile(string source, string librarySource, string kind)
    {
        if (kind == "same project")
        {
            var test = new CompilationTest(source, withImplementationOutput: true);
            test.Add(librarySource, "Library.cs");
            return (test, null);
        }

        var library = new CompilationTest(librarySource, "Library", withImplementationOutput: true).Run();
        library.AssertValid();
        var reference = kind switch
        {
            "source reference" => library.Output.ToMetadataReference(),
            "implementation assembly" => library.EmitReference(),
            "reference assembly" => library.EmitReference(metadataOnly: true),
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };
        return (new CompilationTest(source, reference: reference, withImplementationOutput: true), library);
    }

    private static Type LoadProbe(RunResult run, RunResult? library, AssemblyLoadContext context)
    {
        if (library is not null)
        {
            Load(library, context);
        }

        return Load(run, context).GetType("App.Probe", throwOnError: true)!;
    }

    private static Assembly Load(RunResult run, AssemblyLoadContext context)
    {
        using var image = new MemoryStream();
        var emit = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        image.Position = 0;
        return context.LoadFromStream(image);
    }
}
