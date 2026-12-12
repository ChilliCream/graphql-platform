using HotChocolate.Language;

namespace HotChocolate.Execution.Processing;

public class DeferUsageSetTests
{
    [Fact]
    public void Compile_Should_ShareOneSetInstance_When_SelectionsHaveTheSameDeferUsages()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {
              c
              ... @defer(label: "A") { a b }
            }
            """);

        // act
        var operation = OperationCompiler.Compile("opid", document, CreateSchema());

        // assert
        var a = GetSelection(operation.RootSelectionSet, "a");
        var b = GetSelection(operation.RootSelectionSet, "b");
        var c = GetSelection(operation.RootSelectionSet, "c");
        Assert.Same(a.DeferUsageSet, b.DeferUsageSet);
        Assert.Null(c.DeferUsageSet);
        Assert.Same(a.DeferUsageSet, Assert.Single(operation.DeferUsageSets));
        Assert.Equal(0, a.DeferUsageSet!.Index);
    }

    [Fact]
    public void Compile_Should_SortUsagesByOrdinal_When_NodesArriveInADifferentOrder()
    {
        // arrange
        // N is created by the child compile of obj, after A and B, but its x node is collected first.
        var document = Utf8GraphQLParser.Parse(
            """
            {
              ... @defer(label: "A") { obj { ... @defer(label: "N") { x } } }
              ... @defer(label: "B") { obj { x } }
            }
            """);
        var operation = OperationCompiler.Compile("opid", document, CreateSchema());
        var obj = GetSelection(operation.RootSelectionSet, "obj");

        // act
        var x = GetSelection(operation.GetSelectionSet(obj), "x");

        // assert
        Format(x.DeferUsageSet).MatchInlineSnapshot("B(1), N(2)");
    }

    [Fact]
    public void Compile_Should_ReuseUsageInstance_When_EqualUsagesAreCompiledLazily()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {
              first: obj { ... @defer { x } }
              second: obj { ... @defer { y } ... @defer(label: "B") { y } }
            }
            """);
        var operation = OperationCompiler.Compile("opid", document, CreateSchema());
        var first = GetSelection(operation.RootSelectionSet, "first");
        var second = GetSelection(operation.RootSelectionSet, "second");

        // act
        var x = GetSelection(operation.GetSelectionSet(first), "x");
        var y = GetSelection(operation.GetSelectionSet(second), "y");

        // assert
        Assert.Same(x.DeferUsageSet!.Usages[0], y.DeferUsageSet!.Usages[0]);
        Format(operation.DeferUsageSets).MatchInlineSnapshot(
            """
            (0)
            (0), B(1)
            """);
    }

    [Fact]
    public void Compile_Should_PublishNewSet_When_LazyCompileAddsASet()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {
              ... @defer(label: "A") { a }
              obj { ... @defer(label: "B") { x } }
            }
            """);
        var operation = OperationCompiler.Compile("opid", document, CreateSchema());
        var before = operation.DeferUsageSets;
        var obj = GetSelection(operation.RootSelectionSet, "obj");

        // act
        var x = GetSelection(operation.GetSelectionSet(obj), "x");

        // assert
        Format(before).MatchInlineSnapshot("A(0)");
        Format(operation.DeferUsageSets).MatchInlineSnapshot(
            """
            A(0)
            B(1)
            """);
        Assert.Equal(1, x.DeferUsageSet!.Index);
    }

    [Fact]
    public void Equals_Should_BeStructural_When_SetsHoldTheSameUsages()
    {
        // arrange
        var a = new DeferUsage("A", null, 0) { Ordinal = 0 };
        var b = new DeferUsage("B", null, 1) { Ordinal = 1 };

        // act
        var set = new DeferUsageSet([a, b], 0);
        var equal = new DeferUsageSet([a, b], 1);
        var other = new DeferUsageSet([a], 2);

        // assert
        Assert.Equal(set, equal);
        Assert.Equal(set.GetHashCode(), equal.GetHashCode());
        Assert.NotEqual(set, other);
        Assert.NotEqual(a, new DeferUsage("A", null, 1));
    }

    [Fact]
    public void Equals_Should_ReturnFalse_When_UsagesAreDistinctInstancesWithEqualValues()
    {
        // arrange
        var first = new DeferUsage("a", null, 0);
        var second = new DeferUsage("a", null, 0);

        // act
        var equal = first.Equals(second);

        // assert
        Assert.False(equal);
        Assert.True(first.Equals(first));
    }

    [Fact]
    public void GetOrCreateUsage_Should_ReturnSameInstance_When_ValuesAreEqual()
    {
        // arrange
        var registry = new DeferUsageRegistry();
        var parent = registry.GetOrCreateUsage("A", null, 0);
        var first = registry.GetOrCreateUsage("B", parent, 1);

        // act
        var second = registry.GetOrCreateUsage("B", parent, 1);
        var other = registry.GetOrCreateUsage("B", registry.GetOrCreateUsage("A", null, 2), 1);

        // assert
        Assert.Same(first, second);
        Assert.NotSame(first, other);
    }

    [Theory]
    [InlineData(true, true, "B")]
    [InlineData(true, false, "A")]
    [InlineData(false, true, "B")]
    [InlineData(false, false, null)]
    public void FindActive_Should_ReturnNearestActiveUsage_When_ConditionsDiffer(
        bool outerEnabled,
        bool innerEnabled,
        string? expectedLabel)
    {
        // arrange
        var outer = new DeferUsage("A", null, 0) { Ordinal = 0 };
        var inner = new DeferUsage("B", outer, 1) { Ordinal = 1 };
        var flags = (outerEnabled ? 1ul : 0ul) | (innerEnabled ? 2ul : 0ul);

        // act
        var active = DeferUsage.FindActive(inner, new ConditionFlags(flags));

        // assert
        Assert.Equal(expectedLabel, active?.Label);
    }

    [Fact]
    public void FindActive_Should_ReadOverflowWords_When_ConditionIndexIsWide()
    {
        // arrange
        var usage = new DeferUsage("A", null, 65) { Ordinal = 0 };

        // act
        var enabled = DeferUsage.FindActive(usage, new ConditionFlags(0ul, [2ul]));
        var disabled = DeferUsage.FindActive(usage, new ConditionFlags(ulong.MaxValue, [0ul]));

        // assert
        Assert.Same(usage, enabled);
        Assert.Null(disabled);
    }

    [Fact]
    public void DeferUsageSetCount_Should_CountDistinctSets_When_SelectionsShareSets()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse(
            """
            {
              c
              ... @defer(label: "A") { a b }
              ... @defer(label: "B") { b2: b obj { x } }
              ... @defer(label: "C") { obj { y } }
            }
            """);

        // act
        var operation = OperationCompiler.Compile("opid", document, CreateSchema());

        // assert
        Assert.Equal(3, operation.RootSelectionSet.DeferUsageSetCount);
    }

    [Fact]
    public void Compile_Should_NotAllocateDeferUsageRegistry_When_OperationHasNoDefer()
    {
        // arrange
        var document = Utf8GraphQLParser.Parse("{ a b c }");

        // act
        var operation = OperationCompiler.Compile("opid", document, CreateSchema());

        // assert
        Assert.Null(operation.DeferUsageRegistry);
        Assert.Empty(operation.DeferUsageSets);
    }

    [Fact]
    public void Intern_Should_ReturnSameSetInstance_When_SingleAndMultiUsageSetsMatch()
    {
        // arrange
        var registry = new DeferUsageRegistry();
        var a = registry.GetOrCreateUsage("A", null, 0);
        var b = registry.GetOrCreateUsage("B", null, 1);

        // act
        var single1 = registry.Intern([a]);
        var single2 = registry.Intern([a]);
        var multi1 = registry.Intern([b, a]);
        var multi2 = registry.Intern([a, b]);

        // assert
        Assert.Same(single1, single2);
        Assert.Same(multi1, multi2);
        Assert.Same(a, single1.Usages[0]);
        Assert.Equal([a, b], multi1.Usages);
    }

    [Fact]
    public void DeferUsageSet_Should_PopulateWideDeferMask_When_ConditionIndexExceeds63()
    {
        // arrange
        var registry = new DeferUsageRegistry();
        var usage = registry.GetOrCreateUsage("Wide", null, 65);
        var set = registry.Intern([usage]);
        var document = Utf8GraphQLParser.Parse("{ a }");
        var selection = new Selection(
            1,
            "a",
            SelectionPath.Root.AppendField("a"),
            CreateSchema().QueryType.Fields["a"],
            [new FieldSelectionNode((FieldNode)document.Definitions.Cast<OperationDefinitionNode>().Single().SelectionSet.Selections[0], new ConditionFlags(0))],
            [],
            isProjectionRequirement: false,
            deferUsageSet: set);

        // act
        var enabled = selection.IsDeferred(new ConditionFlags(0ul, [2ul]));
        var disabled = selection.IsDeferred(new ConditionFlags(ulong.MaxValue, [0ul]));

        // assert
        Assert.Equal(0ul, set.DeferMask);
        Assert.Equal([2ul], set.WideDeferMask!);
        Assert.True(enabled);
        Assert.False(disabled);
    }

    private static Selection GetSelection(SelectionSet selectionSet, string responseName)
    {
        Assert.True(selectionSet.TryGetSelection(responseName, out var selection));
        return selection;
    }

    private static string Format(DeferUsageSet? set)
        => set is null
            ? "null"
            : string.Join(", ", set.Usages.Select(u => $"{u.Label}({u.Ordinal})"));

    private static string Format(IEnumerable<DeferUsageSet> sets)
        => string.Join(Environment.NewLine, sets.Select(Format));

    private static Schema CreateSchema()
        => SchemaBuilder.New()
            .AddDocumentFromString(
                """
                type Query {
                  a: String
                  b: String
                  c: String
                  obj: Obj
                }

                type Obj {
                  x: String
                  y: String
                  child: Obj
                }
                """)
            .Use(_ => _ => default)
            .Create();
}
