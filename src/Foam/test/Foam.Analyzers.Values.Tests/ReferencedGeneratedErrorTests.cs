using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed partial class ReferencedGeneratedErrorTests
{
    private const string LibrarySteps = """
        [Step]
        public sealed partial record Allow([Ensures<Writable>] object Value)
        {
            private static bool IsWritable([Proves<Writable>] object value) => true;
            private IStep<Unit> Execute() => IsWritable(Value) ? Ok() : Error("unchecked");
        }

        [Step]
        public partial record Write<T>(REQUIREMENTVALUE_TYPE Value)CONSTRAINT
        {
            private RESULT_TYPE Execute() => RESULT_VALUE;
        }
        """;

    private const string ConsumerSteps = """
        [Step]
        public partial record Load(int Id)
        {
            private int Execute() => Id;
        }

        [Step]
        public partial record Deny(int Id)
        {
            private Result<int> Execute() => Id < 0 ? Error(new Denied(Id)) : Ok(Id);
        }
        """;

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, true, true)]
    [InlineData(true, true, false, true)]
    public async Task Generate_Should_InferTheTypeArgument_When_AReferencedFactoryTakesAGeneratedType(
        bool metadata,
        bool qualified,
        bool nested,
        bool aliased = false)
    {
        // arrange
        var legacyLibrary = CreateLibrary(grouped: false, nested);
        var groupedLibrary = CreateLibrary(grouped: true, nested);
        var legacy = CreateConsumer(
            Reference(legacyLibrary, metadata, aliased),
            grouped: false,
            qualified,
            guarded: nested,
            aliased);
        var grouped = CreateConsumer(
            Reference(groupedLibrary, metadata, aliased),
            grouped: true,
            qualified,
            guarded: nested,
            aliased);

        // act
        var control = legacy.Run(allowAuthoredErrors: true);
        var actual = grouped.Run(allowAuthoredErrors: true);

        // assert
        control.AssertValid();
        Assert.Empty(await control.AnalyzeAsync());
        actual.AssertValid();
        Assert.Empty(await actual.AnalyzeAsync());
        var controlPlan = control.GetSource("Foam.PlanNodes.Read.0");
        var actualPlan = actual.GetSource("Foam.PlanNodes.Read.0");
        var constructed = nested
            ? "global::System.Collections.Generic.List<global::S.Deny.Error>"
            : "global::S.Deny.Error";
        var qualifier = aliased ? "Storage::" : "global::";
        Assert.Contains($"{qualifier}Lib.Writes.Write<{constructed}>", actualPlan, StringComparison.Ordinal);
        Assert.Equal(ReadOperations(controlPlan), ReadOperations(actualPlan));
        await GenericCompositionTests.AssertRunsAsync(control, 5, Emit(legacyLibrary));
        await GenericCompositionTests.AssertRunsAsync(actual, 5, Emit(groupedLibrary));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Generate_Should_RejectTheTypeArgument_When_ItDoesNotMeetTheReferencedFactoryConstraint(bool metadata)
    {
        // arrange
        var library = CreateLibrary(grouped: true, nested: true, constraint: " where T : struct");
        var test = CreateConsumer(Reference(library, metadata), grouped: true, qualified: true);

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM206", issue.Id);
        Assert.DoesNotContain(run.Result.GeneratedSources, source => source.HintName == "Foam.PlanNodes.Read.0.g.cs");
    }

    [Theory]
    [InlineData(false, "")]
    [InlineData(false, "where Check(x)")]
    [InlineData(false, "where CheckAs<int>(x)")]
    [InlineData(false, "where Check(other)")]
    [InlineData(true, "")]
    [InlineData(true, "where Check(x)")]
    [InlineData(true, "where CheckAs<int>(x)")]
    [InlineData(true, "where Check(other)")]
    public async Task Generate_Should_KeepTheRequirement_When_TheImportedFactoryInfersAGeneratedType(
        bool nested,
        string check)
    {
        // arrange
        var library = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            namespace Lib;

            public sealed record Denied;
            public static partial class Errors
            {
                [Step]
                public partial record Deny
                {
                    private Result<int> Execute() => Error(new Denied());
                }
            }

            public static partial class Writes
            {
                [Step]
                public partial record Check<T>([Proves(nameof(T))] T Value)
                {
                    private void Execute() { }
                }

                [Step]
                public partial record CheckAs<T>([Proves(nameof(T))] object Value)
                {
                    private void Execute() { }
                }

                [Step]
                public partial record Write<T>([Requires(nameof(T))] T Value)
                {
                    private T Execute() => Value;
                }
            }
            """,
            "Library").Run();
        library.AssertValid();
        Assert.Empty(await library.AnalyzeAsync());
        var values = nested
            ? "let x = new List<S.Deny.Error>()\nlet other = new List<S.Deny.Error>()"
            : "let x = default(Lib.Errors.Deny.Error)\nlet other = default(Lib.Errors.Deny.Error)";
        var test = new CompilationTest(
            $$"""
            using System.Collections.Generic;
            using Foam;
            using static Foam.Flow;
            using static Lib.WritesExtensions;
            using static SExtensions;

            public sealed record Denied(int Id);
            public static partial class S
            {
                {{ConsumerSteps}}
            }

            [Step]
            public partial record Read
            {
                private static int Code(Lib.Errors.Deny.Error error) => 0;

                private IStep<int> Execute()
                    => from v in Load(5)
                       {{values}}
                       {{check}}
                       from y in Write(x)
                       select v + {{(nested ? "y.Count" : "Code(y)")}};
            }
            """,
            reference: Reference(library, metadata: true));
        var cancellationToken = TestContext.Current.CancellationToken;
        var tree = test.Compilation.SyntaxTrees.Single();
        var call = tree.GetRoot(cancellationToken)
            .DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Single(static node => node.Expression is IdentifierNameSyntax { Identifier.ValueText: "Write" });
        Assert.Null(test.Compilation.GetSemanticModel(tree).GetSymbolInfo(call, cancellationToken).Symbol);

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        if (check == "where Check(x)")
        {
            Assert.Empty(diagnostics);
            run.AssertValid();
            var argument = nested
                ? "global::System.Collections.Generic.List<global::S.Deny.Error>"
                : "global::Lib.Errors.Deny.Error";
            Assert.Contains(
                $"global::Lib.Writes.Write<{argument}>",
                run.GetSource("Foam.PlanNodes.Read.0"),
                StringComparison.Ordinal);
            await GenericCompositionTests.AssertRunsAsync(run, 5, Emit(library));
        }
        else
        {
            var issue = Assert.Single(diagnostics);
            Assert.Equal("FOAM401", issue.Id);
            Assert.Contains("Write(x)", issue.GetMessage(), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("Result<int>", "Error(new Rejected<T>(Value))", "error type")]
    [InlineData("Result<List<T>>", "Ok(new List<T> { Value })", "value type")]
    public async Task Generate_Should_RejectTheProducer_When_ItsFallibleContractContainsATypeParameter(
        string result,
        string body,
        string diagnostic)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Collections.Generic;
            using Foam;
            using static Foam.Flow;
            namespace Lib;

            public sealed record Rejected<T>(T Value);
            public static partial class Writes
            {
                [Step]
                public partial record Write<T>(T Value)
                {
                    private {{result}} Execute() => {{body}};
                }
            }
            """,
            "Library");

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal("FOAM505", issue.Id);
        Assert.Contains(diagnostic, issue.GetMessage(), StringComparison.Ordinal);
    }

    private static IEnumerable<string> ReadOperations(string plan)
        => PlanOperationPattern().Matches(plan).Select(static match => match.Groups[1].Value);

    [GeneratedRegex(@"global::Foam\.PlanNode\.(\w+)[<(]")]
    private static partial Regex PlanOperationPattern();

    private static MetadataReference Reference(RunResult run, bool metadata, bool aliased = false)
    {
        MetadataReference reference = metadata
            ? run.EmitReference(metadataOnly: true)
            : run.Output.ToMetadataReference();
        return aliased ? reference.WithAliases(["Storage"]) : reference;
    }

    private static byte[] Emit(RunResult run)
    {
        using var image = new MemoryStream();
        Assert.True(run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        return image.ToArray();
    }

    private static RunResult CreateLibrary(bool grouped, bool nested, string constraint = "")
    {
        var declaration = LibrarySteps
            .Replace("REQUIREMENT", nested ? "[Requires<Writable>] " : "", StringComparison.Ordinal)
            .Replace("VALUE_TYPE", nested ? "T" : "List<T>", StringComparison.Ordinal)
            .Replace("RESULT_TYPE", nested ? "T" : "int", StringComparison.Ordinal)
            .Replace("RESULT_VALUE", nested ? "Value" : "Value.Count", StringComparison.Ordinal)
            .Replace("CONSTRAINT", constraint, StringComparison.Ordinal);
        return new CompilationTest(
            $$"""
            using System.Collections.Generic;
            using Foam;
            using static Foam.Flow;
            namespace Lib;

            public sealed class Writable;
            {{(grouped ? "public static partial class Writes {\n" + declaration + "\n}" : declaration)}}
            """,
            "Library").Run();
    }

    private static CompilationTest CreateConsumer(
        MetadataReference reference,
        bool grouped,
        bool qualified,
        bool guarded = true,
        bool aliased = false)
    {
        var type = grouped ? "S.Deny.Error" : "Deny.Error";
        var library = aliased ? "Storage::Lib" : "Lib";
        var factory = grouped ? "Writes" : "Steps";
        var write = qualified ? $"{library}.{factory}.Write" : "Write";
        return new CompilationTest(
            $$"""
            {{(aliased ? "extern alias Storage;" : "")}}
            using System.Collections.Generic;
            using Foam;
            using {{library}};
            using static Foam.Flow;
            using static {{(grouped ? "SExtensions" : "Steps")}};
            using static {{library}}.{{(grouped ? "WritesExtensions" : "Steps")}};

            public sealed record Denied(int Id);
            {{(grouped ? "public static partial class S {\n" + ConsumerSteps + "\n}" : ConsumerSteps)}}

            [Step]
            public partial record Read
            {
                private IStep<int> Execute()
                    => from v in Load(5)
                       let x = new List<{{type}}>()
                       {{(guarded ? "where Allow(x)" : "")}}
                       from y in {{write}}(x)
                       select {{(guarded ? "y.Count" : "y")}} + v;
            }
            """,
            reference: reference);
    }
}
