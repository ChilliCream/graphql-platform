using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class GenericConstraintTests
{
    [Theory]
    [InlineData(
        "public partial record Cls<T>(T Value) where T : class { private string Execute() => Value.ToString()!; }",
        "string",
        "Cls<string>(\"hello\")",
        "hello")]
    [InlineData(
        "public partial record Face<T>(T Value) where T : IHasId { private int Execute() => Value.Id; }",
        "int",
        "Face<Item>(new Item())",
        42)]
    [InlineData(
        "public partial record Nn<TItem>(TItem Value) where TItem : notnull, new() { private string Execute() => \"x\"; }",
        "string",
        "Nn<Item>(new Item())",
        "x")]
    [InlineData(
        "public partial record Un<T>(T Value) where T : struct { private string Execute() => Value.ToString()!; }",
        "string",
        "Un<int>(7)",
        "7")]
    [InlineData(
        "public sealed partial record Optional<T>(T Value) where T : class? { private int Execute() => Value is null ? 0 : 1; }",
        "int",
        "Optional<string?>(null)",
        0)]
    [InlineData(
        "public sealed partial record Bits<T>(T Value) where T : unmanaged { private string Execute() => Value.ToString()!; }",
        "string",
        "Bits(7)",
        "7")]
    [InlineData(
        "public sealed partial record FromBase<T>(T Value) where T : Base { private int Execute() => Value.Id; }",
        "int",
        "FromBase(new Item())",
        42)]
    [InlineData(
        "public sealed partial record Compare<T>(T Value) where T : System.IComparable<T> { private int Execute() => Value.CompareTo(Value); }",
        "int",
        "Compare(7)",
        0)]
    [InlineData(
        "public sealed partial record Derived<@class, TBase>(@class Value) where @class : TBase { private int Execute() => 42; }",
        "int",
        "Derived<Item, Base>(new Item())",
        42)]
    [InlineData(
        "public sealed partial record MaybeFace<T>(T Value) where T : IHasId? { private int Execute() => Value?.Id ?? 0; }",
        "int",
        "MaybeFace<IHasId?>(null)",
        0)]
    [InlineData(
        "public sealed partial record New<T>(T Value) where T : new() { private bool Execute() => new T() is not null; }",
        "bool",
        "New(new Item())",
        true)]
    [InlineData(
        "public sealed partial record RefAware<T>() where T : allows ref struct { private int Execute() => 42; }",
        "int",
        "RefAware<System.Span<int>>()",
        42)]
    [InlineData(
        "public sealed partial record CompareValue<T>(T Value) where T : struct, System.IComparable<T> { private int Execute() => Value.CompareTo(Value); }",
        "int",
        "CompareValue(7)",
        0)]
    [InlineData(
        "public readonly partial record struct ValueRead<T>(T Value) where T : class { private string Execute() => Value.ToString()!; }",
        "string",
        "ValueRead(\"hello\")",
        "hello")]
    public async Task Generate_Should_CopyTheConstraints_When_AStepIsGeneric(
        string declaration,
        string resultType,
        string call,
        object expected)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            namespace Example;

            public interface IHasId { int Id { get; } }
            public class Base { public int Id => 42; }
            public sealed class Item : Base, IHasId;

            public static partial class S
            {
                [Step] {{declaration}}
            }

            [Step]
            public sealed partial record Pipeline
            {
                private IStep<{{resultType}}> Execute() => S.{{call}};
            }

            public static class Probe
            {
                public static async System.Threading.Tasks.Task<object> Run()
                    => (await new StepExecutor().ExecuteAsync<{{resultType}}>(new Pipeline())).Value!;
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(expected, await ExecuteAsync(run));
    }

    [Theory]
    [InlineData("class", "string")]
    [InlineData("IHasId", "IHasId")]
    [InlineData("Base", "Base")]
    [InlineData("System.IComparable<T>", "string")]
    public async Task Generate_Should_AcceptANullableArgument_When_TheStepIsDeclaredWithoutNullability(
        string constraint,
        string typeArgument)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            namespace Example;

            public interface IHasId;
            public class Base;

            #nullable disable
            public static partial class S
            {
                [Step]
                public sealed partial record Read<T>(T Value) where T : {{constraint}}
                {
                    private int Execute() => Value is null ? 42 : 0;
                }
            }
            #nullable restore

            [Step]
            public sealed partial record Pipeline
            {
                private IStep<int> Execute() => S.Read<{{typeArgument}}?>(null);
            }

            public static class Probe
            {
                public static async System.Threading.Tasks.Task<object> Run()
                    => (await new StepExecutor().ExecuteAsync<int>(new Pipeline())).Value;
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(42, await ExecuteAsync(run));
    }

    [Fact]
    public async Task Generate_Should_RunTheConstrainedLeaf_When_AWrapperDispatchesIt()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            namespace Example;

            public static partial class S
            {
                [Step] public sealed partial record Read<T>(T Value) where T : class
                {
                    private string Execute() => Value.ToString()!;
                }

                [Step] public sealed partial record Carry<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child;
                }
            }

            [Step] public sealed partial record Pipeline
            {
                private IStep<string> Execute() => S.Read("hello").Carry();
            }

            public static class Probe
            {
                public static async System.Threading.Tasks.Task<object> Run()
                    => (await new StepExecutor().ExecuteAsync<string>(new Pipeline())).Value;
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal("hello", await ExecuteAsync(run));
    }

    [Fact]
    public async Task Generate_Should_ReportOnlyTheWrapperDiagnostic_When_AWrapperIsConstrained()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            namespace Example;

            [Step] public sealed partial record Carry<T>(IStep<T> Child) where T : notnull
            {
                private IStep<T> Execute() => Child;
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM505", Assert.Single(await run.AnalyzeAsync()).Id);
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.DoesNotContain(
            run.Result.GeneratedSources,
            source => source.SourceText.ToString().Contains("Carry<T>(", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("class", "S.Read<int>(7)", "CS0452")]
    [InlineData("class", "S.Read(7)", "CS0452")]
    [InlineData("System.IDisposable", "S.Read<int>(7)", "CS0315")]
    public async Task Analyze_Should_LeaveTheConstraintErrorToCSharp_When_AnAuthoredCallViolatesIt(
        string constraint,
        string expression,
        string expectedError)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            namespace Example;

            public static partial class S
            {
                [Step] public sealed partial record Read<T>(T Value) where T : {{constraint}}
                {
                    private int Execute() => 42;
                }
            }

            [Step] public sealed partial record Pipeline
            {
                private IStep<int> Execute() => {{expression}};
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        var diagnostics = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);
        Assert.Contains(
            diagnostics,
            diagnostic => diagnostic.Id == expectedError && diagnostic.Location.SourceTree?.FilePath == "Steps.cs");
        Assert.All(diagnostics, diagnostic => Assert.Equal(expectedError, diagnostic.Id));
    }

    [Fact]
    public async Task Analyze_Should_ReportOnlyTheArgument_When_AnOverloadFailsForAnotherReason()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            namespace Example;

            public static partial class S
            {
                [Step] public sealed partial record Read<T>(T Value) where T : class
                {
                    private int Execute() => 42;
                }
            }

            [Step] public sealed partial record Pipeline
            {
                private IStep<int> Execute() => S.Read<string>("first", "second");
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM204", Assert.Single(await run.AnalyzeAsync()).Id);
        Assert.Contains(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            diagnostic => diagnostic.Id == "CS1501" && diagnostic.Location.SourceTree?.FilePath == "Steps.cs");
    }

    [Theory]
    [InlineData("Library.S.Read(\"hello\")", true)]
    [InlineData("Flow.Ok(\"hello\").Then(Library.Steps.Read)", false)]
    [InlineData("Flow.Ok(\"hello\").Then(value => Library.S.Read(value))", true)]
    public async Task Generate_Should_RunTheConstrainedLeaf_When_ItComesFromAReference(string expression, bool grouped)
    {
        // arrange
        const string read = """
            [Step] public sealed partial record Read<T>(T Value) where T : class
            {
                private string Execute() => Value.ToString()!;
            }
            """;
        var source =
            "using Foam;\nnamespace Library;\n" + (grouped ? $"public static partial class S\n{{\n{read}\n}}" : read);
        var producer = new CompilationTest(source, "Library").Run();
        producer.AssertValid();
        Assert.Empty(await producer.AnalyzeAsync());
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Library;
            namespace Example;

            [Step] public sealed partial record Pipeline
            {
                private IStep<string> Execute() => {{expression}};
            }

            public static class Probe
            {
                public static async System.Threading.Tasks.Task<object> Run()
                    => (await new StepExecutor().ExecuteAsync<string>(new Pipeline())).Value;
            }
            """,
            reference: producer.EmitReference());

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal("hello", await ExecuteAsync(run, producer));
    }

    private static async Task<object> ExecuteAsync(RunResult consumer, RunResult? producer = null)
    {
        var context = new AssemblyLoadContext(null, isCollectible: true);
        try
        {
            if (producer is not null)
            {
                Load(context, producer);
            }

            var run = Load(context, consumer).GetType("Example.Probe")!.GetMethod("Run")!;
            return await (Task<object>)run.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }
    }

    private static Assembly Load(AssemblyLoadContext context, RunResult run)
    {
        using var image = new MemoryStream();
        var emission = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emission.Success, string.Join(Environment.NewLine, emission.Diagnostics));
        image.Position = 0;
        return context.LoadFromStream(image);
    }
}
