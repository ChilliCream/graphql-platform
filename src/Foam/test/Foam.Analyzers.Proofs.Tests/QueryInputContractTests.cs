namespace Foam.Analyzers.Tests;

public sealed class QueryInputContractTests
{
    private const string Library = """
        using Foam;
        using static Foam.Flow;

        namespace Contracts;

        public record Writable;
        public record Denied;

        public static partial class S
        {
            [Step]
            public sealed partial record Check([Ensures<Writable>] int Item)
            {
                private static bool IsWritable([Proves<Writable>] int item) => item > 0;

                private IStep<Unit> Execute() => IsWritable(Item) ? Ok() : Error(new Denied());
            }

            [Step]
            public partial record Save([Requires<Writable>] int Item)
            {
                private Result<Unit> Execute() => Ok();
            }

            [Step]
            public partial record Verify<T>(IStep<T> Next, int Item)
            {
                private IStep<T> Execute() => S.Check(Item).Then(_ => Next);
            }

            [Step]
            public partial record Wrapped<T, TData>(IStep<T> Next, TData Data)
            {
                private IStep<T> Execute() => Next;
            }
        }
        """;

    private const string Consumer = """
        using Contracts;
        using Foam;
        using static Contracts.SExtensions;
        using static Foam.Flow;

        namespace Application;

        [Step]
        public partial record Leaf
        {
            private Result<Unit> Execute() => Ok();
        }

        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_AllowStepValues_When_AWherePredicateCarriesThemAsGenericData(bool useReference)
    {
        // arrange
        var source = Consumer + """
            [Step]
            public partial record Run(int Item)
            {
                private IStep<Unit> Execute() =>
                    from seed in Ok()
                    where Wrapped<Unit, IStep<Unit>>(Ok(), new S.Verify<Unit>(new Leaf(), Item))
                    from result in new S.Wrapped<Unit, IStep<Unit>>(Ok(), new S.Verify<Unit>(new Leaf(), Item))
                    select result;
            }
            """;
        var producer = new CompilationTest(Library, "ContractLibrary").Run();
        var test = new CompilationTest(source,
            reference: useReference ? producer.EmitReference(metadataOnly: true) : null);
        if (!useReference)
        {
            test.Add(Library, "Contracts.cs");
        }

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        await run.GetSnapshot(useReference ? "Imported" : "Local", reference: useReference ? producer : null)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Factory", "Wrapped<Unit, IStep<Unit>>")]
    [InlineData("Constructor", "new S.Wrapped<Unit, IStep<Unit>>")]
    public async Task Link_Should_RejectBorrowedPostconditions_When_AnImportedWherePredicateCarriesGenericData(
        string caseName,
        string call)
    {
        // arrange
        var source = Consumer + $$"""
            [Step]
            public partial record Data(int Item)
            {
                private IStep<Unit> Execute() =>
                    from seed in Ok()
                    where {{call}}(Ok(), Verify<Unit>(Ok(), Item))
                    from saved in Save(Item)
                    select saved;
            }

            [Step]
            public partial record Child(int Item)
            {
                private IStep<Unit> Execute() =>
                    from seed in Ok()
                    where {{call}}(Verify<Unit>(Ok(), Item), Ok())
                    from saved in Save(Item)
                    select saved;
            }
            """;
        var producer = new CompilationTest(Library, "ContractLibrary").Run();
        var test = new CompilationTest(source, reference: producer.EmitReference(metadataOnly: true));

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM401", diagnostic.Id);
        Assert.Equal(DiagnosticMessages.MissingCondition("Save(Item)", "Writable", "item", "Item"),
            DiagnosticMessages.ConditionSubject(diagnostic));
        Assert.Equal(source.IndexOf("Save(Item)", StringComparison.Ordinal) + "Save(".Length,
            diagnostic.Location.SourceSpan.Start);
        await run.GetSnapshot(caseName, reference: producer, diagnostics: diagnostics)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }
}
