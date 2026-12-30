using System.ComponentModel;
using System.Reflection;
using static Foam.Flow;

namespace Foam.Tests;

public sealed class StepBodyTests
{
    [Fact]
    public async Task Step_Should_ReadTheCapturedInput_When_TheBodyRuns()
    {
        // arrange
        var input = new object();
        Func<object> body = () => input;

        // act
        var step = Step(body);
        input = new object();
        var result = ((StepBody<object>)step).InvokeAsync();

        // assert
        Assert.True(result.IsCompletedSuccessfully);
        Assert.Same(input, (await result).Value);
    }

    [Fact]
    public void Step_Should_SelectValueAndResultDelegates_When_TheLambdaRunsSynchronously()
    {
        // arrange
        var api = new Api(Guid.NewGuid(), "a");
        var name = "a";
        var values = new List<int>();
        IStore store = new Store();

        // act
        IStep<ApiKey> value = Step((IStore s) => s.Add(new ApiKey(api.Id)));
        IStep<Unit> check = Step(() => api.Name == name ? Ok() : Error(new ApiNotFoundError(api.Id)));
        IStep<int> valueWins = Step(() => values.Count);
        IStep<ApiKey> result = Step(
            (IStore s) => api.Name == "" ? Ok(s.Add(new ApiKey(api.Id))) : Error(new ApiNotFoundError(api.Id)));
        IStep<Unit> action = Step(() => { store.Add(new ApiKey(default)); });

        // assert
        Assert.IsType<Func<IStore, ValueTask<Result<ApiKey>>>>(GetBody(value));
        Assert.IsType<Func<ValueTask<Result<Unit>>>>(GetBody(check));
        Assert.IsType<Func<ValueTask<Result<int>>>>(GetBody(valueWins));
        Assert.IsType<Func<IStore, ValueTask<Result<ApiKey>>>>(GetBody(result));
        Assert.IsType<Func<ValueTask<Result<Unit>>>>(GetBody(action));
    }

    [Fact]
    public void Step_Should_SelectTaskDelegates_When_TheLambdaReturnsATaskOrUsesAwait()
    {
        // arrange
        var api = new Api(Guid.NewGuid(), "a");
        var id = api.Id;

        // act
        IStep<ApiKey> direct = Step((IStore s, CancellationToken ct) => s.AddAsync(new ApiKey(api.Id), ct));
        IStep<ApiKey> value = Step(
            async (IStore s, CancellationToken ct) =>
            {
                var k = new ApiKey(api.Id);
                await s.AddAsync(k, ct);
                return k;
            });
        IStep<Api> result = Step(
            async (IStore s, CancellationToken ct) =>
                await s.FindAsync(id, ct) is { } f ? Ok(f) : Error(new ApiNotFoundError(id)));
        IStep<bool> answer = Step(async (IStore s, CancellationToken ct) => await s.FindAsync(api.Id, ct) is not null);
        IStep<Unit> check = Step(
            async (IStore s, CancellationToken ct) =>
                await s.FindAsync(api.Id, ct) is null ? Ok() : Error(new ApiNotFoundError(api.Id)));

        // assert
        Assert.IsType<Func<IStore, CancellationToken, ValueTask<Result<ApiKey>>>>(GetBody(direct));
        Assert.IsType<Func<IStore, CancellationToken, ValueTask<Result<ApiKey>>>>(GetBody(value));
        Assert.IsType<Func<IStore, CancellationToken, ValueTask<Result<Api>>>>(GetBody(result));
        Assert.IsType<Func<IStore, CancellationToken, ValueTask<Result<bool>>>>(GetBody(answer));
        Assert.IsType<Func<IStore, CancellationToken, ValueTask<Result<Unit>>>>(GetBody(check));
    }

    [Fact]
    public void Step_Should_SelectTheSameDelegate_When_AnAsyncResultLambdaSpellsOutItsReturnType()
    {
        // arrange
        var id = Guid.NewGuid();

        // act
        IStep<Api> inferred = Step(
            async (IStore s, CancellationToken ct) =>
            {
                if (await s.FindAsync(id, ct) is not { } f)
                {
                    return Error(new ApiNotFoundError(id));
                }

                return Ok(f);
            });
        IStep<Api> explicitReturn = Step(
            async Task<Result<Api>> (IStore s, CancellationToken ct) =>
            {
                if (await s.FindAsync(id, ct) is not { } f)
                {
                    return Error(new ApiNotFoundError(id));
                }

                return Ok(f);
            });

        // assert
        Assert.IsType<Func<IStore, CancellationToken, ValueTask<Result<Api>>>>(GetBody(inferred));
        Assert.IsType<Func<IStore, CancellationToken, ValueTask<Result<Api>>>>(GetBody(explicitReturn));
    }

