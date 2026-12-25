using System.Runtime.Loader;
using Foam.Analyzers.FileBuilders;
using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

internal static class UnionCaseSymbols
{
    public static IEnumerable<IMethodSymbol> GetUnionCaseFactories(this INamedTypeSymbol union)
        => Assert.Single(union.GetTypeMembers("IUnionMembers")).GetMembers("Create").OfType<IMethodSymbol>();
}

public sealed class GeneratedUnionTests
{
    private const string Source = """
        using Foam;
        using static Foam.Flow;

        public sealed record Missing(int Id);
        public readonly record struct Denied(int Id);

        [Step]
        public sealed partial record Load(int Id)
        {
            private Result<int> Execute() => Id == 0 ? Error(new Missing(Id)) : Error(new Denied(Id));
        }
        """;

    [Fact]
    public void Generate_Should_WriteTheErrorAsAUnionStruct()
    {
        var run = new CompilationTest(Source).Run();

        run.AssertValid();
        var source = run.GetSource("Foam.Leaf.Load");
        Assert.DoesNotContain("union Error(", source);
        Assert.Contains("[global::System.Runtime.CompilerServices.Union]", source);
        Assert.Contains("public readonly struct Error", source);

        var error = run.Output.GetTypeByMetadataName("Load+Error")!;
        Assert.DoesNotContain(
            error.GetMembers(),
            member =>
                member is IPropertySymbol or IMethodSymbol { MethodKind: MethodKind.Ordinary }
                && member.DeclaredAccessibility == Accessibility.Public);
    }

    [Fact]
    public void Generate_Should_ShareReferenceStorageAcrossCases()
    {
        var run = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;

            public interface IProblem { }

            [Step]
            public sealed partial record Load(bool UseArray)
            {
                private Result<int> Execute() => UseArray ? Error(new int[1]) : Error<IProblem>(default!);
            }
            """).Run();

        run.AssertValid();
        var error = run.Output.GetTypeByMetadataName("Load+Error")!;
        var fields = error.GetMembers().OfType<IFieldSymbol>().ToArray();
        Assert.Equal(2, fields.Length);
        Assert.Single(fields, field => field.Type.SpecialType == SpecialType.System_Object);
        Assert.Single(fields, field => field.Type.SpecialType == SpecialType.System_Byte);
    }

    [Theory]
    [InlineData(255, true, "byte")]
    [InlineData(255, false, "byte")]
    [InlineData(256, true, "int")]
    [InlineData(256, false, "int")]
    public void Writer_Should_CompileAndMatchTheLastCase(int caseCount, bool isReference, string tagType)
    {
        using var writer = new CodeWriter();
        var cases = new UnionStructWriter.Case[caseCount];
        for (var i = 0; i < caseCount; i++)
        {
            var name = FormattableString.Invariant($"Case{i + 1}");
            cases[i] = new(name, isReference);
            writer.Line(
                isReference
                    ? $"public sealed record {name}(int Value);"
                    : $"public readonly record struct {name}(int Value);");
        }
        new UnionStructWriter(writer).Write("BoundaryUnion", "public", cases);
        var source = writer.ToString();
        var test = new CompilationTest(source);
        var last = cases[^1].Type;
        test.Add(
            $$"""
            public static class Caller
            {
                public static (int Last, int Empty) Check()
                {
                    BoundaryUnion last = new {{last}}(42);
                    return (Classify(last), Classify(default));
                }

                private static int Classify(BoundaryUnion value) => value switch
                {
                    {{last}} { Value: var payload } => payload,
                    null => -1,
                    _ => -2,
                };
            }
            """,
            "Caller.cs");

        using var image = new MemoryStream();
        var emission = test.Compilation.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emission.Success, string.Join(Environment.NewLine, emission.Diagnostics));
        Assert.DoesNotContain(emission.Diagnostics, diagnostic => diagnostic.Severity == DiagnosticSeverity.Warning);
        Assert.Contains($"private readonly {tagType} _tag;", source);
        if (isReference)
        {
            Assert.Contains($"private BoundaryUnion(object? value, {tagType} tag)", source);
            Assert.Contains($"_tag = value is null ? ({tagType})0 : tag;", source);
        }

        image.Position = 0;
        var context = new AssemblyLoadContext(nameof(GeneratedUnionTests), isCollectible: true);
        try
        {
            var caller = context.LoadFromStream(image).GetType("Caller", throwOnError: true)!;
            Assert.Equal((42, -1), Assert.IsType<(int, int)>(caller.GetMethod("Check")!.Invoke(null, null)));
        }
        finally
        {
            context.Unload();
        }
    }

    [Theory]
    [InlineData("Missing => 1, Denied => 2", true)]
    [InlineData("Missing => 1", false)]
    public void Switch_Should_CheckExhaustivenessAcrossErrorCases(string arms, bool exhaustive)
    {
        var test = new CompilationTest(Source);
        test.Add(
            $$"""
            public static class Caller
            {
                public static int Classify(Load.Error error) => error switch { {{arms}} };
            }
            """,
            "Caller.cs");

        var run = test.Run();

        Assert.Empty(run.GeneratorDiagnostics);
        var diagnostics = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);
        if (exhaustive)
        {
            Assert.Empty(diagnostics);
        }
        else
        {
            var warning = Assert.Single(diagnostics);
            Assert.Equal("CS8509", warning.Id);
            Assert.Equal("Caller.cs", warning.Location.SourceTree!.FilePath);
            Assert.Contains("Denied", warning.GetMessage());
        }
    }
}
