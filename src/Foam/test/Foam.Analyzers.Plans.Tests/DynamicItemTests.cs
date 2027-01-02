using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// A loop over dynamic items is rejected with advice that works: a static item type in the lambda does not compile, and
/// a conversion before the loop does. Items that only contain a dynamic value are accepted, unless the loop passes the
/// value to a step without a conversion.
/// </summary>
public sealed class DynamicItemTests
{
    private const string Steps = """
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Foam;

        namespace Stock;

        public sealed record Order(
            List<dynamic> Lines,
            List<(int Key, dynamic Value)> Pairs,
            Dictionary<string, dynamic> Map)
        {
            public dynamic[] Row => [.. Lines];
        }

        public static partial class S
        {
            [Step] public partial record GetOrder(int Id)
            {
                private Order Execute() => new([Id, 2], [(Id, 7)], new() { ["a"] = Id });
            }
            [Step] public partial record Num(int Id) { private int Execute() => Id; }
            [Step] public partial record Later(int Id)
            {
                private async ValueTask<int> Execute() { await Task.Yield(); return Id; }
            }
            [Step] public partial record Show(object Value)
            {
                private string Execute() => Value + ":" + Value.GetType().Name;
            }
            [Step] public partial record ShowLater(object Value)
            {
                private async ValueTask<string> Execute() { await Task.Yield(); return "l" + Value; }
            }
            [Step] public partial record Label(string Name, object Value) { private string Execute() => Name + Value; }
        }
        """;

    private const string Composition = """
        using System.Collections.Generic;
        using System.Linq;
        using Foam;
        using static Foam.Flow;
        using static Stock.SExtensions;

        namespace App;

        [Step] public partial record Caller(int Id)
        {
            private List<dynamic> Items => [Id, 2];
            private dynamic[] Row => [Id, 2];
            private IEnumerable<dynamic> Many => [Id, 2];
            private List<string> Names => ["a", "b"];
            private List<(int Key, dynamic Value)> Pairs => [(Id, 7)];
            private Dictionary<string, dynamic> Map => new() { ["a"] = Id };
            private static int Size(object value) => 1000;
            private static int Size(int value) => 2000 + value;
            private IStep<string> Execute() => {LOOP}.Map(all => string.Join(",", all));
        }
        """;

