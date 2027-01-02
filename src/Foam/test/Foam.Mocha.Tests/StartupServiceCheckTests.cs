using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Mocha.Mediator;
using ProjectMessaging;

namespace Foam.Mocha.Tests;

public sealed class StartupServiceCheckTests
{
    [Fact]
    public async Task ValidateOnStart_Should_FailTheStart_When_AStepOfAReferencedProjectNeedsAMissingService()
    {
        // arrange
        var builder = CreateHost();
        builder.Services.AddFoam().ValidateOnStart();
        using var host = builder.Build();

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host.StartAsync(TestContext.Current.CancellationToken)
        );

        // assert
        Assert.Equal("FOAM928", error.Data["foam.code"]);
        Assert.Contains("No service of type 'ProjectMessaging.ProjectStore' is registered for ", error.Message);
        Assert.Contains("'ProjectMessaging.GetProject' at ", error.Message);
        Assert.DoesNotContain("Foam.Mocha.Tests", error.Message);
    }

    [Fact]
    public async Task ValidateOnStart_Should_Start_When_TheServiceOfTheReferencedProjectIsRegistered()
    {
        // arrange
        var builder = CreateHost();
        builder.Services.AddScoped<ProjectStore>();
        builder.Services.AddFoam().ValidateOnStart();
        using var host = builder.Build();

        // act
        await host.StartAsync(TestContext.Current.CancellationToken);

        // assert
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AddProjectSteps_Should_CheckNothing_When_ValidateOnStartIsNotCalled()
    {
        // arrange
        var builder = CreateHost();
        using var host = builder.Build();

        // act
        await host.StartAsync(TestContext.Current.CancellationToken);

        // assert
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    // Registers what the steps of this assembly need. Only the service of the referenced project is left out.
    private static HostApplicationBuilder CreateHost()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddScoped<Probe>();
        builder.Services.AddScoped<QueryGate>();
        builder.Services.AddScoped<Action>(static _ => static () => { });
        builder.Services.AddDbContext<TransactionDbContext>();
        builder.Services.AddMediator().AddProjectSteps();
        return builder;
    }
}
