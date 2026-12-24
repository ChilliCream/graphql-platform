using Foam.Resilience;
using static Foam.Flow;
using static Foam.Resilience.Schedule;

namespace Foam.Tests;

public sealed class ValidateTests
{
    [Fact]
    public async Task Validate_Should_ReturnTheValuesInWrittenOrder_When_TwoStepsSucceed()
    {
        // arrange
        var group = Validate(Ok(1), Ok("b"));

        // act
        var tuple = await Run(group);
        var mapped = await Run(group.Map((first, second) => $"{first}{second}"));
        var chained = await Run(group.Do((_, _) => Ok()).Then((first, second) => Ok($"{first}{second}")));

        // assert
        Assert.Equal((1, "b"), tuple.Value);
        Assert.Equal("1b", mapped.Value);
        Assert.Equal("1b", chained.Value);
    }

    [Fact]
    public async Task Validate_Should_ReturnTheValuesInWrittenOrder_When_ThreeStepsSucceed()
    {
        // arrange
        var group = Validate(Ok(1), Ok(2), Ok(3));

        // act
        var result = await Run(group);

        // assert
        Assert.Equal((1, 2, 3), result.Value);
    }

    [Fact]
    public async Task Validate_Should_ReturnTheValuesInWrittenOrder_When_FourStepsSucceed()
    {
        // arrange
        var group = Validate(Ok(1), Ok(2), Ok(3), Ok(4));

        // act
        var tuple = await Run(group);
        var mapped = await Run(group.Map((a, b, c, d) => $"{a}{b}{c}{d}"));
        var chained = await Run(group.Do((_, _, _, _) => Ok()).Then((a, b, c, d) => Ok($"{a}{b}{c}{d}")));

        // assert
        Assert.Equal((1, 2, 3, 4), tuple.Value);
        Assert.Equal("1234", mapped.Value);
        Assert.Equal("1234", chained.Value);
    }

    [Fact]
    public async Task Validate_Should_PassEveryValueInWrittenOrder_When_FiveStepsSucceed()
    {
        // arrange
        var group = Validate(Ok(1), Ok(2), Ok(3), Ok(4), Ok(5));
        var seen = "";

        // act
        var tuple = await Run(group);
        var mapped = await Run(group.Map((a, b, c, d, e) => $"{a}{b}{c}{d}{e}"));
        var chained = await Run(
            group.Do((a, b, c, d, e) => Ok(seen = $"{a}{b}{c}{d}{e}")).Then((a, b, c, d, e) => Ok($"{a}{b}{c}{d}{e}")));

        // assert
        Assert.Equal((1, 2, 3, 4, 5), tuple.Value);
        Assert.Equal("12345", mapped.Value);
        Assert.Equal("12345", seen);
        Assert.Equal("12345", chained.Value);
    }

    [Fact]
    public async Task Validate_Should_PassEveryValueInWrittenOrder_When_SixStepsSucceed()
    {
        // arrange
        var group = Validate(Ok(1), Ok(2), Ok(3), Ok(4), Ok(5), Ok(6));
        var seen = "";

        // act
        var tuple = await Run(group);
        var mapped = await Run(group.Map((a, b, c, d, e, f) => $"{a}{b}{c}{d}{e}{f}"));
        var chained = await Run(
            group
                .Do((a, b, c, d, e, f) => Ok(seen = $"{a}{b}{c}{d}{e}{f}"))
                .Then((a, b, c, d, e, f) => Ok($"{a}{b}{c}{d}{e}{f}")));

        // assert
        Assert.Equal((1, 2, 3, 4, 5, 6), tuple.Value);
        Assert.Equal("123456", mapped.Value);
        Assert.Equal("123456", seen);
        Assert.Equal("123456", chained.Value);
    }

    [Fact]
    public async Task Validate_Should_PassEveryValueInWrittenOrder_When_SevenStepsSucceed()
    {
        // arrange
        var group = Validate(Ok(1), Ok(2), Ok(3), Ok(4), Ok(5), Ok(6), Ok(7));
        var seen = "";

        // act
        var tuple = await Run(group);
        var mapped = await Run(group.Map((a, b, c, d, e, f, g) => $"{a}{b}{c}{d}{e}{f}{g}"));
        var chained = await Run(
            group
                .Do((a, b, c, d, e, f, g) => Ok(seen = $"{a}{b}{c}{d}{e}{f}{g}"))
                .Then((a, b, c, d, e, f, g) => Ok($"{a}{b}{c}{d}{e}{f}{g}")));

        // assert
        Assert.Equal((1, 2, 3, 4, 5, 6, 7), tuple.Value);
        Assert.Equal("1234567", mapped.Value);
        Assert.Equal("1234567", seen);
        Assert.Equal("1234567", chained.Value);
    }

