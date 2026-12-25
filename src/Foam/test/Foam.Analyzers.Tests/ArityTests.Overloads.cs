using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Tests;

public partial class ArityTests
{
    private const string Ready = """
        [Step]
        public sealed partial record Ready(int Id)
        {
            public static implicit operator Ready(int id) => new(id);

            private Result<int> Execute() => Flow.Ok(Id);
        }
        """;

    private const string ConsumerHeader = """
        using Foam;
        using Outside;
        using static Outside.Steps;

        namespace Consumer;

        """;

    [Theory]
    [InlineData("Flow.Ok<Ready>(Id).Then(Steps.Choose)", "Id")]
    [InlineData("Flow.Ok<Ready>(42).Then(Steps.Choose)", "42")]
    [InlineData("Flow.Ok<Ready>(int.MaxValue).Then(Steps.Choose)", "int.MaxValue")]
    public async Task Link_Should_ReportAmbiguity_When_AContinuationPayloadConvertsToASourceStep(
        string body,
        string payload)
    {
        // arrange
        var test = new CompilationTest(Header + Source + "\n" + Ready);
        test.Add(Header + Plain, "Plain.cs");
        test.Add(Header + Single, "Single.cs");
        AddCallers(test, [("Caller", body, "", "")]);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        var tree = run.Input.SyntaxTrees.Single(static tree => tree.FilePath == "Caller.cs");
        Assert.Equal(
            [("FOAM205", "Caller.cs", payload), ("FOAM202", "Caller.cs", "Steps.Choose")],
            issues.Select(issue => GetDiagnosticDetails(issue, tree)));
        Assert.Contains($"'{payload}' creates an unexecuted step", issues[0].GetMessage(), StringComparison.Ordinal);
        Assert.StartsWith("'Steps.Choose' in 'App.Caller' matches multiple steps.", issues[1].GetMessage(), StringComparison.Ordinal);
        Assert.Equal(GetReadyPayloadSpan(tree), issues[0].Location.SourceSpan);
        Assert.Equal(("App", 1), GetSelectedFactory(run.Output, tree, "Choose"));
        Assert.Null(run.Output.GetTypeByMetadataName("App.Caller+Error"));
    }

    [Fact]
    public async Task Link_Should_LeaveTheExtensionOpaque_When_ItsOnlyReceiverFactoryRequiresAChild()
    {
        // arrange
        var test = new CompilationTest(Header + Source + "\n" + """
            [Step]
            public sealed partial record Wrapper(IStep<int> Child)
            {
                private IStep<int> Execute() => Child.Map(value => value);
            }
            """);
        test.Add(Header + Single, "Single.cs");
        const string call = "Wrapper(Id).Choose()";
        AddCallers(test, [("Caller", call, "", "")]);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(await run.AnalyzeAsync());
        var tree = run.Input.SyntaxTrees.Single(static tree => tree.FilePath == "Caller.cs");
        const string message = "'App.Caller' composes stored step value 'Id'. 'Id' is not a declared wrapper child. "
            + "Replace the stored value with a direct step expression at this site."
            + " See https://chillicream.com/docs/foam/diagnostics/foam214 or docs/diagnostics/FOAM214.md in the Foam package.";
        Assert.Equal(("FOAM214", "Caller.cs", "Id"), GetDiagnosticDetails(issue, tree));
        Assert.Equal(message, issue.GetMessage());
        Assert.NotNull(run.Output.GetTypeByMetadataName("App.Caller+Error"));
    }