    [Fact]
    public void Step_Should_SelectUnitDelegates_When_AsyncWorkDoesNotReturnAValue()
    {
        // act
        IStep<Unit> task = Step((IStore s, CancellationToken ct) => s.SaveAsync(ct));
        IStep<Unit> asyncTask = Step(async (IStore s, CancellationToken ct) => { await s.SaveAsync(ct); });
        IStep<Unit> valueTask = Step(() => ValueTask.CompletedTask);

        // assert
        Assert.IsType<Func<IStore, CancellationToken, ValueTask<Result<Unit>>>>(GetBody(task));
        Assert.IsType<Func<IStore, CancellationToken, ValueTask<Result<Unit>>>>(GetBody(asyncTask));
        Assert.IsType<Func<ValueTask<Result<Unit>>>>(GetBody(valueTask));
    }

    [Fact]
    public void Step_Should_UseTypedInvokers_When_ValuesOrScopedParametersAreNullable()
    {
        // arrange
        var api = new Api(Guid.NewGuid(), "a");

        // act
        IStep<Api?> valueTask = Step((IStore s, CancellationToken ct) => s.FindAsync(api.Id, ct));
        IStep<Api> scoped = Step(([Scoped] WriteScope? w, IStore s) => api);
        IStep<int> result = Step(() => ValueTask.FromResult(Ok(1)));

        // assert
        Assert.IsType<Func<IStore, CancellationToken, ValueTask<Result<Api?>>>>(GetBody(valueTask));
        Assert.IsType<Func<WriteScope?, IStore, ValueTask<Result<Api>>>>(GetBody(scoped));
        Assert.IsType<Func<ValueTask<Result<int>>>>(GetBody(result));
    }

    [Fact]
    public void Step_Should_OfferNineReturnForms_When_ZeroToEightServicesAreRequested()
    {
        // act
        var forms = typeof(Flow)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.Name == nameof(Step))
            .ToLookup(method =>
                method.GetParameters().Single().ParameterType.GetMethod("Invoke")!.GetParameters().Length
            );

        // assert
        Assert.Equal(Enumerable.Range(0, 9), forms.Select(group => group.Key).Order());
        Assert.All(forms, group => Assert.Equal(9, group.Count()));
    }

    [Fact]
    public void Step_Should_RejectNull_When_TheDelegateIsNull()
    {
        // act
        var error = Assert.Throws<ArgumentNullException>(() => Step((Func<int>)null!));

        // assert
        Assert.Equal("body", error.ParamName);
    }

    [Fact]
    public void Plan_Should_Throw_When_TheBodyHasNotBeenBoundToAComposition()
    {
        // arrange
        var step = Step(static () => 1);

        // act
        var error = Assert.Throws<InvalidOperationException>(() => step.Plan);

        // assert
        Assert.Equal(OutsideComposition, error.Message);
    }

    [Fact]
    public async Task RunAsync_Should_ThrowWithoutCallingTheDelegate_When_TheBodyHasNotBeenBoundToAComposition()
    {
        // arrange
        var called = false;
        var step = Step(() =>
        {
            called = true;
            return 1;
        });

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => step.RunAsync(default).AsTask());

        // assert
        Assert.Equal(OutsideComposition, error.Message);
        Assert.False(called);
    }

    [Fact]
    public void StepBody_Should_BeHidden_When_AnEditorListsThePublicTypes()
    {
        // act
        var attribute = typeof(StepBody<>).GetCustomAttribute<EditorBrowsableAttribute>();

        // assert
        Assert.Equal(EditorBrowsableState.Never, Assert.IsType<EditorBrowsableAttribute>(attribute).State);
    }

    [Fact]
    public void Requires_Should_ApplyToAMethod_When_ItDeclaresAScope()
    {
        // act
        var attribute =
            GetType()
                .GetMethod(nameof(Create), BindingFlags.NonPublic | BindingFlags.Static)!
                .GetCustomAttribute<RequiresAttribute<WriteScope>>();

        // assert
        Assert.IsType<RequiresAttribute<WriteScope>>(attribute);
    }

    private static Delegate GetBody<T>(IStep<T> step)
        => (Delegate)
            typeof(StepBody<T>)
                .GetField("_body", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(Assert.IsType<StepBody<T>>(step))!;

    private const string OutsideComposition =
        "A method with 'Step(...)' runs only as a step of the composition that declares it. "
        + "Call it in 'Execute' of that composition.";

    [Requires<WriteScope>]
    private static IStep<int> Create() => Step(static () => 1);

    private sealed record Api(Guid Id, string Name);

    private sealed record ApiKey(Guid ApiId);

    private sealed record ApiNotFoundError(Guid ApiId);

    private sealed class WriteScope;

    private interface IStore
    {
        ApiKey Add(ApiKey key);

        Task<ApiKey> AddAsync(ApiKey key, CancellationToken cancellationToken);

        ValueTask<Api?> FindAsync(Guid id, CancellationToken cancellationToken);

        Task SaveAsync(CancellationToken cancellationToken);
    }

    private sealed class Store : IStore
    {
        public ApiKey Add(ApiKey key) => key;

        public Task<ApiKey> AddAsync(ApiKey key, CancellationToken cancellationToken) => Task.FromResult(key);

        public ValueTask<Api?> FindAsync(Guid id, CancellationToken cancellationToken) => new(new Api(id, "a"));

        public Task SaveAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
