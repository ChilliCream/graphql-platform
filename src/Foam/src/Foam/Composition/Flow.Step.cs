using System.Runtime.CompilerServices;

namespace Foam;

public static partial class Flow
{
    /// <summary>
    /// Makes the body of a private method of a composition a step. The parameters of the method
    /// are the inputs of the step, and the parameters of the lambda are its services.
    /// </summary>
    [OverloadResolutionPriority(-2)]
    public static IStep<T> Step<T>(Func<T> body)
        => new StepBody<T>(body, ValueTask<Result<T>> () => new(new Result<T>(body())));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<T>(Func<Result<T>> body)
        => new StepBody<T>(body, ValueTask<Result<T>> () => new(body()));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-2)]
    public static IStep<Unit> Step(Action body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> () =>
            {
                body();
                return new(Ok());
            });

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<T>(Func<Task<T>> body)
        => new StepBody<T>(body, ValueTask<Result<T>> () => AwaitStepValue<T>(new(body())));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<T>(Func<Task<Result<T>>> body)
        => new StepBody<T>(body, ValueTask<Result<T>> () => new(body()));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<Unit> Step(Func<Task> body)
        => new StepBody<Unit>(body, ValueTask<Result<Unit>> () => AwaitStepUnit(new(body())));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<T> Step<T>(Func<ValueTask<T>> body)
        => new StepBody<T>(body, ValueTask<Result<T>> () => AwaitStepValue(body()));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<T> Step<T>(Func<ValueTask<Result<T>>> body) => new StepBody<T>(body);

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<Unit> Step(Func<ValueTask> body)
        => new StepBody<Unit>(body, ValueTask<Result<Unit>> () => AwaitStepUnit(body()));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-2)]
    public static IStep<T> Step<TService1, T>(Func<TService1, T> body)
        => new StepBody<T>(body, ValueTask<Result<T>> (TService1 s1) => new(new Result<T>(body(s1))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, T>(Func<TService1, Result<T>> body)
        => new StepBody<T>(body, ValueTask<Result<T>> (TService1 s1) => new(body(s1)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-2)]
    public static IStep<Unit> Step<TService1>(Action<TService1> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (TService1 s1) =>
            {
                body(s1);
                return new(Ok());
            });

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, T>(Func<TService1, Task<T>> body)
        => new StepBody<T>(body, ValueTask<Result<T>> (TService1 s1) => AwaitStepValue<T>(new(body(s1))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, T>(Func<TService1, Task<Result<T>>> body)
        => new StepBody<T>(body, ValueTask<Result<T>> (TService1 s1) => new(body(s1)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<Unit> Step<TService1>(Func<TService1, Task> body)
        => new StepBody<Unit>(body, ValueTask<Result<Unit>> (TService1 s1) => AwaitStepUnit(new(body(s1))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<T> Step<TService1, T>(Func<TService1, ValueTask<T>> body)
        => new StepBody<T>(body, ValueTask<Result<T>> (TService1 s1) => AwaitStepValue(body(s1)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<T> Step<TService1, T>(Func<TService1, ValueTask<Result<T>>> body) => new StepBody<T>(body);

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<Unit> Step<TService1>(Func<TService1, ValueTask> body)
        => new StepBody<Unit>(body, ValueTask<Result<Unit>> (TService1 s1) => AwaitStepUnit(body(s1)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-2)]
    public static IStep<T> Step<TService1, TService2, T>(Func<TService1, TService2, T> body)
        => new StepBody<T>(body, ValueTask<Result<T>> (TService1 s1, TService2 s2) => new(new Result<T>(body(s1, s2))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, TService2, T>(Func<TService1, TService2, Result<T>> body)
        => new StepBody<T>(body, ValueTask<Result<T>> (TService1 s1, TService2 s2) => new(body(s1, s2)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-2)]
    public static IStep<Unit> Step<TService1, TService2>(Action<TService1, TService2> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (TService1 s1, TService2 s2) =>
            {
                body(s1, s2);
                return new(Ok());
            });

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, TService2, T>(Func<TService1, TService2, Task<T>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2) => AwaitStepValue<T>(new(body(s1, s2))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, TService2, T>(Func<TService1, TService2, Task<Result<T>>> body)
        => new StepBody<T>(body, ValueTask<Result<T>> (TService1 s1, TService2 s2) => new(body(s1, s2)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<Unit> Step<TService1, TService2>(Func<TService1, TService2, Task> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (TService1 s1, TService2 s2) => AwaitStepUnit(new(body(s1, s2))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<T> Step<TService1, TService2, T>(Func<TService1, TService2, ValueTask<T>> body)
        => new StepBody<T>(body, ValueTask<Result<T>> (TService1 s1, TService2 s2) => AwaitStepValue(body(s1, s2)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<T> Step<TService1, TService2, T>(Func<TService1, TService2, ValueTask<Result<T>>> body)
        => new StepBody<T>(body);

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<Unit> Step<TService1, TService2>(Func<TService1, TService2, ValueTask> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (TService1 s1, TService2 s2) => AwaitStepUnit(body(s1, s2)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-2)]
    public static IStep<T> Step<TService1, TService2, TService3, T>(Func<TService1, TService2, TService3, T> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3) => new(new Result<T>(body(s1, s2, s3))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, TService2, TService3, T>(
        Func<TService1, TService2, TService3, Result<T>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3) => new(body(s1, s2, s3)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-2)]
    public static IStep<Unit> Step<TService1, TService2, TService3>(Action<TService1, TService2, TService3> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (TService1 s1, TService2 s2, TService3 s3) =>
            {
                body(s1, s2, s3);
                return new(Ok());
            });

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, TService2, TService3, T>(Func<TService1, TService2, TService3, Task<T>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3) =>
                AwaitStepValue<T>(new(body(s1, s2, s3))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, TService2, TService3, T>(
        Func<TService1, TService2, TService3, Task<Result<T>>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3) => new(body(s1, s2, s3)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<Unit> Step<TService1, TService2, TService3>(Func<TService1, TService2, TService3, Task> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (TService1 s1, TService2 s2, TService3 s3) => AwaitStepUnit(new(body(s1, s2, s3))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<T> Step<TService1, TService2, TService3, T>(
        Func<TService1, TService2, TService3, ValueTask<T>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3) => AwaitStepValue(body(s1, s2, s3)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<T> Step<TService1, TService2, TService3, T>(
        Func<TService1, TService2, TService3, ValueTask<Result<T>>> body)
        => new StepBody<T>(body);

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<Unit> Step<TService1, TService2, TService3>(
        Func<TService1, TService2, TService3, ValueTask> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (TService1 s1, TService2 s2, TService3 s3) => AwaitStepUnit(body(s1, s2, s3)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-2)]
    public static IStep<T> Step<TService1, TService2, TService3, TService4, T>(
        Func<TService1, TService2, TService3, TService4, T> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4) =>
                new(new Result<T>(body(s1, s2, s3, s4))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, TService2, TService3, TService4, T>(
        Func<TService1, TService2, TService3, TService4, Result<T>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4) => new(body(s1, s2, s3, s4)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-2)]
    public static IStep<Unit> Step<TService1, TService2, TService3, TService4>(
        Action<TService1, TService2, TService3, TService4> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4) =>
            {
                body(s1, s2, s3, s4);
                return new(Ok());
            });

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, TService2, TService3, TService4, T>(
        Func<TService1, TService2, TService3, TService4, Task<T>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4) =>
                AwaitStepValue<T>(new(body(s1, s2, s3, s4))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, TService2, TService3, TService4, T>(
        Func<TService1, TService2, TService3, TService4, Task<Result<T>>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4) => new(body(s1, s2, s3, s4)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<Unit> Step<TService1, TService2, TService3, TService4>(
        Func<TService1, TService2, TService3, TService4, Task> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4) =>
                AwaitStepUnit(new(body(s1, s2, s3, s4))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<T> Step<TService1, TService2, TService3, TService4, T>(
        Func<TService1, TService2, TService3, TService4, ValueTask<T>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4) =>
                AwaitStepValue(body(s1, s2, s3, s4)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<T> Step<TService1, TService2, TService3, TService4, T>(
        Func<TService1, TService2, TService3, TService4, ValueTask<Result<T>>> body)
        => new StepBody<T>(body);

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<Unit> Step<TService1, TService2, TService3, TService4>(
        Func<TService1, TService2, TService3, TService4, ValueTask> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4) =>
                AwaitStepUnit(body(s1, s2, s3, s4)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-2)]
    public static IStep<T> Step<TService1, TService2, TService3, TService4, TService5, T>(
        Func<TService1, TService2, TService3, TService4, TService5, T> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4, TService5 s5) =>
                new(new Result<T>(body(s1, s2, s3, s4, s5))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, TService2, TService3, TService4, TService5, T>(
        Func<TService1, TService2, TService3, TService4, TService5, Result<T>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4, TService5 s5) =>
                new(body(s1, s2, s3, s4, s5)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-2)]
    public static IStep<Unit> Step<TService1, TService2, TService3, TService4, TService5>(
        Action<TService1, TService2, TService3, TService4, TService5> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4, TService5 s5) =>
            {
                body(s1, s2, s3, s4, s5);
                return new(Ok());
            });

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, TService2, TService3, TService4, TService5, T>(
        Func<TService1, TService2, TService3, TService4, TService5, Task<T>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4, TService5 s5) =>
                AwaitStepValue<T>(new(body(s1, s2, s3, s4, s5))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, TService2, TService3, TService4, TService5, T>(
        Func<TService1, TService2, TService3, TService4, TService5, Task<Result<T>>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4, TService5 s5) =>
                new(body(s1, s2, s3, s4, s5)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<Unit> Step<TService1, TService2, TService3, TService4, TService5>(
        Func<TService1, TService2, TService3, TService4, TService5, Task> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4, TService5 s5) =>
                AwaitStepUnit(new(body(s1, s2, s3, s4, s5))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<T> Step<TService1, TService2, TService3, TService4, TService5, T>(
        Func<TService1, TService2, TService3, TService4, TService5, ValueTask<T>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4, TService5 s5) =>
                AwaitStepValue(body(s1, s2, s3, s4, s5)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<T> Step<TService1, TService2, TService3, TService4, TService5, T>(
        Func<TService1, TService2, TService3, TService4, TService5, ValueTask<Result<T>>> body)
        => new StepBody<T>(body);

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<Unit> Step<TService1, TService2, TService3, TService4, TService5>(
        Func<TService1, TService2, TService3, TService4, TService5, ValueTask> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4, TService5 s5) =>
                AwaitStepUnit(body(s1, s2, s3, s4, s5)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-2)]
    public static IStep<T> Step<TService1, TService2, TService3, TService4, TService5, TService6, T>(
        Func<TService1, TService2, TService3, TService4, TService5, TService6, T> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4, TService5 s5, TService6 s6) =>
                new(new Result<T>(body(s1, s2, s3, s4, s5, s6))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, TService2, TService3, TService4, TService5, TService6, T>(
        Func<TService1, TService2, TService3, TService4, TService5, TService6, Result<T>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4, TService5 s5, TService6 s6) =>
                new(body(s1, s2, s3, s4, s5, s6)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-2)]
    public static IStep<Unit> Step<TService1, TService2, TService3, TService4, TService5, TService6>(
        Action<TService1, TService2, TService3, TService4, TService5, TService6> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (
                TService1 s1,
                TService2 s2,
                TService3 s3,
                TService4 s4,
                TService5 s5,
                TService6 s6) =>
            {
                body(s1, s2, s3, s4, s5, s6);
                return new(Ok());
            });

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, TService2, TService3, TService4, TService5, TService6, T>(
        Func<TService1, TService2, TService3, TService4, TService5, TService6, Task<T>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4, TService5 s5, TService6 s6) =>
                AwaitStepValue<T>(new(body(s1, s2, s3, s4, s5, s6))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, TService2, TService3, TService4, TService5, TService6, T>(
        Func<TService1, TService2, TService3, TService4, TService5, TService6, Task<Result<T>>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4, TService5 s5, TService6 s6) =>
                new(body(s1, s2, s3, s4, s5, s6)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<Unit> Step<TService1, TService2, TService3, TService4, TService5, TService6>(
        Func<TService1, TService2, TService3, TService4, TService5, TService6, Task> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (
                TService1 s1,
                TService2 s2,
                TService3 s3,
                TService4 s4,
                TService5 s5,
                TService6 s6) => AwaitStepUnit(new(body(s1, s2, s3, s4, s5, s6))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<T> Step<TService1, TService2, TService3, TService4, TService5, TService6, T>(
        Func<TService1, TService2, TService3, TService4, TService5, TService6, ValueTask<T>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (TService1 s1, TService2 s2, TService3 s3, TService4 s4, TService5 s5, TService6 s6) =>
                AwaitStepValue(body(s1, s2, s3, s4, s5, s6)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<T> Step<TService1, TService2, TService3, TService4, TService5, TService6, T>(
        Func<TService1, TService2, TService3, TService4, TService5, TService6, ValueTask<Result<T>>> body)
        => new StepBody<T>(body);

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<Unit> Step<TService1, TService2, TService3, TService4, TService5, TService6>(
        Func<TService1, TService2, TService3, TService4, TService5, TService6, ValueTask> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (
                TService1 s1,
                TService2 s2,
                TService3 s3,
                TService4 s4,
                TService5 s5,
                TService6 s6) => AwaitStepUnit(body(s1, s2, s3, s4, s5, s6)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-2)]
    public static IStep<T> Step<TService1, TService2, TService3, TService4, TService5, TService6, TService7, T>(
        Func<TService1, TService2, TService3, TService4, TService5, TService6, TService7, T> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (
                TService1 s1,
                TService2 s2,
                TService3 s3,
                TService4 s4,
                TService5 s5,
                TService6 s6,
                TService7 s7) => new(new Result<T>(body(s1, s2, s3, s4, s5, s6, s7))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, TService2, TService3, TService4, TService5, TService6, TService7, T>(
        Func<TService1, TService2, TService3, TService4, TService5, TService6, TService7, Result<T>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (
                TService1 s1,
                TService2 s2,
                TService3 s3,
                TService4 s4,
                TService5 s5,
                TService6 s6,
                TService7 s7) => new(body(s1, s2, s3, s4, s5, s6, s7)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-2)]
    public static IStep<Unit> Step<TService1, TService2, TService3, TService4, TService5, TService6, TService7>(
        Action<TService1, TService2, TService3, TService4, TService5, TService6, TService7> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (
                TService1 s1,
                TService2 s2,
                TService3 s3,
                TService4 s4,
                TService5 s5,
                TService6 s6,
                TService7 s7) =>
            {
                body(s1, s2, s3, s4, s5, s6, s7);
                return new(Ok());
            });

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, TService2, TService3, TService4, TService5, TService6, TService7, T>(
        Func<TService1, TService2, TService3, TService4, TService5, TService6, TService7, Task<T>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (
                TService1 s1,
                TService2 s2,
                TService3 s3,
                TService4 s4,
                TService5 s5,
                TService6 s6,
                TService7 s7) => AwaitStepValue<T>(new(body(s1, s2, s3, s4, s5, s6, s7))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<TService1, TService2, TService3, TService4, TService5, TService6, TService7, T>(
        Func<TService1, TService2, TService3, TService4, TService5, TService6, TService7, Task<Result<T>>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (
                TService1 s1,
                TService2 s2,
                TService3 s3,
                TService4 s4,
                TService5 s5,
                TService6 s6,
                TService7 s7) => new(body(s1, s2, s3, s4, s5, s6, s7)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<Unit> Step<TService1, TService2, TService3, TService4, TService5, TService6, TService7>(
        Func<TService1, TService2, TService3, TService4, TService5, TService6, TService7, Task> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (
                TService1 s1,
                TService2 s2,
                TService3 s3,
                TService4 s4,
                TService5 s5,
                TService6 s6,
                TService7 s7) => AwaitStepUnit(new(body(s1, s2, s3, s4, s5, s6, s7))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<T> Step<TService1, TService2, TService3, TService4, TService5, TService6, TService7, T>(
        Func<TService1, TService2, TService3, TService4, TService5, TService6, TService7, ValueTask<T>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (
                TService1 s1,
                TService2 s2,
                TService3 s3,
                TService4 s4,
                TService5 s5,
                TService6 s6,
                TService7 s7) => AwaitStepValue(body(s1, s2, s3, s4, s5, s6, s7)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<T> Step<TService1, TService2, TService3, TService4, TService5, TService6, TService7, T>(
        Func<TService1, TService2, TService3, TService4, TService5, TService6, TService7, ValueTask<Result<T>>> body)
        => new StepBody<T>(body);

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<Unit> Step<TService1, TService2, TService3, TService4, TService5, TService6, TService7>(
        Func<TService1, TService2, TService3, TService4, TService5, TService6, TService7, ValueTask> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (
                TService1 s1,
                TService2 s2,
                TService3 s3,
                TService4 s4,
                TService5 s5,
                TService6 s6,
                TService7 s7) => AwaitStepUnit(body(s1, s2, s3, s4, s5, s6, s7)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-2)]
    public static IStep<T> Step<
        TService1,
        TService2,
        TService3,
        TService4,
        TService5,
        TService6,
        TService7,
        TService8,
        T>(Func<TService1, TService2, TService3, TService4, TService5, TService6, TService7, TService8, T> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (
                TService1 s1,
                TService2 s2,
                TService3 s3,
                TService4 s4,
                TService5 s5,
                TService6 s6,
                TService7 s7,
                TService8 s8) => new(new Result<T>(body(s1, s2, s3, s4, s5, s6, s7, s8))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<
        TService1,
        TService2,
        TService3,
        TService4,
        TService5,
        TService6,
        TService7,
        TService8,
        T>(Func<TService1, TService2, TService3, TService4, TService5, TService6, TService7, TService8, Result<T>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (
                TService1 s1,
                TService2 s2,
                TService3 s3,
                TService4 s4,
                TService5 s5,
                TService6 s6,
                TService7 s7,
                TService8 s8) => new(body(s1, s2, s3, s4, s5, s6, s7, s8)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-2)]
    public static IStep<Unit> Step<
        TService1,
        TService2,
        TService3,
        TService4,
        TService5,
        TService6,
        TService7,
        TService8>(Action<TService1, TService2, TService3, TService4, TService5, TService6, TService7, TService8> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (
                TService1 s1,
                TService2 s2,
                TService3 s3,
                TService4 s4,
                TService5 s5,
                TService6 s6,
                TService7 s7,
                TService8 s8) =>
            {
                body(s1, s2, s3, s4, s5, s6, s7, s8);
                return new(Ok());
            });

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<
        TService1,
        TService2,
        TService3,
        TService4,
        TService5,
        TService6,
        TService7,
        TService8,
        T>(Func<TService1, TService2, TService3, TService4, TService5, TService6, TService7, TService8, Task<T>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (
                TService1 s1,
                TService2 s2,
                TService3 s3,
                TService4 s4,
                TService5 s5,
                TService6 s6,
                TService7 s7,
                TService8 s8) => AwaitStepValue<T>(new(body(s1, s2, s3, s4, s5, s6, s7, s8))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<T> Step<
        TService1,
        TService2,
        TService3,
        TService4,
        TService5,
        TService6,
        TService7,
        TService8,
        T>(
        Func<
            TService1,
            TService2,
            TService3,
            TService4,
            TService5,
            TService6,
            TService7,
            TService8,
            Task<Result<T>>
        > body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (
                TService1 s1,
                TService2 s2,
                TService3 s3,
                TService4 s4,
                TService5 s5,
                TService6 s6,
                TService7 s7,
                TService8 s8) => new(body(s1, s2, s3, s4, s5, s6, s7, s8)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    public static IStep<Unit> Step<
        TService1,
        TService2,
        TService3,
        TService4,
        TService5,
        TService6,
        TService7,
        TService8>(
        Func<TService1, TService2, TService3, TService4, TService5, TService6, TService7, TService8, Task> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (
                TService1 s1,
                TService2 s2,
                TService3 s3,
                TService4 s4,
                TService5 s5,
                TService6 s6,
                TService7 s7,
                TService8 s8) => AwaitStepUnit(new(body(s1, s2, s3, s4, s5, s6, s7, s8))));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<T> Step<
        TService1,
        TService2,
        TService3,
        TService4,
        TService5,
        TService6,
        TService7,
        TService8,
        T>(
        Func<TService1, TService2, TService3, TService4, TService5, TService6, TService7, TService8, ValueTask<T>> body)
        => new StepBody<T>(
            body,
            ValueTask<Result<T>> (
                TService1 s1,
                TService2 s2,
                TService3 s3,
                TService4 s4,
                TService5 s5,
                TService6 s6,
                TService7 s7,
                TService8 s8) => AwaitStepValue(body(s1, s2, s3, s4, s5, s6, s7, s8)));

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<T> Step<
        TService1,
        TService2,
        TService3,
        TService4,
        TService5,
        TService6,
        TService7,
        TService8,
        T>(
        Func<
            TService1,
            TService2,
            TService3,
            TService4,
            TService5,
            TService6,
            TService7,
            TService8,
            ValueTask<Result<T>>
        > body)
        => new StepBody<T>(body);

    /// <inheritdoc cref="Step{T}(Func{T})"/>
    [OverloadResolutionPriority(-1)]
    public static IStep<Unit> Step<
        TService1,
        TService2,
        TService3,
        TService4,
        TService5,
        TService6,
        TService7,
        TService8>(
        Func<TService1, TService2, TService3, TService4, TService5, TService6, TService7, TService8, ValueTask> body)
        => new StepBody<Unit>(
            body,
            ValueTask<Result<Unit>> (
                TService1 s1,
                TService2 s2,
                TService3 s3,
                TService4 s4,
                TService5 s5,
                TService6 s6,
                TService7 s7,
                TService8 s8) => AwaitStepUnit(body(s1, s2, s3, s4, s5, s6, s7, s8)));

    private static async ValueTask<Result<T>> AwaitStepValue<T>(ValueTask<T> value)
        => new(await value.ConfigureAwait(false));

    private static async ValueTask<Result<Unit>> AwaitStepUnit(ValueTask task)
    {
        await task.ConfigureAwait(false);
        return Ok();
    }
}