    [Fact]
    public async Task Link_Should_MatchTheExecutingRecord_When_AnImportedArityIsStable()
    {
        // arrange
        var producer = CreateMetadataProducer("Outside", includeGenericChoose: true);
        var test = new CompilationTest(ConsumerHeader + Ready, reference: producer.EmitReference(metadataOnly: true));
        (string Name, string Body, string Method, int Arity, string[] Errors, string Failure)[] cases =
        [
            ("ExplicitGeneric", "global::Outside.Steps.Choose<int>(new Ready(Id))", "Choose", 1,
                ["Outside.DeniedA"], "Outside.DeniedA")
        ];
        foreach (var (name, body, _, _, _, _) in cases)
        {
            test.Add(ConsumerHeader + CreateCaller(name, body), name + ".cs");
        }

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();
        var context = new AssemblyLoadContext("ImportedArity", isCollectible: true);
        try
        {
            LoadAssembly(context, producer.Output);
            var assembly = LoadAssembly(context, run.Output);
            var actual = new List<(string Name, (string? Namespace, int? Arity) Factory, string Errors,
                string? Failure)>();
            foreach (var (name, _, method, _, _, _) in cases)
            {
                var tree = run.Input.SyntaxTrees.Single(tree => tree.FilePath == name + ".cs");
                var factory = GetSelectedFactory(run.Output, tree, method);
                var typeName = "Consumer." + name;
                var step = (IStep<int>)Activator.CreateInstance(assembly.GetType(typeName, throwOnError: true)!, 42)!;
                var result = await TestExecutor.ExecuteAsync(
                    step,
                    cancellationToken: TestContext.Current.CancellationToken);
                var errors = string.Join(", ", GetContractErrors(run, typeName));
                actual.Add((name, factory, errors, result.IsOk ? "Ok" : result.Error.Type.FullName));
            }

            // assert
            Assert.Empty(issues);
            var expected = cases.Select(item => (item.Name, ((string?)"Outside", (int?)item.Arity),
                string.Join(", ", item.Errors), (string?)item.Failure));
            Assert.Equal(expected, actual);
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public async Task Link_Should_RestoreTheContract_When_AnImportedOverloadIsAddedAndRemoved()
    {
        // arrange
        const string call = "global::Outside.Steps.Choose(new Ready(Id))";
        var single = CreateMetadataProducer("Outside", includeGenericChoose: false).EmitReference(metadataOnly: true);
        var overloaded = CreateMetadataProducer("Outside", includeGenericChoose: true)
            .EmitReference(metadataOnly: true);
        var test = new CompilationTest(ConsumerHeader + Ready, reference: single);
        test.Add(ConsumerHeader + CreateCaller("Caller", call), "Caller.cs");
        var original = test.Run();

        // act
        test.ReplaceReference(single, overloaded);
        var added = test.Run();
        var fresh = test.RunFresh();
        test.ReplaceReference(overloaded, single);
        var restored = test.Run();

        // assert
        var tree = added.Input.SyntaxTrees.Single(static tree => tree.FilePath == "Caller.cs");
        var issue = Assert.Single(await added.AnalyzeAsync());
        Assert.Equal(("FOAM202", "Caller.cs", call), GetDiagnosticDetails(issue, tree));
        Assert.StartsWith($"'{call}' in 'Consumer.Caller' matches multiple steps.", issue.GetMessage(), StringComparison.Ordinal);
        Assert.Equal((("Outside", 0), ("Outside", 1), ("Outside", 0)),
            (GetSelectedFactory(original.Output, tree, "Choose"), GetSelectedFactory(added.Output, tree, "Choose"),
                GetSelectedFactory(restored.Output, tree, "Choose")));
        Assert.Equal(GetGeneratedFiles(fresh), GetGeneratedFiles(added));
        Assert.Equal(GetGeneratedFiles(original), GetGeneratedFiles(restored));
        Assert.Equal(["Outside.DeniedPlain"], GetContractErrors(restored, "Consumer.Caller"));
    }

    private static string CreateCaller(string name, string body) => $$"""
        [Step]
        public sealed partial record {{name}}(int Id)
        {
            private IStep<int> Execute() => {{body}};
        }
        """;

    private static RunResult CreateMetadataProducer(string ns, bool includeGenericChoose)
    {
        var header = Header.Replace("App", ns, StringComparison.Ordinal);
        var producer = new CompilationTest(header + Source, "ArityProducer");
        producer.Add(header + Plain.Replace("Choose(int Id)", "Choose(object Value)", StringComparison.Ordinal),
            "Plain.cs");
        if (includeGenericChoose)
        {
            producer.Add(header + Single, "Single.cs");
        }
        producer.Add(header + """
            [Step]
            public sealed partial record Wrap(IStep<int> Child, object Extra)
            {
                private IStep<int> Execute() => Child.Do(new VerifyB());
            }

            [Step]
            public sealed partial record Wrap<T>(IStep<T> Child, IStep<T, Never> Extra)
            {
                private IStep<T> Execute() => Child.Do(new VerifyA());
            }

            [Step]
            public sealed partial record Pick(object Value)
            {
                private Result<int> Execute() => Flow.Error(new DeniedPlain());
            }

            [Step]
            public sealed partial record Pick<T>(IStep<T> Child, int State = 0)
            {
                private IStep<T> Execute() => Child.Do(new VerifyA());
            }
            """, "Overloads.cs");
        return producer.Run();
    }

    private static TextSpan GetReadyPayloadSpan(SyntaxTree tree)
        => tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Single(call => call.Expression is MemberAccessExpressionSyntax
            {
                Name: GenericNameSyntax { Identifier.ValueText: "Ok" }
            }).ArgumentList.Arguments.Single().Expression.Span;

    private static (string Id, string Path, string Site) GetDiagnosticDetails(
        Diagnostic issue,
        SyntaxTree tree)
    {
        var text = tree.GetText(TestContext.Current.CancellationToken);
        return (issue.Id, issue.Location.GetLineSpan().Path,
            text.ToString(issue.Location.SourceSpan));
    }

    private static (string? Namespace, int? Arity) GetSelectedFactory(
        CSharpCompilation compilation,
        SyntaxTree tree,
        string name)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var target = tree.GetRoot(cancellationToken).DescendantNodes().OfType<SimpleNameSyntax>()
            .Single(node => node.Identifier.ValueText == name);
        var model = compilation.GetSemanticModel(tree);
        var expression = target.Parent is MemberAccessExpressionSyntax member ? member : (ExpressionSyntax)target;
        if (expression.Parent is InvocationExpressionSyntax invocation && invocation.Expression == expression)
        {
            expression = invocation;
        }
        var selected = model.GetSymbolInfo(expression, cancellationToken).Symbol as IMethodSymbol;
        return (selected?.ContainingNamespace.ToDisplayString(), (selected?.ReturnType as INamedTypeSymbol)?.Arity);
    }

    private static Assembly LoadAssembly(AssemblyLoadContext context, CSharpCompilation compilation)
    {
        using var stream = new MemoryStream();
        var emit = compilation.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Empty(emit.Diagnostics.Where(static issue => issue.Severity >= DiagnosticSeverity.Warning));
        stream.Position = 0;
        return context.LoadFromStream(stream);
    }
}
