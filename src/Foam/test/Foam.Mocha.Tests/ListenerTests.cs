using Microsoft.Extensions.DependencyInjection;
using Mocha.Mediator;
using ProjectMessaging;

namespace Foam.Mocha.Tests;

public class ListenerTests
{
    [Fact]
    public async Task SendAsync_Should_ReportTheCommandAndItsSteps_When_AListenerIsRegistered()
    {
        // arrange
        var listener = new CallListener();
        var services = new ServiceCollection();
        services.AddScoped<ProjectStore>();
        services.AddMediator().AddProjectSteps();
        services.AddFoam().AddDiagnosticEventListener(listener);
        await using var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        RenameProject.Result renamed = await sender.SendAsync(
            new RenameProject(1, "Launch"),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(new Project("Launch"), renamed.Value);
        Assert.Equal(
            [
                "start RenameProject",
                "start GetProject",
                "end GetProject",
                "start Projects.Write.Rename",
                "end Projects.Write.Rename",
                "end RenameProject"
            ],
            listener.Calls);
    }

    private sealed class CallListener : StepListener
    {
        public List<string> Calls { get; } = [];

        public override bool CanHandle(StepInfo step) => true;

        public override IDisposable Execute(StepInfo step)
        {
            Calls.Add("start " + step.Name);
            return new Scope(Calls, step.Name);
        }

        private sealed class Scope(List<string> calls, string name) : IDisposable
        {
            public void Dispose() => calls.Add("end " + name);
        }
    }
}
