using Mocha.Sagas;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;

internal sealed class TestSaga : Saga<TestSagaState>
{
    public TestSaga()
        : this(new JsonSagaStateSerializer(TestSagaStateJsonContext.Default.TestSagaState))
    {
    }

    public TestSaga(ISagaStateSerializer serializer)
    {
        Name = "test-saga";
        StateSerializer = serializer;
    }

    protected override void Configure(ISagaDescriptor<TestSagaState> descriptor)
    {
        // Minimal config - not needed for store tests.
    }
}
