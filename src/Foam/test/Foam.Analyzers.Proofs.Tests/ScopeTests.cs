using Microsoft.CodeAnalysis;
using static Foam.Analyzers.Tests.ConditionValueTests;

namespace Foam.Analyzers.Tests;

public class ScopeTests
{
    private const string Setup =
        """
        using Foam;
        using static Foam.Flow;
        using static Sales.SExtensions;
        namespace Sales;

        public record Item(int Id);
        public record Missing;
        public record Locked;
        public record Writable;
        public record Connection;

        public static partial class S
        {
            [Step] public partial record Load
            {
                private Result<Item> Execute() => Ok(new Item(1));
            }

            [Step] public sealed partial record Check([Ensures<Writable>] Item Item)
            {
                private static bool IsWritable([Proves<Writable>] Item item) => item.Id > 0;

                private IStep<Unit> Execute() => IsWritable(Item) ? Ok() : Error(new Locked());
            }

            [Step] public partial record Save([Requires<Writable>] Item Item)
            {
                private Result<Unit> Execute() => Ok();
            }

            [Step] public partial record Read
            {
                private Result<int> Execute([Scoped] Connection connection) => Ok(1);
            }

            [Step, Requires<Transaction>] public partial record Inside
            {
                private Result<int> Execute() => Ok(2);
            }

            [Step]
            public partial record Transaction(IStep<int> Next)
            {
                private IStep<int> Execute() => Provide(Next, new Connection());
            }
        }

        """;

    [Theory]
    [InlineData("Cleanup", "Check(Item).Finally(Save(Item))")]
    [InlineData("LambdaShadowing", "Load().Do(Item => Check(Item)).Then(other => Save(Item))")]
    [InlineData("ThisProperty", "Load().Then(Item => Check(Item).Then(_ => Save(this.Item)))")]
    [InlineData("QueryShadowing", "(from Item in Load() where Check(Item) select Item).Then(_ => Save(Item))")]
    [InlineData("UsingRelease", "Using(Load(), Item => Check(Item), release => Save(Item))")]
    [InlineData("SwitchCapture", "Check(Item).Then(_ => Load().Then(other => other switch { var Item => Save(Item) }))")]
    [InlineData("ConditionalCapture", "Check(Item).Then(_ => Load().Then(IStep<Unit> (other) => other is { } Item ? Save(Item) : Ok()))")]
    public async Task Link_Should_KeepProofLocal_When_ValuesOrPathsDiffer(string caseName, string body)
    {
        // arrange
        var test = Operation(body, "Unit");

        // act
        var result = test.Run();

        // assert
        Assert.Equal("FOAM401", Assert.Single(result.GeneratorDiagnostics).Id);
        Assert.Empty(result.Output.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == DiagnosticSeverity.Error));
        await result.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Using(Load(), row => Check(Item), row => Save(Item))", "FOAM401")]
    [InlineData("Check(Item).Then(_ => Using(Load(), row => Ok(), row => Save(Item)))", null)]
    public async Task Link_Should_KeepProofInRelease_When_ItWasEstablishedBeforeUsing(string body, string? expected)
    {
        // arrange
        var test = Operation(body, "Unit");

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.Equal(expected is null ? [] : [expected], issues.Select(issue => issue.Id));
    }

