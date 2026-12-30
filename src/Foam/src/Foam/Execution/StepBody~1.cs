using System.ComponentModel;

namespace Foam;

/// <summary>
/// Holds the body of a private step until its composition binds it to a plan.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class StepBody<T> : IStep<T>
{
    private readonly Delegate _body;

    internal StepBody(Delegate body, Delegate? invoke = null)
    {
        ArgumentNullException.ThrowIfNull(body);

        _body = invoke ?? body;
    }

    IPlan<T> IStep<T>.Plan => throw ThrowHelper.StepOutsideComposition();

    ValueTask<Result<T>> IStep<T>.RunAsync(StepContext context) => throw ThrowHelper.StepOutsideComposition();

    /// <summary>
    /// Invokes the body.
    /// </summary>
    public ValueTask<Result<T>> InvokeAsync() => ((Func<ValueTask<Result<T>>>)_body)();

    /// <summary>
    /// Invokes the body with the resolved services.
    /// </summary>
    public ValueTask<Result<T>> InvokeAsync<TService1>(TService1 service1)
        => ((Func<TService1, ValueTask<Result<T>>>)_body)(service1);

    /// <summary>
    /// Invokes the body with the resolved services.
    /// </summary>
    public ValueTask<Result<T>> InvokeAsync<TService1, TService2>(TService1 service1, TService2 service2)
        => ((Func<TService1, TService2, ValueTask<Result<T>>>)_body)(service1, service2);

    /// <summary>
    /// Invokes the body with the resolved services.
    /// </summary>
    public ValueTask<Result<T>> InvokeAsync<TService1, TService2, TService3>(
        TService1 service1,
        TService2 service2,
        TService3 service3)
        => ((Func<TService1, TService2, TService3, ValueTask<Result<T>>>)_body)(service1, service2, service3);

    /// <summary>
    /// Invokes the body with the resolved services.
    /// </summary>
    public ValueTask<Result<T>> InvokeAsync<TService1, TService2, TService3, TService4>(
        TService1 service1,
        TService2 service2,
        TService3 service3,
        TService4 service4)
        => ((Func<TService1, TService2, TService3, TService4, ValueTask<Result<T>>>)_body)(
            service1,
            service2,
            service3,
            service4);

    /// <summary>
    /// Invokes the body with the resolved services.
    /// </summary>
    public ValueTask<Result<T>> InvokeAsync<TService1, TService2, TService3, TService4, TService5>(
        TService1 service1,
        TService2 service2,
        TService3 service3,
        TService4 service4,
        TService5 service5)
        => ((Func<TService1, TService2, TService3, TService4, TService5, ValueTask<Result<T>>>)_body)(
            service1,
            service2,
            service3,
            service4,
            service5);

    /// <summary>
    /// Invokes the body with the resolved services.
    /// </summary>
    public ValueTask<Result<T>> InvokeAsync<TService1, TService2, TService3, TService4, TService5, TService6>(
        TService1 service1,
        TService2 service2,
        TService3 service3,
        TService4 service4,
        TService5 service5,
        TService6 service6)
        => ((Func<TService1, TService2, TService3, TService4, TService5, TService6, ValueTask<Result<T>>>)_body)(
            service1,
            service2,
            service3,
            service4,
            service5,
            service6);

    /// <summary>
    /// Invokes the body with the resolved services.
    /// </summary>
    public ValueTask<Result<T>> InvokeAsync<
        TService1,
        TService2,
        TService3,
        TService4,
        TService5,
        TService6,
        TService7>(
        TService1 service1,
        TService2 service2,
        TService3 service3,
        TService4 service4,
        TService5 service5,
        TService6 service6,
        TService7 service7)
        => (
            (Func<TService1, TService2, TService3, TService4, TService5, TService6, TService7, ValueTask<Result<T>>>)
                _body)(service1, service2, service3, service4, service5, service6, service7);

    /// <summary>
    /// Invokes the body with the resolved services.
    /// </summary>
    public ValueTask<Result<T>> InvokeAsync<
        TService1,
        TService2,
        TService3,
        TService4,
        TService5,
        TService6,
        TService7,
        TService8>(
        TService1 service1,
        TService2 service2,
        TService3 service3,
        TService4 service4,
        TService5 service5,
        TService6 service6,
        TService7 service7,
        TService8 service8)
        => (
            (Func<
                TService1,
                TService2,
                TService3,
                TService4,
                TService5,
                TService6,
                TService7,
                TService8,
                ValueTask<Result<T>>
            >)
                _body)(service1, service2, service3, service4, service5, service6, service7, service8);
}
