using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;

namespace Foam.Analyzers.Tests;

public sealed class MapErrorMappingTests
{
    [Fact]
    public void Generate_Should_MapTheFragmentDiagnostic_When_AMapErrorArmDereferencesANullableValue()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            public record Missing(string? Detail);
            public record Gone(int Length);
            public static partial class S
            {
                [Step] public partial record Read { private Result<int> Execute() => Flow.Error(new Missing(null)); }
            }
            [Step] public partial record Report
            {
                private IStep<int> Execute() => S.Read().MapError(e => e switch
                {
                    Missing m => new Gone(m.Detail.Length),
                    _ => e
                });
            }
            """);
        var cancellationToken = TestContext.Current.CancellationToken;
        var tree = test.Compilation.SyntaxTrees.Single();
        var value = tree.GetRoot(cancellationToken).DescendantNodes().OfType<MemberAccessExpressionSyntax>()
            .Single(static member => member.ToString() == "m.Detail");
        var expected = value.GetLocation().GetLineSpan();

        // act
        var run = test.Run();
        var diagnostics = run.Output.GetDiagnostics(cancellationToken).Where(static d => d.Id == "CS8602").ToArray();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Single(diagnostics, d => d.Location.SourceTree == tree);
        var copy = Assert.Single(diagnostics, d => d.Location.SourceTree != tree);
        Assert.Equal(expected.Path, copy.Location.GetMappedLineSpan().Path);
        Assert.Equal(expected.Span, copy.Location.GetMappedLineSpan().Span);
    }

    [Theory]
    [InlineData("Flow.Ok(42)", "Execute_Ok_Int32")]
    [InlineData("S.Read(42)", "Execute_Call_Read")]
    public void Generate_Should_EndTheSequencePointAtTheExpression_When_AHelperReturnsAValue(
        string call, string helperName)
    {
        // arrange
        var source = $$"""
            using Foam;
            public static partial class S
            {
                [Step] public partial record Read(int Value) { private int Execute() => Value; }
            }
            [Step] public partial record Report
            {
                private IStep<int> Execute() => {{call}};
            }
            """;
        var test = new CompilationTest(source);
        test.SetOptions(test.Compilation.Options.WithOptimizationLevel(OptimizationLevel.Release));
        var cancellationToken = TestContext.Current.CancellationToken;
        var run = test.Run();
        var tree = run.Input.SyntaxTrees.Single();
        var invocation = tree.GetRoot(cancellationToken).DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
        var expression = helperName == "Execute_Ok_Int32" ? invocation.ArgumentList.Arguments.Single().Expression : invocation;
        var expected = expression.GetLocation().GetLineSpan();
        var output = run.Output.ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText(source,
            (CSharpParseOptions)tree.Options, tree.FilePath, Encoding.UTF8, cancellationToken));
        using var assembly = new MemoryStream();
        using var symbols = new MemoryStream();

        // act
        var emission = output.Emit(assembly, symbols, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb),
            cancellationToken: cancellationToken);

        // assert
        Assert.True(emission.Success, string.Join("\n", emission.Diagnostics));
        assembly.Position = 0;
        symbols.Position = 0;
        using var pe = new PEReader(assembly);
        using var pdb = MetadataReaderProvider.FromPortablePdbStream(symbols);
        var metadata = pe.GetMetadataReader();
        var debug = pdb.GetMetadataReader();
        var helper = Assert.Single(metadata.MethodDefinitions, method =>
            metadata.GetString(metadata.GetMethodDefinition(method).Name) == helperName);
        var point = Assert.Single(debug.GetMethodDebugInformation(helper.ToDebugInformationHandle()).GetSequencePoints(),
            static point => !point.IsHidden);
        Assert.Equal(expected.Path, debug.GetString(debug.GetDocument(point.Document).Name));
        Assert.Equal(expected.Span.Start.Line + 1, point.StartLine);
        Assert.Equal(expected.Span.Start.Character + 1, point.StartColumn);
        Assert.Equal(expected.Span.End.Line + 1, point.EndLine);
        Assert.Equal(expected.Span.End.Character + 1, point.EndColumn);
    }

    [Fact]
    public void Generate_Should_MapTheArmSequencePoint_When_AMapErrorSwitchTranslatesAFailure()
    {
        // arrange
        const string source = """
            using Foam;
            public record Missing;
            public record Gone;
            public static partial class S
            {
                [Step] public partial record Read { private Result<int> Execute() => Flow.Error(new Missing()); }
            }
            [Step] public partial record Report
            {
                private IStep<int> Execute() => S.Read().MapError(e => e switch
                {
                    Missing => new Gone(),
                    _ => e
                });
            }
            """;
        var test = new CompilationTest(source);
        test.SetOptions(test.Compilation.Options.WithOptimizationLevel(OptimizationLevel.Release));
        var cancellationToken = TestContext.Current.CancellationToken;
        var run = test.Run();
        var tree = run.Input.SyntaxTrees.Single();
        var arm = tree.GetRoot(cancellationToken).DescendantNodes().OfType<SwitchExpressionArmSyntax>().First().Expression;
        var expected = arm.GetLocation().GetLineSpan().Span;
        var output = run.Output.ReplaceSyntaxTree(tree, CSharpSyntaxTree.ParseText(source,
            (CSharpParseOptions)tree.Options, tree.FilePath, Encoding.UTF8, cancellationToken));

        // act
        using var assembly = new MemoryStream();
        using var symbols = new MemoryStream();
        var emission = output.Emit(assembly, symbols, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb),
            cancellationToken: cancellationToken);

        // assert
        Assert.True(emission.Success, string.Join("\n", emission.Diagnostics));
        assembly.Position = 0;
        symbols.Position = 0;
        using var pe = new PEReader(assembly);
        using var pdb = MetadataReaderProvider.FromPortablePdbStream(symbols);
        var metadata = pe.GetMetadataReader();
        var debug = pdb.GetMetadataReader();
        var helper = Assert.Single(metadata.MethodDefinitions, method =>
            metadata.GetString(metadata.GetMethodDefinition(method).Name) == "Execute_MapError");
        Assert.Contains(debug.GetMethodDebugInformation(helper.ToDebugInformationHandle()).GetSequencePoints(), point =>
            !point.IsHidden && debug.GetString(debug.GetDocument(point.Document).Name) == "Steps.cs"
            && point.StartLine == expected.Start.Line + 1 && point.StartColumn == expected.Start.Character + 1
            && point.EndLine == expected.End.Line + 1 && point.EndColumn == expected.End.Character + 1);
    }
}
