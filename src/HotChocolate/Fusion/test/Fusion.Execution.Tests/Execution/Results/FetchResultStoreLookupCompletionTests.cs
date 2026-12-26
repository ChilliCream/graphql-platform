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
/// Covers the completion of the lookup targets that get no variable set: the targets are the
/// <c>items</c>, the lookup selects the non-null <c>label</c> and requires a non-null <c>id</c>.
/// </summary>
public sealed class FetchResultStoreLookupCompletionTests : FusionTestBase
{
    private static readonly FusionSchemaDefinition s_schema = ComposeSchema(
        """
        # name: test
        type Query {
          items: [Item]
        }

        type Item {
          id: String
          label: String!
        }
        """);

    private static readonly SelectionPath s_items = SelectionPath.Root.AppendField("items");

    private static readonly OperationRequirement[] s_requirements =
    [
        new OperationRequirement(
            "__fusion_1_id",
            new NonNullTypeNode(new NamedTypeNode("String")),
            SelectionPath.Root,
            new FieldSelectionMapParser("id").Parse(),
            [],
            null)
    ];

    private static readonly ResultSelectionSet s_lookupSelections = ResultSelectionSet.Create(
        Utf8GraphQLParser.Syntax.ParseSelectionSet("{ label }"),
        s_schema);

    [Fact]
    public void CreateLookupVariableValueSets_Should_KeepExistingError_When_UnmappedFieldAlreadyHasError()
    {
        // arrange
        using var scenario = new Scenario(ErrorHandlingMode.Propagate);
        scenario.Store.AddError(CreateError("existing", 1));

        // act
        var variables = scenario.Store.CreateLookupVariableValueSets(
            operationId: 1,
            [s_items],
            [],
            s_requirements,
            candidates: null,
            s_lookupSelections,
            out _);
        var canExecutionContinue = scenario.Store.CompleteUnmappedTargets();

        // assert
        Assert.Single(variables);
        Assert.True(canExecutionContinue);
        Assert.Equal(
            ["existing items[1].label"],
            scenario.Store.Errors!.Select(t => $"{t.Message} {t.Path?.Print()}"));
        RenderData(scenario.Store).MatchInlineSnapshot(
            """{"items":[{"id":"a","label":null},{"id":null,"label":null}]}""");
    }

    [Fact]
    public void CompleteSkippedTargets_Should_ReportOnlyFieldWithoutError_When_OtherFieldAlreadyHasError()
    {
        // arrange
        using var scenario = new Scenario(ErrorHandlingMode.Propagate);
        scenario.Store.AddError(CreateError("existing", 1));

        // act
        var canExecutionContinue = scenario.Store.CompleteSkippedTargets(
            [s_items],
            s_requirements,
            s_lookupSelections,
            hasFailedDependency: false);

        // assert
        Assert.True(canExecutionContinue);
        Assert.Equal(
            ["existing items[1].label", "Cannot return null for non-nullable field. items[0].label"],
            scenario.Store.Errors!.Select(t => $"{t.Message} {t.Path?.Print()}"));
        RenderData(scenario.Store).MatchInlineSnapshot(
            """{"items":[null,{"id":null,"label":null}]}""");
    }

    [Fact]
    public void CompleteSkippedTargets_Should_ReportOneErrorPerField_When_TargetIsReachedTwiceWithoutPropagation()
    {
        // arrange
        using var scenario = new Scenario(ErrorHandlingMode.Null);

        // act
        var canExecutionContinue = scenario.Store.CompleteSkippedTargets(
            [s_items, s_items],
            s_requirements,
            s_lookupSelections,
            hasFailedDependency: false);

        // assert
        Assert.True(canExecutionContinue);
        Assert.Equal(
            [
                "Cannot return null for non-nullable field. items[0].label",
                "Cannot return null for non-nullable field. items[1].label"
            ],
            scenario.Store.Errors!.Select(t => $"{t.Message} {t.Path?.Print()}"));
    }

    private static IError CreateError(string message, int index)
        => ErrorBuilder.New()
            .SetMessage(message)
            .SetPath(Path.Root.Append("items").Append(index).Append("label"))
            .Build();

    private static string RenderData(FetchResultStore store)
    {
        using var buffer = new PooledArrayWriter();
        store.Result.Data.WriteTo(buffer);
        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    private sealed class Scenario : IDisposable
    {
        private readonly MemoryArena _resultArena = new();
        private readonly MemoryArena _sourceArena = new();

        public Scenario(ErrorHandlingMode errorHandlingMode)
        {
            var plan = PlanOperation(s_schema, "{ items { id label } }");
            Store.Initialize(
                _resultArena,
                s_schema,
                DefaultErrorHandler.Default,
                plan.Operation,
                errorHandlingMode,
                includeFlags: default,
                deferFlags: default,
                pathSegmentLocalPoolCapacity: 16);

            var payload = """{"data":{"items":[{"id":"a"},{"id":null}]}}"""u8.ToArray();
            var document = SourceResultDocument.Parse(_sourceArena, payload, payload.Length);
            var added = Store.AddPartialResults(
                SelectionPath.Root,
                [new SourceSchemaResult(CompactPath.Root, document)],
                ResultSelectionSet.Create(Utf8GraphQLParser.Syntax.ParseSelectionSet("{ items { id } }"), s_schema),
                containsErrors: false);
            Assert.True(added);
        }

        public FetchResultStore Store { get; } = new();

        public void Dispose()
        {
            Store.Dispose();
            _resultArena.Dispose();
            _sourceArena.Dispose();
        }
    }
}
