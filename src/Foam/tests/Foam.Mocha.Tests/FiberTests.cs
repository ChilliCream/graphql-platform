using System.Collections.Concurrent;
using Foam.Tests;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Mediator;
using Projects;

namespace Foam.Mocha.Tests;

public class FiberTests
{
    [Fact]
    public async Task QueryAsync_Should_PropagateCancellation_When_AChildAcknowledgesTheRequestToken()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddScoped<Probe>();
        services.AddMediator().AddContractSteps();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        using var cancellation = new CancellationTokenSource();
        var probe = scope.ServiceProvider.GetRequiredService<Probe>();
        probe.AfterRead = token =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
        };
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var exception = await Record.ExceptionAsync(() =>
            sender.QueryAsync(new LookupMessage(1), cancellation.Token).AsTask()
        );

        // assert
        Assert.Equal(
            cancellation.Token,
            Assert.IsAssignableFrom<OperationCanceledException>(exception).CancellationToken);
        Assert.Equal(1, probe.Calls);
    }

    [Fact]
    public async Task QueryAsync_Should_ReturnTheDeclaredFailure_When_TheTokenIsCancelledAfterTheChildReturns()
    {
        // arrange
        var services = new ServiceCollection();
        using var cancellation = new CancellationTokenSource();
        services.AddScoped<Probe>();
        services.AddMediator().AddContractSteps();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        scope.ServiceProvider.GetRequiredService<Probe>().AfterRead = _ => cancellation.Cancel();

        // act
        var result = await sender.QueryAsync(new LookupMessage(0), cancellation.Token);

        // assert
        Assert.True(cancellation.IsCancellationRequested);
        Assert.True(result is Rejected { Id: 0 });
    }

    [Theory]
    [InlineData(ServiceLifetime.Scoped)]
    [InlineData(ServiceLifetime.Transient)]
    public async Task QueryAsync_Should_KeepScopesSeparate_When_HandlersOverlap(ServiceLifetime lifetime)
    {
        // arrange
        using var cancellation = new CancellationTokenSource();
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new ServiceCollection();
        services.AddScoped<Probe>();
        var mediator = services.AddMediator();
        mediator.Options.ServiceLifetime = lifetime;
        mediator.AddContractSteps();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var first = provider.CreateAsyncScope();
        await using var second = provider.CreateAsyncScope();
        var scopes = new[] { first.ServiceProvider, second.ServiceProvider };
        foreach (var scope in scopes)
        {
            scope.GetRequiredService<Probe>().Resume = resume.Task;
        }

        // act
        var pending = scopes
            .Select((scope, index) => QueryTwiceAsync(scope.GetRequiredService<ISender>(), index + 1))
            .ToArray();
        var overlapping = pending.All(query => !query.IsCompleted);
        resume.SetResult();
        var results = await Task.WhenAll(pending);

        // assert
        Assert.True(overlapping);
        Assert.Equal([(1, 1), (2, 2)], results);
        Assert.Equal(
            [(2, cancellation.Token), (2, cancellation.Token)],
            scopes.Select(scope =>
            {
                var probe = scope.GetRequiredService<Probe>();
                return (probe.Calls, probe.Token);
            }));

        async Task<(int First, int Second)> QueryTwiceAsync(ISender sender, int id)
        {
            var firstResult = await sender.QueryAsync(new LookupMessage(id), cancellation.Token);
            var secondResult = await sender.QueryAsync(new LookupMessage(id), cancellation.Token);
            return ((int)firstResult.Value!, (int)secondResult.Value!);
        }
    }

    [Fact]
    public async Task QueryAsync_Should_RunEveryQueryWithOneHandler_When_TheLifetimeIsSingleton()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddSingleton<Probe>();
        var mediator = services.AddMediator();
        mediator.Options.ServiceLifetime = ServiceLifetime.Singleton;
        mediator.AddContractSteps();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var first = provider.CreateAsyncScope();
        await using var second = provider.CreateAsyncScope();
        var cancellationToken = TestContext.Current.CancellationToken;

        // act
        var firstResult = await first
            .ServiceProvider.GetRequiredService<ISender>()
            .QueryAsync(new LookupMessage(1), cancellationToken);
        var secondResult = await second
            .ServiceProvider.GetRequiredService<ISender>()
            .QueryAsync(new LookupMessage(2), cancellationToken);

        // assert
        Assert.Equal((1, 2), ((int)firstResult.Value!, (int)secondResult.Value!));
        Assert.Equal(2, provider.GetRequiredService<Probe>().Calls);
        Assert.Same(
            first.ServiceProvider.GetRequiredService<LookupMessage.Handler>(),
            second.ServiceProvider.GetRequiredService<LookupMessage.Handler>());
    }

    [Fact]
    public async Task HandleAsync_Should_AllocateOnlyTheBoxedMessage_When_TheMessageIsARecordStruct()
    {
        // arrange
        const int iterations = 1024;
        var services = new ServiceCollection();
        services.AddMediator().AddContractSteps();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<Current.Handler>();
        var message = new Current("name");

        // act
        var bytes = Allocations.MeasureSmallestRound(
            () =>
            {
                var pending = handler.HandleAsync(message, default);
                return pending.IsCompletedSuccessfully && pending.Result == message.Name;
            },
            iterations);

        // assert
        Assert.Equal(24 * iterations, bytes);
    }

    [Fact]
    public async Task HandleAsync_Should_KeepRunsSeparate_When_TwoQueriesOverlapInOneScopedHandler()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddScoped<QueryGate>();
        var mediator = services.AddMediator();
        mediator.Options.ServiceLifetime = ServiceLifetime.Scoped;
        mediator.AddContractSteps();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var handler = scope.ServiceProvider.GetRequiredService<PendingQuery.Handler>();
        var gate = scope.ServiceProvider.GetRequiredService<QueryGate>();
        var cancellationToken = TestContext.Current.CancellationToken;

        // act
        var first = handler.HandleAsync(new PendingQuery(1), cancellationToken).AsTask();
        var second = handler.HandleAsync(new PendingQuery(2), cancellationToken).AsTask();
        bool overlapping;
        try
        {
            await gate.BothEntered.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            overlapping = !first.IsCompleted && !second.IsCompleted;
        }
        finally
        {
            gate.Release();
        }
        var results = await Task.WhenAll(first, second);

        // assert
        Assert.True(overlapping);
        Assert.Equal([1, 2], results);
    }

    [Fact]
    public async Task QueryAsync_Should_PropagateTheCleanupFault_When_CleanupThrowsWithTheCanceledRequestToken()
    {
        // arrange
        using var request = new CancellationTokenSource();
        var fault = new OperationCanceledException(request.Token);
        var services = new ServiceCollection();
        services.AddScoped<Action>(_ =>
            () =>
            {
                request.Cancel();
                throw fault;
            }
        );
        services.AddMediator().AddContractSteps();
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var pending = sender.QueryAsync(new QueryWithCleanup(), request.Token).AsTask();
        var error = await Assert.ThrowsAsync<CleanupException>(() => pending);

        // assert
        Assert.True(request.IsCancellationRequested);
        Assert.Same(fault, error.InnerException);
        Assert.Null(error.BodyException);
        Assert.Null(error.BodyFailure);
        Assert.Equal("FOAM923", error.Data["foam.code"]);
        Assert.True(pending.IsFaulted);
    }
}
