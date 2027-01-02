using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed partial class IncrementalTests
{
    private const string Lookup =
        """
        using Foam;
        using static Foam.Flow;
        namespace Api;

        public record Missing;
        public record Gone;
        public static partial class S
        {
            [Step]
            public readonly partial record struct Load(int Id)
            {
                private Result<int> Execute() => Id > 0 ? Ok(Id) : Error(new Missing());
            }
        }
        """;

    private const string Messages =
        """
        using Foam;
        using static Foam.Flow;
        using static Api.SExtensions;
        namespace Api;

        public static partial class S
        {
            [Step]
            public readonly partial record struct Twice(int Id)
            {
                private IStep<int> Execute() => Load(Id).Map(n => n * 2);
            }
        }

        [Step] public partial record One(int Id) { private IStep<int> Execute() => S.Twice(Id); }
        [Step] public partial record Two { private IStep<int> Execute() => Ok(2); }
        """;

    [Theory]
    [InlineData("UnrelatedType", true)]
    [InlineData("LeafBody", false)]
    public async Task Generate_Should_ReuseContracts_When_EditDoesNotAffectSignature(
        string caseName,
        bool unrelated)
    {
        // arrange
        var test = new CompilationTest(Lookup);
        test.Add(Messages, "Messages.cs");
        test.Add("class Helper;", "Other.cs");
        var before = test.Run();
        before.AssertValid();

        // act
        test.Replace(unrelated ? "Other.cs" : "Steps.cs", unrelated ? "class Help;" : Lookup.Replace("> 0", "> 1"));
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(1, run.Count("Foam.Link", IncrementalStepRunReason.Cached));
        Assert.Equal(2, run.Count("Foam.Root.Sources", IncrementalStepRunReason.Cached));
        Assert.Equal(1, run.Count("Foam.Leaf", IncrementalStepRunReason.Cached));
        await run.GetSnapshot(caseName, previous: before).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Generate_Should_NotRereadPlanSemantics_When_AnUnrelatedFileChanges()
    {
        // arrange
        var test = new CompilationTest(Lookup);
        test.Add(Messages, "Messages.cs");
        test.Add("class Helper { public int GetValue() => 1; }", "Other.cs");
        test.Run().AssertValid();

        // act
        test.Replace("Other.cs", "class Helper { public int GetValue() => 2; }");
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(1, run.Count("Foam.Composition.PlanNodeSemantics", IncrementalStepRunReason.Cached));
        Assert.Equal(2, run.Count("Foam.Root.PlanNodeSemantics", IncrementalStepRunReason.Cached));
    }

    [Fact]
    public void Generate_Should_GroupFactoriesByDeclaration_When_TheGroupIsLarge()
    {
        // arrange
        var records = Enumerable
            .Range(0, 512)
            .Select(i =>
                $$"""
                [Step] public readonly partial record struct Load{{i}}(int Id)
                {
                    private Result<int> Execute() => Ok(Id);
                }
                """
            );
        var source =
            "using Foam; using static Foam.Flow; namespace Area;\npublic static partial class Catalog\n{\n"
            + string.Join("\n", records)
            + "\n}";
        var test = new CompilationTest(source);
        var first = test.Run();

        // act
        test.Replace("Steps.cs", source.Replace("Load0(int Id)", "Load0(int Id = 1)", StringComparison.Ordinal));
        var run = test.Run();

        // assert
        first.AssertValid();
        run.AssertValid();
        var factories = run.Output.GetTypeByMetadataName("Area.CatalogExtensions")!;
        Assert.Equal(
            512,
            factories.GetMembers().OfType<IMethodSymbol>().Count(m => m.MethodKind == MethodKind.Ordinary));
        Assert.InRange(factories.DeclaringSyntaxReferences.Length, 1, 256);
        Assert.Equal(1, run.Count("Foam.Leaf.Sources", IncrementalStepRunReason.Modified));
    }

    [Fact]
    public void Generate_Should_GroupLargeOutputsByInput_When_FilesShareABasename()
    {
        // arrange
        static string Group(int group)
        {
            var records = Enumerable
                .Range(0, 16)
                .Select(i =>
                    $$"""
                    [Step] public partial record Load{{i}}
                    {
                        private Result<int> Execute() => Error(new Missing());
                    }
                    [Step] public partial record Read{{i}} { private IStep<int> Execute() => new Twice(); }
                    """
                );
            return $$"""
                using Foam;
                using static Foam.Flow;
                namespace Area{{group}};
                public record Missing;
                public record Gone;
                [Step] public partial record Twice { private IStep<int> Execute() => new Load0().Map(n => n * 2); }
                [Step] public partial record Other { private IStep<int> Execute() => Ok(1); }
                {{string.Join("\n", records)}}
                """;
        }

        var test = new CompilationTest(Group(0));
        for (var i = 1; i < 8; i++)
        {
            test.Add(Group(i), $"Area{i}/Group.cs");
        }
        var before = test.Run();
        before.AssertValid();

        // act
        test.Replace("Area3/Group.cs", Group(3).Replace("new Missing()", "new Gone()"));
        var after = test.Run();

        // assert
        after.AssertValid();
        var files = after.Result.GeneratedSources;
        Assert.Equal(8, files.Count(file => !file.HintName.StartsWith("Foam.PlanNodes.", StringComparison.Ordinal)));
        Assert.Equal(8 * 18, files.Count(file => file.HintName.StartsWith("Foam.PlanNodes.", StringComparison.Ordinal)));
        Assert.Equal(1, after.Count("Foam.Steps.Files", IncrementalStepRunReason.Modified));
        Assert.Equal(Sources(test.RunFresh()), Sources(after));

        static IEnumerable<(string, string)> Sources(RunResult run)
            => run.Result.GeneratedSources.Select(g => (g.HintName, g.SourceText.ToString()));
    }

    [Fact]
    public void Generate_Should_RemoveOldSources_When_AStageCrossesTheBatchThresholdInBothDirections()
    {
        // arrange
        var records = Enumerable.Range(0, 129).Select(i => $$"""
            [Step] public readonly partial record struct Load{{i}}(int Id)
            {
                private Result<int> Execute() => Ok(Id);
            }
            """).ToArray();
        var header = "using Foam; using static Foam.Flow; namespace Area;\n";
        var small = header + string.Join("\n", records[..128]);
        var large = header + string.Join("\n", records);
        var test = new CompilationTest(small);
        var original = test.Run();

        // act
        test.Replace("Steps.cs", large);
        var batched = test.Run();
        test.Replace("Steps.cs", small);
        var restored = test.Run();
        var compilerIssues = new[] { original, batched, restored }
            .SelectMany(run => run.Output.GetDiagnostics(TestContext.Current.CancellationToken))
            .Where(d => d.Severity >= DiagnosticSeverity.Warning)
            .ToArray();

        // assert
        Assert.Empty(new[] { original, batched, restored }.SelectMany(run => run.GeneratorDiagnostics));
        Assert.Empty(compilerIssues);
        Assert.Equal(["Area.Load128", null], new[] { batched, restored }
            .Select(run => run.Output.GetTypeByMetadataName("Area.Load128")?.ToDisplayString()));
        Assert.Equal(Sources(new CompilationTest(large).Run()), Sources(batched));
        Assert.Equal(Sources(original), Sources(restored));

        static IEnumerable<(string, string)> Sources(RunResult run)
            => run.Result.GeneratedSources.Select(g => (g.HintName, g.SourceText.ToString()));
    }

    [Fact]
    public async Task Generate_Should_RebuildOnlyTheLeaf_When_ServiceInjectionChanges()
    {
        // arrange
        var test = new CompilationTest(Lookup);
        test.Add(Messages, "Messages.cs");
        var before = test.Run();
        before.AssertValid();
        test.Replace("Steps.cs", Lookup.Replace("Execute()", "Execute(System.Threading.CancellationToken token)",
            StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(1, run.Count("Foam.Link", IncrementalStepRunReason.Cached));
        Assert.Equal(1, run.Count("Foam.Leaf.Sources", IncrementalStepRunReason.Modified));
        Assert.Equal(2, run.Count("Foam.Root.Sources", IncrementalStepRunReason.Cached));
        await run.GetSnapshot(previous: before).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Generate_Should_ReuseOtherSteps_When_AnUnrelatedLeafBodyChanges(bool rejected, bool aliased)
    {
        // arrange
        var source = """
            using Foam;
            [Step] public partial record A(int Value) { private int Execute() => Value; }
            [Step] public partial record C { private IStep<int> Execute() => new A(1).Map(x => x + 1); }
            """;
        if (rejected)
        {
            source += """

                [Step] public partial record R
                {
                    private IStep<int> Execute() => Flow.Ok(new { Value = 1 }).Then(r => Flow.Provide(Flow.Ok(1), r));
                }
                """;
        }
        MetadataReference? reference = null;
        if (aliased)
        {
            reference = new CompilationTest("namespace Payload; public record Item(int Value);").Run()
                .EmitReference().WithAliases(["Extra"]);
            source = "extern alias Extra;\n" + source
                .Replace("private int Execute() => Value;", "private Extra::Payload.Item Execute() => new(Value);", StringComparison.Ordinal)
                .Replace("x => x + 1", "x => x.Value + 1", StringComparison.Ordinal);
        }
        var test = new CompilationTest(source, reference: reference);
        const string leaf = "using Foam; [Step] public partial record B { private int Execute() => 1; }";
        test.Add(leaf, "B.cs");
        var before = test.Run();
        test.Replace("B.cs", leaf.Replace("=> 1;", "=> 2;", StringComparison.Ordinal));

        // act
        var after = test.Run();

        // assert
        string[] diagnosticIds = rejected ? ["FOAM222"] : [];
        Assert.Equal(diagnosticIds, before.GeneratorDiagnostics.Select(diagnostic => diagnostic.Id));
        Assert.Equal(diagnosticIds, after.GeneratorDiagnostics.Select(diagnostic => diagnostic.Id));
        var roots = rejected ? 2 : 1;
        AssertCached(after, "Foam.Leaf.Sources", 2);
        AssertCached(after, "Foam.Bind.Root", roots);
        AssertCached(after, "Foam.Analyze.Root", roots);
        AssertCached(after, "Foam.Root.PlanNodeSemantics", roots);
        AssertCached(after, "Foam.Root.PlanNodeDraft", roots);
        AssertCached(after, "Foam.PlanNodeVerdict", roots);
        AssertCached(after, "Foam.Steps.Files", roots + 2);

        static void AssertCached(RunResult run, string stage, int count)
        {
            var outputs = run.Result.TrackedSteps[stage].SelectMany(step => step.Outputs).ToArray();
            Assert.Equal(count, outputs.Length);
            Assert.All(outputs, output => Assert.Equal(IncrementalStepRunReason.Cached, output.Reason));
        }
    }

    [Fact]
    public void Generate_Should_KeepEveryOutputCached_When_AnUnusedAliasedReferenceIsAdded()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            [Step] public partial record A(int Value) { private int Execute() => Value; }
            [Step] public partial record Read { private IStep<int> Execute() => new A(1).Map(x => x + 1); }
            """);
        test.Run().AssertValid();
        var reference = new CompilationTest("namespace Library; public record Item;", name: "Library")
            .Run().EmitReference().WithAliases(["Extra"]);

        // act
        test.AddReference(reference);
        var run = test.Run();

        // assert
        run.AssertValid();
        var outputs = run.Result.TrackedOutputSteps["SourceOutput"].SelectMany(static step => step.Outputs).ToArray();
        Assert.NotEmpty(outputs);
        Assert.All(outputs, static output => Assert.Equal(IncrementalStepRunReason.Cached, output.Reason));
    }

    [Fact]
    public void Generate_Should_ReprintOnlyAliasUsers_When_AnAddedReferenceSharesTheirAlias()
    {
        // arrange
        var library = new CompilationTest("namespace Library; public record Payload(int Value);", name: "Library")
            .Run().EmitReference().WithAliases(["P", "Q"]);
        var other = new CompilationTest("namespace Other; public record Payload(int Value);", name: "Other")
            .Run().EmitReference().WithAliases(["P"]);
        var test = new CompilationTest("""
            extern alias Q;
            using Foam;
            [Step] public partial record Leaf { private Q::Library.Payload Execute() => new(1); }
            """, reference: library);
        test.Add("""
            using Foam;
            [Step] public partial record Read { private IStep<int> Execute() => new Leaf().Map(p => p.Value); }
            [Step] public partial record Unrelated { private IStep<int> Execute() => Flow.Ok(1); }
            """, "Readers.cs");
        var before = test.Run();

        // act
        test.AddReference(other);
        var after = test.Run();

        // assert
        before.AssertValid();
        after.AssertValid();
        var previousSources = before.Result.GeneratedSources.ToDictionary(static source => source.HintName,
            static source => source.SourceText);
        var changed = after.Result.GeneratedSources
            .Where(source => !source.SourceText.ContentEquals(previousSources[source.HintName]))
            .Select(static source => source.HintName)
            .Order(StringComparer.Ordinal);
        Assert.Equal(["Foam.Leaf.Leaf.g.cs", "Foam.PlanNodes.Read.0.g.cs"], changed);
        var outputs = after.Result.TrackedOutputSteps["SourceOutput"].SelectMany(static step => step.Outputs).ToArray();
        Assert.Equal(3, outputs.Count(static output => output.Reason == IncrementalStepRunReason.Modified));
        Assert.Equal(3, outputs.Count(static output => output.Reason == IncrementalStepRunReason.Cached));
    }

    [Fact]
    public void Generate_Should_RecheckOnlyTheCaller_When_TheLeafHasOneConsumerAmongMany()
    {
        // arrange
        var queries = Enumerable.Range(0, 256).Select(i => $$"""
            [Step] public partial record Read{{i}}(int Id)
            {
                private IStep<int> Execute() => {{(i == 123 ? "Load(Id)" : "Ok(Id)")}};
            }
            """);
        var test = new CompilationTest(Lookup);
        test.Add(
            "using Foam; using static Foam.Flow; using static Api.SExtensions; namespace Api;\n"
                + string.Join("\n", queries),
            "Queries.cs");
        test.Run().AssertValid();
        (string Stage, IncrementalStepRunReason Reason, int Count)[] expected =
        [
            ("Foam.Analyze.Root", IncrementalStepRunReason.Cached, 255),
            ("Foam.Analyze.Root", IncrementalStepRunReason.Modified, 1),
            ("Foam.Bind.Root", IncrementalStepRunReason.Cached, 255),
            ("Foam.Bind.Root", IncrementalStepRunReason.Modified, 1),
            ("Foam.Link", IncrementalStepRunReason.Cached, 1),
            ("Foam.Root.Sources", IncrementalStepRunReason.Cached, 255),
            ("Foam.Root.Sources", IncrementalStepRunReason.Modified, 1)
        ];

        // act
        test.Replace("Steps.cs", Lookup.Replace("new Missing()", "new Gone()", StringComparison.Ordinal));
        var result = test.Run();
        var actual = result.Result.TrackedSteps
            .Where(stage => stage.Key is "Foam.Analyze.Root" or "Foam.Bind.Root" or "Foam.Link" or "Foam.Root.Sources")
            .OrderBy(stage => stage.Key, StringComparer.Ordinal)
            .SelectMany(stage => stage.Value.SelectMany(step => step.Outputs)
                .GroupBy(output => output.Reason)
                .OrderBy(group => group.Key.ToString(), StringComparer.Ordinal)
                .Select(group => (Stage: stage.Key, Reason: group.Key, Count: group.Count())));

        // assert
        result.AssertValid();
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Generate_Should_MoveAPlanBetweenStages_When_ItsFirstCallerIsAddedAndRemoved()
    {
        // arrange
        var test = new CompilationTest(Lookup);
        var split = Messages.IndexOf("[Step] public partial record One", StringComparison.Ordinal);
        test.Add(Messages[..split], "Messages.cs");
        var original = test.Run();
        original.AssertValid();

        // act
        test.Replace("Messages.cs", Messages);
        var referenced = test.Run();
        test.Replace("Messages.cs", Messages[..split]);
        var terminal = test.Run();

        // assert
        referenced.AssertValid();
        terminal.AssertValid();
        Assert.Equal(1, referenced.Count("Foam.Composition.Sources", IncrementalStepRunReason.New));
        Assert.Equal(1, terminal.Count("Foam.Root.Sources", IncrementalStepRunReason.Modified));
        Assert.Equal(original.GetSource("Foam.Root.Api.S.Twice"), terminal.GetSource("Foam.Root.Api.S.Twice"));
    }

    [Fact]
    public async Task Generate_Should_UpdateTransitiveConsumers_When_LeafChangesItsError()
    {
        // arrange
        var test = new CompilationTest(Lookup);
        test.Add(Messages, "Messages.cs");
        var previous = test.Run();
        previous.AssertValid();
        var changed = Lookup.Replace("new Missing()", "new Gone()");

        // act
        test.Replace("Steps.cs", changed);
        var result = test.Run();
        var fresh = new CompilationTest(changed);
        fresh.Add(Messages, "Messages.cs");

        // assert
        result.AssertValid();
        Assert.Equal(1, result.Count("Foam.Analyze.Root", IncrementalStepRunReason.Modified));
        Assert.Equal(1, result.Count("Foam.Analyze.Root", IncrementalStepRunReason.Cached));
        Assert.Equal(1, result.Count("Foam.Root.Sources", IncrementalStepRunReason.Modified));
        Assert.Equal(1, result.Count("Foam.Root.Sources", IncrementalStepRunReason.Cached));
        Assert.Equal(fresh.Run().Result.GeneratedSources.Select(s => s.SourceText.ToString()),
            result.Result.GeneratedSources.Select(s => s.SourceText.ToString()));
        await result.GetSnapshot(previous: previous, contractType: "Api.One")
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Operators", true)]
    [InlineData("QuerySyntax", false)]
    public async Task Generate_Should_UpdateExhaustiveness_When_AnErrorIsAdded(
        string caseName,
        bool useOperators)
    {
        // arrange
        var test = new CompilationTest(Lookup);
        var plan = useOperators ? "Load(Id).Then(id => Ok(id + 1))" : "from id in Load(Id) select id + 1";
        test.Add($$"""
            using Foam;
            using static Foam.Flow;
            using static Api.SExtensions;
            namespace Api;
            [Step] public partial record Read(int Id)
            {
                private IStep<int> Execute() => {{plan}};
            }
            public static class Client
            {
                public static int Convert(Read.Error error) => error switch
                {
                    Missing => 404,
                    null => throw new System.InvalidOperationException()
                };
            }
            """, "Client.cs");
        var before = test.Run();
        before.AssertValid();
        test.Replace(
            "Steps.cs",
            Lookup.Replace("Ok(Id)", "Id == 2 ? Error(new Gone()) : Ok(Id)", StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var issue = Assert.Single(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity >= DiagnosticSeverity.Warning));
        Assert.Equal("Client.cs", issue.Location.GetLineSpan().Path);
        Assert.Equal(
            "The switch expression does not handle all possible values of its input type (it is not exhaustive). "
            + "For example, the pattern 'Api.Gone' is not covered.",
            issue.GetMessage(CultureInfo.InvariantCulture));
        await run.GetSnapshot(caseName, previous: before, diagnostics: [issue])
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("MetadataOnly", true)]
    [InlineData("Assembly", false)]
    public async Task Generate_Should_ImportLeafErrors_When_OnlyAssemblyIsAvailable(
        string caseName,
        bool metadataOnly)
    {
        // arrange
        var producer = new CompilationTest(Lookup, "Library").Run();
        var reference = producer.EmitReference(metadataOnly);
        var source = Messages.Replace("namespace Api;", "namespace App;");

        // act
        var result = new CompilationTest(source, reference: reference).Run();

        // assert
        result.AssertValid();
        var imported = result.Input.GetTypeByMetadataName("Api.S+Load")!;
        Assert.Equal(("Library", 0), (imported.ContainingAssembly.Name, imported.DeclaringSyntaxReferences.Length));
        var error = result.Output.GetTypeByMetadataName("App.One+Error")!;
        Assert.Equal(
            ["Api.Missing"],
            error.GetUnionCaseFactories().SelectMany(c => c.Parameters).Select(p => p.Type.ToDisplayString()));
        await result
            .GetSnapshot(caseName, reference: producer, contractType: "Api.S+Load")
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }
}
