using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public partial class RecoveryTests
{
    [Theory]
    [InlineData("new Lookup().OrElse(failure => failure switch { Other::Store.Missing => Ok(42), _ => failure })",
        "Other::Store.Missing", "Store.Lookup", "Store.Missing")]
    [InlineData("new Lookup().OrElse(failure => failure switch { OtherMissing => Ok(42), _ => failure })",
        "OtherMissing", "Store.Lookup", "Store.Missing")]
    [InlineData("new WrappedLookup().OrElse(failure => failure switch { Wrapped<OtherMissing> => Ok(42), _ => failure })",
        "Wrapped<OtherMissing>", "Store.WrappedLookup", "Store.Wrapped`1")]
    [InlineData("new Lookup().MapError(failure => failure switch { OtherMissing => (Busy)(new Busy()), _ => failure })",
        "OtherMissing", "Store.Lookup", "Store.Missing")]
    [InlineData("new Lookup().MapError(failure => failure switch { OtherMissing => new Busy(), _ => failure })",
        "OtherMissing", "Store.Lookup", "Store.Missing")]
    public async Task Generate_Should_RejectThePatternAndPreserveRuntimeIdentity_When_TheSelectorNamesAnotherAssembly(
        string expression,
        string pattern,
        string leaf,
        string sourceTypeName)
    {
        // arrange
        var (test, otherErrors) = CreateAssemblyIdentityTest(expression);
        var runtimeTest = WithoutGeneratedRecovery(test, "Recovered");
        var context = new AssemblyLoadContext(nameof(RecoveryTests), isCollectible: true);

        try
        {
            // act
            var run = test.Run();
            var runtime = runtimeTest.Run();
            LoadAssembly(context, otherErrors);
            var assembly = LoadAssembly(context, runtime);
            var result = await RunAuthoredRecoveryAsync(assembly.GetType("App.Recovered", throwOnError: true)!);
            var sourceType = assembly.GetType(sourceTypeName, throwOnError: true)!;
            if (sourceType.IsGenericTypeDefinition)
            {
                sourceType = sourceType.MakeGenericType(assembly.GetType("Store.Missing", throwOnError: true)!);
            }

            // assert
            Assert.Empty(await run.AnalyzeAsync());
            Assert.Equal(pattern, RejectedRecoveryPattern(run));
            var declared = DeclaredRecoveryErrors(run, "App.Recovered");
            var source = Assert.Single(DeclaredRecoveryErrors(run, leaf));
            Assert.Contains(declared, error => SymbolEqualityComparer.Default.Equals(source, error));
            if (expression.Contains("MapError(", StringComparison.Ordinal))
            {
                Assert.Equal(2, declared.Length);
                Assert.Contains(declared, error => error.ToDisplayString() == "Store.Busy");
            }
            else
            {
                Assert.Single(declared);
            }
            Assert.False(result.IsOk);
            Assert.Equal(sourceType, result.Error.Type);
        }
        finally
        {
            context.Unload();
        }
    }

    [Theory]
    [InlineData("new Lookup().MapError(failure => failure switch { Missing => (OtherMissing)(new OtherMissing()), _ => failure })")]
    [InlineData("new Lookup().MapError(failure => failure switch { Missing => new OtherMissing(), _ => failure })")]
    [InlineData(
        "new Lookup().MapError(object (object failure) => failure switch { Missing => new OtherMissing(), _ => failure })")]
    [InlineData(
        "new Lookup().OrElse(failure => failure switch { Missing => (Result<int>)Error<OtherMissing>(new OtherMissing()), _ => failure })")]
    [InlineData(
        "new Lookup().OrElse(failure => failure switch { Missing => (Result<int>)Error(new OtherMissing()), _ => failure })")]
    public async Task Generate_Should_DeclareTheOtherAssemblysError_When_RecoveryReturnsAnAliasedType(string expression)
    {
        // arrange
        var (test, otherErrors) = CreateAssemblyIdentityTest(expression);
        var context = new AssemblyLoadContext(nameof(RecoveryTests), isCollectible: true);

        try
        {
            // act
            var run = test.Run();
            var diagnostics = await run.AnalyzeAsync();
            var otherAssembly = LoadAssembly(context, otherErrors);
            var step = LoadAssembly(context, run).GetType("App.Recovered", throwOnError: true)!;
            var result = await RunStepAsync(step);
            var contract = step.GetCustomAttribute<StepContractAttribute>()!;

            // assert
            Assert.Empty(diagnostics);
            Assert.False(result.IsOk);
            var expected = otherAssembly.GetType("Store.Missing", throwOnError: true)!;
            Assert.Equal(expected, result.Error.Type);
            Assert.Equal([expected], contract.Errors);
        }
        finally
        {
            context.Unload();
        }
    }

    [Theory]
    [InlineData("new Lookup().OrElse(failure => failure switch { LocalMissing => Ok(42), _ => failure })")]
    [InlineData("new WrappedLookup().OrElse(failure => failure switch { Wrapped<LocalMissing> => Ok(42), _ => failure })")]
    public async Task Generate_Should_KeepTheExactRecoveryContract_When_TheTypeUsesAnOrdinaryAlias(
        string expression)
    {
        // arrange
        var (test, _) = CreateAssemblyIdentityTest(expression);
        var context = new AssemblyLoadContext(nameof(RecoveryTests), isCollectible: true);

        try
        {
            // act
            var run = test.Run();
            var diagnostics = await run.AnalyzeAsync();
            var step = LoadAssembly(context, run).GetType("App.Recovered", throwOnError: true)!;
            var result = await RunStepAsync(step);
            var contract = step.GetCustomAttribute<StepContractAttribute>()!;

            // assert
            Assert.Empty(diagnostics);
            Assert.True(result.IsOk);
            Assert.Equal(42, result.Value);
            Assert.Empty(contract.Errors);
        }
        finally
        {
            context.Unload();
        }
    }

    [Theory]
    [InlineData(
        "Store.Tag",
        "OrElse(failure => failure switch { Missing => (Result<int>)Flow.Error(Translate(new Token())), _ => failure })",
        "Flow.Error(Translate(new Token()))",
        "Store.Tag")]
    [InlineData(
        "Store.Tag",
        "OrElse(failure => failure switch { Missing => (Result<int>)Error(Translate(new Token())), _ => failure })",
        "Error(Translate(new Token()))",
        "Store.Tag")]
    [InlineData(
        "Store.Outer.Tag",
        "OrElse(failure => failure switch { Missing => (Result<int>)Flow.Error(Translate(new Token())), _ => failure })",
        "Flow.Error(Translate(new Token()))",
        "Store.Outer+Tag")]
    [InlineData(
        "Store.Outer.Tag",
        "OrElse(failure => failure switch { Missing => (Result<int>)Error(Translate(new Token())), _ => failure })",
        "Error(Translate(new Token()))",
        "Store.Outer+Tag")]
    public async Task Generate_Should_ReportACollision_When_TheFinalTagHasTheSameCSharpName(
        string tag,
        string operation,
        string affectedSite,
        string declaredMetadataName)
    {
        // arrange
        const string token = """
            using Foam;
            namespace App;
            public sealed partial record Token
            {
                private Result<int> Execute() => Flow.Ok(0);
            }
            """;
        var other = new CompilationTest("""
            namespace Store { public record Tag; }
            namespace Store.Outer { public record Tag; }
            """, "OtherErrors").Run();
        var test = new CompilationTest($$"""
            extern alias Other;
            using Foam;
            using static Foam.Flow;
            using LocalTag = {{tag}};
            using OtherTag = Other::{{tag}};
            namespace App;

            public record Missing;

            [Step] public sealed partial record Load
            {
                private Result<int> Execute() => Error(new Missing());
            }

            [Step] public sealed partial record Translated
            {
                private static LocalTag Translate(object input) => new();
                private static OtherTag Translate(IStep<int> input) => new();

                private IStep<int> Execute() => new Load().{{operation}};
            }
            """, reference: other.EmitReference(metadataOnly: true).WithAliases(["Other"]));
        test.Add("namespace Store; public record Tag; public static class Outer { public record Tag; }", "Store.cs");
        test.Add(token, "Token.cs");

        // act
        var before = test.Run();
        test.Replace("Token.cs", token.Replace("public sealed", "[Step] public sealed", StringComparison.Ordinal));
        var changed = test.Run();
        var clean = test.RunFresh();
        test.Replace("Token.cs", token);
        var repaired = test.Run();
        var context = new AssemblyLoadContext(nameof(RecoveryTests), isCollectible: true);
        try
        {
            var otherAssembly = LoadAssembly(context, other);
            var assembly = LoadAssembly(context, changed);
            var step = assembly.GetType("App.Translated", throwOnError: true)!;
            var runtimeTag = (await RunStepAsync(step)).Error.Type;
            var declaredTag = step.GetCustomAttribute<StepContractAttribute>()!.Errors.Single();

            // assert
            Assert.Empty((await before.AnalyzeAsync()).Concat(await repaired.AnalyzeAsync()));
            Assert.Equal([("FOAM302", affectedSite)], ErrorTypeSites(changed, await changed.AnalyzeAsync()));
            Assert.Equal([("FOAM302", affectedSite)], ErrorTypeSites(clean, await clean.AnalyzeAsync()));
            Assert.Equal(otherAssembly.GetType(tag, throwOnError: true), runtimeTag);
            Assert.Equal(assembly.GetType(declaredMetadataName, throwOnError: true), declaredTag);
        }
        finally
        {
            context.Unload();
        }
    }

    private static (CompilationTest Test, RunResult OtherErrors) CreateAssemblyIdentityTest(string expression)
    {
        var otherErrors = new CompilationTest("namespace Store; public record Missing;", "OtherErrors").Run();
        var reference = otherErrors.EmitReference().WithAliases(["Other"]);
        var test = new CompilationTest($$"""
            extern alias Other;
            using Foam;
            using Store;
            using LocalMissing = Store.Missing;
            using OtherMissing = Other::Store.Missing;
            using static Foam.Flow;

            namespace App;

            [Step] public sealed partial record Recovered
            {
                private IStep<int> Execute() => {{expression}};
            }
            """, reference: reference);
        test.Add("""
            using Foam;
            using static Foam.Flow;

            namespace Store;

            public record Missing;
            public record Busy;
            public record Wrapped<T>;

            [Step] public sealed partial record Lookup
            {
                private Result<int> Execute() => Error(new Missing());
            }

            [Step] public sealed partial record WrappedLookup
            {
                private Result<int> Execute() => Error(new Wrapped<Missing>());
            }
            """, "Store.cs");
        return (test, otherErrors);
    }
}
