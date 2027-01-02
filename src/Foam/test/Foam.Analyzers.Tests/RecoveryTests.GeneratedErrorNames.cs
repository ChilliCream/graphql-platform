using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public partial class RecoveryTests
{
    [Theory]
    [InlineData("new Load().OrElse(failure => failure switch { External => Ok(42), _ => failure })", null)]
    [InlineData("new Load().MapError(failure => failure switch { External => new Replacement(), _ => failure })", null)]
    [InlineData(
        "new Load().OrElse(failure => failure switch { Outer.Missing => (Result<int>)Flow.Error(new External()), _ => failure })",
        "Flow.Error(new External())")]
    [InlineData(
        "new Load().OrElse(failure => failure switch { Outer.Missing => (Result<int>)Error(new External()), _ => failure })",
        "Error(new External())")]
    public async Task Generate_Should_UseExactErrorIdentity_When_ATypeAndNamespaceShareTheSameName(
        string expression,
        string? outputSite)
    {
        // arrange
        var producer = new CompilationTest("namespace Store.Outer; public record Missing;", "OtherErrors").Run();
        var test = new CompilationTest($$"""
            extern alias Other;
            using Foam;
            using Store;
            using External = Other::Store.Outer.Missing;
            using static Foam.Flow;
            namespace App;

            public record Replacement;

            [Step] public sealed partial record Collision
            {
                private IStep<int> Execute() => {{expression}};
            }

            [Step] public sealed partial record Nested
            {
                private IStep<int> Execute() => new Load().OrElse(failure => failure switch { Outer.Missing => Ok(42), _ => failure });
            }
            """, reference: producer.EmitReference().WithAliases(["global", "Other"]));
        test.SetOptions(test.Compilation.Options.WithSpecificDiagnosticOptions(
            test.Compilation.Options.SpecificDiagnosticOptions.SetItem("CS0437", ReportDiagnostic.Suppress)));
        test.Add("""
            using Foam;
            using static Foam.Flow;
            namespace Store;

            public class Outer { public record Missing; }

            [Step] public sealed partial record Load
            {
                private Result<int> Execute() => Error(new Outer.Missing());
            }
            """, "Store.cs");
        // A closed union rejects the mismatching pattern. Exercise the same switch at runtime outside a generated composition.
        var runtimeTest = outputSite is null ? WithoutGeneratedRecovery(test, "Collision") : test;
        var context = new AssemblyLoadContext(nameof(RecoveryTests), isCollectible: true);

        try
        {
            // act
            var run = test.Run();
            var diagnostics = await run.AnalyzeAsync();
            var external = LoadAssembly(context, producer);
            var assembly = LoadAssembly(context, outputSite is null ? runtimeTest.Run() : run);
            var collision = assembly.GetType("App.Collision", throwOnError: true)!;
            var nested = assembly.GetType("App.Nested", throwOnError: true)!;
            var outcome = outputSite is null ? await RunAuthoredRecoveryAsync(collision) : await RunStepAsync(collision);
            var success = (await RunStepAsync(nested)).Value;
            var source = assembly.GetType("Store.Outer+Missing", throwOnError: true)!;

            // assert
            if (outputSite is null)
            {
                Assert.Empty(diagnostics);
                Assert.Equal("External", RejectedRecoveryPattern(run));
                var declared = DeclaredRecoveryErrors(run, "App.Collision");
                // The other assembly's pattern does not consume the nested error.
                var nestedError = run.Output.GetTypeByMetadataName("Store.Outer+Missing")!;
                var replacement = run.Output.GetTypeByMetadataName("App.Replacement")!;
                Assert.Equal<ITypeSymbol>(
                    expression.Contains("MapError(", StringComparison.Ordinal)
                        ? [replacement, nestedError]
                        : [nestedError],
                    declared,
                    SymbolEqualityComparer.Default);
                Assert.Equal(source, outcome.Error.Type);
            }
            else
            {
                Assert.Equal([("FOAM302", outputSite)], ErrorTypeSites(run, diagnostics));
                Assert.Equal(external.GetType("Store.Outer.Missing", true), outcome.Error.Type);
                Assert.Empty(collision.GetCustomAttribute<StepContractAttribute>()!.Errors);
            }
            Assert.Equal(42, success);
            Assert.Empty(nested.GetCustomAttribute<StepContractAttribute>()!.Errors);
        }
        finally
        {
            context.Unload();
        }
    }

    [Theory]
    [InlineData(
        "new Load().OrElse(failure => failure switch { Wrapped<Missing> => Ok(42), _ => failure })",
        "FOAM222",
        "Missing",
        true)]
    [InlineData(
        "Ok(1).Then(x => x < 0 ? Ok(x) : Error(new Original())).MapError(failure => failure switch { Original => new Hidden.Nested(), _ => failure })",
        "FOAM222",
        "Hidden",
        false)]
    [InlineData(
        "Ok(1).Then(x => x < 0 ? Ok(x) : Error(new Wrapped<Missing>()))",
        "FOAM302",
        "Error(new Wrapped<Missing>())",
        false)]
    public async Task Generate_Should_RejectInvisibleErrorTags_When_ATypeInTheNameIsFileLocal(
        string expression,
        string diagnosticId,
        string site,
        bool retainsSourceError)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using static Foam.Flow;
            namespace Store;

            file record Missing;
            file class Hidden { public record Nested; }
            public record Original;

            [Step] public sealed partial record Recovered
            {
                private IStep<int> Execute() => {{expression}};
            }
            """);
        test.Add("""
            using Foam;
            using static Foam.Flow;
            namespace Store;

            public record Missing;
            public record Wrapped<T>;

            [Step] public sealed partial record Load
            {
                private Result<int> Execute() => Error(new Wrapped<Missing>());
            }
            """, "Store.cs");
        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();
        var contract = run.Output.GetTypeByMetadataName("Store.Recovered")!.GetAttributes()
            .Single(attribute => attribute.AttributeClass?.Name == nameof(StepContractAttribute));

        // assert
        if (diagnosticId == "FOAM302")
        {
            Assert.Equal([(diagnosticId, site)], ErrorTypeSites(run, diagnostics));
        }
        else
        {
            var issue = Assert.Single(DescribeIssues(run, diagnostics));
            Assert.Equal((diagnosticId, site), (issue.Id, issue.Source));
            Assert.Contains("Generated code cannot name the file-local type", issue.Message, StringComparison.Ordinal);
        }
        Assert.DoesNotContain(run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error
                && diagnostic.Location.SourceTree is { } tree
                && test.Compilation.SyntaxTrees.Contains(tree));
        Assert.Empty(contract.ConstructorArguments[0].Values);
        if (retainsSourceError)
        {
            Assert.Equal("Wrapped", Assert.Single(DeclaredRecoveryErrors(run, "Store.Load")).Name);
        }
    }
}
