using static Foam.Flow;
using static Foam.Tests.WrapperResults.WrapperStepsExtensions;

namespace Foam.Tests.WrapperResults;

public sealed class WrapperReplacementTests
{
    [Fact]
    public async Task Replace_Should_ReturnAnyFailure_When_TheStepHasOpenErrors()
    {
        // arrange
        var replacement = FindRemoteName.Replace((_, _) => new(Error(new Translated())));
        var executor = new StepExecutor(new StepRuntime(replacement), new Journal());

        // act
        var result = await executor.ExecuteAsync(
            Transaction(new FindRemoteName()),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(new Translated(), result.Error.Value);
    }

    [Fact]
    public async Task ExecuteAsync_Should_RejectTheFailure_When_AReplacedWrapperReturnsAnErrorTheCompositionDoesNotKnow()
    {
        // arrange
        var replacement = WrapperSteps.Transaction<Unit>.Replace((_, _) => new(Error(new Translated())));
        var executor = new StepExecutor(new StepRuntime(replacement));

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await executor.ExecuteAsync(new AddRow("free"), TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Equal($"Unexpected failure '{typeof(Translated)}' in {typeof(AddRow)}.", error.Message);
    }
}
