using System.Buffers;
using System.Text;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Execution.Errors;
using HotChocolate.Fusion.Execution.Clients;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Execution.Results;

/// <summary>
/// Covers the lookup targets whose requirement reads a value that was never written: the targets
/// are the <c>items</c>, the lookup selects the non-null <c>label</c>, and <c>title</c> and the
/// <c>name</c> of the second tag of the first item are never written.
/// </summary>
public sealed class FetchResultStoreMissingRequirementTests : FusionTestBase
{
    private static readonly FusionSchemaDefinition s_schema = ComposeSchema(
        """
        # name: test
        type Query {
          items: [Item]
        }

        type Item {
          id: String
          title: String
          label: String!
          media: Media
          tags: [Tag]
        }

        interface Media {
          id: String
        }

        type Photo implements Media {
          id: String
        }

        type Video implements Media {
          id: String
        }

        type Tag {
          name: String
        }
        """);

    private static readonly SelectionPath s_items = SelectionPath.Root.AppendField("items");

    private static readonly ResultSelectionSet s_titleSelections = ResultSelectionSet.Create(
        Utf8GraphQLParser.Syntax.ParseSelectionSet("{ title }"),
        s_schema);

    private static readonly ResultSelectionSet s_lookupSelections = ResultSelectionSet.Create(
        Utf8GraphQLParser.Syntax.ParseSelectionSet("{ label }"),
        s_schema);

    [Theory]
    [InlineData("id", "String!")]
    [InlineData("media<Photo>.id", "String")]
    public void CreateLookupVariableValueSets_Should_ApplyTypeConditionRule_When_OtherRequirementIsMissing(
        string selectionMap,
        string type)
    {
        // arrange
        using var scenario = new Scenario(ErrorHandlingMode.Propagate);
        OperationRequirement[] requirements =
        [
            CreateRequirement("__fusion_1_title", "title", "String"),
            CreateRequirement("__fusion_2_value", selectionMap, type)
        ];

        // act
        var variables = scenario.Store.CreateLookupVariableValueSets(
            operationId: 1,
            [s_items],
            [],
            requirements,
            candidates: null,
            s_lookupSelections,
            out _);
        var canExecutionContinue = scenario.Store.CompleteUnmappedTargets();

        // assert
        Assert.Empty(variables);
        Assert.True(canExecutionContinue);
        Assert.Equal(
            [
                "A value that this field requires is not available. items[0].label",
                "Cannot return null for non-nullable field. items[1].label"
            ],
            scenario.Store.Errors!.Select(t => $"{t.Message} {t.Path?.Print()}"));
        RenderData(scenario.Store).MatchInlineSnapshot("""{"items":[null,null]}""");
    }

    [Fact]
    public void CreateLookupVariableValueSets_Should_WithholdOnlyThatItem_When_ListElementLacksValue()
    {
        // arrange
        using var scenario = new Scenario(ErrorHandlingMode.Propagate);
        OperationRequirement[] requirements =
        [
            CreateRequirement("__fusion_1_id", "id", "String"),
            CreateRequirement("__fusion_2_names", "tags[name]", "[String]")
        ];

        // act
        var variables = scenario.Store.CreateLookupVariableValueSets(
            operationId: 1,
            [s_items],
            [],
            requirements,
            candidates: null,
            s_lookupSelections,
            out _);
        var canExecutionContinue = scenario.Store.CompleteUnmappedTargets();

        // assert
        Assert.True(canExecutionContinue);
        Assert.Equal(
            ["""items[1] {"__fusion_1_id":null,"__fusion_2_names":["z"]}"""],
            variables.Select(t => $"{t.Path.ToPath(scenario.Operation).Print()} {RenderValues(t)}"));
        Assert.Equal(
            ["A value that this field requires is not available. items[0].label"],
            scenario.Store.Errors!.Select(t => $"{t.Message} {t.Path?.Print()}"));
    }

