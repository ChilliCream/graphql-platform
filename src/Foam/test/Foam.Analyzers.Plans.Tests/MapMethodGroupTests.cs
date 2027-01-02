using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.Tests;

public sealed class MapMethodGroupTests
{
    [Theory]
    [InlineData("new GetItem(Id).Map($selector)", "Dto", "new(item.Id)", "value.Id", "3:1", "0")]
    [InlineData("new GetItem(Id).Map<Item, Dto>($selector)", "Dto", "new(item.Id)", "value.Id", "3:1", "0")]
    [InlineData("new GetItem(Id).Map($selector)", "List<Dto>", "[new(item.Id)]", "value[0].Id", "3:1", "0")]
    [InlineData("Read(Id)", "Dto", "new(item.Id)", "value.Id", "3:1", "0")]
    [InlineData(
        "ForEach(new[] { 2, Id }, id => new GetItem(id).Map($selector)).Map(dtos => dtos.Sum(x => x.Id))",
        "Dto",
        "new(item.Id)",
        "value",
        "5:2",
        "1")]
    public async Task Run_Should_MatchTheLambda_When_MapReturnsALocalType(
        string body,
        string type,
        string projection,
        string render,
        string success,
        string failedEvaluations)
    {
        // arrange
        var loop = body.StartsWith("ForEach", StringComparison.Ordinal);
        var member = body == "Read(Id)" ? "private IStep<Dto> Read(int id) => new GetItem(id).Map($selector);" : "";
        var source = Program(body, loop ? "int" : type, type, projection, render, member);

        // act
        var group = await ObserveAsync(source, "Project");
        var lambda = await ObserveAsync(source, "item => Project(item)");

        // assert
        var failure = $"Missing {{ Id = -1 }}:{failedEvaluations}";
        Assert.Equal([success, success, failure, failure], group);
        Assert.Equal(group, lambda);
    }

    [Theory]
    [InlineData("string?", "null", "value?.Length ?? 0", "0")]
    [InlineData("string?", "item.Id.ToString()", "value?.Length ?? 0", "1")]
    [InlineData("int?", "null", "value ?? 0", "0")]
    [InlineData("int?", "item.Id", "value ?? 0", "3")]
    public async Task Run_Should_MatchTheLambda_When_ASelectorReturnsANullableValue(
        string type,
        string projection,
        string secondMap,
        string expected)
    {
        // arrange
        var source = Program(
            $"new GetItem(Id).Map($selector).Map(value => {secondMap})",
            "int",
            type,
            projection,
            "value");

        // act
        var group = await ObserveAsync(source, "Project");
        var lambda = await ObserveAsync(source, "item => Project(item)");

        // assert
        var success = $"{expected}:1";
        const string failure = "Missing { Id = -1 }:0";
        Assert.Equal([success, success, failure, failure], group);
        Assert.Equal(group, lambda);
    }

    [Theory]
    [InlineData("new Lookup(Id).Map($selector)", "Dto", "new(item.Id)", "FOAM411")]
    [InlineData(
        "new GetItem(Id).Do(item => new Check(item)).Map($selector).Then(copy => new Write(copy))",
        "Item",
        "new(item.Id)",
        "FOAM401")]
    public async Task Link_Should_MatchTheLambda_When_MapLosesARequiredCheck(
        string body,
        string type,
        string projection,
        string expected)
    {
        // arrange
        var source =
            Header
            + $$"""
                [Step] public sealed partial record Job(int Id)
                {
                    private IStep<{{(expected == "FOAM411" ? "Dto" : "int")}}> Execute() => {{body}};
                    private static {{type}} Project(Item item) => {{projection}};
                }
                """;

        // act
        var group = await DiagnoseAsync(source, "Project");
        var lambda = await DiagnoseAsync(source, "item => Project(item)");

        // assert
        Assert.Equal([expected], group);
        Assert.Equal(group, lambda);
    }

