using ProjectTracker;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<ProjectStore>();
builder.Services.AddFoam();
builder.Services
    .AddGraphQLServer()
    .AddProjectTypes()
    .AddGlobalObjectIdentification()
    .AddMutationConventions();

var app = builder.Build();
app.MapGraphQL();
await app.RunAsync();