    [Fact]
    public async Task Validate_Should_PassEveryValueInWrittenOrder_When_EightStepsSucceed()
    {
        // arrange
        var group = Validate(Ok(1), Ok(2), Ok(3), Ok(4), Ok(5), Ok(6), Ok(7), Ok(8));
        var seen = "";

        // act
        var tuple = await Run(group);
        var mapped = await Run(group.Map((a, b, c, d, e, f, g, h) => $"{a}{b}{c}{d}{e}{f}{g}{h}"));
        var chained = await Run(
            group
                .Do((a, b, c, d, e, f, g, h) => Ok(seen = $"{a}{b}{c}{d}{e}{f}{g}{h}"))
                .Then((a, b, c, d, e, f, g, h) => Ok($"{a}{b}{c}{d}{e}{f}{g}{h}")));

        // assert
        Assert.Equal((1, 2, 3, 4, 5, 6, 7, 8), tuple.Value);
        Assert.Equal("12345678", mapped.Value);
        Assert.Equal("12345678", seen);
        Assert.Equal("12345678", chained.Value);
    }

    [Fact]
    public async Task Validate_Should_RunEveryStepAndKeepTheWrittenOrder_When_SeveralStepsFail()
    {
        // arrange
        var log = new List<int>();
        var group = Validate(
            Logged(1, Error(new Weak(1))),
            Logged(2, Ok(2)),
            Logged(3, Error(new Mail("x"))),
            Logged(4, Ok(4)),
            Logged(5, Ok(5)),
            Logged(6, Ok(6)),
            Logged(7, Ok(7)),
            Logged(8, Error(new Weak(8))));

        // act
        var result = await Run(group);

        // assert
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], log);
        Assert.Equal(typeof(ValidationFailed), result.Error.Type);
        Assert.Equal(
            [new Weak(1), new Mail("x"), new Weak(8)],
            Assert.IsType<ValidationFailed>(result.Error.Value).Errors);

        Leaf<int> Logged(int index, Result<int> outcome)
            => new(_ =>
            {
                log.Add(index);
                return new(outcome);
            });
    }

    [Fact]
    public async Task Validate_Should_ReturnOneError_When_OneStepFails()
    {
        // arrange
        var group = Validate(Ok(1), Failing(new Weak(2)));

        // act
        var result = await Run(group);

        // assert
        Assert.Equal(new ValidationFailed([new Weak(2)]), result.Error.Value);
    }

    [Fact]
    public async Task Validate_Should_SkipTheContinuation_When_AStepFails()
    {
        // arrange
        var continued = false;
        var group = Validate(Failing(new Weak(1)), Ok(2)).Then((_, _) => Ok(continued = true));

        // act
        var result = await Run(group);

        // assert
        Assert.False(result.IsOk);
        Assert.False(continued);
    }

    [Fact]
    public async Task Validate_Should_FlattenTheErrors_When_AStepFailsWithValidationFailed()
    {
        // arrange
        var nested = Validate(Failing(new Weak(2)), Failing(new Weak(3)));
        var leaf = Failing(new ValidationFailed([new Mail("a"), new Mail("b")]));
        var group = Validate(Failing(new Weak(1)), nested, leaf, Failing(new Weak(4)));

        // act
        var result = await Run(group);

        // assert
        Assert.Equal(
            new ValidationFailed([new Weak(1), new Weak(2), new Weak(3), new Mail("a"), new Mail("b"), new Weak(4)]),
            result.Error.Value);
    }

    [Fact]
    public async Task Validate_Should_KeepOneEntry_When_ANestedGroupIsMappedToAnotherError()
    {
        // arrange
        var address = Validate(Failing(new Weak(2)), Failing(new Weak(3)))
            .MapError(error =>
                error switch
                {
                    ValidationFailed failed => new AddressInvalid(failed),
                    _ => error
                }
            );
        var group = Validate(Failing(new Weak(1)), address);

        // act
        var result = await Run(group);

        // assert
        Assert.Equal(
            new ValidationFailed([new Weak(1), new AddressInvalid(new ValidationFailed([new Weak(2), new Weak(3)]))]),
            result.Error.Value);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Validate_Should_EndAtOnce_When_AStepThrowsAfterAFailure(bool suspends)
    {
        // arrange
        var fault = new InvalidOperationException("fault");
        var later = 0;
        var throwing = new Leaf<int>(async _ =>
        {
            if (suspends)
            {
                await Task.Yield();
            }

            throw fault;
        });
        var group = Validate(Failing(new Weak(1)), throwing, new Leaf<int>(_ => new(Ok(++later))));

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => Run(group).AsTask());

        // assert
        Assert.Same(fault, error);
        Assert.Equal(0, later);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Validate_Should_NotStartLaterSteps_When_TheRunIsCanceledAfterAFailure(bool suspends)
    {
        // arrange
        using var source = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var later = 0;
        var canceling = new Leaf<int>(async _ =>
        {
            if (suspends)
            {
                await Task.Yield();
            }

            await source.CancelAsync();
            return Ok(2);
        });
        var group = Validate(Failing(new Weak(1)), canceling, new Leaf<int>(_ => new(Ok(++later))));

        // act
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TestExecutor.ExecuteAsync(group, cancellationToken: source.Token).AsTask()
        );

        // assert
        Assert.Equal(source.Token, error.CancellationToken);
        Assert.Equal(0, later);
    }

    [Fact]
    public async Task Validate_Should_CollectValuesAndErrors_When_StepsSuspend()
    {
        // arrange
        var succeeding = Validate(Suspending(Ok(1)), Suspending(Ok(2)));
        var failing = Validate(Suspending(Error(new Weak(1))), Suspending(Ok(2)), Suspending(Error(new Weak(3))));

        // act
        var values = await Run(succeeding);
        var errors = await Run(failing);

        // assert
        Assert.Equal((1, 2), values.Value);
        Assert.Equal(new ValidationFailed([new Weak(1), new Weak(3)]), errors.Error.Value);

        static Leaf<int> Suspending(Result<int> outcome)
            => new(async _ =>
            {
                await Task.Yield();
                return outcome;
            });
    }

    [Fact]
    public async Task Retry_Should_RunTheGroupAgain_When_ItRetriesOnValidationFailed()
    {
        // arrange
        var attempts = 0;
        var flaky = new Leaf<int>(_ => new(++attempts == 1 ? Error(new Weak(attempts)) : Ok(attempts)));
        var group = Validate(flaky, Ok("b")).Retry(On<ValidationFailed>(Recurs(2)));

        // act
        var result = await Run(group);

        // assert
        Assert.Equal((2, "b"), result.Value);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public void Validate_Should_Throw_When_AStepIsNull()
    {
        // arrange
        var step = Ok(1);

        // act & assert
        AssertNull("first", () => Validate(default(IStep<int>)!, step));
        AssertNull("second", () => Validate(step, default(IStep<int>)!));
        AssertNull("third", () => Validate(step, step, default(IStep<int>)!));
        AssertNull("fourth", () => Validate(step, step, step, default(IStep<int>)!));
        AssertNull("fifth", () => Validate(step, step, step, step, default(IStep<int>)!));
        AssertNull("sixth", () => Validate(step, step, step, step, step, default(IStep<int>)!));
        AssertNull("seventh", () => Validate(step, step, step, step, step, step, default(IStep<int>)!));
        AssertNull("eighth", () => Validate(step, step, step, step, step, step, step, default(IStep<int>)!));

        static void AssertNull(string parameter, Func<object> create)
            => Assert.Equal(parameter, Assert.Throws<ArgumentNullException>(create).ParamName);
    }

    private static ValueTask<Result<T>> Run<T>(IStep<T> step)
        => TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

    private static Leaf<int> Failing<TError>(TError error) where TError : notnull => new(_ => new(Error(error)));

    private sealed record Weak(int Index);

    private sealed record Mail(string Value);

    private sealed record AddressInvalid(ValidationFailed Cause);

    private sealed record Leaf<T>(Func<StepContext, ValueTask<Result<T>>> Body) : IStep<T>
    {
        private static readonly Plan<Leaf<T>, T> s_plan = new(
            PlanNode.LeafAsync<Leaf<T>, T>(static (ref step, context) => step.Body(context), CallContract.Empty, []));

        IPlan<T> IStep<T>.Plan => s_plan;
    }
}
