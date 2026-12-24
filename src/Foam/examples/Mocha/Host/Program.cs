using Microsoft.Extensions.DependencyInjection;
using Mocha.Mediator;
using Projects;

var services = new ServiceCollection();
services.AddScoped<ProjectStore>();
services.AddMediator().AddProjectSteps();
await using var provider = services.BuildServiceProvider();
await using var scope = provider.CreateAsyncScope();
var sender = scope.ServiceProvider.GetRequiredService<ISender>();

GetProject.Result first = await sender.QueryAsync(new GetProject(1));
GetProject.Result missing = await sender.QueryAsync(new GetProject(2));
RenameProject.Result renamed = await sender.SendAsync(new RenameProject(1, "Launch"));
RenameProject.Result invalid = await sender.SendAsync(new RenameProject(1, ""));
RenameProject.Result absent = await sender.SendAsync(new RenameProject(2, "No such project"));
GetProject.Result last = await sender.QueryAsync(new GetProject(1));

if (first is not Project { Name: "Draft" }
    || missing is not Missing
    || renamed is not Project { Name: "Launch" }
    || invalid is not InvalidName
    || absent is not Missing
    || last is not Project { Name: "Launch" })
{
    throw new InvalidOperationException("Unexpected result from a generated handler.");
}

Console.WriteLine("Draft, Missing, Launch, InvalidName, Missing, Launch");
