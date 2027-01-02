using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Mocha;
using Mocha.Mediator;
using Mocha.Transport.InMemory;
using ProjectMessaging;

namespace Foam.Mocha.Tests;

public sealed class InMemoryDispatchTests
{
    [Theory]
    [InlineData(1, "Launch")]
    [InlineData(2, null)]
    public async Task RequestAsync_Should_ReturnTheComposedStepResult_When_SentThroughInMemoryTransport(
        int id,
        string? expectedName)
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddScoped<ProjectStore>();
        builder.Services.AddMediator().AddProjectSteps();
        builder.Services.AddMessageBus().AddRequestHandler<RenameRequestHandler>().AddInMemory();
        using var host = builder.Build();
        await host.StartAsync(cancellationToken);
        try
        {
            await using var scope = host.Services.CreateAsyncScope();
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

            // act
            var response = await bus.RequestAsync(new RenameRequest(id, "Launch"), cancellationToken)
                .AsTask()
                .WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);

            // assert
            Assert.Equal(new RenameResponse(expectedName), response);
        }
        finally
        {
            await host.StopAsync(CancellationToken.None);
        }
    }

    public sealed record RenameRequest(int Id, string Name) : IEventRequest<RenameResponse>;

    public sealed record RenameResponse(string? Name);

    // The generated Foam handler is a mediator handler, not a bus consumer.
    public sealed class RenameRequestHandler(ISender sender) : IEventRequestHandler<RenameRequest, RenameResponse>
    {
        public async ValueTask<RenameResponse> HandleAsync(RenameRequest request, CancellationToken cancellationToken)
        {
            var result = await sender.SendAsync(new RenameProject(request.Id, request.Name), cancellationToken);
            return new RenameResponse(result is Project project ? project.Name : null);
        }
    }
}
