using Microsoft.Extensions.DependencyInjection;
using static Foam.Flow;

namespace Foam.Tests;

public sealed partial class NestedStepTests
{
    [Theory]
    [InlineData(true, 42)]
    [InlineData(false, -1)]
    public async Task ExecuteAsync_Should_ReturnTheTypedOutcome_When_AServiceIsUsedByAPrivateStep(
        bool exists,
        int expected)
    {
        // arrange
        var calls = new List<string>();
        await using var services = new ServiceCollection()
            .AddSingleton(new Store(42))
            .AddFoam()
            .AddDiagnosticEventListener(new CallListener(calls))
            .Services.BuildServiceProvider();
        var executor = services.GetRequiredService<IStepExecutor>();

        // act
        var result = await executor.ExecuteAsync(new Read(exists), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(
            expected,
            result switch
            {
                int value => value,
                Missing => -1
            });
        Assert.Equal("NestedStepTests.Read.Find", Assert.Single(calls));
    }

    private sealed class CallListener(List<string> calls) : StepListener
    {
        public override bool CanHandle(StepInfo step) => step.Location is not null;

        public override IDisposable Execute(StepInfo step)
        {
            calls.Add(step.Name);
            return EmptyScope;
        }
    }

    public sealed record Missing;

    internal sealed record Store(int Value);

    [Step]
    private sealed partial record Read(bool Exists)
    {
        private IStep<int> Execute() => new Find(Exists);

        [Step]
        private sealed partial record Find(bool Exists)
        {
            private async Task<Result<int>> Execute(Store store)
            {
                await Task.Yield();
                return Exists ? Ok(store.Value) : Error(new Missing());
            }
        }
    }
}
