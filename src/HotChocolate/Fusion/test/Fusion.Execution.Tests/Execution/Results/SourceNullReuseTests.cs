using System.Text.Json;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Execution.Errors;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Language;

namespace HotChocolate.Fusion.Execution.Results;

public sealed class SourceNullReuseTests : FusionTestBase
{
    [Theory]
    [InlineData(false, JsonValueKind.Null)]
    [InlineData(true, JsonValueKind.Undefined)]
    public void Reset_Should_ClearSourceNullState_When_ResultStoreIsReused(bool failed, JsonValueKind previousKind)
    {
        // arrange
        var schema = CreateCompositeSchema();
        var plan = PlanOperation(schema, """{ productBySlug(slug: "1") { id name } }""");
        using var arena = new MemoryArena();
        using var nextArena = new MemoryArena();
        using var store = new FetchResultStore();
        store.Initialize(
            arena,
            schema,
            DefaultErrorHandler.Default,
            plan.Operation,
            ErrorHandlingMode.Propagate,
            includeFlags: default,
            deferFlags: default,
            pathSegmentLocalPoolCapacity: 16);
        var previous = store.Result.Data.GetProperty("productBySlug");
        previous.RecordSourceNull(failed);
        var actualPrevious = previous.RequirementValueKind;

        // act
        store.Reset(nextArena);
        var current = store.Result.Data.GetProperty("productBySlug");
        var currentKind = current.RequirementValueKind;
        current.RecordSourceNull(failed: false);

        // assert
        Assert.Equal(previousKind, actualPrevious);
        Assert.Equal(JsonValueKind.Undefined, currentKind);
        Assert.Equal(JsonValueKind.Undefined, current.ValueKind);
        Assert.Equal(JsonValueKind.Null, current.RequirementValueKind);
    }

    [Fact]
    public void SetObjectValue_Should_PreserveHealthySourceNull_When_AnotherSlotInTheSameDocumentFailed()
    {
        // arrange
        var schema = ComposeSchema(
            """
            # name: A
            type Query { outer: Outer @shareable }
            type Outer @shareable { inner: Inner }
            type Inner @shareable { width: Int }
            """,
            """
            # name: B
            type Query { outer: Outer @shareable }
            type Outer @shareable { inner: Inner }
            type Inner @shareable { height: Int }
            """);
        var operation = PlanOperation(
            schema,
            "{ failed: outer { inner { width } } healthy: outer { inner { width } } }").Operation;
        using var arena = new MemoryArena();
        using var document = new CompositeResultDocument(arena, operation, includeFlags: 0);
        var failed = document.Data.GetProperty("failed");
        var healthy = document.Data.GetProperty("healthy");

        // act
        failed.RecordSourceNull(failed: true);
        failed.SetObjectValue(operation.GetSelectionSet(failed.AssertSelection()));
        var failedInner = failed.GetProperty("inner");
        failedInner.RecordSourceNull(failed: false);
        healthy.SetObjectValue(operation.GetSelectionSet(healthy.AssertSelection()));
        var healthyInner = healthy.GetProperty("inner");
        healthyInner.RecordSourceNull(failed: false);

        // assert
        Assert.Equal(JsonValueKind.Undefined, failedInner.RequirementValueKind);
        Assert.Equal(JsonValueKind.Null, healthyInner.RequirementValueKind);
    }
}