    public static MatrixTheoryData<(string Loop, string Source), bool> RejectedLoops
        => new(
            [
                ("ForEach(Items, i => Num((int)i))", "Items"),
                ("ForEach(Items, (dynamic i) => Num((int)i))", "Items"),
                ("ForEach<dynamic, int>(Items, i => Num((int)i))", "Items"),
                ("ParallelForEach(Items, i => Later((int)i))", "Items"),
                ("ParallelForEach(Items, (dynamic i) => Later((int)i))", "Items"),
                ("ForEach(Row, i => Num((int)i))", "Row"),
                ("ParallelForEach(Row, i => Later((int)i))", "Row"),
                ("ForEach(Many, i => Num((int)i))", "Many"),
                ("ForEach(new List<dynamic> { Id }, i => Num((int)i))", "new List<dynamic> { Id }"),
                ("Num(1).Then(_ => ForEach(Items, i => Num((int)i)))", "Items"),
                // The items have a static type, and the lambda takes them as dynamic.
                ("ForEach(Names, (dynamic i) => Show((object)i))", "Names")
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(RejectedLoops))]
    public void Generate_Should_AskForAConversion_When_ALoopHasDynamicItems(
        (string Loop, string Source) row,
        bool isReferenced)
    {
        // act
        var (run, _) = StepPlacement.Run(Steps, Compose(row.Loop), isReferenced);

        // assert
        var token = TestContext.Current.CancellationToken;
        var error = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", error.Id);
        Assert.Equal(row.Source, error.Location.SourceTree!.GetText(token).ToString(error.Location.SourceSpan));
        var loop = row.Loop.StartsWith("Parallel", StringComparison.Ordinal) ? "ParallelForEach" : "ForEach";
        Assert.Equal(
            $"'App.Caller' cannot compose '{row.Source}'. '{loop}' does not support 'dynamic' items. Convert the items "
                + "to a static type before the loop, for example with 'items.Select(item => (Line)item)', and do not "
                + "declare the item as 'dynamic'. See https://chillicream.com/docs/foam/diagnostics/foam201 or "
                + "docs/diagnostics/foam201.md in the Foam package.",
            error.GetMessage());
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(token),
            static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    public static MatrixTheoryData<string, bool> AcceptedLoops
        => new(
            [
                // The advice of the message.
                "ForEach(Items.Select(item => (int)item), i => Num(i))",
                "ForEach(Items.Select(item => (int)item), (int i) => Num(i))",
                "ParallelForEach(Items.Select(item => (int)item), i => Later(i))",
                "ForEach(Row.Select(item => (int)item), i => Num(i))",
                "ForEach(Many.Select(item => (int)item), i => Num(i))",
                "ForEach(new List<dynamic> { Id }.Select(item => (int)item), i => Num(i))",
                "ForEach(new List<int> { Id, 2 }, i => Num(i))",
                "ForEach(Names, i => Show(i))",
                // The item contains a dynamic value.
                "ForEach(Pairs, i => Num(i.Key + (int)Size(i.Value)))",
                "ForEach(Map, i => Num((int)Size(i.Value)))",
                "ParallelForEach(Map, i => Later((int)i.Value))",
                "GetOrder(Id).Then(order => ForEach(order.Pairs, i => Num(i.Key + (int)i.Value)))",
                "GetOrder(Id).Then(order => ForEach(order.Map, i => Num((int)i.Value)))",
                // The plan has the item type from the value of the step.
                "GetOrder(Id).Then(order => ForEach(order.Lines, i => Num((int)Size(i))))",
                // A step can take a dynamic value as an object, or through its constructor.
                "GetOrder(Id).Then(order => ForEach(order.Lines, i => Show((object)i)))",
                "GetOrder(Id).Then(order => ForEach(order.Lines, i => new Stock.S.Show(i)))",
                "GetOrder(Id).Then(order => ForEach(order.Pairs, i => Show((object)i.Value)))"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(AcceptedLoops))]
    public Task Run_Should_GiveTheValueOfCSharp_When_TheItemsHaveAStaticType(string loop, bool isReferenced)
        => StepPlacement.AssertSameAsync<string>(Steps, Compose(loop), isReferenced, "App.Caller", 5);

    // C# binds the call of a step with a dynamic argument at run time, and the loop then fails on the result.
    public static MatrixTheoryData<(string Loop, string Body), bool> DynamicBodies
        => new(
            [
                ("ForEach(order.Lines, i => Show(i))", "Show(i)"),
                ("ForEach(order.Row, i => Show(i))", "Show(i)"),
                ("ParallelForEach(order.Row, i => ShowLater(i))", "ShowLater(i)"),
                ("ForEach(order.Lines, i => Label(\"a\", i))", "Label(\"a\", i)"),
                ("ForEach(order.Lines, i => Show(Size(i)))", "Show(Size(i))"),
                ("ForEach(order.Pairs, i => Show(i.Value))", "Show(i.Value)"),
                ("ForEach(order.Map, i => Label(i.Key, i.Value))", "Label(i.Key, i.Value)"),
                ("ForEach(Pairs, i => Show(i.Value))", "Show(i.Value)"),
                (
                    "ForEach(order.Pairs, i => i.Key > 1 ? Show(i.Value) : Show(\"b\"))",
                    "i.Key > 1 ? Show(i.Value) : Show(\"b\")")
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(DynamicBodies))]
    public void Generate_Should_RejectTheStep_When_ALoopPassesItADynamicValue(
        (string Loop, string Body) row,
        bool isReferenced)
    {
        // act
        var (run, _) = StepPlacement.Run(
            Steps,
            Compose($"GetOrder(Id).Then(order => {row.Loop})"),
            isReferenced);

        // assert
        var token = TestContext.Current.CancellationToken;
        var error = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM213", error.Id);
        Assert.Equal(row.Body, ReadSite(error.Location, run));
        Assert.Equal(
            $"'App.Caller' builds steps dynamically in '{row.Body}'. '{row.Body}' determines the work at runtime. Run "
                + "the data-dependent work inside a leaf returning 'Result<global::System.String>'. Compose that leaf "
                + "at this site. Do not move dynamic plan construction into an 'IStep<T>' helper. See "
                + "https://chillicream.com/docs/foam/diagnostics/foam213 or docs/diagnostics/foam213.md in the Foam "
                + "package.",
            error.GetMessage());
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(token),
            static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
    }

    // With its type arguments written, the loop converts the result of the call to the step. Foam accepts it only for a
    // step of the project, because it already sees a dynamic expression in the call of a referenced one.
    [Fact]
    public Task Run_Should_GiveTheValueOfCSharp_When_TheLoopNamesItsTypes()
        => StepPlacement.AssertSameAsync<string>(
            Steps,
            Compose(
                "GetOrder(Id).Then(order => "
                    + "ForEach<(int Key, dynamic Value), string>(order.Pairs, i => Show(i.Value)))"),
            isReferenced: false,
            "App.Caller",
            5);

    // The plan reports a site by its path, without the syntax tree.
    private static string ReadSite(Location location, RunResult run)
    {
        var tree =
            location.SourceTree
            ?? run.Input.SyntaxTrees.Single(tree => tree.FilePath == location.GetLineSpan().Path);
        return tree.GetText(TestContext.Current.CancellationToken).ToString(location.SourceSpan);
    }

    private static string Compose(string loop) => Composition.Replace("{LOOP}", loop);
}