    [Fact]
    public void CreateLookupVariableValueSets_Should_ReportOneErrorPerField_When_WithheldTargetIsReachedTwice()
    {
        // arrange
        using var scenario = new Scenario(ErrorHandlingMode.Null);
        OperationRequirement[] requirements = [CreateRequirement("__fusion_1_title", "title", "String")];

        // act
        var variables = scenario.Store.CreateLookupVariableValueSets(
            operationId: 1,
            [s_items, s_items],
            [],
            requirements,
            candidates: null,
            s_lookupSelections,
            out _);
        var canExecutionContinue = scenario.Store.CompleteUnmappedTargets();

        // assert
        Assert.Empty(variables);
        Assert.True(canExecutionContinue);
        Assert.Equal(
            [
                "A value that this field requires is not available. items[0].label",
                "A value that this field requires is not available. items[1].label"
            ],
            scenario.Store.Errors!.Select(t => $"{t.Message} {t.Path?.Print()}"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void CompleteSkippedTargets_Should_ReportMissingValue_When_TypeConditionOfOtherRequirementDoesNotMatch(
        bool typedRequirementFirst)
    {
        // arrange
        using var scenario = new Scenario(ErrorHandlingMode.Null);
        var typed = CreateRequirement("__fusion_1_media", "media<Photo>.id", "String");
        var missing = CreateRequirement("__fusion_2_title", "title", "String");

        // act
        var canExecutionContinue = scenario.Store.CompleteSkippedTargets(
            [s_items],
            typedRequirementFirst ? [typed, missing] : [missing, typed],
            s_lookupSelections,
            hasFailedDependency: true);

        // assert
        Assert.True(canExecutionContinue);
        Assert.Equal(
            [
                "A value that this field requires is not available. items[0].label",
                "A value that this field requires is not available. items[1].label"
            ],
            scenario.Store.Errors!.Select(t => $"{t.Message} {t.Path?.Print()}"));
    }

    [Fact]
    public void CreateLookupVariableValueSets_Should_NotReportMissingValue_When_LookupReadsFieldOfTypeWithheldTarget()
    {
        // arrange
        using var scenario = new Scenario(ErrorHandlingMode.Propagate);
        scenario.Store.CreateLookupVariableValueSets(
            operationId: 1,
            [s_items],
            [],
            [CreateRequirement("__fusion_1_media", "media<Photo>.id", "String")],
            candidates: null,
            s_titleSelections,
            out _);

        // act
        var variables = scenario.Store.CreateLookupVariableValueSets(
            operationId: 2,
            [s_items],
            [],
            [CreateRequirement("__fusion_2_title", "title", "String")],
            candidates: null,
            s_lookupSelections,
            out _);
        var canExecutionContinue = scenario.Store.CompleteUnmappedTargets();

        // assert
        Assert.Empty(variables);
        Assert.True(canExecutionContinue);
        Assert.Equal(
            [
                "A value that this field requires is not available. items[0].label",
                "Cannot return null for non-nullable field. items[1].label"
            ],
            scenario.Store.Errors!.Select(t => $"{t.Message} {t.Path?.Print()}"));
    }

    [Fact]
    public void CompleteSkippedTargets_Should_NotReportMissingValue_When_LookupReadsFieldOfTypeWithheldTarget()
    {
        // arrange
        using var scenario = new Scenario(ErrorHandlingMode.Propagate);
        scenario.Store.CompleteSkippedTargets(
            [s_items],
            [CreateRequirement("__fusion_1_media", "media<Photo>.id", "String")],
            s_titleSelections,
            hasFailedDependency: true);

        // act
        var variables = scenario.Store.CreateLookupVariableValueSets(
            operationId: 2,
            [s_items],
            [],
            [CreateRequirement("__fusion_2_title", "title", "String")],
            candidates: null,
            s_lookupSelections,
            out _);
        var canExecutionContinue = scenario.Store.CompleteUnmappedTargets();

        // assert
        Assert.Empty(variables);
        Assert.True(canExecutionContinue);
        Assert.Equal(
            [
                "A value that this field requires is not available. items[0].title",
                "A value that this field requires is not available. items[0].label",
                "Cannot return null for non-nullable field. items[1].label"
            ],
            scenario.Store.Errors!.Select(t => $"{t.Message} {t.Path?.Print()}"));
    }

    [Theory]
    [InlineData(
        "media<Photo>.id | media<Photo>.id",
        "Cannot return null for non-nullable field. items[1].label")]
    [InlineData(
        "media<Photo>.id | title",
        "A value that this field requires is not available. items[1].label")]
    public void CreateLookupVariableValueSets_Should_ClassifyChoiceByItsBranches_When_NoBranchMaps(
        string selectionMap,
        string expectedError)
    {
        // arrange
        using var scenario = new Scenario(ErrorHandlingMode.Null);

        // act
        var variables = scenario.Store.CreateLookupVariableValueSets(
            operationId: 1,
            [s_items],
            [],
            [CreateRequirement("__fusion_1_value", selectionMap, "String")],
            candidates: null,
            s_lookupSelections,
            out _);
        var canExecutionContinue = scenario.Store.CompleteUnmappedTargets();

        // assert
        Assert.True(canExecutionContinue);
        Assert.Equal(
            ["""items[0] {"__fusion_1_value":"m1"}"""],
            variables.Select(t => $"{t.Path.ToPath(scenario.Operation).Print()} {RenderValues(t)}"));
        Assert.Equal(
            [expectedError],
            scenario.Store.Errors!.Select(t => $"{t.Message} {t.Path?.Print()}"));
    }

    [Fact]
    public void CompleteUnmappedTargets_Should_KeepValue_When_OtherLookupDeliveredFieldOfWithheldTarget()
    {
        // arrange
        using var scenario = new Scenario(ErrorHandlingMode.Propagate);
        scenario.Store.CreateLookupVariableValueSets(
            operationId: 1,
            [s_items],
            [],
            [CreateRequirement("__fusion_1_title", "title", "String")],
            candidates: null,
            s_lookupSelections,
            out _);
        scenario.AddItems("""{"data":{"items":[{"label":"a"},{"label":"b"}]}}""", "{ items { label } }");

        // act
        var canExecutionContinue = scenario.Store.CompleteUnmappedTargets();

        // assert
        Assert.True(canExecutionContinue);
        Assert.Null(scenario.Store.Errors);
    }

    private static OperationRequirement CreateRequirement(string key, string selectionMap, string type)
        => new(
            key,
            Utf8GraphQLParser.Syntax.ParseTypeReference(type),
            SelectionPath.Root,
            new FieldSelectionMapParser(selectionMap).Parse(),
            [],
            null);

    private static string RenderData(FetchResultStore store)
    {
        using var buffer = new PooledArrayWriter();
        store.Result.Data.WriteTo(buffer);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private static string RenderValues(VariableValues variables)
        => Encoding.UTF8.GetString(variables.Values.AsSequence().ToArray());

    private sealed class Scenario : IDisposable
    {
        private readonly MemoryArena _resultArena = new();
        private readonly MemoryArena _sourceArena = new();

        public Scenario(ErrorHandlingMode errorHandlingMode)
        {
            var plan = PlanOperation(
                s_schema,
                "{ items { id title label media { id } tags { name } } }");
            Operation = plan.Operation;
            Store.Initialize(
                _resultArena,
                s_schema,
                DefaultErrorHandler.Default,
                plan.Operation,
                errorHandlingMode,
                includeFlags: default,
                deferFlags: default,
                pathSegmentLocalPoolCapacity: 16);

            AddItems(
                """
                {"data":{"items":[
                {"id":"a","media":{"__typename":"Photo","id":"m1"},"tags":[{"name":"x"},{}]},
                {"id":null,"media":{"__typename":"Video","id":"m2"},"tags":[{"name":"z"}]}
                ]}}
                """,
                "{ items { id media { __typename id } tags { name } } }");
        }

        public FetchResultStore Store { get; } = new();

        public Operation Operation { get; }

        public void AddItems(string response, string selectionSet)
        {
            var payload = Encoding.UTF8.GetBytes(response);
            var document = SourceResultDocument.Parse(_sourceArena, payload, payload.Length);
            var added = Store.AddPartialResults(
                SelectionPath.Root,
                [new SourceSchemaResult(CompactPath.Root, document)],
                ResultSelectionSet.Create(Utf8GraphQLParser.Syntax.ParseSelectionSet(selectionSet), s_schema),
                containsErrors: false);
            Assert.True(added);
        }

        public void Dispose()
        {
            Store.Dispose();
            _resultArena.Dispose();
            _sourceArena.Dispose();
        }
    }
}
