using static Foam.Flow;

namespace Foam.Tests;

public sealed class StepBodyDispatchTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(8)]
    public async Task InvokeAsync_Should_PreserveValuesAndErrors_When_TheReturnFormCanOverlap(int arity)
    {
        // arrange
        var value = new object();
        var error = new object();

        // act
        var objects = await InvokeForms(arity, value, error);
        var units = await InvokeForms(arity, default(Unit), error);

        // assert
        AssertForms(objects, value, error);
        AssertForms(units, default, error);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(8)]
    public async Task InvokeAsync_Should_ReturnUnit_When_TheBodyReturnsNothing(int arity)
    {
        // arrange
        var calls = 0;

        // act
        var results = await InvokeActions(arity, () => calls++);

        // assert
        Assert.Equal(3, calls);
        Assert.All(results, result => Assert.Equal(default, result.Value));
    }

    [Fact]
    public async Task InvokeAsync_Should_WaitForTheResult_When_TheBodyHasNotCompleted()
    {
        // arrange
        var completion = new TaskCompletionSource<Result<Unit>>();
        var holder = Assert.IsType<StepBody<Unit>>(Step(() => completion.Task));
        var error = new object();

        // act
        var pending = holder.InvokeAsync();
        var completedEarly = pending.IsCompleted;
        completion.SetResult(Error(error));
        var result = await pending;

        // assert
        Assert.False(completedEarly);
        Assert.Same(error, result.Error.Value);
    }

    private static void AssertForms<T>(Result<T>[] results, T value, object error)
    {
        Assert.Equal(9, results.Length);
        Assert.All(results[..6], result => Assert.Equal(value, result.Value));
        Assert.All(results[6..], result => Assert.Same(error, result.Error.Value));
    }

    private static Task<Result<T>[]> InvokeForms<T>(int arity, T value, object error)
        => arity switch
        {
            0 => InvokeZero(value, Error(error)),
            1 => InvokeOne(value, Error(error)),
            _ => InvokeEight(value, Error(error))
        };

    private static Task<Result<Unit>[]> InvokeActions(int arity, Action action)
        => arity switch
        {
            0 => InvokeZero(action),
            1 => InvokeOne(action),
            _ => InvokeEight(action)
        };

    private static async Task<Result<T>[]> InvokeZero<T>(T value, Result<T> failure)
    {
        return
        [
            await Invoke(Step(() => value)),
            await Invoke(Step(() => Ok(value))),
            await Invoke(Step(() => Task.FromResult(value))),
            await Invoke(Step(() => Task.FromResult(Ok(value)))),
            await Invoke(Step(() => ValueTask.FromResult(value))),
            await Invoke(Step(() => ValueTask.FromResult(Ok(value)))),
            await Invoke(Step(() => failure)),
            await Invoke(Step(() => Task.FromResult(failure))),
            await Invoke(Step(() => ValueTask.FromResult(failure)))
        ];

        ValueTask<Result<T>> Invoke(IStep<T> step) => ((StepBody<T>)step).InvokeAsync();
    }

    private static async Task<Result<Unit>[]> InvokeZero(Action action)
    {
        return
        [
            await Invoke(Step(() => { action(); })),
            await Invoke(
                Step(() =>
                {
                    action();
                    return Task.CompletedTask;
                })),
            await Invoke(
                Step(() =>
                {
                    action();
                    return ValueTask.CompletedTask;
                }))
        ];

        ValueTask<Result<Unit>> Invoke(IStep<Unit> step) => ((StepBody<Unit>)step).InvokeAsync();
    }

    private static async Task<Result<T>[]> InvokeOne<T>(T value, Result<T> failure)
    {
        T Read(int s1)
        {
            Assert.Equal(1, s1 * 1);
            return value;
        }

        return
        [
            await Invoke(Step((int s1) => Read(s1))),
            await Invoke(Step((int s1) => Ok(Read(s1)))),
            await Invoke(Step((int s1) => Task.FromResult(Read(s1)))),
            await Invoke(Step((int s1) => Task.FromResult(Ok(Read(s1))))),
            await Invoke(Step((int s1) => ValueTask.FromResult(Read(s1)))),
            await Invoke(Step((int s1) => ValueTask.FromResult(Ok(Read(s1))))),
            await Invoke(Step((int _) => failure)),
            await Invoke(Step((int _) => Task.FromResult(failure))),
            await Invoke(Step((int _) => ValueTask.FromResult(failure)))
        ];

        ValueTask<Result<T>> Invoke(IStep<T> step) => ((StepBody<T>)step).InvokeAsync(1);
    }

    private static async Task<Result<Unit>[]> InvokeOne(Action action)
    {
        return
        [
            await Invoke(Step((int _) => { action(); })),
            await Invoke(
                Step(
                    (int _) =>
                    {
                        action();
                        return Task.CompletedTask;
                    })),
            await Invoke(
                Step(
                    (int _) =>
                    {
                        action();
                        return ValueTask.CompletedTask;
                    }))
        ];

        ValueTask<Result<Unit>> Invoke(IStep<Unit> step) => ((StepBody<Unit>)step).InvokeAsync(1);
    }

    private static async Task<Result<T>[]> InvokeEight<T>(T value, Result<T> failure)
    {
        T Read(int s1, int s2, int s3, int s4, int s5, int s6, int s7, int s8)
        {
            Assert.Equal(
                87654321,
                s1 * 1 + s2 * 10 + s3 * 100 + s4 * 1000 + s5 * 10000 + s6 * 100000 + s7 * 1000000 + s8 * 10000000);
            return value;
        }

        return
        [
            await Invoke(
                Step(
                    (int s1, int s2, int s3, int s4, int s5, int s6, int s7, int s8) =>
                        Read(s1, s2, s3, s4, s5, s6, s7, s8))),
            await Invoke(
                Step(
                    (int s1, int s2, int s3, int s4, int s5, int s6, int s7, int s8) =>
                        Ok(Read(s1, s2, s3, s4, s5, s6, s7, s8)))),
            await Invoke(
                Step(
                    (int s1, int s2, int s3, int s4, int s5, int s6, int s7, int s8) =>
                        Task.FromResult(Read(s1, s2, s3, s4, s5, s6, s7, s8)))),
            await Invoke(
                Step(
                    (int s1, int s2, int s3, int s4, int s5, int s6, int s7, int s8) =>
                        Task.FromResult(Ok(Read(s1, s2, s3, s4, s5, s6, s7, s8))))),
            await Invoke(
                Step(
                    (int s1, int s2, int s3, int s4, int s5, int s6, int s7, int s8) =>
                        ValueTask.FromResult(Read(s1, s2, s3, s4, s5, s6, s7, s8)))),
            await Invoke(
                Step(
                    (int s1, int s2, int s3, int s4, int s5, int s6, int s7, int s8) =>
                        ValueTask.FromResult(Ok(Read(s1, s2, s3, s4, s5, s6, s7, s8))))),
            await Invoke(Step((int _, int _, int _, int _, int _, int _, int _, int _) => failure)),
            await Invoke(Step((int _, int _, int _, int _, int _, int _, int _, int _) => Task.FromResult(failure))),
            await Invoke(
                Step((int _, int _, int _, int _, int _, int _, int _, int _) => ValueTask.FromResult(failure)))
        ];

        ValueTask<Result<T>> Invoke(IStep<T> step) => ((StepBody<T>)step).InvokeAsync(1, 2, 3, 4, 5, 6, 7, 8);
    }

    private static async Task<Result<Unit>[]> InvokeEight(Action action)
    {
        return
        [
            await Invoke(Step((int _, int _, int _, int _, int _, int _, int _, int _) => { action(); })),
            await Invoke(
                Step(
                    (int _, int _, int _, int _, int _, int _, int _, int _) =>
                    {
                        action();
                        return Task.CompletedTask;
                    })),
            await Invoke(
                Step(
                    (int _, int _, int _, int _, int _, int _, int _, int _) =>
                    {
                        action();
                        return ValueTask.CompletedTask;
                    }))
        ];

        ValueTask<Result<Unit>> Invoke(IStep<Unit> step) => ((StepBody<Unit>)step).InvokeAsync(1, 2, 3, 4, 5, 6, 7, 8);
    }
}
