using static Foam.Flow;

namespace Foam.Tests.Outcomes;

internal sealed record Missing(int Id);

internal sealed record Gone(int Id);

internal sealed record Taken;

internal sealed class Source : IServiceProvider
{
    public ValueTask<Result<int>> ReadAsync(int id)
        => ValueTask.FromResult<Result<int>>(
            id switch
            {
                0 => Error(new Missing(id)),
                1 => Error(new Taken()),
                _ => Ok(id)
            });

    public object? GetService(Type serviceType) => serviceType == typeof(Source) ? this : null;
}

internal static partial class Outcomes
{
    [Step]
    internal readonly partial record struct Read(int Id)
    {
        private async ValueTask<Result<int>> Execute(Source source)
        {
            var result = await source.ReadAsync(Id);
            if (result.IsOk)
            {
                return Ok(result.Value);
            }
            return result.Error.Value switch
            {
                Missing missing => Error(missing),
                Taken taken => Error(taken),
                _ => throw new InvalidOperationException()
            };
        }
    }
}

[Step]
internal sealed partial record Translated(int Id)
{
    private IStep<int> Execute()
        => Outcomes
            .Read(Id)
            .MapError(failure =>
                failure switch
                {
                    Missing missing => new Gone(missing.Id),
                    _ => failure
                }
            );
}

[Step]
internal sealed partial record Recovered(int Id)
{
    private IStep<int> Execute()
        => Outcomes
            .Read(Id)
            .OrElse(failure =>
                failure switch
                {
                    Missing missing => Outcomes.Read(missing.Id + 2),
                    _ => failure
                }
            );
}

public class OutcomeTests
{
    [Fact]
    public async Task MapError_Should_ReplaceOnlyTheSelectedCase_When_AServiceForwardsAnOutcome()
    {
        // arrange
        var context = StepRuntime.Default.CreateContext(new Source(), TestContext.Current.CancellationToken);

        // act
        var mapped = await context.InvokeAsync(new Translated(0));
        var other = await context.InvokeAsync(new Translated(1));
        var success = await context.InvokeAsync(new Translated(4));

        // assert
        Assert.Equal(new Gone(0), mapped.Error.Value);
        Assert.IsType<Taken>(other.Error.Value);
        Assert.Equal(4, success.Value);
    }

    [Fact]
    public async Task OrElse_Should_RetainReintroducedErrors_When_SecondLookupCanAlsoFail()
    {
        // arrange
        var context = StepRuntime.Default.CreateContext(new Source(), TestContext.Current.CancellationToken);

        // act
        var restored = await context.InvokeAsync(new Recovered(0));
        var other = await context.InvokeAsync(new Recovered(1));

        // assert
        Assert.Equal(2, restored.Value);
        Assert.IsType<Taken>(other.Error.Value);
    }

    [Fact]
    public void Fail_Should_PreserveTheSameError_When_TheSuccessTypeChanges()
    {
        // arrange
        var error = new Missing(7);
        var failure = Error(error);

        // act
        Result<int> number = failure;
        Result<string> text = failure;

        // assert
        Assert.Same(error, number.Error.Value);
        Assert.Same(error, text.Error.Value);
        Assert.Equal(typeof(Missing), text.Error.Type);
    }
}