    [Theory]
    [InlineData("MissingMarker", "Inside()", "FOAM501")]
    [InlineData("MissingResource", "Read()", "FOAM502")]
    [InlineData("WrongResourceType", "Provide<int, object>(Read(), new Connection())", "FOAM502")]
    [InlineData("MarkerEscapes", "Transaction(Read()).Then(x => Inside())", "FOAM501")]
    [InlineData("ResourceEscapes", "Transaction(Inside()).Then(x => Read())", "FOAM502")]
    [InlineData("ResourceWithoutMarker", "Provide(Inside(), new Connection())", "FOAM501")]
    [InlineData("CleanupOutsideScope", "Transaction(Read()).Finally(Read().Map(_ => new Unit()))", "FOAM502")]
    public async Task Link_Should_RequireLexicalScope_When_ResourceOrMarkerIsMissing(
        string caseName,
        string body,
        string diagnostic)
    {
        // arrange
        var test = new CompilationTest(Setup + $$"""
            [Step] public partial record Run : Mocha.Mediator.IQuery<int>
            {
                private IStep<int> Execute() => {{body}};
            }
            """, withMocha: true);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(diagnostic, Assert.Single(run.GeneratorDiagnostics).Id);
        await run.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Transaction", "Transaction(Inside().Then(x => Read()))", "int")]
    [InlineData("NestedTransaction", "Transaction(Transaction(Read()))", "int")]
    [InlineData("Provide", "Provide(Read(), new Connection())", "int")]
    [InlineData("NamedProvide", "Provide(resource: new Connection(), child: Read())", "int")]
    [InlineData("CastResource", "Provide(Read(), (Connection)new Connection())", "int")]
    [InlineData("NamedUsing", "Using(Load(), release: row => Ok(), body: row => Ok(row.Id))", "int")]
    [InlineData("UsingLeaves", "Using(Load(), row => Load(), row => Ok())", "Item")]
    [InlineData("Cleanup", "Check(Item).Then(_ => Ok().Finally(Save(Item)))", "Unit")]
    [InlineData("NestedChecks", "Check(Item).Then(_ => Load().Do(Item => Check(Item)).Then(x => Save(Item)))", "Unit")]
    [InlineData("SwitchAlias", "Check(Item).Then(_ => Item switch { var same => Save(same) })", "Unit")]
    public async Task Link_Should_AcceptProof_When_AllPathsAgree(string caseName, string body, string type)
    {
        // arrange
        var test = Operation(body, type);

        // act
        var result = test.Run();

        // assert
        result.AssertValid();
        Assert.Empty(await result.AnalyzeAsync());
        await result.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Synchronous", "System.IDisposable")]
    [InlineData("Asynchronous", "System.IAsyncDisposable")]
    public async Task Generate_Should_InferTheBodyAndAcquisitionErrors_When_UsingOwnsTheResource(
        string caseName,
        string contract)
    {
        // arrange
        var test = new CompilationTest($$"""
            using Foam;
            using static Foam.Flow;
            using static SExtensions;

            public record Busy;
            public record Missing;
            public interface ILease : {{contract}};

            public static partial class S
            {
                [Step]
                public partial record Open
                {
                    private Result<ILease> Execute(ILease lease, bool busy) => busy ? Error(new Busy()) : Ok(lease);
                }

                [Step]
                public partial record Read
                {
                    private Result<int> Execute([Scoped] ILease lease) => Error(new Missing());
                }
            }

            [Step]
            public partial record Lookup
            {
                private IStep<int> Execute() => Using(body: lease => Provide(Read(), lease), acquire: Open());
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        var error = run.Output.GetTypeByMetadataName("Lookup+Error")!;
        Assert.Equal(["Busy", "Missing"],
            error.GetUnionCaseFactories().SelectMany(c => c.Parameters).Select(p => p.Type.Name).Order());
        await run.GetSnapshot(caseName).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Analyze_Should_RequireRelease_When_UsingANonDisposableResource()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;
            using static Foam.Flow;

            public static partial class S
            {
                [Step]
                public partial record Open
                {
                    private Result<int> Execute() => Ok(1);
                }
            }

            [Step]
            public partial record Read
            {
                private IStep<int> Execute() => Using(body: id => Ok(id), acquire: S.Open());
            }
            """);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM504", issue.Id);
        Assert.Equal("S.Open()", issue.Location.SourceTree!.ToString().Substring(
            issue.Location.SourceSpan.Start, issue.Location.SourceSpan.Length));
        await run.GetSnapshot(diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_CheckTheReleaseArgument_When_UsingArgumentsAreNamed()
    {
        // arrange
        var test = Operation("Using(Load(), release: row => Check(row), body: row => Ok())", "Unit");

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM503", Assert.Single(run.GeneratorDiagnostics).Id);
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_FailClosed_When_AnInitializerReplacesTheCheckedValue()
    {
        // arrange
        var test = Operation("Check(Item).Then(_ => new S.Save(Item) { Item = new Item(2) })", "Unit");

        // act
        var result = test.Run();

        // assert
        Assert.Equal("FOAM215", Assert.Single(result.GeneratorDiagnostics).Id);
        await result.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_MatchNamedInputsExactly_When_TwoNamesDifferByCase()
    {
        // arrange
        var test = new CompilationTest(Setup
            + """
            public static partial class S
            {
                [Step] public partial record Copy(Item TargetID, [Requires<Writable>] Item TargetId)
                {
                    private Result<Unit> Execute() => Ok();
                }
            }
            [Step] public partial record Edit(Item First, Item Second)
            {
                private IStep<Unit> Execute() => Copy(targetId: Second, targetID: First);
            }
            """);

        // act
        var result = test.Run();

        // assert
        var issue = Assert.Single(result.GeneratorDiagnostics);
        Assert.Equal("FOAM401", issue.Id);
        Assert.Equal(DiagnosticMessages.MissingCondition("Copy(targetId: Second, targetID: First)", "Writable", "TargetId", "Second"),
            DiagnosticMessages.ConditionSubject(issue));
        Assert.Empty(result.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(d => d.Severity >= DiagnosticSeverity.Warning));
        await result.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_CheckTheWrapperFirst_When_TheChildEstablishesAPrecondition()
    {
        // arrange
        var test = new CompilationTest(Setup
            + """
            public static partial class S
            {
                [Step] public partial record WithAudit<T>(IStep<T> Next, [Requires<Writable>] Item Item)
                {
                    private IStep<T> Execute() => Save(Item).Then(Next);
                }
            }
            [Step] public partial record Edit(Item Item)
            {
                private IStep<Unit> Execute() => WithAudit(Check(Item), Item);
            }
            """);

        // act
        var result = test.Run();

        // assert
        Assert.Equal("FOAM401", Assert.Single(result.GeneratorDiagnostics).Id);
        Assert.Empty(result.Output.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity >= DiagnosticSeverity.Warning));
        await result.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_RequireFactsForDefaults_When_ArgumentIsOmitted()
    {
        // arrange
        var test = new CompilationTest(Setup
            + """
            public static partial class S
            {
                [Step] public partial record Optional([Requires<Writable>] int Id = 0)
                {
                    private Result<Unit> Execute() => Ok();
                }
            }
            [Step] public partial record Delete { private IStep<Unit> Execute() => Optional(); }
            """);

        // act
        var result = test.Run();

        // assert
        Assert.Equal("FOAM403", Assert.Single(result.GeneratorDiagnostics).Id);
        await result.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_ImportInferredPostconditions_When_CallingAcrossAssemblies()
    {
        // arrange
        var library = new CompilationTest(Setup
            + """
            public static partial class S
            {
                [Step] public partial record CheckForWrite(Item Item)
                {
                    private IStep<Unit> Execute() => Check(Item);
                }
            }
            """, "Library").Run();
        var test = new CompilationTest(
            """
            using Foam;
            using Sales;
            using static Sales.SExtensions;
            namespace App;
            [Step] public sealed partial record Edit(Item Item)
            {
                private IStep<Unit> Execute() => CheckForWrite(Item).Then(_ => Save(Item));
            }
            """, reference: library.EmitReference(true));

        // act
        var result = test.Run();

        // assert
        result.AssertValid();
        await result.GetSnapshot(reference: library).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_VisitLocalDependencies_When_WrapperIsImported()
    {
        // arrange
        var library = new CompilationTest(Setup, "Library").Run();
        var test = new CompilationTest(
            """
            using Foam;
            using Sales;
            using static Foam.Flow;
            using static Sales.SExtensions;
            using static App.SExtensions;
            namespace App;
            public static partial class S
            {
                [Step] public partial record First
                {
                    private IStep<int> Execute() => Transaction(Second());
                }
                [Step] public partial record Second
                {
                    private IStep<int> Execute() => Read().Then(x => x > 0 ? Ok(x) : Error(new Missing()));
                }
            }
            [Step] public partial record Message { private IStep<int> Execute() => First(); }
            """, reference: library.EmitReference(true));

        // act
        var result = test.Run();

        // assert
        result.AssertValid();
        await result.GetSnapshot(reference: library).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("InsideWrapper", "Transaction(Inside())", true)]
    [InlineData("ResourceAlone", "Provide(Inside(), new Connection())", false)]
    public async Task Link_Should_InferEnclosingStep_When_WrapperIsImported(
        string caseName,
        string body,
        bool valid)
    {
        // arrange
        var library = new CompilationTest(Setup, name: "Library").Run();
        library.AssertValid();
        var consumer = new CompilationTest($$"""
            using Foam;
            using Sales;
            using static Foam.Flow;
            using static Sales.SExtensions;

            [Step] public partial record Run
            {
                private IStep<int> Execute() => {{body}};
            }
            """, reference: library.EmitReference(metadataOnly: true));

        // act
        var result = consumer.Run();

        // assert
        if (valid)
        {
            result.AssertValid();
            Assert.Empty(await result.AnalyzeAsync());
        }
        else
        {
            Assert.Equal("FOAM501", Assert.Single(result.GeneratorDiagnostics).Id);
        }
        await result.GetSnapshot(caseName, reference: library).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    private static CompilationTest Operation(string body, string type)
        => new(Setup + $$"""
            [Step] public partial record Run(Item Item)
            {
                private IStep<{{type}}> Execute() => {{body}};
            }
            """);

    private const string AmountCheck = """

        public static partial class S
        {
            [Step] public sealed partial record CheckAmount([Ensures<Positive>] IAmount Amount)
            {
                private static bool IsPositive([Proves<Positive>] IAmount amount) => amount.Value > 0;

                private IStep<Unit> Execute() => IsPositive(Amount) ? Ok() : Error(new NonPositive());
            }
        }
        """;

    [Theory]
    [InlineData("Check(current).Then(_ => current is Cents cents ?", " Read(cents) : Read(current))", null)]
    [InlineData("Check(current).Then(_ => current is Cents cents ?", " Read(Amount) : Read(current))", "Amount")]
    [InlineData("(current is Cents cents ?", " Check(cents).Then(_ => Read(cents)) : Ok(-1))", null)]
    [InlineData("(current is Cents cents ?", " (IStep<int>)Read(cents) : Ok(-1))", "cents")]
    public async Task Generate_Should_RestoreConditionProofs_When_IncompletePatternArmsAreRepaired(
        string prefix, string arms, string? uncheckedValue)
    {
        // arrange
        var source = Imports + $$"""
            [Step] public sealed partial record Branch(Cents Amount, Cents Other)
            {
                private IStep<int> Execute() => Ok(Other).Then(current => {{prefix}}{{arms}});
            }
            """;
        var (test, _) = CreateTest(source, useMetadata: false);
        var before = test.Run();

        // act
        test.Replace("Steps.cs", source.Replace(arms, "", StringComparison.Ordinal));
        var broken = test.Run();
        test.Replace("Steps.cs", source);
        var repaired = test.Run();
        var diagnostics = await repaired.AnalyzeAsync();

        // assert
        Assert.NotEmpty(broken.Output.GetParseDiagnostics(TestContext.Current.CancellationToken));
        Assert.Empty(repaired.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.Equal(
            uncheckedValue is null ? [] :
                [("Branch", "FOAM401", DiagnosticMessages.MissingCondition($"Read({uncheckedValue})", "Positive", "Amount", uncheckedValue))],
            DescribeIssues(repaired, diagnostics));
        Assert.Equal((await before.AnalyzeAsync()).Select(diagnostic => diagnostic.ToString()),
            diagnostics.Select(diagnostic => diagnostic.ToString()));
        Assert.Equal(DescribeSources(before), DescribeSources(repaired));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_KeepTheMatchedIdentity_When_AReferencePatternNarrowsTheType(
        bool useMetadata)
    {
        // arrange
        var declarations = Prices + AmountCheck + """

            public static partial class S
            {
                [Step] public sealed partial record CheckNumber([Ensures<Positive>] int Amount)
                {
                    private static bool IsPositive([Proves<Positive>] int amount) => amount > 0;

                    private IStep<Unit> Execute() => IsPositive(Amount) ? Ok() : Error(new NonPositive());
                }

                [Step] public sealed partial record ReadNumber([Requires<Positive>] int Amount)
                {
                    private Result<int> Execute() => Ok(Amount);
                }
            }
            """;
        var source = Imports + """
            public static class Binding
            {
                public static bool Replace(ref Cents target, Cents replacement)
                {
                    target = replacement;
                    return true;
                }
            }

            [Step] public sealed partial record TypedConditional(IAmount Amount)
            {
                private IStep<int> Execute()
                    => CheckAmount(Amount).Then(_ => Amount is Cents cents ? (IStep<int>)Read(cents) : Ok(-1));
            }

            [Step] public sealed partial record TypedSwitch(IAmount Amount)
            {
                private IStep<int> Execute() => CheckAmount(Amount).Then(_ => Amount switch
                {
                    Cents cents when cents.Value > 0 => (IStep<int>)Read(cents),
                    _ => Ok(-1)
                });
            }

            [Step] public sealed partial record CheckTheNarrowedView(IAmount Amount)
            {
                private IStep<int> Execute() => Amount is Cents cents
                    ? (IStep<int>)Check(cents).Then(_ => ReadAmount(Amount))
                    : Ok(-1);
            }

            [Step] public sealed partial record GuardRebindsPattern(IAmount Amount, Cents Other)
            {
                private IStep<int> Execute() => CheckAmount(Amount).Then(_ =>
                    Amount is Cents cents && Binding.Replace(ref cents, Other)
                        ? (IStep<int>)Read(cents)
                        : Ok(-1));
            }

            [Step] public sealed partial record SwitchGuardRebindsPattern(IAmount Amount, Cents Other)
            {
                private IStep<int> Execute() => CheckAmount(Amount).Then(_ => Amount switch
                {
                    Cents cents when Binding.Replace(ref cents, Other) => (IStep<int>)Read(cents),
                    _ => Ok(-1)
                });
            }

            [Step] public sealed partial record GuardKeepsOriginal(IAmount Amount, Cents Other)
            {
                private IStep<int> Execute() => CheckAmount(Amount).Then(_ =>
                    Amount is Cents cents && Binding.Replace(ref cents, Other)
                        ? (IStep<int>)ReadAmount(Amount)
                        : Ok(-1));
            }

            [Step] public sealed partial record UncheckedMember(Cents Amount)
            {
                private IStep<int> Execute() => Check(Amount).Then(_ =>
                    Amount is { Value: var cents } ? (IStep<int>)ReadNumber(cents) : Ok(-1));
            }

            [Step] public sealed partial record RecheckedMember(Cents Amount)
            {
                private IStep<int> Execute() => Amount is { Value: var cents }
                    ? (IStep<int>)CheckNumber(cents).Then(_ => ReadNumber(cents))
                    : Ok(-1);
            }
            """;
        var (test, _) = CreateTest(source, useMetadata, declarations);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.Equal(
            [
                ("GuardRebindsPattern", "FOAM401", DiagnosticMessages.MissingCondition("Read(cents)", "Positive", useMetadata ? "amount" : "Amount", "cents")),
                ("SwitchGuardRebindsPattern", "FOAM401", DiagnosticMessages.MissingCondition("Read(cents)", "Positive", useMetadata ? "amount" : "Amount", "cents")),
                ("UncheckedMember", "FOAM401", DiagnosticMessages.MissingCondition("ReadNumber(cents)", "Positive", useMetadata ? "amount" : "Amount", "cents"))
            ],
            DescribeIssues(run, diagnostics));
    }

    private static IEnumerable<(string Name, string Text)> DescribeSources(RunResult run)
        => run.Result.GeneratedSources.OrderBy(file => file.HintName, StringComparer.Ordinal)
            .Select(file => (file.HintName, file.SourceText.ToString()));
}
