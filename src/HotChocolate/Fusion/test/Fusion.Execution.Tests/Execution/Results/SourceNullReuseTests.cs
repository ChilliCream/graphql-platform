using System.Text.Json;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Execution.Errors;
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
}