    [Theory]
    [InlineData("Ok(Id)", "BaseStep", false)]
    [InlineData("Ok(Id)", "BaseStep", true)]
    [InlineData("new GetItem(Id).Map(item => item.Id)", "BaseStep", false)]
    [InlineData("new Lookup(Id).Map(item => item.Id)", "BaseStep", false)]
    [InlineData("Ok(Id)", "DerivedStep", false)]
    public async Task Analyze_Should_MatchTheLambda_When_AProjectedMethodReturnsAStep(
        string input,
        string returned,
        bool guarded)
    {
        // arrange
        var requires = guarded ? "[Requires<Checked>] " : "";
        var typeArguments = returned == "DerivedStep" ? "" : "<int, object>";
        var source =
            Header
            + $$"""
                [Step] public partial record BaseStep({{requires}}int Id)
                {
                    private int Execute() => Id;
                }
                public sealed record DerivedStep(int Id) : BaseStep(Id);
                [Step] public sealed partial record Job(int Id)
                {
                    private IStep<int> Execute() => {{input}}.Map{{typeArguments}}($selector).Map(_ => 1);
                    private static {{returned}} Project(int id) => new(id);
                }
                """;

        // act
        var group = await DiagnoseAsync(source, "Project");
        var lambda = await DiagnoseAsync(source, "item => Project(item)");

        // assert
        string[] expected = input.Contains("Lookup", StringComparison.Ordinal) ? ["FOAM411", "FOAM205"] : ["FOAM205"];
        Assert.Equal(expected, group);
        Assert.Equal(group, lambda);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Analyze_Should_MatchTheLambda_When_AGeneratedOverloadReturnsAStep(bool explicitType)
    {
        // arrange
        var map = explicitType ? ".Map<Item, object>($selector)" : ".Map($selector).Map(_ => (object)1)";
        var source =
            Header
            + $$"""
                public static partial class Tools
                {
                    public static object Project(object value) => value;
                }
                [Step] public sealed partial record Job(int Id)
                {
                    private IStep<object> Execute() => new GetItem(Id){{map}};
                }
                """;

        // act
        var group = await DiagnoseAsync(source, "Tools.Project", addOverload: true);
        var lambda = await DiagnoseAsync(source, "item => Tools.Project(item)", addOverload: true);

        // assert
        Assert.Equal(["FOAM205"], group);
        Assert.Equal(group, lambda);
    }

    private const string Header = """
        using System;
        using System.Linq;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        namespace Shop;

        public sealed record Item(int Id);
        public sealed record Dto(int Id);
        public sealed record Missing(int Id);
        public sealed class Checked;
        [Step] public sealed partial record GetItem(int Id)
        {
            private Result<Item> Execute() => Id < 0 ? Error(new Missing(Id)) : Ok(new Item(Id));
        }
        [Step] public sealed partial record Lookup(int Id)
        {
            [return: Requires<Checked>]
            private Item Execute() => new(Id);
        }
        [Step] public sealed partial record Check([Proves<Checked>] Item Item)
        {
            private Result<Unit> Execute() => Ok();
        }
        [Step] public sealed partial record Write([Requires<Checked>] Item Item)
        {
            private int Execute() => Item.Id;
        }

        """;

    private static string Program(
        string body,
        string resultType,
        string projectionType,
        string expression,
        string render,
        string member = "")
        => Header
        + $$"""
            [Step] public sealed partial record Job(int Id)
            {
                private static int s_evaluations;
                private IStep<{{resultType}}> Execute() => {{body}};
                {{member}}
                private static {{projectionType}} Project(Item item)
                {
                    s_evaluations++;
                    return {{expression}};
                }

                public static async Task<string[]> Probe()
                {
                    if (!Plan.Root.HasCompiledMethod)
                    {
                        throw new InvalidOperationException("Expected a compiled plan.");
                    }
                    var walked = Plan.RewriteWithoutCompiledMethods();
                    return [await Run(Plan, 3), await Run(walked, 3), await Run(Plan, -1), await Run(walked, -1)];
                }

                private static async Task<string> Run(Plan<Job, {{resultType}}> plan, int id)
                {
                    s_evaluations = 0;
                    var result = await StepRuntime.Default.RunAsync(plan, new Job(id), default);
                    var value = result.IsOk ? result.Value : default!;
                    var output = result.IsOk ? (object?)({{render}}) : result.Error.Value;
                    return $"{output}:{s_evaluations}";
                }
            }
            """;

    private static async Task<string[]> DiagnoseAsync(string source, string selector, bool addOverload = false)
    {
        var run = Compile(source, selector);
        if (addOverload)
        {
            var token = TestContext.Current.CancellationToken;
            var options = (CSharpParseOptions)run.Input.SyntaxTrees.Single().Options;
            var driver = CSharpGeneratorDriver
                .Create([new OverloadGenerator().AsSourceGenerator()], parseOptions: options)
                .RunGeneratorsAndUpdateCompilation(run.Output, out var output, out _, token);
            Assert.Null(driver.GetRunResult().Results.Single().Exception);
            run = run with { Output = (CSharpCompilation)output };
        }
        return (await run.AnalyzeAsync()).Select(issue => issue.Id).ToArray();
    }

    private sealed class OverloadGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
            => context.RegisterPostInitializationOutput(static output =>
                output.AddSource(
                    "Tools.g.cs",
                    """
                    namespace Shop;
                    public static partial class Tools
                    {
                        public static global::Foam.IStep<int> Project(Item item) => global::Foam.Flow.Ok(item.Id);
                    }
                    """)
            );
    }

    private static async Task<string[]> ObserveAsync(string source, string selector)
    {
        var token = TestContext.Current.CancellationToken;
        var run = Compile(source, selector);
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream, cancellationToken: token);
        Assert.True(emit.Success, string.Join('\n', emit.Diagnostics));
        stream.Position = 0;
        var loader = new AssemblyLoadContext(nameof(MapMethodGroupTests), isCollectible: true);
        try
        {
            var job = loader.LoadFromStream(stream).GetType("Shop.Job")!;
            return await (Task<string[]>)job.GetMethod("Probe")!.Invoke(null, null)!;
        }
        finally
        {
            loader.Unload();
        }
    }

    private static RunResult Compile(string source, string selector)
        => new CompilationTest(
            source.Replace("$selector", selector, StringComparison.Ordinal),
            withImplementationOutput: true).Run(allowAuthoredErrors: true);
}
