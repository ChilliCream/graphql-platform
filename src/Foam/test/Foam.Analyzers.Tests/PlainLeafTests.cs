using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class PlainLeafTests
{
    [Theory]
    [InlineData("Leaf", "int Execute() => 42;", "value == 42")]
    [InlineData("Leaf", "string? Execute() => null;", "value is null")]
    [InlineData("Leaf", "int[] Execute() => [42];", "value is [42]")]
    [InlineData("Leaf<T>(T Input)", "T Execute() => Input;", "value == 42")]
    [InlineData("Leaf", "async ValueTask<int> Execute() { await Task.Yield(); return 42; }", "value == 42")]
    [InlineData("Leaf", "async Task<int> Execute() { await Task.Yield(); return 42; }", "value == 42")]
    [InlineData("Leaf", "void Execute() => Mark();", "Probe.Calls == 1")]
    [InlineData("Leaf", "async ValueTask Execute() { await Task.Yield(); Mark(); }", "Probe.Calls == 1")]
    [InlineData("Leaf", "async Task Execute() { await Task.Yield(); Mark(); }", "Probe.Calls == 1")]
    public async Task Generate_Should_AcceptPlainValues_When_ALeafCannotFail(
        string declaration,
        string execute,
        string check)
    {
        // arrange
        var argument = declaration == "Leaf" ? "" : "42";
        var leaf = $$"""
            using System.Threading.Tasks;
            using Foam;
            using static Example.Probe;
            namespace Example;
            public static partial class S
            {
                [Step] public sealed partial record {{declaration}} { private {{execute}} }
            }
            public static class Probe
            {
                public static int Calls { get; private set; }
                public static void Mark() => Calls++;
            }
            """;
        var composition = $$"""
            [Step] public sealed partial record Pipeline
            {
                private IStep<bool> Execute() => Leaf({{argument}}).Map(value => {{check}});
            }
            public static class Entry
            {
                public static async Task<bool> Run()
                {
                    var result = await new StepExecutor().ExecuteAsync<bool>(new Pipeline());
                    return result.IsOk && result.Value;
                }
            }
            """;

        // act
        var local = new CompilationTest("using static Example.SExtensions;\n" + leaf + "\n" + composition).Run();

        // assert
        local.AssertValid();
        Assert.Empty(await local.AnalyzeAsync());
        AssertNoErrors(local.Output.GetTypeByMetadataName("Example.S+" + (argument.Length == 0 ? "Leaf" : "Leaf`1"))!);
        AssertNoErrors(local.Output.GetTypeByMetadataName("Example.Pipeline")!);
        Assert.True(await RunAsync(local));

        var producer = new CompilationTest(leaf, "PlainLeafLibrary").Run();
        var consumer = new CompilationTest(
            """
            using System.Threading.Tasks;
            using Foam;
            using static Example.SExtensions;
            using Example;
            namespace Client;
            """
                + "\n"
                + composition,
            reference: producer.EmitReference()).Run();
        consumer.AssertValid();
        Assert.Empty(await consumer.AnalyzeAsync());
        AssertNoErrors(consumer.Output.GetTypeByMetadataName("Client.Pipeline")!);
    }

    [Theory]
    [InlineData("Task<int>")]
    [InlineData("ValueTask<int>")]
    public void Generate_Should_AwaitExecuteInOneMethod_When_AnAsyncLeafReturnsAValue(string returnType)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Threading;
            using System.Threading.Tasks;
            using Foam;
            [Step] public sealed partial record Leaf
            {
                private {{returnType}} Execute(CancellationToken cancellationToken) => default!;
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var entry = Assert.Single(
            run.Result.GeneratedSources.SelectMany(source =>
                source.SyntaxTree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            ),
            method => method.Identifier.ValueText == "RunAsync");
        var body = entry.Body!.ToString();
        Assert.Contains("await owner.Execute(context.CancellationToken).ConfigureAwait(false)", body);
        Assert.Contains("return global::Foam.Flow.Ok(value);", body);
        Assert.DoesNotContain("__FoamExecute", body);
        Assert.DoesNotContain("WrapLeaf", body);
    }

    [Theory]
    [InlineData("Task")]
    [InlineData("ValueTask")]
    public void Generate_Should_AwaitExecuteInOneMethod_When_AnAsyncLeafReturnsNoValue(string returnType)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Threading;
            using System.Threading.Tasks;
            using Foam;
            [Step] public sealed partial record Leaf
            {
                private {{returnType}} Execute(CancellationToken cancellationToken) => default!;
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var entry = Assert.Single(
            run.Result.GeneratedSources.SelectMany(source =>
                source.SyntaxTree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>()
            ),
            method => method.Identifier.ValueText == "RunAsync");
        var body = entry.Body!.ToString();
        Assert.Contains("await owner.Execute(context.CancellationToken).ConfigureAwait(false);", body);
        Assert.Contains("return global::Foam.Flow.Ok();", body);
        Assert.DoesNotContain("__FoamExecute", body);
        Assert.DoesNotContain("WrapLeaf", body);
    }

    [Theory]
    [InlineData("dynamic Execute() => 42;")]
    [InlineData("ValueTask<dynamic?> Execute() => default;")]
    [InlineData("Result<dynamic> Execute() => Flow.Ok<dynamic>(42);")]
    [InlineData("List<dynamic> Execute() => [];")]
    public void Generate_Should_RejectDynamic_When_ALeafReturnsIt(string execute)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Foam;
            [Step] public sealed partial record Leaf { private {{execute}} }
            """,
            reference: MetadataReference.CreateFromFile(typeof(DynamicAttribute).Assembly.Location));

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM103", diagnostic.Id);
        Assert.Contains("dynamic", diagnostic.GetMessage());
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(d => d.Severity == DiagnosticSeverity.Error));
    }

    [Fact]
    public void Generate_Should_RejectAsyncVoid_When_ALeafReturnsNothing()
    {
        // arrange
        var compilation = new CompilationTest(
            """
            using System.Threading.Tasks;
            using Foam;
            [Step] public sealed partial record Leaf
            {
                private async void Execute() { await Task.Yield(); }
            }
            """);

        // act
        var run = compilation.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM103", diagnostic.Id);
        Assert.Contains("async ValueTask Execute()", diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("Number Execute() => new Number();")]
    [InlineData("Task<Number> Execute() => Task.FromResult(new Number());")]
    [InlineData("ValueTask<IStep<int, Never>> Execute() => default;")]
    public void Generate_Should_RejectTheSignature_When_ExecuteReturnsAConcreteStep(string execute)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System.Threading.Tasks;
            using Foam;
            [Step] public sealed partial record Number { private int Execute() => 42; }
            [Step] public sealed partial record Pipeline { private {{execute}} }
            """);

        // act
        var run = test.Run();

        // assert
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM103", diagnostic.Id);
        Assert.Contains("IStep<", diagnostic.GetMessage());
    }

    [Theory]
    [InlineData("ref int Execute() => throw new InvalidOperationException();")]
    [InlineData("Span<int> Execute() => default;")]
    [InlineData("unsafe int* Execute() => null;")]
    public void Generate_Should_RejectTheSignature_When_TheReturnCannotBeAPlanValue(string execute)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System;
            using Foam;
            [Step] public sealed partial record Leaf { private {{execute}} }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM103", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Fact]
    public async Task Generate_Should_KeepConditionFacts_When_APlainLeafSucceeds()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            namespace Example;
            public sealed class Normalized;
            [Step] public sealed partial record Trim(string Text)
            {
                [return: Proves<Normalized>]
                private string Execute() => Text.Trim();
            }
            [Step] public sealed partial record Read([Requires<Normalized>] string Text)
            {
                private int Execute() => Text.Length;
            }
            [Step] public sealed partial record Pipeline(string Text)
            {
                [return: Ensures<Normalized>]
                private IStep<string> Execute()
                    => from trimmed in new Trim(Text)
                       from length in new Read(trimmed)
                       select trimmed;
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    private static void AssertNoErrors(INamedTypeSymbol type)
    {
        var contract = Assert.Single(
            type.GetAttributes(),
            a => a.AttributeClass?.Name == nameof(StepContractAttribute));
        Assert.Empty(contract.ConstructorArguments[0].Values);
    }

    private static async Task<bool> RunAsync(RunResult run)
    {
        using var image = new MemoryStream();
        var emitted = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
        image.Position = 0;
        var context = new AssemblyLoadContext(nameof(PlainLeafTests), isCollectible: true);
        try
        {
            var entry = context.LoadFromStream(image).GetType("Example.Entry", throwOnError: true)!;
            return await (Task<bool>)entry.GetMethod("Run")!.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }
    }
}
