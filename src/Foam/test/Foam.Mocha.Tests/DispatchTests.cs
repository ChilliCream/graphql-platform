using Microsoft.Extensions.DependencyInjection;
using Mocha.Mediator;
using Projects;

namespace Foam.Mocha.Tests;

public class DispatchTests
{
    [Fact]
    public async Task QueryAsync_Should_RunTheHandler_When_TheMessageIsAGroupedStep()
    {
        // arrange
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var result = await sender.QueryAsync(new GroupedQueries.ReadCount(4), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(5, result);
    }

    [Fact]
    public async Task SendAsync_Should_RunOnePipeline_When_CommandComposesAnotherMessage()
    {
        // arrange
        var received = new List<Type>();
        var services = new ServiceCollection();
        services.AddScoped<ProjectStore>();
        services
            .AddMediator()
            .AddProjectSteps()
            .Use(
                new MediatorMiddlewareConfiguration(
                    (_, next) =>
                        context =>
                        {
                            received.Add(context.Message.GetType());
                            return next(context);
                        },
                    "RecordMessage"));
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        RenameProject.Result renamed = await sender.SendAsync(
            new RenameProject(1, "Launch"),
            TestContext.Current.CancellationToken);
        GetProject.Result current = await sender.QueryAsync(new GetProject(1), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal([typeof(RenameProject), typeof(GetProject)], received);
        Assert.Equal(new Project("Launch"), renamed.Value);
        Assert.Same(renamed.Value, current.Value);
    }

    [Theory]
    [InlineData(1, typeof(InvalidName))]
    [InlineData(2, typeof(Missing))]
    public async Task SendAsync_Should_PreserveTypedFailures_When_AnyComposedStepFails(int id, Type expected)
    {
        // arrange
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var result = await sender.SendAsync(new RenameProject(id, ""), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(
            expected,
            result switch
            {
                InvalidName => typeof(InvalidName),
                Missing => typeof(Missing),
                Project => typeof(Project)
            });
        Assert.Equal("Draft", scope.ServiceProvider.GetRequiredService<ProjectStore>().Current.Name);
    }

    [Fact]
    public async Task QueryAsync_Should_PassTheCurrentScopeAndToken_When_TheStepSuspends()
    {
        // arrange
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        await using var other = provider.CreateAsyncScope();
        using var source = new CancellationTokenSource();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        Lookup.Result result = await sender.QueryAsync(new Lookup(0), source.Token);

        // assert
        Assert.True(result is Rejected { Id: 0 });
        var probe = scope.ServiceProvider.GetRequiredService<Probe>();
        Assert.Equal(source.Token, probe.Token);
        Assert.Equal(1, probe.Calls);
        Assert.Equal(0, other.ServiceProvider.GetRequiredService<Probe>().Calls);
    }

    [Fact]
    public async Task QueryAsync_Should_ReturnTheMappedFailure_When_TheErrorContractIsClosed()
    {
        // arrange
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var result = await sender.QueryAsync(new LookupWithMappedError(0), TestContext.Current.CancellationToken);

        // assert
        Assert.True(result is Gone { Id: 0 });
    }

    [Theory]
    [InlineData(0, -1)]
    [InlineData(7, 7)]
    public async Task QueryAsync_Should_RunTheHandler_When_AllOpenErrorsAreHandled(int id, int expected)
    {
        // arrange
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var result = await sender.QueryAsync(new LookupWithHandledOpenError(id), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(expected, result);
        Assert.Equal(1, scope.ServiceProvider.GetRequiredService<Probe>().Calls);
    }

    [Fact]
    public async Task QueryAsync_Should_SkipTheBody_When_AlreadyCancelled()
    {
        // arrange
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sender.QueryAsync(new Lookup(1), new CancellationToken(true)).AsTask()
        );

        // assert
        Assert.True(error.CancellationToken.IsCancellationRequested);
        Assert.Equal(0, scope.ServiceProvider.GetRequiredService<Probe>().Calls);
    }

    [Fact]
    public async Task SendAsync_Should_ReturnAPlainValueOrComplete_When_TheStepsCannotFail()
    {
        // arrange
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        int count = await sender.SendAsync(new Count(), TestContext.Current.CancellationToken);
        int recovered = await sender.QueryAsync(new ReadOrDefault(0), TestContext.Current.CancellationToken);
        string? name = await sender.QueryAsync(new Current(null), TestContext.Current.CancellationToken);
        await sender.SendAsync(new Clear(), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, count);
        Assert.Equal(-1, recovered);
        Assert.Null(name);
        Assert.Equal(0, scope.ServiceProvider.GetRequiredService<Probe>().Calls);
    }

    [Fact]
    public async Task QueryAsync_Should_AllowAnExplicitResult_When_TheStepHasNoErrors()
    {
        // arrange
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        Version.Result version = await sender.QueryAsync(new Version(), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(1, version.Value);
        Assert.IsType<IStep<int, Never>>(new Version(), exactMatch: false);
    }

    [Fact]
    public async Task SendAsync_Should_PropagateUnexpectedExceptions_When_TheBodyThrows()
    {
        // arrange
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sender.SendAsync(new Explode(), TestContext.Current.CancellationToken).AsTask()
        );

        // assert
        Assert.Equal("boom", exception.Message);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReturnTheFlatResult_When_ExecutedOutsideMocha()
    {
        // arrange
        await using var provider = BuildProvider();
        await using var scope = provider.CreateAsyncScope();
        var executor = scope.ServiceProvider.GetRequiredService<IStepExecutor>();

        // act
        GetProject.Result result = await executor.ExecuteAsync(
            Projects.Steps.GetProject(2),
            TestContext.Current.CancellationToken);

        // assert
        Assert.True(result is Missing);
    }

    [Fact]
    public async Task QueryAsync_Should_RequireRegistration_When_OnlyTheRuntimeIsAdded()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddMediator();
        await using var provider = services.BuildServiceProvider();
        var sender = provider.GetRequiredService<ISender>();

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sender.QueryAsync(new Version(), TestContext.Current.CancellationToken).AsTask()
        );

        // assert
        Assert.Equal($"No pipeline registered for message type '{typeof(Version)}'", exception.Message);
    }

    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddScoped<Probe>();
        services.AddScoped<ProjectStore>();
        services.AddMediator().AddContractSteps().AddProjectSteps();
        return services.BuildServiceProvider(validateScopes: true);
    }
}
