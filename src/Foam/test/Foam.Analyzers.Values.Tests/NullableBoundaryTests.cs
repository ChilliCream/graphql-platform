using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class NullableBoundaryTests
{
    private const string Declarations = """
        using System.Collections.Generic;
        using Foam;
        public static partial class S
        {
            [Step] public partial record Val<T>(T Value) { private T Execute() => Value; }
            [Step] public partial record Echo<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
            [Step] public partial record Two<T, TExtra>(IStep<T> Child, TExtra Extra) { private IStep<T> Execute() => Child; }
            [Step] public partial record WithExtra<T>(IStep<T> Child, T Extra) { private IStep<T> Execute() => Child; }
            [Step] public partial record Read(string Value) { private int Execute() => Value.Length; }
            [Step] public partial record Count(int Value) { private int Execute() => Value; }
        }
        """;

    [Theory]
    [InlineData("o09", "S.Echo<string>(Flow.Ok<string?>(\"v\" + x))", "S.Read(s)")]
    [InlineData("o10", "new S.Echo<string>(Flow.Ok<string?>(\"v\" + x))", "S.Read(s)")]
    [InlineData("j41", "new global::S.Echo<string>(Flow.Ok<string?>(\"v\" + x))", "S.Read(s)")]
    [InlineData("a10", "Library.S.Echo<string>(Flow.Ok<string?>(\"v\" + x))", "S.Read(s)")]
    [InlineData("m19", "S.Echo<string>(Flow.Ok<string?>(\"v\" + x))", "S.Read(s)")]
    [InlineData("O33 p07", "S.Echo<List<string>?>(Flow.Ok<List<string?>?>(List(x)))", "S.Count(s?.Count ?? 0)")]
    [InlineData("O34 p01", "S.Two<string, string?>(Flow.Ok<string?>(\"v\" + x), null)", "S.Read(s)")]
    [InlineData("O34 p07", "S.Echo<List<string>?>(Flow.Ok<List<string?>?>(List(x)))", "S.Count(s?.Count ?? 0)")]
    [InlineData("O34 p09", "S.Echo<T>(Flow.Ok<T?>(x))", "S.Val<T>(s)")]
    public void Generate_Should_CompileWithoutWarnings_When_AChildDiffersOnlyInNullability(
        string row, string wrapper, string continuation)
    {
        // arrange
        var producer = row == "a10" ? new CompilationTest("""
            using Foam;
            namespace Library;
            public static partial class S
            {
                [Step] public partial record Echo<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
            }
            """, name: "Library").Run().EmitReference() : null;
        var (shape, first, result) = row == "O34 p09" ? ("<T>(IStep<T> Child)", "Child", "T") : ("", "S.Val(3)", "int");
        var test = new CompilationTest($$"""
            {{(producer is null ? "" : "using Library;")}}
            {{Declarations}}
            [Step] public partial record Report{{shape}}
            {
                private static List<string?>? List(int n) => n == 0 ? null : ["value"];
                private IStep<{{result}}> Execute() => {{first}}.Then(x => {{wrapper}}).Then(s => {{continuation}});
            }
            """, reference: producer);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("int", "S.Val(3).Then(x => Flow.Ok(MaybeNull(x))).Then(s => S.Read(s))", "CS8604")]
    [InlineData("(int N, string S)", "S.Val(3).Then(x => Flow.Ok((N: x, S: MaybeNull(x))))", "CS8619")]
    [InlineData("int", "S.Val(3).Then(x => S.Echo(Flow.Ok<string>(MaybeNull(x)))).Then(s => S.Read(s))", "CS8604")]
    public void Generate_Should_KeepOnlyTheAuthoredWarning_When_TheOkHelperAddsAReturnConversion(
        string result, string expression, string expectedWarning)
    {
        // arrange
        var test = new CompilationTest($$"""
            {{Declarations}}
            [Step] public partial record Report
            {
                private static string? MaybeNull(int n) => n > 0 ? null : "ok";
                private IStep<{{result}}> Execute() => {{expression}};
            }
            """);
        var cancellationToken = TestContext.Current.CancellationToken;

        // act
        var run = test.Run();
        var diagnostics = run.Output.GetDiagnostics(cancellationToken).Where(static d => d.Severity >= DiagnosticSeverity.Warning).ToArray();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var authored = Assert.Single(diagnostics, d => d.Location.SourceTree is { } tree && run.Input.ContainsSyntaxTree(tree));
        Assert.Equal(expectedWarning, authored.Id);
        Assert.All(diagnostics, d =>
        {
            Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
            Assert.Equal(expectedWarning, d.Id);
            Assert.Equal(authored.Location.GetMappedLineSpan().Span, d.Location.GetMappedLineSpan().Span);
        });
    }

    [Theory]
    [InlineData("Func<string?, int>", "(string s) => s.Length", "f(\"value\")", "CS8622")]
    [InlineData("Func<string?, int>", "delegate(string s) { return s.Length; }", "f(\"value\")", "CS8622")]
    [InlineData("Func<int, string>", "Report.MaybeNull", "f(1).Length", "CS8621")]
    public void Generate_Should_KeepTheMappedWarning_When_OkConvertsADelegate(
        string type, string value, string result, string warning)
    {
        // arrange
        var test = new CompilationTest($$"""
            using System;
            {{Declarations}}
            [Step] public partial record Report
            {
                private static string? MaybeNull(int n) => n > 0 ? null : "ok";
                private IStep<int> Execute() => S.Val(3)
                    .Then(x => Flow.Ok<{{type}}>({{value}})).Then(f => S.Count({{result}}));
            }
            """);
        var tree = test.Compilation.SyntaxTrees.Single();

        // act
        var run = test.Run();
        var diagnostics = run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static d => d.Severity >= DiagnosticSeverity.Warning).ToArray();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Equal(2, diagnostics.Length);
        var authored = Assert.Single(diagnostics, d => d.Location.SourceTree == tree);
        var copied = Assert.Single(diagnostics, d => d.Location.SourceTree != tree);
        Assert.Equal(warning, authored.Id);
        Assert.Equal(authored.Id, copied.Id);
        Assert.Equal(authored.GetMessage(), copied.GetMessage());
        Assert.Equal(authored.Location.GetMappedLineSpan().Path, copied.Location.GetMappedLineSpan().Path);
        Assert.Equal(authored.Location.GetMappedLineSpan().Span, copied.Location.GetMappedLineSpan().Span);
    }

    [Theory]
    [InlineData("Func<string?, int>", "Flow.Ok<Func<string?, int>>((string s) => s.Length)", "CS8622", "(string s) =>")]
    [InlineData("Func<string?, int>", "S.A(3).Then(x => Flow.Ok<Func<string?, int>>((string s) => s.Length + x))", "CS8622", "(string s) =>")]
    [InlineData("Func<string?, int>", "S.A(3).Then(x => Flow.Ok((string s) => s.Length + x))", "CS8619", null)]
    [InlineData("Func<int, string>", "S.A(3).Then(x => Flow.Ok(H.MaybeNull))", "CS8619", null)]
    public void Generate_Should_KeepOnlyTheAuthoredWarning_When_ATerminalOkConvertsADelegate(
        string type, string body, string warning, string? warningText)
    {
        // arrange
        var test = new CompilationTest($$"""
            using System;
            {{Declarations}}
            public static partial class S
            {
                [Step] public partial record A(int X) { private int Execute() => X; }
            }
            public static class H
            {
                public static string? MaybeNull(int v) => v > 100 ? null : "s" + v;
            }
            [Step] public partial record Report
            {
                private IStep<{{type}}> Execute() => {{body}};
            }
            """);
        var cancellationToken = TestContext.Current.CancellationToken;
        var tree = test.Compilation.SyntaxTrees.Single();
        var source = tree.GetText(cancellationToken);
        var fragment = warningText ?? body;
        var start = source.ToString().IndexOf(fragment, StringComparison.Ordinal);
        var expected = source.Lines.GetLinePositionSpan(new(start, fragment.Length));

        // act
        var run = test.Run();
        var diagnostics = run.Output.GetDiagnostics(cancellationToken).Where(static d => d.Severity >= DiagnosticSeverity.Warning);

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal(warning, diagnostic.Id);
        Assert.Same(tree, diagnostic.Location.SourceTree);
        Assert.Equal(tree.FilePath, diagnostic.Location.GetMappedLineSpan().Path);
        Assert.Equal(expected, diagnostic.Location.GetMappedLineSpan().Span);
    }

    [Fact]
    public void Generate_Should_CompileWithoutWarnings_When_OkHasANullableDefault()
    {
        // arrange
        var test = new CompilationTest($$"""
            {{Declarations}}
            [Step] public partial record Report
            {
                private IStep<int> Execute() => S.Val(3).Then(x => Flow.Ok<string?>(default)).Map(s => s?.Length ?? 0);
            }
            """);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData(600)]
    [InlineData(1100)]
    public void Generate_Should_EmitMetadata_When_TheChildOperandIsLong(int length)
    {
        // arrange
        var text = new string('a', length);
        var test = new CompilationTest($$"""
            {{Declarations}}
            [Step] public partial record Report
            {
                private IStep<int> Execute() => S.Val(3)
                    .Then(x => S.Echo<string>(S.Val<string?>("{{text}}" + x)))
                    .Map(s => s?.Length ?? 0);
            }
            """);
        using var assembly = new MemoryStream();

        // act
        var run = test.Run();
        var emitted = run.Output.Emit(assembly, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        var helpers = run.Result.GeneratedSources.SelectMany(source => source.SyntaxTree.GetRoot()
            .DescendantNodes().OfType<MethodDeclarationSyntax>());
        var helper = Assert.Single(helpers, static method => method.Identifier.ValueText == "Execute_Call_Echo");
        Assert.All(helper.ParameterList.Parameters, static parameter => Assert.True(parameter.Identifier.ValueText.Length <= 512));
    }

    [Theory]
    [InlineData("__child")]
    [InlineData("__child_______________")]
    [InlineData("@__child_______________")]
    public void Generate_Should_KeepTheChildSpan_When_TheSyntheticNameCouldShadowAParameter(string name)
    {
        // arrange
        var test = new CompilationTest($$"""
            {{Declarations}}
            [Step] public partial record Report
            {
                private static string? MaybeNull(int n) => n > 0 ? null : "ok";
                private IStep<int> Execute() => S.Val(3)
                    .Then({{name}} => S.WithExtra(S.Val<string>("v"), MaybeNull({{name}})))
                    .Map(s => s?.Length ?? 0);
            }
            """);
        var tree = test.Compilation.SyntaxTrees.Single();

        // act
        var run = test.Run();
        var diagnostics = run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static d => d.Severity >= DiagnosticSeverity.Warning).ToArray();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Equal(2, diagnostics.Length);
        var authored = Assert.Single(diagnostics, d => d.Location.SourceTree == tree);
        var copied = Assert.Single(diagnostics, d => d.Location.SourceTree != tree);
        Assert.Equal("CS8620", authored.Id);
        Assert.Equal(authored.Id, copied.Id);
        Assert.Equal(authored.Location.GetMappedLineSpan().Path, copied.Location.GetMappedLineSpan().Path);
        Assert.Equal(authored.Location.GetMappedLineSpan().Span, copied.Location.GetMappedLineSpan().Span);
    }

    [Fact]
    public void Generate_Should_PreserveBothChildSpans_When_TwoOperandsHaveEqualWidth()
    {
        // arrange
        var test = new CompilationTest($$"""
            {{Declarations}}
            [Step] public partial record Report
            {
                private IStep<int> Execute() => S.Val(3)
                    .Then(x => S.Echo<string>(S.Val<string?>("v" + x)))
                    .Then(s => S.Echo<string>(S.Val<string?>("w" + s)))
                    .Map(s => s.Length);
            }
            """);
        var tree = test.Compilation.SyntaxTrees.Single();
        var cancellationToken = TestContext.Current.CancellationToken;
        var operands = tree.GetRoot(cancellationToken).DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Where(static call => call.Expression.ToString() == "S.Echo<string>")
            .Select(static call => call.ArgumentList.Arguments.Single().Expression).ToArray();

        // act
        var run = test.Run();
        var diagnostics = run.Output.GetDiagnostics(cancellationToken).Where(static d => d.Id == "CS8620").ToArray();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Equal(2, operands.Length);
        Assert.Equal(operands[0].Span.Length, operands[1].Span.Length);
        Assert.Equal(2, diagnostics.Count(d => d.Location.SourceTree == tree));
        var copied = diagnostics.Where(d => d.Location.SourceTree != tree)
            .Select(static d => d.Location.GetMappedLineSpan()).OrderBy(static span => span.StartLinePosition.Line);
        Assert.Equal(operands.Select(static operand => operand.GetLocation().GetLineSpan().Span),
            copied.Select(static span => span.Span));
        var helpers = run.Result.GeneratedSources.SelectMany(source => source.SyntaxTree.GetRoot(cancellationToken)
            .DescendantNodes().OfType<MethodDeclarationSyntax>()).Where(static helper =>
                helper.Identifier.ValueText.StartsWith("Execute_Call_Echo", StringComparison.Ordinal)).ToArray();
        Assert.Equal(2, helpers.Length);
        Assert.All(helpers, helper => Assert.Equal(operands[0].Span.Length,
            helper.ParameterList.Parameters.Last().Identifier.ValueText.Length));
    }

    [Fact]
    public void Generate_Should_MapTheChildWarning_When_TheAuthoredConversionWarns()
    {
        // arrange
        var test = new CompilationTest($$"""
            {{Declarations}}
            [Step] public partial record Report
            {
                private static string? MaybeNull(int n) => n > 0 ? null : "ok";
                private IStep<int> Execute() => S.Val(3)
                    .Then(x => S.WithExtra(S.Val<string>("v" + x), MaybeNull(x)))
                    .Map(s => s?.Length ?? 0);
            }
            """);
        var cancellationToken = TestContext.Current.CancellationToken;
        var tree = test.Compilation.SyntaxTrees.Single();
        var call = tree.GetRoot(cancellationToken).DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Single(static invocation => invocation.Expression.ToString() == "S.WithExtra");
        var operand = call.ArgumentList.Arguments[0].Expression.GetLocation().GetLineSpan();

        // act
        var run = test.Run();
        var diagnostics = run.Output.GetDiagnostics(cancellationToken).Where(static d => d.Id == "CS8620").ToArray();

        // assert
        Assert.Single(diagnostics, d => d.Location.SourceTree == tree);
        var copy = Assert.Single(diagnostics, d => d.Location.SourceTree != tree);
        Assert.Equal(operand.Path, copy.Location.GetMappedLineSpan().Path);
        Assert.Equal(operand.Span, copy.Location.GetMappedLineSpan().Span);
    }

    private const string NullFactSteps = """
        using System.Collections.Generic;
        using System.Diagnostics.CodeAnalysis;
        using System.Linq;
        using Foam;
        public sealed class Node
        {
            public Node? Next { get; set; }
            public string? Name { get; set; }
            public int? Id { get; set; }
            public bool Find(out Node found) { found = this; return true; }
            public bool TryNext([NotNullWhen(true)] out Node? next) { next = Next; return next is not null; }
        }
        public static partial class S
        {
            [Step] public partial record Val<T>(T Value) { private T Execute() => Value; }
            [Step] public partial record Give(int Value) { private string? Execute() => Value > 0 ? "v" : null; }
            [Step] public partial record Read(string Value) { private int Execute() => Value.Length; }
            [Step] public partial record Visit(Node Value) { private int Execute() => Value.GetHashCode(); }
        }
        public sealed record Missing;
        public static partial class S
        {
            [Step] public partial record Find(string Value) { private Result<int> Execute() => Value.Length > 0 ? Flow.Ok(1) : Flow.Error(new Missing()); }
            [Step] public partial record Echo<T>(IStep<T> Child) { private IStep<T> Execute() => Child; }
            [Step] public partial record Call(System.Action Value) { private int Execute() => 1; }
        }
        public class Shape { public string? Label; }
        public sealed class Circle : Shape { public string? Tag; public static int Zero => 0; }
        public static class Cache
        {
            public static string? Url { get; set; }
            [MemberNotNullWhen(true, nameof(Url))] public static bool Ready => Url is not null;
        }
        """;

    [Theory]
    [InlineData("Text is null ? Flow.Ok(0) : S.Read(Text)")]
    [InlineData("Text is not null ? S.Read(Text) : Flow.Ok(0)")]
    [InlineData("Text == null ? Flow.Ok(0) : S.Read(Text)")]
    [InlineData("Text != null ? S.Read(Text) : Flow.Ok(0)")]
    [InlineData("Text is { } text ? S.Read(Text).Map(n => n + text.Length) : Flow.Ok(0)")]
    [InlineData("Text is not { } text ? Flow.Ok(0) : S.Read(Text).Map(n => n + text.Length)")]
    [InlineData("Text is { } text && text.Length > 0 ? S.Read(Text) : Flow.Ok(0)")]
    [InlineData("string.IsNullOrEmpty(Text) ? Flow.Ok(0) : S.Read(Text)")]
    [InlineData("Loaded ? S.Read(Name) : Flow.Ok(0)")]
    [InlineData("this.Loaded ? S.Read(Name) : Flow.Ok(0)")]
    [InlineData("Ensure() ? S.Read(Name) : Flow.Ok(0)")]
    [InlineData("Cache.Ready ? S.Read(Cache.Url) : Flow.Ok(0)")]
    [InlineData("Node.Next is null ? Flow.Ok(0) : S.Visit(Node.Next)")]
    [InlineData("Node.Next is { Name: not null } ? S.Read(Node.Next.Name) : Flow.Ok(0)")]
    [InlineData("Node.Next?.Name == null ? Flow.Ok(0) : S.Read(Node.Next.Name)")]
    [InlineData(
        "Node.Next is null ? Flow.Ok(0) : Node.Next.Name is null ? Flow.Ok(1) : S.Visit(Node.Next).Map(n => n + Node.Next.Name.Length)")]
    [InlineData("Node.Id is null ? Flow.Ok(0) : S.Val(Node.Id.Value)")]
    [InlineData("Node.Id.HasValue ? S.Val(Node.Id.Value) : Flow.Ok(0)")]
    [InlineData("Text is null ? Flow.Ok(0) : Flow.Ok(Text.Length)")]
    [InlineData("Text is null ? Flow.Ok(0) : S.Echo(S.Read(Text))")]
    [InlineData("S.Echo<int>(Text is null ? Flow.Ok(0) : S.Read(Text))")]
    [InlineData("Text is null ? Flow.Ok(0) : S.Val(1).Then(n => S.Val<int>(n + Text.Length))")]
    [InlineData("Text is null ? Flow.Ok(0) : S.Val(1).Map(n => { return n + Text.Length; })")]
    [InlineData("Text is null ? Flow.Ok(0) : from n in S.Val(1) let extra = Text.Length select n + extra")]
    [InlineData("S.Val(1).Then<int, int>(n => n > 0 && Text is not null ? S.Read(Text) : Flow.Ok(0))")]
    [InlineData("S.Give(1).Then<string?, int>(s => s is null ? Flow.Ok(0) : S.Read(s))")]
    [InlineData(
        "S.Give(1).Then<string?, int>(s => s is null ? Flow.Ok(0) : S.Read(s).Then(n => S.Val<int>(n).Then(s => S.Val<int>(s))))")]
    [InlineData(
        "S.Give(1).Then<string?, int>(s => S.Give(2).Then<string?, int>(t => s is null || t != s ? Flow.Ok(0) : S.Read(t)))")]
    [InlineData(
        "Text is null ? S.Val(0) : S.Read(Text).Then(n => Text is { Length: > 1 } text ? S.Read(text) : S.Read(Text))")]
    [InlineData(
        "S.Val(Node).Then<Node, int>(Next => Node is { Next.Name: not null } ? S.Read(Node.Next.Name) : Flow.Ok(0))")]
    [InlineData(
        "S.Val(1).Then<int, int>(Next => Text is null || new Node { Next = Node }.Next is null ? Flow.Ok(0) : S.Read(Text))")]
    [InlineData(
        "Text is { } t && new[] { Text }.Length > 0 && System.Array.Exists(new[] { 1 }, t => t > 0) ? S.Read(Text).Map(n => n + t.Length) : Flow.Ok(0)")]
    [InlineData(
        "Text is { } t && System.Array.Exists(new[] { Text }, x => x is { } y && y == t) ? S.Read(Text) : Flow.Ok(0)")]
    [InlineData("Text is null ? Flow.Ok(0) : Text.Length switch { 0 => Flow.Ok(1), _ => S.Read(Text) }")]
    [InlineData("Text is null ? Flow.Ok(0) : S.Find(Text).OrElse(error => S.Val(Text.Length))")]
    [InlineData("new { Text }.Text is null || Text is null ? Flow.Ok(0) : S.Read(Text)")]
    [InlineData("S.Give(1).Then<string?, int>(s => new { s }.s is null ? Flow.Ok(0) : S.Val(1))")]
    [InlineData("S.Val(1).Then<int, int>(n => (n, 1).n > 0 ? Flow.Ok(0) : S.Val(1))")]
    [InlineData(
        "S.Val(1).Then<int, int>(n => n > 0 ? new { n }.n > 1 && (n, 1).n > 1 ? S.Val(1) : Flow.Ok(0) : Flow.Ok(1))")]
    [InlineData("Node.Next is { } x && new { x }.x is not null && (x, 1).x is not null ? S.Visit(x) : Flow.Ok(0)")]
    [InlineData(
        "(from item in Items let hash = item.GetHashCode() select new { item, hash }).Any(p => p.hash > 0) ? Flow.Ok(0) : S.Val(Number)")]
    [InlineData(
        "(from item in Items select (item, 1)).Any(p => p.item is null) ? Flow.Ok(0) : S.Val(1).Then<int, int>(item => S.Val<int>(item))")]
    [InlineData(
        "(from item in Items select new { item }).Any(p => p.item is null) ? Flow.Ok(0) : S.Val(1).Then<int, int>(item => S.Val<int>(item))")]
    [InlineData("Shape is Circle Circle ? S.Val<int>(Circle.GetHashCode()) : Flow.Ok(0)")]
    [InlineData("Shape is not Circle Circle ? Flow.Ok(0) : S.Val<int>(Circle.GetHashCode())")]
    [InlineData("Shape is Circle Circle && Circle.Zero == 0 ? S.Val<int>(Circle.GetHashCode()) : Flow.Ok(0)")]
    [InlineData("Round is { } Circle && Circle.Zero == 0 ? S.Val<int>(Circle.GetHashCode()) : Flow.Ok(0)")]
    [InlineData(
        "S.Val(1).Then<int, int>(Node => Node > 0 || new Node().Next is null || Text is null ? Flow.Ok(0) : S.Read(Text))")]
    [InlineData("S.Val(1).Then<int, int>(Circle => Shape is Circle ? S.Val(1) : Flow.Ok(Number))")]
    [InlineData("Node.Next is { } x && x.Name is not null ? S.Read(x.Name) : Flow.Ok(1)")]
    [InlineData("Node.Next is { Name: not null } x ? S.Read(x.Name) : Flow.Ok(1)")]
    [InlineData("Node.Next is { Name: not null } x ? Flow.Ok(x.Name.Length) : Flow.Ok(1)")]
    [InlineData("Shape is Circle { Tag: not null } c ? S.Read(c.Tag) : Flow.Ok(1)")]
    [InlineData("Node.Next is not { Name: not null } x ? Flow.Ok(1) : S.Read(x.Name)")]
    [InlineData("Text is { } t ? t.Length > 0 ? S.Read(Text).Map(n => n + t.Length) : Flow.Ok(0) : Flow.Ok(1)")]
    [InlineData(
        "S.Give(1).Then<string?, int>(s => s is null || Text is null ? Flow.Ok(0) : S.Read(Text).Then(s => S.Val<int>(s + Text.Length)))")]
    [InlineData(
        "S.Give(1).Then<string?, int>(s => s?.Length > 0 && s.Length > 1 && Text is not null ? S.Read(s).Then(s => S.Val<int>(s + Text.Length)) : Flow.Ok(0))")]
    [InlineData(
        "Text is null || Name is null ? Flow.Ok(0) : S.Val(1).Then<int, int>(Name => S.Val<int>(Name + Text.Length))")]
    [InlineData(
        "Text is null ? Flow.Ok(0) : S.Val(1).Then<int, int>(Text => S.Val<int>(Text + this.Text.Length))")]
    [InlineData(
        "Title is null || Text is null ? Flow.Ok(0) : S.Val(1).Then<int, int>(Title => S.Val<int>(Title + Text.Length + Report.Title.Length))")]
    [InlineData(
        "new { Name }.Name is null || (Name, 1).Name is null || Text is null ? Flow.Ok(0) : S.Val(1).Then<int, int>(Name => S.Val<int>(Name + Text.Length))")]
    [InlineData(
        "$\"{Title}\" == nameof(Title) || Text is null ? Flow.Ok(0) : S.Val(1).Then<int, int>(Title => S.Val<int>(Title + Text.Length))")]
    [InlineData(
        "Text is null || !Has(Text) ? Flow.Ok(0) : S.Val(1).Then<int, int>(Has => S.Val<int>(Has + Text.Length))")]
    [InlineData("Node.Find(out var found) && found.Name is not null ? S.Read(found.Name) : Flow.Ok(0)")]
    [InlineData("Node.Find(out Node? found) && found?.Name is not null ? S.Read(found.Name) : Flow.Ok(0)")]
    [InlineData("Node.TryNext(out var next) && next.Name is not null ? Flow.Ok(next.Name.Length) : Flow.Ok(0)")]
    [InlineData(
        "Node.TryNext(out var next) && next.Name is not null && next.TryNext(out var last) && last.Name != null ? S.Read(next.Name + last.Name.Trim()) : Flow.Ok(0)")]
    [InlineData(
        "Node.Find(out var found) && Text is not null ? S.Val(1).Then<int, int>(found => S.Val<int>(found + Text.Length)) : Flow.Ok(0)")]
    [InlineData("Text is null ? Flow.Ok(1) : Text == Name ? S.Read(Name) : Flow.Ok(0)")]
    [InlineData("Text is null ? Flow.Ok(1) : Name != Text ? Flow.Ok(0) : Flow.Ok(Name.Length)")]
    [InlineData("Text is null ? Flow.Ok(1) : Text is var n ? S.Read(n) : Flow.Ok(0)")]
    [InlineData("Loaded ? Name == Text ? S.Read(Text) : Flow.Ok(0) : Flow.Ok(1)")]
    [InlineData("Check<int>() ? S.Read(Name) : Flow.Ok(0)")]
    [InlineData("Changed != null ? S.Call(Changed) : Flow.Ok(0)")]
    [InlineData("Odd ? S.Val(1) : Flow.Ok(0)")]
    [InlineData("Hollow ? S.Val(1) : Flow.Ok(0)")]
    [InlineData(
        "S.Give(1).Then<string?, int>(s => s is null ? Flow.Ok(0) : s == Text ? S.Read(Text) : Flow.Ok(1))")]
    [InlineData("Node.Next is { Name: not null } x ? x.Name == Text ? S.Read(Text) : Flow.Ok(1) : Flow.Ok(2)")]
    [InlineData("Node.Next is not { Name: not null } x ? Flow.Ok(2) : x.Name == Text ? S.Read(Text) : Flow.Ok(1)")]
    [InlineData(
        "Node.Next is { Name: not null } x ? x.Name != Text || Text is null ? Flow.Ok(1) : S.Read(Text) : Flow.Ok(2)")]
    [InlineData(
        "Node.Next is { Name: not null } x ? x.Name == Text ? S.Read(Text).Then(n => S.Val(2).Then<int, int>(x => S.Val<int>(n + x + Text.Length))) : Flow.Ok(1) : Flow.Ok(2)")]
    [InlineData(
        "Node.Find(out var found) && found.Name is not null ? found.Name == Text ? S.Read(Text) : Flow.Ok(1) : Flow.Ok(2)")]
    [InlineData(
        "S.Give(1).Then<string?, int>(s => s is { } v ? v == Text ? S.Read(Text).Map(n => n + v.Length) : Flow.Ok(1) : Flow.Ok(0))")]
    [InlineData(
        "S.Give(1).Then<string?, int>(s => s is null ? Flow.Ok(0) : s == Text ? S.Read(Text).Then(s => S.Val<int>(s + Text.Length)) : Flow.Ok(1))")]
    [InlineData(
        "Title is null || Text is null ? Flow.Ok(0) : S.Val(1).Then<int, int>(Title => Title > 0 && Text.Length > 0 ? S.Read(Text) : Flow.Ok(1))")]
    [InlineData(
        "Text is null || !Has(Text) ? Flow.Ok(0) : S.Val(1).Then<int, int>(Has => Has > 0 && Text.Length > 0 ? S.Read(Text) : Flow.Ok(1))")]
    [InlineData(
        "Title is null || Text is null ? Flow.Ok(0) : S.Val(Node).Then<Node, int>(n => n.Name is { } Title && Title == Text ? S.Read(Text) : Flow.Ok(1))")]
    [InlineData(
        "Name is null || Text is null ? Flow.Ok(0) : S.Val(Node).Then<Node, int>(n => n.Name is { } Name ? S.Read(Name + Text) : Flow.Ok(1))")]
    [InlineData("!Map.TryGetValue(1, out var v) ? Flow.Ok(0) : S.Read(v)")]
    [InlineData("Map.TryGetValue(1, out var v) ? Flow.Ok(0) : Flow.Ok(v is null ? 1 : 0)")]
    [InlineData("!Map.TryGetValue(1, out var v) ? Flow.Ok(0) : v.Length > 0 ? S.Read(v) : Flow.Ok(1)")]
    [InlineData(
        "!Map.TryGetValue(1, out var v) ? Flow.Ok(0) : S.Val(1).Then<int, int>(n => S.Val<int>(n + v.Length))")]
    [InlineData(
        "(Number > 0 ? !Map.TryGetValue(1, out var v) : !Map.TryGetValue(2, out v)) ? Flow.Ok(0) : S.Read(v)")]
    [InlineData("int.TryParse(Text, out var number) ? Flow.Ok(number) : Flow.Ok(number)")]
    [InlineData("!Node.TryNext(out var next) ? Flow.Ok(0) : Flow.Ok(next.GetHashCode())")]
    [InlineData("Text is { } value ? S.Read(value) : S.Val(value: 3)")]
    [InlineData("Text is not { } value ? S.Val(value: 3) : S.Read(value)")]
    [InlineData("Text is var n && n is not null ? Flow.Ok(0) : Flow.Ok(n is null ? 1 : n.Length)")]
    [InlineData("Node.Next is var x ? Flow.Ok(x is null ? 0 : 1) : Flow.Ok(2)")]
    [InlineData("!(Node.Next is { Name: not null } x) || x.Name.Length == 0 ? Flow.Ok(1) : S.Read(x.Name)")]
    [InlineData(
        "Node.Next is not { } x || x.Name is null ? Flow.Ok(0) : x.Name == Text ? S.Read(Text) : Flow.Ok(1)")]
    [InlineData(
        "Flow.WhenAll(S.Val(\"abcdef\"), S.Val(1)).Then<string, int, int>((v, w) => S.Val(1).Then<int, int>(n => (from a in new[] { true } join b in new[] { Text is not null } on a equals b select a).Any() ? (from a in S.Read(v) from b in S.Val<int>(v.Length) select a + b + (Text is null ? 0 : 1)) : Flow.Ok(0)))")]
    [InlineData(
        "!(from a in Items join b in Items on a equals b where b is not null select b).Any() ? Flow.Ok(0) : from a in S.Val(1) from b in S.Val(2) select a + b + Items.Count")]
    public void Generate_Should_CompileWithoutNullableWarnings_When_AConditionChecksForNull(string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{NullFactSteps}}
            [Step] public partial record Report(
                string? Text, Node Node, string? Name, int Number, Shape Shape, Circle? Round, List<object> Items,
                Dictionary<int, string> Map)
            {
                [MemberNotNullWhen(true, nameof(Name))]
                private bool Loaded => Name is not null;

                [MemberNotNull(nameof(Name))]
                private bool Ensure() => Name is not null ? true : throw new System.InvalidOperationException();

                private static string? Title => null;

                private bool Has(string? value) => value is not null;

                [MemberNotNullWhen(true, nameof(Name))]
                private bool Check<T>() => Name is not null;

                private event System.Action? Changed;

                private void Raise() => Changed?.Invoke();

                [MemberNotNullWhen(true, (string[])null!)]
                private bool Odd => true;

                [MemberNotNullWhen(true, new string[] { null! })]
                private bool Hollow => true;

                private IStep<int> Execute() => {{body}};
            }
            """);
        test.SetOptions(test.Compilation.Options.WithGeneralDiagnosticOption(ReportDiagnostic.Error));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData(
        "Title is null || Text is null ? Flow.Ok(0) : S.Val(1).Then<int, int>(Report => S.Val(2).Then<int, int>(Title => S.Val<int>(Report + Title + Text.Length)))")]
    [InlineData(
        "S.Val(1).Then<int, int>(Report => Text is null || $\"{Title}\" == \"\" ? Flow.Ok(0) : S.Val(2).Then<int, int>(Title => S.Val<int>(Report + Title + Text.Length)))")]
    public void Generate_Should_CompileWithoutErrors_When_AVariableCouldCaptureAMemberQualifier(string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{NullFactSteps}}
            [Step] public partial record Report(string? Text)
            {
                private static string? Title => null;

                private IStep<int> Execute() => {{body}};
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = run.Output.GetDiagnostics(TestContext.Current.CancellationToken);

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.DoesNotContain(diagnostics, static d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("Later is null ? Flow.Ok(0) : S.Read(Later)")]
    [InlineData("Later is null ? Flow.Ok(0) : Flow.Ok(Later.Length)")]
    public void Generate_Should_StateTheNullFact_When_TheCheckedMemberIsAddedByAnotherGenerator(string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{NullFactSteps}}
            [Step] public partial record Report
            {
                private IStep<int> Execute() => {{body}};
            }
            """);
        var cancellationToken = TestContext.Current.CancellationToken;
        var other = CSharpSyntaxTree.ParseText(
            "partial record Report { private string? Later => null; }",
            (CSharpParseOptions)test.Compilation.SyntaxTrees.Single().Options,
            "Later.cs",
            cancellationToken: cancellationToken);

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var diagnostics = run
            .Output.AddSyntaxTrees(other)
            .GetDiagnostics(cancellationToken)
            .Where(static d => d.Severity >= DiagnosticSeverity.Warning);

        // assert
        Assert.Empty(diagnostics);
    }

    [Theory]
    [InlineData("Number == 0 ? S.Val(1) : Flow.Ok(2)")]
    [InlineData("Text is null ? Flow.Ok(0) : S.Val(Number)")]
    [InlineData("string.IsNullOrEmpty(Text) ? S.Val(Number) : Flow.Ok(0)")]
    [InlineData("Text is { } t ? S.Val(1) : Flow.Ok(0)")]
    [InlineData("Items.Any(x => x is null) ? Flow.Ok(0) : S.Val(1)")]
    public void Generate_Should_StateNoNullFact_When_TheBranchSharesNoNameWithTheCondition(string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{NullFactSteps}}
            [Step] public partial record Report(string? Text, int Number, List<object> Items)
            {
                private IStep<int> Execute() => {{body}};
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.All(
            run.Result.GeneratedSources,
            static source => Assert.DoesNotContain("__FoamAssume", source.SourceText.ToString()));
    }

    [Theory]
    [InlineData("Text is null ? S.Read(Text) : Flow.Ok(0)", "CS8604")]
    [InlineData("Text is not null ? Flow.Ok(0) : S.Read(Text)", "CS8604")]
    [InlineData("Text != null ? Flow.Ok(0) : Flow.Ok(Text.Length)", "CS8602")]
    [InlineData("Node.Next is { } next ? S.Read(next.Name) : Flow.Ok(0)", "CS8604")]
    [InlineData("Text is { } t ? S.Give(1).Then<string?, int>(t => S.Read(t)) : Flow.Ok(0)", "CS8604")]
    [InlineData("Text is var n ? S.Read(n) : Flow.Ok(0)", "CS8604")]
    [InlineData("Node.TryNext(out var next) ? Flow.Ok(0) : S.Visit(next)", "CS8604")]
    public void Generate_Should_KeepTheMappedWarning_When_TheBranchReadsANullValue(string body, string warning)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{NullFactSteps}}
            [Step] public partial record Report(string? Text, Node Node)
            {
                private IStep<int> Execute() => {{body}};
            }
            """);
        var tree = test.Compilation.SyntaxTrees.Single();

        // act
        var run = test.Run();
        var diagnostics = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static d => d.Severity >= DiagnosticSeverity.Warning)
            .ToArray();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var authored = Assert.Single(diagnostics, d => d.Location.SourceTree == tree);
        var copy = Assert.Single(diagnostics, d => d.Location.SourceTree != tree);
        Assert.Equal(warning, authored.Id);
        Assert.Equal(warning, copy.Id);
        Assert.Equal(authored.Location.GetMappedLineSpan().Span, copy.Location.GetMappedLineSpan().Span);
    }

    [Theory]
    [InlineData("Text is { } value ? Flow.Ok(0) : S.Read(value)")]
    [InlineData("Text is not string s ? Flow.Ok(s.Length) : Flow.Ok(0)")]
    [InlineData("Text is null || int.TryParse(Text, out var number) ? Flow.Ok(number) : Flow.Ok(0)")]
    [InlineData("Number > 0 && int.TryParse(Text, out var number) ? Flow.Ok(0) : Flow.Ok(number)")]
    public void Generate_Should_KeepTheAssignmentError_When_TheBranchReadsAnUnassignedVariable(string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{NullFactSteps}}
            [Step] public partial record Report(string? Text, int Number)
            {
                private IStep<int> Execute() => {{body}};
            }
            """);
        var tree = test.Compilation.SyntaxTrees.Single();

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var errors = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.All(errors, static d => Assert.Equal("CS0165", d.Id));
        Assert.Single(errors, d => d.Location.SourceTree == tree);
        Assert.Single(errors, d => d.Location.SourceTree != tree);
    }

    [Fact]
    public void Generate_Should_ReportOnlyTheAuthoredError_When_ABranchQueryRedeclaresAConditionVariable()
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{NullFactSteps}}
            [Step] public partial record Report(Dictionary<int, string> Map)
            {
                private IStep<int> Execute()
                    => !(from a in new[] { true } join b in new[] { Map.TryGetValue(1, out var v) } on a equals b select a).Any()
                        ? Flow.Ok(0)
                        : from v in S.Val(3) from b in S.Val<int>(v) select v + b;
            }
            """);
        var tree = test.Compilation.SyntaxTrees.Single();

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var errors = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.NotEmpty(errors);
        Assert.All(errors, d => Assert.Equal(("CS1931", tree), (d.Id, d.Location.SourceTree)));
    }

    [Theory]
    [InlineData(
        "",
        "Map.TryGetValue(1, out var v) ? Flow.Ok(0) : Map.TryGetValue(2, out v) ? S.Read(v) : Flow.Ok(1)")]
    [InlineData(
        "",
        "Map.TryGetValue(1, out var v) ? Map.TryGetValue(2, out v) ? S.Read(v) : Flow.Ok(1) : Flow.Ok(0)")]
    [InlineData(
        "",
        "Map.TryGetValue(1, out var v) ? S.Val(Map.TryGetValue(2, out v) ? 1 : 0).Then<int, int>(n => S.Read(v ?? \"\")) : Flow.Ok(0)")]
    [InlineData("", "int.TryParse(Text, out var n) ? Flow.Ok(0) : int.TryParse(Name, out n) ? Flow.Ok(n) : Flow.Ok(1)")]
    [InlineData(
        "",
        "!Map.TryGetValue(1, out var v) ? Flow.Ok(0) : S.Val(Map.TryGetValue(2, out v) ? v.Length : 0)")]
    [InlineData("", "Text is { } v ? S.Read(v) : S.Val((v = \"x\").Length)")]
    [InlineData("", "Map.TryGetValue(1, out var v) || Number > 0 ? S.Val((v = \"x\").Length) : Flow.Ok(0)")]
    [InlineData(
        "#nullable disable",
        "Map.TryGetValue(1, out var Field) ? Flow.Ok(0) : Map.TryGetValue(2, out Field) ? S.Read(Field) : Flow.Ok(1)")]
    [InlineData(
        "#nullable disable",
        "Map.TryGetValue(1, out var Field) ? Map.TryGetValue(2, out Field) ? S.Read(Field) : Flow.Ok(1) : Flow.Ok(0)")]
    public void Generate_Should_RejectTheWrite_When_ABranchWritesAConditionVariable(string directive, string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{directive}}
            {{NullFactSteps}}
            [Step] public partial record Report(string? Text, string? Name, int Number, Dictionary<int, string> Map)
            {
                private string Field = "authored";

                private IStep<int> Execute() => {{body}};
            }
            """);
        var tree = test.Compilation.SyntaxTrees.Single();

        // act
        var run = test.Run();
        var copied = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity == DiagnosticSeverity.Error && d.Location.SourceTree != tree);

        // assert
        var rejection = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", rejection.Id);
        Assert.Contains("a value from the composition", rejection.GetMessage());
        Assert.Empty(copied);
    }

    [Theory]
    [InlineData("!Node.Find(out var found) ? Flow.Ok(0) : S.Visit(found)")]
    [InlineData("int.TryParse(Text, out var number) ? Flow.Ok(number) : Flow.Ok(number)")]
    public void Generate_Should_CompileWithoutErrors_When_NullableIsDisabledAndABranchReadsAConditionVariable(
        string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            #nullable disable
            {{NullFactSteps}}
            [Step] public partial record Report(string Text, Node Node)
            {
                private IStep<int> Execute() => {{body}};
            }
            """);

        // act
        var run = test.Run();
        var diagnostics = run.Output.GetDiagnostics(TestContext.Current.CancellationToken);

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.DoesNotContain(diagnostics, static d => d.Severity == DiagnosticSeverity.Error);
    }

    [Theory]
    [InlineData("#pragma warning disable CS0472", "")]
    [InlineData("", "CS0472")]
    public void Generate_Should_AddNoWarning_When_TheConditionWarns(string pragma, string expected)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            {{pragma}}
            {{NullFactSteps}}
            [Step] public partial record Report(int Number)
            {
                private IStep<int> Execute() => Number == null ? Flow.Ok(0) : S.Val(Number);
            }
            """);
        var tree = test.Compilation.SyntaxTrees.Single();

        // act
        var run = test.Run();
        var diagnostics = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static d => d.Severity >= DiagnosticSeverity.Warning)
            .ToArray();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        Assert.All(diagnostics, d => Assert.Equal(expected, d.Id));
        Assert.Equal(expected.Length == 0 ? 0 : 2, diagnostics.Length);
    }
}
